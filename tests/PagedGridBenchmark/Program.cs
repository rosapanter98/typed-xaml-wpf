using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace PagedGridBenchmark;

public sealed record LoanList(PagedRows<Loan, int> Loans);

public partial class LoanGrid : DataGrid
{
    public LoanGrid() => InitializeComponent();
}

internal static class Program
{
    private const int PageSize = 128;

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var count = int.Parse(args[2]);
            if (args[0] == "seed")
            {
                LoanStore.Seed(args[1], count);
                return 0;
            }
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var test = Measure(args[0], new LoanStore(args[1]), count, int.Parse(args[3]), int.Parse(args[5]))
                .WaitAsync(TimeSpan.FromMinutes(2));
            if (!test.IsCompleted)
            {
                var frame = new DispatcherFrame();
                test.GetAwaiter().OnCompleted(() => frame.Continue = false);
                Dispatcher.PushFrame(frame);
            }
            File.WriteAllText(args[4], JsonSerializer.Serialize(test.GetAwaiter().GetResult()));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static DataGrid Stock()
    {
        var grid = new DataGrid
        {
            IsReadOnly = true, CanUserAddRows = false, AutoGenerateColumns = false,
            SelectionMode = DataGridSelectionMode.Single, RowHeight = 26,
            EnableRowVirtualization = true, EnableColumnVirtualization = true
        };
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
        foreach (var (name, width) in new[] { ("Id", 100), ("Equipment", 224), ("Borrower", 200) })
            grid.Columns.Add(new DataGridTextColumn { Header = name, Width = width, Binding = new Binding(name) });
        return grid;
    }

