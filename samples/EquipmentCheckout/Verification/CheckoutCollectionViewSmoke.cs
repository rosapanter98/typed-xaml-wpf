using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed partial class CollectionDraftRow : ObservableObject
{
    public CollectionDraftRow(string name) => Name = name;

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Category { get; set; } = "Equipment";

    [ObservableProperty]
    public partial bool IsVisible { get; set; } = true;
}

public sealed partial class CollectionDraftModel : ObservableObject
{
    [ObservableProperty]
    public partial ObservableCollection<CollectionDraftRow> Rows { get; set; } = [];

    [ObservableProperty]
    public partial bool LiveSorting { get; set; } = true;

    [ObservableProperty]
    public partial bool LiveGrouping { get; set; } = true;

    [ObservableProperty]
    public partial bool LiveFiltering { get; set; } = true;
}

public partial class StockDraftCollectionView : UserControl
{
    public StockDraftCollectionView() => InitializeComponent();
}

public partial class CompiledDraftCollectionView : UserControl
{
    public CompiledDraftCollectionView() => InitializeComponent();
}

public partial class StockMergedDraftCollectionView : UserControl
{
    public StockMergedDraftCollectionView() => InitializeComponent();
}

public partial class CompiledMergedDraftCollectionView : UserControl
{
    public CompiledMergedDraftCollectionView() => InitializeComponent();
}

internal static class CheckoutCollectionViewSmoke
{
    internal static void Run()
    {
        Exercise(new StockDraftCollectionView(), new StockDraftCollectionView(), "stock", compiled: false);
        Exercise(new CompiledDraftCollectionView(), new CompiledDraftCollectionView(), "compiled", compiled: true);
        ExerciseOneTime(new StockDraftCollectionView(), "stock", compiled: false);
        ExerciseOneTime(new CompiledDraftCollectionView(), "compiled", compiled: true);
        Exercise(new StockMergedDraftCollectionView(), new StockMergedDraftCollectionView(), "stock merged", compiled: false);
        Exercise(new CompiledMergedDraftCollectionView(), new CompiledMergedDraftCollectionView(), "compiled merged", compiled: true);
        ExerciseOneTime(new StockMergedDraftCollectionView(), "stock merged", compiled: false);
        ExerciseOneTime(new CompiledMergedDraftCollectionView(), "compiled merged", compiled: true);
    }

