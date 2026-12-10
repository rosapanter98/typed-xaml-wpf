using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace EquipmentCheckout.Verification;

public partial class StockCheckoutGridView : ListView
{
    public StockCheckoutGridView() => InitializeComponent();
}

public partial class CompiledCheckoutGridView : ListView
{
    public CompiledCheckoutGridView() => InitializeComponent();
}

internal static class CheckoutGridViewSmoke
{
    internal static void Run()
    {
        Exercise(new StockCheckoutGridView(), expectedParameters: 0);
        Console.WriteLine("stock: GridView display bindings passed changes, scrolling and item source replacement.");
        Exercise(new CompiledCheckoutGridView(), expectedParameters: 1);
        Console.WriteLine("compiled: Inferred GridView display bindings passed changes, scrolling and item source replacement.");

        var stockNeighbors = ExerciseNeighbors(new StockCheckoutGridView(), expectedParameters: 0);
        var compiledNeighbors = ExerciseNeighbors(new CompiledCheckoutGridView(), expectedParameters: 1);
        Require(stockNeighbors.SequenceEqual(compiledNeighbors),
            "Stock and compiled pages must produce the same neighboring-row values.");
        Console.WriteLine("stock and compiled: PreviousData in an inferred GridView cell template matched through live sorting, regrouping, removal and view replacement.");
    }

    private static void Exercise(ListView list, int expectedParameters)
    {
        var columns = ((GridView)list.View).Columns;
        Require(columns.Count == 3 && columns[2].CellTemplate is not null &&
            columns.Take(2).All(column => column.DisplayMemberBinding is Binding binding &&
                binding.Path.PathParameters.Count == expectedParameters), "GridView must store the expected binding path shape.");

        ObservableCollection<CollectionDraftRow> rows = new(Enumerable.Range(1, 80)
            .Select(i => new CollectionDraftRow($"Tool {i}") { Category = $"Bay {i}" }));
        var model = new CollectionDraftModel { Rows = rows };
        list.DataContext = model;
        using var host = new HeadlessWindow(list, 300, 230);
        Show(list, rows[0], "Tool 1", "Bay 1");
        Require(ReferenceEquals(list.ItemsSource, rows) &&
            BindingOperations.GetBinding(list, ItemsControl.ItemsSourceProperty)?.Path.PathParameters.Count == expectedParameters,
            "The authored ItemsSource binding must supply the initial rows.");
        rows[0].Category = "Repairs";
        Show(list, rows[0], "Tool 1", "Repairs");
        Show(list, rows[72], "Tool 73", "Bay 73");
        Require(list.ItemContainerGenerator.ContainerFromItem(rows[0]) is null,
            "Scrolling must retire the first row's container.");
        rows[0].Name = "Repaired tool";
        Show(list, rows[72], "Tool 73", "Bay 73");
        Show(list, rows[0], "Repaired tool", "Repairs");

        var replacement = new CollectionDraftRow("Winch") { Category = "Deck" };
        model.Rows = [replacement];
        rows[0].Category = "Retired";
        Show(list, replacement, "Winch", "Deck");
        Require(ReferenceEquals(list.ItemsSource, model.Rows), "The ItemsSource binding did not follow the replacement rows.");
        replacement.Name = "Spare winch";
        Show(list, replacement, "Spare winch", "Deck");
    }

    private static void Show(ListView list, CollectionDraftRow row, params string[] expected)
    {
        list.ScrollIntoView(row);
        list.UpdateLayout();
        HeadlessWindow.Pump();
        list.UpdateLayout();
        var container = list.ItemContainerGenerator.ContainerFromItem(row) as ListViewItem
            ?? throw new InvalidOperationException("The requested list item was not realized.");
        var cells = Descendants<TextBlock>(container).Take(2).Select(block => block.Text).ToArray();
        Require(cells.SequenceEqual(expected),
            $"GridView row expected [{string.Join(", ", expected)}], received [{string.Join(", ", cells)}].");
    }

