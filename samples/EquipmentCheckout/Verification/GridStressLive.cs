using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace EquipmentCheckout.Verification;

internal static partial class GridStress
{
    private const int HotRows = 16;
    private const int Warmup = 16;

    internal static async Task RunLiveAsync()
    {
        int count = Setting("CHECKOUT_GRID_ROWS", 250_000, 1_024, 1_000_000);
        int seed = Setting("CHECKOUT_STRESS_SEED", 72931, 0, int.MaxValue);
        var variant = Environment.GetEnvironmentVariable("CHECKOUT_GRID_VARIANT") ?? "both";
#if CHECKOUT_CONTROLS_38
        if (variant == "save-switch")
        {
            await MeasureSaveAndSwitchAsync(count, Setting("CHECKOUT_GRID_STEPS", 32, 1, 512));
            return;
        }
#endif
#if CHECKOUT_VERIFY_GRID39
        if (variant == "find")
        {
            var run = new WorkflowRun(count, Setting("CHECKOUT_GRID_STEPS", 16, 1, 512), seed, false);
            await run.FindAsync();
            return;
        }
#endif
#if CHECKOUT_VERIFY_GRID38
        if (variant == "header-typing")
        {
            var run = new WorkflowRun(count, Setting("CHECKOUT_GRID_STEPS", 16, 1, 512), seed, false);
            run.TypeInHeader();
            return;
        }
#endif
#if CHECKOUT_VERIFY_GRID37
        if (variant is "workflow" or "workflow-stock")
        {
            bool validate = Environment.GetEnvironmentVariable("CHECKOUT_GRID_VALIDATE_ONLY") == "1";
            MeasureWorkflow(variant == "workflow-stock", count,
                validate ? 2 : Setting("CHECKOUT_GRID_STEPS", 32, 32, 4096), seed, validate);
            return;
        }
#endif
        int steps = Setting("CHECKOUT_GRID_STEPS", 256, 32, 4096);
#if CHECKOUT_VERIFY_GRID36
        if (variant == "live-columns")
        {
            await MeasureLiveColumnsAsync(count, steps, seed);
            return;
        }
#endif
#if CHECKOUT_VERIFY_COMPONENTS && CHECKOUT_FORMS_26
        if (variant is "lookup" or "lookup-stock")
        {
            MeasureLookups(variant == "lookup-stock", count, steps, seed);
            return;
        }
#endif
        if (variant == "native")
        {
            // Same layout as light, using plain WPF bindings so we can isolate the effect of the templates.
            var grid = new GridStressStock();
            grid.Columns[1] = TextColumn("Borrower", nameof(CheckoutDraft.Borrower));
            grid.Columns[2] = TextColumn("Rename equipment", nameof(CheckoutDraft.Equipment));
            await MeasureLiveAsync(grid, count, steps, seed);
            return;

            static DataGridTextColumn TextColumn(string header, string path) => new()
            {
                Header = header, Width = 155, SortMemberPath = path,
                Binding = new Binding(path) { ValidatesOnExceptions = true }
            };
        }
#if CHECKOUT_VERIFY_COMPONENTS
        if (variant is "enum" or "enum-stock")
        {
            MeasureEnum(variant == "enum-stock", count, steps, seed);
            return;
        }
        if (variant == "light")
        {
            // Time only the three columns shared with GridStressTyped and GridStressStock.
            var grid = new GridStressLight();
            grid.Columns.RemoveAt(4);
            grid.Columns.RemoveAt(3);
            await MeasureLiveAsync(grid, count, steps, seed);
            var rows = new ObservableCollection<CheckoutDraft>(Enumerable.Range(0, 1024).Select(CreateRow));
            var fullGrid = new GridStressLight { ItemsSource = rows };
            using var host = new HeadlessWindow(fullGrid, 720, 800);
            CheckLightEdits(fullGrid, rows);
            Console.WriteLine("light edit, validation recovery, cancel and recycling passed");
            return;
        }
#endif
        Require(variant is "stock" or "compiled" or "both", "Unsupported CHECKOUT_GRID_VARIANT for this build. See the grid workloads in samples/EquipmentCheckout/README.md and check the package version and Controls settings.");
        if (variant != "compiled") await MeasureLiveAsync(new GridStressStock(), count, steps, seed);
        if (variant != "stock") await MeasureLiveAsync(new GridStressTyped(), count, steps, seed);

        static int Setting(string name, int fallback, int min, int max)
        {
            if (Environment.GetEnvironmentVariable(name) is not { } text) return fallback;
            return int.TryParse(text, out int value) && value >= min && value <= max
                ? value : throw new ArgumentException($"{name} must be between {min} and {max}.");
        }
    }

