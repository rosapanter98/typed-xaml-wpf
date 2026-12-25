#if CHECKOUT_VERIFY_GRID34
using System.Collections.ObjectModel;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CommunityToolkit.Mvvm.ComponentModel;
using static EquipmentCheckout.Verification.AppSmoke;

namespace EquipmentCheckout.Verification;

public sealed class SupplierDirectory34 : ObservableObject
{
    private ObservableCollection<SupplierChoice> suppliers = [new(1, "Harbor"), new(2, "Warehouse")];

    public ObservableCollection<SupplierChoice> Suppliers
    {
        get => suppliers;
        set => SetProperty(ref suppliers, value);
    }

    public ObservableCollection<SupplierCheckoutRow> Loans { get; } = [];

    public SupplierDirectory34()
    {
        for (var i = 0; i < 250; i++)
            Loans.Add(new SupplierCheckoutRow { SupplierId = i % 2 + 1, DispatchSupplier = Suppliers[i % 2] });
    }
}

public partial class GridLookup34 : DataGrid
{
    public GridLookup34() => InitializeComponent();

    internal static void Verify()
    {
        var directory = new SupplierDirectory34();
        var grid = new GridLookup34 { DataContext = directory };
        var panel = new Grid { Children = { grid } };
        using var host = new HeadlessWindow(panel, 620, 180);
        Require(grid.Columns[0].SortMemberPath == "SupplierId" && grid.Columns[1].SortMemberPath == "DispatchSupplier.Name",
            "Clicking a lookup header must sort by the stored key or the displayed member.");
        var first = directory.Loans[0];
        var last = directory.Loans[^1];
        Require(Show(first, 0) == "Harbor" && Show(first, 1) == "Harbor",
            "Lookup display must resolve both a nullable supplier ID and a supplier object.");
        Require(Show(last, 0) == "Warehouse" && Show(last, 1) == "Warehouse",
            "Recycled lookup cells must show the current loan.");
        grid.CurrentCell = new DataGridCellInfo(last, grid.Columns[2]);
        Require(!grid.BeginEdit(), "A read-only lookup cannot open an editor.");

        var editor = Begin(last, 0);
        Require(ReferenceEquals(editor.ItemsSource, directory.Suppliers) && editor.SelectedIndex == 1,
            "Lookup choices come from the grid's view model while selection comes from the current row.");
        editor.SetCurrentValue(Selector.SelectedIndexProperty, 0);
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true) && last.SupplierId == 1 && Show(last, 2) == "Harbor",
            "Committing a lookup must store the supplier ID and refresh the read-only display.");
        Begin(last, 1).SetCurrentValue(Selector.SelectedIndexProperty, 0);
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true) &&
            ReferenceEquals(last.DispatchSupplier, directory.Suppliers[0]), "Object selection must store the exact supplier.");
        Begin(last, 0).SetCurrentValue(Selector.SelectedIndexProperty, 1);
        Require(grid.CancelEdit(DataGridEditingUnit.Row) && last.SupplierId == 1 && Show(last, 0) == "Harbor",
            "Cancelling a row must restore its previous supplier.");

        directory.Suppliers.Add(new(3, "Inactive"));
        Begin(last, 0).SetCurrentValue(Selector.SelectedIndexProperty, 2);
        Require(!grid.CommitEdit(DataGridEditingUnit.Row, true) && last.SupplierId == 1 && last.SupplierIdRejections > 0,
            "An invalid supplier must block the commit and preserve the row's previous key.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "The invalid supplier edit must remain cancellable.");

        var old = directory.Suppliers;
        directory.Suppliers = [new(1, "New harbor"), new(2, "New warehouse")];
        old.Clear();
        Require(Show(last, 0) == "New harbor", "The lookup must follow replacement of the choices collection.");
        directory.Suppliers.RemoveAt(0);
        Require(Show(last, 0) == "" && last.SupplierId == 1, "A missing option must not overwrite a stored key.");
        directory.Suppliers.Add(new(1, "Restored"));
        Require(Show(first, 0) == "Restored" && Show(last, 0) == "Restored",
            "Reappearing choices must refresh both visible and recycled rows.");
        panel.Children.Remove(grid);
        HeadlessWindow.Pump();
        var replacement = new SupplierDirectory34();
        grid.DataContext = replacement;
        panel.Children.Add(grid);
        HeadlessWindow.Pump();
        directory.Suppliers.Clear();
        Require(grid.IsLoaded && Show(replacement.Loans[0], 0) == "Harbor" &&
            ReferenceEquals(Begin(replacement.Loans[0], 0).ItemsSource, replacement.Suppliers),
            "A reloaded grid must resolve its new view model and ignore the old choices.");
        Require(grid.CancelEdit(DataGridEditingUnit.Row), "The reloaded grid must cancel a native edit.");
        Console.WriteLine("PASS  DataGrid typed lookups resolve, edit, cancel, recycle and reload with replacement choices");

        string Show(SupplierCheckoutRow row, int column)
        {
            grid.ScrollIntoView(row, grid.Columns[column]);
            HeadlessWindow.Pump();
            grid.UpdateLayout();
            var label = grid.Columns[column].GetCellContent(row) as TextBlock
                ?? throw new InvalidOperationException("Expected a lightweight lookup display.");
            Require(ReferenceEquals(label.DataContext, row),
                "The lookup caption must not replace the loan row for styles and commands.");
            return label.Text;
        }

        ComboBox Begin(SupplierCheckoutRow row, int column)
        {
            grid.CurrentCell = new DataGridCellInfo(row, grid.Columns[column]);
            HeadlessWindow.Pump();
            Require(grid.BeginEdit(), $"Lookup column {column} must begin editing.");
            HeadlessWindow.Pump();
            return grid.Columns[column].GetCellContent(row) as ComboBox
                ?? throw new InvalidOperationException("Expected a ComboBox while editing the lookup.");
        }
    }
}
#endif
