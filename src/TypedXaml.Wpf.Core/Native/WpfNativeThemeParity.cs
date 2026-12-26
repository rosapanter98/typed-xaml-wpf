using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>Verifies that theme ResourceDictionaries in the same tx:ThemeGroup declare matching resource keys with compatible types.</summary>
public static class WpfNativeThemeParity
{
    public const string AttributeName = "ThemeGroup";
    public const string DiagnosticId = "TX0242";

    private static readonly (string Namespace, string Name)[] CompatibleResourceFamilies =
    {
        ("System.Windows.Media", "Brush"),
        ("System.Windows.Media.Effects", "Effect"),
        ("System.Windows.Media", "Geometry"),
        ("System.Windows.Media", "ImageSource"),
        ("System.Windows.Media", "Transform"),
        ("System.Windows.Media", "Drawing"),
        ("System.Windows.Media.Animation", "EasingFunctionBase"),
        ("System.Windows.Data", "IValueConverter"),
        ("System.Windows.Data", "IMultiValueConverter"),
        ("System.Windows.Controls", "DataTemplateSelector"),
        ("System.Windows.Controls", "StyleSelector")
    };

    /// <summary>Identifies the Typed XAML theme-group marker attribute assignment.</summary>
    public static bool IsDeclaration(XamlPropertyAssignment assignment) =>
        WpfXmlNamespaces.IsTypedXaml(assignment.XmlNamespace) && assignment.PropertyName == AttributeName;

    /// <summary>Identifies the Typed XAML theme-group XML attribute name.</summary>
    public static bool IsDeclaration(XName name) =>
        name.LocalName == AttributeName && WpfXmlNamespaces.IsTypedXaml(name.NamespaceName);

    /// <summary>Returns the trimmed tx:ThemeGroup name declared on the document root, or null if absent.</summary>
    public static string? GetThemeGroup(XamlDocumentModel document)
    {
        if (document is null || !document.IsValid) return null;
        var marker = document.RootObject.PropertyAssignments.FirstOrDefault(assignment =>
            IsDeclaration(assignment) && assignment.Condition is null);
        if (marker is null) return null;
        var group = marker.Value.Trim();
        return group.Length == 0 ? null : group;
    }

    /// <summary>Analyzes theme parity across all ResourceDictionaries declaring tx:ThemeGroup.</summary>
    public static ImmutableArray<DiagnosticInfo> Analyze(
        IReadOnlyList<XamlDocumentModel> documents,
        Compilation compilation,
        CancellationToken cancellationToken = default) =>
        Analyze(documents, Array.Empty<WpfNativeReferencedResourceDictionary>(), compilation, null, cancellationToken);

    /// <summary>Analyzes theme parity across project and referenced ResourceDictionaries declaring tx:ThemeGroup.</summary>
    public static ImmutableArray<DiagnosticInfo> Analyze(
        IReadOnlyList<XamlDocumentModel> documents,
        IReadOnlyList<WpfNativeReferencedResourceDictionary> referencedResources,
        Compilation compilation,
        ImmutableHashSet<string>? resourceConstants = null,
        CancellationToken cancellationToken = default)
    {
        if (documents is null || documents.Count < 2 || compilation is null)
            return ImmutableArray<DiagnosticInfo>.Empty;

        var grouped = new List<(string GroupName, List<XamlDocumentModel> Documents)>();
        var groupIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var document in documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (GetThemeGroup(document) is not { } groupName) continue;
            var identity = NormalizePath(document.FilePath);
            if (identity.Length != 0 && !seenPaths.Add(groupName + "|" + identity)) continue;

            if (!groupIndex.TryGetValue(groupName, out var index))
            {
                index = grouped.Count;
                groupIndex.Add(groupName, index);
                grouped.Add((groupName, new List<XamlDocumentModel>()));
            }
            grouped[index].Documents.Add(document);
        }

        if (!grouped.Any(group => group.Documents.Count >= 2))
            return ImmutableArray<DiagnosticInfo>.Empty;

