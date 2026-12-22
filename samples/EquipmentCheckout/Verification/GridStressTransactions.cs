using System.Windows;
using System.Windows.Controls;

namespace EquipmentCheckout.Verification;

public partial class GridStressTransactions : StackPanel
{
    public GridStressTransactions() => InitializeComponent();
}

internal static partial class GridStress
{
    private static void CheckRowGroups()
    {
        var view = new GridStressTransactions();
        var list = view.Loans;
        var grid = view.Grid;
        var rows = Enumerable.Range(0, 1024).Select(CreateRow).ToArray();
        list.ItemsSource = rows;
        grid.ItemsSource = rows;
        using var host = new HeadlessWindow(view, 400, 320);
        int visit = 0;
        foreach (var index in new[] { 0, rows.Length - 1, 0 })
        {
            visit++;
            var row = rows[index];
            list.ScrollIntoView(row);
            HeadlessWindow.Pump();
            var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row)!;
            var (stock, typed) = Editors(item);
            var group = item.BindingGroup;
            var before = (row.Equipment, row.Borrower);
            group.BeginEdit();
            AppSmoke.SetText(stock, "discard");
            AppSmoke.SetText(typed, "discard");
            group.CancelEdit();
            HeadlessWindow.Pump();
            Require(before == (row.Equipment, row.Borrower) && before == (stock.Text, typed.Text),
                $"ItemBindingGroup cancel failed for {index}: stock={stock.Text}, typed={typed.Text}.");
            group.BeginEdit();
            AppSmoke.SetText(stock, $"list tool {visit}");
            AppSmoke.SetText(typed, $"list borrower {visit}");
            Require(before == (row.Equipment, row.Borrower) && group.CommitEdit() &&
                (row.Equipment, row.Borrower) == ($"list tool {visit}", $"list borrower {visit}"),
                $"ItemBindingGroup commit failed for {index}: stock={row.Equipment}, typed={row.Borrower}.");

            grid.ScrollIntoView(row);
            HeadlessWindow.Pump();
            grid.CurrentCell = new DataGridCellInfo(row, grid.Columns[0]);
            Require(grid.BeginEdit(), $"Could not edit row {index}.");
            HeadlessWindow.Pump();
            var (tool, borrower) = Editors(Realized(grid, index));
            before = (row.Equipment, row.Borrower);
            Require(before == (tool.Text, borrower.Text), $"Stale editors on row {index}.");
            AppSmoke.SetText(tool, $"grid tool {visit}");
            AppSmoke.SetText(borrower, $"grid borrower {visit}");
            Require(before == (row.Equipment, row.Borrower) && grid.CommitEdit(DataGridEditingUnit.Row, true) &&
                (row.Equipment, row.Borrower) == ($"grid tool {visit}", $"grid borrower {visit}"),
                $"Row commit failed for {index}: stock={row.Equipment}, typed={row.Borrower}.");
        }
        Console.WriteLine("PASS  ItemBindingGroup cancellation and DataGrid row transactions across scrolling.");

        static (TextBox Stock, TextBox Typed) Editors(DependencyObject item)
        {
            var panel = BindingSmoke.FindChild<StackPanel>(item)!;
            return ((TextBox)panel.Children[0], (TextBox)panel.Children[1]);
        }
    }
}
