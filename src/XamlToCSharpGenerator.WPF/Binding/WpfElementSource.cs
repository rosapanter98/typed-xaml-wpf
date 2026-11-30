using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;

namespace XamlToCSharpGenerator.WPF.Binding;

// Resolve names from the same lexical scope WPF uses for explicit source lookup.
internal static class WpfElementSource
{
    internal static bool IsUsed(XamlObjectNode node, BindingContext context)
    {
        context = context.WithXmlNamespaces(node.XmlNamespaces);
        if (node.PropertyAssignments.Any(p => p.Value.IndexOf("ElementName", StringComparison.Ordinal) >= 0 &&
                (WpfExpressionOptions.Parse(p.Value, context)?.ElementName is not null ||
                 WpfCompiledBinding.HasElementName(p.Value, context)))) return true;
        return node.ChildObjects.Any(child => IsUsed(child, context)) ||
            node.PropertyElements.Any(p => p.ObjectValues.Any(child => IsUsed(child, context.WithXmlNamespaces(p.XmlNamespaces))));
    }

    internal static INamedTypeSymbol? Resolve(string name, BindingContext context, out string? error)
    {
        error = null;
        if (!context.NativeElementNamesAllowed)
        {
            error = "ElementName requires a class-backed Native page scope or its direct inline Style; use Binding in deferred or independent namescopes.";
            return null;
        }
        var candidates = new List<(INamedTypeSymbol? Type, bool Conditional)>();
        Walk(context.Document.RootObject, context, false);
        if (candidates.Count != 1 || candidates[0].Type is null || candidates[0].Conditional)
        {
            error = "ElementName '" + name + "' must identify one unconditional named object in this page's lexical namescope.";
            return null;
        }
        return candidates[0].Type;

        void Walk(XamlObjectNode node, BindingContext inherited, bool conditional)
        {
            var scoped = inherited.WithXmlNamespaces(node.XmlNamespaces);
            var type = TypeResolver.ResolveTypeSymbol(node.XmlNamespace, node.XmlTypeName, node.TypeArguments, scoped);
            if (IsBoundary(node, type, scoped) || WpfCompiledBinding.IsDeferredScope(type, scoped)) return;
            // Preserve x:Name versus metadata-proven runtime-name aliases; ordinary CLR Name is data.
            var named = WpfRuntimeNameSemantics.Resolve(node, type, scoped);
            conditional |= node.Condition is not null;
            if (named.Name == name)
                candidates.Add((WpfSemanticBinder.ResolveMemberReceiverType(node, type, scoped),
                    conditional || node.PropertyAssignments.Any(p => p.Condition is not null)));
            foreach (var child in node.ChildObjects) Walk(child, scoped, conditional);
            foreach (var property in node.PropertyElements)
            {
                if (WpfSemanticBinder.IsResourcesProperty(property.PropertyName, property.XmlNamespace,
                        node.XmlNamespace, type, scoped.WithXmlNamespaces(property.XmlNamespaces))) continue;
                foreach (var child in property.ObjectValues)
                    Walk(child, scoped.WithXmlNamespaces(property.XmlNamespaces), conditional || property.Condition is not null);
            }
        }
    }

    internal static bool IsBoundary(XamlObjectNode node, INamedTypeSymbol? type, BindingContext context)
    {
        if (WpfRuntimeNameSemantics.CreatesNameScope(type, context.Compilation)) return true;
        var namescope = context.Compilation.GetTypeByMetadataName("System.Windows.Markup.INameScope");
        var style = context.Compilation.GetTypeByMetadataName("System.Windows.Style");
        var isStyle = type is not null && style is not null && TypeMemberFinder.IsSameOrDerivedFrom(type, style);
        // A canonical inline Style's bindings resolve against its styled element;
        // Native traversal separately proves the FrameworkElement.Style attachment.
        if (!isStyle && type is not null && namescope is not null &&
            (SymbolEqualityComparer.Default.Equals(type, namescope) ||
             type.AllInterfaces.Any(item => SymbolEqualityComparer.Default.Equals(item, namescope)))) return true;
        // WPF's custom namescope contract is an attribute naming an arbitrary property,
        // not a field called NameScopeProperty. Inspect inherited declarations too.
        var attributeType = context.Compilation.GetTypeByMetadataName("System.Windows.Markup.NameScopePropertyAttribute");
        WpfKnownTypeResolver.TryResolve("System.Windows", "NameScope", context.Compilation, out var attachedScopeOwner);
        if (type is not null && TypeMemberFinder.EnumerateInstanceMemberLookupTypes(type)
                .SelectMany(owner => owner.GetAttributes()).Any(IsCustomScopeAttribute))
            return true;

        bool IsCustomScopeAttribute(AttributeData attribute)
        {
            if (attribute.AttributeClass is not { } declared ||
                !(SymbolEqualityComparer.Default.Equals(declared, attributeType) ||
                  attributeType is null && declared.ToDisplayString() == "System.Windows.Markup.NameScopePropertyAttribute"))
                return false;
            // FrameworkElement declares the standard attached NameScope contract.
            // It creates a boundary only when assigned on an actual node.
            var arguments = attribute.ConstructorArguments;
            return arguments.Length != 2 || arguments[0].Value is not string name || name != "NameScope" ||
                arguments[1].Value is not ITypeSymbol owner ||
                !SymbolEqualityComparer.Default.Equals(owner, attachedScopeOwner);
        }
        return node.PropertyAssignments.Any(p => IsNameScope(p.PropertyName, p.XmlNamespace, node.XmlNamespace, context)) ||
            node.PropertyElements.Any(p => IsNameScope(p.PropertyName, p.XmlNamespace, node.XmlNamespace,
                context.WithXmlNamespaces(p.XmlNamespaces)));
    }

    private static bool IsNameScope(string name, string propertyXmlNamespace, string objectXmlNamespace, BindingContext context)
    {
        if (!XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(name, out var ownerToken, out var member) ||
            member != "NameScope") return false;
        var owner = TypeResolver.ResolveOwnerQualifiedTypeSymbol(ownerToken, propertyXmlNamespace, objectXmlNamespace, context);
        if (owner is null || !WpfKnownTypeResolver.TryResolve("System.Windows", "NameScope", context.Compilation,
                out var canonicalOwner) || canonicalOwner is null) return true;
        if (SymbolEqualityComparer.Default.Equals(owner, canonicalOwner)) return true;
        if (!WpfKnownTypeResolver.TryResolve("System.Windows", "DependencyProperty", context.Compilation,
                out var dependencyProperty) || dependencyProperty is null) return true;
        foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(owner))
        {
            var declarations = type.GetMembers("NameScopeProperty");
            if (declarations.IsEmpty) continue;
            var field = declarations.OfType<IFieldSymbol>().FirstOrDefault(candidate => candidate.IsStatic &&
                SymbolEqualityComparer.Default.Equals(candidate.Type, dependencyProperty));
            // A same-spelling CLR member is data. A DP-valued field needs registration proof,
            // including aliases and AddOwner; unknown metadata must not reopen a possible scope.
            if (field is null) return false;
            if (!WpfDependencyPropertyRegistrationResolver.TryResolve(field, context, out var registration, out _))
                return true;
            return registration.Name == "NameScope" && !registration.OwnerTypes.IsDefaultOrEmpty &&
                SymbolEqualityComparer.Default.Equals(registration.OwnerTypes[0], canonicalOwner);
        }
        return false;
    }
}
