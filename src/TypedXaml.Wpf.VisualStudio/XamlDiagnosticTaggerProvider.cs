using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel.Composition;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio.LanguageServices;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;

namespace TypedXaml.Wpf.VisualStudio;

[Export(typeof(IViewTaggerProvider))]
[ContentType("XAML")]
[TagType(typeof(IErrorTag))]
[TextViewRole(PredefinedTextViewRoles.Document)]
internal sealed class XamlDiagnosticTaggerProvider : IViewTaggerProvider
{
    private static readonly object TaggerKey = new();
    private readonly ITextDocumentFactoryService documents;
    private readonly VisualStudioWorkspace workspace;
    private readonly IServiceProvider services;
    private readonly XamlDiagnosticTable table;

    [ImportingConstructor]
    public XamlDiagnosticTaggerProvider(ITextDocumentFactoryService documents, VisualStudioWorkspace workspace,
        [Import(typeof(SVsServiceProvider))] IServiceProvider services, XamlDiagnosticTable table)
    {
        this.documents = documents;
        this.workspace = workspace;
        this.services = services;
        this.table = table;
    }

    public ITagger<T>? CreateTagger<T>(ITextView textView, ITextBuffer buffer) where T : ITag
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (typeof(T) != typeof(IErrorTag) || textView.IsClosed ||
            !documents.TryGetTextDocument(buffer, out var document) ||
            !IsXamlPath(document.FilePath))
            return null;

