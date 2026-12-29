#if CHECKOUT_VERIFY_GRID37
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Markup;
using CommunityToolkit.Mvvm.ComponentModel;
#if CHECKOUT_CONTROLS_38
using TypedXaml.Wpf.Controls;
#endif

namespace EquipmentCheckout.Verification;

public enum WorkflowStatus { Open, Closed }

public sealed class WorkflowLoan(string equipment, WorkflowStatus status, int quantity, int hours) : ObservableObject
{
    public string Equipment { get; } = equipment;
    public WorkflowStatus Status { get; } = status;
    public int Quantity { get => quantity; set => SetProperty(ref quantity, value); }
    public int Hours { get => hours; set => SetProperty(ref hours, value); }

#if CHECKOUT_CONTROLS_38
    // Publish only after the entire batch is visible to every observer.
    internal void ReplaceValues(int nextQuantity, int nextHours) => (quantity, hours) = (nextQuantity, nextHours);
    internal void Publish()
    {
        OnPropertyChanged(nameof(Quantity));
        OnPropertyChanged(nameof(Hours));
    }
#endif
}

public sealed partial class WorkflowLoans(int count, int seed) : ObservableObject
{
    public ObservableCollection<WorkflowLoan> Rows { get; } = new(CreateLoans(count, seed));
    [ObservableProperty] public partial string EquipmentFilter { get; set; } = "";
    [ObservableProperty] public partial WorkflowStatus? StatusFilter { get; set; }

    private static IEnumerable<WorkflowLoan> CreateLoans(int count, int seed)
    {
        var random = new Random(seed);
        for (var i = 0; i < count; i++)
            yield return new WorkflowLoan((i % 3 == 0 ? "Camera " : "Tripod ") + i,
                i % 2 == 0 ? WorkflowStatus.Open : WorkflowStatus.Closed,
                random.Next(1, 20), random.Next(1, 100));
    }
}

public partial class GridWorkflowBindings : DataGrid
{
    public GridWorkflowBindings() => InitializeComponent();
}

public partial class GridWorkflowSummaries : DataGrid
{
    public GridWorkflowSummaries() => InitializeComponent();
}

#if CHECKOUT_VERIFY_GRID38
public partial class GridWorkflowHeaders : DataGrid
{
    public GridWorkflowHeaders() => InitializeComponent();
}
#endif

internal static partial class GridStress
{
    private static void MeasureWorkflow(bool stock, int count, int steps, int seed, bool validate) =>
        new WorkflowRun(count, steps, seed, validate).Run(stock);

    private sealed partial class WorkflowRun(int count, int steps, int seed, bool validate)
    {
        private const int Width = 860, Height = 640, RowHeight = 26;
        private readonly Dictionary<string, Operation> operations = [];
        private Operation? active;
        private int peak;
        private int FirstStep => validate ? 0 : -8;

        internal void Run(bool stock)
        {
            Require(CheckoutProbeDesktop.IsPrivate(), "Use the private Checkout desktop.");
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var route = stock ? "Wpf" :
#if CHECKOUT_VERIFY_GRID38
                "Deferred";
#else
                "Immediate";
#endif
            // A previously displayed WPF collection view can continue observing
            // its source until collection. Keep its notifications out of later timings.
            Common(new WorkflowLoans(count, seed), stock);
            if (!stock)
            {
                Summaries(new WorkflowLoans(count, seed));
#if CHECKOUT_VERIFY_GRID38
                Headers(new WorkflowLoans(count, seed));
#endif
            }
            var report = new
            {
                Grid = stock ? "GridWorkflowStock" : "GridWorkflow", Route = route,
                Rows = count, Steps = steps, Seed = seed, ValidateOnly = validate, Warmup = -FirstStep,
                Width, Height, RowHeight, PeakRealized = peak,
                Operations = operations.ToDictionary(p => p.Key, p => p.Value.Result(validate))
            };
            Console.WriteLine("GRID " + JsonSerializer.Serialize(report));
        }

