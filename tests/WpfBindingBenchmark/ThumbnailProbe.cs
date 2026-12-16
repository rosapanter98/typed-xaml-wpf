using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace WpfBindingBenchmark;

internal static partial class Program
{
    // Both templates come from packaged BAML. Hidden, non-activating hosts let WPF
    // raise Loaded/Unloaded as it recycles rows between jumps.
    internal static object? MeasureThumbnails(int rowCount, int repetitions)
    {
#if !TYPED_SEARCH
        return null;
#else
        const int bursts = 4, jumps = 6;
        var focus = Keyboard.FocusedElement;
        var rows = Enumerable.Range(0, rowCount).Select(id => new Row(id)).ToArray();
        var templates = new QueryGrid().Resources;
        var eager = new ThumbnailColumn((DataTemplate)templates["Eager"], false);
        var deferred = new ThumbnailColumn((DataTemplate)templates["Deferred"], true);
        var initial = CreateGrid(eager);
        var delayed = CreateGrid(deferred);
        using var firstHost = Host(initial);
        using var secondHost = Host(delayed);
        var samples = new List<ThumbnailResult>();
        for (int i = 0; i <= repetitions; i++)
        {
            var first = i % 2 == 0 ? Run(initial, eager) : Run(delayed, deferred);
            var second = i % 2 == 0 ? Run(delayed, deferred) : Run(initial, eager);
            if (i == 0) continue;
            samples.Add(first);
            samples.Add(second);
        }

        if (!ReferenceEquals(focus, Keyboard.FocusedElement))
            throw new InvalidOperationException("The thumbnail benchmark must leave focus alone.");
        return new { RowCount = rowCount, Bursts = bursts, JumpsPerBurst = jumps, Eager = Summary(false), Deferred = Summary(true) };

        static HwndSource Host(DataGrid grid) => new(new HwndSourceParameters("Thumbnail benchmark")
        {
            Width = (int)Viewport.Width, Height = (int)Viewport.Height,
            WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080
        }) { RootVisual = grid };

        DataGrid CreateGrid(ThumbnailColumn column)
        {
            // Use the same virtualizing WPF template and scroll settings as the stock benchmark.
            var grid = new StockGrid { RowHeight = 36, CanUserAddRows = false };
            grid.Columns.RemoveAt(1);
            column.Width = 56;
            grid.Columns.Add(column);
            grid.DataContext = new GridModel(rows);
            FlushLayout(grid);
            return grid;
        }

        ThumbnailResult Run(DataGrid grid, ThumbnailColumn column)
        {
            var scroll = VisualDescendants(grid).OfType<DataGridRowsPresenter>().Single();
            if (scroll.ExtentHeight != rowCount || scroll.ViewportHeight <= 0)
                throw new InvalidOperationException("Expected virtualized row-based thumbnail scrolling.");
            scroll.SetVerticalOffset(0);
            FlushLayout(grid);
            ThumbnailColumn.Renders = 0;
            var seen = new Dictionary<DataGridRow, Row>();
            int recycled = 0, checks = 0;
            long startBytes = GC.GetAllocatedBytesForCurrentThread();
            var total = Stopwatch.StartNew();
            var active = new Stopwatch();
            for (int burst = 0; burst < bursts; burst++)
            {
                active.Start();
                for (int jump = 1; jump <= jumps; jump++)
                {
                    int index = (burst * jumps + jump) * (rowCount - 1) / (bursts * jumps);
                    scroll.SetVerticalOffset(Math.Min(index, scroll.ExtentHeight - scroll.ViewportHeight));
                    grid.Measure(Viewport);
                    grid.Arrange(new Rect(Viewport));
                    grid.UpdateLayout();
                    grid.Dispatcher.Invoke(static () => { }, DispatcherPriority.Loaded);
                    grid.UpdateLayout();
                    if (column.GetCellContent(rows[index]) is not Image)
                        throw new InvalidOperationException($"Thumbnail scroll missed row {index}.");
                    CheckRows(allowBlank: column.Deferred);
                }
                active.Stop();
                grid.Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
                grid.UpdateLayout();
                CheckRows(allowBlank: false);
            }
            total.Stop();
            long bytes = GC.GetAllocatedBytesForCurrentThread() - startBytes;
            if (recycled == 0 || ThumbnailColumn.Renders == 0 || seen.Count > 128)
                throw new InvalidOperationException($"Expected recycled thumbnail containers, got {recycled} reuses and {seen.Count} containers.");
            return new(column.Deferred, active.Elapsed.TotalMilliseconds, total.Elapsed.TotalMilliseconds,
                bytes, ThumbnailColumn.Renders, recycled, checks);

            void CheckRows(bool allowBlank)
            {
                foreach (var container in VisualDescendants(grid).OfType<DataGridRow>())
                {
                    if (container.Item is not Row row || column.GetCellContent(container) is not Image image) continue;
                    if (seen.TryGetValue(container, out var prior) && prior != row) recycled++;
                    seen[container] = row;
                    checks++;
                    if (allowBlank && image.Source == null) continue;
                    if (image.Source is not BitmapSource bitmap || ThumbnailColumn.ReadId(bitmap) != row.Id)
                        throw new InvalidOperationException($"Stale or missing thumbnail for row {row.Id}.");
                }
            }
        }

        object Summary(bool deferredMode)
        {
            var subset = samples.Where(s => s.Deferred == deferredMode).ToArray();
            double Median(Func<ThumbnailResult, double> select)
            {
                var sorted = subset.Select(select).OrderBy(n => n).ToArray();
                return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) * 0.5;
            }
            return new
            {
                Repetitions = repetitions,
                ScrollMedianMs = Median(s => s.ScrollMs),
                SettledMedianMs = Median(s => s.TotalMs),
                ManagedBytesMedian = Median(s => s.Bytes),
                RenderCountMedian = Median(s => s.Renders),
                RecycledRowsMedian = Median(s => s.Recycled),
                VerifiedSlotsMedian = Median(s => s.Checks)
            };
        }
#endif
    }

    private sealed record ThumbnailResult(bool Deferred, double ScrollMs, double TotalMs,
        long Bytes, int Renders, int Recycled, int Checks);

    internal sealed class ThumbnailColumn(DataTemplate template, bool deferred) : DataGridColumn
    {
        private const int Size = 128;
        private static readonly int[] pixels = Enumerable.Range(0, Size * Size).Select(i => i * 31337).ToArray();
        internal bool Deferred => deferred;
        internal static int Renders { get; set; }

        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem) =>
            (Image)template.LoadContent();

        protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) =>
            throw new NotSupportedException();

        // Scale an in-memory 128x128 image to 32x32 with WPF's bitmap pipeline.
        // The top-left block encodes the row ID so stale images cannot pass as fresh.
        internal static BitmapSource Render(Row row)
        {
            for (int y = 0; y < 32; y++) Array.Fill(pixels, row.Id, y * Size, 32);
            var source = BitmapSource.Create(Size, Size, 96, 96, PixelFormats.Bgr32, null, pixels, Size * 4);
            var scaled = new TransformedBitmap(source, new ScaleTransform(.25, .25));
            var bitmap = new CachedBitmap(scaled, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            bitmap.Freeze();
            Renders++;
            return bitmap;
        }

        internal static int ReadId(BitmapSource bitmap)
        {
            int[] pixel = new int[1];
            bitmap.CopyPixels(new Int32Rect(3, 3, 1, 1), pixel, 4, 0);
            return pixel[0] & 0xFFFFFF;
        }
    }
}

public sealed partial class Row
{
    public BitmapSource Thumbnail => Program.ThumbnailColumn.Render(this);
}
