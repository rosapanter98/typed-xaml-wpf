using System.Collections.Specialized;
using System.IO;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using static EquipmentCheckout.Verification.AppSmoke;
using static EquipmentCheckout.Verification.HeadlessWindow;

namespace EquipmentCheckout.Verification;

public sealed partial class Grid37Model
{
    [ObservableProperty] public partial int? Minimum { get; set; }
    [ObservableProperty] public partial int? Maximum { get; set; }
}

public partial class Grid39Probe : UserControl
{
    public Grid39Probe() => InitializeComponent();

    internal static async Task VerifyAsync(string output)
    {
        var model = new Grid37Model { Search = "" };
        var view = new Grid39Probe { DataContext = model };
        using var host = new HeadlessWindow(view, 860, 248);
        var grid = view.Loans;
        grid.SelectedItem = model.Loans[1];
        var resets = 0;
        ((INotifyCollectionChanged)grid.Items).CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset) resets++;
        };
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check("97.00", 0, 1, 2);
        CheckFind("");
        Capture(view, Path.Combine(output, "grid39-before.png"), 860, 248);
        SetText(view.Query, "North Marine");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check("97.00", 0, 1, 2);
        CheckFind("Match in row 1 of 3", model.Loans[0]);
        Require(resets == 0 && grid.SelectedItem == model.Loans[1], "Finding a supplier disturbed the draft.");
        Capture(view, Path.Combine(output, "grid39-find.png"), 860, 248);
        SetText(view.Query, "Dahl");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        CheckFind("Match in row 3 of 3", model.Loans[2]);
        SetText(view.Query, "not found");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        CheckFind("No matches");
        Require(resets == 0 && grid.SelectedItem == model.Loans[1], "Unmatched text disturbed selection.");
        model.Maximum = 2;
        Check("63.00", 0, 1);
        model.Minimum = 2;
        Check("51.00", 0);
        model.Maximum = null;
        Check("85.00", 0, 2);
        model.Minimum = null;
        Check("97.00", 0, 1, 2);
        Console.WriteLine("PASS  Find preserves selection and totals, typed bounds filter the view.");

        void CheckFind(string status, Grid37Loan? expected = null)
        {
            var actual = AutomationProperties.GetItemStatus(grid);
            Require(actual == status, $"Expected Find status '{status}', got '{actual}'.");
            var marked = Descendants<DataGridRow>(grid).Where(row =>
                AdornerLayer.GetAdornerLayer(row)?.GetAdorners(row)?.Any(a => !a.IsHitTestVisible) == true).ToArray();
            Require(expected is null ? marked.Length == 0 : marked.Length == 1 && marked[0].Item == expected,
                $"Expected a non-interactive indicator on the matching row only. Found {marked.Length}.");
        }

        void Check(string total, params int[] indexes)
        {
            Pump();
            Require(grid.Items.Cast<Grid37Loan>().SequenceEqual(indexes.Select(i => model.Loans[i])),
                "The range changed membership or order incorrectly.");
            var header = Descendants<DataGridColumnHeader>(grid).Single(h => h.Column == grid.Columns[5]);
            Require(Descendants<TextBlock>(header).Any(t => t.Text == total && AutomationProperties.GetName(t) == total),
                $"Missing accessible daily total {total}.");
        }
    }
}
