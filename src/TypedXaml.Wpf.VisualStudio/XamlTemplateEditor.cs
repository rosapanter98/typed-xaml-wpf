using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.Generator.WPF;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Native;

namespace TypedXaml.Wpf.VisualStudio;

internal static class XamlTemplateEditor
{
    private sealed class Analysis(XamlFileInput input, GeneratorOptions options, WpfNativeTemplateQuery.Result match,
        bool mismatch, XamlBindingNavigation.Target? target)
    {
        internal XamlFileInput Input { get; } = input;
        internal GeneratorOptions Options { get; } = options;
        internal WpfNativeTemplateQuery.Result Match { get; } = match;
        internal bool Mismatch { get; } = mismatch;
        internal XamlBindingNavigation.Target? Target { get; } = target;
    }

    // A dictionary edit can change the answer without changing any C# syntax trees.
    // Reuse only within the same immutable workspace project and active buffer.
    private static readonly ConditionalWeakTable<Project, StrongBox<Analysis?>> LastQuery = new();

    internal static WpfBindingMemberCompletion? Complete(Project project, XamlFileInput input, Compilation compilation,
        GeneratorOptions options, int caret, CancellationToken token)
    {
        if (!MayBeKey(input.Text, caret)) return null;
        var start = caret;
        var end = caret;
        while (start > 0 && WpfNativeTemplateQuery.IsKeyCharacter(input.Text[start - 1])) start--;
        while (end < input.Text.Length && WpfNativeTemplateQuery.IsKeyCharacter(input.Text[end])) end++;
        var prefix = input.Text.Substring(start, caret - start);
        var span = TextSpan.FromBounds(start, end);
        const string probe = "__TypedXamlTemplate__";
        var text = input.Text.Remove(start, span.Length).Insert(start, probe);
        if (end < input.Text.Length && input.Text[end] is '"' or '\'')
            text = text.Insert(start + probe.Length, "}");
        var marker = new TextSpan(start, probe.Length);
        var analysis = Find(project, input with { Text = text }, compilation, options, marker, token);
        if (analysis is null || analysis.Match.Span != marker) return null;
        var members = analysis.Match.CompatibleKeys.Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToImmutableArray();
        return members.IsEmpty ? null : new WpfBindingMemberCompletion(span, members);
    }

    internal static (TextSpan Span, string Content)? Hover(Project project, XamlFileInput input, Compilation compilation,
        GeneratorOptions options, int position, CancellationToken token)
    {
        var analysis = Find(project, input, compilation, options, new TextSpan(position, 0), token);
        if (analysis?.Match is not { Definition: { } declaration } match || !match.Span.Contains(position)) return null;
        return (match.Span, $"DataTemplate {match.Key} for {declaration.Model}" + Environment.NewLine +
            $"Supplied model: {match.SuppliedModel}" + Environment.NewLine + declaration.TargetPath);
    }

    internal static XamlBindingNavigation.Target? Definition(Project project, XamlFileInput input, Compilation compilation,
        GeneratorOptions options, TextSpan selection, CancellationToken token) =>
        Find(project, input, compilation, options, selection, token)?.Target;

    internal static WpfBindingMigrationQuickFix? Fix(Project project, XamlFileInput input, Compilation compilation,
        GeneratorOptions options, TextSpan selection, CancellationToken token)
    {
        if (Find(project, input, compilation, options, selection, token) is not
            { Mismatch: true, Match: { CompatibleKeys.Length: 1 } match }) return null;
        var replacement = match.CompatibleKeys[0];
        var edit = new WpfBindingMigrationEdit(match.Span.Start, input.Text.Substring(match.Span.Start, match.Span.Length), replacement);
        return new WpfBindingMigrationQuickFix(match.Span, ImmutableArray.Create(edit), input.Text)
            { SuggestedTemplate = replacement };
    }

    private static bool MayBeKey(string text, int position)
    {
        if (position <= 0 || position > text.Length) return false;
        var start = text.LastIndexOf('<', position - 1, Math.Min(4096, position));
        if (start < 0) return false;
        var tag = text.Substring(start, position - start);
        var brace = tag.LastIndexOf('{');
        return brace > 0 && tag.IndexOf("Resource", brace, StringComparison.Ordinal) >= 0 &&
            (tag.IndexOf("ItemTemplate", StringComparison.Ordinal) >= 0 ||
             tag.IndexOf("ContentTemplate", StringComparison.Ordinal) >= 0);
    }

