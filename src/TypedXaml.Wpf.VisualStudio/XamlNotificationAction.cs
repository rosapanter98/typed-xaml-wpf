using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.LanguageServices;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Operations;
using TypedXaml.Wpf.Core.Binding;

namespace TypedXaml.Wpf.VisualStudio;

internal sealed class XamlNotificationAction(WpfNotificationCorrection.Edit change, VisualStudioWorkspace workspace,
    IServiceProvider services, IVsEditorAdaptersFactoryService adapters, ITextDocumentFactoryService documents,
    ITextBufferUndoManagerProvider undoManagers, string path, IReadOnlyCollection<string> owners, SnapshotSpan selection,
    Func<(string Path, IReadOnlyCollection<string> Owners)?> getOwnership) : ISuggestedAction
{
    public string DisplayText => change.Label;
    public string? InputGestureText => null;
    public string? IconAutomationText => null;
    public ImageMoniker IconMoniker => default;
    public bool HasActionSets => false;
    public bool HasPreview => true;
    public Task<object?> GetPreviewAsync(CancellationToken cancellationToken) => Task.FromResult<object?>(change.Preview);
    public Task<IEnumerable<SuggestedActionSet>?> GetActionSetsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IEnumerable<SuggestedActionSet>?>(null);
    public bool TryGetTelemetryId(out Guid telemetryId) { telemetryId = Guid.Empty; return false; }
    public void Dispose() { }

    public void Invoke(CancellationToken cancellationToken) =>
        ThreadHelper.JoinableTaskFactory.Run(() => ApplyAsync(cancellationToken));

    private async Task ApplyAsync(CancellationToken token)
    {
        try
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
            if (!IsCurrent()) return;
            VsShellUtilities.OpenDocument(services, change.Path, VSConstants.LOGVIEWID_Code,
                out _, out _, out _, out var editor);
            if (editor is null || adapters.GetWpfTextView(editor) is not { } view) return;
            var buffer = view.TextBuffer;
            var snapshot = buffer.CurrentSnapshot;
            var solution = workspace.CurrentSolution;
            // Opening the source can pump IDE messages. Reconfirm the proposed edit
            // on the live model in every target before touching its editor buffer.
            var confirmed = new List<WpfNotificationCorrection.Edit>();
            var target = await Task.Run(() => XamlBindingNavigation.FindDefinitionAsync(
                XamlProjectOwnership.Contexts(solution, owners, token), owners, path, selection.Snapshot.GetText(),
                new TextSpan(selection.Start.Position, selection.Length), token, confirmed), token).ConfigureAwait(false);
            if (target is null || !confirmed.Contains(change)) return;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
            if (!IsCurrent() || view.IsClosed || workspace.CurrentSolution != solution ||
                !documents.TryGetTextDocument(buffer, out var document) ||
                !XamlEditorDiagnostics.PathsEqual(document.FilePath, change.Path) ||
                snapshot != buffer.CurrentSnapshot || snapshot.GetText() != change.Before ||
                buffer.EditInProgress || !buffer.CheckEditAccess() || buffer.IsReadOnly(change.Start) ||
                undoManagers.GetTextBufferUndoManager(buffer)?.TextBufferUndoHistory is not { } history) return;
            using var transaction = history.CreateTransaction(change.Label);
            using var edit = buffer.CreateEdit();
            if (edit.Snapshot != snapshot || !edit.Insert(change.Start, change.Insertion)) return;
            token.ThrowIfCancellationRequested();
            var result = edit.Apply();
            if (!edit.Canceled && result.GetText() == change.Before.Insert(change.Start, change.Insertion))
                transaction.Complete();
        }
        catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error))
        {
            token.ThrowIfCancellationRequested();
            Trace.TraceWarning("Typed XAML could not add the notification: {0}", error.Message);
        }

        bool IsCurrent() => getOwnership() is { } current && XamlEditorDiagnostics.PathsEqual(current.Path, path) &&
            new HashSet<string>(owners, StringComparer.OrdinalIgnoreCase).SetEquals(current.Owners);
    }
}