    private static void Exercise(UserControl first, UserControl second, string variant, bool compiled)
    {
        var firstModel = new CollectionDraftModel { Rows = [new("Winch"), new("Air hose")] };
        var secondModel = new CollectionDraftModel { Rows = [new("Vest"), new("Harness")] };
        first.DataContext = firstModel;
        second.DataContext = secondModel;
        var panel = new StackPanel();
        panel.Children.Add(first);
        panel.Children.Add(second);
        using var window = new HeadlessWindow(panel, 240, 360);

        var firstSource = (CollectionViewSource)first.Resources["SortedDrafts"];
        var secondSource = (CollectionViewSource)second.Resources["SortedDrafts"];
        Require(!ReferenceEquals(firstSource, secondSource), "Each view must have its own CollectionViewSource.");
        ConfigureLiveFiltering(firstSource);
        ConfigureLiveFiltering(secondSource);
        Check(first, firstSource, firstModel, ["Air hose", "Winch"]);
        Check(second, secondSource, secondModel, ["Harness", "Vest"]);

        firstModel.Rows.Add(new CollectionDraftRow("Pump"));
        Check(first, firstSource, firstModel, ["Air hose", "Pump", "Winch"]);

        var retiredRows = firstModel.Rows;
        firstModel.Rows = [new("Torch"), new("Case")];
        retiredRows.Add(new CollectionDraftRow("Abandoned"));
        Check(first, firstSource, firstModel, ["Case", "Torch"]);

        var replacement = new CollectionDraftModel { Rows = [new("Scanner"), new("Clamp")] };
        first.DataContext = replacement;
        firstModel.Rows.Add(new CollectionDraftRow("Obsolete"));
        Check(first, firstSource, replacement, ["Clamp", "Scanner"]);
        Check(second, secondSource, secondModel, ["Harness", "Vest"]);
        var edited = replacement.Rows[0];
        edited.Name = "Anemometer";
        Check(first, firstSource, replacement, ["Anemometer", "Clamp"]);
        edited.IsVisible = false;
        Check(first, firstSource, replacement, ["Clamp"]);
        edited.IsVisible = true;
        Check(first, firstSource, replacement, ["Anemometer", "Clamp"]);
        edited.Category = "Electronics";
        HeadlessWindow.Pump();
        CheckGroup(firstSource, "Electronics", edited);
        CheckGroup(firstSource, "Equipment", replacement.Rows[1]);
        Check(second, secondSource, secondModel, ["Harness", "Vest"]);
        edited.Category = "Equipment";
        Check(first, firstSource, replacement, ["Anemometer", "Clamp"]);
        CheckLiveRequests(true, true, true);

        replacement.LiveSorting = false;
        CheckLiveRequests(false, true, true);
        edited.Name = "Tripod";
        HeadlessWindow.Pump();
        CheckNames(first, ["Tripod", "Clamp"]);
        replacement.LiveSorting = true;
        Check(first, firstSource, replacement, ["Clamp", "Tripod"]);

        replacement.LiveFiltering = false;
        CheckLiveRequests(true, true, false);
        edited.IsVisible = false;
        HeadlessWindow.Pump();
        CheckNames(first, ["Clamp", "Tripod"]);
        replacement.LiveFiltering = true;
        Check(first, firstSource, replacement, ["Clamp"]);
        edited.IsVisible = true;
        Check(first, firstSource, replacement, ["Clamp", "Tripod"]);

        replacement.LiveGrouping = false;
        CheckLiveRequests(true, false, true);
        edited.Category = "Electronics";
        HeadlessWindow.Pump();
        Require(firstSource.View.Groups!.OfType<CollectionViewGroup>().Any(group =>
            Equals(group.Name, "Equipment") && group.Items.Contains(edited)),
            "Grouping disabled must keep the edited row in its existing group.");
        replacement.LiveGrouping = true;
        CheckLiveRequests(true, true, true);
        CheckGroup(firstSource, "Electronics", edited);
        CheckGroup(firstSource, "Equipment", replacement.Rows[1]);

        firstModel.LiveSorting = false;
        firstModel.LiveGrouping = false;
        firstModel.LiveFiltering = false;
        CheckLiveRequests(true, true, true);
        Check(second, secondSource, secondModel, ["Harness", "Vest"]);
        Console.WriteLine($"{variant}: CollectionViewSource obeyed bound live sorting, grouping, and filtering requests.");

        void CheckNames(UserControl owner, string[] expected)
        {
            var list = AppSmoke.Named<ListBox>(owner, "Drafts");
            Require(list.Items.Cast<CollectionDraftRow>().Select(row => row.Name).SequenceEqual(expected),
                $"The live list must show [{string.Join(", ", expected)}] in this order.");
        }

        void CheckLiveRequests(bool sorting, bool grouping, bool filtering)
        {
            HeadlessWindow.Pump();
            Require(firstSource.View is ICollectionViewLiveShaping live && live.IsLiveSorting == sorting &&
                live.IsLiveGrouping == grouping && live.IsLiveFiltering == filtering,
                $"WPF must apply the requested mode values ({sorting}, {grouping}, {filtering}).");
            Require(secondSource.View is ICollectionViewLiveShaping
                { IsLiveSorting: true, IsLiveGrouping: true, IsLiveFiltering: true },
                "Changing one view’s requests must leave the other view live.");

            CheckRequest(CollectionViewSource.IsLiveSortingRequestedProperty);
            CheckRequest(CollectionViewSource.IsLiveGroupingRequestedProperty);
            CheckRequest(CollectionViewSource.IsLiveFilteringRequestedProperty);

            void CheckRequest(DependencyProperty property)
            {
                var binding = BindingOperations.GetBindingExpression(firstSource, property);
                Require(binding is { Status: BindingStatus.Active } && ReferenceEquals(binding.DataItem, replacement) &&
                    binding.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                    $"The live request '{property.Name}' must use the active owner and authored path.");
            }
        }


        void Check(UserControl owner, CollectionViewSource source, CollectionDraftModel model, string[] names)
        {
            HeadlessWindow.Pump();
            var binding = BindingOperations.GetBindingExpression(source, CollectionViewSource.SourceProperty);
            Require(ReferenceEquals(source.Source, model.Rows) && binding is { Status: BindingStatus.Active } &&
                ReferenceEquals(binding.DataItem, model) && binding.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                $"The {variant} binding must follow the current view's collection. Binding status was {binding?.Status}.");
            Require(source.View is ICollectionViewLiveShaping
                { IsLiveSorting: true, IsLiveGrouping: true, IsLiveFiltering: true },
                "WPF must apply all of the requested live-shaping modes.");
            CheckNames(owner, names);
        }
    }

