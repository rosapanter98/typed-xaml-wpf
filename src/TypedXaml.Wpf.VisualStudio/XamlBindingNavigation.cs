using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Generator.WPF;
using XamlToCSharpGenerator.WPF.Binding;

namespace TypedXaml.Wpf.VisualStudio;

internal static class XamlBindingNavigation
{
    internal sealed class Target(string path, SourceText text, TextSpan span, string name)
    {
        internal string Path { get; } = path;
        internal SourceText Text { get; } = text;
        internal TextSpan Span { get; } = span;
        internal string Name { get; } = name;

        internal bool Matches(string snapshot) =>
            snapshot.Length == Text.Length && Text.ContentEquals(SourceText.From(snapshot));

        internal bool SameDeclaration(Target other) =>
            XamlEditorDiagnostics.PathsEqual(Path, other.Path) && Span == other.Span && Text.ContentEquals(other.Text);

        internal string Label
        {
            get
            {
                var position = Text.Lines.GetLinePosition(Span.Start);
                return $"{Name} ({position.Line + 1}, {position.Character + 1})";
            }
        }
    }

    private static async Task<Target?> DeclarationAsync(Project project, IPropertySymbol property, CancellationToken token)
    {
        if (property.Locations.Length != 1 ||
            property.Locations[0] is not { SourceTree: { } tree } location ||
            project.GetDocument(tree)?.FilePath is not { } sourcePath || !Path.IsPathRooted(sourcePath)) return null;

        return new Target(Path.GetFullPath(sourcePath), await tree.GetTextAsync(token).ConfigureAwait(false),
            location.SourceSpan, property.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat));
    }

    // Hover and Go to Definition resolve all references in a page regardless of the caret.
    // Keep only one page per live compilation. Read fresh options before each lookup since
    // project default configuration can change independently of the Roslyn snapshot.
    private sealed class Page(XamlFileInput input, GeneratorOptions options, bool implicitExtensions,
        ImmutableArray<WpfBindingPropertyReference> references)
    {
        internal XamlFileInput Input { get; } = input;
        internal GeneratorOptions Options { get; } = options;
        internal bool ImplicitExtensions { get; } = implicitExtensions;
        internal ImmutableArray<WpfBindingPropertyReference> References { get; } = references;
    }

    private static readonly ConditionalWeakTable<Compilation, StrongBox<Page?>> PagesByCompilation = new();

    internal static ImmutableArray<WpfBindingPropertyReference> PropertyReferences(XamlFileInput input,
        Compilation compilation, GeneratorOptions options, bool implicitExtensions, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var slot = PagesByCompilation.GetOrCreateValue(compilation);
        var page = Volatile.Read(ref slot.Value);
        if (page is not null && page.Input == input && page.Options == options &&
            page.ImplicitExtensions == implicitExtensions)
            return page.References;

        var references = WpfBindingReferenceService.FindPropertyReferences(input, compilation, options, implicitExtensions, token);
        token.ThrowIfCancellationRequested();
        Interlocked.CompareExchange(ref slot.Value, new Page(input, options, implicitExtensions, references), page);
        return references;
    }

    internal static async Task<Target?> FindDefinitionAsync(IReadOnlyCollection<Project> contexts,
        IReadOnlyCollection<string> owners, string path, string text, TextSpan selection, CancellationToken token)
    {
        var projects = contexts.Where(p => p.Language == LanguageNames.CSharp).ToArray();
        if (!XamlBindingQuickFixProvider.HasCompleteFrameworkCoverage(projects, owners)) return null;
        Target? agreed = null;
        foreach (var project in projects)
        {
            token.ThrowIfCancellationRequested();
            var scope = await XamlBindingQuickFixProvider.GetEditorInputAsync(project, path, text, token)
                .ConfigureAwait(false);
            if (scope is not { } current) return null;
            var hits = PropertyReferences(current.Input, current.Compilation,
                current.Options, XamlBindingQuickFixProvider.UsesImplicitExtensions(project), token)
                .Where(reference => reference.Span.Contains(selection)).Take(2).ToArray();
            if (hits.Length != 1 ||
                await DeclarationAsync(project, hits[0].Property, token).ConfigureAwait(false) is not { } declaration ||
                agreed is not null && !agreed.SameDeclaration(declaration)) return null;
            agreed = declaration;
        }
        return agreed;
    }

    internal sealed class Search(Project project, Compilation compilation, IPropertySymbol property)
    {
        internal Project Project { get; } = project;
        internal Compilation Compilation { get; } = compilation;
        internal IPropertySymbol Property { get; } = property;
    }

    // The broker asks about availability as the caret moves. Resolve only the C# symbol here.
    // Compile the XAML pages when the user opens the references submenu or invokes the action.
    internal static async Task<ImmutableArray<Search>> FindPropertiesAsync(Solution solution, string path,
        Func<SourceText> getSource, TextSpan selection, CancellationToken token)
    {
        var searches = ImmutableArray.CreateBuilder<Search>();
        SourceText? source = null;
        Target? agreed = null;
        foreach (var id in solution.GetDocumentIdsWithFilePath(path))
        {
            token.ThrowIfCancellationRequested();
            if (solution.GetDocument(id) is not { } document ||
                !XamlBindingQuickFixProvider.IsNativeProject(document.Project)) continue;
            if (await document.GetSemanticModelAsync(token).ConfigureAwait(false) is not { } model ||
                selection.End > model.SyntaxTree.Length) return ImmutableArray<Search>.Empty;

            var symbol = await SymbolFinder.FindSymbolAtPositionAsync(model, selection.Start, solution.Workspace, token)
                .ConfigureAwait(false);
            if (symbol is not IPropertySymbol { IsIndexer: false, IsStatic: false } property ||
                !(await model.SyntaxTree.GetTextAsync(token).ConfigureAwait(false)).ContentEquals(source ??= getSource()) ||
                await DeclarationAsync(document.Project, property.OriginalDefinition, token).ConfigureAwait(false)
                    is not { } declaration || agreed is not null && !agreed.SameDeclaration(declaration))
                return ImmutableArray<Search>.Empty;
            agreed = declaration;
            searches.Add(new Search(document.Project, model.Compilation, property.OriginalDefinition));
        }
        return searches.ToImmutable();
    }

    internal static IEnumerable<AdditionalText> Pages(Project project) =>
        project.AnalyzerOptions.AdditionalFiles.Where(file => Path.IsPathRooted(file.Path) &&
            string.Equals(Path.GetExtension(file.Path), ".xaml", StringComparison.OrdinalIgnoreCase))
            .GroupBy(file => Path.GetFullPath(file.Path), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).Select(group => group.Single());

    // Numeric XML entities and C# escapes can spell identifiers indirectly.
    internal static bool MayReference(string markup, string property) =>
        markup.IndexOf(property, StringComparison.Ordinal) >= 0 ||
        markup.IndexOf("&#", StringComparison.Ordinal) >= 0 ||
        markup.IndexOf(@"\u", StringComparison.OrdinalIgnoreCase) >= 0;

    internal static ImmutableArray<Target> FindReferences(ImmutableArray<Search> searches,
        IReadOnlyDictionary<string, SourceText?> openPages, CancellationToken token)
    {
        var found = new Dictionary<string, Dictionary<TextSpan, Target>>(StringComparer.OrdinalIgnoreCase);
        foreach (var search in searches)
        {
            token.ThrowIfCancellationRequested();
            var project = search.Project;
            var options = XamlBindingQuickFixProvider.GetOptions(project, search.Compilation, token);
            if (options is null) continue;
            foreach (var file in Pages(project))
            {
                token.ThrowIfCancellationRequested();
                var metadata = project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GetOptions(file);
                if (WpfNativeDesignTimeItem.Read(metadata, includeMigration: true) is not { } page ||
                    string.IsNullOrWhiteSpace(page.TargetPath)) continue;

                var path = Path.GetFullPath(file.Path);
                var source = openPages.TryGetValue(path, out var open) ? open : file.GetText(token);
                if (source is null) continue;
                var markup = source.ToString();
                if (!MayReference(markup, search.Property.Name)) continue;
                var input = new XamlFileInput(path, page.TargetPath!, page.Application ? "ApplicationDefinition" : "Page",
                    markup);
                foreach (var reference in WpfBindingReferenceService.FindPropertyReferences(input, search.Compilation,
                    options, XamlBindingQuickFixProvider.UsesImplicitExtensions(project), token))
                {
                    if (!SymbolEqualityComparer.Default.Equals(search.Property, reference.Property)) continue;
                    if (!found.TryGetValue(path, out var results))
                        found.Add(path, results = new Dictionary<TextSpan, Target>());
                    results[reference.Span] = new Target(path, source, reference.Span, page.TargetPath!);
                }
            }
        }
        return found.Values.SelectMany(results => results.Values)
            .OrderBy(target => target.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(target => target.Span.Start).ToImmutableArray();
    }
}
