using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel.Composition;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.LanguageServices;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Operations;
using Microsoft.VisualStudio.Utilities;
using XamlToCSharpGenerator.Compiler;
using XamlToCSharpGenerator.Core.Configuration;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Generator;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.VisualStudio;

[Export(typeof(ISuggestedActionsSourceProvider))]
[Name("Typed XAML binding migration")]
[ContentType("XAML")]
[ContentType("CSharp")]
[SuggestedActionPriority(DefaultOrderings.Default)]
internal sealed class XamlBindingQuickFixProvider : ISuggestedActionsSourceProvider
{
    private const string ActionLabel = "Convert to {tx:Bind}";
    private const string Category = PredefinedSuggestedActionCategoryNames.CodeFix;
    private readonly ITextDocumentFactoryService documents;
    private readonly VisualStudioWorkspace workspace;
    private readonly IVsEditorAdaptersFactoryService adapters;
    private readonly IServiceProvider services;
    private readonly ITextBufferUndoManagerProvider undoManagers;
    private readonly ISuggestedActionCategorySet actionCategories;

    [ImportingConstructor]
    public XamlBindingQuickFixProvider(ITextDocumentFactoryService documents, VisualStudioWorkspace workspace,
        [Import(typeof(SVsServiceProvider))] IServiceProvider services, ITextBufferUndoManagerProvider undoManagers,
        ISuggestedActionCategoryRegistryService categories, IVsEditorAdaptersFactoryService adapters)
    {
        this.documents = documents;
        this.workspace = workspace;
        this.adapters = adapters;
        this.services = services;
        this.undoManagers = undoManagers;
        actionCategories = categories.CreateSuggestedActionCategorySet(new[] { Category });
    }

    public ISuggestedActionsSource? CreateSuggestedActionsSource(ITextView textView, ITextBuffer textBuffer)
        => textView is null || textBuffer is null ? null : new ActionSource(this, textView, textBuffer);

    internal static bool HasCompleteFrameworkCoverage(IReadOnlyCollection<Project> contexts,
        IReadOnlyCollection<string> owners)
    {
        if (owners.Count == 0 || contexts.Count < owners.Count) return false;
        var byOwner = contexts.ToLookup(project => project.FilePath is { } path && Path.IsPathRooted(path)
            ? Path.GetFullPath(path) : string.Empty, StringComparer.OrdinalIgnoreCase);
        var expectedOwners = new HashSet<string>(owners, StringComparer.OrdinalIgnoreCase);
        if (byOwner.Contains(string.Empty) || !expectedOwners.SetEquals(byOwner.Select(group => group.Key)))
            return false;

        foreach (var group in byOwner)
        {
            HashSet<string>? expectedFrameworks = null;
            var loadedFrameworks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var context in group)
            {
                var global = context.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions;
                if (!global.TryGetValue("build_property.TypedXamlDesignTimeTargetFramework", out var active) ||
                    string.IsNullOrWhiteSpace(active) ||
                    !global.TryGetValue("build_property.TypedXamlDesignTimeTargetFrameworks", out var declared))
                    return false;

                var current = active!.Trim();
                var declaredFrameworks = string.IsNullOrWhiteSpace(declared)
                    ? new[] { current }
                    : declared!.Split(',').Select(framework => framework.Trim())
                        .Where(framework => framework.Length != 0).ToArray();
                var required = new HashSet<string>(declaredFrameworks, StringComparer.OrdinalIgnoreCase);
                if (required.Count != declaredFrameworks.Length || !required.Contains(current) ||
                    !loadedFrameworks.Add(current) ||
                    expectedFrameworks is not null && !expectedFrameworks.SetEquals(required))
                    return false;
                expectedFrameworks = required;
            }

            if (expectedFrameworks is null || !expectedFrameworks.SetEquals(loadedFrameworks))
                return false;
        }

