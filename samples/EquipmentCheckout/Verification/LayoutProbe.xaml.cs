using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using static EquipmentCheckout.Verification.AppSmoke;

namespace EquipmentCheckout.Verification;

public sealed class LayoutDraft : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs All = new(string.Empty);
    private static readonly PropertyChangedEventArgs BorrowerChanged = new(nameof(Borrower));
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool CanEdit { get; private set; } = true;
    public double BarWidth => CanEdit ? 120 : 60;
    internal int Reads;
    private string borrower = "Initial";
    public string Borrower
    {
        get { Reads++; return borrower; }
        set => Publish(value, all: false);
    }

    internal void Publish(string value, bool all)
    {
        borrower = value;
        PropertyChanged?.Invoke(this, all ? All : BorrowerChanged);
    }

    internal Action CaptureBorrowerChange()
    {
        var captured = PropertyChanged ?? throw new InvalidOperationException("No attached columns.");
        return () => captured(this, BorrowerChanged);
    }

    internal void Refresh(bool canEdit)
    {
        CanEdit = canEdit;
        PropertyChanged?.Invoke(this, All);
    }
}

public partial class LayoutProbe : StackPanel
{
    private int measures, arrangements;
    public LayoutProbe() => InitializeComponent();

    protected override Size MeasureOverride(Size availableSize)
    {
        measures++;
        return base.MeasureOverride(availableSize);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        arrangements++;
        return base.ArrangeOverride(finalSize);
    }

    internal static void Run()
    {
        var draft = new LayoutDraft();
        var view = new LayoutProbe { DataContext = draft };
        using var host = new HeadlessWindow(view, 240, 80);
        Require(view.IsLoaded && !BindingOperations.IsDataBound(view.Hint, VisibilityProperty)
            && !BindingOperations.IsDataBound(view.Bar, WidthProperty), "Layout benchmark requires direct bindings.");
        view.CheckWrites(draft);
        for (int pass = 0; pass <= 5; pass++)
        {
            view.Replay(draft, pass, toggle: false);
            view.Replay(draft, pass, toggle: true);
        }
        var template = (DataTemplate)view.Resources["Worker"];
        MeasureWorker(template);
        VerifyConcurrentDelivery(template);
        MeasureRetiredFeed(template);
    }

    private void CheckWrites(LayoutDraft draft)
    {
        // Seed equal, distinct local boxes outside the timed loop. The stock setters
        // replace them even if WPF suppresses the property-changed notification.
        const int count = 128;
        int visibilityWrites = 0, widthWrites = 0;
        for (int i = 0; i < count; i++)
        {
            object visible = Visibility.Visible;
            object width = draft.BarWidth;
            Hint.SetValue(VisibilityProperty, visible);
            Bar.SetValue(WidthProperty, width);
            draft.Refresh(true);
            if (!ReferenceEquals(visible, Hint.ReadLocalValue(VisibilityProperty))) visibilityWrites++;
            if (!ReferenceEquals(width, Bar.ReadLocalValue(WidthProperty))) widthWrites++;
        }
        Console.WriteLine($"Writes repeats={count} visibility={visibilityWrites} width={widthWrites}");
    }

