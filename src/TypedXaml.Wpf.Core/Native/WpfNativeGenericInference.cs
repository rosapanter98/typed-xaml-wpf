using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.Core.Native;

// Only the element type of a typed collection can close a generic child automatically.
// Selected values and template contents are consumers of the contract, never evidence for it.
internal static class WpfNativeGenericInference
{
    internal static bool TryInfer(XamlObjectNode node, INamedTypeSymbol genericType, BindingContext context,
        out INamedTypeSymbol? constructedType, out string? error, bool validateSource = false,
        WpfNativeResourceLookup? resources = null)
    {
        constructedType = null;
        error = "Auto requires a single type parameter and a typed collection binding. Specify tx:TypeArguments explicitly.";
        if (genericType.Arity != 1) return false;
        context = SourceScope(node, genericType, context);
        if (context.DataType is null || !context.CompiledBindingsAllowed)
        {
            error = "Auto requires a known binding scope. Declare x:DataType or specify tx:TypeArguments explicitly.";
            return false;
        }
        var sources = Sources(node, genericType, context).Take(2).ToArray();
        if (sources.Length != 1 || HasCollectionElement(node, genericType, context))
        {
            error = sources.Length == 0
                ? "Auto requires a typed ItemsSource or a collection property whose elements have type T."
                : "More than one collection can supply the item type. Specify tx:TypeArguments explicitly.";
            return false;
        }
        var source = sources[0];
        if (WpfNativeItemsSourceType.MayRedirectGenericSource(node, genericType, context, resources, source.PropertyName))
        {
            error = "The control style can change the collection or its DataContext. Declare an explicit scope and ItemsSource or specify tx:TypeArguments explicitly.";
            return false;
        }
        if (WpfNativeItemsSourceType.TypedCollection(source, context) is not { } collection ||
            WpfNativeItemsSourceType.GetItemType(collection, context.Compilation) is not { } item)
        {
            if (validateSource || context.NativePathQuery?.ProbeMember is { } marker && source.Value.Contains(marker))
                ValidateSource(source, genericType, context);
            error = $"Cannot infer the item type of '{source.PropertyName}'. Use a direct typed binding to a collection with one known element type or specify tx:TypeArguments explicitly.";
            return false;
        }
        constructedType = genericType.OriginalDefinition.Construct(item);
        error = null;
        return true;
    }

    // A misspelled or incomplete path prevents Auto from closing the control.
    // Check the read independently so errors and corrections point to that path.
    private static void ValidateSource(XamlPropertyAssignment source, INamedTypeSymbol definition, BindingContext context)
    {
        if (!WpfCompiledBinding.IsDirectMarker(source.Value, context, out var markup) ||
            WpfNativeItemsSourceType.ReadAttributePath(source, context, out _) is null) return;
        WpfCompiledBinding.BindControlTarget(markup, source, definition, source.PropertyName, context,
            out _, out _, _ => { }, acceptsLeaf: candidate =>
            {
                bool Compatible(ITypeSymbol type) =>
                    WpfNativeItemsSourceType.GetItemType(type, candidate.Compilation) is { } item &&
                    WpfValidationTargetTypes.TryMap(item, candidate.Compilation, context.Compilation, out var mapped) &&
                    mapped is not null && WpfNativeGenericTypes.ValidationError(definition.Construct(mapped), context) is null;
                return Compatible(candidate.Type) || context.NativePathQuery?.ProbeMember is not null &&
                    WpfGenericTypeCompletion.HasPath(candidate,
                        !markup.NamedArguments.TryGetValue("Mode", out var mode) || mode != "OneTime", Compatible);
            });
    }

