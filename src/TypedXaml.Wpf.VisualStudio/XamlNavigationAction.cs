using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.LanguageServices;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Operations;
using Microsoft.VisualStudio.TextManager.Interop;
using TypedXaml.Wpf.Core.Binding;
using TextSpan = Microsoft.CodeAnalysis.Text.TextSpan;

namespace TypedXaml.Wpf.VisualStudio;

internal sealed class XamlNavigationAction : ISuggestedAction
{
    private sealed class Request(VisualStudioWorkspace workspace, IServiceProvider services,
        IVsEditorAdaptersFactoryService adapters, ITextSnapshot snapshot, ITextBufferUndoManagerProvider? undoManagers)
    {
        internal ITextBufferUndoManagerProvider? UndoManagers { get; } = undoManagers;
        internal Solution Solution { get; } = workspace.CurrentSolution;
        internal IServiceProvider Services { get; } = services;
        internal IVsEditorAdaptersFactoryService Adapters { get; } = adapters;
        internal bool IsCurrent => ReferenceEquals(snapshot.TextBuffer.CurrentSnapshot, snapshot) &&
            ReferenceEquals(workspace.CurrentSolution, Solution);
    }

    private readonly Request request;
    private readonly ImmutableArray<XamlBindingNavigation.Search> searches;
    private readonly XamlBindingNavigation.Target? target;
    private readonly bool rename;

    private XamlNavigationAction(Request request, string label, XamlBindingNavigation.Target? target,
        ImmutableArray<XamlBindingNavigation.Search> searches = default, bool rename = false)
    {
        this.request = request;
        this.searches = searches;
        this.target = target;
        this.rename = rename;
        DisplayText = label;
    }

    // Both C# actions use the same property lookup. Do not analyze any XAML until invoked.
    internal IEnumerable<ISuggestedAction> Actions()
    {
        yield return this;
        if (!searches.IsDefaultOrEmpty && searches.All(search =>
            search.Property.DeclaredAccessibility == Microsoft.CodeAnalysis.Accessibility.Public))
            yield return new XamlNavigationAction(request, $"Preview XAML rename for '{searches[0].Property.Name}'…",
                null, searches, rename: true);
    }

    internal static async Task<XamlNavigationAction?> CreateAsync(VisualStudioWorkspace workspace,
        IServiceProvider services, IVsEditorAdaptersFactoryService adapters, string path, SnapshotSpan selection,
        CancellationToken token, ITextBufferUndoManagerProvider? undoManagers = null,
        List<WpfNotificationCorrection.Edit>? notifications = null)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
        var request = new Request(workspace, services, adapters, selection.Snapshot, undoManagers);
        var span = new TextSpan(selection.Start.Position, selection.Length);
        var extension = Path.GetExtension(path);
        if (string.Equals(extension, ".cs", StringComparison.OrdinalIgnoreCase))
        {
            var searches = await Task.Run(() => XamlBindingNavigation.FindPropertiesAsync(request.Solution, path,
                () => SourceText.From(selection.Snapshot.GetText()), span, token), token).ConfigureAwait(false);
            if (searches.IsEmpty || !request.IsCurrent) return null;
            return new XamlNavigationAction(request, $"Find References in XAML for '{searches[0].Property.Name}'",
                null, searches);
        }

