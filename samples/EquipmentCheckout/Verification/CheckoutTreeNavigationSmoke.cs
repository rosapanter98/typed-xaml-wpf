using System.Runtime.CompilerServices;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed class NavigationDraft : ObservableObject
{
    private object? current;

    public object? Current
    {
        get => current;
        set => SetProperty(ref current, value);
    }
}

public partial class CompiledTreeNavigationProbe : UserControl
{
    public CompiledTreeNavigationProbe() => InitializeComponent();
}

internal static class CheckoutTreeNavigationSmoke
{
    internal static async Task RunAsync()
    {
        var draft = new NavigationDraft();
        await BindingLifetimeSmoke.RequireCollectedAsync(Exercise(draft));
        GC.KeepAlive(draft);
        Console.WriteLine("PASS  two-way tree selection matches stock removal and appended history respects manual scrolling");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<(string Label, WeakReference Reference)> Exercise(NavigationDraft draft)
    {
        var leaf = new CheckoutTreeGroup("Camera");
        var cabinet = new CheckoutTreeGroup("Cabinet", leaf);
        var workshop = new CheckoutTreeGroup("Workshop", cabinet);
        var store = new CheckoutTreeGroup("Store", new CheckoutTreeGroup("Sensor"));
        var view = new CompiledTreeNavigationProbe { DataContext = draft };
        var tree = AppSmoke.Named<TreeView>(view, "Equipment");
        tree.ItemsSource = new[] { store, workshop };
        var stock = new StockCheckoutTree { ItemsSource = tree.ItemsSource };
        using var reference = new HeadlessWindow(stock, 410, 300);
        var root = new Border { Child = view };
        using var host = new HeadlessWindow(root, 410, 310);

        Container(tree, store).IsSelected = true;
        Refresh();
        Require(draft.Current == store, "A first selection must reach the initially null model.");
        store.Children.Add(store);
        var absent = new CheckoutTreeGroup("Not in the tree");
        draft.Current = absent;
        Refresh();
        Require(tree.SelectedItem == store && draft.Current == absent && !Container(tree, store).IsExpanded &&
            !Container(tree, workshop).IsExpanded,
            "Searching a cyclic branch for a missing node must preserve selection and restore collapsed branches.");
        draft.Current = leaf;
        Refresh();
        Require(tree.SelectedItem == leaf && Container(tree, workshop).IsExpanded &&
            Container(Container(tree, workshop), cabinet).IsExpanded && !Container(tree, store).IsExpanded,
            "The model must reveal a nested selection and leave other branches collapsed.");
        store.Children.Remove(store);

        // Drive stock WPF to the same selection, then let both trees handle the same removal.
        var branch = Container(stock, workshop);
        branch.IsExpanded = true;
        Refresh();
        var parent = Container(branch, cabinet);
        parent.IsExpanded = true;
        Refresh();
        Container(parent, leaf).IsSelected = true;
        Require(stock.SelectedItem == leaf, "Stock WPF must start from the selected leaf.");
        cabinet.Children.Remove(leaf);
        Refresh();
        Require(stock.SelectedItem != leaf && stock.SelectedItem == tree.SelectedItem && tree.SelectedItem == draft.Current,
            "Removal must publish whichever replacement WPF chooses.");

        draft.Current = workshop;
        Refresh();
        Require(tree.SelectedItem == workshop, "The binding must survive a WPF selection change.");
        draft.Current = null;
        Refresh();
        Require(tree.SelectedItem is null, "Clearing the source must clear the tree.");

        var replacement = new NavigationDraft { Current = store };
        view.DataContext = replacement;
        Refresh();
        Require(tree.SelectedItem == store, "A new source must drive the tree.");
        Container(tree, workshop).IsSelected = true;
        Refresh();
        Require(replacement.Current == workshop && draft.Current is null, "Only the active source receives edits.");

        var viewer = AppSmoke.Named<ScrollViewer>(view, "History");
        var events = AppSmoke.Named<StackPanel>(view, "Events");
        void Append(int count)
        {
            for (var i = 0; i < count; i++)
                events.Children.Add(new TextBlock { Height = 20, Text = "Checkout recorded" });
            Refresh();
        }

        Append(16);
        Require(viewer.ScrollableHeight > 0 && viewer.VerticalOffset == viewer.ScrollableHeight, "Follow the first overflow.");
        viewer.ScrollToVerticalOffset(20);
        Refresh();
        var paused = viewer.VerticalOffset;
        Append(2);
        Require(viewer.VerticalOffset == paused && paused < viewer.ScrollableHeight, "Appending must leave the reader in place.");
        viewer.ScrollToBottom();
        Refresh();
        Append(1);
        Require(viewer.VerticalOffset == viewer.ScrollableHeight, "Returning to the end must resume following.");

        root.Child = null;
        Refresh();
        replacement.Current = store;
        root.Child = view;
        Refresh();
        Require(tree.SelectedItem == store, "Reload must synchronize the latest selection.");
        view.DataContext = draft;
        Refresh();
        return [("tree navigation", new WeakReference(tree)), ("history", new WeakReference(viewer))];

        void Refresh()
        {
            root.UpdateLayout();
            stock.UpdateLayout();
            HeadlessWindow.Pump();
            root.UpdateLayout();
            HeadlessWindow.Pump();
        }
    }

    private static TreeViewItem Container(ItemsControl parent, object item)
        => parent.ItemContainerGenerator.ContainerFromItem(item) as TreeViewItem
            ?? throw new InvalidOperationException("Missing generated tree container.");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