    private static string GridName(DataGrid grid) =>
        grid is GridStressStock && grid.Columns[1] is DataGridTextColumn ? "GridStressNative" : grid.GetType().Name;

    private static async Task MeasureLiveAsync(DataGrid grid, int count, int steps, int seed)
    {
        Console.WriteLine($"{GridName(grid)} rows={count} steps={steps} seed={seed}");
        var rows = new ObservableCollection<CheckoutDraft>(Enumerable.Range(0, count).Select(CreateRow));
        grid.ItemsSource = rows;
        using var host = new HeadlessWindow(grid, 640, 800);
        // Keep sort, filter, validation, and forced collections out of the timing samples.
        var result = Replay(grid, rows, steps, seed);
        var workerMode = Environment.GetEnvironmentVariable("CHECKOUT_GRID_WORKER");
        if (workerMode is "1" or "live" or "sustained" or "sustained-live" or "recycled")
            await MeasureWorkerAsync(grid, rows, workerMode);
        await RaceRecyclingAsync(grid, rows);
        ExerciseLiveEdits(grid, rows);
        await ExerciseLiveLifetimeAsync(grid, rows);
        Console.WriteLine("GRID " + JsonSerializer.Serialize(result));
    }

    // The backlog separates posting from draining. Live mode lets the UI run
    // while the producer publishes the same burst, so those phases can overlap.
    private static async Task MeasureWorkerAsync(DataGrid grid, ObservableCollection<CheckoutDraft> rows, string mode)
    {
        bool recycle = mode == "recycled";
        int ticks = recycle ? 1 : 8;
        bool live = mode is "live" or "sustained-live";
        bool sustained = mode is "sustained" or "sustained-live";
        int warmup = sustained ? 1024 : Warmup;
        int bursts = sustained ? 256 : 64;
        var scroll = BindingSmoke.FindChild<DataGridRowsPresenter>(grid)!;
        int first = 0;
        var visible = new CheckoutDraft[HotRows];
        MoveTo(0);
        var setters = new Samples();
        var pump = new Samples();
        var total = new Samples();
        var equipment = new string[ticks * HotRows];
        var names = new string[ticks * HotRows];
        for (int batch = -warmup; batch < bursts; batch++)
        {
            PrepareBurst(batch);
            var start = Sample.Start();
            var producer = Task.Run(() =>
            {
                var begin = Sample.Start();
                Publish();
                return (begin, end: Sample.Start());
            });
            var worker = live ? await producer : producer.GetAwaiter().GetResult();
            var written = Sample.Start();
            // WPF can split worker notifications across several ContextIdle callbacks.
            // Wait below that priority so all three routes include the final UI transfer.
            grid.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            if (batch >= 0)
            {
                var done = Sample.Start();
                setters.Add(worker.begin, worker.end);
                pump.Add(written, done);
                total.Add(start, done);
            }
            VerifyBurst();
        }
        // Use the same blocked reference burst in both modes. A dispatcher hook changes
        // the cost of every post, even when the handler just increments a counter.
        PrepareBurst(bursts);
        var hooks = grid.Dispatcher.Hooks;
        var posts = Task.Run(() =>
        {
            int producer = Environment.CurrentManagedThreadId;
            int normal = 0, contextIdle = 0, other = 0;
            void Posted(object? sender, DispatcherHookEventArgs e)
            {
                if (Environment.CurrentManagedThreadId != producer) return;
                switch (e.Operation.Priority)
                {
                    case DispatcherPriority.Normal: normal++; break;
                    case DispatcherPriority.ContextIdle: contextIdle++; break;
                    default: other++; break;
                }
            }

            hooks.OperationPosted += Posted;
            try { Publish(); }
            finally { hooks.OperationPosted -= Posted; }
            return new { Normal = normal, ContextIdle = contextIdle, Other = other };
        }).GetAwaiter().GetResult();
        // LayoutUpdated is dispatcher-wide. Observe only this untimed drain,
        // without forcing layout or changing the priority of either transfer.
        int layoutUpdates = 0;
        void CountLayout(object? sender, EventArgs e) => layoutUpdates++;
        grid.LayoutUpdated += CountLayout;
        try { grid.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle); }
        finally { grid.LayoutUpdated -= CountLayout; }
        VerifyBurst();
#if CHECKOUT_VERIFY_GRID36
        if (grid is GridStressLiveColumns)
            await MeasureColumnInputAsync(grid.Dispatcher, PrepareBurst, Publish, VerifyBurst);
#endif
        if (first != 0) MoveTo(0);
        CheckWorkerOrder(grid, visible);
        Console.WriteLine("GRID-WORKER " + JsonSerializer.Serialize(new
        {
            Grid = GridName(grid), Mode = mode == "1" ? "backlog" : mode, Warmup = warmup,
            Changes = ticks * HotRows * 2, ProducerPosts = posts, LayoutUpdates = layoutUpdates,
            Setters = setters.Summary(worker: true), Pump = pump.Summary(), Updates = total.Summary()
        }));

