using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

public static partial class GridPaste
{
    private static readonly CommandBinding FillCommand = new(
        new RoutedCommand("FillDown", typeof(GridPaste), new InputGestureCollection { new KeyGesture(Key.D, ModifierKeys.Control) }),
        ExecuteFill, CanExecuteFill);

    private static void UpdateFillCommand(DataGrid grid)
    {
        if (GetFillDown(grid) && GetHandler(grid) is not null)
        {
            if (!grid.CommandBindings.Contains(FillCommand)) grid.CommandBindings.Add(FillCommand);
        }
        else grid.CommandBindings.Remove(FillCommand);
    }

    // WPF can translate a gesture on an ancestor of the focused element.
    // Leave shortcuts in editors, headers and nested grids alone.
    private static bool OwnsFill(DataGrid grid, object source) =>
        grid.IsEnabled && !grid.IsReadOnly &&
        (grid.SelectionUnit == DataGridSelectionUnit.FullRow ? grid.SelectedItems.Count >= 2 : grid.SelectedCells.Count >= 2) &&
        OwnsInput(grid, ReferenceEquals(source, grid) && grid.IsKeyboardFocusWithin ? Keyboard.FocusedElement ?? source : source);

    private static void CanExecuteFill(object sender, CanExecuteRoutedEventArgs args)
    {
        args.CanExecute = OwnsFill((DataGrid)sender, args.OriginalSource);
        args.ContinueRouting = !args.CanExecute;
        args.Handled = args.CanExecute;
    }

    private static void ExecuteFill(object sender, ExecutedRoutedEventArgs args)
    {
        var grid = (DataGrid)sender;
        if (!OwnsFill(grid, args.OriginalSource)) return;
        args.Handled = true;
        var handler = GetHandler(grid);
        try { TryFillDown(grid); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Report(grid, handler, new GridPasteError("Fill failed. Check the current values before retrying."));
        }
    }

    private static GridPasteError? PrepareFill(DataGrid grid, GridPasteHandler handler, out List<GridPasteCell> cells)
    {
        cells = [];
        if (!grid.IsEnabled || grid.IsReadOnly) return new("The grid is read-only.");
        if (Editing(grid)) return new("Finish editing the current row before filling.");
        var anchor = grid.CurrentCell;
        var columns = VisibleColumns(grid).ToArray();
        var selected = new HashSet<object>(ReferenceEqualityComparer.Instance);
        const string rectangle = "Select a single rectangle with at least two rows.";
        if (columns.Length == 0) return new(rectangle);
        var left = 0;
        var width = columns.Length;
        if (grid.SelectionUnit == DataGridSelectionUnit.FullRow)
        {
            // WPF materializes a cell info for every row/column pair when
            // enumerating SelectedCells. Whole rows need only one item each.
            foreach (var item in grid.SelectedItems)
                if (item is null || ReferenceEquals(item, CollectionView.NewItemPlaceholder) ||
                    item.GetType().IsValueType || !selected.Add(item)) return new("Fill requires distinct existing rows.");
        }
        else
        {
            var positions = new Dictionary<DataGridColumn, int>(ReferenceEqualityComparer.Instance);
            for (var i = 0; i < columns.Length; i++) positions.Add(columns[i].Source, i);
            left = columns.Length;
            var right = -1;
            var count = 0;
            foreach (var cell in grid.SelectedCells)
            {
                if (!cell.IsValid || cell.Item is not { } item || ReferenceEquals(item, CollectionView.NewItemPlaceholder) ||
                    item.GetType().IsValueType) return new("Fill requires existing rows.");
                if (!positions.TryGetValue(cell.Column, out var index))
                {
                    if (cell.Column.Visibility != Visibility.Visible && grid.Columns.Contains(cell.Column)) continue;
                    return new("The columns changed. Select the block again.");
                }
                selected.Add(item);
                left = Math.Min(left, index);
                right = Math.Max(right, index);
                count++;
            }
            width = right - left + 1;
            if (count != (long)selected.Count * width) return new(rectangle);
        }
        if (selected.Count < 2) return new(rectangle);

        // SelectedCells is in selection order and carries no public view index.
        // Scan once by identity. IndexOf per cell would be quadratic and could
        // silently pick a different row that compares equal to a selected one.
        var rows = new object[selected.Count];
        var first = -1;
        var row = -1;
        var found = 0;
        foreach (var item in grid.Items)
        {
            row++;
            if (item is null || !selected.Contains(item)) continue;
            if (first < 0) first = row;
            if (found == rows.Length || row != first + found) return new(rectangle);
            rows[found++] = item;
        }
        if (found != rows.Length) return new("The rows changed. Select the block again.");
        foreach (var item in rows)
            if (!selected.Remove(item)) return new("The same item occurs twice in this fill.");

        // A source getter can run arbitrary code. Reject changes even if the
        // selected cells return to their original positions before it returns.
        var changed = false;
        void Changed(object? sender, EventArgs args) => changed = true;
        var source = rows[0] as INotifyPropertyChanged;
        grid.SelectedCellsChanged += Changed;
        grid.Columns.CollectionChanged += Changed;
        try
        {
            if (source is not null) source.PropertyChanged += Changed;
            GridPasteError? error;
            try { error = FillCells(grid, rows, first, columns.AsSpan(left, width), cells); }
            finally { if (source is not null) source.PropertyChanged -= Changed; }
            if (error is not null) return error;
            if (changed || !ReferenceEquals(GetHandler(grid), handler) || !grid.IsEnabled || grid.IsReadOnly || Editing(grid) ||
                !ReferenceEquals(grid.CurrentCell.Item, anchor.Item) || grid.CurrentCell != anchor ||
                !VisibleColumns(grid).SequenceEqual(columns))
                return new("The grid changed. Select the block again.");
            for (var i = 0; i < rows.Length; i++)
                if (first + i >= grid.Items.Count || !ReferenceEquals(rows[i], grid.Items[first + i]))
                    return new("The rows changed. Select the block again.");
            return null;
        }
        finally
        {
            grid.SelectedCellsChanged -= Changed;
            grid.Columns.CollectionChanged -= Changed;
        }
    }

