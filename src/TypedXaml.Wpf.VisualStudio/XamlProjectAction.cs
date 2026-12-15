using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Operations;
using TypedXaml.Wpf.Shared;
using XamlToCSharpGenerator.Generator.WPF;
using XamlToCSharpGenerator.WPF.Framework;

namespace TypedXaml.Wpf.VisualStudio;

// Offer project-wide changes as a submenu, separate from edits to the current XAML.
internal sealed class XamlProjectAction : ISuggestedAction
{
    private sealed class Request(string path, ImmutableArray<CompactOptOut> choices, Func<bool> isCurrent,
        IServiceProvider services, IVsEditorAdaptersFactoryService adapters, ITextDocumentFactoryService documents,
        ITextBufferUndoManagerProvider undoManagers)
    {
        internal string Path { get; } = path;
        internal ImmutableArray<CompactOptOut> Choices { get; } = choices;

        internal void Open(Change? change, CancellationToken token)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            token.ThrowIfCancellationRequested();
            if (!isCurrent()) return;
            VsShellUtilities.OpenDocument(services, Path, VSConstants.LOGVIEWID_Code,
                out _, out _, out _, out var editor);
            if (change is null) return;

            // Opening a document can pump messages. Verify the exact project, XAML,
            // workspace and buffer again before starting an undo transaction.
            token.ThrowIfCancellationRequested();
            if (editor is null || adapters.GetWpfTextView(editor) is not { } view ||
                !documents.TryGetTextDocument(view.TextBuffer, out var document) || document.IsDirty ||
                !XamlEditorDiagnostics.PathsEqual(document.FilePath, Path) || !isCurrent()) return;
            var buffer = view.TextBuffer;
            if (buffer.EditInProgress || !buffer.CheckEditAccess()) return;
            var snapshot = buffer.CurrentSnapshot;
            if (snapshot.GetText() != change.Before || buffer.IsReadOnly(change.Span)) return;
            var history = undoManagers.GetTextBufferUndoManager(buffer).TextBufferUndoHistory;
            using var transaction = history.CreateTransaction(change.Label);
            using var edit = buffer.CreateEdit();
            if (edit.Snapshot != snapshot || !edit.Replace(change.Span, change.Replacement)) return;
            token.ThrowIfCancellationRequested();
            var result = edit.Apply();
            if (!edit.Canceled && result.GetText() == change.After) transaction.Complete();
        }
    }

    // Keep the edit local. Replacing the entire project would move editor tracking
    // points and could conflict with read-only regions outside the property.
    internal sealed class Change
    {
        internal string Before { get; }
        internal string After { get; }
        internal Span Span { get; }
        internal string Replacement { get; }
        internal string Label { get; }
        internal string Preview { get; }

        private Change(string before, string after, CompactOptOut option)
        {
            Before = before;
            After = after;
            var start = 0;
            var end = before.Length;
            var newEnd = after.Length;
            while (start < end && start < newEnd && before[start] == after[start]) start++;
            while (end > start && newEnd > start && before[end - 1] == after[newEnd - 1]) { end--; newEnd--; }
            Span = Span.FromBounds(start, end);
            Replacement = after.Substring(start, newEnd - start);
            Label = option switch
            {
                CompactOptOut.Properties => "Disable implicit properties",
                CompactOptOut.Extensions => "Disable implicit markup extensions",
                _ => "Disable the compact preset"
            };
            var property = CompactProjectEdit.PropertyName(option);
            Preview = (Span.IsEmpty ? "Add" : "Change") + $" project setting\n<{property}>false</{property}>\n\n" +
                (option == CompactOptOut.Compact ? "Explicit property and extension settings still apply.\n" : "") +
                "Applies to the whole project. Existing shorthand may need prefixes.\n" +
                "Review the unsaved project edit. Save to apply or undo to restore.";
        }

        internal static Change? Plan(string before, CompactOptOut option) =>
            CompactProjectEdit.TryPlan(before, option, out var after, out _) ? new Change(before, after, option) : null;
    }

    private readonly Request request;
    private readonly Change? change;
    private XamlProjectAction(Request request, Change? change = null)
    {
        this.request = request;
        this.change = change;
    }

    internal static bool IsCandidate(string line, int caret)
    {
        if (caret < 0 || caret > line.Length) return false;
        var start = caret;
        var end = caret;
        while (start > 0 && NamePart(line[start - 1])) start--;
        while (end < line.Length && NamePart(line[end])) end++;
        if (end == start) return false;
        var name = line.Substring(start, end - start);
        name = name.Substring(name.IndexOf(':') + 1);
        if (start > 0 && line[start - 1] == '<')
            return name is "Window" or "UserControl" or "Page" or "Application" or "ResourceDictionary" or "Column";
        if (start > 0 && line[start - 1] == '{') return WpfNativeXamlDiscovery.IsImplicitExtensionName(name);
        while (end < line.Length && char.IsWhiteSpace(line[end])) end++;
        return end < line.Length && line[end] == '=' &&
            (name is "Class" or "DataType" or "Scope.DataType" or "SelectedItems" or "DataGrid.SelectedItems" or "ListBox.SelectedItems" ||
             WpfImplicitPropertyAliases.GetCanonicalName(name) is not null || WpfImplicitPropertyAliases.GetAlias(name) is not null);

        static bool NamePart(char c) => char.IsLetterOrDigit(c) || c is '_' or ':' or '.' or '-';
    }

    internal static ImmutableArray<CompactOptOut> Choices(IReadOnlyCollection<Project> projects,
        IReadOnlyCollection<string> owners, string path)
    {
        if (owners.Count != 1 || !XamlBindingQuickFixProvider.HasCompleteFrameworkCoverage(projects, owners)) return ImmutableArray<CompactOptOut>.Empty;
        foreach (var project in projects)
        {
            if (!XamlBindingQuickFixProvider.IsNativeProject(project)) return ImmutableArray<CompactOptOut>.Empty;
            var files = project.AnalyzerOptions.AdditionalFiles.Where(file =>
                XamlEditorDiagnostics.PathsEqual(file.Path, path)).Take(2).ToArray();
            if (files.Length != 1 || WpfNativeDesignTimeItem.Read(
                project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GetOptions(files[0]), includeMigration: true) is null)
                return ImmutableArray<CompactOptOut>.Empty;
        }

        return new[] { CompactOptOut.Properties, CompactOptOut.Extensions, CompactOptOut.Compact }
            .Where(option => projects.All(project => WpfNativeDesignTimeOptions.IsTrue(
                project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions, CompactProjectEdit.PropertyName(option))))
            .ToImmutableArray();
    }

    internal static Task<XamlProjectAction?> CreateAsync(Solution solution, IReadOnlyCollection<string> owners,
        string path, Func<bool> isCurrent, IServiceProvider services, IVsEditorAdaptersFactoryService adapters,
        ITextDocumentFactoryService documents, ITextBufferUndoManagerProvider undoManagers, CancellationToken token) =>
        Task.Run(() =>
        {
            var choices = Choices(XamlProjectOwnership.Contexts(solution, owners, token), owners, path);
            return choices.IsEmpty ? null : new XamlProjectAction(new Request(owners.Single(), choices, isCurrent,
                services, adapters, documents, undoManagers));
        }, token);

    public string DisplayText => change?.Label ?? "Open " + Path.GetFileName(request.Path) + " for compact settings";
    public string? InputGestureText => null;
    public string? IconAutomationText => null;
    public ImageMoniker IconMoniker => default;
    public bool HasActionSets => change is null;
    public bool HasPreview => change is not null;
    public Task<object?> GetPreviewAsync(CancellationToken cancellationToken) => Task.FromResult<object?>(change?.Preview);

    public async Task<IEnumerable<SuggestedActionSet>?> GetActionSetsAsync(CancellationToken cancellationToken)
    {
        if (!HasActionSets) return null;
        try
        {
            // Defer project I/O until the user expands the menu.
            return await Task.Run(() =>
            {
                var source = File.ReadAllText(request.Path);
                var actions = new List<ISuggestedAction>();
                foreach (var option in request.Choices)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (Change.Plan(source, option) is { } plan)
                        actions.Add(new XamlProjectAction(request, plan));
                }
                return actions.Count == 0 ? null :
                    new[] { new SuggestedActionSet(PredefinedSuggestedActionCategoryNames.CodeFix, actions) };
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error))
        {
            Trace.TraceWarning("Typed XAML could not preview compact settings: {0}", error.Message);
            return null;
        }
    }

    public void Invoke(CancellationToken cancellationToken) => ThreadHelper.JoinableTaskFactory.Run(async () =>
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        try { request.Open(change, cancellationToken); }
        catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error))
        {
            Trace.TraceWarning("Typed XAML could not open compact settings: {0}", error.Message);
        }
    });

    public bool TryGetTelemetryId(out Guid telemetryId) { telemetryId = Guid.Empty; return false; }
    public void Dispose() { }
}
