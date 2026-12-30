using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace WpfBindingBenchmark;

internal static partial class Program
{
    private static int RowCount = 10_000;
    private const int ScrollSteps = 100;
    private const int WarmupPairs = 3;
    private static readonly Size Viewport = new(760, 480);

    [STAThread]
    private static int Main(string[] args)
    {
#if DIRECT_TEMPLATES
        if (args is [_, _, _, "direct-templates"])
            return MeasureDirectTemplates(args);
#endif
        if (args is ["--direct-probe", ..])
            return DirectBindingProbe.Run(args.Contains("--direct"), args.Contains("--typed-first"), args.Contains("--mounted-updates"));

        if (args.Length is < 2 or > 4 || !int.TryParse(args[0], out var repetitions) || repetitions < 1)
            throw new ArgumentException("Pass a positive repetition count and a new result JSON path.");

#if CONDITIONAL_EXPRESSIONS
        if (args is [_, _, "conditional-expressions" or "stock-expressions"])
            return ConditionalExpressionProbe.Run(repetitions, args[1], args[2] == "stock-expressions");
#endif
        if (args.Length >= 3 && (!int.TryParse(args[2], out RowCount) || RowCount < 1000))
            throw new ArgumentException("The benchmark requires at least 1,000 rows.");
#if SUMMARIES
        if (args is [_, _, _, "summaries"])
            return MeasureSummaries(repetitions, args[1]);
#endif
        var initialFocus = Keyboard.FocusedElement;
        var stock = Initialize("Stock", new StockGrid());
        var typed = Initialize("Typed", new TypedGrid());
        AssertBindingRoutes(stock.Grid, typed.Grid);

        // Alternate the first grid throughout warm-up and the recorded repetitions.
        var measurements = new List<Measurement>();
        for (int repetition = 1 - WarmupPairs; repetition <= repetitions; repetition++)
        {
            var first = repetition % 2 == 0 ? typed : stock;
            var second = repetition % 2 == 0 ? stock : typed;
            var firstResult = Measure(first, repetition);
            var secondResult = Measure(second, repetition);
            if (repetition <= 0)
                continue;
            measurements.Add(firstResult);
            measurements.Add(secondResult);
        }

        var search = args.Length == 4 ? MeasureSearch(repetitions) : null;
        var thumbnails = args.Length == 4 ? MeasureThumbnails(RowCount, repetitions) : null;
        if (Application.Current is not null || !ReferenceEquals(initialFocus, Keyboard.FocusedElement) ||
            PresentationSource.FromVisual(stock.Grid) is not null || PresentationSource.FromVisual(typed.Grid) is not null)
            throw new InvalidOperationException("The benchmark must stay detached and leave keyboard focus alone.");

        using var output = new FileStream(args[1], FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(output, new
        {
            RowCount,
            ScrollSteps,
            WarmupPairs,
            Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            Architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            Search = search,
            Thumbnails = thumbnails,
            Measurements = measurements
        }, new JsonSerializerOptions { WriteIndented = true });
        return 0;
    }

    private static (string Mode, DataGrid Grid, IScrollInfo Scroll, Row[] Rows) Initialize(string mode, DataGrid grid)
    {
        var rows = Enumerable.Range(0, RowCount).Select(index => new Row(index)).ToArray();
        grid.DataContext = new GridModel(rows);
        FlushLayout(grid);
        if (!ReferenceEquals(grid.ItemsSource, rows) || grid.Items.Count != RowCount)
            throw new InvalidOperationException($"{mode}: the ItemsSource binding did not resolve.");
        var scroll = VisualDescendants(grid).OfType<DataGridRowsPresenter>().Single();
        if (scroll.ExtentHeight != RowCount || scroll.ViewportHeight <= 0)
            throw new InvalidOperationException($"{mode}: expected row-based scrolling, got extent {scroll.ExtentHeight} and viewport {scroll.ViewportHeight}.");
        return (mode, grid, scroll, rows);
    }

    private static void AssertBindingRoutes(DataGrid stock, DataGrid typed)
    {
        var stockPath = ((Binding)((DataGridTextColumn)stock.Columns[1]).Binding).Path;
        var typedPath = ((Binding)((DataGridTextColumn)typed.Columns[1]).Binding).Path;
        if (stockPath.Path != nameof(Row.Value) || stockPath.PathParameters.Count != 0 ||
            typedPath.PathParameters.Count != 1)
            throw new InvalidOperationException("Expected a stock WPF property path and a generated Typed XAML accessor.");
    }

    private static Measurement Measure((string Mode, DataGrid Grid, IScrollInfo Scroll, Row[] Rows) fixture, int repetition)
    {
        var (mode, grid, scroll, rows) = fixture;
        ScrollTo(grid, scroll, rows[0]);

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var clock = Stopwatch.StartNew();
        for (int step = 1; step <= ScrollSteps; step++)
            ScrollTo(grid, scroll, rows[step * (RowCount - 1) / ScrollSteps]);
        clock.Stop();
        var scrollMilliseconds = clock.Elapsed.TotalMilliseconds;

        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        int realizedRows = VisualDescendants(grid).OfType<DataGridRow>().Count();
        if (realizedRows <= 0 || realizedRows >= RowCount / 10)
            throw new InvalidOperationException($"{mode}: expected row virtualization, saw {realizedRows} realized rows.");

        clock.Restart();
        foreach (var row in rows)
            row.Value++;
        FlushLayout(grid);
        clock.Stop();

        var last = rows[^1];
        AssertVisibleValue(grid, last);
        return new Measurement(mode, repetition, scrollMilliseconds, clock.Elapsed.TotalMilliseconds, realizedRows, allocated);
    }

    private static void ScrollTo(DataGrid grid, IScrollInfo scroll, Row target)
    {
        // Drive the actual virtualizing panel without a presentation source or input.
        scroll.SetVerticalOffset(Math.Min(target.Id, scroll.ExtentHeight - scroll.ViewportHeight));
        FlushLayout(grid);
        AssertVisibleValue(grid, target);
    }

    private static void FlushLayout(DataGrid grid)
    {
        grid.Measure(Viewport);
        grid.Arrange(new Rect(Viewport));
        grid.UpdateLayout();
        grid.Dispatcher.Invoke(static () => { }, DispatcherPriority.Background);
        grid.UpdateLayout();
    }

    private static void AssertVisibleValue(DataGrid grid, Row target)
    {
        var cell = grid.Columns[1].GetCellContent(target) as TextBlock;
        if (cell?.Text != target.Value.ToString(CultureInfo.CurrentCulture))
            throw new InvalidOperationException($"{grid.GetType().Name}: row {target.Id} displayed '{cell?.Text ?? "no cell"}' instead of {target.Value}.");
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject item)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(item); index++)
        {
            var child = VisualTreeHelper.GetChild(item, index);
            yield return child;
            foreach (var descendant in VisualDescendants(child))
                yield return descendant;
        }
    }

    private sealed record Measurement(string Mode, int Repetition, double ScrollMilliseconds, double UpdateMilliseconds, int RealizedRows, long ScrollAllocatedBytes);
}

public sealed record GridModel(Row[] Rows);

public sealed partial class Row(int id) : INotifyPropertyChanged
{
    private int value = id;

    public int Id { get; } = id;
    public int Value
    {
        get => value;
        set
        {
            if (this.value == value)
                return;
            this.value = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class StockGrid : DataGrid
{
    public StockGrid() => InitializeComponent();
}

public partial class TypedGrid : DataGrid
{
    public TypedGrid() => InitializeComponent();
}
