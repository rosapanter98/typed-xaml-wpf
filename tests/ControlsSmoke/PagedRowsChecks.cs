using System.Collections.Concurrent;
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class PagedRowsChecks
{
    private sealed record Ticket(int Id, string Name);

    private sealed class Provider : IGridPageSource<Ticket, int>
    {
        internal const int Total = 1_000_000;
        internal readonly ConcurrentQueue<int> Reads = new();
        internal Func<GridQuery, int, int, CancellationToken, ValueTask<GridPage<Ticket>>>? Read { get; set; }
        internal Func<int, CancellationToken, ValueTask<int?>>? Locate { get; set; }

        internal static GridPage<Ticket> Page(GridQuery query, int offset, int count)
        {
            int total = query.Search == "empty" ? 0 : Total;
            return new(total, Enumerable.Range(offset, Math.Min(count, total - offset))
                .Select(i => new Ticket(i, query.Search + i)).ToArray());
        }

        public ValueTask<GridPage<Ticket>> ReadAsync(GridQuery query, int offset, int count, CancellationToken token)
        {
            Reads.Enqueue(offset);
            return Read?.Invoke(query, offset, count, token) ?? new(Page(query, offset, count));
        }

        public ValueTask<int?> FindAsync(GridQuery query, string text, int startIndex, bool backwards, CancellationToken token) =>
            new((int?)int.Parse(text));

        public ValueTask<int?> LocateAsync(GridQuery query, int key, CancellationToken token) =>
            Locate?.Invoke(key, token) ?? new(key);
    }

    internal static async Task Run()
    {
        var provider = new Provider();
        using var rows = new PagedRows<Ticket, int>(provider, row => row.Id, 64, 4);
        await rows.RefreshAsync();
        Require(rows.Count == Provider.Total && rows[0].Value?.Id == 0 && provider.Reads.Count == 1, "initial page");
        var first = rows[0];
        var view = CollectionViewSource.GetDefaultView(rows);
        Require(ReferenceEquals(view, rows) && CollectionViewSource.IsDefaultView(view) &&
            view.SourceCollection is IReadOnlyList<PagedRow<Ticket>> source && source.Count == Provider.Total &&
            ReferenceEquals(source[0], first), "indexed source and default view");
        var grid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, ItemsSource = rows };
        _ = ((IItemProperties)grid.Items).ItemProperties;
        Require(grid.Items.Count == Provider.Total && ReferenceEquals(grid.Items[0], first) &&
            rows.CachedPageCount == 1 && provider.Reads.Count == 1, "sparse grid metadata");
        grid.ItemsSource = null;
        var distant = rows[997_000];
        Require(distant.IsLoading && distant.Value == null && rows.IndexOf(distant) == 997_000, "placeholder");
        Require(ReferenceEquals(distant, await rows.LoadAsync(997_000)) && distant.Value?.Id == 997_000 &&
            rows.MoveCurrentTo(distant) && rows.CurrentPosition == 997_000 && provider.Reads.Count == 2, "distant currency");
        for (int i = 0; i < 1_000; i++) _ = rows[i * 800];
        var last = await rows.LoadAsync(Provider.Total - 1);
        Require(last?.Value?.Id == Provider.Total - 1 && rows.CachedPageCount == 4 &&
            provider.Reads.Count <= 6 && ReferenceEquals(first, rows[0]), "coalesced scrolling and selection identity");
        Require(await rows.FindAsync("42", 0, false) == 42 && await rows.LocateAsync(0) == 0, "provider lookup");
        await rows.RefreshAsync(new("empty"));
        Require(rows.IsEmpty && rows.Count == 0 && rows.CurrentItem == null && rows.IndexOf(first) == -1, "empty replacement");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await CheckFailures();
        await CheckInterruptedPage();
        await CheckKeys();
        await CheckLoadByKey();
        await CheckLookupErrors();
        await CheckReentry();
        await CheckCancellation();
        await CheckBoundedReads();
        await CheckLoadCancellation(1);
        await CheckLoadCancellation(6);
    }

    private static async Task CheckInterruptedPage()
    {
        var provider = new Provider();
        using var rows = new PagedRows<Ticket, int>(provider, row => row.Id, 64, 1);
        await rows.RefreshAsync();
        var started = NewSignal();
        var release = NewSignal();
        int attempts = 0;
        provider.Read = async (query, offset, count, token) =>
        {
            if (query.Search == "bad") throw new InvalidOperationException("bad query");
            if (offset > 0 && Interlocked.Increment(ref attempts) == 1)
            {
                started.SetResult();
                await release.Task.ConfigureAwait(false);
            }
            return Provider.Page(query, offset, count);
        };
        var pending = rows[80_000];
        try
        {
            await started.Task.WaitAsync(Timeout);
            await rows.RefreshAsync(new("bad")).WaitAsync(Timeout);
            Require(ReferenceEquals(await rows.LoadAsync(80_000).WaitAsync(Timeout), pending) &&
                pending.Value?.Id == 80_000 && rows.Error?.Message == "bad query", "resume pending rows after failed replacement");
        }
        finally { release.TrySetResult(); }
        var jumping = rows.LoadAsync(42);
        _ = rows[81_000]; // WPF can probe another viewport during an explicit jump.
        var reached = await jumping.WaitAsync(Timeout);
        Require(reached?.Value?.Id == 42 && ReferenceEquals(reached, rows[42]) && rows.CachedPageCount == 1,
            "an explicit jump survives a competing viewport read");
    }

    private static async Task CheckKeys()
    {
        var provider = new Provider();
        using var duplicate = new PagedRows<Ticket, int>(provider, _ => 0);
        await duplicate.RefreshAsync();
        Require(!duplicate.IsInitialized && !duplicate.IsRefreshing && duplicate.Error != null, "duplicate keys");
        using var throwing = new PagedRows<Ticket, int>(provider, _ => throw new InvalidOperationException("bad key"));
        await throwing.RefreshAsync();
        Require(!throwing.IsInitialized && !throwing.IsRefreshing && throwing.Error?.Message == "bad key", "provider key failure");
    }

    private static async Task CheckLoadByKey()
    {
        var provider = new Provider();
        using var rows = new PagedRows<Ticket, int>(provider, row => row.Id, 32, 2);
        await rows.RefreshAsync();
        var row = await rows.LoadByKeyAsync(987_654);
        Require(row?.Value?.Id == 987_654 && ReferenceEquals(row, rows[987_654]) && provider.Reads.Count == 2,
            "key lookup must seek a distant page without scanning");
        provider.Locate = (key, _) => new(key == 0 ? null : key + 1);
        Require(await rows.LoadByKeyAsync(0) == null && await rows.LoadByKeyAsync(1) == null && rows.Error == null,
            "a missing or moved key must not select a different record");
        var locating = NewSignal();
        var release = NewSignal();
        provider.Locate = async (key, _) =>
        {
            locating.TrySetResult();
            await release.Task;
            return key;
        };
        try
        {
            var stale = rows.LoadByKeyAsync(42);
            await locating.Task.WaitAsync(Timeout);
            await rows.RefreshAsync(new("next")).WaitAsync(Timeout);
            Require(await stale.WaitAsync(Timeout) == null, "a replaced query invalidates an outstanding location");
        }
        finally { release.TrySetResult(); }
        provider.Locate = null;
        foreach (var interruption in new[] { "cancel", "replace", "refresh" })
        {
            var loading = NewSignal();
            provider.Read = async (query, offset, count, token) =>
            {
                if (offset > 0)
                {
                    loading.TrySetResult();
                    await Task.Delay(Timeout, token);
                }
                return Provider.Page(query, offset, count);
            };
            using var caller = new CancellationTokenSource();
            var pending = rows.LoadByKeyAsync(54_321, caller.Token);
            await loading.Task.WaitAsync(Timeout);
            if (interruption == "cancel") caller.Cancel();
            else if (interruption == "replace")
                Require((await rows.LoadByKeyAsync(0).WaitAsync(Timeout))?.Value?.Id == 0, "newer lookup wins");
            else await rows.RefreshAsync(new("changed")).WaitAsync(Timeout);
            Require(await pending.WaitAsync(Timeout) == null && rows.Error == null, "interrupted key read " + interruption);
        }
    }

    private static async Task CheckLookupErrors()
    {
        var failure = new InvalidOperationException("lookup unavailable");
        var provider = new Provider
        {
            Locate = (key, _) => key < 0 ? throw failure : new(key == 0 ? null : key)
        };
        using var rows = new PagedRows<Ticket, int>(provider, row => row.Id);
        await rows.RefreshAsync();
        Require(await rows.LoadByKeyAsync(-1) == null && rows.Error == failure, "failed location");
        Require(await rows.FindAsync("1", 0, false) == 1 && rows.Error == failure, "find must not erase a location failure");
        Require(await rows.LoadByKeyAsync(0) == null && rows.Error == null, "a valid missing key clears an earlier failure");
        Require(await rows.LocateAsync(-1) == null && rows.Error == failure, "another failed location");
        Require((await rows.LoadByKeyAsync(800_000))?.Value?.Id == 800_000 && rows.Error == null, "distant key retry");
        Require(await rows.FindAsync("-1", 0, false) == null && rows.Error != null, "invalid find index");
        Require(await rows.LocateAsync(12) == 12 && rows.Error != null, "location must not erase a find failure");
        Require(await rows.FindAsync("12", 0, false) == 12 && rows.Error == null, "find retry");
        // Providers may reuse an exception instance for different operations.
        await rows.LocateAsync(-1);
        provider.Read = (_, _, _, _) => throw failure;
        Require(await rows.LoadByKeyAsync(600_000) == null && rows.Error == failure, "a matching key can still fail to load");
        Require(await rows.LoadByKeyAsync(0) == null && rows.Error == failure, "lookup must not erase an independent page error");
        provider.Read = null;
        Require(await rows.LoadAsync(600_000) != null && rows.Error == null, "retrying the failed page clears its error");
    }

    private static async Task CheckFailures()
    {
        var provider = new Provider();
        using var rows = new PagedRows<Ticket, int>(provider, row => row.Id);
        await rows.RefreshAsync(new("kept"));
        var saved = rows[0];
        provider.Read = (_, _, _, _) => throw new InvalidOperationException("unavailable");
        await rows.RefreshAsync(new("failed"));
        Require(rows.Error != null && !rows.IsLoading && rows.Query.Search == "kept" && ReferenceEquals(rows[0], saved),
            "a refresh failure preserves the previous result");
        var first = rows[200];
        var neighbor = rows[201];
        Require(await rows.LoadAsync(200) == null && first.Error != null && neighbor.Error != null,
            "one failure is shared by the page");
        provider.Read = null;
        Require(ReferenceEquals(first, await rows.LoadAsync(200)) && first.Value?.Id == 200 && first.Error == null &&
            neighbor.Value?.Id == 201 && neighbor.Error == null, "retry refreshes other realized rows on the same page");
        provider.Read = (_, _, _, _) => new(new GridPage<Ticket>(Provider.Total, []));
        Require(await rows.LoadAsync(500) == null && rows[500].Error is InvalidOperationException, "short page");
        Require(await rows.FindAsync("-1", 1, true) == null && rows.Error != null, "invalid search result");
    }

    private static async Task CheckReentry()
    {
        var provider = new Provider();
        using var rows = new PagedRows<Ticket, int>(provider, row => row.Id, 16, 1);
        Task? nested = null;
        bool requested = false;
        ((INotifyPropertyChanged)rows).PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(rows.IsRefreshing) || !rows.IsRefreshing || requested) return;
            requested = true;
            nested = rows.RefreshAsync(new("newer"));
        };
        await rows.RefreshAsync(new("obsolete"));
        await nested!;
        Require(rows.Query.Search == "newer" && provider.Reads.Count == 1 && rows[0].Value?.Name == "newer0", "nested refresh");
        var pending = rows[200];
        PagedRow<Ticket>? readInHandler = null;
        pending.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(pending.IsLoading) && !pending.IsLoading) readInHandler = rows[400];
        };
        _ = rows[300];
        Require(readInHandler != null && ReferenceEquals(readInHandler, await rows.LoadAsync(400)) &&
            readInHandler.Value?.Id == 400 && rows.CachedPageCount == 1, "eviction permits reentrant reads");
        var filling = rows[128];
        filling.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(filling.Value)) rows.Dispose();
        };
        Require(await rows.LoadAsync(128) == null && rows.IsEmpty && !rows.IsLoading, "dispose during publication");
    }

    private static async Task CheckCancellation()
    {
        var started = NewSignal();
        var returned = NewSignal();
        var release = NewSignal();
        var cancelled = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int dispatcher = Environment.CurrentManagedThreadId;
        var provider = new Provider
        {
            Read = async (query, offset, count, token) =>
            {
                if (query.Search == "slow")
                {
                    using var registration = token.Register(() => cancelled.TrySetResult(Environment.CurrentManagedThreadId));
                    started.SetResult();
                    await release.Task.ConfigureAwait(false); // Simulate a provider that ignores cancellation.
                    returned.SetResult();
                }
                return Provider.Page(query, offset, count);
            }
        };
        using var rows = new PagedRows<Ticket, int>(provider, row => row.Id);
        try
        {
            var earlier = rows.RefreshAsync(new("slow"));
            await started.Task.WaitAsync(Timeout);
            await rows.RefreshAsync(new("new")).WaitAsync(Timeout);
            await earlier.WaitAsync(Timeout);
            Require(await cancelled.Task.WaitAsync(Timeout) != dispatcher, "provider cancellation ran on the dispatcher");
        }
        finally { release.TrySetResult(); }
        await returned.Task.WaitAsync(Timeout);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Require(rows.Query.Search == "new" && rows[0].Value?.Name == "new0" && rows.Error == null, "late query reply");
    }

    private static async Task CheckBoundedReads()
    {
        var provider = new Provider();
        using var rows = new PagedRows<Ticket, int>(provider, row => row.Id, 16, 4);
        await rows.RefreshAsync();
        var two = NewSignal();
        var release = NewSignal();
        int active = 0, overLimit = 0;
        provider.Read = async (query, offset, count, token) =>
        {
            int now = Interlocked.Increment(ref active);
            if (now > 2) Interlocked.Increment(ref overLimit);
            if (now == 2) two.TrySetResult();
            try { await release.Task.ConfigureAwait(false); }
            finally { Interlocked.Decrement(ref active); }
            return Provider.Page(query, offset, count);
        };
        var retired = rows[100];
        _ = rows[200];
        try
        {
            await two.Task.WaitAsync(Timeout);
            for (int i = 1; i <= 100; i++) _ = rows[1_000 * i];
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(!retired.IsLoading && provider.Reads.Count == 3 && rows.CachedPageCount == 4, "queued demand is bounded");
        }
        finally { release.TrySetResult(); }
        var last = await rows.LoadAsync(100_000).WaitAsync(Timeout);
        Require(last?.Value?.Id == 100_000 && overLimit == 0 && retired.Value == null, "cancelled work holds its slot");
    }

    private static async Task CheckLoadCancellation(int capacity)
    {
        var provider = new Provider();
        using var rows = new PagedRows<Ticket, int>(provider, row => row.Id, 16, capacity);
        await rows.RefreshAsync();
        var running = NewSignal();
        var cancelled = NewSignal();
        var release = NewSignal();
        int started = 0, stopped = 0;
        provider.Read = async (query, offset, count, token) =>
        {
            if (offset is 16 or 32)
            {
                if (Interlocked.Increment(ref started) == 2) running.TrySetResult();
                try { await release.Task.WaitAsync(token).ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    if (Interlocked.Increment(ref stopped) == 2) cancelled.TrySetResult();
                    throw;
                }
            }
            return Provider.Page(query, offset, count);
        };

        using var caller = new CancellationTokenSource();
        var first = rows.LoadAsync(16, caller.Token);
        var second = rows.LoadAsync(32, caller.Token);
        try
        {
            await running.Task.WaitAsync(Timeout);
            caller.Cancel();
            Require(await first == null && await second == null, "cancelled explicit page loads");
            var next = await rows.LoadAsync(64).WaitAsync(Timeout);
            await cancelled.Task.WaitAsync(Timeout);
            Require(next?.Value?.Id == 64, "cancelled jumps do not block later reads");
        }
        finally { release.TrySetResult(); }

        var shared = NewSignal();
        var finish = NewSignal();
        provider.Read = async (query, offset, count, token) =>
        {
            shared.SetResult();
            await finish.Task.WaitAsync(token).ConfigureAwait(false);
            return Provider.Page(query, offset, count);
        };
        using var one = new CancellationTokenSource();
        var left = rows.LoadAsync(80, one.Token);
        var right = rows.LoadAsync(81);
        await shared.Task.WaitAsync(Timeout);
        one.Cancel();
        Require(await left == null, "one shared waiter can cancel independently");
        finish.SetResult();
        Require((await right.WaitAsync(Timeout))?.Value?.Id == 81, "another waiter still owns the shared read");
    }

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Paged rows failed: " + message);
    }
}
