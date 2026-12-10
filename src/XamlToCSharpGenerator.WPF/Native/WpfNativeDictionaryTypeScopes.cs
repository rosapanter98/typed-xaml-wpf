using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

// Declaration admission follows lexical template ownership, not the current
// DataContext type or compiled-binding permission. A rebind can clear the latter
// without leaving the template, while an untyped deferred scope must close admission.
internal static class WpfNativeDictionaryTypeScopes
{
    internal static HashSet<XamlObjectNode> CollectAllowedDeclarations(XamlDocumentModel document,
        BindingContext context, CancellationToken cancellationToken)
    {
        var allowed = new HashSet<XamlObjectNode>();
        WpfKnownTypeResolver.TryResolve("System.Windows", "DataTemplate", context.Compilation, out var dataTemplate);
        WpfKnownTypeResolver.TryResolve("System.Windows", "Style", context.Compilation, out var style);
        WpfKnownTypeResolver.TryResolve("System.Windows", "ResourceDictionary", context.Compilation, out var dictionary);
        WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkTemplate", context.Compilation, out var frameworkTemplate);
        WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", context.Compilation, out var element);
        WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkContentElement", context.Compilation, out var contentElement);
        Walk(document.RootObject, context, false);
        return allowed;

        void Walk(XamlObjectNode node, BindingContext inherited, bool insideTemplate, bool directDictionaryEntry = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = inherited.WithXmlNamespaces(node.XmlNamespaces);
            var type = TypeResolver.ResolveTypeSymbol(node.XmlNamespace, node.XmlTypeName, node.TypeArguments, current);
            var isTemplate = IsA(type, dataTemplate);
            var isControlTemplate = IsControlTemplate(type, current);
            var isStyle = IsA(type, style);
            if (isTemplate || isStyle || node.DataType is not null && isControlTemplate ||
                insideTemplate && (IsA(type, element) || IsA(type, contentElement)) ||
                directDictionaryEntry && (IsNonSharedFreezable(node, type, current) || IsSharedCollectionViewSource(node, type, current)))
                allowed.Add(node);

            var descendants = insideTemplate;
            if (type is null || type.TypeKind == TypeKind.Error || isStyle || IsA(type, dictionary) ||
                IsA(type, frameworkTemplate) || WpfDataGridRowType.IsDataGridColumn(type, current))
                descendants = false;
            if (isTemplate) descendants = !string.IsNullOrWhiteSpace(node.DataType) ||
                WpfNativeTemplateSourceType.Infer(node, type, current) is not null;
            foreach (var child in node.ConstructorArguments) Walk(child, current, descendants);
            var childrenAreDictionaryEntries = ReferenceEquals(node, document.RootObject);
            foreach (var child in node.ChildObjects) Walk(child, current, descendants || isControlTemplate, childrenAreDictionaryEntries);
            foreach (var property in node.PropertyElements)
            {
                var valueContext = current.WithXmlNamespaces(property.XmlNamespaces);
                var resources = WpfSemanticBinder.IsResourcesProperty(property.PropertyName, property.XmlNamespace,
                        node.XmlNamespace, type, valueContext) ||
                    WpfNativeStyleScope.IsStyleProperty(property.PropertyName, property.XmlNamespace,
                        node, type, valueContext, "Resources") ||
                    IsTemplateResources(property.PropertyName, property.XmlNamespace, node.XmlNamespace, type, valueContext) ||
                    IsDictionaryProperty(property.PropertyName, property.XmlNamespace, node.XmlNamespace,
                        type, dictionary, valueContext);
                foreach (var value in property.ObjectValues) Walk(value, valueContext, descendants && !resources);
            }
        }
    }

    internal static bool IsControlTemplate(INamedTypeSymbol? type, BindingContext context) =>
        type is not null && WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "ControlTemplate",
            context.Compilation, out var controlTemplate) && IsA(type, controlTemplate);

    internal static bool IsNonSharedFreezable(XamlObjectNode node, INamedTypeSymbol? type, BindingContext context)
        => node.Key is not null && node.IsShared == false &&
            type is not null && WpfKnownTypeResolver.TryResolve("System.Windows", "Freezable", context.Compilation, out var freezable) &&
            IsA(type, freezable);

    internal static bool IsSharedCollectionViewSource(XamlObjectNode node, INamedTypeSymbol? type, BindingContext context)
        => node.Key is not null && node.IsShared != false &&
            WpfKnownTypeResolver.TryResolve("System.Windows.Data", "CollectionViewSource", context.Compilation, out var viewSource) &&
            viewSource is not null && SymbolEqualityComparer.Default.Equals(type, viewSource);

    private static bool IsDictionaryProperty(string name, string propertyNamespace, string objectNamespace,
        INamedTypeSymbol? objectType, INamedTypeSymbol? dictionary, BindingContext context)
    {
        if (objectType is null || dictionary is null || propertyNamespace == WpfXmlNamespaces.Xaml ||
            propertyNamespace == "http://schemas.microsoft.com/winfx/2009/xaml" ||
            propertyNamespace == WpfXmlNamespaces.BlendDesign) return false;
        var owner = objectType;
        var member = name;
        if (XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(name, out var ownerToken, out var selectedMember))
        {
            member = selectedMember;
            owner = TypeResolver.ResolveOwnerQualifiedTypeSymbol(ownerToken, propertyNamespace, objectNamespace, context);
            if (owner is null || !TypeMemberFinder.IsSameOrDerivedFrom(objectType, owner)) return false;
        }
        else if (propertyNamespace.Length != 0) return false;
        // Dictionary entries can be modeled directly as property values, without
        // an intervening dictionary object. Inspect the selected CLR member too.
        return TypeMemberFinder.FindProperty(owner, member) is
            { IsStatic: false, IsIndexer: false, Type: INamedTypeSymbol valueType } && IsA(valueType, dictionary);
    }

    internal static bool IsTemplateResources(string name, string propertyNamespace, string objectNamespace,
        INamedTypeSymbol? objectType, BindingContext context)
    {
        if (WpfNativeMarkupRewriter.IsCanonicalProperty(name, propertyNamespace, objectNamespace, objectType, context,
                "System.Windows", "FrameworkTemplate", "Resources")) return true;
        if (objectType is null || !XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(name,
                out var ownerToken, out var member) || member != "Resources") return false;
        var owner = TypeResolver.ResolveOwnerQualifiedTypeSymbol(ownerToken, propertyNamespace, objectNamespace, context);
        // An explicit base access retains its resource boundary even when a derived
        // template hides the CLR wrapper. Do not change general member resolution.
        return owner is not null && TypeMemberFinder.IsSameOrDerivedFrom(objectType, owner) &&
            WpfNativeMarkupRewriter.IsCanonicalProperty(name, propertyNamespace, objectNamespace, owner, context,
                "System.Windows", "FrameworkTemplate", "Resources");
    }

    private static bool IsA(INamedTypeSymbol? type, INamedTypeSymbol? expected) =>
        type is not null && expected is not null && TypeMemberFinder.IsSameOrDerivedFrom(type, expected);
}