    internal static void Validate(XamlObjectNode node, INamedTypeSymbol constructedType, BindingContext context,
        WpfNativeResourceLookup? resources = null)
    {
        if (constructedType.TypeArguments.Length != 1) return;
        var argument = constructedType.TypeArguments[0];
        context = SourceScope(node, constructedType, context);
        if (!context.CompiledBindingsAllowed || context.DataType is null) return;
        foreach (var source in Sources(node, constructedType.OriginalDefinition, context))
        {
            if (WpfNativeItemsSourceType.MayRedirectGenericSource(node, constructedType, context, resources, source.PropertyName))
                continue;
            if (WpfNativeItemsSourceType.TypedCollection(source, context) is not { } collection ||
                WpfNativeItemsSourceType.GetItemType(collection, context.Compilation) is not { } item ||
                !Disjoint(item, argument, context.Compilation)) continue;
            var diagnostic = new DiagnosticInfo("TX0249",
                $"'{source.PropertyName}' supplies '{item.ToDisplayString()}' items, but '{constructedType.ToDisplayString()}' expects '{argument.ToDisplayString()}'.",
                context.Document.FilePath, source.Line, source.Column, IsError: true);
            context.Diagnostics.Add(diagnostic);
            context.RecordAttributeValueSpan?.Invoke(diagnostic, source, new TextSpan(0, source.Value.Length));
            return;
        }

        if (WpfNativeItemsSourceType.Infer(node, constructedType, context) is not { } row ||
            WpfNativeItemsSourceType.HasHierarchicalContainers(constructedType, context)) return;
        foreach (var property in node.PropertyElements)
        {
            var propertyContext = context.WithXmlNamespaces(property.XmlNamespaces);
            if (!WpfNativeItemsSourceType.IsInlineItemTemplate(property, node, constructedType, propertyContext, resources) ||
                !WpfNativeTemplateSourceType.IsDirectStockTemplateValue(property, propertyContext)) continue;
            var template = property.ObjectValues[0];
            var scope = propertyContext.WithXmlNamespaces(template.XmlNamespaces);
            var type = TypeResolver.ResolveTypeSymbol(template.XmlNamespace, template.XmlTypeName, template.TypeArguments, scope);
            var declared = template.DataType is { Length: > 0 } dataType
                ? TypeResolver.ResolveTypeToken(dataType, scope)
                : WpfNativeTemplateSourceType.Infer(template, type, scope);
            if (declared is null || !Disjoint(row, declared, context.Compilation)) continue;
            context.Diagnostics.Add(new DiagnosticInfo("TX0249",
                $"The ItemTemplate declares '{declared.ToDisplayString()}', but '{constructedType.ToDisplayString()}' supplies '{row.ToDisplayString()}' items.",
                context.Document.FilePath, template.Line, template.Column, IsError: true));
        }
    }

    // Without a canonical ItemsSource, a single collection of T can supply the row
    // for an inherited ItemsControl.ItemTemplate. Other template properties stay explicit.
    internal static INamedTypeSymbol? InferCustomItems(XamlObjectNode node, INamedTypeSymbol type, BindingContext context,
        out ITypeSymbol? collection)
    {
        collection = null;
        var sources = Sources(node, type.OriginalDefinition, context).Take(2).ToArray();
        if (sources.Length != 1 || HasCollectionElement(node, type.OriginalDefinition, context)) return null;
        collection = WpfNativeItemsSourceType.TypedCollection(sources[0], context);
        return collection is null ? null : WpfNativeItemsSourceType.GetItemType(collection, context.Compilation);
    }

