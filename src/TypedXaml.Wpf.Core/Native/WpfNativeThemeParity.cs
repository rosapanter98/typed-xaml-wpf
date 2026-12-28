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
        CancellationToken cancellationToken = default) =>
        AnalyzeCore(documents, referencedResources, compilation, resourceConstants, cancellationToken, targetGroup: null);

    private static ImmutableArray<DiagnosticInfo> AnalyzeCore(
        IReadOnlyList<XamlDocumentModel> documents,
        IReadOnlyList<WpfNativeReferencedResourceDictionary> referencedResources,
        Compilation compilation,
        ImmutableHashSet<string>? resourceConstants,
        CancellationToken cancellationToken,
        string? targetGroup)
    {
        if (documents is null || documents.Count < 2 || compilation is null)
            return ImmutableArray<DiagnosticInfo>.Empty;

        var grouped = new List<(string GroupName, List<XamlDocumentModel> Documents)>();
        var groupIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var document in documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (GetThemeGroup(document) is not { } groupName || targetGroup is not null && groupName != targetGroup)
                continue;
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
        // A page only reports diagnostics for its own group. Retain the full
        // document list for merged dictionaries, including other groups.
        var all = AnalyzeCore(combined, referencedResources, compilation, resourceConstants, cancellationToken, groupName);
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
        var seenKeys = new HashSet<KeyIdentity>();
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
                if (entry.HasKnownType && (typeBaselineEntry is null ||
                    (typeBaselineEntry.TypeSymbol is null && entry.TypeSymbol is not null)))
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

    private static (Dictionary<KeyIdentity, KeyedEntry> Entries, List<ResourceKeyId> OrderedKeys) CollectEntries(
        XamlDocumentModel rootDocument,
        WpfNativeResourceLookup lookup,
        BindingContext rootContext,
        MarkupExpressionParser parser,
        CancellationToken cancellationToken)
    {
        var entries = new Dictionary<KeyIdentity, KeyedEntry>();
        var orderedKeys = new List<ResourceKeyId>();
        var visitedPrimary = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visitedMerges = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectDictionary(rootDocument, rootDocument.RootObject, assemblyName: null);
        return (entries, orderedKeys);

        // Walk in WPF lookup order. The first occurrence wins, so a repeated
        // merge (including a diamond of Source links) never needs to be expanded twice.
        void CollectDictionary(XamlDocumentModel document, XamlObjectNode dictionary, string? assemblyName,
            bool primary = true, bool merges = true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (dictionary.Condition is not null) return;
            var visitKey = (assemblyName ?? "") + "|" + NormalizePath(document.FilePath) + "|" +
                NormalizePath(document.TargetPath) + "|" + dictionary.Line + ":" + dictionary.Column;
            primary = primary && visitedPrimary.Add(visitKey);
            merges = merges && visitedMerges.Add(visitKey);
            if (!primary && !merges) return;

            if (primary)
            {
                var isRoot = ReferenceEquals(dictionary, rootDocument.RootObject);
                foreach (var entry in dictionary.ChildObjects)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.Condition is not null) continue;
                    var hasKnownType = lookup.TryGetResourceType(entry, assemblyName, out var symbol);
                    var candidate = entry.Key is { } raw
                        ? TryReadKey(raw, entry.XmlNamespaces, assemblyName, lookup, rootContext, parser)
                        : hasKnownType && symbol is INamedTypeSymbol type
                            ? TryReadImplicitKey(entry, type, assemblyName, lookup, rootContext, parser)
                            : null;
                    if (candidate is not { } key || entries.ContainsKey(key.CanonicalId)) continue;
                    orderedKeys.Add(key);
                    entries.Add(key.CanonicalId, new KeyedEntry(document, entry, isRoot, hasKnownType, symbol));
                }
            }

            if (!lookup.TryGetDictionaryLinks(dictionary, out var merged, out var source)) return;
            if (source is not null &&
                lookup.TryResolveDictionary(document, assemblyName, source, out var target, out var targetAssembly))
            {
                // Appended merges sit between the sourced primary and its merges.
                if (!merges || merged.IsEmpty)
                {
                    CollectDictionary(target, target.RootObject, targetAssembly, primary, merges);
                    return;
                }
                if (primary)
                    CollectDictionary(target, target.RootObject, targetAssembly, merges: false);
                CollectMerged();
                CollectDictionary(target, target.RootObject, targetAssembly, primary: false);
            }
            else if (merges)
            {
                CollectMerged();
            }

            void CollectMerged()
            {
                for (var i = merged.Length - 1; i >= 0; i--)
                    CollectDictionary(document, merged[i], assemblyName);
            }
        }
    }

    private static ResourceKeyId? TryReadImplicitKey(
        XamlObjectNode entry, INamedTypeSymbol type, string? assemblyName,
        WpfNativeResourceLookup lookup, BindingContext rootContext, MarkupExpressionParser parser)
    {
        // Infer only the stock dictionary-key properties. A custom template may
        // supply a different key (e.g. ItemContainerTemplateKey).
        if (type.Name is not ("Style" or "DataTemplate" or "HierarchicalDataTemplate") ||
            !IsStockType(type, rootContext) ||
            entry.ChildObjects.Any(child => child.XmlNamespace == WpfXmlNamespaces.Xaml && child.XmlTypeName == "Key"))
            return null;

        entry = WpfNativeCompactStyles.NormalizeOwner(entry, implicitProperties: false);
        var context = rootContext.WithXmlNamespaces(QualifyNamespaces(entry.XmlNamespaces, assemblyName));
        // Property and object nodes carry a complete namespace snapshot. Keep any
        // private clr-namespace mappings relative to the dictionary's assembly.
        if (assemblyName is not null && !entry.PropertyElements.IsDefaultOrEmpty)
            entry = entry with
            {
                PropertyElements = entry.PropertyElements.Select(property => property with
                {
                    XmlNamespaces = QualifyNamespaces(property.XmlNamespaces, assemblyName),
                    ObjectValues = property.ObjectValues.Select(value => value with
                    {
                        XmlNamespaces = QualifyNamespaces(value.XmlNamespaces, assemblyName)
                    }).ToImmutableArray()
                }).ToImmutableArray()
            };

        if (type.Name == "Style")
        {
            var target = WpfNativeMarkupRewriter.ResolveTargetType(entry, type, context, "System.Windows", "Style");
            return target is null ? null : TypeKey(target);
        }

        // WPF DataType is an object. A bare attribute value names XML data, even
        // if the same spelling also names a CLR type. x:DataType is a compiler hint.
        var attributes = entry.PropertyAssignments.Where(a => IsDataType(a.PropertyName, a.XmlNamespace, context)).ToArray();
        var properties = entry.PropertyElements.Where(p => IsDataType(p.PropertyName, p.XmlNamespace,
            context.WithXmlNamespaces(p.XmlNamespaces))).ToArray();
        if (attributes.Length + properties.Length != 1) return null;
        if (attributes.Length == 1)
            return attributes[0].Condition is null
                ? TryReadKey(attributes[0].Value, entry.XmlNamespaces, assemblyName, lookup, rootContext, parser, template: true)
                : null;
        var property = properties[0];
        if (property.Condition is not null || !property.Attributes.IsDefaultOrEmpty) return null;
        if (property.ObjectValues.IsDefaultOrEmpty && property.TextContent is { Length: > 0 } name)
            return StringKey(name, template: true);
        var model = WpfNativeTemplateSourceType.Infer(entry.DataType is null ? entry : entry with { DataType = null }, type, context);
        return model is null ? null : TypeKey(model, template: true);

        bool IsDataType(string name, string ns, BindingContext scope) =>
            WpfNativeMarkupRewriter.IsCanonicalProperty(name, ns, entry.XmlNamespace, type, scope,
                "System.Windows", "DataTemplate", "DataType", respectExplicitOwner: true);
    }

    private static bool IsStockType(INamedTypeSymbol type, BindingContext context) =>
        WpfKnownTypeResolver.TryResolve("System.Windows", type.Name, context.Compilation, out var stock) &&
        SymbolEqualityComparer.Default.Equals(type, stock);

    private static string TypeIdentity(INamedTypeSymbol type) =>
        type.ContainingAssembly.Identity + "|" + type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    private static ResourceKeyId StringKey(string text, bool template) =>
        template ? new(new("template:s", text), "DataTemplateKey(\"" + text + "\")") : new(new("s", text), text);

    private static ResourceKeyId TypeKey(INamedTypeSymbol type, bool template = false)
    {
        var display = "{x:Type " + type.Name + "}";
        return new ResourceKeyId(new KeyIdentity(template ? "template:type" : "type", TypeIdentity(type)),
            template ? "DataTemplateKey(" + display + ")" : display);
    }

    private static ResourceKeyId? TryReadKey(
        string raw,
        ImmutableDictionary<string, string>? namespaces,
        string? assemblyName,
        WpfNativeResourceLookup lookup,
        BindingContext rootContext,
        MarkupExpressionParser parser,
        bool template = false)
    {
        var (text, _) = lookup.ReadStringKey(raw, namespaces, assemblyName);
        if (text is not null)
            return StringKey(text, template);

        if (!parser.TryParseMarkupExtension(raw, out var markup))
            return null;

        var qualifiedNamespaces = QualifyNamespaces(namespaces, assemblyName);
        var scoped = rootContext.WithXmlNamespaces(qualifiedNamespaces);

        if (WpfNativeResourceLookup.ReadStaticMember(markup, scoped) is { } staticMember &&
            WpfNativeMarkupRewriter.TryResolveTypeQName(staticMember.Owner, scoped, out _, out _, out var ownerType) &&
            ownerType is not null)
        {
            var member = FindStaticMember(ownerType, staticMember.Name);
            if (member is IFieldSymbol { ConstantValue: string constText })
                return StringKey(constText, template);
            if (template) return null;

            var display = ownerType.Name + "." + staticMember.Name;
            // Enum aliases have equal keys. Roslyn boxes the underlying number,
            // so retain its declared type to distinguish different enums and integers.
            if (member is IFieldSymbol { ConstantValue: { } value, Type: INamedTypeSymbol valueType })
                return new ResourceKeyId(new KeyIdentity("constant:" + TypeIdentity(valueType), value), display);
            var declaringType = member?.ContainingType ?? ownerType;
            return new ResourceKeyId(new KeyIdentity("static:" + TypeIdentity(declaringType), staticMember.Name), display);
        }

        if (WpfMarkupExtensionSemantics.Classify(markup.Name, scoped) == XamlMarkupExtensionKind.Type)
        {
            var target = WpfNativeMarkupRewriter.ResolveTypeValue(raw, scoped);
            return target is null ? null : TypeKey(target, template);
        }

        if (!template && markup.Arguments.Length == 1 && markup.Arguments[0] is not { IsNamed: true, Name: not "DataType" } &&
            WpfNativeMarkupRewriter.TryResolveTypeQName(markup.Name, scoped, out _, out _, out var extension) &&
            extension is { Name: "DataTemplateKey" } && IsStockType(extension, scoped))
        {
            var arg = markup.Arguments[0];
            if (arg.RawValue is { } rawArg && XamlQuotedValueSemantics.IsWrapped(rawArg.Trim()))
                return StringKey(arg.Value, template: true);
            return TryReadKey(XamlQuotedValueSemantics.TrimAndUnquote(arg.Value), namespaces,
                assemblyName, lookup, rootContext, parser, template: true);
        }

        return null;
    }

    private static ISymbol? FindStaticMember(INamedTypeSymbol owner, string name)
    {
        // WPF's x:Static searches public fields throughout the hierarchy before
        // trying properties. A derived property does not hide an inherited field.
        IPropertySymbol? property = null;
        for (var type = owner; type is not null; type = type.BaseType)
        {
            foreach (var member in type.GetMembers(name))
            {
                if (!member.IsStatic || member.DeclaredAccessibility != Accessibility.Public) continue;
                if (member is IFieldSymbol field) return field;
                if (member is IPropertySymbol { GetMethod.DeclaredAccessibility: Accessibility.Public } candidate)
                    property ??= candidate;
            }
        }
        return property;
    }

    private static ImmutableDictionary<string, string>? QualifyNamespaces(
        ImmutableDictionary<string, string>? namespaces,
        string? assemblyName)
    {
        if (assemblyName is null || namespaces is null) return namespaces;
        var builder = namespaces.ToBuilder();
        foreach (var pair in namespaces)
        {
            if (!pair.Value.StartsWith("clr-namespace:", StringComparison.Ordinal)) continue;
            if (pair.Value.IndexOf(';') < 0)
                builder[pair.Key] = pair.Value + ";assembly=" + assemblyName;
            else if (pair.Value.EndsWith(";assembly=", StringComparison.OrdinalIgnoreCase))
                builder[pair.Key] = pair.Value + assemblyName;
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

    private readonly record struct KeyIdentity(string Kind, object Value);

    private readonly record struct ResourceKeyId(KeyIdentity CanonicalId, string DisplayName);

    private sealed record KeyedEntry(
        XamlDocumentModel Document,
        XamlObjectNode Entry,
        bool IsDirect,
        bool HasKnownType,
        ITypeSymbol? TypeSymbol);

    private sealed class ThemeDictionary
    {
        internal ThemeDictionary(XamlDocumentModel document, (Dictionary<KeyIdentity, KeyedEntry> Entries, List<ResourceKeyId> OrderedKeys) collected)
        {
            Document = document;
            Entries = collected.Entries;
            OrderedKeys = collected.OrderedKeys;
            DisplayName = string.Empty;
        }

        internal XamlDocumentModel Document { get; }
        internal Dictionary<KeyIdentity, KeyedEntry> Entries { get; }
        internal List<ResourceKeyId> OrderedKeys { get; }
        internal string DisplayName { get; set; }
    }
}
