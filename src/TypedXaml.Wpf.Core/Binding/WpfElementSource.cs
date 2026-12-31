using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Binding;

// Resolve names from the same lexical scope WPF uses for explicit source lookup.
internal static class WpfElementSource
{
    internal static bool IsLabelTarget(string xmlNamespace, string name) =>
        name == "Label.For" && WpfXmlNamespaces.IsTypedXaml(xmlNamespace);

    internal static bool IsUsed(XamlObjectNode node, BindingContext context)
    {
        context = context.WithXmlNamespaces(node.XmlNamespaces);
        if (node.PropertyAssignments.Any(property => IsLabelTarget(property.XmlNamespace, property.PropertyName) ||
            WpfXmlNamespaces.IsTypedXaml(property.XmlNamespace) && property.PropertyName is "Form.ValidationSummary" or "Button.FocusFirstError" ||
            NeedsElementScope(property.Value, context))) return true;
        return node.ChildObjects.Any(child => IsUsed(child, context)) ||
            node.PropertyElements.Any(p => p.ObjectValues.Any(child => IsUsed(child, context.WithXmlNamespaces(p.XmlNamespaces))));
    }

    private static bool NeedsElementScope(string value, BindingContext context)
    {
        if (context.CSharpExpressionsEnabled)
        {
            var raw = value.Trim();
            if (raw.Length > 2 && raw[0] == '{' && raw[raw.Length - 1] == '}')
            {
                var start = 1;
                while (char.IsWhiteSpace(raw[start])) start++;
                if (raw[start] == '=' || WpfExpressionOptions.IsMarker(raw, context)) return true;
            }
        }

        if (value.IndexOf("ElementName", StringComparison.Ordinal) >= 0)
            return WpfExpressionOptions.Parse(value, context)?.ElementName is not null ||
                WpfCompiledBinding.HasElementName(value, context);
        return value.IndexOf('#') > 0 && value.TrimStart().StartsWith("{", StringComparison.Ordinal) &&
            WpfCompiledBinding.HasElementName(value, context);
    }

    internal static bool TrySplitPath(string path, out string name, out string memberPath)
    {
        name = memberPath = string.Empty;
        var dot = path.IndexOf('.');
        if (dot <= 1 || dot == path.Length - 1 || path[0] != '#') return false;
        name = path.Substring(1, dot - 1);
        if (!SyntaxFacts.IsValidIdentifier(name)) return false;
        memberPath = path.Substring(dot + 1);
        return true;
    }

    internal static void CompleteName(string path, BindingContext context)
    {
        if (context.NativePathQuery is not { ProbeMember: { } marker, Members: { } members } query ||
            !context.NativeElementNamesAllowed || context.NativeElementNames is not { } scope ||
            path != "#" + marker && !path.StartsWith("#" + marker + ".", StringComparison.Ordinal)) return;

        foreach (var candidate in scope.Names)
            if (candidate.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) &&
                SyntaxFacts.IsValidIdentifier(candidate) && Resolve(candidate, context, out _) is not null)
                members.Add(candidate);
    }

    internal static INamedTypeSymbol? Resolve(string name, BindingContext context, out string? error) =>
        Resolve(name, context, out _, out error);

    internal static INamedTypeSymbol? Resolve(string name, BindingContext context, out bool isExactType, out string? error)
    {
        isExactType = false;
        if (!context.NativeElementNamesAllowed)
        {
            error = "ElementName requires a class-backed Native page scope or its direct inline Style; use Binding in deferred or independent namescopes.";
            return null;
        }

        if (TryResolveDirect(name, context, out var type, out isExactType, out error)) return type;
        error = InvalidName(name);
        return null;
    }

    internal static bool TryResolveDirect(string name, BindingContext context, out INamedTypeSymbol? type, out string? error) =>
        TryResolveDirect(name, context, out type, out _, out error);

    private static bool TryResolveDirect(string name, BindingContext context, out INamedTypeSymbol? type,
        out bool isExactType, out string? error)
    {
        type = null;
        error = null;
        isExactType = false;
        if (context.NativeElementNames is not { } scope || !scope.TryGetType(name, out var named)) return false;
        (type, isExactType) = (named.Type, named.IsExactType);
        if (type is null) error = InvalidName(name);
        return true;
    }

    private static string InvalidName(string name) =>
        "ElementName '" + name + "' must identify one unconditional named object in this page's lexical namescope.";

    internal sealed class PageScope
    {
        internal readonly record struct Entry(INamedTypeSymbol? Type, bool IsExactType, XamlNameDeclaration? Declaration);
        private readonly Lazy<Dictionary<string, Entry>> names;

        internal PageScope(BindingContext context, bool genericChildren) =>
            names = new Lazy<Dictionary<string, Entry>>(() => BuildNameIndex(context, genericChildren));

        internal IEnumerable<string> Names => names.Value.Keys;

        internal bool TryGetType(string name, out Entry entry) => names.Value.TryGetValue(name, out entry);

        private static Dictionary<string, Entry> BuildNameIndex(BindingContext context, bool genericChildren)
        {
            var result = new Dictionary<string, Entry>(StringComparer.Ordinal);
            VisitPageScope(context, (node, type, nodeContext, conditional) =>
            {
                // Runtime-name metadata distinguishes Name aliases from ordinary CLR data.
                if (WpfRuntimeNameSemantics.Resolve(node, type, nodeContext).Name is { } name)
                {
                    var receiver = result.ContainsKey(name) || conditional || node.FactoryMethod is not null ||
                        node.PropertyAssignments.Any(property => property.Condition is not null)
                        ? null : WpfSemanticBinder.ResolveMemberReceiverType(node, type, nodeContext);
                    // The caller can supply a subclass as a page's code-behind root.
                    result[name] = new Entry(receiver, receiver is not null && !ReferenceEquals(node, context.Document.RootObject),
                        node.NameDeclaration?.Name == name ? node.NameDeclaration : null);
                }

                return true;
            }, genericChildren);
            return result;
        }
    }

    internal static void VisitPageScope(BindingContext context,
        Func<XamlObjectNode, INamedTypeSymbol?, BindingContext, bool, bool> visit, bool genericChildren = false)
    {
        Walk(context.Document.RootObject, context, false);

        void Walk(XamlObjectNode node, BindingContext inherited, bool conditional)
        {
            var scoped = inherited.WithXmlNamespaces(node.XmlNamespaces);
            var type = genericChildren && WpfNativeGenericTypes.HasDirective(node)
                ? WpfNativeGenericTypes.Resolve(node, scoped)
                : TypeResolver.ResolveTypeSymbol(node.XmlNamespace, node.XmlTypeName, node.TypeArguments, scoped);
            if (IsBoundary(node, type, scoped) || WpfCompiledBinding.IsDeferredScope(type, scoped)) return;
            // A forward ElementName reference can precede an inferred control.
            // Propagate its lexical source only on pages using generic children.
            if (genericChildren && type is not null) scoped = WpfNativeGenericInference.SourceScope(node, type, scoped);
            var receiver = WpfSemanticBinder.ResolveMemberReceiverType(node, type, scoped);
            if (!SymbolEqualityComparer.Default.Equals(receiver, type) &&
                (type is null || receiver is null || !TypeMemberFinder.IsSameOrDerivedFrom(receiver, type) ||
                 IsBoundary(node, receiver, scoped))) return;

            conditional |= node.Condition is not null;
            if (!visit(node, type, scoped, conditional)) return;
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
