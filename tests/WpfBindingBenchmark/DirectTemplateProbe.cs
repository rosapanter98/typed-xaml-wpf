#if DIRECT_TEMPLATES
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WpfBindingBenchmark;

internal static partial class Program
{
    // Each grid realizes one column. Don't let unrelated columns or a scan of 250k
    // inactive rows dominate the cost of changing the cells in the viewport.
    private enum Workload { Flat, Dotted, Style, Template, Multi, Amount, Status, Date, Card, TwoLabels, SameAmount, UniqueAmount, DrawAmount }
    private static bool? compiledCard;
    // The first recycling grid is still warming up after the common three
    // pairs. Add a full order/state cycle without changing the starting state.
    private const int TemplateWarmupPairs = WarmupPairs + 4;
    private const int UpdateSteps = 51;
    private sealed record Probe(string Mode, DataGrid Grid, IScrollInfo Scroll, ProbeRow[] Rows);
    private sealed record ProbeResult(string Workload, string Mode, int Repetition, bool First, int RealizedRows,
        double ScrollMilliseconds, long ScrollAllocatedBytes, double UpdateMilliseconds, long UpdateAllocatedBytes,
        long NotificationAllocatedBytes);

    private static int MeasureDirectTemplates(string[] args)
    {
        int pairs = int.Parse(args[0], CultureInfo.InvariantCulture);
        RowCount = int.Parse(args[2], CultureInfo.InvariantCulture);
        if (pairs < 2 || pairs % 2 != 0 || RowCount < 1000)
            throw new ArgumentException("Use an even number of pairs and at least 1,000 rows.");

        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        var focus = Keyboard.FocusedElement;
        var measurements = new List<ProbeResult>();
        foreach (var workload in Enum.GetValues<Workload>())
        {
            MeasurePairs(workload, pairs, measurements);
            if (Keyboard.FocusedElement != focus)
                throw new InvalidOperationException("The detached benchmark changed keyboard focus.");
        }

        using var output = File.Open(args[1], FileMode.CreateNew);
        JsonSerializer.Serialize(output, new
        {
            RowCount, ScrollSteps, UpdateSteps, WarmupPairs = TemplateWarmupPairs, CompiledCard = compiledCard,
            Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            Architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            Measurements = measurements
        }, new JsonSerializerOptions { WriteIndented = true });
        return 0;
    }

    private static void MeasurePairs(Workload workload, int pairs, List<ProbeResult> measurements)
    {
        var stock = CreateProbe("Stock", new StockCellsGrid(), workload);
        var direct = CreateProbe("Direct", new DirectCellsGrid(), workload);
        for (int round = 1 - TemplateWarmupPairs; round <= pairs; round++)
        {
            // An odd number of changes flips the initial state each round. Use
            // stock/direct/direct/stock to balance both starting states and order.
            var directFirst = (round & 3) is 2 or 3;
            var (first, second) = directFirst ? (direct, stock) : (stock, direct);
            var a = MeasureProbe(first, workload, round, true);
            var b = MeasureProbe(second, workload, round, false);
            if (a.RealizedRows != b.RealizedRows)
                throw new InvalidOperationException($"{workload}: realized row counts differ.");
            if (round > 0)
            {
                measurements.Add(a);
                measurements.Add(b);
            }
        }

        stock.Grid.DataContext = direct.Grid.DataContext = null;
        FlushLayout(stock.Grid);
        FlushLayout(direct.Grid);
    }

