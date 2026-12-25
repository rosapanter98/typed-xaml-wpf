#if CHECKOUT_VERIFY_COMPONENTS
using System.Windows;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace EquipmentCheckout.Verification;

internal static partial class GridStress
{
#if CHECKOUT_FORMS_26
    // Identical keyed, whole-object and read-only columns. The older package
    // supplies the same choices from a resource instead of a view-model path.
    private static void MeasureLookups(bool stock, int count, int steps, int seed)
    {
        var choices = SupplierChoice.Options;
        var rows = new ObservableCollection<SupplierCheckoutRow>();
        DataGrid grid;
        string route;
        if (stock)
        {
            grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false };
            grid.Columns.Add(KeyColumn("Supplier", false));
            grid.Columns.Add(new DataGridComboBoxColumn
            {
                Header = "Dispatch", ItemsSource = choices, DisplayMemberPath = "Name",
                SelectedItemBinding = new Binding("DispatchSupplier") { Mode = BindingMode.TwoWay, ValidatesOnExceptions = true }
            });
            grid.Columns.Add(KeyColumn("Confirmed", true));
            grid.ItemsSource = rows;
            route = "Stock";
        }
        else
        {
#if CHECKOUT_VERIFY_GRID34
            var directory = new SupplierDirectory34 { Suppliers = new(choices) };
            directory.Loans.Clear();
            rows = directory.Loans;
            grid = new GridLookup34 { DataContext = directory };
            route = "Bound";
#else
            grid = new LoanColumns26 { ItemsSource = rows };
            grid.Columns.RemoveAt(2); // The quantity template is not part of this comparison.
            route = "Resource";
#endif
        }
        for (int i = 0; i < count; i++)
            rows.Add(new SupplierCheckoutRow { SupplierId = i % 2 + 1, DispatchSupplier = choices[i % 2] });

        ReplayChoices(grid, rows, stock ? "GridLookupStock" : "GridLookup", route, steps, seed,
            row =>
            {
                row.SupplierId = 3 - row.SupplierId;
                row.DispatchSupplier = choices[row.SupplierId!.Value - 1];
            },
            (container, row) =>
            {
                string? Label(int index) => grid.Columns[index].GetCellContent(container) switch
                {
                    ComboBox { SelectedItem: SupplierChoice choice } => choice.Name,
                    TextBlock text when ReferenceEquals(text.DataContext, row) => text.Text,
                    _ => null
                };
                var expected = choices[row.SupplierId!.Value - 1].Name;
                Require(Label(0) == expected && Label(1) == row.DispatchSupplier!.Name && Label(2) == expected,
                    "A supplier label did not match its loan.");
            },
            Selector.SelectedValueProperty, row => (row.SupplierId!.Value, 3 - row.SupplierId.Value));

        DataGridComboBoxColumn KeyColumn(string header, bool readOnly) => new()
        {
            Header = header, IsReadOnly = readOnly, ItemsSource = choices, SelectedValuePath = "Id", DisplayMemberPath = "Name",
            SelectedValueBinding = new Binding("SupplierId")
            {
                Mode = readOnly ? BindingMode.OneWay : BindingMode.TwoWay, ValidatesOnExceptions = !readOnly
            }
        };
    }
