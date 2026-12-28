#if CHECKOUT_VERIFY_GRID37
using System.Collections.ObjectModel;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CommunityToolkit.Mvvm.ComponentModel;
using static EquipmentCheckout.Verification.AppSmoke;
using static EquipmentCheckout.Verification.HeadlessWindow;

namespace EquipmentCheckout.Verification;

public sealed partial class Grid37Party(int id, string name) : ObservableObject
{
    public int Id { get; } = id;
    [ObservableProperty] public partial string Name { get; set; } = name;
}

public sealed partial class Grid37Loan(string equipment, Grid37Party customer, int supplier, int quantity, decimal rate) : ObservableObject
{
    public string Equipment { get; } = equipment;
    public decimal DailyRate { get; } = rate;
    [ObservableProperty] public partial int Quantity { get; set; } = quantity;
    [ObservableProperty] public partial Grid37Party? Customer { get; set; } = customer;
    [ObservableProperty] public partial int SupplierId { get; set; } = supplier;
}

public sealed partial class Grid37Model : ObservableObject
{
    [ObservableProperty] public partial string Search { get; set; } = "North Marine";
    [ObservableProperty] public partial string CustomerFilter { get; set; } = "";
    [ObservableProperty] public partial int? SupplierFilter { get; set; }
    public ObservableCollection<Grid37Party> Suppliers { get; } = [new(12, "North Marine"), new(18, "Sound Survey")];
    public ObservableCollection<Grid37Loan> Loans { get; } =
    [
        new("Camera", new(1, "Liv Berg"), 12, 2, 25.50m),
        new("Tripod", new(2, "Sam Patel"), 18, 1, 12m),
        new("Work light", new(3, "Jon Dahl"), 12, 4, 8.50m)
    ];
}

public partial class Grid37Probe : UserControl
{
    public Grid37Probe() => InitializeComponent();

    internal static void Verify(string output)
    {
        var model = new Grid37Model();
        var view = new Grid37Probe { DataContext = model };
        using var host = new HeadlessWindow(view, 860, 216);
        var grid = view.Loans;
        var camera = model.Loans[0];
        var quantity = grid.Columns[3];
        var charge = grid.Columns[5];
        var header = Descendants<DataGridColumnHeader>(grid).Single(h => h.Column == charge);
        Check("85.00", 0, 2);
        Capture(view, System.IO.Path.Combine(output, "grid37.png"), 860, 216);

        grid.CurrentCell = new DataGridCellInfo(camera, quantity);
        Pump();
        Require(grid.BeginEdit(), "The filtered quantity must be editable.");
        Pump();
        SetText((TextBox)quantity.GetCellContent(camera), "3");
        Require(grid.CommitEdit(DataGridEditingUnit.Row, true) && camera.Quantity == 3, "Commit the camera quantity.");
        Check("110.50", 0, 2);
        Require(charge.GetCellContent(camera) is TextBlock { Text: "76.50" }, "Refresh the calculated cell after editing.");

        model.CustomerFilter = "berg";
        Check("76.50", 0);
        var previous = camera.Customer!;
        camera.Customer = null;
        Check("0.00");
        camera.Customer = new(4, "Nora Lind");
        previous.Name = "Liv Berg Hansen";
        Check("0.00");
        camera.Customer.Name = "Nora Berg";
        Check("76.50", 0);
        model.Suppliers[0].Name = "Harbour";
        Check("0.00");
        SetText(view.Query, "nora");
        Check("76.50", 0);
        model.SupplierFilter = 18;
        Check("0.00");
        camera.SupplierId = 18;
        Check("76.50", 0);
        model.CustomerFilter = "";
        SetText(view.Query, "survey");
        Check("88.50", 0, 1);
        model.Suppliers.RemoveAt(1);
        Check("0.00");
        model.Suppliers.Add(new(18, "Survey West"));
        Check("88.50", 0, 1);
        Console.WriteLine("PASS  Nested filters, lookup search and calculated totals.");

        void Check(string total, params int[] indexes)
        {
            Pump();
            Require(grid.Items.Cast<Grid37Loan>().SequenceEqual(indexes.Select(i => model.Loans[i])),
                $"Wrong loans for search '{model.Search}' and filters '{model.CustomerFilter}', '{model.SupplierFilter}'.");
            Require(Descendants<TextBlock>(header).Any(t => t.Text == total && AutomationProperties.GetName(t) == total),
                $"Expected the daily total and accessible name to be {total}.");
        }
    }
}
#endif
