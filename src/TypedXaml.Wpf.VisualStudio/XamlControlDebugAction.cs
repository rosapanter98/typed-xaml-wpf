using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;

namespace TypedXaml.Wpf.VisualStudio;

// No debugger automation. Only the user's explicit Copy action writes the
// expression, and only pasting it into Watch asks the debugger to evaluate it.
internal sealed class XamlControlDebugAction(XamlControlDebug.Plan plan, XamlControlDebug.Link? link,
    Func<bool> isCurrent, IServiceProvider services, IVsEditorAdaptersFactoryService adapters) : ISuggestedAction
{
    internal static bool IsCandidate(SnapshotSpan selection)
    {
        // Keep light bulb requests outside named opening tags cheap. The XML
        // parser and the compiler must still agree on the selected control.
        var text = selection.Snapshot;
        int start = selection.Start.Position;
        while (start > 0 && selection.Start.Position - start < 4096 && text[start - 1] != '<') start--;
        if (start == 0 || text[start - 1] != '<') return false;
        char quote = '\0';
        bool named = false;
        for (int i = start; i < text.Length && i - start < 4096; i++)
        {
            if (named && i >= selection.Start.Position) return true;
            var c = text[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '"' or '\'') quote = c;
            if (c is '<' or '>') return false;
            if (!named && c == 'N' && i + 4 <= text.Length && text.GetText(i, 4) == "Name" &&
                (text[i - 1] == ':' || char.IsWhiteSpace(text[i - 1]))) named = true;
        }
        return false;
    }

    public string DisplayText => link?.Label ?? plan.Label;
    public string? InputGestureText => null;
    public string? IconAutomationText => null;
    public ImageMoniker IconMoniker => default;
    public bool HasActionSets => false;
    public bool HasPreview => link is null;
    public Task<object?> GetPreviewAsync(CancellationToken cancellationToken) =>
        Task.FromResult<object?>(HasPreview ? plan.Preview : null);
    public Task<IEnumerable<SuggestedActionSet>?> GetActionSetsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IEnumerable<SuggestedActionSet>?>(null);
    public bool TryGetTelemetryId(out Guid telemetryId) { telemetryId = Guid.Empty; return false; }
    public void Dispose() { }

    public void Invoke(CancellationToken cancellationToken) =>
        ThreadHelper.JoinableTaskFactory.Run(async () =>
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            try
            {
                if (!isCurrent())
                {
                    Status("The source changed. Reopen Quick Actions for the control.");
                    return;
                }
                if (link is not null)
                {
                    if (!XamlNavigationAction.ShowTarget(services, adapters, link.Target))
                        Status("Could not open the current binding source. Reopen Quick Actions for the control.");
                    return;
                }
                System.Windows.Clipboard.SetText(plan.Expression);
                Status($"Copied the Watch expression for {plan.Subject}. Paste while paused in the view on the UI thread.");
            }
            catch (Exception error) when (error is ExternalException || XamlEditorDiagnostics.IsRecoverable(error))
            {
                cancellationToken.ThrowIfCancellationRequested();
                Status(link is null ? "Could not copy the Watch expression." : "Could not open the binding source.");
            }
        });

    private void Status(string text)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (services.GetService(typeof(SVsStatusbar)) is IVsStatusbar bar) bar.SetText(text);
    }
}