    private static void ExerciseOneTime(UserControl view, string variant, bool compiled)
    {
        var initial = new CollectionDraftModel { Rows = [new("Clamp"), new("Torch")] };
        view.DataContext = initial;
        using var window = new HeadlessWindow(view, 240, 180);

        var source = (CollectionViewSource)view.Resources["OneTimeDrafts"];
        ConfigureLiveFiltering(source);
        var list = AppSmoke.Named<ListBox>(view, "Drafts");
        list.SetBinding(ItemsControl.ItemsSourceProperty, new Binding { Source = source });
        Check(initial, true, ["Clamp", "Torch"]);

        initial.LiveFiltering = false;
        initial.Rows[0].IsVisible = false;
        Check(initial, true, ["Torch"]);

        var replacement = new CollectionDraftModel { Rows = [new("Scanner"), new("Harness")], LiveFiltering = false };
        view.DataContext = replacement;
        Check(replacement, false, ["Scanner", "Harness"]);

        replacement.LiveFiltering = true;
        replacement.Rows[0].IsVisible = false;
        Check(replacement, false, ["Scanner", "Harness"]);
        source.View.Refresh();
        Check(replacement, false, ["Harness"]);

        var final = new CollectionDraftModel { Rows = [new("Hose"), new("Winch")] };
        view.DataContext = final;
        Check(final, true, ["Hose", "Winch"]);
        final.Rows[0].IsVisible = false;
        Check(final, true, ["Winch"]);
        Console.WriteLine($"{variant}: CollectionViewSource OneTime sampled each new owner and ignored edits to the same owner.");

        void Check(CollectionDraftModel model, bool liveFiltering, string[] names)
        {
            HeadlessWindow.Pump();
            var request = BindingOperations.GetBindingExpression(source, CollectionViewSource.IsLiveFilteringRequestedProperty);
            Require(request is { Status: BindingStatus.Active } && ReferenceEquals(request.DataItem, model) &&
                request.ParentBinding.Mode == BindingMode.OneTime &&
                request.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0) &&
                source.IsLiveFilteringRequested == liveFiltering &&
                source.View is ICollectionViewLiveShaping live && live.IsLiveFiltering == liveFiltering,
                $"The {variant} OneTime filter must snapshot the current owner. Requested={source.IsLiveFilteringRequested}.");
            Require(list.Items.Cast<CollectionDraftRow>().Select(row => row.Name).SequenceEqual(names),
                $"The OneTime list must show [{string.Join(", ", names)}].");
        }
    }

    private static void ConfigureLiveFiltering(CollectionViewSource source)
    {
        source.LiveFilteringProperties.Add(nameof(CollectionDraftRow.IsVisible));
        source.Filter += static (_, args) => args.Accepted = args.Item is CollectionDraftRow { IsVisible: true };
    }

    private static void CheckGroup(CollectionViewSource source, string name, CollectionDraftRow expected)
    {
        var group = source.View.Groups?.OfType<CollectionViewGroup>().SingleOrDefault(item => Equals(item.Name, name));
        Require(group is { ItemCount: 1 } && ReferenceEquals(group.Items[0], expected),
            $"The row '{expected.Name}' must belong to group '{name}'.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