    private static List<string> ExerciseNeighbors(ListView rowsView, int expectedParameters)
    {
        var nameBinding = (Binding)((GridView)rowsView.View).Columns[0].DisplayMemberBinding;
        Require(nameBinding.Path.PathParameters.Count == expectedParameters,
            "The direct GridView column did not retain the expected path shape.");

        var auger = new CollectionDraftRow("Auger") { Category = "Rig" };
        var cable = new CollectionDraftRow("Cable") { Category = "Rig" };
        var pump = new CollectionDraftRow("Pump") { Category = "Rig" };
        var boots = new CollectionDraftRow("Boots") { Category = "Stores" };
        var vest = new CollectionDraftRow("Vest") { Category = "Stores" };
        ObservableCollection<CollectionDraftRow> rows = [auger, cable, pump, boots, vest];
        var collection = MakeView(rows);
        rowsView.ItemsSource = collection;
        using var host = new HeadlessWindow(rowsView, 480, 325);
        var result = new List<string>();

        var first = Capture("initial", auger, cable, pump, boots, vest);
        Require(first[1] == "Cable after Auger" && first[2] == "Pump after Cable" &&
            first[4] == "Vest after Boots", "The PreviousData child must read a real neighbor in each group.");
        auger.Name = "Anchor";
        var changed = Capture("rename previous row", auger, cable, pump, boots, vest);
        Require(changed[1] == "Cable after Anchor", "The PreviousData child must receive live changes to its source.");

        pump.Name = "Aardvark";
        Capture("live sort", pump, auger, cable, boots, vest);
        Require(GroupRows(collection, "Rig").SequenceEqual([pump, auger, cable]), "The live sort did not change row order.");

        vest.Category = "Rig";
        Capture("live regroup", pump, auger, cable, vest, boots);
        Require(GroupRows(collection, "Rig").SequenceEqual([pump, auger, cable, vest]), "The row did not move to its new group.");

        rows.Remove(auger);
        Capture("remove original neighbor", pump, cable, vest, boots);
        auger.Name = "Retired";
        Capture("notify retired row", pump, cable, vest, boots);

        var winch = new CollectionDraftRow("Winch") { Category = "Deck" };
        var yoke = new CollectionDraftRow("Yoke") { Category = "Deck" };
        ObservableCollection<CollectionDraftRow> replacement = [winch, yoke];
        rowsView.ItemsSource = MakeView(replacement);
        var reset = Capture("replace view", winch, yoke);
        Require(reset[1] == "Yoke after Winch", "The new view did not resolve its own neighbor.");
        cable.Name = "Retired cable";
        Require(Capture("late old-view notification", winch, yoke).SequenceEqual(reset),
            "A retired source affected the replacement view.");
        return result;

        string[] Capture(string stage, params CollectionDraftRow[] order)
        {
            HeadlessWindow.Pump();
            rowsView.UpdateLayout();
            HeadlessWindow.Pump();
            var containers = Descendants<ListViewItem>(rowsView).ToDictionary(item => item.DataContext);
            Require(containers.Count == order.Length, $"{stage}: expected every row to be realized.");
            var values = new string[order.Length];
            for (var i = 0; i < order.Length; i++)
            {
                var row = order[i];
                var cells = Descendants<TextBlock>(containers[row]).ToArray();
                Require(cells.Length == 3 && cells[0].Text == row.Name, $"{stage}: wrong current-row display for {row.Name}.");
                var expression = BindingOperations.GetMultiBindingExpression(cells[2], TextBlock.TextProperty);
                Require(expression is not null && expression.ParentMultiBinding.Bindings[0] is Binding current &&
                    current.Path.PathParameters.Count == expectedParameters &&
                    expression.ParentMultiBinding.Bindings[1] is Binding previous &&
                    previous.RelativeSource?.Mode == RelativeSourceMode.PreviousData &&
                    cells[2].Text.StartsWith($"{row.Name} after ", StringComparison.Ordinal),
                    $"{stage}: the neighbor cell lost the current/previous binding shape or current value for {row.Name}.");
                values[i] = cells[2].Text;
            }
            var snapshot = $"{stage}: {string.Join(" | ", values)}";
            Console.WriteLine($"{(expectedParameters == 0 ? "ordinary" : "typed")} {snapshot}");
            result.Add(snapshot);
            return values;
        }
    }

    private static ListCollectionView MakeView(ObservableCollection<CollectionDraftRow> rows)
    {
        var view = new ListCollectionView(rows);
        view.SortDescriptions.Add(new SortDescription(nameof(CollectionDraftRow.Name), ListSortDirection.Ascending));
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CollectionDraftRow.Category)));
        view.LiveSortingProperties.Add(nameof(CollectionDraftRow.Name));
        view.LiveGroupingProperties.Add(nameof(CollectionDraftRow.Category));
        view.IsLiveSorting = true;
        view.IsLiveGrouping = true;
        return view;
    }

    private static IEnumerable<CollectionDraftRow> GroupRows(ListCollectionView view, string name)
        => view.Groups!.OfType<CollectionViewGroup>().Single(group => Equals(group.Name, name)).Items.Cast<CollectionDraftRow>();

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                yield return match;
            foreach (var descendant in Descendants<T>(child))
                yield return descendant;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}