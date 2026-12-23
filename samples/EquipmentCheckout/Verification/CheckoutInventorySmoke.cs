using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public partial class CompactInventoryProbe : UserControl
{
    public CompactInventoryProbe() => InitializeComponent();
}

public sealed partial class InventoryBorrower(string name) : ObservableObject
{
    [ObservableProperty]
    public partial string Name { get; set; } = name;
}

public sealed partial class InventoryItem(string label, InventoryBorrower borrower, bool returned) : ObservableObject
{
    public string Label { get; } = label;

    [ObservableProperty]
    public partial InventoryBorrower? Borrower { get; set; } = borrower;

    [ObservableProperty]
    public partial bool? Returned { get; set; } = returned;
}

public sealed class InventoryModel : ObservableObject
{
    public InventoryItem[] Rows { get; } = Enumerable.Range(1, 2000).Select(i =>
        new InventoryItem($"Camera {i:D4}", new InventoryBorrower($"Operator {i:D4}"), i % 2 == 0)).ToArray();
}

internal static class CheckoutInventorySmoke
{
    internal static void Run(string output)
    {
        var model = new InventoryModel();
        var probe = new CompactInventoryProbe { DataContext = model };
        var grid = probe.Equipment;
        probe.Layout.Children.Remove(probe.Grouped);
        probe.Layout.Children.Remove(grid);
        grid.DataContext = model;
        var stock = new DataGrid
        {
            ItemsSource = new InventoryModel().Rows, AutoGenerateColumns = false, CanUserAddRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            Columns =
            {
                new DataGridTextColumn { Header = "Equipment", Binding = new Binding("Label"), IsReadOnly = true, Width = new DataGridLength(2, DataGridLengthUnitType.Star) },
                new DataGridTextColumn { Header = "Borrower", Binding = new Binding("Borrower.Name"), IsReadOnly = true, Width = new DataGridLength(2, DataGridLengthUnitType.Star) },
                new DataGridCheckBoxColumn { Header = "Returned", Binding = new Binding("Returned"), IsThreeState = true, IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) }
            }
        };
        const int width = 520, height = 216;
        byte[] expected;
        using (var stockHost = new HeadlessWindow(stock, width, height))
        {
            expected = AppSmoke.Capture(stock, Path.Combine(output, "inventory-stock.png"), width, height);
            ExerciseColumns(stock);
        }
        using (var host = new HeadlessWindow(grid, width, height))
        {
            var actual = AppSmoke.Capture(grid, Path.Combine(output, "inventory-compact.png"), width, height);
            if (!actual.AsSpan().SequenceEqual(expected) || grid.AutoGenerateColumns || !grid.EnableColumnVirtualization ||
                grid.Columns.Count != 3 || grid.Columns[1].SortMemberPath != "Borrower.Name")
                throw new InvalidOperationException("The compact inventory grid differs from the stock WPF columns.");
            ExerciseColumns(grid);
        }

        var baseline = Measure(new ListBox { DisplayMemberPath = "Label" });
        var compact = Measure(probe.Grouped);
        if (compact.Realized >= model.Rows.Length / 4 || compact.Realized >= baseline.Realized ||
            VirtualizingPanel.GetVirtualizationMode(probe.Grouped) != VirtualizationMode.Recycling)
            throw new InvalidOperationException($"Grouped list virtualization failed. Stock {baseline.Realized} containers, compact {compact.Realized}.");
        Console.WriteLine($"PASS  Compact inventory columns and grouped scrolling. Stock {baseline.Realized} containers, {baseline.Ms} ms. Compact {compact.Realized} containers, {compact.Ms} ms.");

        (int Realized, long Ms) Measure(ListBox box)
        {
            var rows = new ListCollectionView(model.Rows);
            rows.GroupDescriptions.Add(new PropertyGroupDescription(nameof(InventoryItem.Returned)));
            box.GroupStyle.Add(new GroupStyle());
            box.ItemsSource = rows;
            var clock = Stopwatch.StartNew();
            using var host = new HeadlessWindow(box, width, height);
            if (!box.IsGrouping) throw new InvalidOperationException("The inventory requires real WPF groups.");
            clock.Stop();
            var count = CountItems(box);
            clock.Start();
            foreach (var index in new[] { rows.Count - 1, 10, rows.Count / 2, 0 })
            {
                var row = (InventoryItem)rows.GetItemAt(index);
                box.ScrollIntoView(row);
                box.UpdateLayout();
                HeadlessWindow.Pump();
                if (box.ItemContainerGenerator.ContainerFromItem(row) is not ListBoxItem item ||
                    !ReferenceEquals(item.DataContext, row))
                    throw new InvalidOperationException($"Grouped inventory item {index} did not follow scrolling.");
            }
            return (count, clock.ElapsedMilliseconds);
        }
    }

    private static void ExerciseColumns(DataGrid grid)
    {
        var first = (InventoryItem)grid.Items[0];
        var last = (InventoryItem)grid.Items[^1];
        var original = first.Borrower!;
        var originalName = original.Name;
        var returned = first.Returned;
        first.Borrower = null;
        first.Returned = null;
        CheckCells(first);

        first.Borrower = new InventoryBorrower("Temporary");
        first.Returned = true;
        CheckCells(first);
        original.Name = "Retired";
        CheckCells(first);
        first.Borrower.Name = "Warehouse";
        CheckCells(first);

        // A different key order from Label makes a wrong sort path observable.
        var borrower = grid.Columns[1];
        if (!borrower.CanUserSort || borrower.SortMemberPath != "Borrower.Name")
            throw new InvalidOperationException("Inventory cannot sort by borrower.");
        grid.Items.SortDescriptions.Add(new SortDescription(borrower.SortMemberPath, ListSortDirection.Descending));
        if (!ReferenceEquals(grid.Items[0], first) || !ReferenceEquals(grid.Items[1], last))
            throw new InvalidOperationException("Sorting failed to use the replacement borrower.");
        CheckCells(first);
        grid.Items.SortDescriptions.Clear();

        CheckCells(last);
        if (grid.ItemContainerGenerator.ContainerFromItem(first) is not null)
            throw new InvalidOperationException("The first inventory row did not leave the viewport.");
        first.Borrower = null;
        first.Returned = null;
        CheckCells((InventoryItem)grid.Items[30]);
        CheckCells(first);
        original.Name = originalName;
        first.Borrower = original;
        first.Returned = returned;
        CheckCells(first);

        void CheckCells(InventoryItem row)
        {
            grid.ScrollIntoView(row);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            if (grid.Columns[0].GetCellContent(row) is not TextBlock label || label.Text != row.Label ||
                grid.Columns[1].GetCellContent(row) is not TextBlock text || text.Text != (row.Borrower?.Name ?? "") ||
                grid.Columns[2].GetCellContent(row) is not CheckBox { IsThreeState: true } check || check.IsChecked != row.Returned)
                throw new InvalidOperationException($"Stale inventory cells for {row.Label}.");
        }
    }

    internal static int CountItems(DependencyObject root)
    {
        if (root is ListBoxItem) return 1;
        var count = 0;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            count += CountItems(VisualTreeHelper.GetChild(root, i));
        return count;
    }
}