    internal static BindingContext SourceScope(XamlObjectNode node, INamedTypeSymbol? owner, BindingContext context)
    {
        context = context.WithXmlNamespaces(node.XmlNamespaces);
        if (!string.IsNullOrWhiteSpace(node.DataType))
            return context.WithDataType(TypeResolver.ResolveTypeToken(node.DataType!, context) as INamedTypeSymbol);
        // DataContext itself binds to the parent, while ItemsSource binds to the new model.
        if (WpfNativeSnapshotScope.Infer(node, owner, context) is { } snapshot)
            return context.WithDataType(snapshot, snapshotSource: true);
        if (WpfBindingSourceContext.IsContentPresenter(owner, context.Compilation) ||
            node.PropertyAssignments.Any(a => ResetsScope(a.PropertyName, a.XmlNamespace)) ||
            node.PropertyElements.Any(p => ResetsScope(p.PropertyName, p.XmlNamespace)))
            return context.WithDataType(null, MissingDataTypeReason.ScopeBoundary);
        return context;

        bool ResetsScope(string name, string ns) =>
            WpfSemanticBinder.IsDataContextProperty(name, ns, node.XmlNamespace, owner, context) ||
            ns == node.XmlNamespace && name == node.XmlTypeName + ".DataContext";
    }

    private static IEnumerable<XamlPropertyAssignment> Sources(XamlObjectNode node, INamedTypeSymbol definition,
        BindingContext context)
    {
        foreach (var assignment in node.PropertyAssignments)
        {
            if (assignment is not { XmlNamespace.Length: 0, Condition: null, IsAttached: false }) continue;
            var name = assignment.PropertyName;
            if (IsSource(name, node, definition, context))
                yield return assignment;
        }
    }

    private static bool HasCollectionElement(XamlObjectNode node, INamedTypeSymbol definition, BindingContext context)
    {
        foreach (var property in node.PropertyElements)
        {
            var name = property.PropertyName;
            var dot = name.LastIndexOf('.');
            var member = name.Substring(dot + 1);
            if ((dot < 0 && property.XmlNamespace.Length == 0 ||
                 property.XmlNamespace == node.XmlNamespace && name == node.XmlTypeName + "." + member) &&
                IsSource(member, node, definition, context))
                return true;
            if (member == "ItemsSource" && WpfNativeMarkupRewriter.IsCanonicalProperty(name, property.XmlNamespace,
                    node.XmlNamespace, definition, context.WithXmlNamespaces(property.XmlNamespaces),
                    "System.Windows.Controls", "ItemsControl", member, respectExplicitOwner: true))
                return true;
        }
        return false;
    }

    private static bool IsSource(string name, XamlObjectNode node, INamedTypeSymbol definition, BindingContext context) =>
        name == "ItemsSource" && WpfNativeMarkupRewriter.IsCanonicalProperty(name, "", node.XmlNamespace,
            definition, context, "System.Windows.Controls", "ItemsControl", name) ||
        TypeMemberFinder.FindProperty(definition, name) is
            { IsStatic: false, IsIndexer: false, GetMethod.DeclaredAccessibility: Accessibility.Public,
              SetMethod.DeclaredAccessibility: Accessibility.Public } property &&
        IsCollectionOf(property.Type, definition.TypeParameters[0]);

    internal static bool IsCollectionOf(ITypeSymbol type, ITypeParameterSymbol parameter)
    {
        if (type is IArrayTypeSymbol { IsSZArray: true } array)
            return SymbolEqualityComparer.Default.Equals(array.ElementType, parameter);
        if (type is not INamedTypeSymbol named) return false;
        var found = false;
        foreach (var candidate in named.AllInterfaces.Prepend(named))
        {
            if (candidate.OriginalDefinition.SpecialType != SpecialType.System_Collections_Generic_IEnumerable_T) continue;
            if (!SymbolEqualityComparer.Default.Equals(candidate.TypeArguments[0], parameter)) return false;
            found = true;
        }
        return found;
    }

    internal static bool Disjoint(ITypeSymbol source, ITypeSymbol target, Compilation compilation)
    {
        // The template gets the original object. A C# conversion operator or numeric
        // conversion cannot turn that object into an instance of a different row type.
        var conversion = ((CSharpCompilation)compilation).ClassifyConversion(source, target);
        return !conversion.IsIdentity && !conversion.IsReference && !conversion.IsBoxing && !conversion.IsUnboxing;
    }
}