        var xmlnsMap = XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation);
        var compatibleFamilies = ResolveCompatibleFamilies(compilation);
        var parser = new MarkupExpressionParser();
        var diagnostics = ImmutableArray.CreateBuilder<DiagnosticInfo>();

        foreach (var (groupName, candidates) in grouped)
        {
            if (candidates.Count < 2) continue;

            var themes = new List<ThemeDictionary>();
            foreach (var document in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var context = new BindingContext(document, compilation, xmlnsMap,
                    ImmutableArray.CreateBuilder<DiagnosticInfo>(), strictMode: false,
                    csharpExpressionsEnabled: false, implicitCSharpExpressionsEnabled: false);
                var lookup = new WpfNativeResourceLookup(context, documents, referencedResources, resourceConstants);
                var rootType = lookup.ResolveType(document.RootObject);
                if (lookup.GetDictionaryKind(rootType) == WpfNativeResourceLookup.DictionaryKind.None)
                    continue;

                var entries = CollectEntries(document, lookup, context, parser, cancellationToken);
                themes.Add(new ThemeDictionary(document, entries));
            }

            if (themes.Count < 2) continue;

            AssignDisplayNames(themes);
            AnalyzeGroup(groupName, themes, compatibleFamilies, diagnostics, cancellationToken);
        }

        return diagnostics.ToImmutable();
    }

    internal static ImmutableArray<DiagnosticInfo> AnalyzeForDocument(
        XamlDocumentModel targetDocument,
        IReadOnlyList<XamlDocumentModel> documents,
        IReadOnlyList<WpfNativeReferencedResourceDictionary> referencedResources,
        Compilation compilation,
        ImmutableHashSet<string>? resourceConstants = null,
        CancellationToken cancellationToken = default)
    {
        if (GetThemeGroup(targetDocument) is not { } groupName || documents is null || documents.Count == 0)
            return ImmutableArray<DiagnosticInfo>.Empty;

        var targetPath = NormalizePath(targetDocument.FilePath);
        var combined = new List<XamlDocumentModel>(documents.Count + 1);
        var replaced = false;
        var hasPeer = false;
        foreach (var document in documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!replaced && string.Equals(NormalizePath(document.FilePath), targetPath, StringComparison.OrdinalIgnoreCase))
            {
                combined.Add(targetDocument);
                replaced = true;
                continue;
            }
            combined.Add(document);
            if (!hasPeer && string.Equals(GetThemeGroup(document), groupName, StringComparison.Ordinal))
                hasPeer = true;
        }
        if (!hasPeer) return ImmutableArray<DiagnosticInfo>.Empty;
        if (!replaced) combined.Add(targetDocument);
        var all = Analyze(combined, referencedResources, compilation, resourceConstants, cancellationToken);
        if (all.IsEmpty) return all;

        var filtered = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        foreach (var diagnostic in all)
        {
            if (string.Equals(NormalizePath(diagnostic.FilePath), targetPath, StringComparison.OrdinalIgnoreCase))
                filtered.Add(diagnostic);
        }
        return filtered.ToImmutable();
    }

    internal static ImmutableHashSet<string>? ParseResourceConstants(string? constantFingerprints)
    {
        if (constantFingerprints is not { Length: > 0 } ||
            constantFingerprints.Length > WpfResourceConstantFingerprint.MaxEntries * 45)
            return null;
        return constantFingerprints.Split(',').ToImmutableHashSet(StringComparer.Ordinal);
    }

    private static void AnalyzeGroup(
        string groupName,
        List<ThemeDictionary> themes,
        ImmutableArray<INamedTypeSymbol> compatibleFamilies,
        ImmutableArray<DiagnosticInfo>.Builder diagnostics,
        CancellationToken cancellationToken)
    {
        var allKeys = new List<ResourceKeyId>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var theme in themes)
        {
            foreach (var key in theme.OrderedKeys)
            {
                if (seenKeys.Add(key.CanonicalId))
                    allKeys.Add(key);
            }
        }

        foreach (var key in allKeys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThemeDictionary? firstDeclaring = null;
            ThemeDictionary? typeBaselineTheme = null;
            KeyedEntry? typeBaselineEntry = null;

            foreach (var theme in themes)
            {
                if (!theme.Entries.TryGetValue(key.CanonicalId, out var entry)) continue;
                firstDeclaring ??= theme;
                if (typeBaselineEntry is null && entry.HasKnownType)
                {
                    typeBaselineTheme = theme;
                    typeBaselineEntry = entry;
                }
            }

            if (firstDeclaring is null) continue;

            foreach (var theme in themes)
            {
                if (!theme.Entries.TryGetValue(key.CanonicalId, out var entry))
                {
                    var message =
                        "Theme dictionary '" + theme.DisplayName + "' in group '" + OnOneLine(groupName) +
                        "' is missing resource key '" + OnOneLine(key.DisplayName) + "' declared in '" +
                        firstDeclaring.DisplayName + "'.";
                    diagnostics.Add(new DiagnosticInfo(DiagnosticId, message, theme.Document.FilePath,
                        theme.Document.RootObject.Line, theme.Document.RootObject.Column, true));
                    continue;
                }

                if (typeBaselineEntry is not null && typeBaselineTheme is not null &&
                    !ReferenceEquals(theme, typeBaselineTheme) && entry.HasKnownType &&
                    !AreTypesCompatible(typeBaselineEntry.TypeSymbol, entry.TypeSymbol, compatibleFamilies))
                {
                    var baselineTypeName = FormatTypeName(typeBaselineEntry.TypeSymbol, entry.TypeSymbol);
                    var currentTypeName = FormatTypeName(entry.TypeSymbol, typeBaselineEntry.TypeSymbol);
                    var locationFile = entry.IsDirect ? entry.Document.FilePath : theme.Document.FilePath;
                    var locationLine = entry.IsDirect ? entry.Entry.Line : theme.Document.RootObject.Line;
                    var locationColumn = entry.IsDirect ? entry.Entry.Column : theme.Document.RootObject.Column;
                    var message =
                        "Resource key '" + OnOneLine(key.DisplayName) + "' has incompatible types across theme group '" +
                        OnOneLine(groupName) + "': '" + baselineTypeName + "' in '" + typeBaselineTheme.DisplayName +
                        "' vs '" + currentTypeName + "' in '" + theme.DisplayName + "'.";
                    diagnostics.Add(new DiagnosticInfo(DiagnosticId, message, locationFile, locationLine, locationColumn, true));
                }
            }
        }
    }

    private static (Dictionary<string, KeyedEntry> Entries, List<ResourceKeyId> OrderedKeys) CollectEntries(
        XamlDocumentModel rootDocument,
        WpfNativeResourceLookup lookup,
        BindingContext rootContext,
        MarkupExpressionParser parser,
        CancellationToken cancellationToken)
    {
        var entries = new Dictionary<string, KeyedEntry>(StringComparer.Ordinal);
        var orderedKeys = new List<ResourceKeyId>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var completed = new Dictionary<string, List<(ResourceKeyId Key, KeyedEntry Entry)>>(StringComparer.OrdinalIgnoreCase);

        foreach (var (key, entry) in CollectDictionary(rootDocument, rootDocument.RootObject, assemblyName: null, isRoot: true))
        {
            if (!entries.ContainsKey(key.CanonicalId))
                orderedKeys.Add(key);
            entries[key.CanonicalId] = entry;
        }
        return (entries, orderedKeys);

        List<(ResourceKeyId Key, KeyedEntry Entry)> CollectDictionary(XamlDocumentModel document, XamlObjectNode dictionary, string? assemblyName, bool isRoot)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (dictionary.Condition is not null) return [];
            var visitKey = (assemblyName ?? "") + "|" + NormalizePath(document.FilePath) + "|" + dictionary.Line + ":" + dictionary.Column;
            if (!isRoot && completed.TryGetValue(visitKey, out var cached))
                return cached;
            if (!visited.Add(visitKey)) return [];
            var collected = new List<(ResourceKeyId Key, KeyedEntry Entry)>();
            try
            {
                if (lookup.TryGetDictionaryLinks(dictionary, out var merged, out var source))
                {
                    if (source is not null &&
                        lookup.TryResolveDictionary(document, assemblyName, source, out var target, out var targetAssembly))
                    {
                        collected.AddRange(CollectDictionary(target, target.RootObject, targetAssembly, isRoot: false));
                    }

                    foreach (var child in merged)
                        collected.AddRange(CollectDictionary(document, child, assemblyName, isRoot: false));
                }

                var seenLocal = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in dictionary.ChildObjects)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.Condition is not null || entry.Key is not { } raw) continue;
                    if (TryReadKey(raw, entry.XmlNamespaces, assemblyName, lookup, rootContext, parser) is not { } key)
                        continue;
                    if (!seenLocal.Add(key.CanonicalId)) continue;

                    var hasKnownType = lookup.TryGetResourceType(entry, assemblyName, out var symbol);
                    collected.Add((key, new KeyedEntry(document, entry, IsDirect: isRoot, hasKnownType, symbol)));
                }
            }
            finally
            {
                visited.Remove(visitKey);
            }
            if (!isRoot)
                completed[visitKey] = collected;
            return collected;
        }
    }

    private static ResourceKeyId? TryReadKey(
        string raw,
        ImmutableDictionary<string, string>? namespaces,
        string? assemblyName,
        WpfNativeResourceLookup lookup,
        BindingContext rootContext,
        MarkupExpressionParser parser)
    {
        var (text, _) = lookup.ReadStringKey(raw, namespaces, assemblyName);
        if (text is not null)
            return new ResourceKeyId("s:" + text, text);

        if (!parser.TryParseMarkupExtension(raw, out var markup))
            return null;

        var qualifiedNamespaces = QualifyNamespaces(namespaces, assemblyName);
        var scoped = rootContext.WithXmlNamespaces(qualifiedNamespaces);

        if (WpfNativeResourceLookup.ReadStaticMember(markup, scoped) is { } staticMember &&
            WpfNativeMarkupRewriter.TryResolveTypeQName(staticMember.Owner, scoped, out _, out _, out var ownerType) &&
            ownerType is not null)
        {
            var constField = ownerType.GetMembers(staticMember.Name)
                .OfType<IFieldSymbol>()
                .FirstOrDefault(field => field.IsConst && field.HasConstantValue && field.ConstantValue is string);
            if (constField?.ConstantValue is string constText)
                return new ResourceKeyId("s:" + constText, constText);

            var canonical = "static:" + ownerType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." + staticMember.Name;
            var display = ownerType.Name + "." + staticMember.Name;
            return new ResourceKeyId(canonical, display);
        }

        if (WpfMarkupExtensionSemantics.Classify(markup.Name, scoped) == XamlMarkupExtensionKind.Type)
        {
            var typeArg = markup.Arguments.FirstOrDefault(argument => !argument.IsNamed || argument.Name == "TypeName").Value;
            if (!string.IsNullOrWhiteSpace(typeArg) &&
                TypeResolver.ResolveTypeToken(XamlQuotedValueSemantics.TrimAndUnquote(typeArg), scoped) is INamedTypeSymbol targetType)
            {
                var canonical = "type:" + targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                var display = "{x:Type " + targetType.Name + "}";
                return new ResourceKeyId(canonical, display);
            }
        }

        return null;
    }

    private static ImmutableDictionary<string, string>? QualifyNamespaces(
        ImmutableDictionary<string, string>? namespaces,
        string? assemblyName)
    {
        if (assemblyName is null || namespaces is null) return namespaces;
        var builder = namespaces.ToBuilder();
        foreach (var pair in namespaces)
        {
            if (pair.Value.StartsWith("clr-namespace:", StringComparison.Ordinal) &&
                pair.Value.IndexOf(";assembly=", StringComparison.OrdinalIgnoreCase) < 0)
                builder[pair.Key] = pair.Value + ";assembly=" + assemblyName;
        }
        return builder.ToImmutable();
    }

    private static ImmutableArray<INamedTypeSymbol> ResolveCompatibleFamilies(Compilation compilation)
    {
        var families = ImmutableArray.CreateBuilder<INamedTypeSymbol>(CompatibleResourceFamilies.Length);
        foreach (var (ns, name) in CompatibleResourceFamilies)
        {
            if (!WpfKnownTypeResolver.TryResolve(ns, name, compilation, out var symbol) || symbol is null)
                symbol = compilation.GetTypeByMetadataName(ns + "." + name);
            if (symbol is not null)
                families.Add(symbol);
        }
        return families.ToImmutable();
    }

    private static bool AreTypesCompatible(
        ITypeSymbol? first,
        ITypeSymbol? second,
        ImmutableArray<INamedTypeSymbol> compatibleFamilies)
    {
        if (first is null && second is null) return true;
        if (first is null) return IsNullableTarget(second!);
        if (second is null) return IsNullableTarget(first);
        if (SymbolEqualityComparer.Default.Equals(first, second)) return true;

        if (first is not INamedTypeSymbol a || second is not INamedTypeSymbol b)
            return false;

        if (TypeMemberFinder.IsSameOrDerivedFrom(a, b) || TypeMemberFinder.IsSameOrDerivedFrom(b, a))
            return true;

        foreach (var family in compatibleFamilies)
        {
            if (family.TypeKind == TypeKind.Interface)
            {
                if (ImplementsInterface(a, family) && ImplementsInterface(b, family))
                    return true;
            }
            else if (TypeMemberFinder.IsSameOrDerivedFrom(a, family) && TypeMemberFinder.IsSameOrDerivedFrom(b, family))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNullableTarget(ITypeSymbol type) =>
        type.IsReferenceType || type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };

    private static bool ImplementsInterface(INamedTypeSymbol type, INamedTypeSymbol targetInterface) =>
        SymbolEqualityComparer.Default.Equals(type, targetInterface) ||
        type.AllInterfaces.Any(implemented => SymbolEqualityComparer.Default.Equals(implemented, targetInterface));

    private static string FormatTypeName(ITypeSymbol? symbol, ITypeSymbol? other)
    {
        if (symbol is null) return "null";
        if (other is not null && string.Equals(symbol.Name, other.Name, StringComparison.Ordinal))
            return symbol.ToDisplayString();
        return symbol.Name;
    }

    private static void AssignDisplayNames(List<ThemeDictionary> themes)
    {
        var nameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var theme in themes)
        {
            var shortName = GetShortFileName(theme.Document);
            nameCounts[shortName] = nameCounts.TryGetValue(shortName, out var count) ? count + 1 : 1;
        }

        foreach (var theme in themes)
        {
            var shortName = GetShortFileName(theme.Document);
            theme.DisplayName = nameCounts[shortName] > 1
                ? OnOneLine(NormalizePath(string.IsNullOrWhiteSpace(theme.Document.TargetPath)
                    ? theme.Document.FilePath
                    : theme.Document.TargetPath))
                : OnOneLine(shortName);
        }
    }

    private static string GetShortFileName(XamlDocumentModel document)
    {
        var path = string.IsNullOrWhiteSpace(document.TargetPath) ? document.FilePath : document.TargetPath;
        if (string.IsNullOrWhiteSpace(path)) return "<unknown>";
        var normalized = path.Replace('\\', '/');
        var slash = normalized.LastIndexOf('/');
        return slash >= 0 && slash < normalized.Length - 1 ? normalized.Substring(slash + 1) : normalized;
    }

    private static string NormalizePath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty : path!.Replace('\\', '/');

    private static string OnOneLine(string text) => text.Replace("\r", "\\r").Replace("\n", "\\n");

    private readonly record struct ResourceKeyId(string CanonicalId, string DisplayName);

    private sealed record KeyedEntry(
        XamlDocumentModel Document,
        XamlObjectNode Entry,
        bool IsDirect,
        bool HasKnownType,
        ITypeSymbol? TypeSymbol);

    private sealed class ThemeDictionary
    {
        internal ThemeDictionary(XamlDocumentModel document, (Dictionary<string, KeyedEntry> Entries, List<ResourceKeyId> OrderedKeys) collected)
        {
            Document = document;
            Entries = collected.Entries;
            OrderedKeys = collected.OrderedKeys;
            DisplayName = string.Empty;
        }

        internal XamlDocumentModel Document { get; }
        internal Dictionary<string, KeyedEntry> Entries { get; }
        internal List<ResourceKeyId> OrderedKeys { get; }
        internal string DisplayName { get; set; }
    }
}