#endif

    private static void MeasureEnum(bool stock, int count, int steps, int seed)
    {
        var rows = new GridEditor34Row[count];
        for (var i = 0; i < rows.Length; i++) rows[i] = new() { Status = (GridLoanStatus)(i % 3) };
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, ItemsSource = rows };
        string route;
        if (stock)
        {
            route = "Stock";
            grid.Columns.Add(new DataGridComboBoxColumn
            {
                Header = "Status", ItemsSource = new LoanStatuses(),
                SelectedItemBinding = new Binding(nameof(GridEditor34Row.Status)) { Mode = BindingMode.TwoWay, ValidatesOnExceptions = true }
            });
        }
        else
        {
            // Reuse the actual compiled status column without the rest of the editor grid.
#if CHECKOUT_VERIFY_GRID34
            var source = new GridEditor34Probe();
            route = "Inferred";
#else
            var source = new GridStatusResource();
            route = "Resource";
#endif
            var column = source.Columns.Single(c => c.SortMemberPath == nameof(GridEditor34Row.Status));
            source.Columns.Remove(column);
            column.ClearValue(DataGridColumn.WidthProperty);
            grid.Columns.Add(column);
        }
        ReplayChoices(grid, rows, stock ? "GridEnumStock" : "GridEnum", route, steps, seed,
            row => row.Status = Next(row.Status),
            (container, row) =>
            {
                var element = grid.Columns[0].GetCellContent(container);
                var valid = route == "Inferred"
                    ? element is TextBlock text && text.Text == row.Status.ToString()
                    : element is ComboBox box && Equals(box.SelectedItem, row.Status);
                Require(valid, "The status cell had the wrong display control or a stale value.");
            },
            Selector.SelectedItemProperty, row => (row.Status, Next(row.Status)));

        static GridLoanStatus Next(GridLoanStatus status) => (GridLoanStatus)(((int)status + 1) % 3);
    }

    private static void ReplayChoices<T>(DataGrid grid, IList<T> rows, string name, string route, int steps, int seed,
        Action<T> change, Action<DataGridRow, T> check, DependencyProperty selection,
        Func<T, (object Current, object Desired)> edit) where T : class
    {
        grid.ColumnWidth = new DataGridLength(1, DataGridLengthUnitType.Star);
        grid.RowHeight = 26;
        grid.EnableRowVirtualization = true;
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
        VirtualizingPanel.SetCacheLength(grid, new VirtualizationCacheLength(0));
        ScrollViewer.SetCanContentScroll(grid, true);
        using var host = new HeadlessWindow(grid, 640, 800);
        var presenter = BindingSmoke.FindChild<DataGridRowsPresenter>(grid)!;
        var scroll = (IScrollInfo)presenter;
        Require(scroll.ExtentHeight == rows.Count && scroll.ViewportHeight >= HotRows, "Use logical scrolling in all choice variants.");
        var random = new Random(seed);
        int peak = 0, first = 0;
        var moves = new Samples();
        var changes = new Samples();
        var begin = new Samples();
        var commit = new Samples();
        var edits = new Samples();
        for (int i = -Warmup; i < steps; i++)
        {
            first = i % 4 == 0 ? random.Next(rows.Count - 64) : first + 3;
            var start = Sample.Start();
            scroll.SetVerticalOffset(first);
            Settle();
            if (i >= 0) moves.Add(start);
            var realized = VisualTreeHelper.GetChildrenCount(presenter);
            Require(realized >= HotRows && realized <= scroll.ViewportHeight * 2 + 4, "Visible rows must remain virtualized.");
            peak = Math.Max(peak, realized);
            var row = Realized(grid, first);
            var loan = rows[first];
            Require(ReferenceEquals(row.Item, loan), "The wrong row was recycled.");
            check(row, loan);

            start = Sample.Start();
            for (var j = 0; j < HotRows; j++) change(rows[first + j]);
            Settle();
            if (i >= 0) changes.Add(start);
            check(row, loan);

            if ((i & 3) != 3) continue;
            var (current, desired) = edit(loan);
            var column = grid.Columns[0];
            grid.CurrentCell = new DataGridCellInfo(loan, column);
            HeadlessWindow.Pump();
            start = Sample.Start();
            Require(grid.BeginEdit(), "Choice edit was rejected.");
            HeadlessWindow.Pump();
            var opened = Sample.Start();
            var editor = (ComboBox)column.GetCellContent(row);
            Require(Equals(editor.GetValue(selection), current), "The wrong key was selected on entering edit mode.");
            editor.SetCurrentValue(selection, desired);
            HeadlessWindow.Pump();
            var changed = Sample.Start();
            Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "Choice commit was rejected.");
            Settle();
            var done = Sample.Start();
            if (i >= 0)
            {
                edits.Add(start, done);
                begin.Add(start, opened);
                commit.Add(changed, done);
            }
            Require(Equals(edit(loan).Current, desired), "The selection did not reach the intended loan.");
            check(row, loan);
        }

        Console.WriteLine("GRID " + JsonSerializer.Serialize(new
        {
            Grid = name, Route = route, Rows = rows.Count, Steps = steps, Seed = seed,
            PeakRealized = peak, Scroll = moves.Summary(), Updates = changes.Summary(),
            BeginEdit = begin.Summary(), Commit = commit.Summary(), Edits = edits.Summary()
        }));

        void Settle()
        {
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            grid.UpdateLayout();
        }
    }
}
#endif