    private void Replay(LayoutDraft draft, int pass, bool toggle)
    {
        const int count = 4096;
        HeadlessWindow.Pump();
        measures = arrangements = 0;
        int dirty = 0;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            bool show = !toggle || (i & 1) != 0;
            draft.Refresh(show);
            if (!IsMeasureValid || !Bar.IsMeasureValid) dirty++;
            UpdateLayout();
            if (Hint.Visibility != (show ? Visibility.Visible : Visibility.Collapsed) || Bar.ActualWidth != draft.BarWidth)
                throw new InvalidOperationException("The refreshed hint or bar did not match the draft.");
        }
        var elapsed = Stopwatch.GetElapsedTime(start);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        if (pass > 0)
            Console.WriteLine(FormattableString.Invariant($"Layout toggle={toggle} pass={pass} refreshes={count} dirty={dirty} measures={measures} arrangements={arrangements} ms={elapsed.TotalMilliseconds:F3} bytes={bytes}"));
    }

    // Only opt-in batching may merge reads. The ordered path must deliver each one.
    private static bool ExpectedWorkerReads(int reads, int changes, bool blocked = false)
    {
#if TYPEDXAML_WPF_BATCH_WORKER_TEXT
        return blocked ? reads == 1 : reads > 0 && reads <= changes;
#else
        return reads == changes;
#endif
    }

    // Unlike the timed backlog, let the dispatcher drain while producers post.
    private static void VerifyConcurrentDelivery(DataTemplate template)
    {
        var draft = new LayoutDraft();
        var label = (TextBlock)template.LoadContent();
        label.DataContext = draft;
        using var host = new HeadlessWindow(label, 240, 40);
        var dispatcher = label.Dispatcher;
        var frame = new DispatcherFrame();
        draft.Reads = 0;
        var producers = Task.Run(() =>
        {
            try
            {
                Parallel.For(0, 2, producer =>
                {
                    for (int i = 0; i < 4096; i++)
                        draft.Borrower = $"Borrower {producer}-{i}";
                });
                draft.Borrower = "Confirmed";
            }
            finally
            {
                dispatcher.InvokeAsync(() => frame.Continue = false, DispatcherPriority.ApplicationIdle);
            }
        });
        Dispatcher.PushFrame(frame);
        producers.GetAwaiter().GetResult();
        Require(label.Text == "Confirmed" && ExpectedWorkerReads(draft.Reads, 8193),
            "A concurrent update was lost or delivered more than once.");
        Console.WriteLine($"Concurrent notifications=8193 reads={draft.Reads} final={label.Text}");
    }

    // Unlike the blocked backlog, race each burst with a running UI dispatcher.
    // A low-priority checkpoint lets WPF finish pending transfers before we verify it.
    internal static void MeasureFeed()
    {
        var template = (DataTemplate)new LayoutProbe().Resources["Worker"];
        ReplayFeed(StockCell(), "stock");
        var label = (TextBlock)template.LoadContent();
#if CHECKOUT_DIRECT
        const string route = "direct";
#else
        const string route = "compiled";
#endif
        ReplayFeed(label, route);
        foreach (bool mounted in new[] { true, false })
        foreach (bool all in new[] { false, true })
        {
            MeasureRecycledRows("stock", StockCell, mounted, all);
            MeasureRecycledRows(route, () => (TextBlock)template.LoadContent(), mounted, all);
        }
        MeasurePendingRows("stock", StockCell);
        MeasurePendingRows(route, () => (TextBlock)template.LoadContent());

        static TextBlock StockCell()
        {
            var cell = new TextBlock();
            cell.SetBinding(TextBlock.TextProperty, new Binding(nameof(LayoutDraft.Borrower)));
            return cell;
        }

        static void ReplayFeed(TextBlock label, string route)
        {
            const int bursts = 64, size = 128;
            var names = Enumerable.Range(0, bursts * size).Select(i => $"Borrower {i}").ToArray();
            var draft = new LayoutDraft();
            label.DataContext = draft;
            using var host = new HeadlessWindow(label, 240, 40);
            var dispatcher = label.Dispatcher;
            CheckCell(label, route, mounted: true);
            for (int pass = 0; pass <= 3; pass++)
            {
                var frame = new DispatcherFrame();
                var times = new double[bursts];
                draft.Reads = 0;
                var before = GC.GetAllocatedBytesForCurrentThread();
                var producer = Task.Run(() =>
                {
                    try
                    {
                        var bytes = GC.GetAllocatedBytesForCurrentThread();
                        for (int i = 0; i < bursts; i++)
                        {
                            var start = Stopwatch.GetTimestamp();
                            for (int j = 0; j < size; j++)
                                draft.Borrower = names[i * size + j];
                            var displayed = dispatcher.Invoke(() => label.Text, DispatcherPriority.ApplicationIdle);
                            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                            Require(displayed == names[(i + 1) * size - 1], "Feed missed the final value of a burst.");
                        }
                        return GC.GetAllocatedBytesForCurrentThread() - bytes;
                    }
                    finally
                    {
                        dispatcher.InvokeAsync(() => frame.Continue = false, DispatcherPriority.ApplicationIdle);
                    }
                });
                Dispatcher.PushFrame(frame);
                var worker = producer.GetAwaiter().GetResult();
                var ui = GC.GetAllocatedBytesForCurrentThread() - before;
                if (route == "direct")
                    Require(ExpectedWorkerReads(draft.Reads, names.Length), "Unexpected number of worker transfers.");
                Array.Sort(times);
                if (pass > 0)
                    Console.WriteLine(FormattableString.Invariant($"Stream route={route} pass={pass} bursts={bursts} size={size} reads={draft.Reads} median_ms={times[bursts / 2]:F3} p95_ms={times[(int)(bursts * 0.95)]:F3} worker={worker} ui={ui}"));
            }
        }
    }

    private static void CheckCell(TextBlock cell, string route, bool mounted)
    {
        Require(cell.IsLoaded == mounted && BindingOperations.IsDataBound(cell, TextBlock.TextProperty) == (route != "direct"),
            $"Unexpected binding or load state for {route} (mounted={mounted}).");
    }

    // Hold the UI thread while a whole viewport gets recycled. The allocation
    // counter covers just the first DataContext assignments to already mounted cells.
    private static void MeasurePendingRows(string route, Func<TextBlock> create)
    {
        const int count = 128;
        var panel = new StackPanel();
        var dispatcher = panel.Dispatcher;
        using var host = new HeadlessWindow(panel, 240, 320);
        for (int pass = 0; pass <= 5; pass++)
        {
            panel.Children.Clear();
            var cells = Enumerable.Range(0, count).Select(_ => create()).ToArray();
            foreach (var cell in cells) panel.Children.Add(cell);
            dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

            var (old, first, checkpoint) = QueueAndReplace(cells, route);
            int pending = CountLive(old);
            Require(checkpoint.Status == DispatcherOperationStatus.Pending, "The dispatcher ran during recycling.");
            dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            int drained = CountLive(old);
            Require(cells.All(cell => cell.Text == "Current"), "A queued notification changed a replacement cell.");
            if (pass > 0)
                Console.WriteLine($"Pending route={route} pass={pass} rows={count} first={first} paused={pending} after={drained}");
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static (WeakReference[], long, DispatcherOperation) QueueAndReplace(TextBlock[] cells, string route)
        {
            var drafts = cells.Select(_ => new LayoutDraft()).ToArray();
            var old = drafts.Select(draft => new WeakReference(draft)).ToArray();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < cells.Length; i++) cells[i].DataContext = drafts[i];
            long first = GC.GetAllocatedBytesForCurrentThread() - before;
            var dispatcher = cells[0].Dispatcher;
            dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            foreach (var cell in cells) CheckCell(cell, route, mounted: true);
            Require(cells.All(cell => cell.Text == "Initial"), "A fresh cell did not bind.");

            var checkpoint = dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Normal);
            Task.Run(() =>
            {
                foreach (var draft in drafts) draft.Borrower = "Retired";
            }).GetAwaiter().GetResult();
            foreach (var cell in cells) cell.DataContext = new LayoutDraft { Borrower = "Current" };
            return (old, first, checkpoint);
        }

        static int CountLive(WeakReference[] old)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            return old.Count(reference => reference.IsAlive);
        }
    }

    // Isolate the first worker post per subscription from steady-state feed cost.
    // Account for the UI rebind separately so moving allocations to setup is visible.
    private static void MeasureRecycledRows(string route, Func<TextBlock> create, bool mounted, bool all)
    {
        const int count = 128;
        var panel = new StackPanel();
        var cells = Enumerable.Range(0, count).Select(_ => create()).ToArray();
        foreach (var cell in cells) panel.Children.Add(cell);
        using var host = mounted ? new HeadlessWindow(panel, 240, 320) : null;
        for (int pass = 0; pass <= 5; pass++)
        {
            var drafts = Enumerable.Range(0, count).Select(_ => new LayoutDraft()).ToArray();
            var names = Enumerable.Range(0, count).Select(i => $"Borrower {pass}-{i}").ToArray();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < count; i++) cells[i].DataContext = drafts[i];
            panel.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            long rebind = GC.GetAllocatedBytesForCurrentThread() - before;
            foreach (var cell in cells) CheckCell(cell, route, mounted);
            foreach (var draft in drafts) draft.Reads = 0;
            before = GC.GetAllocatedBytesForCurrentThread();
            long worker = Task.Run(() =>
            {
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < count; i++) drafts[i].Publish(names[i], all);
                return GC.GetAllocatedBytesForCurrentThread() - start;
            }).GetAwaiter().GetResult();
            panel.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            long ui = GC.GetAllocatedBytesForCurrentThread() - before;
            for (int i = 0; i < count; i++)
                Require(cells[i].Text == names[i] && (route != "direct" || drafts[i].Reads == 1),
                    "Recycled row missed its first update or read twice.");
            if (pass > 0)
                Console.WriteLine($"Recycled route={route} mounted={mounted} all={all} pass={pass} rows={count} rebind={rebind} worker={worker} ui={ui}");
        }
    }

    // The feed can capture the invocation list before the grid recycles its rows.
    private static void MeasureRetiredFeed(DataTemplate template)
    {
        const int count = 128;
        var panel = new StackPanel();
        for (int i = 0; i < count; i++) panel.Children.Add((TextBlock)template.LoadContent());
        using var host = new HeadlessWindow(panel, 240, 320);
        var dispatcher = panel.Dispatcher;
        for (int pass = 0; pass <= 5; pass++)
        {
            var retired = new LayoutDraft { Borrower = "Retired" };
            var current = new LayoutDraft { Borrower = "Current" };
            panel.DataContext = retired;
            HeadlessWindow.Pump();
            var captured = retired.CaptureBorrowerChange();
            panel.DataContext = current;
            HeadlessWindow.Pump();
            long before = GC.GetAllocatedBytesForCurrentThread();
            long worker = Task.Run(() =>
            {
                long start = GC.GetAllocatedBytesForCurrentThread();
                captured();
                return GC.GetAllocatedBytesForCurrentThread() - start;
            }).GetAwaiter().GetResult();
            dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            long ui = GC.GetAllocatedBytesForCurrentThread() - before;
            Require(panel.Children.OfType<TextBlock>().All(label => label.Text == "Current"),
                "A captured worker notification overwrote a recycled label.");
            if (pass > 0)
                Console.WriteLine($"Retired pass={pass} labels={count} worker={worker} ui={ui}");
        }
    }

    private static void MeasureWorker(DataTemplate template)
    {
        var draft = new LayoutDraft();
        var label = (TextBlock)template.LoadContent();
        label.DataContext = draft;
        using var host = new HeadlessWindow(label, 240, 40);
        Require(label.Text == "Initial" && !BindingOperations.IsDataBound(label, TextBlock.TextProperty),
            "Worker benchmark requires a direct text binding.");
        for (int pass = 0; pass <= 5; pass++)
        {
            var names = Enumerable.Range(0, 1024).Select(i => $"Borrower {pass}-{i}").ToArray();
            draft.Reads = 0;
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            // Hold the dispatcher until the entire burst has been posted.
            long worker = Task.Run(() =>
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                foreach (var name in names) draft.Borrower = name;
                return GC.GetAllocatedBytesForCurrentThread() - before;
            }).GetAwaiter().GetResult();
            label.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            var elapsed = Stopwatch.GetElapsedTime(start);
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            Require(label.Text == names[^1] && ExpectedWorkerReads(draft.Reads, names.Length, blocked: true),
                "Unexpected worker read count or final label.");
            if (pass > 0)
                Console.WriteLine(FormattableString.Invariant($"Worker pass={pass} notifications={names.Length} reads={draft.Reads} ms={elapsed.TotalMilliseconds:F3} worker={worker} ui={bytes}"));
        }
    }
}
