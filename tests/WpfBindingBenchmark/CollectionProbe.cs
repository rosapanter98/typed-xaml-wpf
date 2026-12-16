using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Data;

namespace WpfBindingBenchmark;

public sealed record SearchRow(string Name, string Category);

public sealed class SearchModel(SearchRow[] rows) : INotifyPropertyChanged
{
    public SearchRow[] Rows { get; } = rows;
    public string Term { get; private set; } = "";
    public event PropertyChangedEventHandler? PropertyChanged;

    public void Search(string term)
    {
        Term = term;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Term)));
    }
}

#if TYPED_SEARCH
public partial class QueryGrid : DataGrid
{
    public QueryGrid() => InitializeComponent();
}
#endif

internal static partial class Program
{
    // Run the hand-written WPF equivalent on both sides when measuring pre-2.4 packages.
    private static object MeasureSearch(int repetitions)
    {
        var rows = Enumerable.Range(0, RowCount).Select(i =>
            new SearchRow("Device " + i, i % 10 == 0 ? "Camera" : "Tripod")).ToArray();
        var stock = Create(model: new SearchModel(rows), typed: false);
        var candidate = Create(model: new SearchModel(rows), typed: true);
        var samples = new List<object>();
        for (int i = 1 - WarmupPairs; i <= repetitions; i++)
        {
            if (i % 2 == 0) { Run(stock, i); Run(candidate, i); }
            else { Run(candidate, i); Run(stock, i); }
        }
        return samples;

        (DataGrid Grid, SearchModel Model, string Mode) Create(SearchModel model, bool typed)
        {
#if TYPED_SEARCH
            if (typed)
            {
                var generated = new QueryGrid { DataContext = model };
                FlushLayout(generated);
                return (generated, model, "Typed");
            }
#endif
            var source = new CollectionViewSource { Source = rows };
            var grid = new StockGrid { ItemsSource = source.View };
            grid.Columns.Clear();
            grid.Columns.Add(new DataGridTextColumn { Binding = new Binding("Name"), Width = 200 });
            model.PropertyChanged += (_, _) =>
            {
                var term = model.Term.Trim();
                source.View.Filter = item => item is SearchRow row &&
                    (term.Length == 0 || row.Name.IndexOf(term, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                     row.Category.IndexOf(term, StringComparison.CurrentCultureIgnoreCase) >= 0);
            };
            FlushLayout(grid);
            return (grid, model, typed ? "Manual" : "Stock");
        }

        void Run((DataGrid Grid, SearchModel Model, string Mode) test, int repetition)
        {
            var (grid, model, mode) = test;
            var start = GC.GetAllocatedBytesForCurrentThread();
            var timer = Stopwatch.StartNew();
            model.Search("CAMERA");
            FlushLayout(grid);
            if (grid.Items.Count != (RowCount + 9) / 10 || !ReferenceEquals(grid.Items[0], rows[0]))
                throw new InvalidOperationException($"{mode} search returned the wrong rows.");
            var filter = ((ICollectionView)grid.ItemsSource).Filter
                ?? throw new InvalidOperationException($"{mode} search did not install a filter.");
            model.Search("Device " + (RowCount - 1));
            FlushLayout(grid);
            if (grid.Items.Count != 1 || !ReferenceEquals(grid.Items[0], rows[^1]) ||
                grid.Columns[0].GetCellContent(rows[^1]) is not TextBlock cell || cell.Text != rows[^1].Name)
                throw new InvalidOperationException($"{mode} search returned stale content.");
            model.Search("");
            FlushLayout(grid);
            timer.Stop();
            if (grid.Items.Count != RowCount) throw new InvalidOperationException($"{mode} failed to clear search.");
            var allocated = GC.GetAllocatedBytesForCurrentThread() - start;

            // Replay the actual first predicate separately from the UI measurement.
            // This excludes view refresh, binding dispatch, layout and virtualization.
            int matches = 0;
            long scanStart = Stopwatch.GetTimestamp();
            foreach (var row in rows)
                if (filter(row)) matches++;
            double scanMs = Stopwatch.GetElapsedTime(scanStart).TotalMilliseconds;
            if (matches != (RowCount + 9) / 10)
                throw new InvalidOperationException($"{mode} predicate returned the wrong rows.");

            if (repetition > 0)
                samples.Add(new { Mode = mode, Milliseconds = timer.Elapsed.TotalMilliseconds,
                    AllocatedBytes = allocated, PredicateMilliseconds = scanMs });
        }
    }
}
