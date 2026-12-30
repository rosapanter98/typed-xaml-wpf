#if SUMMARIES
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace WpfBindingBenchmark;

public partial class SummaryGrid : DataGrid
{
    public SummaryGrid() => InitializeComponent();
}

internal static partial class Program
{
    private static int MeasureSummaries(int repetitions, string path)
    {
        const int warmup = 30, batches = 120;
        var focus = Keyboard.FocusedElement;
        var rows = Enumerable.Range(0, RowCount).Select(_ => new SummaryRow()).ToArray();
        var grid = new SummaryGrid { DataContext = new { Rows = rows } };
        FlushLayout(grid);
        var headers = VisualDescendants(grid).OfType<DataGridColumnHeader>()
            .Where(header => header.Column != null).OrderBy(header => header.Column.DisplayIndex).ToArray();
        var totals = headers.Select(header => VisualDescendants(header).OfType<TextBlock>()
            .Single(text => decimal.TryParse(text.Text, CultureInfo.InvariantCulture, out _))).ToArray();
        decimal[] expected = [RowCount, 2.5m * RowCount, 3 * RowCount, 4.5m * RowCount,
            5 * RowCount, 6 * RowCount, 7 * RowCount, 8.5m * RowCount];
        if (totals.Length != expected.Length || grid.Columns.Any(column => column.IsReadOnly))
            throw new InvalidOperationException("Expected eight editable columns with visible totals.");
        Check();
        var measurements = new List<object>();
        for (int round = 0; round <= repetitions; round++)
        foreach (var width in round % 2 == 0 ? new[] { 1, 64 } : new[] { 64, 1 })
        {
            var steps = round == 0 ? warmup : batches;
            SummaryRow.QuantityReads = SummaryRow.UnrelatedReads = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int step = 0; step < steps; step++)
            {
                // Stay away from visible editors. Spread distinct changes across
                // the remaining rows and flush the dispatcher once per batch.
                const int skip = 64;
                int span = RowCount - skip;
                for (int i = 0; i < width; i++)
                    rows[skip + (step * 4117 + i * span / width) % span].Increment();
                grid.Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            }
            var elapsed = Stopwatch.GetElapsedTime(start);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            expected[0] += steps * width;
            Check();
            if (round > 0)
                measurements.Add(new
                {
                    Repetition = round, RowsChanged = width, QuantityTotal = expected[0],
                    Microseconds = elapsed.TotalMicroseconds / steps, AllocatedBytes = (double)allocated / steps,
                    QuantityReads = (double)SummaryRow.QuantityReads / steps,
                    UnrelatedReads = (double)SummaryRow.UnrelatedReads / steps
                });
        }
        if (Keyboard.FocusedElement != focus || PresentationSource.FromVisual(grid) is not null)
            throw new InvalidOperationException("The summary probe must stay detached.");
        using var output = File.Open(path, FileMode.CreateNew);
        JsonSerializer.Serialize(output, new
        {
            Runtime = RuntimeInformation.FrameworkDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            RowCount, SummaryColumns = totals.Length, BatchesPerMeasurement = batches,
            WarmupBatches = warmup, Measurements = measurements
        });
        return 0;

        void Check()
        {
            for (int i = 0; i < totals.Length; i++)
                if (decimal.Parse(totals[i].Text, CultureInfo.InvariantCulture) != expected[i])
                    throw new InvalidOperationException($"Expected {headers[i].Content} total {expected[i]}, saw {totals[i].Text}.");
        }
    }
}

public sealed class SummaryRow : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs Changed = new(nameof(Quantity));
    internal static long QuantityReads, UnrelatedReads;
    private int quantity = 1, packed = 3, onHand = 5, reserved = 6, returns = 7;
    private decimal cost = 2.5m, weight = 4.5m, tax = 8.5m;
    public event PropertyChangedEventHandler? PropertyChanged;
    public int Quantity
    {
        get { QuantityReads++; return quantity; }
        set { quantity = value; PropertyChanged?.Invoke(this, Changed); }
    }
    internal void Increment() => Quantity = quantity + 1;
    public decimal Cost { get => Read(cost); set => Set(ref cost, value); }
    public int Packed { get => Read(packed); set => Set(ref packed, value); }
    public decimal Weight { get => Read(weight); set => Set(ref weight, value); }
    public int OnHand { get => Read(onHand); set => Set(ref onHand, value); }
    public int Reserved { get => Read(reserved); set => Set(ref reserved, value); }
    public int Returns { get => Read(returns); set => Set(ref returns, value); }
    public decimal Tax { get => Read(tax); set => Set(ref tax, value); }

    private static T Read<T>(T value) { UnrelatedReads++; return value; }
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }
}
#endif
