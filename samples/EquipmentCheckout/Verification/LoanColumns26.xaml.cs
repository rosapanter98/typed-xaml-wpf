using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace EquipmentCheckout.Verification;

public sealed class SupplierOptions : List<SupplierChoice>
{
    public SupplierOptions() : base(SupplierChoice.Options) { }
}

public partial class LoanColumns26 : DataGrid
{
    public LoanColumns26() => InitializeComponent();

    internal static void Verify()
    {
        var suppliers = SupplierChoice.Options;
        var row = new SupplierCheckoutRow { SupplierId = 1, DispatchSupplier = suppliers[0], Quantity = 4 };
        var grid = new LoanColumns26 { ItemsSource = new[] { row } };
        using var host = new HeadlessWindow(grid, 660, 180);

        var supplier = Begin<ComboBox>(0);
        Require(ReferenceEquals(supplier.SelectedItem, suppliers[0]), "The lookup must resolve the stored supplier ID.");
        supplier.SetCurrentValue(Selector.SelectedIndexProperty, 1);
        Commit();
        Require(row.SupplierId == 2 && ReferenceEquals(Cell<ComboBox>(3).SelectedItem, suppliers[1]),
            "Committing the selected key must refresh the read-only lookup.");
        grid.CurrentCell = new DataGridCellInfo(row, grid.Columns[3]);
        Require(!grid.BeginEdit(), "The read-only lookup must block editing.");

        var dispatch = Begin<ComboBox>(1);
        dispatch.SetCurrentValue(Selector.SelectedIndexProperty, 1);
        Commit();
        Require(ReferenceEquals(row.DispatchSupplier, suppliers[1]), "An item lookup must store the selected object.");

        var quantity = Begin<TextBox>(2);
        Require(quantity.Text == "4", "The custom editor must receive the current row.");
        AppSmoke.SetText(quantity, "9");
        Commit();
        Require(row.Quantity == 9 && Cell<TextBlock>(2).Text == "9", "The display cell must show the committed quantity.");
        AppSmoke.SetText(Begin<TextBox>(2), "12");
        Require(row.Quantity == 12 && grid.CancelEdit(DataGridEditingUnit.Row), "The live quantity edit must be cancellable.");
        HeadlessWindow.Pump();
        Require(row.Quantity == 9 && Cell<TextBlock>(2).Text == "9", "Cancelling must restore the previous quantity.");

        T Cell<T>(int index) where T : FrameworkElement
        {
            grid.UpdateLayout();
            var content = grid.Columns[index].GetCellContent(row);
            var element = content is ContentPresenter ? VisualTreeHelper.GetChild(content, 0) : content;
            return element as T ?? throw new InvalidOperationException($"Expected {typeof(T).Name} in column {index}.");
        }

        T Begin<T>(int index) where T : FrameworkElement
        {
            grid.CurrentCell = new DataGridCellInfo(row, grid.Columns[index]);
            HeadlessWindow.Pump();
            Require(grid.BeginEdit(), $"Column {index} must enter edit mode.");
            HeadlessWindow.Pump();
            return Cell<T>(index);
        }

        void Commit()
        {
            Require(grid.CommitEdit(DataGridEditingUnit.Row, true), "The edited row must commit.");
            HeadlessWindow.Pump();
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
