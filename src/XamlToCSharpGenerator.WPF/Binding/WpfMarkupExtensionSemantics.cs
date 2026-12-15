using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Binding;

internal static class WpfMarkupExtensionSemantics
{
    private static readonly ConditionalWeakTable<Compilation, SelectionCache> Selections = new();

    // Stock WPF decides whether an XML attribute is markup before trimming whitespace.
    internal static bool IsMarkupAttribute(string value) =>
        value.StartsWith("{", StringComparison.Ordinal) && !value.StartsWith("{}", StringComparison.Ordinal);

    // Resolve the authored head without rewriting the value. Editor spans and
    // source mapping must continue to address the original XML, including escapes.
    internal static bool IsImplicitExtension(string name, string? attribute, BindingContext context) =>
        context.ImplicitExtensions && attribute is not null && IsMarkupAttribute(attribute) &&
        WpfNativeXamlDiscovery.IsImplicitExtensionName(name) &&
        context.XmlNamespaces.TryGetValue(string.Empty, out var uri) && uri == WpfXmlNamespaces.Presentation &&
        !ResolveCustom(name, context).Found;

    // The colorizer has XML namespace scope but no bound element. Respect the same
    // project opt-in and mapped extension precedence without binding an entire page.
    internal static bool IsImplicitExtension(string name, string? defaultNamespace, Compilation compilation) =>
        defaultNamespace == WpfXmlNamespaces.Presentation && WpfNativeXamlDiscovery.IsImplicitExtensionName(name) &&
        !Selections.GetValue(compilation, static c => new SelectionCache(c))
            .Resolve(XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation), WpfXmlNamespaces.Presentation, name).Found;

    internal readonly struct Resolution
    {
        internal Resolution(INamedTypeSymbol? type, string? error = null) { Type = type; Error = error; }
        internal INamedTypeSymbol? Type { get; }
        internal string? Error { get; }
        internal bool Found => Type is not null || Error is not null;
    }

    // Cache type selection, not authored aliases, source locations or diagnostics.
    private readonly struct Selection
    {
        internal Selection(INamedTypeSymbol? type, XamlMarkupExtensionKind kind = XamlMarkupExtensionKind.Unknown,
            string? ambiguity = null) { Type = type; Kind = kind; Ambiguity = ambiguity; }
        internal INamedTypeSymbol? Type { get; }
        internal XamlMarkupExtensionKind Kind { get; }
        internal string? Ambiguity { get; }
        internal bool Found => Type is not null || Ambiguity is not null;
    }

    private sealed class SelectionCache
    {
        private readonly Compilation compilation;
        private readonly ConcurrentDictionary<(XmlnsDefinitionCacheEntry Map, string Uri, string Name), Selection> selections = new();
        private readonly Func<(XmlnsDefinitionCacheEntry Map, string Uri, string Name), Selection> lookup;

        internal SelectionCache(Compilation compilation) { this.compilation = compilation; lookup = Lookup; }
        internal Selection Resolve(XmlnsDefinitionCacheEntry map, string uri, string name) =>
            selections.GetOrAdd((map, uri, name), lookup);
        private Selection Lookup((XmlnsDefinitionCacheEntry Map, string Uri, string Name) key) =>
            SelectType(key.Uri, key.Name, compilation, key.Map);
    }

    internal static XamlMarkupExtensionKind Classify(string name, BindingContext context)
    {
        if (!TryGetXmlName(name, context, out var xmlNamespace, out var localName, out var qualified))
            return XamlMarkupExtensionKind.Unknown;
        var kind = XamlMarkupExtensionNameSemantics.Classify(name);
        if (xmlNamespace == WpfXmlNamespaces.Xaml || xmlNamespace == "http://schemas.microsoft.com/winfx/2009/xaml")
            return kind is XamlMarkupExtensionKind.Binding or XamlMarkupExtensionKind.StaticResource or
                XamlMarkupExtensionKind.DynamicResource or XamlMarkupExtensionKind.TemplateBinding or
                XamlMarkupExtensionKind.RelativeSource ? XamlMarkupExtensionKind.Unknown : kind;
        if (kind == XamlMarkupExtensionKind.CSharp && xmlNamespace == WpfXmlNamespaces.Presentation)
            return kind;

        if (IsWpfExtensionKind(kind))
        {
            var selection = GetSelection(xmlNamespace, localName, context);
            if (selection.Found) return selection.Kind;
            // Preserve the compiler's unprefixed language shorthand only when
            // no mapped type or ambiguity has claimed the token.
            if (xmlNamespace == WpfXmlNamespaces.Presentation && !qualified &&
                kind is XamlMarkupExtensionKind.Type or XamlMarkupExtensionKind.Static or
                    XamlMarkupExtensionKind.Null or XamlMarkupExtensionKind.Array)
                return kind;
            return XamlMarkupExtensionKind.Unknown;
        }

        return xmlNamespace == WpfXmlNamespaces.Presentation && !qualified ? kind : XamlMarkupExtensionKind.Unknown;
    }

    internal static Resolution ResolveCustom(string name, BindingContext context) =>
        ResolveCustomInMap(name, context, context.XmlnsMap);

    internal static Resolution ResolveCustomInMap(string name, BindingContext context, XmlnsDefinitionCacheEntry map)
    {
        if (!TryGetXmlName(name, context, out var xmlNamespace, out var localName, out _)) return default;
        var selection = GetSelection(xmlNamespace, localName, context, map);
        return selection.Ambiguity is { } details
            ? new Resolution(null, "Ambiguous markup extension '" + name + "': " + details + ".")
            : new Resolution(selection.Type);
    }

    // Object elements can spell a stock extension without its Extension suffix.
    internal static INamedTypeSymbol? ResolveObjectExtension(XamlObjectNode node, BindingContext context) =>
        GetSelection(node.XmlNamespace, node.XmlTypeName, context).Type;

    private static Selection GetSelection(string xmlNamespace, string localName, BindingContext context,
        XmlnsDefinitionCacheEntry? map = null) =>
        Selections.GetValue(context.Compilation, static c => new SelectionCache(c))
            .Resolve(map ?? context.XmlnsMap, xmlNamespace, localName);

    private static Selection SelectType(string xmlNamespace, string localName, Compilation compilation,
        XmlnsDefinitionCacheEntry xmlnsMap)
    {
        if (!WpfKnownTypeResolver.TryResolve("System.Windows.Markup", "MarkupExtension", compilation, out var extensionBase))
            extensionBase = compilation.GetTypeByMetadataName("System.Windows.Markup.MarkupExtension");
        else if (extensionBase is null)
            return CanonicalAmbiguity("MarkupExtension");
        if (extensionBase is null) return default;

        // Compiled WPF tries the literal suffixed candidate, then the literal
        // authored name, even when that name already ends in Extension.
        var preferred = FindTypes(xmlNamespace, localName + "Extension", compilation, xmlnsMap, out var ambiguous);
        if (ambiguous) return CanonicalAmbiguity(localName + "Extension");
        if (preferred.Any(type => TypeMemberFinder.IsSameOrDerivedFrom(type, extensionBase)))
            return SelectCandidate(preferred, compilation);

        var fallback = FindTypes(xmlNamespace, localName, compilation, xmlnsMap, out ambiguous);
        if (ambiguous) return CanonicalAmbiguity(localName);
        var eligible = fallback.Any(type => TypeMemberFinder.IsSameOrDerivedFrom(type, extensionBase));
        if (!eligible && (preferred.Count > 0 || fallback.Count > 0) &&
            localName.EndsWith("Extension", StringComparison.Ordinal))
        {
            // Existing shorthand also admits an ordinary FooExtension object
            // when Foo is an extension. This is eligibility only: Foo must never
            // replace either of the two actual type candidates above.
            var baseName = localName.Substring(0, localName.Length - "Extension".Length);
            var marker = FindTypes(xmlNamespace, baseName, compilation, xmlnsMap, out ambiguous);
            if (ambiguous) return CanonicalAmbiguity(baseName);
            eligible = marker.Any(type => TypeMemberFinder.IsSameOrDerivedFrom(type, extensionBase));
        }
        // Ordinary mapped classes alone must not capture model expressions.
        if (!eligible) return default;
        return SelectCandidate(preferred.Count > 0 ? preferred : fallback, compilation);
    }

    private static Selection SelectCandidate(List<INamedTypeSymbol> candidates, Compilation compilation)
    {
        if (candidates.Count == 0) return default;
        if (candidates.Count > 1)
        {
            var names = candidates.Select(type => type.ToDisplayString() + ", " + type.ContainingAssembly.Name)
                .OrderBy(value => value, StringComparer.Ordinal);
            return new Selection(null, ambiguity: string.Join("; ", names));
        }
        var type = candidates[0];
        return new Selection(type, GetKnownKind(type, compilation));
    }

    private static Selection CanonicalAmbiguity(string name) =>
        new(null, ambiguity: "conflicting target framework definitions for '" + name + "'");

    private static bool IsWpfExtensionKind(XamlMarkupExtensionKind kind) => kind is
        XamlMarkupExtensionKind.Binding or XamlMarkupExtensionKind.StaticResource or
        XamlMarkupExtensionKind.DynamicResource or XamlMarkupExtensionKind.TemplateBinding or
        XamlMarkupExtensionKind.RelativeSource or XamlMarkupExtensionKind.Type or
        XamlMarkupExtensionKind.Static or XamlMarkupExtensionKind.Null or XamlMarkupExtensionKind.Array;

    private static XamlMarkupExtensionKind GetKnownKind(INamedTypeSymbol type, Compilation compilation)
    {
        var kind = type.ToDisplayString() switch
        {
            "System.Windows.Data.Binding" => XamlMarkupExtensionKind.Binding,
            "System.Windows.StaticResourceExtension" => XamlMarkupExtensionKind.StaticResource,
            "System.Windows.DynamicResourceExtension" => XamlMarkupExtensionKind.DynamicResource,
            "System.Windows.TemplateBindingExtension" => XamlMarkupExtensionKind.TemplateBinding,
            "System.Windows.Data.RelativeSource" => XamlMarkupExtensionKind.RelativeSource,
            "System.Windows.Markup.TypeExtension" => XamlMarkupExtensionKind.Type,
            "System.Windows.Markup.StaticExtension" => XamlMarkupExtensionKind.Static,
            "System.Windows.Markup.NullExtension" => XamlMarkupExtensionKind.Null,
            "System.Windows.Markup.ArrayExtension" => XamlMarkupExtensionKind.Array,
            _ => XamlMarkupExtensionKind.Unknown
        };
        return kind != XamlMarkupExtensionKind.Unknown &&
            WpfKnownTypeResolver.TryResolve(type.ContainingNamespace.ToDisplayString(), type.MetadataName, compilation, out var known) &&
            SymbolEqualityComparer.Default.Equals(known, type) ? kind : XamlMarkupExtensionKind.Unknown;
    }

    internal static bool IsQualifiedName(string name)
        => XamlTokenSplitSemantics.TrySplitAtFirstSeparator(name, ':', out var prefix, out var local) &&
            IsXmlNamePart(prefix) && IsXmlNamePart(local);

    private static bool IsXmlNamePart(string value)
    {
        try { XmlConvert.VerifyNCName(value); return true; }
        catch (XmlException) { return false; }
    }

    private static bool TryGetXmlName(string name, BindingContext context, out string xmlNamespace,
        out string localName, out bool qualified)
    {
        qualified = XamlTokenSplitSemantics.TrySplitAtFirstSeparator(name, ':', out var prefix, out localName);
        if (!qualified) { prefix = string.Empty; localName = name; }
        xmlNamespace = string.Empty;
        return IsXmlNamePart(localName) && (!qualified || IsXmlNamePart(prefix)) &&
            context.XmlNamespaces.TryGetValue(prefix, out xmlNamespace!);
    }

    private static List<INamedTypeSymbol> FindTypes(string xmlNamespace, string name, Compilation compilation,
        XmlnsDefinitionCacheEntry xmlnsMap, out bool ambiguous)
    {
        ambiguous = false;
        var types = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        if (string.IsNullOrEmpty(name)) return types.ToList();
        if (XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(xmlNamespace, out var clrNamespace, out var assembly))
        {
            if (WpfKnownTypeResolver.TryResolve(clrNamespace, name, compilation, out var known))
            {
                ambiguous = known is null;
                if (known is not null) types.Add(known);
                return types.ToList();
            }
            Add(clrNamespace, assembly ?? compilation.Assembly.Name);
        }
        else if (xmlnsMap.TryGetNamespaces(xmlNamespace, out var mappings))
        {
            if (WpfKnownTypeResolver.TryResolve(mappings, name, compilation, out var known))
            {
                ambiguous = known is null;
                if (known is not null) types.Add(known);
                return types.ToList();
            }
            foreach (var mapping in mappings) Add(mapping.ClrNamespace, mapping.AssemblyName ?? mapping.DeclaringAssemblyName);
        }
        return types.ToList();

        void Add(string clrNamespaceName, string? assemblyName)
        {
            var metadataName = string.IsNullOrEmpty(clrNamespaceName) ? name : clrNamespaceName + "." + name;
            foreach (var candidateAssembly in xmlnsMap.EnumerateAssemblies(compilation))
            {
                if (assemblyName is not null && !string.Equals(candidateAssembly.Name, assemblyName, StringComparison.OrdinalIgnoreCase))
                    continue;
                var type = candidateAssembly.GetTypeByMetadataName(metadataName) ?? candidateAssembly.ResolveForwardedType(metadataName);
                if (type is not null) types.Add(type);
            }
        }
    }
}
