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
using TypedXaml.Wpf.Generator;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Native;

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

    internal static async Task<Target?> DeclarationAsync(Project project, ISymbol symbol, CancellationToken token)
    {
        if (symbol.Locations.Length != 1 ||
            symbol.Locations[0] is not { SourceTree: { } tree } location ||
            project.Solution.GetDocument(tree)?.FilePath is not { } sourcePath || !Path.IsPathRooted(sourcePath)) return null;

        return new Target(Path.GetFullPath(sourcePath), await tree.GetTextAsync(token).ConfigureAwait(false),
            location.SourceSpan, symbol.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat));
    }

    // Hover and Go to Definition resolve all references in a page regardless of the caret.
    // Keep only one page per live compilation. Read fresh options before each lookup since
    // project default configuration can change independently of the Roslyn snapshot.
    internal sealed class Page(XamlFileInput input, GeneratorOptions options, bool implicitExtensions, bool implicitProperties,
        bool deferredImages, bool editor36, bool grid37, bool editor37, bool editor38, bool grid39, bool editor39,
        bool editor310, bool editor311, bool directBindings, bool report, bool twoWay,
        ImmutableArray<WpfBindingPropertyReference> references,
        ImmutableArray<WpfBindingExplanation> explanations, ImmutableArray<WpfLocalizationReference> localizations,
        ImmutableArray<WpfFormHandlerReference> handlers, ImmutableArray<WpfNotificationCorrection> notifications,
        ImmutableArray<WpfGenericTypeReference> genericTypes, ImmutableArray<WpfNamedElementReference> namedElements)
    {
        internal XamlFileInput Input { get; } = input;
        internal GeneratorOptions Options { get; } = options;
        internal bool ImplicitExtensions { get; } = implicitExtensions;
        internal bool ImplicitProperties { get; } = implicitProperties;
        internal bool DeferredImages { get; } = deferredImages;
        internal bool Editor36 { get; } = editor36;
        internal bool Grid37 { get; } = grid37;
        internal bool Editor37 { get; } = editor37;
        internal bool Editor38 { get; } = editor38;
        internal bool Grid39 { get; } = grid39;
        internal bool Editor39 { get; } = editor39;
        internal bool Editor310 { get; } = editor310;
        internal bool Editor311 { get; } = editor311;
        internal bool DirectBindings { get; } = directBindings;
        internal bool Report { get; } = report;
        internal bool TwoWay { get; } = twoWay;
        internal ImmutableArray<WpfBindingExplanation> Explanations { get; } = explanations;
        internal ImmutableArray<WpfBindingPropertyReference> References { get; } = references;
        internal ImmutableArray<WpfLocalizationReference> Localizations { get; } = localizations;
        internal ImmutableArray<WpfFormHandlerReference> Handlers { get; } = handlers;
        internal ImmutableArray<WpfNotificationCorrection> Notifications { get; } = notifications;
        internal ImmutableArray<WpfGenericTypeReference> GenericTypes { get; } = genericTypes;
        internal ImmutableArray<WpfNamedElementReference> NamedElements { get; } = namedElements;
    }

    private static readonly ConditionalWeakTable<Compilation, StrongBox<Page?>> PagesByCompilation = new();

    internal static ImmutableArray<WpfBindingPropertyReference> PropertyReferences(XamlFileInput input,
        Compilation compilation, GeneratorOptions options, Project project, CancellationToken token) =>
        GetPage(input, compilation, options, project, token, includeExplanations: false).References;

    internal static Page GetPage(XamlFileInput input, Compilation compilation, GeneratorOptions options,
        Project project, CancellationToken token, bool includeExplanations = true)
    {
        token.ThrowIfCancellationRequested();
        var implicitExtensions = XamlBindingQuickFixProvider.UsesImplicitExtensions(project);
        var implicitProperties = XamlBindingQuickFixProvider.UsesImplicitProperties(project);
        var deferredImages = XamlFormProperties.Supports(project, "Image.Phase");
        var editor36 = XamlBindingQuickFixProvider.SupportsEditor36(project);
        var grid37 = XamlFormProperties.SupportsGrid37(project);
        var editor37 = XamlBindingQuickFixProvider.SupportsEditor37(project);
        var editor38 = XamlBindingQuickFixProvider.SupportsEditor38(project);
        var grid39 = XamlFormProperties.SupportsGrid39(project);
        var editor39 = XamlBindingQuickFixProvider.SupportsEditor39(project);
        var editor310 = XamlBindingQuickFixProvider.SupportsEditor310(project);
        var editor311 = XamlBindingQuickFixProvider.SupportsEditor311(project);
        var global = project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions;
        var directBindings = includeExplanations && WpfNativeDesignTimeOptions.IsTrue(global, "TypedXamlDirectBindings");
        var report = directBindings && WpfNativeDesignTimeOptions.IsTrue(global, "TypedXamlDirectBindingsReport");
        var twoWay = directBindings && WpfNativeDesignTimeOptions.IsTrue(global, "TypedXamlDirectTwoWayBindings");
        var slot = PagesByCompilation.GetOrCreateValue(compilation);
        var page = Volatile.Read(ref slot.Value);
        if (page is not null && page.Input == input && page.Options == options &&
            page.ImplicitExtensions == implicitExtensions && page.ImplicitProperties == implicitProperties &&
            page.DeferredImages == deferredImages && page.Editor36 == editor36 && page.Grid37 == grid37 &&
            page.Editor37 == editor37 && page.Editor38 == editor38 && page.Grid39 == grid39 && page.Editor39 == editor39 &&
            page.Editor310 == editor310 && page.Editor311 == editor311 &&
            (!includeExplanations || (page.DirectBindings == directBindings && page.Report == report && page.TwoWay == twoWay)))
            return page;

        var explanations = directBindings ? ImmutableArray.CreateBuilder<WpfBindingExplanation>() : null;
        var localizations = editor36 ? ImmutableArray.CreateBuilder<WpfLocalizationReference>() : null;
        var handlers = editor39 ? ImmutableArray.CreateBuilder<WpfFormHandlerReference>(0) : null;
        var notifications = editor310 ? ImmutableArray.CreateBuilder<WpfNotificationCorrection>(0) : null;
        var genericTypes = editor310 ? ImmutableArray.CreateBuilder<WpfGenericTypeReference>(0) : null;
        var namedElements = editor311 ? ImmutableArray.CreateBuilder<WpfNamedElementReference>(0) : null;
        var references = WpfBindingReferenceService.FindPropertyReferences(input, compilation, options, token,
            directOnly: false, implicitExtensions, includeProjectReferences: true, implicitProperties: implicitProperties,
            includeDeferredImages: deferredImages, explanations: explanations, directTwoWayBindings: twoWay,
            localizations: localizations, supportsEditor36: editor36, supportsGrid37: grid37, supportsEditor37: editor37,
            supportsEditor38: editor38, supportsGrid39: grid39, supportsEditor39: editor39, handlers: handlers,
            notifications: notifications, supportsEditor310: editor310, genericTypes: genericTypes, supportsEditor311: editor311,
            namedElements: namedElements);
        token.ThrowIfCancellationRequested();
        var current = new Page(input, options, implicitExtensions, implicitProperties, deferredImages, editor36, grid37,
            editor37, editor38, grid39, editor39, editor310, editor311, directBindings, report, twoWay, references,
            explanations?.ToImmutable() ?? ImmutableArray<WpfBindingExplanation>.Empty,
            localizations?.ToImmutable() ?? ImmutableArray<WpfLocalizationReference>.Empty,
            handlers?.ToImmutable() ?? ImmutableArray<WpfFormHandlerReference>.Empty,
            notifications?.ToImmutable() ?? ImmutableArray<WpfNotificationCorrection>.Empty,
            genericTypes?.ToImmutable() ?? ImmutableArray<WpfGenericTypeReference>.Empty,
            namedElements?.ToImmutable() ?? ImmutableArray<WpfNamedElementReference>.Empty);
        Interlocked.CompareExchange(ref slot.Value, current, page);
        return current;
    }

    internal static async Task<Target?> FindDefinitionAsync(IReadOnlyCollection<Project> contexts,
        IReadOnlyCollection<string> owners, string path, string text, TextSpan selection, CancellationToken token,
        List<WpfNotificationCorrection.Edit>? notifications = null, bool navigateCommands = false)
    {
        var projects = contexts.Where(p => p.Language == LanguageNames.CSharp).ToArray();
        if (!XamlBindingQuickFixProvider.HasCompleteFrameworkCoverage(projects, owners)) return null;
        Target? agreed = null;
        List<WpfNotificationCorrection.Edit>? changes = null;
        foreach (var project in projects)
        {
            token.ThrowIfCancellationRequested();
            var scope = await XamlBindingQuickFixProvider.GetEditorInputAsync(project, path, text, token)
                .ConfigureAwait(false);
            if (scope is not { } current) return null;
            var page = GetPage(current.Input, current.Compilation, current.Options, project, token, includeExplanations: false);
            var hits = page.References
                .Where(reference => reference.Span.Contains(selection)).Take(2).ToArray();
            Target? declaration;
            if (hits.Length == 1)
            {
                ISymbol member = hits[0].Property;
                if (navigateCommands && page.Editor310 &&
                    XamlRelayCommand.Resolve(hits[0].Property, project, current.Compilation, token) is { } command)
                    member = command.Execute;
                declaration = await DeclarationAsync(project, member, token).ConfigureAwait(false);
                if (page.Notifications.IsDefaultOrEmpty) notifications = null;
                if (notifications is not null)
                {
                    var candidates = NotificationEdits(page, hits[0], current.Compilation, project, projects, token);
                    changes = changes is null ? candidates.ToList() : changes.Intersect(candidates).ToList();
                    if (changes.Count == 0) notifications = null;
                }
            }
            else if (hits.Length == 0)
            {
                notifications = null;
                var handler = page.Handlers.FirstOrDefault(h => h.MethodSpan.Contains(selection));
                if (handler.Method is not null)
                    declaration = await DeclarationAsync(project, handler.Method, token).ConfigureAwait(false);
                else if (page.NamedElements.FirstOrDefault(n => n.Usage.Contains(selection)) is { Name: { } name } element)
                    declaration = new Target(path, SourceText.From(text), element.Declaration, name);
                else if (page.GenericTypes.FirstOrDefault(g => g.Argument.Contains(selection) ||
                    g.Directive.Contains(selection)) is { Control: { } control } generic)
                    declaration = await DeclarationAsync(project, generic.Argument.Contains(selection)
                        ? generic.Type.OriginalDefinition : control.OriginalDefinition, token).ConfigureAwait(false);
                else
                {
                    var locHits = page.Localizations.Where(loc => loc.KeySpan.Contains(selection)).Take(2).ToArray();
                    declaration = locHits.Length == 1
                        ? await DeclarationAsync(project, locHits[0].Property, token).ConfigureAwait(false)
                        : XamlTemplateEditor.Definition(project, current.Input, current.Compilation, current.Options, selection, token);
                }
            }
            else
                declaration = null;
            if (declaration is null || agreed is not null && !agreed.SameDeclaration(declaration)) return null;
            agreed = declaration;
        }
        if (changes is not null) notifications?.AddRange(changes);
        return agreed;
    }

    private static IEnumerable<WpfNotificationCorrection.Edit> NotificationEdits(Page page,
        WpfBindingPropertyReference reference, Compilation compilation, Project project, Project[] contexts, CancellationToken token)
    {
        foreach (var missing in page.Notifications)
        {
            if (!missing.Value.Contains(reference.Span) || missing.Source.DeclaringSyntaxReferences.Length != 1) continue;
            var source = missing.Source.DeclaringSyntaxReferences[0];
            if (project.GetDocument(source.SyntaxTree) is not { FilePath: { } path } document ||
                !project.DocumentIds.Contains(document.Id) || !Path.IsPathRooted(path) ||
                !XamlEditorDiagnostics.PathsEqual(path, source.SyntaxTree.FilePath)) continue;

            // Do not silently change a linked model also compiled in another project.
            var linked = project.Solution.GetDocumentIdsWithFilePath(path);
            if (linked.Length != contexts.Length ||
                contexts.Any(context => linked.Count(id => id.ProjectId == context.Id) != 1)) continue;
            if (missing.Create(compilation, reference, token) is { } edit) yield return edit;
        }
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
                document.Project.Language != LanguageNames.CSharp || !HasNativeConsumer(document.Project)) continue;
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
        // A use in one WPF project must lead back to the model's declaration.
        // Its sibling consumers are otherwise invisible to the dependency walk.
        if (agreed is not null && !XamlEditorDiagnostics.PathsEqual(path, agreed.Path))
            return await FindPropertiesAsync(solution, agreed.Path, () => agreed.Text, agreed.Span, token)
                .ConfigureAwait(false);
        return searches.ToImmutable();
    }

    private static bool HasNativeConsumer(Project project)
    {
        if (XamlBindingQuickFixProvider.IsNativeProject(project)) return true;
        var solution = project.Solution;
        return solution.GetProjectDependencyGraph().GetProjectsThatTransitivelyDependOnThisProject(project.Id)
            .Any(id => solution.GetProject(id) is { } user && XamlBindingQuickFixProvider.IsNativeProject(user));
    }

    // Do not load dependent compilations during caret movement. Resolve the declaration in
    // each consuming compilation on demand, through Roslyn's actual project references.
    internal static async Task<ImmutableArray<Search>> FindConsumersAsync(
        ImmutableArray<Search> declarations, CancellationToken token)
    {
        var consumers = new Dictionary<ProjectId, Search>();
        foreach (var declaration in declarations)
        {
            var source = declaration.Project;
            if (XamlBindingQuickFixProvider.IsNativeProject(source)) consumers[source.Id] = declaration;
            var graph = source.Solution.GetProjectDependencyGraph();
            foreach (var id in graph.GetProjectsThatTransitivelyDependOnThisProject(source.Id))
            {
                token.ThrowIfCancellationRequested();
                if (source.Solution.GetProject(id) is not { } project ||
                    !XamlBindingQuickFixProvider.IsNativeProject(project)) continue;
                var compilation = await project.GetCompilationAsync(token).ConfigureAwait(false);
                if (compilation is null) return ImmutableArray<Search>.Empty;
                var matches = SymbolFinder.FindSimilarSymbols(declaration.Property, compilation, token)
                    .Where(p => SymbolEqualityComparer.Default.Equals(p.ContainingAssembly, declaration.Compilation.Assembly) ||
                        source.Solution.GetProject(p.ContainingAssembly, token)?.Id == source.Id)
                    .Take(2).ToArray();
                if (matches.Length != 1 || matches[0].DeclaringSyntaxReferences.Length != 1 ||
                    consumers.TryGetValue(id, out var existing) &&
                    !SymbolEqualityComparer.Default.Equals(existing.Property, matches[0]))
                    return ImmutableArray<Search>.Empty;
                consumers[id] = new Search(project, compilation, matches[0]);
            }
        }
        return consumers.Values.ToImmutableArray();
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
                foreach (var reference in PropertyReferences(input, search.Compilation, options, project, token))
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
