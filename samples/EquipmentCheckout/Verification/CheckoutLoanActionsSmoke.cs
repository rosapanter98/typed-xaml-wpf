using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace EquipmentCheckout.Verification;

public partial class StockLoanActionsProbe : UserControl
{
    public StockLoanActionsProbe() => InitializeComponent();

    private void ClearSearch(object sender, RoutedEventArgs args) => Query.Clear();

    private void RevealSelection(object sender, SelectionChangedEventArgs args)
    {
        if (args.AddedItems.Count > 0)
            Loans.ScrollIntoView(args.AddedItems[args.AddedItems.Count - 1]);
    }

    private void OpenLoan(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton != MouseButton.Left || args.OriginalSource is not DependencyObject origin) return;
        var container = ItemsControl.ContainerFromElement((ItemsControl)sender, origin);
        if (container is DataGridRow { IsEditing: true } || container is not (ListBoxItem or DataGridRow)) return;
        if (container is FrameworkElement { DataContext: LoanResult loan })
            ((LoanSearchDraft)DataContext).Open(loan);
    }
}

public partial class CompiledLoanActionsProbe : UserControl
{
    public CompiledLoanActionsProbe() => InitializeComponent();
}

internal static class CheckoutLoanActionsSmoke
{
    internal static async Task RunAsync(string output)
    {
        Exercise(new StockLoanActionsProbe(), output);
        Exercise(new CompiledLoanActionsProbe(), output);

        var draft = new LoanSearchDraft { Equipment = "Camera" };
        var retired = new List<(string Label, WeakReference Reference)>();
        RetireViews(draft, retired);
        await BindingLifetimeSmoke.RequireCollectedAsync(retired);
        GC.KeepAlive(draft);
        Console.WriteLine("PASS  Loan actions clear text, reveal selections, explain trimmed names and open the clicked loan.");
    }

    // Keep the collections alive while WPF releases the views and drains queued scroll work.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void RetireViews(LoanSearchDraft draft, List<(string, WeakReference)> retired)
    {
        var host = new Border();
        using var window = new HeadlessWindow(host, 440, 430);
        foreach (UserControl view in new UserControl[] { new CompiledLoanSearchProbe(), new CompiledLoanActionsProbe() })
        {
            view.DataContext = draft;
            var list = AppSmoke.Named<ListBox>(view, "Loans");
            for (int cycle = 0; cycle < 3; cycle++)
            {
                host.Child = view;
                host.UpdateLayout();
                HeadlessWindow.Pump();
                Require(view.IsLoaded, "The loan view must load on each visit.");
                if (view is CompiledLoanActionsProbe)
                {
                    var query = AppSmoke.Named<TextBox>(view, "Query");
                    var layer = AppSmoke.Named<AdornerDecorator>(view, "Preview").AdornerLayer;
                    var description = AppSmoke.Named<TextBlock>(view, "Description");
                    Require(layer.GetAdorners(query)?.SelectMany(Descendants<Button>).Count() == 1 &&
                        Equals(description.ToolTip, description.Text),
                        "Reopening a view must restore exactly one clear button and the trimmed tooltip.");
                }

                list.SelectedItem = draft.Results[^(cycle + 1)];
                host.Child = null;
                HeadlessWindow.Pump();
                Require(!view.IsLoaded, "The loan view must unload between visits.");
            }
            retired.Add((view.GetType().Name, new WeakReference(view)));
            retired.Add((view.GetType().Name + " list", new WeakReference(list)));
        }
    }