        void MoveTo(int offset)
        {
            first = offset;
            scroll.SetVerticalOffset(first);
            grid.UpdateLayout();
            grid.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            for (int j = 0; j < HotRows; j++) visible[j] = rows[first + j];
        }

        void VerifyBurst()
        {
            for (int j = 0; j < HotRows; j++)
            {
                // A stale editor can overwrite the model and still match the cell.
                int final = (ticks - 1) * HotRows + j;
                var item = visible[j];
                Require(item.Equipment == equipment[final] && item.Borrower == names[final],
                    "A worker update was lost or overwritten.");
                CheckLiveRow(grid, Realized(grid, first + j), item);
            }
        }

        void PrepareBurst(int batch)
        {
            // Alternate disjoint viewports. Only the first burst on each new
            // registration is timed, excluding scrolling and initial binding.
            if (recycle)
            {
                int next = first == 0 ? 4 * HotRows : 0;
                for (int j = 0; j < HotRows; j++)
                    Require(grid.ItemContainerGenerator.ContainerFromIndex(next + j) is null,
                        "The incoming row was still realized before scrolling.");
                MoveTo(next);
            }
            for (int i = 0; i < names.Length; i++)
            {
                equipment[i] = $"Tool {i} tick {batch}";
                names[i] = $"Borrower {i} tick {batch}";
            }
        }

