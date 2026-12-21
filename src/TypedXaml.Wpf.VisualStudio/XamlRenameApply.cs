using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Operations;
using Microsoft.VisualStudio.TextManager.Interop;

namespace TypedXaml.Wpf.VisualStudio;

internal static class XamlRenameApply
{
    internal static void Apply(XamlRenamePlan plan, IServiceProvider services, IVsEditorAdaptersFactoryService adapters,
        ITextBufferUndoManagerProvider undoManagers, CancellationToken token)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!plan.CanApply || services.GetService(typeof(SVsLinkedUndoTransactionManager))
            is not IVsLinkedUndoTransactionManager linked)
            throw new InvalidOperationException("Visual Studio linked undo is unavailable.");

        // Open all participating files as editor buffers. Never write through an unsaved
        // buffer or save unrelated user changes. Opening can pump IDE messages.
        var buffers = new Dictionary<XamlRenamePlan.FileEdit, ITextBuffer>();
        foreach (var file in plan.Files)
        {
            token.ThrowIfCancellationRequested();
            VsShellUtilities.OpenDocument(services, file.Path, VSConstants.LOGVIEWID_Code,
                out _, out _, out _, out var editor);
            if (editor is null || adapters.GetWpfTextView(editor) is not { } view ||
                !CanEdit(file, view.TextBuffer) || buffers.ContainsValue(view.TextBuffer))
                throw new InvalidOperationException("Cannot edit " + file.Path + ". Reopen the preview.");
            buffers.Add(file, view.TextBuffer);
        }

        const string label = "Rename property in C# and XAML";
        var count = 0;
        ErrorHandler.ThrowOnFailure(linked.CountOpenTransactions(ref count));
        if (count != 0) throw new InvalidOperationException("Finish the current edit before renaming.");
        token.ThrowIfCancellationRequested();
        ErrorHandler.ThrowOnFailure(linked.OpenLinkedUndo((uint)LinkedTransactionFlags.mdtStrict, label));
        try
        {
            foreach (var pair in buffers)
            {
                token.ThrowIfCancellationRequested();
                var file = pair.Key;
                var buffer = pair.Value;
                if (!CanEdit(file, buffer)) throw new InvalidOperationException(file.Path + " changed during rename.");
                var history = undoManagers.GetTextBufferUndoManager(buffer)?.TextBufferUndoHistory
                    ?? throw new InvalidOperationException("No undo history available for " + file.Path);
                using var transaction = history.CreateTransaction(label);
                using var edit = buffer.CreateEdit();
                foreach (var change in file.Changes)
                    if (!edit.Replace(new Span(change.Span.Start, change.Span.Length), change.NewText!))
                        throw new InvalidOperationException("Cannot replace the property in " + file.Path);
                edit.Apply();
                if (edit.Canceled || buffer.CurrentSnapshot.GetText() != file.After.ToString())
                    throw new InvalidOperationException("Could not apply the preview to " + file.Path);
                transaction.Complete();
            }
            token.ThrowIfCancellationRequested();
            foreach (var pair in buffers)
                if (pair.Value.CurrentSnapshot.GetText() != pair.Key.After.ToString())
                    throw new InvalidOperationException("An editor changed during the rename. Reopen the preview.");
            ErrorHandler.ThrowOnFailure(linked.CloseLinkedUndo());
        }
        catch
        {
            ErrorHandler.ThrowOnFailure(linked.AbortLinkedUndo());
            throw;
        }
    }

    internal static bool CanEdit(XamlRenamePlan.FileEdit file, ITextBuffer buffer)
    {
        if (buffer.EditInProgress || !buffer.CheckEditAccess() ||
            buffer.CurrentSnapshot.GetText() != file.Before.ToString()) return false;
        foreach (var change in file.Changes)
            if (buffer.IsReadOnly(new Span(change.Span.Start, change.Span.Length))) return false;
        return true;
    }
}