        var tagger = buffer.Properties.GetOrCreateSingletonProperty(TaggerKey,
            () => new DocumentTagger(this, buffer, document));
        tagger.TrackView(textView);
        return tagger as ITagger<T>;
    }

    private static bool IsXamlPath(string path)
        => string.Equals(Path.GetExtension(path), ".xaml", StringComparison.OrdinalIgnoreCase);

    private sealed class DocumentTagger : ITagger<IErrorTag>
    {
        private static readonly TimeSpan EditDelay = TimeSpan.FromMilliseconds(250);
        private readonly XamlDiagnosticTaggerProvider provider;
        private readonly ITextBuffer buffer;
        private readonly ITextDocument document;
        private readonly HashSet<ITextView> views = new();
        private long generation;
        private CancellationTokenSource? pending;
        private PublishedTags? published;

        public DocumentTagger(XamlDiagnosticTaggerProvider provider, ITextBuffer buffer, ITextDocument document)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            this.provider = provider;
            this.buffer = buffer;
            this.document = document;
            buffer.Changed += OnTextChanged;
            document.FileActionOccurred += OnFileAction;
            provider.workspace.WorkspaceChanged += OnWorkspaceChanged;
        }

        public event EventHandler<SnapshotSpanEventArgs>? TagsChanged;

        public IEnumerable<ITagSpan<IErrorTag>> GetTags(NormalizedSnapshotSpanCollection spans)
        {
            var current = Volatile.Read(ref published);
            if (current is null || current.Generation != Interlocked.Read(ref generation) || spans.Count == 0 ||
                !ReferenceEquals(spans[0].Snapshot, current.Snapshot) ||
                !ReferenceEquals(current.Snapshot, buffer.CurrentSnapshot) ||
                !ReferenceEquals(current.Solution, provider.workspace.CurrentSolution))
                yield break;

            foreach (var tag in current.Tags)
            {
                if (spans.Any(span => span.IntersectsWith(tag.Span)))
                    yield return tag;
            }
        }

        public void TrackView(ITextView view)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!views.Add(view))
                return;

            view.Closed += OnViewClosed;
            if (views.Count == 1)
                QueueRefresh();
        }

        private void OnViewClosed(object sender, EventArgs args)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var view = (ITextView)sender;
            view.Closed -= OnViewClosed;
            views.Remove(view);
            if (views.Count != 0)
                return;

            buffer.Changed -= OnTextChanged;
            document.FileActionOccurred -= OnFileAction;
            provider.workspace.WorkspaceChanged -= OnWorkspaceChanged;
            Interlocked.Increment(ref generation);
            pending?.Cancel();
            buffer.Properties.RemoveProperty(TaggerKey);
            ClearResults();
        }

        private void OnTextChanged(object sender, TextContentChangedEventArgs args) => QueueRefresh();
        private void OnFileAction(object sender, TextDocumentFileActionEventArgs args) => QueueRefresh();
        private void OnWorkspaceChanged(object sender, WorkspaceChangeEventArgs args) => QueueRefresh();

        private void QueueRefresh()
        {
            var requested = Interlocked.Increment(ref generation);
            _ = ThreadHelper.JoinableTaskFactory.RunAsync(() => RefreshAsync(requested));
        }

        private bool IsCurrentRequest(long requested)
            => views.Count != 0 && requested == Interlocked.Read(ref generation);

        private async Task RefreshAsync(long requested)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (!IsCurrentRequest(requested))
                return;

            pending?.Cancel();
            var source = new CancellationTokenSource();
            pending = source;
            var token = source.Token;

            try
            {
                ClearResults();
                await Task.Delay(EditDelay, token).ConfigureAwait(false);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                if (!IsCurrentRequest(requested) ||
                    !IsXamlPath(document.FilePath) ||
                    provider.services.GetService(typeof(SVsSolution)) is not IVsSolution vsSolution)
                    return;

                var path = Path.GetFullPath(document.FilePath);
                var snapshot = buffer.CurrentSnapshot;
                var solution = provider.workspace.CurrentSolution;
                var owners = XamlProjectOwnership.FindOwners(vsSolution, path);
                if (owners is null || owners.Count == 0)
                    return;

                var diagnostics = await Task.Run(async () =>
                {
                    var contexts = solution.Projects.Where(project =>
                        owners.Any(owner => XamlEditorDiagnostics.PathsEqual(project.FilePath, owner))).ToArray();
                    var text = SourceText.From(snapshot.GetText());
                    var results = await XamlEditorDiagnostics.AnalyzeAsync(contexts, owners, path, text, token)
                        .ConfigureAwait(false);
                    return results.Where(result => IsEditorDiagnostic(result.Diagnostic, path, text.Length))
                        .ToImmutableArray();
                }, token).ConfigureAwait(false);

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                if (IsCurrentRequest(requested) && ReferenceEquals(snapshot, buffer.CurrentSnapshot) &&
                    ReferenceEquals(solution, provider.workspace.CurrentSolution) &&
                    XamlEditorDiagnostics.PathsEqual(document.FilePath, path))
                    PublishResults(requested, snapshot, solution, path, diagnostics);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error))
            {
                Trace.TraceWarning("Typed XAML diagnostics could not analyze the active view: {0}", error.Message);
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (ReferenceEquals(pending, source))
                    pending = null;
                source.Dispose();
            }
        }

        private static bool IsEditorDiagnostic(Diagnostic diagnostic, string path, int textLength)
        {
            var location = diagnostic.Location;
            return diagnostic.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning &&
                location != Location.None && location.SourceSpan.End <= textLength &&
                XamlEditorDiagnostics.PathsEqual(location.GetLineSpan().Path, path);
        }

        private void PublishResults(long requested, ITextSnapshot snapshot, Solution solution, string path,
            ImmutableArray<XamlEditorDiagnostic> diagnostics)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (diagnostics.IsEmpty)
                return;

            var tags = diagnostics.GroupBy(result => result.Diagnostic.Location.SourceSpan).Select(group =>
            {
                var span = group.Key;
                var kind = group.Any(result => result.Diagnostic.Severity == DiagnosticSeverity.Error)
                    ? PredefinedErrorTypeNames.OtherError : PredefinedErrorTypeNames.Warning;
                var messages = group.OrderByDescending(result => result.Diagnostic.Severity)
                    .Select(result => result.Message).Distinct(StringComparer.Ordinal);
                return new TagSpan<IErrorTag>(new SnapshotSpan(snapshot, span.Start, span.Length),
                    new ErrorTag(kind, string.Join(Environment.NewLine, messages)));
            }).ToImmutableArray();

            Volatile.Write(ref published, new PublishedTags(requested, snapshot, solution, tags));
            provider.table.Publish(buffer, path, diagnostics);
            NotifyTagsChanged(snapshot);
        }

        private void ClearResults()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (Interlocked.Exchange(ref published, null) is null)
                return;

            provider.table.Remove(buffer);
            NotifyTagsChanged(buffer.CurrentSnapshot);
        }

        private void NotifyTagsChanged(ITextSnapshot snapshot)
            => TagsChanged?.Invoke(this, new SnapshotSpanEventArgs(new SnapshotSpan(snapshot, 0, snapshot.Length)));

        private sealed class PublishedTags
        {
            public PublishedTags(long generation, ITextSnapshot snapshot, Solution solution,
                ImmutableArray<TagSpan<IErrorTag>> tags)
            {
                Generation = generation;
                Snapshot = snapshot;
                Solution = solution;
                Tags = tags;
            }

            public long Generation { get; }
            public ITextSnapshot Snapshot { get; }
            public Solution Solution { get; }
            public ImmutableArray<TagSpan<IErrorTag>> Tags { get; }
        }
    }
}