        void Publish()
        {
            for (int i = 0; i < names.Length; i++)
            {
                visible[i % HotRows].Equipment = equipment[i];
                visible[i % HotRows].Borrower = names[i];
            }
        }
    }

    private static void CheckWorkerOrder(DataGrid grid, CheckoutDraft[] visible)
    {
        if (grid.Columns[1] is DataGridTextColumn) return;
        var dispatcher = grid.Dispatcher;
        var cells = Enumerable.Range(0, 2).Select(i =>
        {
            var row = Realized(grid, i);
            return (Label: TemplateChild<TextBlock>(grid.Columns[1], row), Editor: TemplateChild<TextBox>(grid.Columns[2], row));
        }).ToArray();
        (string Borrower, string Equipment)[] Read() => cells.Select(c => (c.Label.Text, c.Editor.Text)).ToArray();
        var rename = cells[0].Editor;
        void Edit(CheckoutDraft item, string text)
        {
            rename.SelectAll();
            rename.SelectedText = text;
            Require(item.Equipment == text && rename.CanUndo, "A rename must update the current row and support undo.");
        }

        Edit(visible[0], "Before worker refresh");
        var before = Read();
        var display = (TextBlock)grid.Columns[0].GetCellContent(Realized(grid, 0));
        string beforeDisplay = display.Text;
        var (between, after, atInput) = Task.Run(() =>
        {
            visible[0].Borrower = "First borrower";
            visible[0].Equipment = "First tool";
            var first = dispatcher.InvokeAsync(Read, DispatcherPriority.Normal);
            visible[1].Borrower = "Second borrower";
            visible[1].Equipment = "Second tool";
            var second = dispatcher.InvokeAsync(Read, DispatcherPriority.Normal);
            var input = dispatcher.InvokeAsync(() => (Cells: Read(), Display: display.Text), DispatcherPriority.Input);
            return (first, second, input);
        }).GetAwaiter().GetResult();
        dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

        // WPF transfers at ContextIdle. Ordered direct transfers (including batched
        // labels) keep each row's place between the two Normal callbacks.
        for (int i = 0; i < cells.Length; i++)
        {
            var (label, editor) = cells[i];
            var expected = (
                BindingOperations.IsDataBound(label, TextBlock.TextProperty) ? before[i].Borrower : visible[i].Borrower,
                BindingOperations.IsDataBound(editor, TextBox.TextProperty) ? before[i].Equipment : visible[i].Equipment);
#if TYPEDXAML_WPF_SHARED_DISPATCHER_QUEUE
            // The dispatcher was blocked throughout publication. Both rows share
            // the first drain, so the first callback must see both direct updates.
            var expectedBetween = expected;
#else
            var expectedBetween = i == 0 ? expected : before[i];
#endif
            Require(between.Result[i] == expectedBetween && after.Result[i] == expected
                && atInput.Result.Cells[i] == expected,
                $"{GridName(grid)} delivered worker changes out of order at row {i}.");
            CheckLiveRow(grid, Realized(grid, i), visible[i]);
        }
        Require(atInput.Result.Display == beforeDisplay, "The native column should still be pending at Input.");
        Require(!rename.CanUndo && !rename.CanRedo, "A worker refresh must clear the previous edit history.");

        // Reuse this exact template editor without depending on the grid's recycling order.
        Edit(visible[0], "First rename");
        var original = visible[1].Equipment;
        rename.DataContext = visible[1];
        HeadlessWindow.Pump();
        Require(!rename.Undo() && !rename.Redo() && rename.Text == original && visible[1].Equipment == original,
            "A reused editor must not undo into another row.");
        Edit(visible[1], "Second rename");
        Require(rename.Undo() && rename.Text == original && visible[1].Equipment == original &&
            rename.Redo() && rename.Text == "Second rename" && visible[1].Equipment == "Second rename" &&
            visible[0].Equipment == "First rename", "Undo and redo must update only the current row.");
        rename.ClearValue(TextBox.DataContextProperty);
        HeadlessWindow.Pump();
        CheckLiveRow(grid, Realized(grid, 0), visible[0]);
        CheckLiveRow(grid, Realized(grid, 1), visible[1]);
    }

    private static TextBox BorrowerEditor(DataGridColumn column, DataGridRow row) =>
        column is DataGridTextColumn ? (TextBox)column.GetCellContent(row) : TemplateChild<TextBox>(column, row);

    private static void CheckLiveRow(DataGrid grid, DataGridRow row, CheckoutDraft item)
    {
#if CHECKOUT_VERIFY_GRID36
        if (grid is GridStressLiveColumns columns)
        {
            CheckDirectCells(columns, row, item);
            return;
        }
#endif
        if (grid.Columns[1] is DataGridTextColumn)
        {
            for (int i = 0; i < 3; i++)
            {
                var text = (TextBlock)grid.Columns[i].GetCellContent(row);
                Require(row.Item == item && text.Text == (i == 1 ? item.Borrower : item.Equipment),
                    $"Stale display in row {row.GetIndex()}, column {i}.");
                CheckRoute(grid, text, TextBlock.TextProperty, item,
                    i == 1 ? nameof(item.Borrower) : nameof(item.Equipment), template: false);
            }
            return;
        }
        CheckRow(grid, row, item);
    }

    // Race worker notifications with reassignment of the same visual containers.
    // The worker only touches captured models. The UI dispatcher owns the collection.
    private static async Task RaceRecyclingAsync(DataGrid grid, ObservableCollection<CheckoutDraft> rows)
    {
        var scroll = BindingSmoke.FindChild<DataGridRowsPresenter>(grid)!;
        int far = rows.Count / 2;
        Show(0);
        for (int round = 0; round < 12; round++)
        {
            int from = round % 2 == 0 ? 0 : far;
            int to = far - from;
            var outgoing = rows.Skip(from).Take(HotRows).ToArray();
            var incoming = rows.Skip(to).Take(HotRows).Select(row => (row.Equipment, row.Borrower)).ToArray();
            var wave = round;
            var feed = Task.Run(() =>
            {
                for (int tick = 0; tick < 8; tick++)
                for (int j = 0; j < outgoing.Length; j++)
                {
                    outgoing[j].Equipment = $"Worker {wave}-{tick}-{j}";
                    outgoing[j].Borrower = $"Live {wave}-{tick}-{j}";
                }
            });
            Show(to);
            await feed;
            HeadlessWindow.Pump();
            for (int j = 0; j < HotRows; j++)
            {
                Require((rows[to + j].Equipment, rows[to + j].Borrower) == incoming[j],
                    $"Delayed worker notification wrote to recycled row {to + j}.");
                Require(outgoing[j].Equipment == $"Worker {wave}-7-{j}" && outgoing[j].Borrower == $"Live {wave}-7-{j}",
                    $"Lost a worker update to row {from + j}.");
                CheckLiveRow(grid, Realized(grid, to + j), rows[to + j]);
            }
        }

        void Show(int index)
        {
            scroll.SetVerticalOffset(index);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
        }
    }

    private static object Replay(DataGrid grid, ObservableCollection<CheckoutDraft> rows, int steps, int seed)
    {
        var presenter = BindingSmoke.FindChild<DataGridRowsPresenter>(grid)
            ?? throw new InvalidOperationException("Missing grid rows presenter.");
        var scroll = (IScrollInfo)presenter;
        Require(scroll.ExtentHeight == rows.Count && scroll.ViewportHeight >= HotRows,
            "Grid needs item scrolling with at least 16 visible rows.");
        var nearby = new Samples();
        var jump = new Samples();
        var update = new Samples();
        var updatePump = new Samples();
        // Opt in because forcing layout changes the order of dispatcher work.
        var measureLayout = Environment.GetEnvironmentVariable("CHECKOUT_GRID_LAYOUT") == "1";
        var layout = new Samples();
        var afterLayout = new Samples();
        var setters = new Samples();
        var edit = new Samples();
        var begin = new Samples();
        var open = new Samples();
        var beginPump = new Samples();
        var input = new Samples();
        var commit = new Samples();
        var rowCommit = new Samples();
        var settle = new Samples();
        var random = new Random(seed);
        var seen = new System.Runtime.CompilerServices.ConditionalWeakTable<DataGridRow, CheckoutDraft>();
        int peak = 0, reused = 0, offset = 0;
        var tools = new string[HotRows * 2];
        var names = new string[HotRows * 2];
        int last = rows.Count - (int)Math.Ceiling(scroll.ViewportHeight) - 2;
        var column = grid.Columns[1];
        long measuredStart = 0;
        for (int i = -Warmup; i < steps; i++)
        {
            // Count the whole replay as well as each phase. Cleanup can run in a later dispatcher turn.
            if (i == 0) measuredStart = GC.GetAllocatedBytesForCurrentThread();
            // Three wheel-like movements for every thumb drag, including visits back to earlier data.
            bool far = i % 4 == 0;
            offset = far ? (i % 32 == 0 ? 0 : random.Next(last - 10)) : offset + 3;
            var start = Sample.Start();
            scroll.SetVerticalOffset(offset);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            if (i >= 0) (far ? jump : nearby).Add(start);
            int realized = VisualTreeHelper.GetChildrenCount(presenter);
            if (i >= 0) peak = Math.Max(peak, realized);
            Require(realized >= HotRows && realized <= scroll.ViewportHeight * 2 + 4,
                $"Virtualization failed at offset {offset}: {realized} realized.");
            var first = Realized(grid, offset);
            Require(first.Item == rows[offset] && Math.Abs(scroll.VerticalOffset - offset) < 1,
                $"Wrong viewport after scrolling to {offset}.");
            CheckLiveRow(grid, first, rows[offset]);
            if (i >= 0 && seen.TryGetValue(first, out var old) && old != rows[offset]) reused++;
            seen.AddOrUpdate(first, rows[offset]);

            // Replay a batch on the UI dispatcher. Prepare values before starting the clock.
            for (int j = 0; j < tools.Length; j++)
            {
                tools[j] = $"Tool {j} tick {i}";
                names[j] = $"Borrower {j} tick {i}";
            }
            int cold = (offset + rows.Count / 2) % (rows.Count - HotRows);
            start = Sample.Start();
            for (int j = 0; j < HotRows; j++)
            {
                rows[offset + j].Equipment = tools[j];
                rows[offset + j].Borrower = names[j];
                rows[cold + j].Equipment = tools[HotRows + j];
                rows[cold + j].Borrower = names[HotRows + j];
            }
            var written = Sample.Start();
            var laidOut = written;
            if (measureLayout)
            {
                grid.UpdateLayout();
                laidOut = Sample.Start();
            }
            HeadlessWindow.Pump();
            if (i >= 0)
            {
                var done = Sample.Start();
                update.Add(start, done);
                updatePump.Add(written, done);
                setters.Add(start, written);
                if (measureLayout)
                {
                    layout.Add(written, laidOut);
                    afterLayout.Add(laidOut, done);
                }
            }
            if (Math.Abs(scroll.VerticalOffset - offset) >= 1)
                throw new InvalidOperationException(
                    $"Step {i} moved from row {offset} to {scroll.VerticalOffset} during updates. Current item index {grid.Items.IndexOf(grid.CurrentItem)}.");
            for (int j = 0; j < HotRows; j++)
                CheckLiveRow(grid, Realized(grid, offset + j), rows[offset + j]);

            if ((i & 3) != 3) continue;
            var current = rows[offset];
            var value = $"Edit {i}";
            grid.CurrentCell = new DataGridCellInfo(current, column);
            HeadlessWindow.Pump();
            start = Sample.Start();
            Require(grid.BeginEdit(), "Cannot edit during replay.");
            var opened = Sample.Start();
            HeadlessWindow.Pump();
            var ready = Sample.Start();
            var editor = BorrowerEditor(column, first);
            AppSmoke.SetText(editor, value);
            var changed = Sample.Start();
            bool committed = grid.CommitEdit(DataGridEditingUnit.Row, true);
            var returned = Sample.Start();
            HeadlessWindow.Pump();
            // The new display presenter can still be unmeasured after the idle callback.
            // Include its layout in the commit time before checking the restored cell.
            grid.UpdateLayout();
            if (i >= 0)
            {
                var done = Sample.Start();
                edit.Add(start, done);
                begin.Add(start, ready);
                open.Add(start, opened);
                beginPump.Add(opened, ready);
                input.Add(ready, changed);
                commit.Add(changed, done);
                rowCommit.Add(changed, returned);
                settle.Add(returned, done);
            }
            Require(committed && current.Borrower == value, $"Lost edit at {offset}.");
            CheckLiveRow(grid, first, current);
        }
        long bytesPerStep = (GC.GetAllocatedBytesForCurrentThread() - measuredStart) / steps;
        Require(reused > 0, "No live rows were recycled.");
        if (measureLayout)
            Console.WriteLine("GRID-LAYOUT " + JsonSerializer.Serialize(new
            {
                Grid = GridName(grid), Layout = layout.Summary(), AfterLayout = afterLayout.Summary()
            }));
        return new
        {
            Grid = GridName(grid), Rows = rows.Count, Steps = steps, Seed = seed, PeakRealized = peak,
            UiBytesPerStep = bytesPerStep,
            WeakEventMemory = AppContext.TryGetSwitch("Switch.MS.Internal.EnableWeakEventMemoryImprovements", out var memory) && memory,
            CleanupScheduling = AppContext.TryGetSwitch("Switch.MS.Internal.EnableCleanupSchedulingImprovements", out var scheduling) && scheduling,
            Reused = reused, Nearby = nearby.Summary(), Jump = jump.Summary(),
            Setters = setters.Summary(), UpdatePump = updatePump.Summary(), Updates = update.Summary(), Edits = edit.Summary(),
            BeginEdit = begin.Summary(), BeginCall = open.Summary(), BeginPump = beginPump.Summary(),
            Input = input.Summary(), Commit = commit.Summary(),
            CommitCall = rowCommit.Summary(), CommitPump = settle.Summary()
        };
    }

    private readonly record struct Sample(long Timestamp, long Bytes)
    {
        internal static Sample Start() => new(Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread());
    }

    private sealed class Samples
    {
        private readonly List<double> milliseconds = new();
        private long bytes;

        internal void Add(Sample start) => Add(start, Sample.Start());

        internal void Add(Sample start, Sample end)
        {
            double elapsed = Stopwatch.GetElapsedTime(start.Timestamp, end.Timestamp).TotalMilliseconds;
            bytes += end.Bytes - start.Bytes;
            milliseconds.Add(elapsed);
        }

        internal object Summary(bool worker = false)
        {
            milliseconds.Sort();
            int n = milliseconds.Count;
            double median = (milliseconds[(n - 1) / 2] + milliseconds[n / 2]) / 2;
            double p95 = milliseconds[(int)Math.Ceiling(n * 0.95) - 1];
            return worker
                ? new { Count = n, MedianMs = median, P95Ms = p95, WorkerBytesPerBatch = bytes / n }
                : new { Count = n, MedianMs = median, P95Ms = p95, UiBytesPerBatch = bytes / n };
        }
    }
}