    private static Probe CreateProbe(string mode, DataGrid grid, Workload workload)
    {
        // The final cases reuse existing columns with different data or notifications.
        var columnKind = workload switch
        {
            Workload.TwoLabels => Workload.Dotted,
            Workload.SameAmount or Workload.UniqueAmount or Workload.DrawAmount => Workload.Amount,
            _ => workload
        };
        var column = grid.Columns[(int)columnKind];
        grid.Columns.Clear();
        grid.Columns.Add(column);
        var rows = Enumerable.Range(0, RowCount).Select(i => new ProbeRow(i, workload == Workload.TwoLabels)).ToArray();
        grid.DataContext = new ProbeModel(rows);
        FlushLayout(grid);
        var scroll = VisualDescendants(grid).OfType<DataGridRowsPresenter>().Single();
        if (!ReferenceEquals(grid.ItemsSource, rows) || grid.Items.Count != RowCount ||
            scroll.ExtentHeight != RowCount || scroll.ViewportHeight <= 0 ||
            PresentationSource.FromVisual(grid) is not null)
            throw new InvalidOperationException($"{mode}/{workload}: expected a detached, row-virtualized grid.");
        var probe = new Probe(mode, grid, scroll, rows);
        // Validate intermediate recycled cells on an untimed pass. Keep tree walks,
        // route checks and expected-value comparisons out of measured scrolling.
        var maxOffset = scroll.ExtentHeight - scroll.ViewportHeight;
        for (int step = 1; step <= ScrollSteps; step++)
        {
            int offset = (int)Math.Floor(maxOffset * step / ScrollSteps);
            scroll.SetVerticalOffset(offset);
            FlushLayout(grid);
            var viewport = AssertProbe(probe, workload, rows[offset]);
            if (!viewport.Any(r => r.Active && r.Eligible) || !viewport.Any(r => !r.Active))
                throw new InvalidOperationException($"{mode}/{workload}: the sample lacks both trigger states.");
        }
        if (workload == Workload.TwoLabels)
        {
            // Updating every row together can hide a subscription to a different
            // customer with the same name. Check each identity before warm-up.
            foreach (var row in AssertProbe(probe, workload, rows[^1]))
            {
                row.Customer.ToggleName();
                FlushLayout(grid);
                AssertProbe(probe, workload, rows[^1]);
                row.Customer.ToggleName();
                FlushLayout(grid);
                AssertProbe(probe, workload, rows[^1]);
            }
        }
        return probe;
    }

