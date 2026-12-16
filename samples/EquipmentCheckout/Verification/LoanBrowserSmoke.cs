using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using EquipmentCheckout.Data;
using EquipmentCheckout.Views;

namespace EquipmentCheckout.Verification;

internal static class LoanBrowserSmoke
{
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
