using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace EquipmentCheckout.Verification;

internal static partial class GridStress
{
    private const int HotRows = 16;
    private const int Warmup = 16;

    internal static async Task RunLiveAsync()
    {
        int count = Setting("CHECKOUT_GRID_ROWS", 250_000, 1_024, 1_000_000);
        int steps = Setting("CHECKOUT_GRID_STEPS", 256, 32, 4096);
        int seed = Setting("CHECKOUT_STRESS_SEED", 72931, 0, int.MaxValue);
        var variant = Environment.GetEnvironmentVariable("CHECKOUT_GRID_VARIANT") ?? "both";
        Require(variant is "stock" or "compiled" or "both", "Use stock, compiled or both for CHECKOUT_GRID_VARIANT.");
        if (variant != "compiled") await MeasureLiveAsync(new GridStressStock(), count, steps, seed);
        if (variant != "stock") await MeasureLiveAsync(new GridStressTyped(), count, steps, seed);

        static int Setting(string name, int fallback, int min, int max)
        {
            if (Environment.GetEnvironmentVariable(name) is not { } text) return fallback;
            return int.TryParse(text, out int value) && value >= min && value <= max
                ? value : throw new ArgumentException($"{name} must be between {min} and {max}.");
        }
    }

    private static async Task MeasureLiveAsync(DataGrid grid, int count, int steps, int seed)
    {
        Console.WriteLine($"{grid.GetType().Name} rows={count} steps={steps} seed={seed}");
        var rows = new ObservableCollection<CheckoutDraft>(Enumerable.Range(0, count).Select(CreateRow));
        grid.ItemsSource = rows;
        using var host = new HeadlessWindow(grid, 640, 800);
        // Keep sort, filter, validation, and forced collections out of the timing samples.
        var result = Replay(grid, rows, steps, seed);
        await RaceRecyclingAsync(grid, rows);
        ExerciseLiveEdits(grid, rows);
        await ExerciseLiveLifetimeAsync(grid, rows);
        Console.WriteLine("GRID " + JsonSerializer.Serialize(result));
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
                CheckRow(grid, Realized(grid, to + j), rows[to + j]);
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
        var setters = new Samples();
        var edit = new Samples();
        var random = new Random(seed);
        var seen = new System.Runtime.CompilerServices.ConditionalWeakTable<TextBox, CheckoutDraft>();
        int peak = 0, reused = 0, offset = 0;
        var tools = new string[HotRows * 2];
        var names = new string[HotRows * 2];
        int last = rows.Count - (int)Math.Ceiling(scroll.ViewportHeight) - 2;
        var column = grid.Columns[1];
        for (int i = -Warmup; i < steps; i++)
        {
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
            var box = CheckRow(grid, first, rows[offset]);
            if (i >= 0 && seen.TryGetValue(box, out var old) && old != rows[offset]) reused++;
            seen.AddOrUpdate(box, rows[offset]);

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
            HeadlessWindow.Pump();
            if (i >= 0)
            {
                update.Add(start);
                setters.Add(start, written);
            }
            for (int j = 0; j < HotRows; j++)
                CheckRow(grid, Realized(grid, offset + j), rows[offset + j]);

            if ((i & 3) != 3) continue;
            var current = rows[offset];
            var value = $"Edit {i}";
            grid.CurrentCell = new DataGridCellInfo(current, column);
            HeadlessWindow.Pump();
            start = Sample.Start();
            Require(grid.BeginEdit(), "Cannot edit during replay.");
            HeadlessWindow.Pump();
            var editor = TemplateChild<TextBox>(column, first);
            AppSmoke.SetText(editor, value);
            bool committed = grid.CommitEdit(DataGridEditingUnit.Row, true);
            HeadlessWindow.Pump();
            if (i >= 0) edit.Add(start);
            Require(committed && current.Borrower == value, $"Lost edit at {offset}.");
            CheckRow(grid, first, current);
        }
        Require(reused > 0, "No live editors were recycled.");
        return new
        {
            Grid = grid.GetType().Name, Rows = rows.Count, Steps = steps, Seed = seed, PeakRealized = peak,
            Reused = reused, Nearby = nearby.Summary(), Jump = jump.Summary(),
            Setters = setters.Summary(), Updates = update.Summary(), Edits = edit.Summary()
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

        internal object Summary()
        {
            milliseconds.Sort();
            int n = milliseconds.Count;
            return new { Count = n, MedianMs = (milliseconds[(n - 1) / 2] + milliseconds[n / 2]) / 2,
                P95Ms = milliseconds[(int)Math.Ceiling(n * 0.95) - 1], UiBytesPerBatch = bytes / n };
        }
    }
}