        private sealed class Operation
        {
            internal readonly Samples Times = new();
            internal int Iterations, Resets, Replaces, OtherChanges;
            internal object Result(bool validate) =>
                new { Iterations, Resets, Replaces, OtherChanges, Timing = validate ? null : Times.Summary() };
        }

        private void Measure(string name, int step, Action action)
        {
            if (!operations.TryGetValue(name, out var op)) operations.Add(name, op = new());
            active = step >= 0 ? op : null;
            bool timed = active != null && !validate;
            var start = timed ? Sample.Start() : default;
            action();
            HeadlessWindow.Pump();
            if (timed) op.Times.Add(start);
            if (active != null) op.Iterations++;
            active = null;
        }

        private HeadlessWindow Host(DataGrid grid, WorkflowLoans model)
        {
            grid.AutoGenerateColumns = false;
            grid.CanUserAddRows = false;
            grid.Language = XmlLanguage.GetLanguage("en-US");
            grid.RowHeight = RowHeight;
            grid.ColumnWidth = new DataGridLength(185);
            grid.EnableRowVirtualization = true;
            VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
            VirtualizingPanel.SetCacheLength(grid, new VirtualizationCacheLength(0));
            ScrollViewer.SetCanContentScroll(grid, true);
            grid.DataContext = model;
            var host = new HeadlessWindow(grid, Width, Height);
            Require(grid.IsLoaded && grid.Columns.Count == 4 && grid.Items.Count == count &&
                grid.ActualWidth == Width && grid.ActualHeight == Height, "Wrong workflow grid shape.");
            ((INotifyCollectionChanged)grid.Items).CollectionChanged += (_, args) =>
            {
                if (active == null) return;
                if (args.Action == NotifyCollectionChangedAction.Reset) active.Resets++;
                else if (args.Action == NotifyCollectionChangedAction.Replace) active.Replaces++;
                else active.OtherChanges++;
            };
            CheckRealization(grid);
            return host;
        }

        private void CheckRealization(DataGrid grid)
        {
            var realized = HeadlessWindow.Descendants<DataGridRow>(grid).Count();
            Require(realized is >= 16 and <= 40, "Expected a virtualized 640px workflow viewport.");
            peak = Math.Max(peak, realized);
        }

        private void Common(WorkflowLoans model, bool stock)
        {
            var grid = stock ? Stock(model) : new GridWorkflowBindings();
            using var host = Host(grid, model);
            void Apply()
            {
                if (stock)
                {
                    ((ListCollectionView)grid.ItemsSource).Filter = item => item is WorkflowLoan row &&
                        row.Equipment.Contains("camera", StringComparison.CurrentCultureIgnoreCase) &&
                        row.Status == WorkflowStatus.Open;
                }
                else
                {
                    model.EquipmentFilter = "camera";
                    model.StatusFilter = WorkflowStatus.Open;
                }
            }
            void Reset()
            {
                if (stock) ((ListCollectionView)grid.ItemsSource).Filter = null;
                else
                {
                    model.EquipmentFilter = "";
                    model.StatusFilter = null;
                }
            }
            Filters(grid, model, "Filter", Apply, Reset);
            var column = grid.Columns[2];
            for (int step = FirstStep; step < steps; step++)
            {
                var item = model.Rows[(step - FirstStep) % 16];
                var next = 100 + step - FirstStep;
                var value = next.ToString(CultureInfo.InvariantCulture);
                grid.CurrentCell = new DataGridCellInfo(item, column);
                HeadlessWindow.Pump();
                Measure("Edit", step, () =>
                {
                    Require(grid.BeginEdit(), "Numeric editor did not open.");
                    HeadlessWindow.Pump();
                    var editor = (TextBox)column.GetCellContent(item);
                    editor.SetCurrentValue(TextBox.TextProperty, value);
                    Require(grid.CommitEdit(DataGridEditingUnit.Cell, true) &&
                        grid.CommitEdit(DataGridEditingUnit.Row, true), "Numeric edit failed.");
                });
                Require(item.Quantity == next && column.GetCellContent(item) is TextBlock cell && cell.Text == value,
                    "Numeric edit did not reach the model and display.");
            }
            CheckRealization(grid);
        }

