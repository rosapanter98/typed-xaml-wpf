#if CHECKOUT_VERIFY_COMPONENTS
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace EquipmentCheckout.Verification;

public partial class GridStressLight : DataGrid
{
    public GridStressLight() => InitializeComponent();
}

internal static partial class GridStress
{
    private static void CheckLightEdits(DataGrid grid, ObservableCollection<CheckoutDraft> rows)
    {
        var first = rows[0];
        grid.CurrentCell = new DataGridCellInfo(first, grid.Columns[0]);
        HeadlessWindow.Pump();
        Require(!grid.BeginEdit(), "The equipment label must stay read-only.");
        CheckDisplay(0);

        var original = first.Borrower;
        var borrower = (TextBox)Begin(0, 1);
        Require(borrower.Text == original, "The borrower editor must start with the displayed value.");
        // The hidden-scrollbar template must still follow touch settings on the editor.
        if (borrower.Template.FindName("PART_ContentHost", borrower) is ScrollViewer host)
        {
            var panning = ScrollViewer.GetPanningMode(borrower);
            var changed = panning == PanningMode.HorizontalOnly ? PanningMode.Both : PanningMode.HorizontalOnly;
            ScrollViewer.SetPanningMode(borrower, changed);
            HeadlessWindow.Pump();
            Require(host.PanningMode == changed, "The text editor lost its touch scrolling behavior.");
            borrower.ClearValue(ScrollViewer.PanningModeProperty);
        }
        // Exercise the actual editing surface without sending input or touching the OS clipboard.
        var longName = new string('W', 160);
        AppSmoke.SetText(borrower, longName);
        borrower.CaretIndex = longName.Length;
        borrower.ScrollToHorizontalOffset(borrower.ExtentWidth);
        HeadlessWindow.Pump();
        Require(borrower.HorizontalOffset > 0 && borrower.CaretIndex == longName.Length,
            "The editor must scroll to the end of a long value.");
        borrower.ScrollToHorizontalOffset(0);
        HeadlessWindow.Pump();
        Require(borrower.HorizontalOffset == 0, "The editor must scroll back to the beginning.");
        borrower.SelectAll();
        borrower.SelectedText = "Replacement";
        Require(borrower.Undo() && borrower.Text == longName && borrower.Redo() && borrower.Text == "Replacement",
            "Single-line edits must preserve native selection, undo and redo.");
        AppSmoke.SetText(borrower, "Pending borrower");
        first.Equipment = "Live tool";
        HeadlessWindow.Pump();
        CheckDisplay(0, borrower);
        Require(first.Borrower == original && borrower.Text == "Pending borrower",
            "An equipment update must preserve the pending borrower without writing it.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "Cannot cancel the pending borrower.");
        HeadlessWindow.Pump();
        Require(first.Borrower == original, "Cancel wrote the pending borrower.");
        CheckDisplay(0);

        AppSmoke.SetText((TextBox)Begin(0, 1), "Saved borrower");
        Commit();
        Require(first.Borrower == "Saved borrower", "The borrower edit did not reach its row.");

        var textColumn = grid.Columns[1];
        Require((string?)textColumn.OnCopyingCellClipboardContent(first) == first.Borrower, "Copy returned the wrong borrower.");
        textColumn.OnPastingCellClipboardContent(first, "Pasted borrower");
        HeadlessWindow.Pump();
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true) && first.Borrower == "Pasted borrower",
            "A clipboard paste must update the intended borrower.");
        HeadlessWindow.Pump();
        CheckDisplay(0);

        var quantity = (TextBox)Begin(0, 3);
        int before = first.Quantity;
        AppSmoke.SetText(quantity, "invalid");
        Require(!grid.CommitEdit(DataGridEditingUnit.Row, true) && Validation.GetHasError(quantity) &&
            first.Quantity == before, "A conversion error must block commit without changing quantity.");

        // Conversion errors keep the editor open. A setter exception fails the row commit.
        AppSmoke.SetText(quantity, "100");
        Require(!grid.CommitEdit(DataGridEditingUnit.Row, true), "A rejected quantity must block row commit.");
        HeadlessWindow.Pump();
        Require(first.Quantity == before && Validation.GetHasError(Realized(grid, 0)),
            "A rejected quantity must preserve the old value and mark the row invalid.");
        quantity = (TextBox)Begin(0, 3);
        AppSmoke.SetText(quantity, "42");
        Commit();
        Require(first.Quantity == 42 && !Validation.GetHasError(Realized(grid, 0)),
            "Correcting the quantity must clear validation and save the value.");

        bool returned = !first.Returned;
        var check = (CheckBox)Begin(0, 4);
        check.SetCurrentValue(CheckBox.IsCheckedProperty, returned);
        Commit();
        Require(first.Returned == returned, "The checkbox did not update the return state.");
        CheckDisplay(0);

        Scroll(rows[^1]);
        Require(grid.ItemContainerGenerator.ContainerFromItem(first) is null, "The first row must leave the viewport.");
        first.Equipment = "Offscreen tool";
        HeadlessWindow.Pump();
        CheckDisplay(rows.Count - HotRows);
        AppSmoke.SetText((TextBox)Begin(rows.Count - 1, 2), "Renamed tool");
        Commit();
        Require(rows[^1].Equipment == "Renamed tool" && first.Equipment == "Offscreen tool",
            "The recycled equipment editor must write only to its current row.");
        CheckDisplay(rows.Count - HotRows);
        Scroll(first);
        CheckDisplay(0);

        FrameworkElement Begin(int index, int column)
        {
            grid.CurrentCell = new DataGridCellInfo(rows[index], grid.Columns[column]);
            HeadlessWindow.Pump();
            Require(grid.BeginEdit(), $"Cannot edit row {index}, column {column}.");
            HeadlessWindow.Pump();
            return grid.Columns[column].GetCellContent(Realized(grid, index));
        }

        void Commit()
        {
            Require(grid.CommitEdit(DataGridEditingUnit.Row, true), $"Cannot commit {grid.CurrentColumn.Header}.");
            HeadlessWindow.Pump();
        }

        void Scroll(CheckoutDraft item)
        {
            grid.ScrollIntoView(item);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
        }

        void CheckDisplay(int start, TextBox? activeBorrower = null)
        {
            for (int i = start; i < start + HotRows; i++)
            {
                var row = Realized(grid, i);
                var item = rows[i];
                var name = grid.Columns[1].GetCellContent(row);
                Require(row.Item == item &&
                    grid.Columns[0].GetCellContent(row) is TextBlock label && label.Text == item.Equipment &&
                    (i == start && activeBorrower != null ? name == activeBorrower :
                        name is TextBlock text && text.Text == item.Borrower) &&
                    grid.Columns[2].GetCellContent(row) is TextBlock tool && tool.Text == item.Equipment &&
                    grid.Columns[3].GetCellContent(row) is TextBlock count && count.Text == item.Quantity.ToString() &&
                    grid.Columns[4].GetCellContent(row) is CheckBox box && box.IsChecked == item.Returned,
                    $"Stale display or unexpected editor in row {i}.");
            }
        }
    }
}
#endif
