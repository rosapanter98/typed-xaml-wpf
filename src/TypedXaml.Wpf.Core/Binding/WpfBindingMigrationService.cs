using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Diagnostics;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>Finds editor fixes using the same authored XAML and binding rules as migration analysis.</summary>
public static class WpfBindingMigrationService
{
    /// <summary>Creates the parser used to analyze authored Native WPF XAML for migration.</summary>
    public static SimpleXamlDocumentParser CreateParser(Compilation compilation, GeneratorOptions options) =>
        WpfFrameworkProfile.Instance.CreateNativeParser(compilation, options);

    /// <summary>Adds the canonical tx namespace for an unbound typed attribute at the caret.</summary>
    public static WpfBindingMigrationQuickFix? FindNamespaceImport(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions options) =>
        FindNamespaceImport(input, compilation, selection, options, supportsEditor36: true);

    internal static WpfBindingMigrationQuickFix? FindNamespaceImport(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions options, bool supportsEditor36, bool supportsEditor37 = true,
        bool supportsEditor39 = true, bool supportsEditor310 = true, bool supportsEditor311 = true) =>
        CanFindFix(input, compilation, selection) && input.Text.IndexOf("tx:", StringComparison.Ordinal) >= 0
            ? WpfBindingMigrationEdits.TypedImport(input.Text, selection,
                WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options).GlobalXmlnsPrefixes,
                supportsEditor36, supportsEditor37, supportsEditor39, supportsEditor310, supportsEditor311)
            : null;

    /// <summary>Finds one eligible binding whose authored attribute contains the caret or selection.</summary>
    /// <remarks>Pass the current editor text and the compilation that owns this XAML file.</remarks>
    public static WpfBindingMigrationQuickFix? FindQuickFix(XamlFileInput input, Compilation compilation, TextSpan selection,
        GeneratorOptions? options = null, CancellationToken cancellationToken = default)
        => FindQuickFix(input, compilation, selection, options, false, cancellationToken);

    /// <summary>Find a conversion using the current project's markup extension setting.</summary>
    public static WpfBindingMigrationQuickFix? FindQuickFix(XamlFileInput input, Compilation compilation, TextSpan selection,
        GeneratorOptions? options, bool implicitExtensions, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanFindFix(input, compilation, selection))
            return null;

        options ??= DefaultOptions(compilation);
        var (document, diagnostics) = CreateParser(compilation, options).Parse(input);
        if (document is not { IsValid: true, IsClassBacked: true } || diagnostics.Any(diagnostic => diagnostic.IsError))
            return null;

        WpfBindingMigrationQuickFix? fix = null;
        foreach (var finding in WpfSemanticBinder.ClassifyMigrationBindings(document, input.Text, compilation, implicitExtensions, cancellationToken))
        {
            if (finding.AttributeSpan is not { } attribute || !ContainsSelection(attribute, selection))
                continue;
            if (fix is not null)
                return null;

            fix = new WpfBindingMigrationQuickFix(attribute, finding.Edits, input.Text);
        }

        return fix;
    }

    /// <summary>Finds a compiler-proven repair or unique member completion for a typed binding path.</summary>
    /// <remarks>Pass the current editor text and the compilation that owns this XAML file.</remarks>
    public static WpfBindingMigrationQuickFix? FindTypoFix(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions? options = null, CancellationToken cancellationToken = default) =>
        FindTypoFix(input, compilation, selection, options, namespaceOnly: false, cancellationToken);

    /// <summary>Finds and revalidates a typed path repair using the selected Native document kind.</summary>
    public static WpfBindingMigrationQuickFix? FindTypoFix(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions? options, bool namespaceOnly, CancellationToken cancellationToken) =>
        FindTypoFix(input, compilation, selection, options, namespaceOnly, implicitExtensions: false, cancellationToken);

    /// <summary>Checks and revalidates a path repair using the project's markup extension setting.</summary>
    public static WpfBindingMigrationQuickFix? FindTypoFix(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions? options, bool namespaceOnly, bool implicitExtensions, CancellationToken cancellationToken) =>
        FindTypoFix(input, compilation, selection, options, namespaceOnly, implicitExtensions, implicitProperties: false, cancellationToken);

    internal static WpfBindingMigrationQuickFix? FindTypoFix(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions? options, bool namespaceOnly, bool implicitExtensions, bool implicitProperties,
        CancellationToken cancellationToken, bool supportsEditor310 = true, bool supportsEditor311 = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanFindFix(input, compilation, selection)) return null;
        options ??= DefaultOptions(compilation);
        var prefixes = WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options).GlobalXmlnsPrefixes;
        if (WpfBindingMigrationEdits.TryRead(input.Text, prefixes) is not { } authored ||
            !authored.HasSelectedBind(selection, implicitExtensions: implicitExtensions))
            return null;
        WpfBindingMigrationQuickFix? fix = null;
        foreach (var candidate in WpfNativeBindingCompiler.FindPathCorrections(input, compilation, options,
                     namespaceOnly, cancellationToken, implicitExtensions, implicitProperties, supportsEditor310, supportsEditor311))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (authored.PlanTypo(candidate.Line, candidate.Column, candidate.OriginalValue,
                    candidate.SegmentIndex, candidate.OldMember, candidate.NewMember) is not { } plan ||
                !ContainsSelection(plan.AttributeSpan, selection))
                continue;
            var memberEdit = plan.Edits.Single();
            if (candidate.IsPrefixCompletion &&
                (selection.Start < memberEdit.Start || selection.End > memberEdit.Start + memberEdit.OldText.Length))
                continue;
            if (fix is not null)
                return null;

            fix = new WpfBindingMigrationQuickFix(plan.AttributeSpan, plan.Edits, input.Text, candidate.NewMember,
                candidate.IsPrefixCompletion);
        }

        return ValidateCorrection(fix, input, compilation, options, namespaceOnly, implicitExtensions, implicitProperties, cancellationToken);
    }

    private static WpfBindingMigrationQuickFix? ValidateCorrection(WpfBindingMigrationQuickFix? fix,
        XamlFileInput input, Compilation compilation, GeneratorOptions options, bool namespaceOnly,
        bool implicitExtensions, bool implicitProperties, CancellationToken cancellationToken)
    {
        if (fix is null || !fix.TryApply(input.Text, out var updated))
            return null;

        var edit = fix.Edits.Single();
        var updatedAttribute = new TextSpan(fix.AttributeSpan.Start,
            fix.AttributeSpan.Length + edit.NewText.Length - edit.OldText.Length);
        var compiler = new WpfNativeBindingCompiler(useBatchedValidation: true, implicitProperties: implicitProperties,
            implicitExtensions: implicitExtensions);
        var updatedInput = input with { Text = updated };
        var repaired = namespaceOnly
            ? compiler.PrepareResourceDictionary(updatedInput, compilation, options, cancellationToken)
            : compiler.Prepare(updatedInput, compilation, options, cancellationToken);
        if (repaired.Success) return fix;

        var lines = SourceText.From(updated).Lines;
        foreach (var diagnostic in repaired.Diagnostics)
        {
            if ((!diagnostic.IsError && WpfDiagnosticCatalog.GetDescriptor(diagnostic.Id)?.DefaultSeverity != DiagnosticSeverity.Error) ||
                !string.Equals(diagnostic.FilePath, input.FilePath, StringComparison.OrdinalIgnoreCase) ||
                diagnostic.Line <= 0 || diagnostic.Line > lines.Count)
                continue;

            var line = lines[diagnostic.Line - 1];
            if (diagnostic.Column > 0 && diagnostic.Column <= line.SpanIncludingLineBreak.Length + 1 &&
                updatedAttribute.Contains(line.Start + diagnostic.Column - 1))
                return null;
        }

        // A different broken binding can still stop this page from preparing.
        return fix;
    }

    /// <summary>Finds a compiler-proven key repair or unique prefix completion for a {tx:Loc}/{Loc} key (TX0243).</summary>
    public static WpfBindingMigrationQuickFix? FindLocalizationKeyFix(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions? options = null, bool namespaceOnly = false, bool implicitExtensions = false,
        CancellationToken cancellationToken = default) =>
        FindLocalizationKeyFix(input, compilation, selection, options, namespaceOnly, implicitExtensions,
            implicitProperties: false, cancellationToken);

    internal static WpfBindingMigrationQuickFix? FindLocalizationKeyFix(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions? options, bool namespaceOnly, bool implicitExtensions, bool implicitProperties,
        CancellationToken cancellationToken, bool supportsEditor37 = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanFindFix(input, compilation, selection)) return null;
        options ??= DefaultOptions(compilation);
        var prefixes = WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options).GlobalXmlnsPrefixes;
        if (WpfBindingMigrationEdits.TryRead(input.Text, prefixes) is not { } authored ||
            !authored.HasSelectedLoc(selection, implicitExtensions))
            return null;

        WpfBindingMigrationQuickFix? fix = null;
        foreach (var candidate in WpfNativeBindingCompiler.FindLocalizationCorrections(input, compilation, options,
                     namespaceOnly, cancellationToken, implicitExtensions, implicitProperties, supportsEditor37))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (authored.PlanLocalizationKey(candidate.Line, candidate.Column, candidate.OriginalValue,
                    candidate.RawToken, candidate.OldKey, candidate.NewKey) is not { } plan ||
                !ContainsSelection(plan.AttributeSpan, selection))
                continue;
            var keyEdit = plan.Edits.Single();
            if (candidate.IsPrefixCompletion &&
                (selection.Start < keyEdit.Start || selection.End > keyEdit.Start + keyEdit.OldText.Length))
                continue;
            if (fix is not null)
                return null;

            fix = new WpfBindingMigrationQuickFix(plan.AttributeSpan, plan.Edits, input.Text,
                isPrefixCompletion: candidate.IsPrefixCompletion)
            {
                SuggestedLocalizationKey = candidate.NewKey
            };
        }

        return ValidateCorrection(fix, input, compilation, options, namespaceOnly, implicitExtensions, implicitProperties, cancellationToken);
    }

    /// <summary>Finds a quick fix for a missing-key TX0242 theme parity diagnostic by copying the resource entry from a peer theme dictionary.</summary>
    public static WpfBindingMigrationQuickFix? FindThemeParityFix(
        XamlFileInput input,
        IReadOnlyList<XamlFileInput> peerInputs,
        Compilation compilation,
        TextSpan selection,
        GeneratorOptions? options = null,
        CancellationToken cancellationToken = default) =>
        FindThemeParityFix(input, peerInputs, Array.Empty<WpfNativeReferencedResourceDictionary>(),
            compilation, selection, options, resourceConstants: null, cancellationToken);

    internal static bool CanOfferThemeParityFix(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions options)
    {
        if (!CanFindFix(input, compilation, selection) ||
            input.Text.IndexOf(WpfNativeThemeParity.AttributeName, StringComparison.Ordinal) < 0)
            return false;
        var prefixes = WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options).GlobalXmlnsPrefixes;
        return WpfBindingMigrationEdits.TryRead(input.Text, prefixes) is { } authored &&
               authored.TryGetRootOpeningTagSpan(out var rootOpenSpan) &&
               ContainsSelection(rootOpenSpan, selection);
    }

    internal static WpfBindingMigrationQuickFix? FindThemeParityFix(
        XamlFileInput input,
        IReadOnlyList<XamlFileInput> peerInputs,
        IReadOnlyList<WpfNativeReferencedResourceDictionary> referencedResources,
        Compilation compilation,
        TextSpan selection,
        GeneratorOptions? options,
        ImmutableHashSet<string>? resourceConstants,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanFindFix(input, compilation, selection) || peerInputs is null || peerInputs.Count == 0 ||
            input.Text.IndexOf(WpfNativeThemeParity.AttributeName, StringComparison.Ordinal) < 0)
            return null;

        options ??= DefaultOptions(compilation);
        var profile = WpfFrameworkProfile.Instance;
        var settings = profile.BuildParserSettings(compilation, options);
        if (WpfBindingMigrationEdits.TryRead(input.Text, settings.GlobalXmlnsPrefixes) is not { } targetXml ||
            !targetXml.TryGetRootOpeningTagSpan(out var rootOpenSpan) ||
            !ContainsSelection(rootOpenSpan, selection))
            return null;

        var parser = profile.CreateNativeParser(compilation, options, settings);
        var (targetDocument, targetDiagnostics) = parser.Parse(input);
        if (targetDocument is not { IsValid: true } || targetDiagnostics.Any(d => d.IsError) ||
            WpfNativeThemeParity.GetThemeGroup(targetDocument) is not { } groupName)
            return null;

        var targetPath = NormalizePath(targetDocument.FilePath);
        var documents = new List<XamlDocumentModel>(peerInputs.Count);
        var inputsByPath = new Dictionary<string, XamlFileInput>(StringComparer.OrdinalIgnoreCase);
        var seenPeerPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var peer in peerInputs
                     .OrderBy(item => NormalizePath(item.FilePath), StringComparer.OrdinalIgnoreCase)
                     .ThenBy(item => NormalizePath(item.FilePath), StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var peerPath = NormalizePath(peer.FilePath);
            if (peerPath.Length != 0 &&
                (string.Equals(peerPath, targetPath, StringComparison.OrdinalIgnoreCase) || !seenPeerPaths.Add(peerPath)))
                continue;

            var (peerDoc, peerDiags) = parser.Parse(peer);
            if (peerDoc is not { IsValid: true } || peerDiags.Any(d => d.IsError))
                continue;

            documents.Add(peerDoc);
            var docPath = NormalizePath(peerDoc.FilePath);
            if (docPath.Length != 0 && !inputsByPath.ContainsKey(docPath))
                inputsByPath.Add(docPath, peer);
        }

        if (documents.Count == 0)
            return null;

        var parityDiagnostics = WpfNativeThemeParity.AnalyzeForDocument(
            targetDocument, documents, referencedResources, compilation, resourceConstants, cancellationToken);
        if (parityDiagnostics.IsEmpty)
            return null;

        var xmlnsMap = XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation);
        var allDocuments = new List<XamlDocumentModel>(documents.Count + 1) { targetDocument };
        allDocuments.AddRange(documents);
        var groupThemes = new List<XamlDocumentModel>();
        var seenGroupPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var doc in allDocuments)
        {
            if (!string.Equals(WpfNativeThemeParity.GetThemeGroup(doc), groupName, StringComparison.Ordinal))
                continue;
            var pathKey = NormalizePath(doc.FilePath);
            if (pathKey.Length != 0 && !seenGroupPaths.Add(pathKey))
                continue;
            var ctx = new BindingContext(doc, compilation, xmlnsMap,
                ImmutableArray.CreateBuilder<DiagnosticInfo>(), strictMode: false,
                csharpExpressionsEnabled: false, implicitCSharpExpressionsEnabled: false);
            var lookup = new WpfNativeResourceLookup(ctx, allDocuments, referencedResources, resourceConstants);
            if (lookup.GetDictionaryKind(lookup.ResolveType(doc.RootObject)) == WpfNativeResourceLookup.DictionaryKind.None)
                continue;
            groupThemes.Add(doc);
        }

        if (groupThemes.Count < 2)
            return null;

        var displayNames = BuildThemeDisplayNames(groupThemes);
        if (!displayNames.TryGetValue(targetDocument, out var targetDisplayName))
            return null;

        var messagePrefix = "Theme dictionary '" + targetDisplayName + "' in group '" +
                            OnOneLine(groupName) + "' is missing resource key '";
        var markupParser = new MarkupExpressionParser();
        var peerXmlCache = new Dictionary<string, WpfBindingMigrationEdits?>(StringComparer.OrdinalIgnoreCase);

        foreach (var diagnostic in parityDiagnostics)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (diagnostic.Id != WpfNativeThemeParity.DiagnosticId ||
                !diagnostic.Message.StartsWith(messagePrefix, StringComparison.Ordinal))
                continue;

            XamlDocumentModel? declaringPeer = null;
            string? declaringDisplayName = null;
            string? missingKeyDisplay = null;
            foreach (var candidate in groupThemes)
            {
                if (ReferenceEquals(candidate, targetDocument)) continue;
                var candidateDisplay = displayNames[candidate];
                var suffix = "' declared in '" + candidateDisplay + "'.";
                if (diagnostic.Message.Length <= messagePrefix.Length + suffix.Length ||
                    !diagnostic.Message.EndsWith(suffix, StringComparison.Ordinal))
                    continue;
                declaringPeer = candidate;
                declaringDisplayName = candidateDisplay;
                missingKeyDisplay = diagnostic.Message.Substring(
                    messagePrefix.Length,
                    diagnostic.Message.Length - messagePrefix.Length - suffix.Length);
                break;
            }

            if (declaringPeer is null || declaringDisplayName is null || missingKeyDisplay is not { Length: > 0 })
                continue;

            foreach (var (sourceDoc, entryNode) in FindPeerResourceEntries(
                         declaringPeer, allDocuments, referencedResources, compilation, xmlnsMap,
                         resourceConstants, markupParser, missingKeyDisplay, cancellationToken))
            {
                var sourcePath = NormalizePath(sourceDoc.FilePath);
                if (!inputsByPath.TryGetValue(sourcePath, out var sourceInput))
                    continue;

                if (!peerXmlCache.TryGetValue(sourcePath, out var peerXml))
                {
                    peerXml = WpfBindingMigrationEdits.TryRead(sourceInput.Text, settings.GlobalXmlnsPrefixes);
                    peerXmlCache[sourcePath] = peerXml;
                }

                if (peerXml is null ||
                    !peerXml.TryExtractElementRaw(entryNode.Line, entryNode.Column,
                        out var sourceElement, out var rawElement, out var sourceIndent) ||
                    !targetXml.IsResourceContextCompatible(peerXml, sourceElement, settings.GlobalXmlnsPrefixes) ||
                    !targetXml.PlanInsertResourceEntry(rawElement, sourceIndent, out var openSpan, out var edit))
                    continue;

                var fix = new WpfBindingMigrationQuickFix(openSpan, ImmutableArray.Create(edit), input.Text)
                {
                    SuggestedThemeResource = missingKeyDisplay,
                    SuggestedThemeSource = declaringDisplayName
                };

                if (ValidateThemeParityFix(fix, input, targetDocument.RootObject.ChildObjects.Length,
                        sourceDoc, peerXml, diagnostic.Message, parityDiagnostics.Length,
                        documents, referencedResources, compilation, parser, settings.GlobalXmlnsPrefixes,
                        resourceConstants, cancellationToken))
                    return fix;
            }
        }

        return null;
    }

    private static bool ValidateThemeParityFix(
        WpfBindingMigrationQuickFix fix,
        XamlFileInput input,
        int previousChildCount,
        XamlDocumentModel source,
        WpfBindingMigrationEdits sourceXml,
        string resolvedDiagnosticMessage,
        int originalDiagnosticCount,
        IReadOnlyList<XamlDocumentModel> peerDocuments,
        IReadOnlyList<WpfNativeReferencedResourceDictionary> referencedResources,
        Compilation compilation,
        SimpleXamlDocumentParser parser,
        IReadOnlyDictionary<string, string> globalXmlnsPrefixes,
        ImmutableHashSet<string>? resourceConstants,
        CancellationToken cancellationToken)
    {
        if (!fix.TryApply(input.Text, out var updatedText))
            return false;
        if (WpfBindingMigrationEdits.TryRead(updatedText, globalXmlnsPrefixes) is not { } updatedXml)
            return false;

        var (updatedDoc, parseDiagnostics) = parser.Parse(input with { Text = updatedText });
        if (updatedDoc is not { IsValid: true } || parseDiagnostics.Any(d => d.IsError) ||
            updatedDoc.RootObject.ChildObjects.IsDefaultOrEmpty ||
            updatedDoc.RootObject.ChildObjects.Length != previousChildCount + 1 ||
            updatedXml.Root.Elements().LastOrDefault() is not { } inserted)
            return false;
        var entry = updatedDoc.RootObject.ChildObjects[previousChildCount];
        if (WpfBindingMigrationEdits.Position(inserted) != (entry.Line, entry.Column)) return false;

        // A key can clear parity while its value still fails to load. Check the
        // appended entry at its new position so prerequisites are offered first.
        var xmlnsMap = XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation);
        BindingContext Context(XamlDocumentModel document) => new(document, compilation, xmlnsMap,
            ImmutableArray.CreateBuilder<DiagnosticInfo>(), strictMode: false, csharpExpressionsEnabled: false,
            implicitCSharpExpressionsEnabled: false, xmlNamespaces: document.RootObject.XmlNamespaces);
        var context = Context(updatedDoc);
        var markupParser = new MarkupExpressionParser();
        WpfNativeResourceLookup? lookup = null;
        var localizationsChecked = false;
        var baseChanged = !string.Equals(Directory(source), Directory(updatedDoc), StringComparison.OrdinalIgnoreCase);
        if (!CanResolve(entry)) return false;

        var remaining = WpfNativeThemeParity.AnalyzeForDocument(
            updatedDoc, peerDocuments, referencedResources, compilation, resourceConstants, cancellationToken);
        return remaining.Length < originalDiagnosticCount &&
               !remaining.Any(d => string.Equals(d.Message, resolvedDiagnosticMessage, StringComparison.Ordinal));

        bool CanResolve(XamlObjectNode node, WpfNativeStyleScope? style = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node.XmlTypeName is "StaticResource" or "StaticResourceExtension" || WpfNativeLocalization.IsObject(node))
                return false;
            if (source.IsClassBacked || baseChanged)
            {
                lookup ??= new WpfNativeResourceLookup(context, peerDocuments, referencedResources, resourceConstants);
                var receiver = lookup.ResolveType(node);
                var scope = context.WithXmlNamespaces(node.XmlNamespaces);
                if (baseChanged && receiver?.Name == "Style")
                    style = WpfNativeStyleScope.Create(node, receiver, scope, normalizedObjectTarget: null);
                if (!CanMoveThemeMembers(node, receiver, scope, source.IsClassBacked, baseChanged, style))
                    return false;
            }
            foreach (var assignment in node.PropertyAssignments)
            {
                var value = assignment.Value;
                if (!MayDependOnContext(value)) continue;
                if (!markupParser.TryParseMarkupExtension(value, out var markup)) return false;
                // Nested localization or resource references cannot be moved on
                // the strength of the outer extension's type alone.
                if (markup.Arguments.Any(a => MayDependOnContext((a.RawValue ?? a.Value).Trim()))) return false;
                if (!localizationsChecked && (markup.Name == "Loc" || markup.Name.EndsWith(":Loc", StringComparison.Ordinal)))
                {
                    var from = WpfNativeLocalization.TryResolveSourceType(sourceXml.Root, Context(source));
                    var to = WpfNativeLocalization.TryResolveSourceType(updatedXml.Root, context);
                    if (from is null || !SymbolEqualityComparer.Default.Equals(from, to)) return false;
                    localizationsChecked = true;
                }
                if (!markup.Name.EndsWith(":Resource", StringComparison.Ordinal) &&
                    WpfMarkupExtensionSemantics.Classify(markup.Name, context.WithXmlNamespaces(node.XmlNamespaces)) !=
                        XamlMarkupExtensionKind.StaticResource)
                    continue;
                if (markup.Arguments.Length != 1) return false;
                var argument = markup.Arguments[0];
                var key = XamlQuotedValueSemantics.TrimAndUnquote((argument.RawValue ?? argument.Value).Trim());
                lookup ??= new WpfNativeResourceLookup(context, peerDocuments, referencedResources, resourceConstants);
                if (key.Length == 0 || key[0] == '{' || lookup.FindStableStaticResource(node, key, assignment) is null)
                    return false;
            }
            bool CanMoveChild(XamlObjectNode child) => CanResolve(child, style);
            return node.ConstructorArguments.All(CanMoveChild) && node.ChildObjects.All(CanMoveChild) &&
                node.PropertyElements.All(property => property.ObjectValues.All(CanMoveChild));
        }

        static bool MayDependOnContext(string value) =>
            WpfMarkupExtensionSemantics.IsMarkupAttribute(value) &&
            (value.IndexOf("StaticResource", StringComparison.Ordinal) >= 0 ||
             value.IndexOf(":Resource", StringComparison.Ordinal) >= 0 ||
             value.IndexOf("Loc", StringComparison.Ordinal) >= 0);

        static string Directory(XamlDocumentModel document)
        {
            var path = NormalizePath(string.IsNullOrWhiteSpace(document.TargetPath) ? document.FilePath : document.TargetPath);
            return path.Substring(0, path.LastIndexOf('/') + 1);
        }
    }

    // A copied event handler still names a method on the original class. Relative
    // resource URIs are resolved against the dictionary's logical BAML path.
    private static bool CanMoveThemeMembers(XamlObjectNode node, INamedTypeSymbol? receiver, BindingContext context,
        bool classBacked, bool baseChanged, WpfNativeStyleScope? style)
    {
        if (receiver is null || classBacked && receiver.Name == "EventSetter" && IsStockWpfType(receiver, context))
            return false;
        if (baseChanged && IsRelativeUri(receiver, node.TextContent)) return false;
        return node.PropertyAssignments.All(CanMove) &&
               node.PropertyElements.All(p => p.TextContent is null ||
                   CanMove(new XamlPropertyAssignment(p.PropertyName, p.XmlNamespace, p.TextContent, false, p.Line, p.Column)));

        bool CanMove(XamlPropertyAssignment value)
        {
            var name = value.PropertyName;
            // Setter.Value is object. WPF converts literals using the dependency
            // property selected by Setter.Property, including Image.Source.
            if (baseChanged && receiver.Name == "Setter" &&
                WpfNativeStyleScope.IsSetterProperty(name, value.XmlNamespace, node, receiver, context, "Value") &&
                !WpfMarkupExtensionSemantics.IsMarkupAttribute(value.Value))
                return style is not null && style.TryResolveValueType(node, receiver, value, context, out var type, out _) &&
                       !IsRelativeUri(type, value.Value);
            var owner = receiver;
            if (XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(name, out var token, out var member))
            {
                owner = TypeResolver.ResolveOwnerQualifiedTypeSymbol(token, value.XmlNamespace, node.XmlNamespace, context);
                if (owner is null) return false;
                name = member;
            }
            if (classBacked && (TypeMemberFinder.FindEvent(owner, name) is not null ||
                                TypeMemberFinder.FindRoutedEventField(owner, name) is not null))
                return false;
            return !baseChanged || !IsRelativeUri(TypeMemberFinder.FindProperty(owner, name)?.Type, value.Value);
        }

        bool IsRelativeUri(ITypeSymbol? type, string? value)
        {
            if (type is not { Name: "Uri" or "ImageSource" } ||
                string.IsNullOrWhiteSpace(value) || WpfMarkupExtensionSemantics.IsMarkupAttribute(value!))
                return false;
            var expected = context.Compilation.GetTypeByMetadataName(type.Name == "Uri"
                ? "System.Uri" : "System.Windows.Media.ImageSource");
            if (!SymbolEqualityComparer.Default.Equals(type, expected)) return false;
            var uri = value!.Trim();
            return uri[0] is not ('/' or '\\') && !uri.StartsWith("pack://", StringComparison.OrdinalIgnoreCase) &&
                   !Uri.TryCreate(uri, UriKind.Absolute, out _);
        }
    }

    private static List<(XamlDocumentModel Document, XamlObjectNode Entry)> FindPeerResourceEntries(
        XamlDocumentModel peerDocument,
        IReadOnlyList<XamlDocumentModel> allDocuments,
        IReadOnlyList<WpfNativeReferencedResourceDictionary> referencedResources,
        Compilation compilation,
        XmlnsDefinitionCacheEntry xmlnsMap,
        ImmutableHashSet<string>? resourceConstants,
        MarkupExpressionParser markupParser,
        string missingKeyDisplay,
        CancellationToken cancellationToken)
    {
        var matches = new List<(XamlDocumentModel, XamlObjectNode)>();
        var context = new BindingContext(peerDocument, compilation, xmlnsMap,
            ImmutableArray.CreateBuilder<DiagnosticInfo>(), strictMode: false,
            csharpExpressionsEnabled: false, implicitCSharpExpressionsEnabled: false);
        var lookup = new WpfNativeResourceLookup(context, allDocuments, referencedResources, resourceConstants);
        var visitedPrimary = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visitedMerges = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Collect(peerDocument, peerDocument.RootObject, assemblyName: null);
        return matches;

        void Collect(XamlDocumentModel document, XamlObjectNode dictionary, string? assemblyName,
            bool primary = true, bool merges = true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (dictionary.Condition is not null) return;
            var visitKey = (assemblyName ?? "") + "|" + NormalizePath(document.FilePath) + "|" +
                NormalizePath(document.TargetPath) + "|" + dictionary.Line + ":" + dictionary.Column;
            primary = primary && visitedPrimary.Add(visitKey);
            merges = merges && visitedMerges.Add(visitKey);
            if (!primary && !merges) return;

            if (primary && assemblyName is null)
            {
                foreach (var entry in dictionary.ChildObjects)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.Condition is not null) continue;
                    var display = TryGetResourceKeyDisplayName(entry, lookup, context, markupParser);
                    if (display is not null && string.Equals(OnOneLine(display), missingKeyDisplay, StringComparison.Ordinal))
                        matches.Add((document, entry));
                }
            }

            if (!lookup.TryGetDictionaryLinks(dictionary, out var merged, out var source)) return;
            if (source is not null &&
                lookup.TryResolveDictionary(document, assemblyName, source, out var target, out var targetAssembly))
            {
                if (!merges || merged.IsEmpty)
                {
                    Collect(target, target.RootObject, targetAssembly, primary, merges);
                    return;
                }
                if (primary)
                    Collect(target, target.RootObject, targetAssembly, merges: false);
                CollectMerged();
                Collect(target, target.RootObject, targetAssembly, primary: false);
            }
            else if (merges)
            {
                CollectMerged();
            }

            void CollectMerged()
            {
                for (var i = merged.Length - 1; i >= 0; i--)
                    Collect(document, merged[i], assemblyName);
            }
        }
    }

    private static string? TryGetResourceKeyDisplayName(
        XamlObjectNode entry,
        WpfNativeResourceLookup lookup,
        BindingContext rootContext,
        MarkupExpressionParser parser)
    {
        if (entry.Key is { } raw)
            return TryReadKeyDisplayName(raw, entry.XmlNamespaces, lookup, rootContext, parser, template: false);

        if (!lookup.TryGetResourceType(entry, assemblyName: null, out var symbol) ||
            symbol is not INamedTypeSymbol type ||
            type.Name is not ("Style" or "DataTemplate" or "HierarchicalDataTemplate") ||
            !IsStockWpfType(type, rootContext) ||
            entry.ChildObjects.Any(child => child.XmlNamespace == WpfXmlNamespaces.Xaml && child.XmlTypeName == "Key"))
            return null;

        var normalized = WpfNativeCompactStyles.NormalizeOwner(entry, implicitProperties: false);
        var context = rootContext.WithXmlNamespaces(normalized.XmlNamespaces);
        if (type.Name == "Style")
        {
            var target = WpfNativeMarkupRewriter.ResolveTargetType(normalized, type, context, "System.Windows", "Style");
            return target is null ? null : "{x:Type " + target.Name + "}";
        }

        bool IsDataType(string name, string ns, BindingContext scope) =>
            WpfNativeMarkupRewriter.IsCanonicalProperty(name, ns, normalized.XmlNamespace, type, scope,
                "System.Windows", "DataTemplate", "DataType", respectExplicitOwner: true);

        var attributes = normalized.PropertyAssignments
            .Where(a => IsDataType(a.PropertyName, a.XmlNamespace, context)).ToArray();
        var properties = normalized.PropertyElements
            .Where(p => IsDataType(p.PropertyName, p.XmlNamespace, context.WithXmlNamespaces(p.XmlNamespaces))).ToArray();
        if (attributes.Length + properties.Length != 1) return null;
        if (attributes.Length == 1)
            return attributes[0].Condition is null
                ? TryReadKeyDisplayName(attributes[0].Value, normalized.XmlNamespaces, lookup, rootContext, parser, template: true)
                : null;
        var property = properties[0];
        if (property.Condition is not null || !property.Attributes.IsDefaultOrEmpty) return null;
        if (property.ObjectValues.IsDefaultOrEmpty && property.TextContent is { Length: > 0 } name)
            return "DataTemplateKey(\"" + name + "\")";
        var model = WpfNativeTemplateSourceType.Infer(
            normalized.DataType is null ? normalized : normalized with { DataType = null }, type, context);
        return model is null ? null : "DataTemplateKey({x:Type " + model.Name + "})";
    }

    private static string? TryReadKeyDisplayName(
        string raw,
        ImmutableDictionary<string, string>? namespaces,
        WpfNativeResourceLookup lookup,
        BindingContext rootContext,
        MarkupExpressionParser parser,
        bool template)
    {
        var (text, _) = lookup.ReadStringKey(raw, namespaces, assemblyName: null);
        if (text is not null)
            return template ? "DataTemplateKey(\"" + text + "\")" : text;

        if (!parser.TryParseMarkupExtension(raw, out var markup))
            return null;

        var scoped = rootContext.WithXmlNamespaces(namespaces);
        if (WpfNativeResourceLookup.ReadStaticMember(markup, scoped) is { } staticMember &&
            WpfNativeMarkupRewriter.TryResolveTypeQName(staticMember.Owner, scoped, out _, out _, out var ownerType) &&
            ownerType is not null)
        {
            var member = FindPublicStaticMember(ownerType, staticMember.Name);
            if (member is IFieldSymbol { ConstantValue: string constText })
                return template ? "DataTemplateKey(\"" + constText + "\")" : constText;
            if (template) return null;
            return ownerType.Name + "." + staticMember.Name;
        }

        if (WpfMarkupExtensionSemantics.Classify(markup.Name, scoped) == XamlMarkupExtensionKind.Type)
        {
            var target = WpfNativeMarkupRewriter.ResolveTypeValue(raw, scoped);
            if (target is null) return null;
            var display = "{x:Type " + target.Name + "}";
            return template ? "DataTemplateKey(" + display + ")" : display;
        }

        if (!template && markup.Arguments.Length == 1 && markup.Arguments[0] is not { IsNamed: true, Name: not "DataType" } &&
            WpfNativeMarkupRewriter.TryResolveTypeQName(markup.Name, scoped, out _, out _, out var extension) &&
            extension is { Name: "DataTemplateKey" } && IsStockWpfType(extension, scoped))
        {
            var arg = markup.Arguments[0];
            if (arg.RawValue is { } rawArg && XamlQuotedValueSemantics.IsWrapped(rawArg.Trim()))
                return "DataTemplateKey(\"" + arg.Value + "\")";
            return TryReadKeyDisplayName(XamlQuotedValueSemantics.TrimAndUnquote(arg.Value), namespaces,
                lookup, rootContext, parser, template: true);
        }

        return null;
    }

    private static ISymbol? FindPublicStaticMember(INamedTypeSymbol owner, string name)
    {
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

    private static bool IsStockWpfType(INamedTypeSymbol type, BindingContext context) =>
        WpfKnownTypeResolver.TryResolve("System.Windows", type.Name, context.Compilation, out var stock) &&
        SymbolEqualityComparer.Default.Equals(type, stock);

    private static Dictionary<XamlDocumentModel, string> BuildThemeDisplayNames(List<XamlDocumentModel> themes)
    {
        var nameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var doc in themes)
        {
            var shortName = GetShortFileName(doc);
            nameCounts[shortName] = nameCounts.TryGetValue(shortName, out var count) ? count + 1 : 1;
        }

        var displayNames = new Dictionary<XamlDocumentModel, string>(themes.Count);
        foreach (var doc in themes)
        {
            var shortName = GetShortFileName(doc);
            displayNames[doc] = nameCounts[shortName] > 1
                ? OnOneLine(NormalizePath(string.IsNullOrWhiteSpace(doc.TargetPath) ? doc.FilePath : doc.TargetPath))
                : OnOneLine(shortName);
        }
        return displayNames;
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

    /// <summary>Finds a verified spelling repair for a stock WPF binding in typed scope.</summary>
    public static WpfBindingMigrationQuickFix? FindOrdinaryTypoFix(XamlFileInput input, Compilation compilation,
        TextSpan selection, GeneratorOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanFindFix(input, compilation, selection))
            return null;

        var (document, diagnostics) = CreateParser(compilation, options).Parse(input);
        return document is null || diagnostics.Any(diagnostic => diagnostic.IsError) ? null :
            WpfBindingPathValidator.FindOrdinaryTypoFix(document, compilation, input.Text, selection, cancellationToken);
    }

    private static bool CanFindFix(XamlFileInput input, Compilation compilation, TextSpan selection) =>
        compilation.Language == LanguageNames.CSharp && input.SourceItemGroup is ("Page" or "ApplicationDefinition") &&
        selection.End <= input.Text.Length;

    private static bool ContainsSelection(TextSpan attribute, TextSpan selection) =>
        selection.IsEmpty ? attribute.Contains(selection.Start) : attribute.Contains(selection);

    private static GeneratorOptions DefaultOptions(Compilation compilation) => GeneratorOptions.From(
        new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty).AnalyzerConfigOptionsProvider.GlobalOptions,
        compilation.AssemblyName);
}