        private void Filters(DataGrid grid, WorkflowLoans model, string prefix, Action apply, Action reset)
        {
            for (int step = FirstStep; step < steps; step++)
            {
                Measure(prefix + "Apply", step, apply);
                Check(6, step);
                Measure(prefix + "Reset", step, reset);
                Check(1, step);
            }

            void Check(int stride, int step)
            {
                var expected = (count + stride - 1) / stride;
                Require(grid.Items.Count == expected && ReferenceEquals(grid.Items[0], model.Rows[0]) &&
                    ReferenceEquals(grid.Items[expected - 1], model.Rows[(expected - 1) * stride]),
                    "Filter produced the wrong visible rows.");
                if (!validate && step != steps - 1) return;
                var index = 0;
                foreach (var item in grid.Items)
                {
                    Require(ReferenceEquals(item, model.Rows[index]), "Filter changed membership or order.");
                    index += stride;
                }
                CheckRealization(grid);
            }
        }

        private static DataGrid Stock(WorkflowLoans model)
        {
            var grid = new DataGrid { AutoGenerateColumns = false, ItemsSource = new ListCollectionView(model.Rows) };
            foreach (var member in new[] { nameof(WorkflowLoan.Equipment), nameof(WorkflowLoan.Status),
                         nameof(WorkflowLoan.Quantity), nameof(WorkflowLoan.Hours) })
                grid.Columns.Add(new DataGridTextColumn
                {
                    Header = member, IsReadOnly = grid.Columns.Count < 2,
                    Binding = new Binding(member) { ValidatesOnExceptions = true }
                });
            return grid;
        }

        private void Summaries(WorkflowLoans model)
        {
            var grid = new GridWorkflowSummaries();
            using var host = Host(grid, model);
            var rowCount = Summary(0);
            var quantity = Summary(2);
            var longest = Summary(3);
            Replace("Replace", 1);
            // Apply a real WPF view filter once. Keep the replacement in the
            // view, with a different source and view index.
            grid.Items.Filter = item => ((WorkflowLoan)item).Status == WorkflowStatus.Open;
            HeadlessWindow.Pump();
            Replace("ReplaceFiltered", 2);

            TextBlock Summary(int index) => HeadlessWindow.Descendants<TextBlock>(Header(grid, index))
                .Single(block => !string.IsNullOrEmpty(AutomationProperties.GetName(block)));

            void Replace(string name, int stride)
            {
                var expectedCount = (count + stride - 1) / stride;
                var index = (count / 2) & ~1;
                long sum = 0;
                for (int i = 0; i < count; i += stride) sum += model.Rows[i].Quantity;
                Require(grid.Items.Count == expectedCount && rowCount.Text == expectedCount.ToString() &&
                    quantity.Text == sum.ToString(), "Incorrect starting aggregate values.");
                for (int step = FirstStep; step < steps; step++)
                {
                    var old = model.Rows[index];
                    // Alternating the unique maximum catches caches that only
                    // know how to increase a previously observed maximum.
                    int hours = (step & 1) == 0 ? 2000 : 1000;
                    var next = new WorkflowLoan(old.Equipment, old.Status, old.Quantity + 1, hours);
                    Measure(name, step, () => model.Rows[index] = next);
                    sum++;
                    Require(ReferenceEquals(grid.Items[index / stride], next) &&
                        grid.Items.Count == expectedCount && rowCount.Text == expectedCount.ToString() &&
                        quantity.Text == sum.ToString() && longest.Text == hours.ToString(),
                        $"Incorrect Count/Sum/Max after {name} step {step}.");
                }
                CheckRealization(grid);
            }
        }