    private static void Exercise(UserControl view, string output)
    {
        const int width = 440;
        var draft = new LoanSearchDraft { Equipment = "Camera 014" };
        view.DataContext = draft;
        using var window = new HeadlessWindow(view, width, 430);
        var preview = AppSmoke.Named<AdornerDecorator>(view, "Preview");
        var query = AppSmoke.Named<TextBox>(view, "Query");
        var description = AppSmoke.Named<TextBlock>(view, "Description");
        var stock = view as StockLoanActionsProbe;
        AppSmoke.Capture(preview, Path.Combine(output, stock is null ? "compiled-search.png" : "stock-search.png"),
            width, (int)preview.ActualHeight);

        var clear = stock?.Clear ?? preview.AdornerLayer.GetAdorners(query)?.SelectMany(Descendants<Button>).SingleOrDefault()
            ?? throw new InvalidOperationException("The search field has no clear button.");
        var peer = new ButtonAutomationPeer(clear);
        Require(clear.IsVisible && !clear.Focusable && !string.IsNullOrWhiteSpace(peer.GetName()),
            "Clear needs an accessible name and must not take keyboard focus.");
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        HeadlessWindow.Pump();
#if CHECKOUT_DIRECT
        bool expectsWpfBinding = stock is not null;
#else
        const bool expectsWpfBinding = true;
#endif
        Require(query.Text == "" && draft.Equipment == "" &&
            BindingOperations.IsDataBound(query, TextBox.TextProperty) == expectsWpfBinding,
            "Clear must update the draft without losing its binding.");
        if (stock is null) Require(!clear.IsVisible, "An empty field must hide its clear action.");
        draft.Equipment = "Tripod";
        HeadlessWindow.Pump();
        Require(query.Text == "Tripod" && clear.IsVisible, "The field must follow the next edit.");
        query.IsReadOnly = true;
        HeadlessWindow.Pump();
        if (stock is null) Require(!clear.IsVisible, "A read-only field cannot be cleared.");

        CheckToolTip(description, stock is not null);
        var list = AppSmoke.Named<ListBox>(view, "Loans");
        var grid = AppSmoke.Named<DataGrid>(view, "Details");
        var first = draft.Results[0];
        var second = draft.Results[1];
        list.SelectedItem = grid.SelectedItem = first;
        HeadlessWindow.Pump();
        var listItem = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(second);
        var cell = grid.Columns[0].GetCellContent(second);
        DoubleClick(list, Descendants<TextBlock>(listItem).First());
        DoubleClick(grid, cell);
        Require(draft.Opened.Count == 2 && draft.Opened.All(item => ReferenceEquals(item, second)),
            "Each double-click must open the clicked loan once, even when another loan is selected.");
        DoubleClick(list, list);
        DoubleClick(grid, grid);
        DoubleClick(grid, Descendants<DataGridColumnHeader>(grid).First(header => header.Column is not null));
        DoubleClick(grid, cell, MouseButton.Right);
        grid.CurrentCell = new DataGridCellInfo(second, grid.Columns[0]);
        grid.UpdateLayout();
        HeadlessWindow.Pump();
        Require(grid.BeginEdit(), "The loan must enter edit mode.");
        HeadlessWindow.Pump();
        DoubleClick(grid, (TextBox)grid.Columns[0].GetCellContent(second));
        grid.CancelEdit(DataGridEditingUnit.Row);
        Require(draft.Opened.Count == 2, "Headers, whitespace, secondary clicks and editors must not open loans.");

        var last = draft.Results[^1];
        Require(list.ItemContainerGenerator.ContainerFromItem(last) is null, "The last loan must start virtualized.");
        list.SelectedItem = draft.Results[49];
        list.SelectedItem = last;
        HeadlessWindow.Pump();
        var revealed = (ListBoxItem?)list.ItemContainerGenerator.ContainerFromItem(last)
            ?? throw new InvalidOperationException("The selected loan was not realized.");
        var center = revealed.TranslatePoint(new Point(0, revealed.ActualHeight / 2), list);
        Require(revealed.IsSelected && list.ItemContainerGenerator.ContainerFromItem(first) is null &&
            center.Y >= 0 && center.Y < list.ActualHeight,
            "The latest selection must scroll into the viewport.");
        var recycled = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(draft.Results[^2]);
        DoubleClick(list, recycled);
        Require(draft.Opened.Count == 3 && ReferenceEquals(draft.Opened[^1], draft.Results[^2]),
            "A recycled row must open its current loan.");

        list.SelectedItem = first;
        HeadlessWindow.Pump();
        list.SelectedItems.Add(last);
        HeadlessWindow.Pump();
        Require(ReferenceEquals(list.SelectedItem, first) && list.SelectedItems.Count == 2 &&
            list.ItemContainerGenerator.ContainerFromItem(last) is ListBoxItem { IsSelected: true } &&
            list.ItemContainerGenerator.ContainerFromItem(first) is null,
            "Adding another selection must reveal the new loan without dropping the first one.");
    }

    private static void CheckToolTip(TextBlock label, bool stock)
    {
        // Measure the same plain text without a width constraint for the stock reference.
        var reference = new TextBlock { FontSize = label.FontSize, FontFamily = label.FontFamily };
        void Check(bool trimmed)
        {
            HeadlessWindow.Pump();
            reference.Text = label.Text;
            reference.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            bool clipped = reference.DesiredSize.Width > label.ActualWidth;
            Require(clipped == trimmed, "Unexpected label width.");
            if (stock) label.ToolTip = clipped ? label.Text : null;
            Require(Equals(label.ToolTip, trimmed ? label.Text : null), "Only trimmed text should get a tooltip.");
        }

        Check(true);
        label.Text = "Inspection kit";
        Check(false);
        label.Width = 38;
        Check(true);
        label.Width = double.NaN;
        Check(false);
        label.ToolTip = "Existing description";
        label.Width = 38;
        HeadlessWindow.Pump();
        Require(Equals(label.ToolTip, "Existing description"), "Explicit tooltips must win.");
    }

    private static void DoubleClick(Control host, DependencyObject origin, MouseButton button = MouseButton.Left)
    {
        host.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, button)
        {
            RoutedEvent = Control.PreviewMouseDoubleClickEvent,
            Source = origin
        });
        HeadlessWindow.Pump();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void Require(bool accepted, string message)
    {
        if (!accepted) throw new InvalidOperationException(message);
    }
}
