#if CHECKOUT_VERIFY_GRID34
using System.Collections.ObjectModel;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using static EquipmentCheckout.Verification.AppSmoke;

namespace EquipmentCheckout.Verification;

public sealed partial class GridQueryModel34 : ObservableObject
{
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial string EquipmentFilter { get; set; } = "";
    [ObservableProperty] public partial string BorrowerFilter { get; set; } = "";

    public ObservableCollection<CheckoutDraft> Loans { get; } =
    [
        new() { Equipment = "Tripod", Borrower = "Mia" },
        new() { Equipment = "Camera", Borrower = "Eli" },
        new() { Equipment = "Camera", Borrower = "Sam" },
        new() { Equipment = "Case", Borrower = "Sam" }
    ];
}

public partial class GridQuery34 : UserControl
{
    public GridQuery34() => InitializeComponent();

    internal static void Verify()
    {
        var model = new GridQueryModel34();
        var view = new GridQuery34 { DataContext = model };
        using var host = new HeadlessWindow(view, 680, 300);
        var grid = view.Loans;
        var rows = model.Loans;

        Check(2, 1, 3, 0);
        model.Search = "  sAM  ";
        Check(2, 3);
        var filtered = (System.ComponentModel.ICollectionView)grid.ItemsSource;
        var active = filtered.Filter;
        model.Search = "sAM";
        Check(2, 3);
        Require(active is not null && ReferenceEquals(active, filtered.Filter),
            "Whitespace alone must not force a new search over every row.");
        model.EquipmentFilter = "amE";
        Check(2);
        active = filtered.Filter;
        model.EquipmentFilter = "  amE ";
        Check(2);
        Require(ReferenceEquals(active, filtered.Filter),
            "Equivalent column terms must keep the current view filter.");
        model.Search = "";
        model.BorrowerFilter = "li";
        Check(1);
        rows[2].Borrower = "Liam";
        Check(2, 1);
        var original = CollectionViewSource.GetDefaultView(rows);
        Require(original.Filter is null && original.SortDescriptions.Count == 0 && original.Cast<object>().SequenceEqual(rows),
            "A per-column filter changed the shared default view.");

        var editor = Begin(rows[1], 2);
        SetText(editor, "not a number");
        Require(!grid.CommitEdit(DataGridEditingUnit.Cell, true) && rows[1].Quantity == 1,
            "An invalid number must leave the cell in edit mode.");
        HeadlessWindow.Pump();
        Require(Validation.GetHasError(editor) && editor.ToolTip is not null &&
            !string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(editor)),
            "A failed conversion must expose the error on the active editor.");
        SetText(editor, "0");
        Require(!grid.CommitEdit(DataGridEditingUnit.Row, true) && rows[1].Quantity == 1,
            "A rejected quantity must keep the draft unchanged.");
        HeadlessWindow.Pump();
        var invalid = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(rows[1]);
        Require(Validation.GetHasError(invalid) && invalid.ToolTip?.ToString()?.Contains("1 to 99") == true &&
            AutomationProperties.GetHelpText(invalid).Contains("1 to 99"),
            "The rejected row must keep the error visible after WPF closes the editor.");

        // No refresh during a failed commit. Only the latest set of filters should run after recovery.
        model.EquipmentFilter = "tripod";
        model.BorrowerFilter = "";
        model.Search = "no match";
        model.Search = "mia";
        Check(2, 1);
        SetText(Begin(rows[1], 2), "5");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true) && rows[1].Quantity == 5,
            "A corrected edit must reach the original row before filtering.");
        Check(0);
        var next = Begin(rows[0], 2);
        Require(!Validation.GetHasError(next) && next.ToolTip is null && string.IsNullOrEmpty(AutomationProperties.GetHelpText(next)),
            "Recycling must not carry validation state into the next editor.");
        model.EquipmentFilter = "";
        model.Search = "";
        Check(0);
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "Cancel must complete before applying a pending filter.");
        Check(2, 1, 3, 0);

        var replacement = new GridQueryModel34 { BorrowerFilter = "eli" };
        view.DataContext = replacement;
        rows = replacement.Loans;
        Check(1);
        model.Search = "camera";
        Check(1);
        Console.WriteLine("PASS  Independent column filters, multi-column sort, validation messages and deferred refresh.");

        TextBox Begin(CheckoutDraft row, int column)
        {
            grid.CurrentCell = new DataGridCellInfo(row, grid.Columns[column]);
            HeadlessWindow.Pump();
            Require(grid.BeginEdit(), "The grid refused to enter edit mode.");
            HeadlessWindow.Pump();
            return (TextBox)grid.Columns[column].GetCellContent(row);
        }

        void Check(params int[] expected)
        {
            HeadlessWindow.Pump();
            var actual = grid.Items.Cast<CheckoutDraft>().Select(row => rows.IndexOf(row)).ToArray();
            Require(actual.SequenceEqual(expected),
                $"Expected rows [{string.Join(",", expected)}], got [{string.Join(",", actual)}].");
        }
    }
}
#endif