        private static DataGridColumnHeader Header(DataGrid grid, int index) =>
            HeadlessWindow.Descendants<DataGridColumnHeader>(grid).Single(h => h.Column == grid.Columns[index]);

#if CHECKOUT_VERIFY_GRID38
        private void Headers(WorkflowLoans model)
        {
            var grid = new GridWorkflowHeaders();
            using var host = Host(grid, model);
            var title = Header(grid, 0);
            var input = HeadlessWindow.Descendants<TextBox>(title).Single();
            var status = HeadlessWindow.Descendants<ComboBox>(Header(grid, 1)).Single();
            var menu = HeadlessWindow.Descendants<Button>(title).Single().ContextMenu;
            var clear = (MenuItem)menu.Items[0];
            Filters(grid, model, "Header", () =>
            {
                input.SetCurrentValue(TextBox.TextProperty, "camera");
                status.SetCurrentValue(Selector.SelectedItemProperty, WorkflowStatus.Open);
            }, () => clear.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)));
            Require(input.Text.Length == 0 && status.SelectedIndex == 0, "Header inputs did not reset.");
#if CHECKOUT_CONTROLS_38
            Paste(grid, model);
#endif
        }
#endif

#if CHECKOUT_CONTROLS_38
        private void Paste(DataGrid grid, WorkflowLoans model)
        {
            const int size = 16;
            var batch = new (WorkflowLoan Row, int Quantity, int Hours)[size];
            int attempts = 0, commits = 0;
            GridPaste.SetHandler(grid, cells =>
            {
                attempts++;
                Require(cells.Count == 2 * size, "Expected a 16-row, two-column paste.");
                for (int i = 0; i < size; i++)
                {
                    var left = cells[2 * i];
                    var right = cells[2 * i + 1];
                    Require(ReferenceEquals(left.Item, model.Rows[i]) && ReferenceEquals(left.Item, right.Item) &&
                        left.Member == nameof(WorkflowLoan.Quantity) && right.Member == nameof(WorkflowLoan.Hours),
                        "Unexpected paste target.");
                    int hours = (int)right.Value!;
                    if (hours < 0) return new GridPasteError(right, "Hours must be nonnegative.");
                    batch[i] = ((WorkflowLoan)left.Item, (int)left.Value!, hours);
                }
                foreach (var entry in batch) entry.Row.ReplaceValues(entry.Quantity, entry.Hours);
                foreach (var entry in batch) entry.Row.Publish();
                commits++;
                return null;
            });
            grid.CurrentCell = new DataGridCellInfo(model.Rows[0], grid.Columns[2]);
            HeadlessWindow.Pump();
            for (int step = FirstStep; step < steps; step++)
            {
                int iteration = step - FirstStep + 1;
                int start = iteration * 100;
                var valid = string.Join("\n", Enumerable.Range(0, size).Select(i => $"{start + i}\t{start + i + 1}"));
                var invalid = string.Join("\n", Enumerable.Range(0, size).Select(i => $"99\t{(i == size - 1 ? -1 : 88)}"));
                bool accepted = false;
                Measure("Paste", step, () => accepted = GridPaste.TryPaste(grid, valid));
                Require(accepted && GridPaste.GetError(grid) == null && commits == iteration, "Paste failed.");
                CheckBatch();
                Measure("RejectPaste", step, () => accepted = GridPaste.TryPaste(grid, invalid));
                Require(!accepted && GridPaste.GetError(grid) is { RowIndex: 15, DisplayIndex: 3 } &&
                    attempts == iteration * 2 && commits == iteration, "The final invalid cell must abort the whole paste.");
                CheckBatch();

                void CheckBatch()
                {
                    for (int i = 0; i < size; i++)
                        Require(model.Rows[i].Quantity == start + i && model.Rows[i].Hours == start + i + 1,
                            "Paste changed an unexpected value.");
                }
            }
        }
#endif
    }
}
#endif
