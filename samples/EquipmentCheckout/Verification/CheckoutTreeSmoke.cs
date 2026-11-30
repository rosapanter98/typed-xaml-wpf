using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed class CheckoutTreeGroup(string name, params object[] children) : ObservableObject
{
    private ObservableCollection<object> items = new(children);

    public string Name { get; } = name;

    public ObservableCollection<object> Children
    {
        get => items;
        set => SetProperty(ref items, value);
    }
}

public partial class StockCheckoutTree : TreeView
{
    public StockCheckoutTree() => InitializeComponent();
}

public partial class CompiledCheckoutTree : TreeView
{
    public CompiledCheckoutTree() => InitializeComponent();
}

internal static class CheckoutTreeSmoke
{
    internal static void Run()
    {
        Exercise(new StockCheckoutTree(), "stock", compiled: false);
        Exercise(new CompiledCheckoutTree(), "compiled in the view", compiled: true);

        var merged = new CompiledCheckoutTree();
        merged.Resources.Remove(new DataTemplateKey(typeof(CheckoutTreeGroup)));
        merged.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/EquipmentCheckout;component/Verification/CompiledCheckoutTreeGroups.xaml", UriKind.Relative)
        });
        Exercise(merged, "compiled in a merged dictionary", compiled: true);
        Console.WriteLine("PASS  stock and compiled checkout trees isolate nested edits across expansion and collection replacement");
    }

    private static void Exercise(TreeView tree, string variant, bool compiled)
    {
        var original = new ProbeLeaf { Number = 4 };
        var other = new ProbeLeaf { Number = 8 };
        var subgroup = new CheckoutTreeGroup("Cabinet", original);
        var main = new CheckoutTreeGroup("Workshop", subgroup);
        var alternate = new CheckoutTreeGroup("Store room", other);
        tree.ItemsSource = new[] { main, alternate };
        using var host = new HeadlessWindow(tree, 420, 300);

        var mainItem = FindContainer(tree, main);
        var alternateItem = FindContainer(tree, alternate);
        CheckGroup(mainItem, main, compiled);
        CheckGroup(alternateItem, alternate, compiled);
        Require(!mainItem.IsExpanded && !alternateItem.IsExpanded, "Both roots start collapsed.");

        mainItem.IsExpanded = true;
        Refresh();
        var subgroupItem = FindContainer(mainItem, subgroup);
        CheckGroup(subgroupItem, subgroup, compiled);
        Require(!subgroupItem.IsExpanded, "The next level starts collapsed.");
        subgroupItem.IsExpanded = true;
        alternateItem.IsExpanded = true;
        Refresh();

        var originalItem = FindContainer(subgroupItem, original);
        originalItem.IsSelected = true;
        var originalEditor = FindHeader<TextBox>(originalItem, "Quantity");
        var otherEditor = FindHeader<TextBox>(FindContainer(alternateItem, other), "Quantity");
        Require(ReferenceEquals(tree.SelectedItem, original) && originalEditor.Text == "4" && otherEditor.Text == "8",
            "Selecting the nested checkout shows its own quantity alongside the other branch.");
        AppSmoke.SetText(originalEditor, "6");
        Require(original.Number == 6 && other.Number == 8 && otherEditor.Text == "8",
            "Editing one leaf does not affect the other branch.");

        subgroupItem.IsExpanded = false;
        Refresh();
        var replacement = new ProbeLeaf { Number = 12 };
        subgroup.Children = [replacement];
        Refresh();
        CheckGroup(subgroupItem, subgroup, compiled);
        subgroupItem.IsExpanded = true;
        Refresh();

        var replacementItem = FindContainer(subgroupItem, replacement);
        replacementItem.IsSelected = true;
        var replacementEditor = FindHeader<TextBox>(replacementItem, "Quantity");
        Require(!originalEditor.IsLoaded && !ReferenceEquals(replacementEditor, originalEditor) &&
            ReferenceEquals(tree.SelectedItem, replacement) && replacementEditor.Text == "12",
            "Expanding after replacing the child collection selects a new editor with the current source.");
        AppSmoke.SetText(replacementEditor, "-1");
        Require(replacement.Number == 12 && Validation.GetHasError(replacementEditor),
            "The new leaf rejects an invalid quantity.");
        AppSmoke.SetText(replacementEditor, "15");
        Require(replacement.Number == 15 && !Validation.GetHasError(replacementEditor) &&
            original.Number == 6 && other.Number == 8 && otherEditor.Text == "8",
            "Correcting the quantity clears validation and writes only the current leaf.");
        Console.WriteLine($"{variant}: nested group collections and leaf selection updated, source quantities={original.Number}/{other.Number}/{replacement.Number}");

        void Refresh()
        {
            tree.UpdateLayout();
            HeadlessWindow.Pump();
        }
    }

    private static void CheckGroup(TreeViewItem container, CheckoutTreeGroup group, bool compiled)
    {
        var binding = BindingOperations.GetBindingExpression(container, ItemsControl.ItemsSourceProperty);
        Require(ReferenceEquals(container.ItemsSource, group.Children) &&
            binding is { Status: BindingStatus.Active } &&
            binding.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0) &&
            FindHeader<TextBlock>(container, "GroupName").Text == group.Name,
            $"The '{group.Name}' container receives its own header and child collection.");
    }

    private static TreeViewItem FindContainer(ItemsControl parent, object item)
        => parent.ItemContainerGenerator.ContainerFromItem(item) as TreeViewItem
            ?? throw new InvalidOperationException("The expanded item did not generate a TreeViewItem.");

    private static T FindHeader<T>(DependencyObject element, string name) where T : FrameworkElement
    {
        var pending = new Queue<DependencyObject>();
        pending.Enqueue(element);
        while (pending.TryDequeue(out var node))
        {
            if (node is T match && match.Name == name)
                return match;
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
                pending.Enqueue(VisualTreeHelper.GetChild(node, index));
        }
        throw new InvalidOperationException($"The generated header did not contain '{name}'.");
    }

    private static void Require(bool accepted, string message)
    {
        if (!accepted)
            throw new InvalidOperationException(message);
    }
}
