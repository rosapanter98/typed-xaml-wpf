using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;

namespace EquipmentCheckout.Verification;

public partial class GridStressLiveColumns : DataGrid
{
    public GridStressLiveColumns() => InitializeComponent();
}

internal static partial class GridStress
{
    private static async Task MeasureLiveColumnsAsync(int count, int steps, int seed)
    {
        Require(CheckoutProbeDesktop.IsPrivate(), "A visible benchmark requires the private Checkout desktop.");
        var worker = Environment.GetEnvironmentVariable("CHECKOUT_GRID_WORKER");
        if (string.IsNullOrEmpty(worker)) worker = "1";
        Require(worker is "1" or "live", "Use CHECKOUT_GRID_WORKER=1 (backlog) or live with live-columns.");
        var rows = new ObservableCollection<CheckoutDraft>(Enumerable.Range(0, count).Select(ColumnRow));
        var grid = new GridStressLiveColumns { ItemsSource = rows };
        var window = new Window
        {
            Content = grid,
            Width = 960,
            Height = 760,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        try
        {
            window.Show();
            HeadlessWindow.Pump();
            var handle = new WindowInteropHelper(window).Handle;
            Require(!window.IsActive && window.IsVisible && grid.IsLoaded && grid.IsVisible &&
                handle != IntPtr.Zero && ReferenceEquals(PresentationSource.FromVisual(grid), HwndSource.FromHwnd(handle)),
                "The direct grid must be visible and loaded in a nonactivating private window.");
            Require(!grid.CanUserAddRows && grid.Columns.Count == 4, "Unexpected column or placeholder setup.");
            var header = HeadlessWindow.Descendants<DataGridColumnHeader>(grid).Single(h => h.Column == grid.Columns[3]);
            int total = rows.Sum(row => row.Quantity);
            CheckColumnTotal(header, total);
            CheckDirectCells(grid, Realized(grid, 0), rows[0]);

            var result = Replay(grid, rows, steps, seed);
            await MeasureWorkerAsync(grid, rows, worker);
            CheckColumnTotal(header, total);
            MeasureColumnTail(grid, rows, header, total, Math.Min(steps, 64));
            // Keep the recycling race outside the timed samples, but reject a run with stale cells.
            await RaceRecyclingAsync(grid, rows);
            CheckColumnTotal(header, rows.Sum(row => row.Quantity));
            Console.WriteLine("GRID " + JsonSerializer.Serialize(result));
        }
        finally
        {
            window.Close();
            HeadlessWindow.Pump();
        }
    }

    private static CheckoutDraft ColumnRow(int index)
    {
        var item = CreateRow(index);
        item.Quantity = 1 + index % 97;
        return item;
    }

    private static void CheckDirectCells(GridStressLiveColumns grid, DataGridRow row, CheckoutDraft item)
    {
        Require(ReferenceEquals(row.Item, item), "The direct grid recycled the wrong row.");
        Check(0, item.Equipment);
        Check(1, item.Borrower);
        Check(2, $"{item.Equipment} / {item.Borrower}");
        Check(3, $"{item.Quantity} units");
        void Check(int index, string expected)
        {
            if (grid.Columns[index].GetCellContent(row) is not TextBlock cell || !cell.IsLoaded || !cell.IsVisible ||
                cell.Text != expected || BindingOperations.IsDataBound(cell, TextBlock.TextProperty))
                throw new InvalidOperationException($"Expected direct text '{expected}' at row {row.GetIndex()}, column {index}. Build with TypedXamlDirectBindings=true.");
        }
    }

    private static void CheckColumnTotal(DataGridColumnHeader header, int total)
    {
        string expected = $"{total} units";
        Require(HeadlessWindow.Descendants<TextBlock>(header).Any(label =>
                label.IsVisible && label.Text == expected && AutomationProperties.GetName(label) == expected),
            $"Expected the displayed and accessible total to be {expected}.");
    }

    // Post an Input-priority marker between two worker bursts. Keep these extra operations
    // and their synchronization out of the transfer timings and dispatcher post counts.
    private static async Task MeasureColumnInputAsync(Dispatcher dispatcher, Action<int> prepare, Action publish, Action verify)
    {
        const int warmup = 4, count = 32;
        var delays = new double[count];
        for (int i = -warmup; i < count; i++)
        {
            prepare(1000 + i);
            var (start, marker) = await Task.Run(() =>
            {
                publish();
                long posted = Stopwatch.GetTimestamp();
                var operation = dispatcher.InvokeAsync(Stopwatch.GetTimestamp, DispatcherPriority.Input);
                publish();
                return (posted, operation);
            });
            var ran = await marker.Task;
            if (i >= 0) delays[i] = Stopwatch.GetElapsedTime(start, ran).TotalMilliseconds;
            dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            verify();
        }
        Array.Sort(delays);
        Console.WriteLine("GRID-INPUT " + JsonSerializer.Serialize(new
        {
            Grid = nameof(GridStressLiveColumns), Count = count, Warmup = warmup,
            MedianMs = (delays[count / 2 - 1] + delays[count / 2]) / 2,
            P95Ms = delays[(int)Math.Ceiling(count * 0.95) - 1]
        }));
    }

    private static void MeasureColumnTail(GridStressLiveColumns grid, ObservableCollection<CheckoutDraft> rows,
        DataGridColumnHeader header, int total, int batches)
    {
        const int warmup = 4;
        int initial = rows.Count;
        var single = new Samples();
        var burst = new Samples();
        var items = new CheckoutDraft[64];
        for (int i = -warmup; i < batches; i++)
        {
            // Alternate order so neither batch size always starts at the same block offset.
            bool smallFirst = (i & 1) == 0;
            Append(smallFirst ? 1 : 64, i >= 0);
            Append(smallFirst ? 64 : 1, i >= 0);
        }
        Require(rows.Count == initial + (warmup + batches) * 65 && rows.Sum(row => row.Quantity) == total,
            "Appended row count or accumulated quantity differs from the source.");
        grid.ScrollIntoView(rows[^1]);
        grid.UpdateLayout();
        HeadlessWindow.Pump();
        CheckDirectCells(grid, Realized(grid, rows.Count - 1), rows[^1]);
        Console.WriteLine("GRID-TAIL " + JsonSerializer.Serialize(new
        {
            Grid = nameof(GridStressLiveColumns), Rows = initial, FinalRows = rows.Count, Total = total, Warmup = warmup,
            Add1 = single.Summary(), Add64 = burst.Summary()
        }));

        void Append(int size, bool measure)
        {
            for (int j = 0; j < size; j++)
            {
                items[j] = ColumnRow(rows.Count + j);
                total += items[j].Quantity;
            }
            var start = Sample.Start();
            for (int j = 0; j < size; j++) rows.Add(items[j]);
            grid.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            grid.UpdateLayout();
            if (measure) (size == 1 ? single : burst).Add(start);
            Require(grid.Items.Count == rows.Count && ReferenceEquals(grid.Items[^1], rows[^1]),
                "An appended loan is missing from the grid.");
            CheckColumnTotal(header, total);
        }
    }
}
