using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using EquipmentCheckout.Data;
using EquipmentCheckout.Views;

namespace EquipmentCheckout.Verification;

internal static class LoanBrowserSmoke
{
#if CHECKOUT_VERIFY_COMPONENTS
    internal static void Measure()
    {
        Open(128); // Warm up resources and templates.
        Open(4096);

        static void Open(int count)
        {
            var rows = CreateRows(count);
            var bytes = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            var view = new LoanBrowser(rows);
            using var host = new HeadlessWindow(view, 1080, 440);
            var elapsed = Stopwatch.GetElapsedTime(start);
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;

            var list = view.Returns;
            var realized = CheckoutInventorySmoke.CountItems(list);
            AppSmoke.Require(list.Items.Count == count && list.Items.Groups?.Count == 64 && realized > 0,
                "All returns should be grouped, with visible rows.");
            if (count <= 128) return;
            Console.WriteLine(FormattableString.Invariant(
                $"Loan browser {count} rows {elapsed.TotalMilliseconds:F2} ms {bytes} B {realized} realized"));

            if (VirtualizingPanel.GetIsVirtualizingWhenGrouping(list))
                AppSmoke.Require(realized < count / 4, "Opening the grouped list should realize only nearby rows.");
            var selected = list.Items[count / 2];
            list.SelectedItem = selected;
            foreach (var index in new[] { count - 1, 0, count / 2 })
            {
                var row = list.Items[index];
                list.ScrollIntoView(row);
                list.UpdateLayout();
                HeadlessWindow.Pump();
                AppSmoke.Require(list.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item &&
                    ReferenceEquals(item.DataContext, row) && item.IsSelected == ReferenceEquals(row, selected),
                    $"Incorrect return after scrolling to {index}.");
                if (VirtualizingPanel.GetIsVirtualizingWhenGrouping(list))
                    AppSmoke.Require(CheckoutInventorySmoke.CountItems(list) < count / 4,
                        "Jumping between groups must not realize the entire list.");
            }
            AppSmoke.SetText(view.Query, "Meter 00001");
            AppSmoke.Require(view.Loans.Items.Count == 1 && list.Items.Count == count &&
                ReferenceEquals(list.SelectedItem, selected), "Search should preserve the grouped selection.");
        }
    }

    internal static void MeasureScrolling()
    {
        var rows = CreateRows(4096);
        var browser = new LoanBrowser(rows);
        using (new HeadlessWindow(browser, 1080, 440))
            Scroll("browser", browser.Loans);
#if CHECKOUT_CONTROLS_27
        var model = new CheckoutViewModel(new CheckoutRepository(new()));
        model.ApplyRows(rows.ToList());
        var workspace = new LoanWorkspace(model);
        using (new HeadlessWindow(workspace, 1080, 540))
            Scroll("workspace", workspace.Loans);
#endif

        static void Scroll(string name, DataGrid grid)
        {
            var panel = BindingSmoke.FindChild<DataGridRowsPresenter>(grid)
                ?? throw new InvalidOperationException("Missing loan rows.");
            var selected = grid.Items[16];
            grid.SelectedIndex = 16;
            HeadlessWindow.Pump();
            for (int pass = 0; pass <= 5; pass++)
            {
                foreach (bool jump in new[] { false, true })
                {
                    // A return from the last distant jump does not belong in the one-row timings.
                    MoveTo(0);
                    CheckRow(0);
                    long bytes = 0;
                    var elapsed = TimeSpan.Zero;
                    int peak = 0;
                    for (int i = 1; i <= 64; i++)
                    {
                        int index = jump ? i * 137 % (grid.Items.Count - 32) : Math.Min(i, 64 - i);
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        long start = Stopwatch.GetTimestamp();
                        MoveTo(index);
                        elapsed += Stopwatch.GetElapsedTime(start);
                        bytes += GC.GetAllocatedBytesForCurrentThread() - before;

                        peak = Math.Max(peak, VisualTreeHelper.GetChildrenCount(panel));
                        AppSmoke.Require(panel.VerticalOffset == index, $"Wrong {name} offset for row {index}.");
                        CheckRow(index);
                    }
                    if (pass > 0)
                        Console.WriteLine(FormattableString.Invariant(
                            $"Scroll view={name} pass={pass} jump={jump} peak={peak} ms={elapsed.TotalMilliseconds:F3} bytes={bytes}"));
                }
            }

            // Exercise both boundaries and bring the original selection back into view.
            foreach (int index in new[] { grid.Items.Count - 1, 0, 16 })
            {
                grid.ScrollIntoView(grid.Items[index]);
                grid.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                CheckRow(index);
            }

            void MoveTo(int index)
            {
                panel.SetVerticalOffset(index);
                grid.UpdateLayout();
                // Include WPF's background work for rows just outside the viewport.
                grid.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            }

            void CheckRow(int index)
            {
                var loan = (Checkout)grid.Items[index];
                AppSmoke.Require(grid.ItemContainerGenerator.ContainerFromIndex(index) is DataGridRow row &&
                    ReferenceEquals(row.Item, loan) && ReferenceEquals(grid.SelectedItem, selected) &&
                    row.IsSelected == ReferenceEquals(loan, selected) &&
                    grid.Columns[0].GetCellContent(row) is TextBlock cell && cell.Text == loan.Equipment,
                    $"Wrong {name} loan or selection after scrolling to {index}.");
            }
        }
    }

