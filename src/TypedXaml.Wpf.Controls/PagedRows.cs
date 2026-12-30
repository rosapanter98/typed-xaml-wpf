using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

/// <summary>
/// An indexed, read-only WPF view over a paged provider. Create and use on the grid's
/// dispatcher. Compact columns can name a model property directly. Stock bindings
/// use Value.Name. Call RefreshAsync to load a query.
/// </summary>
public sealed class PagedRows<T, TKey> : CollectionView, IReadOnlyList<PagedRow<T>>, IPagedRows, IDisposable
    where T : class where TKey : notnull
{
    private sealed record Snapshot(int TotalCount, T[] Items, TKey[] Keys);
    private enum LookupKind { None, Find, Locate }

    private sealed class Page(int offset)
    {
        internal readonly int Offset = offset;
        internal readonly Dictionary<int, PagedRow<T>> Rows = new();
        internal readonly TaskCompletionSource<bool> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationTokenSource? Read;
        internal int Waiters;
        internal bool Viewport;
        internal Snapshot? Data;
        internal Exception? Error;
    }

    private readonly IGridPageSource<T, TKey> source;
    private readonly Func<T, TKey> key;
    private readonly int pageSize, capacity;
    private const int ParallelReads = 2;
    private readonly SemaphoreSlim operations = new(ParallelReads);
    private readonly Dictionary<int, LinkedListNode<Page>> cache = new();
    private readonly LinkedList<Page> recent = new();
    // A viewport probe must not cancel an explicit jump or selected-key restore.
    // This holds only pending reads, never additional cached result pages.
    private readonly Dictionary<int, Page> requested = new();
    // Selection and recycled containers can hold a row longer than the page is resident.
    // An evicted row must keep its identity without keeping its page or its siblings alive.
    private readonly Dictionary<int, WeakReference<PagedRow<T>>> evicted = new();
    private int pruneAt = 256;
    private object revision = new();
    private int count;
    private bool queued, disposed;
    private CancellationTokenSource? refresh, find, locate;
    private LookupKind failedLookup;

    public PagedRows(IGridPageSource<T, TKey> source, Func<T, TKey> key, int pageSize = 128, int cachePages = 6)
        : base(Array.Empty<PagedRow<T>>())
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cachePages);
        this.source = source ?? throw new ArgumentNullException(nameof(source));
        this.key = key ?? throw new ArgumentNullException(nameof(key));
        this.pageSize = pageSize;
        capacity = cachePages;
    }

    public GridQuery Query { get; private set; } = new();
    public bool IsInitialized { get; private set; }
    public bool IsRefreshing => refresh != null;
    public bool IsLoading { get; private set; }
    public Exception? Error { get; private set; }
    public int CachedPageCount => cache.Count;
    // This view is also the indexed source. Reporting the empty constructor
    // enumerable would hide the rows from WPF metadata and default-view queries.
    public override IEnumerable SourceCollection => this;
    public override int Count => count;
    public override bool IsEmpty => count == 0;
    public override bool CanFilter => false;
    public override bool CanGroup => false;
    public override bool CanSort => true;
    public override SortDescriptionCollection SortDescriptions { get; } = new();
    public event EventHandler? Refreshing;
    public event EventHandler? Refreshed;
    private event EventHandler? resetting;
    event EventHandler? IPagedRows.Resetting { add => resetting += value; remove => resetting -= value; }

    public PagedRow<T> this[int index] => (PagedRow<T>)GetItemAt(index);

    public override object GetItemAt(int index) => GetRow(index, retry: false, out _);

    private PagedRow<T> GetRow(int index, bool retry, out Page page)
    {
        CheckAccessAndLifetime();
        if ((uint)index >= (uint)count) throw new ArgumentOutOfRangeException(nameof(index));
        int offset = index - index % pageSize;
        Page? retired = null;
        bool added = false;
        if (requested.TryGetValue(offset, out var target)) page = target;
        else if (cache.TryGetValue(offset, out var node) && (!retry || node.Value.Error == null))
        {
            if (recent.First != node)
            {
                recent.Remove(node);
                recent.AddFirst(node);
            }
            page = node.Value;
        }
        else
        {
            retired = node?.Value ?? (cache.Count == capacity ? recent.Last!.Value : null);
            if (retired != null) Evict(retired);
            page = new Page(offset);
            Add(page);
            added = true;
            QueueReads();
        }
        if (retry) page.Waiters++;
        else page.Viewport = true;
        if (page.Rows.TryGetValue(index, out var row)) return row;
        if (!evicted.Remove(index, out var weak) || !weak.TryGetTarget(out row))
            row = new PagedRow<T>(revision, index);
        page.Rows.Add(index, row);
        if (page.Data is { } data) row.Key = data.Keys[index - offset];
        List<PagedRow<T>>? recovered = null;
        // A retry on any cell also recovers other visible cells on this page.
        if (added && evicted.Count > 0)
        {
            int length = Math.Min(pageSize, count - offset);
            for (int i = 0; i < length && !page.Ready.Task.IsCompleted && evicted.Count > 0; i++)
            {
                if (!evicted.Remove(offset + i, out var prior) || !prior.TryGetTarget(out var sibling)) continue;
                page.Rows.Add(sibling.Index, sibling);
                (recovered ??= new()).Add(sibling);
            }
        }
        // All indexes and collection state are consistent before any placeholder
        // notifies a handler that reads this collection or initiates another query.
        if (retired != null)
        {
            StopRows(retired);
            if (retry && failedLookup == LookupKind.None && retired.Error != null && ReferenceEquals(retired.Error, Error)) SetError(null);
        }
        else if (added) Changed(nameof(CachedPageCount));
        if (added) UpdateLoading();
        if (!disposed && ReferenceEquals(row.Revision, revision))
            row.Update(page.Data == null ? row.Value : page.Data.Items[index - offset], page.Data == null && page.Error == null, page.Error);
        if (recovered != null)
            foreach (var sibling in recovered)
                if (!disposed && ReferenceEquals(sibling.Revision, revision) && !page.Ready.Task.IsCompleted)
                    sibling.Update(sibling.Value, true, null);
        return row;
    }

    public override int IndexOf(object item) =>
        item is PagedRow<T> row && ReferenceEquals(row.Revision, revision) ? row.Index : -1;

    public override bool Contains(object item) => IndexOf(item) >= 0;

    // CollectionView's default currency code indexes its constructor enumerable.
    // Resolve currency directly to keep far-away moves constant time.
    public override bool MoveCurrentToPosition(int position)
    {
        VerifyAccess();
        if (position < -1 || position > Count) throw new ArgumentOutOfRangeException(nameof(position));
        if (CurrentPosition != position && OKToChangeCurrent())
        {
            SetCurrent((uint)position < (uint)Count ? this[position] : null, position, count);
            NotifyCurrency();
        }
        return (uint)CurrentPosition < (uint)Count;
    }

    protected override IEnumerator GetEnumerator() => Enumerate();
    IEnumerator<PagedRow<T>> IEnumerable<PagedRow<T>>.GetEnumerator() => Enumerate();

    private IEnumerator<PagedRow<T>> Enumerate()
    {
        var snapshot = revision;
        for (var i = 0; i < Count; i++)
        {
            if (snapshot != revision) throw new InvalidOperationException("The grid query changed during enumeration.");
            yield return this[i];
        }
    }

    protected override void RefreshOverride() => OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));

    public Task RefreshAsync() => RefreshAsync(Query);

    /// <summary>Replace the current result only after the new query has returned a valid first page.</summary>
    public Task RefreshAsync(GridQuery query, CancellationToken cancellationToken = default)
    {
        CheckAccessAndLifetime();
        ArgumentNullException.ThrowIfNull(query);
        if (cancellationToken.IsCancellationRequested) return Task.CompletedTask;
        var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var prior = refresh;
        refresh = request;
        prior?.Cancel();
        find?.Cancel();
        locate?.Cancel();
        // Keep the current placeholders until the replacement is committed. A
        // failed or cancelled query must resume loading the still-visible rows.
        foreach (var page in requested.Values.Concat(recent))
        {
            page.Read?.Cancel();
            page.Read = null;
        }
        Refreshing?.Invoke(this, EventArgs.Empty);
        if (prior == null) Changed(nameof(IsRefreshing));
        if (request == refresh) SetError(null);
        UpdateLoading();
        if (request != refresh)
        {
            request.Dispose();
            return Task.CompletedTask;
        }
        return Dispatcher.InvokeAsync(() => ReplaceAsync(query, request), DispatcherPriority.DataBind).Task.Unwrap();
    }

    private async Task ReplaceAsync(GridQuery query, CancellationTokenSource request)
    {
        Snapshot? result = null;
        Exception? error = null;
        try { result = await ReadAsync(query, 0, null, request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { error = ex; }
        using var dispose = request;
        if (request != refresh) return;
        if (result != null && !request.IsCancellationRequested) OnCurrentChanging();
        if (request != refresh) return;
        refresh = null;
        bool success = result != null && !request.IsCancellationRequested;
        if (success)
        {
            var retired = ClearPages();
            Query = query;
            count = result!.TotalCount;
            if (count > 0)
            {
                var first = new Page(0) { Data = result };
                first.Ready.SetResult(true);
                Add(first);
            }
            IsInitialized = true;
            SetCurrent(null, -1, count);
            // WPF searches the entire new collection for each old selection on
            // Reset. Paging can discard stale wrappers now and restore by key.
            resetting?.Invoke(this, EventArgs.Empty);
            foreach (var page in retired) StopRows(page);
            if (disposed) return;
            Changed(nameof(CachedPageCount));
            Changed(nameof(Query));
            Changed(nameof(IsInitialized));
            OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
            NotifyCurrency();
        }
        else QueueReads();
        if (refresh == null) SetError(error);
        Changed(nameof(IsRefreshing));
        UpdateLoading();
        if (success && refresh == null && !disposed) Refreshed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Wait for one row. A failed page is retried on explicit demand.</summary>
    public async Task<PagedRow<T>?> LoadAsync(int index, CancellationToken cancellationToken = default)
    {
        CheckAccessAndLifetime();
        if ((uint)index >= (uint)count || cancellationToken.IsCancellationRequested) return null;
        var row = GetRow(index, retry: true, out var page);
        var ready = page.Ready.Task;
        try { return await ready.WaitAsync(cancellationToken) && row.Revision == revision ? row : null; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return null; }
        finally
        {
            if (CheckAccess()) ReleaseWaiter(page);
            else await Dispatcher.InvokeAsync(() => ReleaseWaiter(page));
        }
    }

    private void ReleaseWaiter(Page page)
    {
        if (--page.Waiters > 0 || page.Ready.Task.IsCompleted) return;
        // Explicit loads share a read. Cancelling the last waiter should free
        // its slot unless the current viewport is also waiting for that page.
        bool resident = cache.TryGetValue(page.Offset, out var node) && node.Value == page;
        if (resident)
        {
            if (page.Viewport) return;
            recent.Remove(node!);
            cache.Remove(page.Offset);
        }
        else if (!requested.Remove(page.Offset)) return;
        Abandon(page);
        StopRows(page);
        if (resident) Changed(nameof(CachedPageCount));
        UpdateLoading();
    }

    private void Add(Page page) => cache.Add(page.Offset, recent.AddFirst(page));

    private void Evict(Page page)
    {
        recent.Remove(cache[page.Offset]);
        cache.Remove(page.Offset);
        if (page.Waiters > 0 && !page.Ready.Task.IsCompleted &&
            (page.Data != null || page.Error != null || requested.Count < ParallelReads))
        {
            requested.Add(page.Offset, page);
            return;
        }
        Abandon(page);
    }

    private void Abandon(Page page)
    {
        page.Read?.Cancel();
        page.Ready.TrySetResult(false);
        Remember(page);
    }

    private void Remember(Page page)
    {
        foreach (var row in page.Rows.Values)
            evicted[row.Index] = new(row);
        if (evicted.Count >= pruneAt)
        {
            foreach (var pair in evicted)
                if (!pair.Value.TryGetTarget(out _)) evicted.Remove(pair.Key);
            pruneAt = Math.Max(256, evicted.Count * 2);
        }
    }

    private void StopRows(Page page)
    {
        if (requested.ContainsKey(page.Offset)) return;
        foreach (var row in page.Rows.Values)
        {
            if (row.IsLoading && (row.Revision != revision || !cache.TryGetValue(page.Offset, out var replacement) ||
                !replacement.Value.Rows.ContainsKey(row.Index)))
                row.Update(row.Value, false, row.Error);
        }
    }

    private Page[] ClearPages()
    {
        var retired = requested.Values.Concat(recent).ToArray();
        revision = new();
        requested.Clear();
        recent.Clear();
        cache.Clear();
        evicted.Clear();
        pruneAt = 256;
        foreach (var page in retired)
        {
            page.Read?.Cancel();
            page.Ready.TrySetResult(false);
        }
        return retired;
    }

    private void QueueReads()
    {
        if (queued || IsRefreshing) return;
        queued = true;
        Dispatcher.InvokeAsync(StartReads, DispatcherPriority.Background);
    }

    // Coalesce all the intermediate GetItemAt calls in one scrolling/layout pass.
    private void StartReads()
    {
        queued = false;
        if (IsRefreshing) return;
        foreach (var page in requested.Values.Concat(recent).ToArray())
        {
            if (page.Read != null || page.Ready.Task.IsCompleted) continue;
            page.Read = new();
            _ = FillAsync(page, page.Read);
        }
    }

    private async Task FillAsync(Page page, CancellationTokenSource request)
    {
        Snapshot? result = null;
        Exception? error = null;
        try { result = await ReadAsync(Query, page.Offset, Count, request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { error = ex; }
        finally { request.Dispose(); }
        if (request.IsCancellationRequested || page.Read != request) return;
        page.Read = null;
        page.Error = error;
        page.Data = result;
        foreach (var row in page.Rows.Values.ToArray())
        {
            if (page.Ready.Task.IsCompleted) return; // discarded in a property notification
            if (result != null) row.Key = result.Keys[row.Index - page.Offset];
            row.Update(result?.Items[row.Index - page.Offset], false, error);
        }
        page.Ready.TrySetResult(result != null);
        if (requested.TryGetValue(page.Offset, out var target) && target == page)
        {
            requested.Remove(page.Offset);
            Remember(page);
        }
        else if (disposed || !cache.TryGetValue(page.Offset, out var node) || node.Value != page) return;
        if (error != null) SetError(error);
        UpdateLoading();
    }

    private Task<Snapshot> ReadAsync(GridQuery query, int offset, int? total, CancellationToken token) =>
        InvokeProviderAsync(async ct =>
        {
            var page = await source.ReadAsync(query, offset, pageSize, ct).ConfigureAwait(false);
            if (page == null || page.Items == null || page.TotalCount < offset ||
                (total.HasValue && total != page.TotalCount) || page.Items.Count != Math.Min(pageSize, page.TotalCount - offset))
                throw new InvalidOperationException("The grid provider returned an inconsistent range or total. Refresh the query.");
            int length = Math.Min(pageSize, page.TotalCount - offset);
            var values = new T[length];
            var keys = new TKey[length];
            var seen = new HashSet<TKey>(length);
            for (int i = 0; i < length; i++)
            {
                ct.ThrowIfCancellationRequested();
                values[i] = page.Items[i] ?? throw new InvalidOperationException("Grid page rows cannot be null.");
                keys[i] = key(values[i]);
                if (keys[i] == null || !seen.Add(keys[i]))
                    throw new InvalidOperationException("Each grid page must have unique, non-null keys.");
            }
            return new Snapshot(page.TotalCount, values, keys);
        }, token);

    public Task<int?> FindAsync(string text, int startIndex, bool backwards, CancellationToken cancellationToken = default)
    {
        CheckAccessAndLifetime();
        ArgumentNullException.ThrowIfNull(text);
        if ((uint)startIndex >= (uint)count) return Task.FromResult<int?>(null);
        return LookupAsync<int?>(LookupKind.Find, (query, token) => source.FindAsync(query, text, startIndex, backwards, token),
            static (index, _) => new(index), cancellationToken);
    }

    public Task<int?> LocateAsync(TKey key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        return LookupAsync<int?>(LookupKind.Locate, (query, token) => source.LocateAsync(query, key, token),
            static (index, _) => new(index), cancellationToken);
    }

    /// <summary>Locate and load one verified row for selection. Returns null when the key
    /// is missing, the request fails or is superseded, or the row moves during the read.</summary>
    public Task<PagedRow<T>?> LoadByKeyAsync(TKey key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        return LookupAsync<PagedRow<T>>(LookupKind.Locate, (query, token) => source.LocateAsync(query, key, token),
            async (index, token) =>
            {
                var row = await LoadAsync(index, token);
                return HasKey(row, key) ? row : null;
            }, cancellationToken);
    }

    // Keep ownership of the request through the page read. A new lookup or
    // refresh can supersede an index even after the provider returns it.
    private Task<TResult?> LookupAsync<TResult>(LookupKind kind, Func<GridQuery, CancellationToken, ValueTask<int?>> lookup,
        Func<int, CancellationToken, ValueTask<TResult?>> resolve, CancellationToken token)
    {
        CheckAccessAndLifetime();
        if (IsEmpty || IsRefreshing || token.IsCancellationRequested) return Task.FromResult<TResult?>(default);
        var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (kind == LookupKind.Find) { find?.Cancel(); find = request; }
        else { locate?.Cancel(); locate = request; }
        var query = Query;
        return Dispatcher.InvokeAsync(async Task<TResult?> () =>
        {
            try
            {
                var index = await InvokeProviderAsync(ct => lookup(query, ct), request.Token);
                if (request.IsCancellationRequested) return default;
                if (index < 0 || index >= count) throw new InvalidOperationException("The grid provider returned an invalid index.");
                var result = index is null ? default : await resolve(index.Value, request.Token);
                // A valid miss is also a successful lookup. Preserve any
                // independent page, refresh or other lookup failure.
                if (!request.IsCancellationRequested && failedLookup == kind) SetError(null);
                return request.IsCancellationRequested ? default : result;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { return default; }
            catch (Exception ex) { if (!request.IsCancellationRequested) SetError(ex, kind); return default; }
            finally
            {
                if (find == request) find = null;
                if (locate == request) locate = null;
                request.Dispose();
            }
        }, DispatcherPriority.DataBind).Task.Unwrap();
    }

    // Even a synchronous database provider must not block WPF. Keep its slot until
    // it really returns, even when cancellation has already released the caller.
    private async Task<TResult> InvokeProviderAsync<TResult>(Func<CancellationToken, ValueTask<TResult>> operation, CancellationToken token)
    {
        await operations.WaitAsync(token).ConfigureAwait(false);
        var inner = Task.Run(async () =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                // Never run a provider's cancellation callbacks inline on the dispatcher.
                using var worker = new CancellationTokenSource();
                using var registration = token.Register(() => _ = SignalWorkerAsync(worker));
                return await operation(worker.Token).ConfigureAwait(false);
            }
            finally { operations.Release(); }
        });
        _ = inner.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await inner.WaitAsync(token).ConfigureAwait(false);
    }

    private static async Task SignalWorkerAsync(CancellationTokenSource worker)
    {
        try { await worker.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { /* A retired provider cannot fail a newer query. */ }
    }

    object? IPagedRows.GetKey(object? row) => row is PagedRow<T> item && item.Revision == revision ? item.Key : null;

    private bool HasKey(object? row, TKey key) =>
        row is PagedRow<T> { Value: not null, Key: TKey actual } item && item.Revision == revision &&
        EqualityComparer<TKey>.Default.Equals(actual, key);

    bool IPagedRows.HasKey(object? row, object key) => key is TKey value && HasKey(row, value);

    int? IPagedRows.GetMissedIndex(object? row) =>
        row is PagedRow<T> { Value: null, Error: null, IsLoading: false } item && item.Revision == revision ? item.Index : null;

    async Task<object?> IPagedRows.LoadByKeyAsync(object key, CancellationToken cancellationToken) =>
        key is TKey value ? await LoadByKeyAsync(value, cancellationToken) : null;

    async Task<object?> IPagedRows.LoadAsync(int index, CancellationToken cancellationToken) =>
        await LoadAsync(index, cancellationToken);

    private void SetError(Exception? error, LookupKind lookup = LookupKind.None)
    {
        failedLookup = lookup;
        if (ReferenceEquals(Error, error)) return;
        Error = error;
        Changed(nameof(Error));
    }

    private void UpdateLoading()
    {
        bool loading = IsRefreshing || requested.Count > 0 || recent.Any(page => !page.Ready.Task.IsCompleted);
        if (IsLoading == loading) return;
        IsLoading = loading;
        Changed(nameof(IsLoading));
    }

    private void Changed(string name) => OnPropertyChanged(new(name));

    private void NotifyCurrency()
    {
        OnCurrentChanged();
        Changed(nameof(CurrentItem));
        Changed(nameof(CurrentPosition));
        Changed(nameof(IsCurrentBeforeFirst));
        Changed(nameof(IsCurrentAfterLast));
    }

    private void CheckAccessAndLifetime()
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
    }

    public void Dispose()
    {
        VerifyAccess();
        if (disposed) return;
        disposed = true;
        refresh?.Cancel();
        refresh = null;
        find?.Cancel();
        locate?.Cancel();
        var retired = ClearPages();
        count = 0;
        SetCurrent(null, -1, 0);
        foreach (var page in retired) StopRows(page);
        Changed(nameof(CachedPageCount));
        Changed(nameof(IsRefreshing));
        UpdateLoading();
        OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
        NotifyCurrency();
    }
}
