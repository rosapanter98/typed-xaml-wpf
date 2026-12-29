using System.Diagnostics;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

// Private desktop, UI thread, no layout or clipboard. Both paths propose
// exactly the same destination cells, without measuring app-owned writes.
internal static class GridFillBenchmark
{
    internal static void Run()
    {
        var rows = Enumerable.Range(0, 250_000).Select(_ => new PasteRow()).ToArray();
        rows[0].Cost = 25.5789m;
        rows[0].Count = 17;
        const int warmup = 64;
        const int rounds = 32;
        var cases = new[] { Create(16), Create(1_000) };
        // Interleave both selection sizes and alternate fill/paste order so
        // tiered compilation and changes in machine load affect both cases.
        for (var round = -warmup; round < rounds; round++)
        {
            cases[(round >> 1) & 1].Sample(round);
            cases[1 - ((round >> 1) & 1)].Sample(round);
        }
        foreach (var probe in cases) probe.Report();

        (Action<int> Sample, Action Report) Create(int size)
        {
            var grid = new DataGrid
            {
                AutoGenerateColumns = false, CanUserAddRows = false, ItemsSource = rows,
                Columns =
                {
                    new DataGridTextColumn { Binding = new Binding(nameof(PasteRow.Cost)) { StringFormat = "N2" } },
                    new DataGridTextColumn { Binding = new Binding(nameof(PasteRow.Count)) }
                }
            };
            grid.CurrentCell = new DataGridCellInfo(rows[1], grid.Columns[0]);
            grid.UnselectAll();
            for (var i = 0; i < size; i++) grid.SelectedItems.Add(rows[i]);
            var text = string.Join('\n', Enumerable.Repeat("25.5789\t17", size - 1));
            var calls = 0;
            GridPaste.SetHandler(grid, cells =>
            {
                if (cells.Count != (size - 1) * 2 || cells[0] is not { Value: 25.5789m, RowIndex: 1 } ||
                    cells[^1].Value is not 17 || cells[^1].RowIndex != size - 1 || !ReferenceEquals(cells[^1].Item, rows[size - 1]))
                    throw new InvalidOperationException("The timed proposals differ.");
                calls++;
                return null;
            });
            var samples = new List<(double Milliseconds, long Bytes)>[] { [], [] };
            return (Sample, Report);

            void Sample(int round)
            {
                for (var position = 0; position < 2; position++)
                {
                    var index = (round + position) & 1;
                    var before = GC.GetAllocatedBytesForCurrentThread();
                    var start = Stopwatch.GetTimestamp();
                    var accepted = index == 0 ? GridPaste.TryFillDown(grid) : GridPaste.TryPaste(grid, text);
                    var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                    if (!accepted) throw new InvalidOperationException(GridPaste.GetError(grid)?.Description);
                    if (round >= 0) samples[index].Add((ms, bytes));
                }
            }

            void Report()
            {
                if (calls != (rounds + warmup) * 2 || grid.SelectedCells.Count != size * 2 || !ReferenceEquals(grid.CurrentItem, rows[1]))
                    throw new InvalidOperationException("Unexpected handler count or navigation.");
                for (var i = 0; i < samples.Length; i++)
                {
                    var ms = samples[i].Select(s => s.Milliseconds).Order().ToArray();
                    var bytes = samples[i].Select(s => s.Bytes).Order().ToArray();
                    var operation = i == 0 ? "fill" : "paste";
                    var mid = rounds / 2;
                    var p95 = (int)Math.Ceiling(rounds * .95) - 1;
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"{operation} view={rows.Length} block={size}x2 samples={ms.Length} medianMs={(ms[mid - 1] + ms[mid]) / 2:F4} p95Ms={ms[p95]:F4} bytes={(bytes[mid - 1] + bytes[mid]) / 2}"));
                }
            }
        }
    }
}