    private static ProbeResult MeasureProbe(Probe probe, Workload workload, int round, bool first)
    {
        var (mode, grid, scroll, rows) = probe;
        scroll.SetVerticalOffset(0);
        FlushLayout(grid);
        AssertProbe(probe, workload, rows[0]);
        var maxOffset = scroll.ExtentHeight - scroll.ViewportHeight;
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        for (int step = 1; step <= ScrollSteps; step++)
        {
            scroll.SetVerticalOffset(Math.Floor(maxOffset * step / ScrollSteps));
            FlushLayout(grid);
        }
        var scrollTime = Stopwatch.GetElapsedTime(start);
        var scrollBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;

        var realized = AssertProbe(probe, workload, rows[^1]);
        var reads = workload == Workload.SameAmount ? realized.Select(row => row.AmountReads).ToArray() : null;
        // A detached layout can defer all glyph work. Time a real WPF rasterization
        // separately, with bitmap construction and pixel comparisons outside the clock.
        RenderTargetBitmap? bitmap = null;
        byte[]? initialPixels = null;
        if (workload == Workload.DrawAmount)
        {
            bitmap = new RenderTargetBitmap((int)Viewport.Width, (int)Viewport.Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(grid);
            initialPixels = PricePixels(bitmap);
        }
        long notificationBytes = 0;
        bytes = GC.GetAllocatedBytesForCurrentThread();
        start = Stopwatch.GetTimestamp();
        for (int step = 0; step < UpdateSteps; step++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            foreach (var row in realized)
            {
                switch (workload)
                {
                    case Workload.Flat:
                    case Workload.Card: row.ToggleLabel(); break;
                    case Workload.Dotted:
                    case Workload.TwoLabels: row.Customer.ToggleName(); break;
                    case Workload.Amount:
                    case Workload.DrawAmount: row.NotifyAmount(change: true); break;
                    case Workload.UniqueAmount: row.NextAmount(); break;
                    case Workload.Date: row.ToggleDate(); break;
                    case Workload.SameAmount: row.NotifyAmount(change: false); break;
                    case Workload.Status: row.ToggleStatus(); break;
                    default: row.ToggleActive(); break;
                }
            }
            // Subset of the full update batch. Deferred binding work and layout
            // still count in updateBytes and in the elapsed time below.
            notificationBytes += GC.GetAllocatedBytesForCurrentThread() - before;
            FlushLayout(grid);
            if (bitmap is not null)
            {
                bitmap.Clear();
                bitmap.Render(grid);
            }
        }
        var updateTime = Stopwatch.GetElapsedTime(start);
        var updateBytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        if (bitmap is not null && PricePixels(bitmap).AsSpan().SequenceEqual(initialPixels))
            throw new InvalidOperationException($"{mode}/{workload}: the visible prices did not repaint.");
        // Unchanged text alone cannot prove that the binding was still live.
        if (reads is not null)
            for (var i = 0; i < realized.Length; i++)
                if (realized[i].AmountReads - reads[i] < UpdateSteps)
                    throw new InvalidOperationException($"{mode}/{workload}: a repeated notification skipped the getter.");
        if (!AssertProbe(probe, workload, rows[^1]).SequenceEqual(realized))
            throw new InvalidOperationException($"{mode}/{workload}: the viewport changed during updates.");
        return new ProbeResult(workload.ToString(), mode, round, first, realized.Length,
            scrollTime.TotalMilliseconds, scrollBytes, updateTime.TotalMilliseconds, updateBytes, notificationBytes);
    }

    private static byte[] PricePixels(RenderTargetBitmap bitmap)
    {
        // The first few visible cells toggle .25/.50 an odd number of times.
        var region = new Int32Rect(0, 32, 220, 96);
        var pixels = new byte[region.Width * region.Height * 4];
        bitmap.CopyPixels(region, pixels, region.Width * 4, 0);
        return pixels;
    }

    private static ProbeRow[] AssertProbe(Probe probe, Workload workload, ProbeRow expected)
    {
        var grid = probe.Grid;
        var column = grid.Columns.Single();
        var rows = VisualDescendants(grid).OfType<DataGridRow>().Select(r => (ProbeRow)r.Item).ToArray();
        if (!rows.Contains(expected) || rows.Length >= RowCount / 10)
            throw new InvalidOperationException($"{probe.Mode}/{workload}: virtualization or scrolling failed.");
        foreach (var row in rows)
        {
            var content = column.GetCellContent(row);
            var stock = probe.Mode == "Stock";
            if (workload == Workload.Card)
            {
                var labels = VisualDescendants(content).OfType<TextBlock>().ToArray();
                if (labels.Length != 2 || labels[0].Text != row.Label ||
                    labels[1].Text != row.Id.ToString(CultureInfo.InvariantCulture))
                    throw new InvalidOperationException($"{probe.Mode}: a card shows a stale label or row ID.");
                if (!stock && compiledCard is null)
                    compiledCard = VisualDescendants(content).Any(v => v.GetType().Name.StartsWith("__WXSG_Template_", StringComparison.Ordinal));
                continue;
            }
            if (workload is not (Workload.Style or Workload.Template or Workload.Multi))
            {
                var value = workload switch
                {
                    Workload.Flat => row.Label,
                    Workload.Dotted or Workload.TwoLabels => row.Customer.Name,
                    Workload.Amount or Workload.SameAmount or Workload.UniqueAmount or Workload.DrawAmount =>
                        row.Amount.ToString("N2", grid.Language.GetSpecificCulture()),
                    Workload.Date => row.Stamp.ToString("yyyy-MM-dd", grid.Language.GetSpecificCulture()),
                    Workload.Status => row.Status.ToString(),
                    _ => throw new ArgumentOutOfRangeException(nameof(workload))
                };
#if EXPECT_RENDER_CELLS
                if (!stock)
                {
                    var peer = FrameworkElementAutomationPeer.CreatePeerForElement(content);
                    if (content is TextBlock || peer?.GetAutomationControlType() != AutomationControlType.Text || peer.GetName() != value)
                        throw new InvalidOperationException($"{workload}: expected a direct-render cell with the current accessible text.");
                    continue;
                }
#endif
                if (content is not TextBlock text || BindingOperations.IsDataBound(text, TextBlock.TextProperty) != stock ||
                    text.Text != value || text.VerticalAlignment != VerticalAlignment.Center)
                    throw new InvalidOperationException($"{probe.Mode}/{workload}: wrong cell route, alignment or value.");
            }
            else
            {
                var text = VisualDescendants(content).OfType<TextBlock>().Single();
                var triggers = workload == Workload.Style ? text.Style.Triggers :
                    ((DataGridTemplateColumn)column).CellTemplate.Triggers;
                var expectedType = workload == Workload.Multi ? typeof(MultiDataTrigger) : typeof(DataTrigger);
                var expectedRoute = stock
                    ? triggers.Count == 1 && triggers[0].GetType() == expectedType
                    : triggers.OfType<Trigger>().Count(t => t.Property.PropertyType == typeof(bool)) == 1 &&
                      triggers.Cast<TriggerBase>().All(t => t is Trigger);
                var matches = row.Active && (workload != Workload.Multi || row.Eligible);
                if (!expectedRoute || text.Opacity != (matches ? 0.5 : 1.0))
                    throw new InvalidOperationException($"{probe.Mode}/{workload}: wrong trigger route or opacity.");
            }
        }
        return rows;
    }
}

public sealed record ProbeModel(ProbeRow[] Rows);

// Small, prebuilt fixed-width strings. Periods 31 and 13 avoid aligning with
// the ~2,500 row jumps at the default size, without allocating on each change.
internal static class ProbeLabels
{
    private static readonly string[] Values = Enumerable.Range(0, 62).Select(i => $"Item {i:D2}").ToArray();
    internal static string Get(int index, bool changed) => Values[index % 31 + (changed ? 31 : 0)];
}

public enum ProbeStatus { Open, Held, Sent, Done }

public sealed class ProbeRow(int index, bool twoLabels) : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs LabelChanged = new(nameof(Label));
    private static readonly PropertyChangedEventArgs ActiveChanged = new(nameof(Active));
    private static readonly PropertyChangedEventArgs AmountChanged = new(nameof(Amount));
    private static readonly PropertyChangedEventArgs DateChanged = new(nameof(Stamp));
    private static readonly PropertyChangedEventArgs StatusChanged = new(nameof(Status));
    private bool changed;
    private int sequence;
    public int Id => index;
    public DateTime Stamp => new(2026, 1, 1 + index % 28 + (changed ? 1 : 0));
    public string Label => ProbeLabels.Get(index, changed);
    public ProbeStatus Status => (ProbeStatus)((index + (changed ? 1 : 0)) % 4);
    internal int AmountReads { get; private set; }
    public decimal Amount
    {
        get
        {
            AmountReads++;
            return index + sequence * 1_000_000L + (changed ? 0.25m : 0.50m);
        }
    }
    public ProbeCustomer Customer { get; } = new(index, twoLabels);
    public bool Active { get; private set; } = index % 13 < 6;
    public bool Eligible { get; } = index % 2 == 0;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void ToggleLabel()
    {
        changed = !changed;
        PropertyChanged?.Invoke(this, LabelChanged);
    }