        return true;
    }

    internal static async Task<WpfBindingMigrationQuickFix?> FindAgreedProjectFixAsync(
        IReadOnlyCollection<Project> contexts, IReadOnlyCollection<string> owners,
        string path, string text, TextSpan selection, CancellationToken token)
    {
        // Visual Studio can track XAML documents in a XAML-language workspace project
        // with the same project path as the owning C# compilations.
        var csharpContexts = contexts.Where(context => context.Language == LanguageNames.CSharp).ToArray();
        if (!HasCompleteFrameworkCoverage(csharpContexts, owners)) return null;

        WpfBindingMigrationQuickFix? agreed = null;
        foreach (var context in csharpContexts)
        {
            token.ThrowIfCancellationRequested();
            var candidate = await FindProjectFixAsync(context, path, text, selection, token).ConfigureAwait(false);
            if (candidate is null || agreed is not null && !SameFix(agreed, candidate))
                return null;
            agreed = candidate;
        }
        return agreed;
    }

    internal static async Task<WpfBindingMigrationQuickFix?> FindProjectFixAsync(Project project, string path,
        string text, TextSpan selection, CancellationToken token)
    {
        var selected = await GetEditorInputAsync(project, path, text, token).ConfigureAwait(false);
        if (selected is not { } scope) return null;
        var (input, compilation, generatorOptions, dictionary) = scope;
        var editor36 = SupportsEditor36(project);
        var editor37 = SupportsEditor37(project);
        var editor310 = SupportsEditor310(project);
        var editor311 = SupportsEditor311(project);
        // The VSIX's own compiler understands the inferred item scope. Keep its fixes
        // out of older consumers while preserving unrelated bindings on the same page.
        if (!editor310 && text.IndexOf(":TypeArguments", StringComparison.Ordinal) >= 0 &&
            WpfBindingMigrationEdits.TryRead(text, WpfFrameworkProfile.Instance.BuildParserSettings(
                compilation, generatorOptions).GlobalXmlnsPrefixes)?.IsGenericControlAttribute(selection) == true)
            return null;
        if (WpfBindingMigrationService.FindNamespaceImport(input, compilation, selection, generatorOptions, editor36, editor37,
                SupportsEditor39(project), editor310, editor311) is { } import)
            return import;
        if (XamlTemplatePartEditor.Find(project, input, compilation, generatorOptions, selection, token)?.Fix(text) is { } part)
            return part;
        if (XamlMissingTemplatePart.Find(project, input, compilation, generatorOptions, selection, token) is { } missing)
            return missing;
        if (!dictionary && XamlTemplateEditor.Fix(project, input, compilation, generatorOptions, selection, token) is { } template)
            return template;
        if (!dictionary && SupportsEditor38(project) && WpfEnumSwitchCases.Find(input, compilation, generatorOptions,
                selection, UsesImplicitProperties(project), UsesImplicitExtensions(project), token) is { } cases)
            return cases;
        if (XamlCompactAction.Find(input, compilation, generatorOptions, dictionary, selection,
            UsesImplicitProperties(project), UsesImplicitExtensions(project), SupportsSelectionShorthand(project),
            project, token) is { } compact)
            return compact;
        var implicitExtensions = UsesImplicitExtensions(project);
        var implicitProperties = UsesImplicitProperties(project);
        var conversion = dictionary ? null :
            WpfBindingMigrationService.FindQuickFix(input, compilation, selection, generatorOptions, implicitExtensions, token);
        var fix = conversion ?? WpfBindingMigrationService.FindTypoFix(input, compilation, selection, generatorOptions,
            namespaceOnly: dictionary, implicitExtensions: implicitExtensions, implicitProperties: implicitProperties, token,
            supportsEditor310: editor310, supportsEditor311: editor311);
        if (editor36)
        {
            fix ??= WpfBindingMigrationService.FindLocalizationKeyFix(input, compilation, selection, generatorOptions,
                namespaceOnly: dictionary, implicitExtensions: implicitExtensions, implicitProperties: implicitProperties, token,
                supportsEditor37: editor37);
            fix ??= FindThemeParityFix(project, input, compilation, generatorOptions, selection, token);
        }
        if (fix is not null || dictionary ||
            !WpfNativeDesignTimeOptions.IsTrue(project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions, "TypedXamlValidateBindings"))
            return fix;

        return WpfBindingMigrationService.FindOrdinaryTypoFix(input, compilation, selection, generatorOptions, token);
    }

    internal static bool SupportsEditor36(Project project) =>
        WpfNativeDesignTimeOptions.IsTrue(project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions,
            "_TypedXamlSupportsEditor36");

    internal static bool SupportsEditor37(Project project) =>
        WpfNativeDesignTimeOptions.IsTrue(project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions,
            "_TypedXamlSupportsEditor37");

    internal static bool SupportsEditor38(Project project) =>
        WpfNativeDesignTimeOptions.IsTrue(project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions,
            "_TypedXamlSupportsEditor38");

    internal static bool SupportsEditor39(Project project) =>
        WpfNativeDesignTimeOptions.IsTrue(project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions,
            "_TypedXamlSupportsEditor39");

    internal static bool SupportsEditor310(Project project) =>
        WpfNativeDesignTimeOptions.IsTrue(project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions,
            "_TypedXamlSupportsEditor310");

    internal static bool SupportsEditor311(Project project) =>
        WpfNativeDesignTimeOptions.IsTrue(project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions,
            "_TypedXamlSupportsEditor311");

    internal static bool SupportsSelectionShorthand(Project project) =>
        WpfNativeDesignTimeOptions.IsTrue(project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions,
            "_TypedXamlSupportsSelectionShorthand");

    internal static bool UsesImplicitProperties(Project project) =>
        WpfNativeDesignTimeOptions.IsTrue(project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions,
            "TypedXamlImplicitProperties");

    internal static bool UsesImplicitExtensions(Project project) =>
        WpfNativeDesignTimeOptions.IsTrue(project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions,
            "TypedXamlImplicitExtensions");

    internal static bool IsNativeProject(Project project)
        => project.Language == LanguageNames.CSharp &&
           WpfNativeDesignTimeOptions.IsEnabled(project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions);

    internal static GeneratorOptions? GetOptions(Project project, Compilation compilation, CancellationToken token)
    {
        var options = project.AnalyzerOptions;
        var generatorOptions = XamlSourceGeneratorCompilerHost.GetGeneratorOptions(compilation,
            options.AnalyzerConfigOptionsProvider, options.AdditionalFiles, WpfFrameworkProfile.Instance,
            out var issues, token);
        return issues.Any(issue => issue.Severity == XamlSourceGenConfigurationIssueSeverity.Error)
            ? null : generatorOptions;
    }

    internal static async Task<(XamlFileInput Input, Compilation Compilation, GeneratorOptions Options, bool Dictionary)?>
        GetEditorInputAsync(Project project, string path, string text, CancellationToken token, bool selectedOnly = false)
    {
        if (!IsNativeProject(project)) return null;
        var options = project.AnalyzerOptions;
        var provider = options.AnalyzerConfigOptionsProvider;

        var matchingFiles = options.AdditionalFiles.Where(file => PathsEqual(file.Path, path)).ToArray();
        if (matchingFiles.Length != 1) return null;
        var metadata = provider.GetOptions(matchingFiles[0]);
        var item = WpfNativeDesignTimeItem.Read(metadata, includeMigration: !selectedOnly);
        if (item is not { } page || string.IsNullOrWhiteSpace(page.TargetPath)) return null;

        var compilation = await project.GetCompilationAsync(token).ConfigureAwait(false);
        if (compilation is null || GetOptions(project, compilation, token) is not { } generatorOptions) return null;
        var input = new XamlFileInput(path, page.TargetPath!, page.Application ? "ApplicationDefinition" : "Page", text);
        return (input, compilation, generatorOptions, page.Dictionary);
    }

    private static WpfBindingMigrationQuickFix? FindThemeParityFix(Project project, XamlFileInput input,
        Compilation compilation, GeneratorOptions options, TextSpan selection, CancellationToken token)
    {
        if (!WpfBindingMigrationService.CanOfferThemeParityFix(input, compilation, selection, options))
            return null;

        var analyzer = project.AnalyzerOptions;
        var provider = analyzer.AnalyzerConfigOptionsProvider;
        var globals = provider.GlobalOptions;
        var implicitProperties = UsesImplicitProperties(project);
        var implicitExtensions = UsesImplicitExtensions(project);
        new WpfAnalyzerConfigOptions(globals).TryGetValue("build_property.AvaloniaSourceGenGlobalXmlnsPrefixes", out var aliases);
        var discovery = new WpfNativeXamlDiscovery(aliases, implicitProperties, implicitExtensions, options.ImplicitProjectNamespacesEnabled);
        var peerInputs = new List<XamlFileInput>();
        foreach (var page in WpfNativeDesignTimeSupport.GetInputs(analyzer.AdditionalFiles, provider, token,
            (_, _) => { }, includeResourceContext: true, discovery: discovery, compilation: compilation))
        {
            if (XamlEditorDiagnostics.PathsEqual(page.Input.FilePath, input.FilePath)) continue;
            peerInputs.Add(page.Input);
        }
        if (peerInputs.Count == 0) return null;

        var profile = WpfFrameworkProfile.Instance;
        var settings = profile.BuildParserSettings(compilation, options);
        var parser = profile.CreateNativeParser(compilation, options, settings);
        var referenced = WpfNativeDesignTimeSupport.ReadReferencedResources(compilation, parser, globals, token);
        globals.TryGetValue("build_property._TypedXamlDesignTimeResourceConstants", out var constants);
        var resourceConstants = WpfNativeThemeParity.ParseResourceConstants(constants);
        return WpfBindingMigrationService.FindThemeParityFix(
            input, peerInputs, referenced, compilation, selection, options, resourceConstants, token);
    }

    private static bool PathsEqual(string? first, string second)
        => !string.IsNullOrEmpty(first) && Path.IsPathRooted(first) &&
           string.Equals(Path.GetFullPath(first), second, StringComparison.OrdinalIgnoreCase);

    private static bool SameFix(WpfBindingMigrationQuickFix first, WpfBindingMigrationQuickFix second)
        => first.AttributeSpan.Equals(second.AttributeSpan) && first.Edits.SequenceEqual(second.Edits) &&
           first.ImportsTypedNamespace == second.ImportsTypedNamespace &&
           first.IsPrefixCompletion == second.IsPrefixCompletion && first.SuggestedPart == second.SuggestedPart &&
           first.AddedPart == second.AddedPart && first.EnumCases == second.EnumCases &&
           first.SuggestedTemplate == second.SuggestedTemplate && first.CompactSpelling == second.CompactSpelling &&
           string.Equals(first.SuggestedMember, second.SuggestedMember, StringComparison.Ordinal) &&
           string.Equals(first.SuggestedLocalizationKey, second.SuggestedLocalizationKey, StringComparison.Ordinal) &&
           string.Equals(first.SuggestedThemeResource, second.SuggestedThemeResource, StringComparison.Ordinal) &&
           string.Equals(first.SuggestedThemeSource, second.SuggestedThemeSource, StringComparison.Ordinal) &&
           string.Equals(first.SourceSnapshot, second.SourceSnapshot, StringComparison.Ordinal);

    internal static string? GetActionPreview(WpfBindingMigrationQuickFix fix) =>
        fix.EnumCases?.Preview(fix) ?? (fix.AddedPart is null ? null : XamlMissingTemplatePart.Preview(fix));

    internal static string GetActionLabel(WpfBindingMigrationQuickFix fix)
    {
        if (fix.ImportsTypedNamespace) return "Import xmlns:tx for Typed XAML";
        if (fix.EnumCases is { } cases) return cases.OverridesDefault
            ? "Add missing enum cases (blank branches override Default)"
            : "Add missing enum cases";
        if (fix.CompactSpelling is { } alias) return "Use compact spelling '" + alias + "'";
        if (fix.AddedPart is { } required) return "Add required template part '" + required + "'";
        if (fix.SuggestedPart is { } part) return "Use template part '" + part + "'";
        if (fix.SuggestedTemplate is { } key) return "Use compatible data template '" + key + "'";
        if (fix.SuggestedThemeResource is { } themeResource)
            return fix.SuggestedThemeSource is { Length: > 0 } themeSource
                ? "Add missing resource '" + themeResource + "' from '" + themeSource + "'"
                : "Add missing resource '" + themeResource + "'";
        if (fix.SuggestedLocalizationKey is { } locKey)
            return fix.IsPrefixCompletion ? "Complete localization key with '" + locKey + "'" :
                "Replace localization key with '" + locKey + "'";
        if (fix.SuggestedMember is { } suggested)
            return fix.IsPrefixCompletion ? "Complete binding property with '" + suggested + "'" :
                "Replace binding property with '" + suggested + "'";

        var replacement = fix.Edits.FirstOrDefault(edit => edit.NewText.StartsWith("{", StringComparison.Ordinal))?.NewText;
        var label = replacement?.Split(' ')[0] switch
        {
            "{Bind" => "Convert to {Bind}",
            "{Visible" => "Convert to {Visible}",
            { } name when name.EndsWith(":Visible", StringComparison.Ordinal) => "Convert to {tx:Visible}",
            _ => ActionLabel
        };
        return fix.Edits.Any(edit => edit.OldText.Length == 0 &&
            edit.NewText.IndexOf(":Scope.DataType=", StringComparison.Ordinal) >= 0)
            ? label + " and declare the runtime data type" : label;
    }

    private sealed class Proposal
    {
        internal Proposal(Solution solution, string path, IReadOnlyCollection<string> owners,
            SnapshotSpan selection, WpfBindingMigrationQuickFix fix)
        {
            Solution = solution;
            Path = path;
            Owners = owners.ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);
            Selection = selection;
            Fix = fix;
        }

        internal Solution Solution { get; }
        internal string Path { get; }
        internal ImmutableHashSet<string> Owners { get; }
        internal SnapshotSpan Selection { get; }
        internal WpfBindingMigrationQuickFix Fix { get; }

        internal bool HasSameOwnership(string path, IEnumerable<string> owners)
            => string.Equals(Path, path, StringComparison.OrdinalIgnoreCase) && Owners.SetEquals(owners);
    }

    private sealed class ActionSource : IAsyncSuggestedActionsSource
    {
        private readonly XamlBindingQuickFixProvider provider;
        private readonly ITextView view;
        private readonly ITextBuffer buffer;
        private int disposed;

        internal ActionSource(XamlBindingQuickFixProvider provider, ITextView view, ITextBuffer buffer)
        {
            this.provider = provider;
            this.view = view;
            this.buffer = buffer;
            buffer.Changed += OnBufferChanged;
        }

        public event EventHandler<EventArgs>? SuggestedActionsChanged;

        public async Task<bool> HasSuggestedActionsAsync(ISuggestedActionCategorySet requestedActionCategories,
            SnapshotSpan range, CancellationToken cancellationToken)
            => AcceptsCategory(requestedActionCategories) &&
               await GetActionSetAsync(range, cancellationToken).ConfigureAwait(false) is not null;

        public async Task<ISuggestedActionCategorySet?> GetSuggestedActionCategoriesAsync(
            ISuggestedActionCategorySet requestedActionCategories, SnapshotSpan range,
            CancellationToken cancellationToken)
            => await HasSuggestedActionsAsync(requestedActionCategories, range, cancellationToken).ConfigureAwait(false)
                ? provider.actionCategories : null;

        public async Task GetSuggestedActionsAsync(ISuggestedActionCategorySet requestedActionCategories,
            SnapshotSpan range, ImmutableArray<ISuggestedActionSetCollector> suggestedActionSetCollectors,
            CancellationToken cancellationToken)
        {
            try
            {
                if (suggestedActionSetCollectors.IsDefaultOrEmpty || !AcceptsCategory(requestedActionCategories))
                    return;
                var actions = await GetActionSetAsync(range, cancellationToken).ConfigureAwait(false);
                if (actions is not null) suggestedActionSetCollectors[0].Add(actions);
            }
            finally
            {
                if (!suggestedActionSetCollectors.IsDefault)
                    foreach (var collector in suggestedActionSetCollectors)
                        collector.Complete();
            }
        }

        public IEnumerable<SuggestedActionSet> GetSuggestedActions(ISuggestedActionCategorySet requestedActionCategories,
            SnapshotSpan range, CancellationToken cancellationToken)
            => Array.Empty<SuggestedActionSet>();

        public bool TryGetTelemetryId(out Guid telemetryId)
        {
            telemetryId = Guid.Empty;
            return false;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
                buffer.Changed -= OnBufferChanged;
        }

        private static bool AcceptsCategory(ISuggestedActionCategorySet categories)
            => categories.Contains(Category) || categories.Contains(PredefinedSuggestedActionCategoryNames.Any);

        private bool IsCurrent(ITextSnapshot snapshot)
            => Volatile.Read(ref disposed) == 0 && ReferenceEquals(snapshot, buffer.CurrentSnapshot);

        private void OnBufferChanged(object sender, TextContentChangedEventArgs e)
            => SuggestedActionsChanged?.Invoke(this, EventArgs.Empty);

        private async Task<SuggestedActionSet?> GetActionSetAsync(SnapshotSpan range, CancellationToken token)
        {
            if (!IsCurrent(range.Snapshot)) return null;
            try
            {
                if (!buffer.ContentType.IsOfType("CSharp") &&
                    await GetProposalAsync(range, token).ConfigureAwait(false) is { } proposal)
                {
                    var fixes = new List<ISuggestedAction> { new MigrationAction(this, proposal) };
                    if (await GetTypeViewActionAsync(proposal.Selection, token).ConfigureAwait(false) is { } typeView)
                        fixes.Add(typeView);
                    if (await GetProjectActionAsync(proposal.Selection, token).ConfigureAwait(false) is { } settings)
                        fixes.Add(settings);
                    return !IsCurrent(range.Snapshot) ? null : new SuggestedActionSet(Category, fixes, title: null,
                        priority: SuggestedActionSetPriority.Medium,
                        applicableToSpan: new Span(proposal.Fix.AttributeSpan.Start, proposal.Fix.AttributeSpan.Length));
                }

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                if (!IsCurrent(range.Snapshot) || view.IsClosed || GetRequestedSelection(range) is not { } selection ||
                    !provider.documents.TryGetTextDocument(buffer, out var document)) return null;

                var notifications = new List<WpfNotificationCorrection.Edit>();
                var action = await XamlNavigationAction.CreateAsync(provider.workspace, provider.services,
                    provider.adapters, Path.GetFullPath(document.FilePath), selection, token, provider.undoManagers, notifications).ConfigureAwait(false);
                var actions = action?.Actions();
                if (actions is not null && notifications.Count != 0)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                    if (GetOwnership(selection.Snapshot) is { } owner)
                        actions = notifications.Select(change => new XamlNotificationAction(change, provider.workspace,
                            provider.services, provider.adapters, provider.documents, provider.undoManagers,
                            owner.Path, owner.Owners, selection, () => GetOwnership(selection.Snapshot))).Concat(actions);
                }
                if (actions is null && XamlDesignerAction.IsCandidate(selection))
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                    if (GetOwnership(range.Snapshot) is { } ownership &&
                        await XamlDesignerAction.CreateAsync(provider.workspace, provider.services, ownership.Path,
                            ownership.Owners, selection, token).ConfigureAwait(false) is { } preview)
                        actions = new[] { preview };
                }
                if (await GetControlActionsAsync(selection, token).ConfigureAwait(false) is { } debug)
                    actions = (actions ?? Enumerable.Empty<ISuggestedAction>()).Concat(debug);
                if (await GetTypeViewActionAsync(selection, token).ConfigureAwait(false) is { } migration)
                    actions = (actions ?? Enumerable.Empty<ISuggestedAction>()).Append(migration);
                if (await GetProjectActionAsync(selection, token).ConfigureAwait(false) is { } project)
                    actions = (actions ?? Enumerable.Empty<ISuggestedAction>()).Append(project);
                return actions is null || !IsCurrent(range.Snapshot) ? null :
                    new SuggestedActionSet(Category, actions, title: null,
                        priority: SuggestedActionSetPriority.Low,
                        applicableToSpan: new Span(selection.Start.Position, selection.Length));
            }
            catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error))
            {
                token.ThrowIfCancellationRequested();
                Trace.TraceWarning("Typed XAML navigation could not analyze the active view: {0}", error.Message);
                return null;
            }
        }

        private async Task<IEnumerable<ISuggestedAction>?> GetControlActionsAsync(SnapshotSpan selection, CancellationToken token)
        {
            if (buffer.ContentType.IsOfType("CSharp") || !XamlControlDebugAction.IsCandidate(selection)) return null;
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
            if (!XamlProfileCommand.IsSupportedHost(provider.services) || GetOwnership(selection.Snapshot) is not { } owner)
                return null;
            var solution = provider.workspace.CurrentSolution;
            var owners = owner.Owners.ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);
            var plan = await Task.Run(() => XamlControlDebug.FindAsync(
                XamlProjectOwnership.Contexts(solution, owners, token), owners, owner.Path, selection.Snapshot.GetText(),
                new TextSpan(selection.Start.Position, selection.Length), token), token).ConfigureAwait(false);
            if (plan is null || !IsCurrent(selection.Snapshot) || provider.workspace.CurrentSolution != solution) return null;
            bool Current() => provider.workspace.CurrentSolution == solution &&
                GetOwnership(selection.Snapshot) is { } fresh && owners.SetEquals(fresh.Owners) &&
                XamlEditorDiagnostics.PathsEqual(fresh.Path, owner.Path);
            ISuggestedAction Action(XamlControlDebug.Link? link) => new XamlControlDebugAction(plan, link, Current,
                provider.services, provider.adapters);
            return new[] { Action(null) }.Concat(plan.Links.Select(Action));
        }

        private async Task<XamlTypeViewAction?> GetTypeViewActionAsync(SnapshotSpan selection, CancellationToken token)
        {
            if (buffer.ContentType.IsOfType("CSharp") ||
                !XamlTypeViewAction.IsCandidate(selection.Start.GetContainingLine().GetText())) return null;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
            var snapshot = selection.Snapshot;
            if (GetOwnership(snapshot) is not { } owner) return null;
            var solution = provider.workspace.CurrentSolution;
            var owners = owner.Owners.ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);
            try
            {
                var proposed = await FindAsync(token).ConfigureAwait(false);
                return IsCurrent(snapshot) && provider.workspace.CurrentSolution == solution ? proposed : null;
            }
            catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error))
            {
                token.ThrowIfCancellationRequested();
                Trace.TraceWarning("Typed XAML could not preview view migration: {0}", error.Message);
                return null;
            }

            Task<XamlTypeViewAction?> FindAsync(CancellationToken ct, string? selectedModel = null) =>
                Task.Run(() => XamlTypeViewAction.FindAsync(XamlProjectOwnership.Contexts(solution, owners, ct),
                    owners, owner.Path, snapshot.GetText(), new TextSpan(selection.Start.Position, selection.Length),
                    ConfirmAndApplyAsync, ct, selectedModel), ct);

            bool CanEdit()
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                return provider.workspace.CurrentSolution == solution && GetOwnership(snapshot) is { } current &&
                    XamlEditorDiagnostics.PathsEqual(current.Path, owner.Path) && owners.SetEquals(current.Owners) &&
                    buffer.CheckEditAccess() && !buffer.EditInProgress;
            }

            async Task ConfirmAndApplyAsync(XamlTypeViewAction offered, CancellationToken ct)
            {
                try
                {
                    if (offered.NeedsChoice)
                    {
                        var names = await Task.Run(() => offered.ModelChoices(ct), ct).ConfigureAwait(false);
                        string? selectedModel = null;
                        while (true)
                        {
                            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(ct);
                            if (!CanEdit()) return;
                            selectedModel = offered.ChooseModel(owner.Path, names, selectedModel);
                            if (selectedModel is null || !CanEdit()) return;
                            var chosen = await FindAsync(ct, selectedModel).ConfigureAwait(false);
                            if (chosen is null) continue;
                            offered = chosen;
                            break;
                        }
                    }
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(ct);
                    if (!CanEdit() || !offered.Confirm(owner.Path) || !CanEdit()) return;
                    // Confirmation applies only to the displayed type, edits and list of skipped bindings.
                    var confirmed = await FindAsync(ct, offered.SelectedModel).ConfigureAwait(false);
                    if (confirmed is null || !confirmed.AgreesWith(offered)) return;
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(ct);
                    if (!CanEdit() ||
                        provider.undoManagers.GetTextBufferUndoManager(buffer)?.TextBufferUndoHistory is not { } history)
                        return;
                    ApplyEdits(buffer, snapshot, history, confirmed.Fix, ct, "Type this view");
                }
                catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error))
                {
                    ct.ThrowIfCancellationRequested();
                    Trace.TraceWarning("Typed XAML could not convert the active view: {0}", error.Message);
                }
            }
        }

        private async Task<XamlProjectAction?> GetProjectActionAsync(SnapshotSpan selection, CancellationToken token)
        {
            if (buffer.ContentType.IsOfType("CSharp")) return null;
            var line = selection.Start.GetContainingLine();
            if (!XamlProjectAction.IsCandidate(line.GetText(), selection.Start.Position - line.Start.Position)) return null;
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
            if (GetOwnership(selection.Snapshot) is not { } owner || owner.Owners.Count != 1) return null;
            var solution = provider.workspace.CurrentSolution;
            bool IsCurrentOwner() => provider.workspace.CurrentSolution == solution &&
                GetOwnership(selection.Snapshot) is { } current && current.Owners.Count == 1 &&
                XamlEditorDiagnostics.PathsEqual(current.Path, owner.Path) &&
                XamlEditorDiagnostics.PathsEqual(current.Owners.Single(), owner.Owners.Single());
            return await XamlProjectAction.CreateAsync(solution, owner.Owners, owner.Path, IsCurrentOwner,
                provider.services, provider.adapters, provider.documents, provider.undoManagers, token).ConfigureAwait(false);
        }

        private (string Path, IReadOnlyCollection<string> Owners)? GetOwnership(ITextSnapshot snapshot)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!IsCurrent(snapshot) || view.IsClosed ||
                !provider.documents.TryGetTextDocument(buffer, out var document) ||
                !string.Equals(Path.GetExtension(document.FilePath), ".xaml", StringComparison.OrdinalIgnoreCase) ||
                provider.services.GetService(typeof(SVsSolution)) is not IVsSolution vsSolution)
                return null;

            var path = Path.GetFullPath(document.FilePath);
            var owners = XamlProjectOwnership.FindOwners(vsSolution, path);
            return owners is null || owners.Count == 0 ? null : (path, owners);
        }

        private SnapshotSpan? GetRequestedSelection(SnapshotSpan range)
        {
            if (range.IsEmpty) return range;

            // The Quick Actions broker uses the caret's line when no explicit span is requested.
            var caret = view.Caret.Position;
            var line = caret.BufferPosition.GetContainingLine().Extent;
            var subjectLine = view.BufferGraph.MapDownToSnapshot(line, SpanTrackingMode.EdgeExclusive, range.Snapshot);
            if (!subjectLine.Any(span => span == range)) return range;
            if (subjectLine.Count != 1) return null;

            if (view.Selection.IsEmpty)
            {
                var point = caret.Point.GetPoint(range.Snapshot, caret.Affinity);
                return point is { } position && position >= range.Start && position <= range.End
                    ? new SnapshotSpan(position, 0) : null;
            }

            if (view.Selection.Mode != TextSelectionMode.Stream) return null;
            var selection = view.Selection.StreamSelectionSpan.SnapshotSpan;
            var subjectSelection = view.BufferGraph.MapDownToSnapshot(selection, SpanTrackingMode.EdgeExclusive, range.Snapshot);
            return subjectSelection.Count == 1 && range.Contains(subjectSelection[0]) ? subjectSelection[0] : null;
        }

        private async Task<Proposal?> GetProposalAsync(SnapshotSpan range, CancellationToken token, bool useEditorSelection = true)
        {
            if (!IsCurrent(range.Snapshot)) return null;
            try
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                if (GetOwnership(range.Snapshot) is not { } ownership) return null;
                var selection = useEditorSelection ? GetRequestedSelection(range) : range;
                if (selection is not { } selected) return null;

                var (path, owners) = ownership;
                var solution = provider.workspace.CurrentSolution;
                var fix = await Task.Run(() => FindAgreedProjectFixAsync(
                    XamlProjectOwnership.Contexts(solution, owners, token), owners, path,
                    selected.Snapshot.GetText(), new TextSpan(selected.Start.Position, selected.Length), token), token)
                    .ConfigureAwait(false);

                if (fix is null || !IsCurrent(range.Snapshot) ||
                    !ReferenceEquals(solution, provider.workspace.CurrentSolution))
                    return null;
                return new Proposal(solution, path, owners, selected, fix);
            }
            catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException or
                ArgumentException or InvalidOperationException)
            {
                token.ThrowIfCancellationRequested();
                Trace.TraceWarning("Typed XAML quick fix could not analyze the active view: {0}", error.Message);
                return null;
            }
        }

        private async Task ApplyAsync(Proposal offered, CancellationToken token)
        {
            // Recheck the owning compilations using the selection captured when the action was offered.
            var range = offered.Selection;
            var proposal = await GetProposalAsync(range, token, useEditorSelection: false).ConfigureAwait(false);
            if (proposal is null || !offered.HasSameOwnership(proposal.Path, proposal.Owners) ||
                !SameFix(offered.Fix, proposal.Fix))
                return;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
            try
            {
                if (GetOwnership(range.Snapshot) is not { } ownership ||
                    !proposal.HasSameOwnership(ownership.Path, ownership.Owners) ||
                    !IsCurrent(range.Snapshot) || view.IsClosed || !buffer.CheckEditAccess() ||
                    buffer.EditInProgress || !ReferenceEquals(proposal.Solution, provider.workspace.CurrentSolution))
                    return;

                if (provider.undoManagers.GetTextBufferUndoManager(buffer)?.TextBufferUndoHistory is not { } history) return;
                ApplyEdits(buffer, range.Snapshot, history, proposal.Fix, token);
            }
            catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException or
                ArgumentException or InvalidOperationException)
            {
                token.ThrowIfCancellationRequested();
                Trace.TraceWarning("Typed XAML quick fix could not apply to the active view: {0}", error.Message);
            }
        }

        private sealed class MigrationAction : ISuggestedAction
        {
            private readonly ActionSource source;
            private readonly Proposal offered;

            internal MigrationAction(ActionSource source, Proposal offered)
            {
                this.source = source;
                this.offered = offered;
            }

            public string DisplayText => GetActionLabel(offered.Fix);
            public string? InputGestureText => null;
            public string? IconAutomationText => null;
            public ImageMoniker IconMoniker => default;
            public bool HasActionSets => false;
            public bool HasPreview => offered.Fix.AddedPart is not null || offered.Fix.EnumCases is not null;

            public Task<IEnumerable<SuggestedActionSet>?> GetActionSetsAsync(CancellationToken cancellationToken)
                => Task.FromResult<IEnumerable<SuggestedActionSet>?>(null);

            public async Task<object?> GetPreviewAsync(CancellationToken cancellationToken)
            {
                if (!HasPreview) return null;
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                return new System.Windows.Controls.TextBlock
                {
                    Text = GetActionPreview(offered.Fix),
                    FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                    Margin = new System.Windows.Thickness(6)
                };
            }

            public void Invoke(CancellationToken cancellationToken)
                => ThreadHelper.JoinableTaskFactory.Run(() => source.ApplyAsync(offered, cancellationToken));

            public bool TryGetTelemetryId(out Guid telemetryId)
            {
                telemetryId = Guid.Empty;
                return false;
            }

            public void Dispose() { }
        }
    }

    internal static bool ApplyEdits(ITextBuffer buffer, ITextSnapshot snapshot, ITextUndoHistory history,
        WpfBindingMigrationQuickFix fix, CancellationToken token, string? label = null)
    {
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(snapshot, buffer.CurrentSnapshot) ||
            !string.Equals(snapshot.GetText(), fix.SourceSnapshot, StringComparison.Ordinal))
            return false;

        using var transaction = history.CreateTransaction(label ?? GetActionLabel(fix));
        using var edit = buffer.CreateEdit();
        if (!ReferenceEquals(edit.Snapshot, snapshot)) return false;
        foreach (var replacement in fix.Edits.OrderBy(replacement => replacement.Start))
        {
            if (!edit.Replace(replacement.Start, replacement.OldText.Length, replacement.NewText))
                return false;
        }

        token.ThrowIfCancellationRequested();
        var updated = edit.Apply();
        if (edit.Canceled || ReferenceEquals(updated, snapshot)) return false;
        transaction.Complete();
        return true;
    }
}
