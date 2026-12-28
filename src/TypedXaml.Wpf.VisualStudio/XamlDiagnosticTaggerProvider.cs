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
using Microsoft.VisualStudio.Threading;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;

namespace TypedXaml.Wpf.VisualStudio;

// A project change can race an analysis that already captured the old solution.
// Giving each project graph its own filter keeps late writes on that old graph.
internal sealed class XamlProjectFilter
{
    internal sealed class Scope
    {
        internal volatile ImmutableHashSet<ProjectId>? Projects;
    }

    private volatile Scope current = new();
    internal Scope Current => current;
    internal void Reset() => current = new();

    internal bool ShouldRefresh(WorkspaceChangeKind kind, ProjectId? project, bool editWillCapture = false)
    {
        if (project is not null && kind is (WorkspaceChangeKind.DocumentChanged or
            WorkspaceChangeKind.AdditionalDocumentChanged or WorkspaceChangeKind.AnalyzerConfigDocumentChanged))
        {
            // Roslyn also reports an open XAML buffer edit as an additional file change.
            if (editWillCapture && kind == WorkspaceChangeKind.AdditionalDocumentChanged) return false;
            return current.Projects?.Contains(project) != false;
        }

        // A reference or linked file can add an owner we didn't watch before.
        Reset();
        return true;
    }
}

[Export(typeof(IViewTaggerProvider))]
[ContentType("XAML")]
[TagType(typeof(IErrorTag))]
[TagType(typeof(IClassificationTag))]
[TextViewRole(PredefinedTextViewRoles.Document)]
internal sealed class XamlDiagnosticTaggerProvider : IViewTaggerProvider
{
    private static readonly object TaggerKey = new();
    private readonly ITextDocumentFactoryService documents;
    private readonly VisualStudioWorkspace workspace;
    private readonly IServiceProvider services;
    private readonly XamlDiagnosticTable table;
    private readonly IClassificationTypeRegistryService classifications;

    [ImportingConstructor]
    public XamlDiagnosticTaggerProvider(ITextDocumentFactoryService documents, VisualStudioWorkspace workspace,
        [Import(typeof(SVsServiceProvider))] IServiceProvider services, XamlDiagnosticTable table,
        IClassificationTypeRegistryService classifications)
    {
        this.documents = documents;
        this.workspace = workspace;
        this.services = services;
        this.table = table;
        this.classifications = classifications;
    }