    internal void ToggleActive()
    {
        Active = !Active;
        PropertyChanged?.Invoke(this, ActiveChanged);
    }

    internal void NotifyAmount(bool change)
    {
        if (change) changed = !changed;
        PropertyChanged?.Invoke(this, AmountChanged);
    }

    internal void NextAmount()
    {
        sequence++;
        PropertyChanged?.Invoke(this, AmountChanged);
    }

    internal void ToggleDate()
    {
        changed = !changed;
        PropertyChanged?.Invoke(this, DateChanged);
    }

    internal void ToggleStatus()
    {
        changed = !changed;
        PropertyChanged?.Invoke(this, StatusChanged);
    }
}

public sealed class ProbeCustomer(int index, bool twoLabels) : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs NameChanged = new(nameof(Name));
    private bool changed;
    public string Name => twoLabels
        ? ProbeLabels.Get((index + (changed ? 1 : 0)) % 2, false)
        : ProbeLabels.Get(index, changed);
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void ToggleName()
    {
        changed = !changed;
        PropertyChanged?.Invoke(this, NameChanged);
    }
}

public partial class StockCellsGrid : DataGrid
{
    public StockCellsGrid() => InitializeComponent();
}

public partial class DirectCellsGrid : DataGrid
{
    public DirectCellsGrid() => InitializeComponent();
}
#endif