        if (!string.Equals(extension, ".xaml", StringComparison.OrdinalIgnoreCase) || !MayContainBinding(selection) ||
            services.GetService(typeof(SVsSolution)) is not IVsSolution vs ||
            XamlProjectOwnership.FindOwners(vs, path) is not { Count: > 0 } owners) return null;
        var navigateCommands = XamlProfileCommand.IsSupportedHost(services);
        var target = await Task.Run(() => XamlBindingNavigation.FindDefinitionAsync(
            XamlProjectOwnership.Contexts(request.Solution, owners, token), owners, path,
            selection.Snapshot.GetText(), span, token, notifications, navigateCommands), token).ConfigureAwait(false);
        return target is null || !request.IsCurrent ? null :
            new XamlNavigationAction(request, $"Go to Definition of '{target.Name}'", target);
    }

    // Avoid a second compiler query for ordinary element, attribute and literal positions.
    // A numeric XML entity can also encode a brace. Trigger conditions allow bare expressions.
    internal static bool MayContainBinding(SnapshotSpan selection)
    {
        var snapshot = selection.Snapshot;
        for (var i = selection.Start.Position - 1; i >= 0 && snapshot[i] != '<'; i--)
            if (snapshot[i] is '{' or '&' ||
                // A literal suggestion or lookup path may come before its item source.
                snapshot[i] == 'D' && IsAttribute(i, "DisplayMemberPath") ||
                snapshot[i] == 'S' && IsAttribute(i, "SelectedValuePath") ||
                snapshot[i] == ':' && i + 14 <= snapshot.Length && snapshot.GetText(i, 14) == ":TypeArguments" ||
                snapshot[i] is 'W' or 'B' && i + 4 <= snapshot.Length && snapshot.GetText(i, 4) is "When" or "Bind")
                return true;
        for (var i = selection.Start.Position; i < snapshot.Length && snapshot[i] is not ('=' or '>' or '<' or ' ' or '\t' or '\r' or '\n'); i++)
            if (snapshot[i] == ':' && i + 14 <= snapshot.Length && snapshot.GetText(i, 14) == ":TypeArguments")
                return true;
        return false;

        bool IsAttribute(int start, string name)
        {
            var end = start + name.Length;
            return start > 0 && char.IsWhiteSpace(snapshot[start - 1]) && end < selection.Start.Position &&
                (snapshot[end] == '=' || char.IsWhiteSpace(snapshot[end])) && snapshot.GetText(start, name.Length) == name;
        }
    }

    public string DisplayText { get; }
    public string? InputGestureText => null;
    public string? IconAutomationText => null;
    public ImageMoniker IconMoniker => default;
    public bool HasActionSets => !rename && !searches.IsDefaultOrEmpty;
    public bool HasPreview => false;
    public Task<object?> GetPreviewAsync(CancellationToken cancellationToken) => Task.FromResult<object?>(null);

    public async Task<IEnumerable<SuggestedActionSet>?> GetActionSetsAsync(CancellationToken cancellationToken)
    {
        if (!HasActionSets) return null;
        var hits = await SearchAsync(cancellationToken).ConfigureAwait(false);
        if (hits.IsEmpty) return null;
        return new[]
        {
            new SuggestedActionSet(PredefinedSuggestedActionCategoryNames.CodeFix,
                hits.Select(hit => new XamlNavigationAction(request, hit.Label, hit)))
        };
    }

    private Task<ImmutableArray<XamlBindingNavigation.Target>> SearchAsync(CancellationToken token) =>
        QueryAsync((consumers, open) => Task.FromResult(XamlBindingNavigation.FindReferences(consumers, open, token)),
            ImmutableArray<XamlBindingNavigation.Target>.Empty, token);

    private async Task<T> QueryAsync<T>(Func<ImmutableArray<XamlBindingNavigation.Search>,
        IReadOnlyDictionary<string, SourceText?>, Task<T>> query,
        T unavailable, CancellationToken token)
    {
        try
        {
            var consumers = await Task.Run(() => XamlBindingNavigation.FindConsumersAsync(searches, token), token)
                .ConfigureAwait(false);
            if (consumers.IsDefaultOrEmpty) return unavailable;
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
            if (!request.IsCurrent) return unavailable;
            // The C# project's AdditionalFile can still contain the saved text of an open XAML editor.
            // Never fall back to the saved copy of an open document whose buffer isn't available.
            var snapshots = OpenPages(request.Services, request.Adapters,
                consumers.SelectMany(search => XamlBindingNavigation.Pages(search.Project)), token);

            var results = await Task.Run(() => query(consumers,
                snapshots.ToDictionary(pair => pair.Key, pair => pair.Value is { } snapshot ?
                    SourceText.From(snapshot.GetText()) : null, StringComparer.OrdinalIgnoreCase)), token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (request.IsCurrent && snapshots.Values.All(s => s is null || s.TextBuffer.CurrentSnapshot == s))
                return results;
        }
        catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error))
        {
            token.ThrowIfCancellationRequested();
            Trace.TraceWarning("Typed XAML could not search for references: {0}", error.Message);
        }
        return unavailable;
    }

    internal static Dictionary<string, ITextSnapshot?> OpenPages(IServiceProvider services,
        IVsEditorAdaptersFactoryService adapters, IEnumerable<AdditionalText> pages, CancellationToken token)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var documents = new RunningDocumentTable(services);
        var snapshots = new Dictionary<string, ITextSnapshot?>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in pages.Select(file => Path.GetFullPath(file.Path)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (documents.FindDocument(path) is not { } data) continue;
            if (data is IVsTextBufferProvider provider && provider.GetTextBuffer(out var lines) >= 0)
                data = lines;
            snapshots[path] = data is IVsTextBuffer buffer ? adapters.GetDataBuffer(buffer)?.CurrentSnapshot : null;
        }
        return snapshots;
    }

    public void Invoke(CancellationToken cancellationToken) =>
        ThreadHelper.JoinableTaskFactory.Run(() => NavigateAsync(cancellationToken));

    internal async Task<bool> ShowReferencesAsync(CancellationToken token)
    {
        if (target is not { } declaration || !declaration.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            return false;
        var properties = await Task.Run(() => XamlBindingNavigation.FindPropertiesAsync(request.Solution,
            declaration.Path, () => declaration.Text, declaration.Span, token), token).ConfigureAwait(false);
        if (properties.IsDefaultOrEmpty) return false;
        using var action = new XamlNavigationAction(request, DisplayText, null, properties);
        var hits = await action.SearchAsync(token).ConfigureAwait(false);
        if (hits.IsDefaultOrEmpty) return false;

        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
        if (!request.IsCurrent || request.Services.GetService(typeof(SVsOutputWindow)) is not IVsOutputWindow output)
            return false;
        var id = new Guid("d4321124-5297-4b2b-924f-8359382d6242");
        if (output.CreatePane(ref id, "Typed XAML references", 1, 1) < 0 ||
            output.GetPane(ref id, out var pane) < 0 || pane is null) return false;
        pane.Clear();
        foreach (var hit in hits)
        {
            var line = hit.Text.Lines.GetLineFromPosition(hit.Span.Start);
            pane.OutputStringThreadSafe($"{hit.Path}({line.LineNumber + 1},{hit.Span.Start - line.Start + 1}): {line.ToString().Trim()}\r\n");
        }
        pane.Activate();
        var window = new Guid(EnvDTE.Constants.vsWindowKindOutput);
        if (request.Services.GetService(typeof(SVsUIShell)) is IVsUIShell shell &&
            shell.FindToolWindow((uint)__VSFINDTOOLWIN.FTW_fForceCreate, ref window, out var frame) >= 0)
            frame.ShowNoActivate();
        return true;
    }

    internal Task<XamlRenamePlan> PreviewRenameAsync(string name, CancellationToken token) =>
        QueryAsync((consumers, open) => XamlRenamePlan.CreateAsync(searches, consumers, open, name, token),
            new XamlRenamePlan("Load the owning projects and reopen the Quick Action."), token);

    internal void ApplyRename(XamlRenamePlan plan, CancellationToken token)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!request.IsCurrent || request.UndoManagers is not { } undoManagers)
            throw new InvalidOperationException("The solution changed. Reopen the preview.");
        XamlRenameApply.Apply(plan, request.Services, request.Adapters, undoManagers, token);
    }

    internal async Task NavigateAsync(CancellationToken token)
    {
        try
        {
            if (rename)
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                if (!request.IsCurrent || request.UndoManagers is null) return;
                var dialog = new XamlRenameDialog(searches[0].Property.Name, PreviewRenameAsync);
                if (dialog.ShowModal() == true && dialog.SelectedPlan is { CanApply: true } plan)
                {
                    try
                    {
                        ApplyRename(plan, token);
                    }
                    catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error))
                    {
                        token.ThrowIfCancellationRequested();
                        VsShellUtilities.ShowMessageBox(request.Services, error.Message, "Typed XAML rename",
                            OLEMSGICON.OLEMSGICON_WARNING, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
                    }
                }
                return;
            }
            var hit = target ?? (await SearchAsync(token).ConfigureAwait(false)).FirstOrDefault();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
            if (!request.IsCurrent) return;
            if (hit is null)
            {
                if (request.Services.GetService(typeof(SVsStatusbar)) is IVsStatusbar bar)
                    bar.SetText("No verified XAML references found in the loaded project.");
                return;
            }

            ShowTarget(request.Services, request.Adapters, hit);
        }
        catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error))
        {
            token.ThrowIfCancellationRequested();
            Trace.TraceWarning("Typed XAML could not open a navigation target: {0}", error.Message);
        }
    }

    internal static bool ShowTarget(IServiceProvider services, IVsEditorAdaptersFactoryService adapters,
        XamlBindingNavigation.Target hit)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        VsShellUtilities.OpenDocument(services, hit.Path, VSConstants.LOGVIEWID_Code,
            out _, out _, out var frame, out var editor);
        if (editor is null || adapters.GetWpfTextView(editor) is not { } view) return false;
        var snapshot = view.TextSnapshot;
        if (!hit.Matches(snapshot.GetText())) return false;
        ErrorHandler.ThrowOnFailure(frame.Show());
        if (view.TextSnapshot != snapshot) return false;
        var span = new SnapshotSpan(snapshot, hit.Span.Start, hit.Span.Length);
        view.Caret.MoveTo(span.Start);
        view.Selection.Select(span, isReversed: false);
        view.ViewScroller.EnsureSpanVisible(span);
        return true;
    }

    public bool TryGetTelemetryId(out Guid telemetryId)
    {
        telemetryId = Guid.Empty;
        return false;
    }

    public void Dispose() { }
}
