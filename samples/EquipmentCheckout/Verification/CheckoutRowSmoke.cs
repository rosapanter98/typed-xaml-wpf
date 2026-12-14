using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EquipmentCheckout.Data;
using EquipmentCheckout.Views;

namespace EquipmentCheckout.Verification;

public partial class CheckoutListView : UserControl
{
    public CheckoutListView() => InitializeComponent();
}

public partial class CheckoutDetailView : UserControl
{
    public CheckoutDetailView() => InitializeComponent();
}

internal static class CheckoutRowSmoke
{
    internal static async Task RunAsync(CheckoutRepository repository, string output)
    {
        var original = new CheckoutViewModel(repository);
        var replacement = new CheckoutViewModel(repository);
        for (int i = 0; i < 64; i++)
            original.Checkouts.Add(new Checkout(i, $"Camera {i + 1}", $"Borrower {i + 1}", i + 1, i % 2 != 0));
        replacement.Checkouts.Add(new Checkout(100, "Survey laser", "Ada", 2, false));

        await BindingLifetimeSmoke.RequireCollectedAsync(Exercise(original, replacement, output));
        GC.KeepAlive(original);
        GC.KeepAlive(replacement);
        Console.WriteLine("PASS  shared checkout row matches the stock dashboard, recycles and follows the selected record");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<(string Label, WeakReference Reference)> Exercise(
        CheckoutViewModel model, CheckoutViewModel replacement, string output)
    {
        var list = new CheckoutListView { DataContext = model };
        var detail = new CheckoutDetailView { DataContext = model };
        var rows = list.Rows;
        VirtualizingPanel.SetCacheLength(rows, new VirtualizationCacheLength(0));
        using var listHost = new HeadlessWindow(list, 420, 180);
        var sharedCard = Card(detail);
        using var detailHost = new HeadlessWindow(sharedCard, 420, 64);
        rows.SelectedIndex = 0;
        HeadlessWindow.Pump();
        var first = model.Checkouts[0];
        Require(model.Selection == first && ReferenceEquals(detail.Selected.Content, first), "List selection must reach details.");
        CheckRow(detail, first);

        // Compare the shared row with the dashboard's existing inline WPF template.
        var stock = Card(new ContentControl { Content = first, ContentTemplate = new Dashboard(true).CheckoutList.ItemTemplate });
        using var stockHost = new HeadlessWindow(stock, 420, 64);
        var before = AppSmoke.Capture(stock, Path.Combine(output, "stock-row.png"), 420, 64);
        var after = AppSmoke.Capture(sharedCard, Path.Combine(output, "shared-row.png"), 420, 64);
        Require(before.AsSpan().SequenceEqual(after), "Shared and inline templates must render identical pixels.");

        var containers = model.Checkouts.Select(item => rows.ItemContainerGenerator.ContainerFromItem(item))
            .OfType<ListBoxItem>().ToDictionary(item => item, item => item.DataContext);
        bool recycled = false;
        foreach (var offset in new[] { 1, 14, 6 })
        {
            rows.ScrollIntoView(model.Checkouts[^offset]);
            rows.UpdateLayout();
            HeadlessWindow.Pump();
            foreach (var (container, previous) in containers)
            {
                if (container.DataContext is not Checkout current ||
                    rows.ItemContainerGenerator.ContainerFromItem(current) != container) continue;
                CheckRow(container, current);
                recycled |= !ReferenceEquals(current, previous);
            }
            if (recycled) break;
        }
        Require(recycled, "Scrolling must reuse an original row container.");
        CheckRow(detail, first);
        model.Selection = model.Checkouts[^1];
        HeadlessWindow.Pump();
        Require(ReferenceEquals(rows.SelectedItem, model.Selection), "Model selection must update the list.");
        CheckRow(detail, model.Selection);

        list.DataContext = detail.DataContext = replacement;
        HeadlessWindow.Pump();
        rows.SelectedIndex = 0;
        model.Selection = first;
        HeadlessWindow.Pump();
        Require(replacement.Selection == replacement.Checkouts[0], "The replacement model must own selection.");
        CheckRow(detail, replacement.Checkouts[0]);
        return [("checkout list", new WeakReference(list)), ("checkout details", new WeakReference(detail))];
    }

    private static Border Card(Control content)
    {
        content.FontSize = 15;
        content.Foreground = (Brush)Application.Current.FindResource("MainText");
        return new Border { Background = Brushes.White, Padding = new Thickness(12, 8, 12, 8), Child = content };
    }

    private static void CheckRow(FrameworkElement host, Checkout row)
    {
        var grid = BindingSmoke.FindChild<Grid>(host);
        Require(grid is not null && ReferenceEquals(grid.DataContext, row) && grid.Children.OfType<StackPanel>()
            .SelectMany(panel => panel.Children.OfType<TextBlock>()).Select(text => text.Text)
            .SequenceEqual([row.Equipment, row.Borrower, row.Status, row.QuantityLabel]),
            $"A shared row must show the four fields for checkout {row.Id}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
