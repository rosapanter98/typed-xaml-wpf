using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;

namespace EquipmentCheckout.Verification;

internal static class GridTemplateLifetimeSmoke
{
    private const int RetiredRows = 8;

    internal static async Task RunAsync(bool compiled)
    {
        DataGrid grid = compiled ? new CompiledGridProbes() : new StockGridProbes();
        var column = new DataGridTemplateColumn
        {
            CellTemplate = (DataTemplate)grid.FindResource("RecycledCellEditor"),
            Width = new DataGridLength(160)
        };
        grid.Columns.Clear();
        grid.Columns.Add(column);
        // The TextBox stays in CellTemplate throughout normal display-mode recycling.
        grid.IsReadOnly = true;
        ScrollViewer.SetCanContentScroll(grid, true);
        VirtualizingPanel.SetIsVirtualizing(grid, true);
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
        VirtualizingPanel.SetCacheLength(grid, new VirtualizationCacheLength(0));
        var rows = new ObservableCollection<EditableGridRow>(Enumerable.Range(1, 80)
            .Select(quantity => new EditableGridRow { Quantity = quantity, Equipment = $"Tool {quantity}" }));
        grid.ItemsSource = rows;
        using var host = new HeadlessWindow(grid, 450, 220);

        Require(grid.EnableRowVirtualization && VirtualizingPanel.GetIsVirtualizing(grid) &&
            VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling,
            "The DataGrid must use recycling row virtualization.");
        await BindingLifetimeSmoke.RequireCollectedAsync(RecycleAndRemoveRows(grid, column, rows, compiled));
        Require(grid.IsLoaded && ReferenceEquals(grid.ItemsSource, rows) && grid.Items.Count == 80 - RetiredRows,
            "The grid remains loaded with the original collection while its retired rows are collected.");
        GC.KeepAlive(grid);
        Console.WriteLine($"{(compiled ? "compiled" : "stock")}: collected {RetiredRows} DataGrid row models after reusing their row containers, cells, and template editors.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<(string Label, WeakReference Reference)> RecycleAndRemoveRows(
        DataGrid grid, DataGridColumn column, ObservableCollection<EditableGridRow> rows, bool compiled)
    {
        var retired = new List<(string Label, WeakReference Reference)>();
        for (int i = 0; i < RetiredRows; i++)
        {
            ScrollTo(grid, column, rows[0]);
            var originals = rows.Select(item => GetRealizedCell(grid, item))
                .OfType<TemplateCell>().ToArray();
            Require(originals.Length > 0 && originals.Length < rows.Count,
                "The finite viewport realizes only a subset of the templated rows.");
            foreach (var original in originals)
                CheckEditor(original, compiled);

            var (previous, current) = RecycleCell(grid, column, rows, originals);
            CheckEditor(current, compiled);
            previous.Item.Quantity = 91 + i;
            previous.Item.SetError(nameof(EditableGridRow.Quantity), "Retired row error");
            HeadlessWindow.Pump();
            Require(current.Editor.Text == Format(current.Item) && !Validation.GetHasError(current.Editor),
                "Retired notifications cannot update or invalidate the reused cell editor.");

            current.Item.Quantity = 82 + i;
            current.Item.SetError(nameof(EditableGridRow.Quantity), "Current row error");
            HeadlessWindow.Pump();
            Require(current.Editor.Text == Format(current.Item) && Validation.GetHasError(current.Editor),
                "The reused cell observes its current row's property and validation notifications.");
            current.Item.SetError(nameof(EditableGridRow.Quantity), null);
            HeadlessWindow.Pump();
            Require(!Validation.GetHasError(current.Editor), "The reused cell clears its current row error.");
            int editedQuantity = 73 + i;
            AppSmoke.SetText(current.Editor, editedQuantity.ToString(CultureInfo.InvariantCulture));
            Require(current.Item.Quantity == editedQuantity && previous.Item.Quantity == 91 + i,
                "The reused template editor writes only to the current row.");

            retired.Add(($"retired DataGrid item {i}", new WeakReference(previous.Item)));
            Require(rows.Remove(previous.Item), "The recycled row item must leave the live source collection.");
            HeadlessWindow.Pump();
        }

        return retired;
    }

    private static (TemplateCell Previous, TemplateCell Current) RecycleCell(
        DataGrid grid, DataGridColumn column, ObservableCollection<EditableGridRow> rows,
        IReadOnlyList<TemplateCell> originals)
    {
        foreach (int distanceFromEnd in new[] { 1, 14, 6 })
        {
            ScrollTo(grid, column, rows[rows.Count - distanceFromEnd]);
            foreach (var previous in originals)
            {
                if (grid.ItemContainerGenerator.ContainerFromItem(previous.Item) is not null ||
                    previous.Row.Item is not EditableGridRow item || ReferenceEquals(item, previous.Item) ||
                    GetRealizedCell(grid, item) is not { } current)
                    continue;

                if (ReferenceEquals(previous.Row, current.Row) && ReferenceEquals(previous.Cell, current.Cell) &&
                    ReferenceEquals(previous.Editor, current.Editor))
                    return (previous, current);
            }
        }

        throw new InvalidOperationException("Scrolling did not reuse the same DataGridRow, DataGridCell, and template TextBox.");
    }

    private static TemplateCell? GetRealizedCell(DataGrid grid, EditableGridRow item)
    {
        if (grid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow row &&
            BindingSmoke.FindChild<DataGridCell>(row) is { } cell &&
            BindingSmoke.FindChild<TextBox>(cell) is { } editor)
            return new TemplateCell(item, row, cell, editor);
        return null;
    }

    private static void CheckEditor(TemplateCell realized, bool compiled)
    {
        var binding = realized.Editor.GetBindingExpression(TextBox.TextProperty);
        Require(realized.Editor.IsLoaded && binding is not null && ReferenceEquals(binding.DataItem, realized.Item) &&
            binding.ParentBinding.Path.Path == (compiled ? "(0)" : "Quantity") &&
            realized.Editor.Text == Format(realized.Item),
            "A realized template editor reads its own row through the expected binding.");
    }

    private static void ScrollTo(DataGrid grid, DataGridColumn column, EditableGridRow row)
    {
        grid.ScrollIntoView(row, column);
        grid.UpdateLayout();
        HeadlessWindow.Pump();
    }

    private static string Format(EditableGridRow row) => row.Quantity.ToString(CultureInfo.InvariantCulture);

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed record TemplateCell(EditableGridRow Item, DataGridRow Row, DataGridCell Cell, TextBox Editor);
}
