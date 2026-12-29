#if CHECKOUT_CONTROLS_38
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using TypedXaml.Wpf.Controls;

namespace EquipmentCheckout.Verification;

internal sealed class CheckoutAllocationPaste : ObservableObject
{
    public sealed record Sheet(AllocationDraft[] Rows)
    {
        public long Requested => Rows.Sum(row => (long)row.Requested);
        public long Available => Rows.Sum(row => (long)row.Available);
    }

    private Sheet current = new([new() { Requested = 2, Available = 6 }, new() { Requested = 1, Available = 4 }]);
    public Sheet Current { get => current; private set => SetProperty(ref current, value); }

    // Stage each affected row using both proposed values. Publishing the sheet
    // once keeps the rows and their totals consistent for observers.
    public GridPasteError? Apply(IReadOnlyList<GridPasteCell> cells)
    {
        var rows = (AllocationDraft[])Current.Rows.Clone();
        var positions = new Dictionary<object, int>(rows.Length, ReferenceEqualityComparer.Instance);
        for (var index = 0; index < rows.Length; index++)
            if (!positions.TryAdd(rows[index], index))
                return new("An allocation appears twice. Refresh and try again.");
        foreach (var group in cells.GroupBy(cell => cell.Item, ReferenceEqualityComparer.Instance))
        {
            if (!positions.TryGetValue(group.Key, out var index))
                return new(group.First(), "This allocation has changed. Refresh and try again.");
            var item = rows[index];
            var requested = group.FirstOrDefault(cell => cell.Member == nameof(AllocationDraft.Requested));
            var available = group.FirstOrDefault(cell => cell.Member == nameof(AllocationDraft.Available));
            var quantity = (int?)requested?.Value ?? item.Requested;
            var capacity = (int?)available?.Value ?? item.Available;
            if (!AllocationRule.Accepts(quantity, capacity))
                return new(requested ?? group.First(), AllocationRule.Excess);
            rows[index] = new AllocationDraft { Requested = quantity, Available = capacity };
        }
        Current = new Sheet(rows);
        return null;
    }

    internal static void Run(DataGrid grid)
    {
        var book = new CheckoutAllocationPaste();
        var original = book.Current;
        var commits = 0;
        book.PropertyChanged += (_, _) => commits++;
        grid.SetBinding(ItemsControl.ItemsSourceProperty, new Binding("Current.Rows") { Source = book });
        GridPaste.SetHandler(grid, book.Apply);
        using var host = new HeadlessWindow(grid, 330, 150);
        grid.CurrentCell = new DataGridCellInfo(original.Rows[0], grid.Columns[0]);
        if (GridPaste.TryPaste(grid, "8\t10\n9\t7") || commits != 0 || !ReferenceEquals(original, book.Current) ||
            original is not { Requested: 3, Available: 10, Rows: [{ Requested: 2, Available: 6 }, { Requested: 1, Available: 4 }] } ||
            GridPaste.GetError(grid) is not { RowIndex: 1, DisplayIndex: 0, Message: AllocationRule.Excess })
            throw new InvalidOperationException("A rejected allocation must leave both rows and totals unchanged.");

        if (!GridPaste.TryPaste(grid, "8\t10\n9\t12") || commits != 1 || GridPaste.GetError(grid) is not null ||
            book.Current is not { Requested: 17, Available: 22, Rows: [{ Requested: 8, Available: 10 }, { Requested: 9, Available: 12 }] } ||
            !ReferenceEquals(grid.ItemsSource, book.Current.Rows))
            throw new InvalidOperationException("The corrected allocation must publish both rows and totals once.");
        Console.WriteLine($"{grid.GetType().Name} rejected a two-row paste without writes, then committed the corrected sheet once.");

        grid.CurrentCell = new DataGridCellInfo(book.Current.Rows[0], grid.Columns[0]);
        if (!GridPaste.TryPaste(grid, "2147483647\t2147483647\n1\t2") || commits != 2 ||
            book.Current is not { Requested: 2147483648L, Available: 2147483649L })
            throw new InvalidOperationException("Valid allocation rows must have readable totals even when their sum exceeds Int32.");
#if CHECKOUT_CONTROLS_39
        var beforeFill = book.Current;
        grid.SelectionUnit = DataGridSelectionUnit.Cell;
        grid.CurrentCell = new DataGridCellInfo(beforeFill.Rows[0], grid.Columns[0]);
        grid.SelectedCells.Clear();
        foreach (var row in beforeFill.Rows)
            grid.SelectedCells.Add(new DataGridCellInfo(row, grid.Columns[0]));
        if (GridPaste.TryFillDown(grid) || commits != 2 || !ReferenceEquals(book.Current, beforeFill) ||
            beforeFill.Rows[1] is not { Requested: 1, Available: 2 } ||
            GridPaste.GetError(grid) is not { RowIndex: 1, DisplayIndex: 0, Message: AllocationRule.Excess })
            throw new InvalidOperationException("Filling only Requested must respect Available on the destination.");
        foreach (var row in beforeFill.Rows)
            grid.SelectedCells.Add(new DataGridCellInfo(row, grid.Columns[1]));
        if (!GridPaste.TryFillDown(grid) || commits != 3 || GridPaste.GetError(grid) is not null ||
            book.Current is not { Requested: 4294967294L, Available: 4294967294L } ||
            !ReferenceEquals(book.Current.Rows[0], beforeFill.Rows[0]) || !ReferenceEquals(grid.ItemsSource, book.Current.Rows))
            throw new InvalidOperationException("Filling both columns must publish once and leave the source row untouched.");
        Console.WriteLine($"{grid.GetType().Name} rejected an invalid fill, then filled both columns in one transaction.");
#endif
    }
}
#endif
