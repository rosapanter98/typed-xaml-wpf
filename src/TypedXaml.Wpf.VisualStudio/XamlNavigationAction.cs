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
using Microsoft.VisualStudio.TextManager.Interop;
using TextSpan = Microsoft.CodeAnalysis.Text.TextSpan;

namespace TypedXaml.Wpf.VisualStudio;

internal sealed class XamlNavigationAction : ISuggestedAction
{
    private sealed class Request(VisualStudioWorkspace workspace, IServiceProvider services,
        IVsEditorAdaptersFactoryService adapters, ITextSnapshot snapshot)
    {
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
        CancellationToken token)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
        var request = new Request(workspace, services, adapters, selection.Snapshot);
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
        var target = await Task.Run(() => XamlBindingNavigation.FindDefinitionAsync(
            XamlProjectOwnership.Contexts(request.Solution, owners, token), owners, path,
            selection.Snapshot.GetText(), span, token), token).ConfigureAwait(false);
        return target is null || !request.IsCurrent ? null :
            new XamlNavigationAction(request, $"Go to Definition of '{target.Name}'", target);
    }

    // Avoid a second compiler query for ordinary element, attribute and literal positions.
    // A numeric XML entity can also encode a brace. Trigger conditions allow bare expressions.
    private static bool MayContainBinding(SnapshotSpan selection)
    {
        var snapshot = selection.Snapshot;
        for (var i = selection.Start.Position - 1; i >= 0 && snapshot[i] != '<'; i--)
            if (snapshot[i] is '{' or '&' || snapshot[i] == 'W' && i + 4 <= snapshot.Length &&
                snapshot.GetText(i, 4) == "When") return true;
        return false;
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
        QueryAsync(open => XamlBindingNavigation.FindReferences(searches, open, token),
            ImmutableArray<XamlBindingNavigation.Target>.Empty, token);

    private async Task<T> QueryAsync<T>(Func<IReadOnlyDictionary<string, SourceText?>, T> query,
        T unavailable, CancellationToken token)
    {
        try
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
            if (!request.IsCurrent) return unavailable;
            // The C# project's AdditionalFile can still contain the saved text of an open XAML editor.
            // Never fall back to the saved copy of an open document whose buffer isn't available.
            var documents = new RunningDocumentTable(request.Services);
            var snapshots = new Dictionary<string, ITextSnapshot?>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in searches.SelectMany(search => XamlBindingNavigation.Pages(search.Project))
                .Select(file => Path.GetFullPath(file.Path)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if (documents.FindDocument(path) is not { } data) continue;
                if (data is IVsTextBufferProvider provider && provider.GetTextBuffer(out var lines) >= 0)
                    data = lines;
                snapshots[path] = data is IVsTextBuffer buffer ? request.Adapters.GetDataBuffer(buffer)?.CurrentSnapshot : null;
            }

            var results = await Task.Run(() => query(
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

    public void Invoke(CancellationToken cancellationToken) =>
        ThreadHelper.JoinableTaskFactory.Run(() => NavigateAsync(cancellationToken));

    private async Task NavigateAsync(CancellationToken token)
    {
        try
        {
            if (rename)
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                if (request.IsCurrent)
                    new XamlRenameDialog(searches[0].Property.Name, (name, cancellation) =>
                        QueryAsync(open => XamlRenamePreview.Create(searches, open, name, cancellation),
                            "The project or editor changed or could not be read. Reopen the Quick Action.", cancellation))
                        .ShowModal();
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

            VsShellUtilities.OpenDocument(request.Services, hit.Path, VSConstants.LOGVIEWID_Code,
                out _, out _, out var frame, out var editor);
            if (editor is null || request.Adapters.GetWpfTextView(editor) is not { } view) return;
            var snapshot = view.TextSnapshot;
            if (!hit.Matches(snapshot.GetText())) return;
            ErrorHandler.ThrowOnFailure(frame.Show());
            var span = new SnapshotSpan(snapshot, hit.Span.Start, hit.Span.Length);
            view.Caret.MoveTo(span.Start);
            view.Selection.Select(span, isReversed: false);
            view.ViewScroller.EnsureSpanVisible(span);
        }
        catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error))
        {
            token.ThrowIfCancellationRequested();
            Trace.TraceWarning("Typed XAML could not open a navigation target: {0}", error.Message);
        }
    }

    public bool TryGetTelemetryId(out Guid telemetryId)
    {
        telemetryId = Guid.Empty;
        return false;
    }

    public void Dispose() { }
}