    private static Analysis? Find(Project project, XamlFileInput input, Compilation compilation, GeneratorOptions options,
        TextSpan selection, CancellationToken token)
    {
        if (!MayBeKey(input.Text, selection.Start)) return null;
        token.ThrowIfCancellationRequested();
        var slot = LastQuery.GetOrCreateValue(project);
        var cached = Volatile.Read(ref slot.Value);
        if (cached is not null && cached.Input == input && cached.Options == options &&
            cached.Match.Span.Contains(selection)) return cached;

        var analyzer = project.AnalyzerOptions;
        var provider = analyzer.AnalyzerConfigOptionsProvider;
        var globals = provider.GlobalOptions;
        var implicitProperties = XamlBindingQuickFixProvider.UsesImplicitProperties(project);
        var implicitExtensions = XamlBindingQuickFixProvider.UsesImplicitExtensions(project);
        new WpfAnalyzerConfigOptions(globals).TryGetValue("build_property.AvaloniaSourceGenGlobalXmlnsPrefixes", out var aliases);
        var discovery = new WpfNativeXamlDiscovery(aliases, implicitProperties, implicitExtensions, options.ImplicitProjectNamespacesEnabled);
        var profile = WpfFrameworkProfile.Instance;
        var settings = profile.BuildParserSettings(compilation, options);
        if (WpfBindingMigrationEdits.TryRead(input.Text, settings.GlobalXmlnsPrefixes) is not { } xml) return null;
        var parser = new SimpleXamlDocumentParser(settings.GlobalXmlnsPrefixes, settings.AllowImplicitDefaultXmlns,
            settings.ImplicitDefaultXmlns, profile.CreateNativeDocumentEnrichers(compilation, options));
        var documents = new List<XamlDocumentModel>();
        var sources = new Dictionary<string, SourceText>(StringComparer.OrdinalIgnoreCase)
            { [input.FilePath] = SourceText.From(input.Text) };
        foreach (var page in WpfNativeDesignTimeSupport.GetInputs(analyzer.AdditionalFiles, provider, token,
            (_, _) => { }, includeResourceContext: true, discovery: discovery, compilation: compilation))
        {
            if (XamlEditorDiagnostics.PathsEqual(page.Input.FilePath, input.FilePath)) continue;
            if (parser.Parse(page.Input).Document is not { IsValid: true } document) continue;
            documents.Add(document);
            sources.Add(document.FilePath, page.Text);
        }
        var referenced = WpfNativeDesignTimeSupport.ReadReferencedResources(compilation, parser, globals, token);
        globals.TryGetValue("build_property._TypedXamlDesignTimeResourceConstants", out var constants);
        var query = new WpfNativeTemplateQuery(xml, selection, token);
        var compiler = new WpfNativeBindingCompiler(false, documents, referenced, preferStockBindings: false,
            sharedSupportOwner: null, constants, implicitProperties, implicitExtensions) { TemplateQuery = query };
        var prepared = compiler.PrepareForEditor(input, compilation, options, namespaceOnly: false, token);
        if (query.Match is not { } match) return null;
        var mismatch = prepared.DiagnosticSpans.Any(pair => pair.Key.Id == "TX0234" && pair.Value == match.Span);
        XamlBindingNavigation.Target? target = null;
        if (match.Definition is { } definition && sources.TryGetValue(definition.FilePath, out var source))
        {
            var dictionary = definition.FilePath == input.FilePath ? xml :
                WpfBindingMigrationEdits.TryRead(source.ToString(), settings.GlobalXmlnsPrefixes);
            var element = dictionary?.Root.DescendantsAndSelf().FirstOrDefault(node =>
                WpfBindingMigrationEdits.Position(node) == (definition.Line, definition.Column));
            if (dictionary is not null && element?.Attribute(XName.Get("Key", WpfXmlNamespaces.Xaml)) is { } key &&
                key.Value == match.Key && dictionary.TryGetValueSpan(key, out var start, out var end))
                target = new XamlBindingNavigation.Target(definition.FilePath, source, TextSpan.FromBounds(start, end), match.Key);
        }
        token.ThrowIfCancellationRequested();
        var result = new Analysis(input, options, match, mismatch, target);
        Interlocked.CompareExchange(ref slot.Value, result, cached);
        return result;
    }
}