/// <summary>An exact binding rewrite for one authored XAML snapshot.</summary>
public sealed class WpfBindingMigrationQuickFix
{
    internal WpfBindingMigrationQuickFix(TextSpan attributeSpan, ImmutableArray<WpfBindingMigrationEdit> edits,
        string sourceSnapshot, string? suggestedMember = null, bool isPrefixCompletion = false)
    {
        AttributeSpan = attributeSpan;
        Edits = edits;
        SourceSnapshot = sourceSnapshot;
        SuggestedMember = suggestedMember;
        IsPrefixCompletion = isPrefixCompletion;
    }

    /// <summary>The full authored attribute from its name through its closing quote.</summary>
    public TextSpan AttributeSpan { get; }

    /// <summary>Edits whose offsets refer to the source snapshot.</summary>
    public ImmutableArray<WpfBindingMigrationEdit> Edits { get; }

    /// <summary>The complete XAML text used to verify the binding and choose its edits.</summary>
    public string SourceSnapshot { get; }

    /// <summary>The proposed member token, or null for a binding conversion.</summary>
    public string? SuggestedMember { get; }

    /// <summary>The proposed localization key for a TX0243 repair, if applicable.</summary>
    public string? SuggestedLocalizationKey { get; internal init; }

    /// <summary>The missing resource key proposed for a TX0242 theme parity fix, if applicable.</summary>
    public string? SuggestedThemeResource { get; internal init; }

    /// <summary>The peer theme dictionary display name providing the missing resource for a TX0242 fix, if applicable.</summary>
    public string? SuggestedThemeSource { get; internal init; }

    internal string? SuggestedTemplate { get; init; }
    internal string? SuggestedPart { get; init; }
    internal string? AddedPart { get; init; }
    internal WpfEnumSwitchCases? EnumCases { get; init; }
    internal string? CompactSpelling { get; init; }

    /// <summary>Whether applying this action includes a declaration of the Typed XAML namespace.</summary>
    public bool ImportsTypedNamespace { get; internal init; }

    /// <summary>Whether the suggested member completes a unique property prefix.</summary>
    public bool IsPrefixCompletion { get; }

    /// <summary>Applies the edits only if the complete current text still matches the analyzed snapshot.</summary>
    public bool TryApply(string currentSource, out string updatedSource)
    {
        updatedSource = currentSource;
        if (!string.Equals(SourceSnapshot, currentSource, StringComparison.Ordinal))
            return false;

        updatedSource = SourceText.From(currentSource).WithChanges(Edits.OrderBy(edit => edit.Start)
            .Select(edit => new TextChange(new TextSpan(edit.Start, edit.OldText.Length), edit.NewText))).ToString();
        return true;
    }
}
