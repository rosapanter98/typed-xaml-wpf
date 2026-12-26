#if CHECKOUT_VERIFY_GRID35
using System.Collections.ObjectModel;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CommunityToolkit.Mvvm.ComponentModel;
using static EquipmentCheckout.Verification.AppSmoke;
using static EquipmentCheckout.Verification.HeadlessWindow;

namespace EquipmentCheckout.Verification;

public sealed partial class Grid35Model : ObservableObject
{
    [ObservableProperty] public partial string Borrower { get; set; } = "Mia";
    [ObservableProperty] public partial bool IsDirty { get; set; }
    [ObservableProperty] public partial bool? ReturnedFilter { get; set; }

    public ObservableCollection<CheckoutDraft> Loans { get; } =
    [
        new() { Equipment = "Camera", Quantity = 2 },
        new() { Equipment = "Tripod", Quantity = 7, Returned = true },
        new() { Equipment = "Case", Quantity = 3 }
    ];
}

public partial class Grid35Probe : UserControl
{
    public Grid35Probe() => InitializeComponent();

    internal static void Verify()
    {
        var model = new Grid35Model();
        var view = new Grid35Probe { DataContext = model };
        using var host = new HeadlessWindow(view, 540, 240);
        var grid = view.Loans;
        var quantity = grid.Columns[1];
        var header = Descendants<DataGridColumnHeader>(grid).Single(h => h.Column == quantity);

        CheckRows("12 units", 0, 1, 2);
        model.ReturnedFilter = false;
        CheckRows("5 units", 0, 2);
        model.ReturnedFilter = true;
        CheckRows("7 units", 1);
        var row = model.Loans[1];
        CheckQuantity("7 units");
        grid.CurrentCell = new DataGridCellInfo(row, quantity);
        Pump();
        Require(grid.BeginEdit(), "The formatted quantity must be editable.");
        Pump();
        var editor = (TextBox)quantity.GetCellContent(row);
        Require(editor.Text == "7", "The quantity editor must omit the display suffix.");
        SetText(editor, "13");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true) && row.Quantity == 13,
            "The edited quantity must reach the filtered loan.");
        CheckRows("13 units", 1);
        CheckQuantity("13 units");

        row.Quantity = 9;
        CheckRows("9 units", 1);
        CheckQuantity("9 units");
        model.Loans[0].Quantity = 4;
        CheckRows("9 units", 1);
        model.ReturnedFilter = null;
        CheckRows("16 units", 0, 1, 2);

        Require(!model.IsDirty && view.Borrower.Text == "Mia", "The loaded borrower must start clean.");
        SetText(view.Borrower, "Eli");
        Require(model.IsDirty && model.Borrower == "Eli", "Editing the borrower must mark the form dirty.");
        model.IsDirty = false;
        Pump();
        Require(!model.IsDirty && view.Borrower.Text == "Eli", "Saving must keep the edited borrower.");
        SetText(view.Borrower, "Mia");
        Require(model.IsDirty, "The original borrower must differ from the saved value.");
        SetText(view.Borrower, "Eli");
        Require(!model.IsDirty, "Reverting to the saved borrower must clear the dirty flag.");
        Console.WriteLine("PASS  Typed column filters, live totals, formatted copy and form dirty reset.");

        void CheckQuantity(string expected)
        {
            Require(quantity.GetCellContent(row) is TextBlock label && label.Text == expected,
                $"Expected the quantity cell to display {expected}.");
            // Ask WPF for the cell's copy value without writing to the system clipboard.
            Require(quantity.OnCopyingCellClipboardContent(row) is string copied && copied == expected,
                $"Expected the quantity cell to copy {expected}.");
        }

        void CheckRows(string total, params int[] indexes)
        {
            Pump();
            Require(grid.Items.Cast<CheckoutDraft>().SequenceEqual(indexes.Select(i => model.Loans[i])),
                $"Unexpected rows with return filter {model.ReturnedFilter}.");
            Require(Descendants<TextBlock>(header).Any(text => text.Text == total && AutomationProperties.GetName(text) == total),
                $"Expected the quantity header and its accessible name to show {total}.");
        }
    }
}
#endif