    public ITagger<T>? CreateTagger<T>(ITextView textView, ITextBuffer buffer) where T : ITag
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if ((typeof(T) != typeof(IErrorTag) && typeof(T) != typeof(IClassificationTag)) || textView.IsClosed ||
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

    private sealed class DocumentTagger : ITagger<IErrorTag>, ITagger<IClassificationTag>
    {
        private static readonly TimeSpan EditDelay = TimeSpan.FromMilliseconds(250);
        private readonly XamlDiagnosticTaggerProvider provider;
        private readonly ITextBuffer buffer;
        private readonly ITextDocument document;
        private readonly HashSet<ITextView> views = new();
        private long generation;
        private long? editAwaitingCapture;
        private CancellationTokenSource? pending;
        private PublishedTags? published;
        private readonly XamlProjectFilter projectFilter = new();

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

        private PublishedTags? CurrentTags(NormalizedSnapshotSpanCollection spans)
        {
            var current = Volatile.Read(ref published);
            if (current is null || spans.Count == 0 || !ReferenceEquals(spans[0].Snapshot.TextBuffer, buffer)) return null;
            var snapshot = spans[0].Snapshot;
            if (ReferenceEquals(snapshot, current.Snapshot)) return current;

            // Keep the last results in place while the next analysis runs. Clearing
            // them on each edit makes squiggles and colors flicker while typing.
            var moved = current.MoveTo(snapshot);
            if (snapshot.Version.VersionNumber > current.Snapshot.Version.VersionNumber)
                Interlocked.CompareExchange(ref published, moved, current);
            return moved;
        }

        public IEnumerable<ITagSpan<IErrorTag>> GetTags(NormalizedSnapshotSpanCollection spans)
        {
            var current = CurrentTags(spans);
            if (current is null) yield break;

            foreach (var tag in current.Tags)
            {
                if (spans.Any(span => span.IntersectsWith(tag.Span)))
                    yield return tag;
            }
        }

        IEnumerable<ITagSpan<IClassificationTag>> ITagger<IClassificationTag>.GetTags(NormalizedSnapshotSpanCollection spans)
        {
            var current = CurrentTags(spans);
            if (current is null) yield break;

            // The editor asks for small visible regions on every scroll. Seek
            // straight to the first possibly overlapping token in this snapshot.
            var tokens = current.Colors;
            var low = 0;
            var high = tokens.Length;
            while (low < high)
            {
                var mid = low + (high - low) / 2;
                if (tokens[mid].Span.End < spans[0].Start) low = mid + 1;
                else high = mid;
            }
            for (var i = low; i < tokens.Length && tokens[i].Span.Start <= spans[spans.Count - 1].End; i++)
            {
                var tag = tokens[i];
                if (spans.Any(span => span.IntersectsWith(tag.Span))) yield return tag;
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

        private void OnTextChanged(object sender, TextContentChangedEventArgs args) => QueueRefresh(edit: true);

        private void OnFileAction(object sender, TextDocumentFileActionEventArgs args)
        {
            projectFilter.Reset();
            QueueRefresh();
        }

        private void OnWorkspaceChanged(object sender, WorkspaceChangeEventArgs args)
        {
            // Only the UI thread can tell that the pending edit has not read
            // CurrentSolution yet. Later or off-thread events need a new read.
            var editWillCapture = ThreadHelper.CheckAccess() && editAwaitingCapture == Interlocked.Read(ref generation);
            if (projectFilter.ShouldRefresh(args.Kind, args.ProjectId, editWillCapture)) QueueRefresh();
        }

        private void QueueRefresh(bool edit = false)
        {
            var requested = Interlocked.Increment(ref generation);
            RefreshAsync(requested, edit).Forget();
        }

        private bool IsCurrentRequest(long requested)
            => views.Count != 0 && requested == Interlocked.Read(ref generation);

        private async Task RefreshAsync(long requested, bool edit)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (!IsCurrentRequest(requested))
                return;

            pending?.Cancel();
            var source = new CancellationTokenSource();
            pending = source;
            editAwaitingCapture = edit ? requested : null;
            var token = source.Token;

            try
            {
                await Task.Delay(EditDelay, token).ConfigureAwait(false);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                if (!IsCurrentRequest(requested)) return;
                editAwaitingCapture = null;
                if (!IsXamlPath(document.FilePath) ||
                    provider.services.GetService(typeof(SVsSolution)) is not IVsSolution vsSolution)
                {
                    ClearResults();
                    return;
                }

                var path = Path.GetFullPath(document.FilePath);
                var snapshot = buffer.CurrentSnapshot;
                var scope = projectFilter.Current;
                var solution = provider.workspace.CurrentSolution;
                var owners = XamlProjectOwnership.FindOwners(vsSolution, path);
                if (owners is null || owners.Count == 0)
                {
                    scope.Projects = null;
                    ClearResults();
                    return;
                }

                var (contexts, text, colors, projects) = await Task.Run(async () =>
                {
                    var contexts = XamlProjectOwnership.Contexts(solution, owners, token);
                    var graph = solution.GetProjectDependencyGraph();
                    var relevant = contexts.Select(context => context.Id).ToImmutableHashSet();
                    foreach (var context in contexts)
                        relevant = relevant.Union(graph.GetProjectsThatThisProjectTransitivelyDependsOn(context.Id));
                    var text = SourceText.From(snapshot.GetText());
                    var colors = ImmutableArray<(TextSpan Span, string Kind)>.Empty;
                    try
                    {
                        colors = await XamlExpressionColors.FindAsync(contexts, owners, path, text, token).ConfigureAwait(false);
                    }
                    catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error))
                    {
                        Trace.TraceWarning("Typed XAML coloring unavailable: {0}", error.Message);
                    }
                    // Until Roslyn has loaded the owner, any project change can matter.
                    return (contexts, text, colors, contexts.Length == 0 ? null : relevant);
                }, token).ConfigureAwait(false);

                bool StillCurrent() => IsCurrentRequest(requested) && ReferenceEquals(snapshot, buffer.CurrentSnapshot) &&
                    XamlEditorDiagnostics.PathsEqual(document.FilePath, path);

                var analysis = Task.Run(async () =>
                {
                    var results = await XamlEditorDiagnostics.AnalyzeAsync(contexts, owners, path, text, token)
                        .ConfigureAwait(false);
                    return results.Where(result => IsEditorDiagnostic(result.Diagnostic, path, text.Length))
                        .ToImmutableArray();
                }, token);

                async Task PublishAsync()
                {
                    var classifications = ImmutableArray<TagSpan<IClassificationTag>>.Empty;
                    if (!colors.IsEmpty)
                    {
                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                        if (!StillCurrent()) return;
                        // Only the current view can publish the project filter. A slower
                        // worker for a previous snapshot must never replace it.
                        scope.Projects = projects;
                        classifications = CreateClassifications(snapshot, colors);
                        if (!StillCurrent()) return;

                        // Analysis often finishes while we wait for the UI. In that case
                        // publish both sets of tags together on this same UI turn.
                        if (!classifications.IsEmpty && !analysis.IsCompleted)
                        {
                            // Keep highlighting responsive while a slow analysis runs.
                            var errors = Volatile.Read(ref published)?.ErrorsFor(snapshot) ??
                                ImmutableArray<TagSpan<IErrorTag>>.Empty;
                            Volatile.Write(ref published, new PublishedTags(snapshot, errors, classifications));
                            NotifyTagsChanged(snapshot);
                        }
                    }

                    var diagnostics = await analysis.ConfigureAwait(false);
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
                    if (!StillCurrent()) return;
                    if (colors.IsEmpty) scope.Projects = projects;
                    if (diagnostics.IsEmpty && classifications.IsEmpty) ClearResults();
                    else PublishResults(snapshot, path, diagnostics, classifications);
                }

                // A stale view or a failed classification can end PublishAsync early.
                // Observe the worker before disposing its cancellation source.
                await Task.WhenAll(analysis, PublishAsync()).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception error) when (XamlEditorDiagnostics.IsRecoverable(error))
            {
                Trace.TraceWarning("Typed XAML diagnostics could not analyze the active view: {0}", error.Message);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (IsCurrentRequest(requested)) ClearResults();
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (ReferenceEquals(pending, source))
                {
                    pending = null;
                    editAwaitingCapture = null;
                }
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

        private void PublishResults(ITextSnapshot snapshot, string path,
            ImmutableArray<XamlEditorDiagnostic> diagnostics, ImmutableArray<TagSpan<IClassificationTag>> classifications)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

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

            Volatile.Write(ref published, new PublishedTags(snapshot, tags, classifications));
            if (diagnostics.IsEmpty) provider.table.Remove(buffer);
            else provider.table.Publish(buffer, path, diagnostics);
            NotifyTagsChanged(snapshot);
        }

        private ImmutableArray<TagSpan<IClassificationTag>> CreateClassifications(ITextSnapshot snapshot,
            ImmutableArray<(TextSpan Span, string Kind)> colors)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var classifications = ImmutableArray.CreateBuilder<TagSpan<IClassificationTag>>(colors.Length);
            var palette = new Dictionary<string, ClassificationTag?>();
            foreach (var (span, kind) in colors)
            {
                if (!palette.TryGetValue(kind, out var tag))
                    palette[kind] = tag = provider.classifications.GetClassificationType(kind) is { } type
                        ? new ClassificationTag(type) : null;
                if (tag is not null)
                    classifications.Add(new TagSpan<IClassificationTag>(new SnapshotSpan(snapshot, span.Start, span.Length), tag));
            }
            // A missing classification can leave unused slots in the builder.
            return FinishTags(classifications);
        }

        private static ImmutableArray<TagSpan<T>> FinishTags<T>(ImmutableArray<TagSpan<T>>.Builder tags) where T : ITag
            => tags.Count == tags.Capacity ? tags.MoveToImmutable() : tags.ToImmutable();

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
            public PublishedTags(ITextSnapshot snapshot,
                ImmutableArray<TagSpan<IErrorTag>> tags, ImmutableArray<TagSpan<IClassificationTag>> colors)
            {
                Snapshot = snapshot;
                Tags = tags;
                Colors = colors;
            }

            public ITextSnapshot Snapshot { get; }
            public ImmutableArray<TagSpan<IErrorTag>> Tags { get; }
            public ImmutableArray<TagSpan<IClassificationTag>> Colors { get; }

            // Provisional colors replace the old colors. Only errors need translating.
            public ImmutableArray<TagSpan<IErrorTag>> ErrorsFor(ITextSnapshot snapshot)
                => ReferenceEquals(snapshot, Snapshot) ? Tags : Move(Tags, snapshot);

            public PublishedTags MoveTo(ITextSnapshot snapshot)
                => ReferenceEquals(snapshot, Snapshot) ? this : new PublishedTags(snapshot, Move(Tags, snapshot), Move(Colors, snapshot));

            private static ImmutableArray<TagSpan<T>> Move<T>(ImmutableArray<TagSpan<T>> tags, ITextSnapshot snapshot) where T : ITag
            {
                if (tags.IsEmpty) return tags;
                var moved = ImmutableArray.CreateBuilder<TagSpan<T>>(tags.Length);
                foreach (var tag in tags)
                {
                    var span = tag.Span.TranslateTo(snapshot, SpanTrackingMode.EdgeExclusive);
                    // Deleting the marked text also removes its result.
                    if (span.Length != 0 || tag.Span.Length == 0) moved.Add(new TagSpan<T>(span, tag.Tag));
                }
                return FinishTags(moved);
            }
        }
    }
}
