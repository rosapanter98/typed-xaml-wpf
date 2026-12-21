using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;

namespace EquipmentCheckout.Verification;

internal static partial class GridStress
{
    private static void ExerciseLiveEdits(DataGrid grid, ObservableCollection<CheckoutDraft> rows)
    {
        var expected = rows.Select(item => (item.Equipment, item.Borrower)).ToArray();
        var view = (IEditableCollectionView)grid.Items;
        var column = grid.Columns[1];
        bool deferred = column is DataGridTextColumn;
        var original = rows[0].Borrower;
        var first = SelectRow(rows[0]);
        var editor = BeginBorrowerEdit(first);
        for (int burst = 0; burst < 8; burst++)
        {
            expected[0].Borrower = $"Live borrower {burst}";
            AppSmoke.SetText(editor, expected[0].Borrower);
            for (int i = 0; i < 256; i++)
            {
                expected[i].Equipment = $"Live tool {i} revision {burst}";
                rows[i].Equipment = expected[i].Equipment;
            }
            HeadlessWindow.Pump();
            var equipment = deferred ? ((TextBlock)grid.Columns[2].GetCellContent(first)).Text
                : TemplateChild<TextBox>(grid.Columns[2], first).Text;
            Require(view.CurrentEditItem == rows[0] && editor == BorrowerEditor(column, first) &&
                editor.Text == expected[0].Borrower && rows[0].Borrower == (deferred ? original : editor.Text) &&
                equipment == expected[0].Equipment,
                $"Equipment updates disturbed the active borrower edit in burst {burst}.");
            CheckLiveRow(grid, Realized(grid, 1), rows[1]);
        }
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true) && rows[0].Borrower == expected[0].Borrower,
            "The live borrower must survive commit.");
        HeadlessWindow.Pump();
        CheckLiveRow(grid, first, rows[0]);

        // Attach to the already realized row and check the model for both direct and WPF bindings.
        var rule = new RequiredBorrower { ValidationStep = ValidationStep.UpdatedValue };
        first.BindingGroup.ValidationRules.Add(rule);
        AppSmoke.SetText(BeginBorrowerEdit(first), "");
        Require(!grid.CommitEdit(DataGridEditingUnit.Row, true) && view.CurrentEditItem == rows[0] &&
            Validation.GetErrors(first).Any(error => error.RuleInError == rule),
            "A blank borrower must fail row validation and keep the transaction open.");
        HeadlessWindow.Pump();
        expected[0].Borrower = "Corrected borrower";
        AppSmoke.SetText(BeginBorrowerEdit(first), expected[0].Borrower);
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true) && !Validation.GetHasError(first),
            "The corrected borrower must clear validation and commit.");
        first.BindingGroup.ValidationRules.Remove(rule);

        using (grid.Items.DeferRefresh())
        {
            grid.Items.Filter = item => item != rows[0];
            grid.Items.SortDescriptions.Add(new SortDescription(nameof(CheckoutDraft.Equipment), ListSortDirection.Descending));
        }
        var other = SelectRow(rows[^1]);
        Require(grid.Items.Count == rows.Count - 1 && grid.ItemContainerGenerator.ContainerFromItem(rows[0]) is null,
            "The filtered borrower must leave the viewport.");
        AppSmoke.SetText(BeginBorrowerEdit(other), "Cancelled borrower");
        // PropertyChanged writes immediately. A native text column keeps the edit pending.
        if (!deferred) expected[^1].Borrower = "Cancelled borrower";
        Require(rows[^1].Borrower == expected[^1].Borrower && grid.CancelEdit(DataGridEditingUnit.Row) &&
            !view.IsEditingItem, "Cancel must end the live edit.");
        HeadlessWindow.Pump();
        CheckLiveRow(grid, other, rows[^1]);

        using (grid.Items.DeferRefresh())
        {
            grid.Items.Filter = null;
            grid.Items.SortDescriptions.Clear();
        }
        SelectRow(rows[^1]);
        SelectRow(rows[0]);
        Require(grid.Items.Count == rows.Count && grid.SelectedIndex == 0, "Failed to reselect after view reset.");
        for (int i = 0; i < rows.Count; i++)
            if ((rows[i].Equipment, rows[i].Borrower) != expected[i])
                throw new InvalidOperationException($"Unexpected write at source row {i}.");
        Console.WriteLine($"{GridName(grid)}: live edit, validation recovery, cancel and view reset passed.");

        DataGridRow SelectRow(CheckoutDraft item)
        {
            grid.SelectedItem = item;
            grid.ScrollIntoView(item);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            grid.CurrentCell = new DataGridCellInfo(item, column);
            HeadlessWindow.Pump();
            var row = Realized(grid, grid.Items.IndexOf(item));
            CheckLiveRow(grid, row, item);
            return row;
        }

        TextBox BeginBorrowerEdit(DataGridRow row)
        {
            Require(grid.BeginEdit(), $"Cannot edit borrower at row {row.GetIndex()}.");
            HeadlessWindow.Pump();
            var box = BorrowerEditor(column, row);
            CheckRoute(grid, box, TextBox.TextProperty, (CheckoutDraft)row.Item, nameof(CheckoutDraft.Borrower));
            return box;
        }
    }

    private sealed class RequiredBorrower : ValidationRule
    {
        public override ValidationResult Validate(object value, CultureInfo cultureInfo) =>
            ((BindingGroup)value).Items.OfType<CheckoutDraft>().Any(item => string.IsNullOrWhiteSpace(item.Borrower))
                ? new ValidationResult(false, "Enter a borrower.")
                : ValidationResult.ValidResult;
    }
}
