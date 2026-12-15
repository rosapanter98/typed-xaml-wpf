using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using EquipmentCheckout.Data;

namespace EquipmentCheckout.Verification;

public sealed partial class LoanSelectionModel : ObservableObject
{
    public ObservableCollection<EditableLoan> Rows { get; } =
    [
        new(new Checkout(1, "Tripod", "Liv", 1, false)),
        new(new Checkout(2, "Camera", "Jon", 1, false))
    ];

    public ObservableCollection<EditableLoan> Selection { get; } = [];

    [ObservableProperty]
    public partial bool ShowSummary { get; set; }
}

// The companion file supplies the view class without relying on its namespace or folder.
public partial class CompactSelectionProbe : UserControl
{
    public CompactSelectionProbe() => InitializeComponent();

    internal static void Verify()
    {
        var model = new LoanSelectionModel();
        var view = new CompactSelectionProbe { DataContext = model };
        using var host = new HeadlessWindow(view, 480, 360);

        view.Loans.SelectedItems.Add(model.Rows[0]);
        Check(model.Rows[0]);
        model.ShowSummary = true;
        Check(model.Rows[0]);
        view.Details.SelectedItems.Add(model.Rows[1]);
        Check(model.Rows[0], model.Rows[1]);
        model.Selection.RemoveAt(0);
        Check(model.Rows[1]);
        model.ShowSummary = false;
        Check(model.Rows[1]);
        Console.WriteLine("PASS  Inferred view, synchronized selection and deferred summary.");

        void Check(params EditableLoan[] rows)
        {
            HeadlessWindow.Pump();
            view.UpdateLayout();
            HeadlessWindow.Pump();
            if (!model.Selection.SequenceEqual(rows) || !view.Loans.SelectedItems.Cast<EditableLoan>().SequenceEqual(rows) ||
                !view.Details.SelectedItems.Cast<EditableLoan>().SequenceEqual(rows))
                throw new InvalidOperationException("List, grid and selected loans diverged.");
            var labels = Labels(view.Summary).ToArray();
            if (model.ShowSummary ? !labels.SequenceEqual(rows.Select(row => row.Equipment)) : labels.Length != 0)
                throw new InvalidOperationException("The mounted summary does not match the selected loans.");
        }

        static IEnumerable<string> Labels(DependencyObject parent)
        {
            if (parent is TextBlock text) yield return text.Text;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                foreach (var label in Labels(VisualTreeHelper.GetChild(parent, i))) yield return label;
        }
    }
}