    private static async Task<object> Measure(string mode, LoanStore store, int count, int jumps, int cachePages)
    {
        var focus = Keyboard.FocusedElement;
        using var pages = mode == "paged" ? new PagedRows<Loan, int>(store, row => row.Id, PageSize, cachePages) : null;
        var grid = pages is null ? Stock() : new LoanGrid();
        var size = new Size(620, 320);
        using var window = new HwndSource(new HwndSourceParameters("Paged grid verification")
        {
            Width = (int)size.Width, Height = (int)size.Height, WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = 0x08000080
        }) { RootVisual = grid };
        grid.Measure(size);
        grid.Arrange(new Rect(size));
        grid.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var viewer = Children<ScrollViewer>(grid).First();

        var before = GC.GetTotalMemory(true);
        var allocation = GC.GetTotalAllocatedBytes(true);
        var timer = Stopwatch.StartNew();
        if (pages is null)
            grid.ItemsSource = (await store.ReadAsync(new GridQuery(), 0, count, default)).Items;
        else
            grid.DataContext = new LoanList(pages);
        await Until(() => grid.Items.Count == count && Displays(0, 1) && Displays(5, 6), "first visible rows");
        var readyMs = timer.Elapsed.TotalMilliseconds;
        var allocated = GC.GetTotalAllocatedBytes(true) - allocation;
        var firstRows = store.Materialized;
        var retained = GC.GetTotalMemory(true) - before;
        var first = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
        var label = (TextBlock)grid.Columns[1].GetCellContent(first);
        var direct = !BindingOperations.IsDataBound(label, TextBlock.TextProperty);
#if BENCHMARK_DIRECT
        var expectedDirect = pages is not null;
#else
        const bool expectedDirect = false;
#endif
        if (direct != expectedDirect) throw new InvalidOperationException($"Unexpected {mode} display binding route.");
        var realized = Children<DataGridRow>(grid).Count();
        if (!grid.EnableRowVirtualization || realized is < 6 or > 100 ||
            (pages is null ? firstRows != count : firstRows > PageSize * cachePages))
            throw new InvalidOperationException($"Unexpected initial load. Rows {realized}, data {firstRows}.");

        // Drive the actual scrollbar. Calling LoadAsync first would hide the
        // time between a thumb jump and a visible, populated row.
        var samples = new List<double>();
        var maximumCache = 0;
        for (int i = 0; i < jumps; i++)
        {
            // Visit each slice once, alternating ends. A fixed stride can
            // alias with the row count and measure two cached pages forever.
            var slice = i % 2 == 0 ? jumps - i / 2 : (i + 1) / 2;
            var index = (int)((long)slice * (count - 1) / jumps);
            timer.Restart();
            viewer.ScrollToVerticalOffset(index);
            await Until(() => Displays(index, index + 1), $"scroll to {index}");
            samples.Add(timer.Elapsed.TotalMilliseconds);
            maximumCache = Math.Max(maximumCache, pages?.CachedPageCount ?? 0);
        }
        var scrollRows = store.Materialized;
        var scrollReads = store.Requests;
        double? sortMs = null;
        long? sortAllocated = null;
        if (pages is not null)
        {
            // With a small source, jumping back to evicted rows can read
            // more than the source length. Bound work by the viewports.
            if (maximumCache > cachePages || store.Peak > 2 || scrollRows > PageSize * (1 + 3 * jumps))
                throw new InvalidOperationException($"Unexpected paging cost. Cache {maximumCache}, concurrent {store.Peak}, rows {scrollRows}.");
            if (cachePages == 1)
            {
                // Both sides of a page boundary must remain visible even
                // when only one of the two pages fits in the cache.
                const int boundary = PageSize * 4;
                viewer.ScrollToVerticalOffset(boundary - 2);
                await Until(() => Displays(boundary - 2, boundary - 1) && Displays(boundary + 3, boundary + 4),
                    "viewport spanning two pages");
            }
            await VerifyQuery();
        }
        if (Keyboard.FocusedElement != focus) throw new InvalidOperationException("Grid changed keyboard focus.");
        window.RootVisual = null;
        return new
        {
            mode, direct, count, cachePages, readyMs, firstRows, allocated, retained, realized, scrollRows, scrollReads,
            maximumCache, peak = store.Peak, jumpsMs = samples, sortMs, sortAllocated, verified = true
        };

        bool Displays(int index, int id)
        {
            if (grid.ItemContainerGenerator.ContainerFromIndex(index) is not DataGridRow row) return false;
            var cell = grid.Columns[1].GetCellContent(row);
            var text = cell as TextBlock ?? (cell is null ? null : Children<TextBlock>(cell).FirstOrDefault());
            return text?.Text == $"Camera {id:D7}";
        }

        async Task Until(Func<bool> done, string phase)
        {
            var elapsed = Stopwatch.StartNew();
            while (true)
            {
                // Let DataBind, layout and render drain first. Polling with
                // Task.Delay(1) can quantize a fast read to a whole timer tick.
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                grid.UpdateLayout();
                if (done()) return;
                if (pages?.Error is { } error) throw new InvalidOperationException(phase, error);
                if (elapsed.Elapsed.TotalSeconds > 15)
                    throw new TimeoutException($"{mode} {phase}, offset {viewer.VerticalOffset}, total {grid.Items.Count}, " +
                        $"requests {store.Requests}, loaded {store.Materialized}, first visible " +
                        $"{Children<DataGridRow>(grid).FirstOrDefault()?.GetIndex()}.");
                var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Completed(object? sender, DispatcherHookEventArgs args)
                {
                    if (args.Operation.Priority >= DispatcherPriority.Background) next.TrySetResult();
                }
                var hooks = grid.Dispatcher.Hooks;
                hooks.OperationCompleted += Completed;
                try { await next.Task.WaitAsync(TimeSpan.FromSeconds(1)); }
                catch (TimeoutException) { /* Check the phase timeout and diagnostic context above. */ }
                finally { hooks.OperationCompleted -= Completed; }
            }
        }

        async Task VerifyQuery()
        {
            viewer.ScrollToTop();
            await Until(() => Displays(0, 1), "return to evicted page");
            grid.SelectedIndex = 42;
            await Until(() => grid.SelectedItem is PagedRow<Loan> { Value.Id: 43 }, "initial key");
            Paging.SetFind(grid, "ålesund 100%_");
            await Until(() => Paging.GetMatchIndex(grid) == 42 && Displays(42, 43), "find with literal wildcard");
            if (!await Paging.FindAsync(grid)) throw new InvalidOperationException("F3 failed.");
            await Until(() => Paging.GetMatchIndex(grid) == count - 6 && Displays(count - 6, count - 5), "next match");
            if (!await Paging.FindAsync(grid) || Paging.GetMatchIndex(grid) != 42 ||
                !await Paging.FindAsync(grid, true) || Paging.GetMatchIndex(grid) != count - 6 ||
                grid.SelectedItem is not PagedRow<Loan> { Value.Id: 43 })
                throw new InvalidOperationException("Find did not wrap in both directions while retaining the selected key.");
            Paging.SetFind(grid, "");
            var dispatcher = grid.Dispatcher;
            var sortStart = GC.GetAllocatedBytesForCurrentThread();
            timer.Restart();
            await Paging.SortAsync(grid, "Value.Equipment", ListSortDirection.Descending);
            await Until(() => grid.SelectedIndex == count - 43 &&
                grid.SelectedItem is PagedRow<Loan> { Value.Id: 43 }, "restore sorted key");
            sortMs = timer.Elapsed.TotalMilliseconds;
            dispatcher.VerifyAccess();
            sortAllocated = GC.GetAllocatedBytesForCurrentThread() - sortStart;
            // A stale selected wrapper makes WPF probe every index on Reset.
            // That allocates a row per slot even when the provider reads only
            // a handful of pages. Allow ample headroom over the realized rows.
            if (count >= 100_000 && sortAllocated > Math.Max(16L * 1024 * 1024, 64L * count))
                throw new InvalidOperationException($"Sorting allocated {sortAllocated} bytes on the dispatcher for {count} rows.");
            Paging.SetSearch(grid, "ålesund 100%_");
            await Until(() => grid.Items.Count == 2 && Displays(0, count - 5) && Displays(1, 43) &&
                grid.SelectedItem is PagedRow<Loan> { Value.Id: 43 }, "filter and restore sorted key");
            Paging.SetSearch(grid, "absent");
            await Until(() => grid.Items.Count == 0 && grid.SelectedItem is null && !pages!.IsLoading, "empty result");
            if (pages!.CachedPageCount > cachePages || pages.Error is not null)
                throw new InvalidOperationException("A query retained excess pages or failed.", pages.Error);
        }
    }

    private static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Children<T>(child)) yield return nested;
        }
    }
}