    private static ObservableCollection<Checkout> CreateRows(int count) =>
        new(Enumerable.Range(0, count).Select(i =>
            new Checkout(i + 1, $"Meter {i:D5}", $"Borrower {i % 64:D2}", 1, true)));
#endif

    internal static void Verify(IEnumerable<Checkout> records, string output)
    {
        var rows = new ObservableCollection<Checkout>(records);
        var view = new LoanBrowser(rows);
        var model = (LoanBrowserModel)view.DataContext;
        using var host = new HeadlessWindow(view, 1080, 440);
        var stock = new CollectionViewSource { Source = rows };
        stock.SortDescriptions.Add(new SortDescription(nameof(Checkout.Equipment), ListSortDirection.Ascending));
        var defaultView = CollectionViewSource.GetDefaultView(rows);

        static void Check(bool pass, string reason)
        {
            if (!pass) throw new InvalidOperationException(reason);
        }
        void Search(string query)
        {
            AppSmoke.SetText(view.Query, query);
            stock.View.Filter = item => item is Checkout row &&
                (row.Equipment.Contains(query.Trim(), StringComparison.CurrentCultureIgnoreCase) ||
                 row.Borrower.Contains(query.Trim(), StringComparison.CurrentCultureIgnoreCase));
            Check(model.Search == query && view.Loans.Items.Cast<Checkout>().SequenceEqual(stock.View.Cast<Checkout>()),
                "Search and sort should match an independent WPF CollectionViewSource.");
            var returned = rows.Where(r => r.Returned).ToArray();
            Check(view.Returns.Items.Count == returned.Length && returned.All(view.Returns.Items.Contains) &&
                  view.Returns.Items.Groups?.Count == returned.Select(r => r.Borrower).Distinct().Count() &&
                  defaultView.Filter is null && defaultView.SortDescriptions.Count == 0 && defaultView.GroupDescriptions.Count == 0,
                "The grouped list and the default view should be independent of the search.");
        }
        void Message(string? expected)
        {
            HeadlessWindow.Pump();
            var messages = AdornerLayer.GetAdornerLayer(view.Loans)?.GetAdorners(view.Loans)?
                .Where(a => a.IsVisible && !a.IsHitTestVisible && VisualTreeHelper.GetChildrenCount(a) == 1)
                .Select(a => VisualTreeHelper.GetChild(a, 0)).OfType<TextBlock>().ToArray() ?? [];
            Check(expected is null ? messages.Length == 0 : messages.Length == 1 && messages[0].Text == expected,
                $"Expected one visible message for '{expected}', got {string.Join(", ", messages.Select(t => t.Text))}.");
        }

        Search("");
        Message(null);
        AppSmoke.Capture(view, Path.Combine(output, "collections.png"), 1080, 440);
        var first = rows[0];
        view.Loans.SelectedItem = first;
        Search("  " + first.Borrower.ToUpperInvariant() + "  ");
        Check(ReferenceEquals(view.Loans.SelectedItem, first), "Keep selected matching item.");
        AppSmoke.Capture(view, Path.Combine(output, "collections-search.png"), 1080, 440);
        Search("no such loan 8241");
        Message("No matching checkouts");
        model.IsLoading = true;
        Message("Loading checkouts…");
        model.IsLoading = false;
        Message("No matching checkouts");
        var added = new Checkout(-1, "No such loan 8241", "Example borrower", 1, true);
        rows.Add(added);
        Message(null);
        Check(view.Loans.Items.Count == 1 && view.Returns.Items.Contains(added), "A new row belongs in both views.");
        rows.Remove(added);
        Message("No matching checkouts");
        Search(first.Equipment);
        Message(null);
        Console.WriteLine("PASS  Independent search, sorting, grouping, selection and loading states match WPF.");
    }
}