    private static GridPasteError? FillCells(DataGrid grid, object[] rows, int first, ReadOnlySpan<Column> columns,
        List<GridPasteCell> cells)
    {
        var source = rows[0];
        var sourceType = source.GetType();
        var values = new (Target Target, object? Value)[columns.Length];
        var members = new HashSet<string>(StringComparer.Ordinal);
        for (var j = 0; j < columns.Length; j++)
        {
            var column = columns[j];
            var display = column.DisplayIndex;
            if (column.ReadOnly) return new("The column is read-only.", first, display);
            if (!TryGetTarget(column, sourceType, out var target, fill: true))
                return new("Fill needs a direct editable scalar binding.", first, display);
            if (!members.Add(target.Member))
                return new("Two columns target the same property.", first, display, target.Member);
            object? value;
            try { value = target.Read(source); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                return new("Could not read the source value.", first, display, target.Member);
            }
            if (value is double d && !double.IsFinite(d) || value is float f && !float.IsFinite(f))
                return new("Enter a finite value.", first, display, target.Member);
            values[j] = (target, value);
        }

        // Validate realized cells after every getter has run. A later getter
        // could rebind a previously read source cell to a different item.
        var validated = new HashSet<Type> { sourceType };
        cells.EnsureCapacity((rows.Length - 1) * columns.Length);
        for (var i = 0; i < rows.Length; i++)
        {
            var item = rows[i];
            var row = first + i;
            var container = grid.ItemContainerGenerator.ContainerFromIndex(row) as DataGridRow;
            var validate = validated.Add(item.GetType());
            for (var j = 0; j < columns.Length; j++)
            {
                var column = columns[j];
                var display = column.DisplayIndex;
                var (target, value) = values[j];
                var member = target.Member;
                if (validate && (!TryGetTarget(column, item.GetType(), out var destination, fill: true) ||
                    destination.Type != target.Type || destination.Member != member))
                    return new("The destination property differs from the source.", row, display, member);
                if (container is not null && !TargetsRow(column, container, item))
                    return new("The displayed cell does not bind to this row.", row, display, member);
                if (i != 0) cells.Add(new GridPasteCell(item, member, value, row, display));
            }
        }
        return null;
    }
}
