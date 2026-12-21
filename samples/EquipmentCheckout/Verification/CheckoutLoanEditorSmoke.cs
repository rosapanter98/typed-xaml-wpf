using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using EquipmentCheckout.Data;

namespace EquipmentCheckout.Verification;

public partial class CompactLoanEditorProbe : UserControl
{
    public CompactLoanEditorProbe() => InitializeComponent();
}

public sealed partial class EditableLoan(Checkout loan) : ObservableObject
{
    public string Equipment => loan.Equipment;

    [ObservableProperty]
    public partial string Borrower { get; set; } = loan.Borrower;

    [ObservableProperty]
    public partial bool Returned { get; set; } = loan.Returned;
}

public sealed class LoanEditorModel(List<EditableLoan> loans) : ObservableObject
{
    public List<EditableLoan> Loans { get; } = loans;
}

internal static class CheckoutLoanEditorSmoke
{
    internal static async Task RunAsync(string output)
    {
        var path = Path.Combine(output, "edit-loans.sqlite");
        var repository = CheckoutRepository.ForSqlite(path);
        await repository.InitializeAsync();
        var before = await repository.ListAsync();
        var original = before[0];
        var expected = original with { Borrower = "New borrower", Returned = !original.Returned };
        var stock = Exercise(new DataGrid
        {
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            Columns =
            {
                new DataGridTextColumn { Binding = new Binding("Equipment") { Mode = BindingMode.OneWay }, IsReadOnly = true },
                new DataGridTextColumn { Binding = new Binding("Borrower") },
                new DataGridCheckBoxColumn { Binding = new Binding("Returned") }
            }
        }, original);
        var probe = new CompactLoanEditorProbe();
        var typed = Exercise(probe.LoansGrid, original, probe);
        Require(stock.Loan == expected && typed.Loan == stock.Loan, "Compact and stock edits must change the same two values.");
        Require(typed.Tab == stock.Tab, $"Tab behavior differs. Stock {stock.Tab}, compact {typed.Tab}.");
        await repository.SaveAsync(typed.Loan);
        var after = await CheckoutRepository.ForSqlite(path).ListAsync();
        Require(after.SequenceEqual(before.Select(row => row.Id == original.Id ? expected : row)),
            "Reopening the database must show exactly one updated loan.");
        Console.WriteLine("PASS  Editable compact columns match WPF and persist only the intended loan.");
    }

    private readonly record struct TabState(bool Handled, int Column, bool IsEditing);

    private static (Checkout Loan, TabState Tab) Exercise(DataGrid grid, Checkout original, UserControl? owner = null)
    {
        var loan = new EditableLoan(original);
        var rows = Enumerable.Range(0, 150).Select(i => new EditableLoan(original with
            { Equipment = $"Tool {i}", Borrower = $"Other {i}" })).ToList();
        rows.Insert(0, loan);
        var model = new LoanEditorModel(rows);
        // A direct binder belongs to the view. Exercise the grid in its original namescope.
        if (owner is null)
            grid.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(LoanEditorModel.Loans)));
        FrameworkElement root = owner is null ? grid : owner;
        root.DataContext = model;
        grid.RowValidationRules.Add(new BorrowerRule());
        using var host = new HeadlessWindow(root, 500, 196);
        Require(ReferenceEquals(grid.ItemsSource, model.Loans), "The grid must display the model's own loan list.");
        Select(0);
        Require(!grid.BeginEdit(), "The equipment column must stay read-only.");
        Select(1);
        grid.IsReadOnly = true;
        Require(!grid.BeginEdit(), "A read-only grid must override the column.");
        grid.IsReadOnly = false;

        var editor = EditBorrower();
        AppSmoke.SetText(editor, "Discard this");
        Press(editor, Key.Escape);
        Require(loan.Borrower == original.Borrower && grid.Columns[1].GetCellContent(loan) is TextBlock,
            "Escape must discard the current cell.");
        editor = EditBorrower();
        AppSmoke.SetText(editor, "");
        Require(!grid.CommitEdit(DataGridEditingUnit.Row, true), "A blank borrower must fail row validation.");
        editor = grid.Columns[1].GetCellContent(loan) as TextBox ?? EditBorrower();
        AppSmoke.SetText(editor, "New borrower");
        // A hidden HWND cannot own keyboard focus. Capture what WPF did before
        // explicitly moving to the checkbox if the host could not move focus.
        var handled = Press(editor, Key.Tab);
        var tab = new TabState(handled, grid.Columns.IndexOf(grid.CurrentColumn),
            grid.Columns[1].GetCellContent(loan) is TextBox);
        if (grid.CurrentColumn == grid.Columns[1])
            Require(grid.CommitEdit(DataGridEditingUnit.Cell, true), "The corrected borrower must commit.");
        Select(2);
        Require(grid.BeginEdit(), "The return checkbox must be editable.");
        HeadlessWindow.Pump();
        var check = (CheckBox)grid.Columns[2].GetCellContent(loan);
        check.SetCurrentValue(CheckBox.IsCheckedProperty, !original.Returned);
        Press(check, Key.Enter);
        Require(!((IEditableCollectionView)grid.Items).IsEditingItem &&
            loan.Borrower == "New borrower" && loan.Returned != original.Returned,
            "Enter must commit the edited row.");

        grid.Items.SortDescriptions.Add(new SortDescription(nameof(EditableLoan.Borrower), ListSortDirection.Ascending));
        grid.ScrollIntoView(grid.Items[^1]);
        grid.UpdateLayout();
        HeadlessWindow.Pump();
        Require(grid.ItemContainerGenerator.ContainerFromItem(loan) is null, "The edited row must leave the viewport.");
        Select(1);
        Require(grid.Columns[1].GetCellContent(loan) is TextBlock { Text: "New borrower" } &&
            grid.Columns[2].GetCellContent(loan) is CheckBox box && box.IsChecked == loan.Returned &&
            rows.Skip(1).All(row => row.Borrower.StartsWith("Other ", StringComparison.Ordinal) && row.Returned == original.Returned),
            "Recycled cells must stay attached to the right loan.");
        return (original with { Borrower = loan.Borrower, Returned = loan.Returned }, tab);

        TextBox EditBorrower()
        {
            Select(1);
            Require(grid.BeginEdit(), "The borrower must be editable.");
            HeadlessWindow.Pump();
            return (TextBox)grid.Columns[1].GetCellContent(loan);
        }

        void Select(int index)
        {
            grid.ScrollIntoView(loan, grid.Columns[index]);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            grid.CurrentCell = new DataGridCellInfo(loan, grid.Columns[index]);
        }
    }

    private static bool Press(UIElement editor, Key key)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor),
            Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent };
        editor.RaiseEvent(args);
        HeadlessWindow.Pump();
        return args.Handled;
    }

    private sealed class BorrowerRule : ValidationRule
    {
        public BorrowerRule() => ValidationStep = ValidationStep.ConvertedProposedValue;

        public override ValidationResult Validate(object value, CultureInfo cultureInfo)
        {
            var group = (BindingGroup)value;
            return group.TryGetValue(group.Items[0], nameof(EditableLoan.Borrower), out var name) &&
                name is string text && string.IsNullOrWhiteSpace(text)
                ? new ValidationResult(false, "Enter a borrower.") : ValidationResult.ValidResult;
        }
    }

    private static void Require(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
