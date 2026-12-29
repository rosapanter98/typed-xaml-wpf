using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

public partial class GridPasteProbe : UserControl
{
    public GridPasteProbe() => InitializeComponent();
}

public sealed class PasteModel
{
    public PasteRow[] Rows { get; } = Enumerable.Range(1, 80).Select(i => new PasteRow { Label = $"Kit {i}", Count = i }).ToArray();
    public required GridPasteHandler Handler { get; init; }
}

public enum PasteStatus { InStock, OnLoan }

public sealed class PasteRow : INotifyPropertyChanged
{
    public string Label { get; set; } = "";
    public decimal Cost { get; set; }
    public int? Count { get; set; }
    public bool? Ready { get; set; }
    public PasteStatus Status { get; set; }
    public double Weight { get; set; }
    public float? Ratio { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
}

internal static class GridPasteChecks
{
    internal static async Task Run()
    {
        VerifyBeforeLayout();
        VerifyLocalizedNumbers();
        var calls = 0;
        IReadOnlyList<GridPasteCell>? proposal = null;
        var model = new PasteModel { Handler = cells => { calls++; proposal = cells; return null; } };
        var probe = new GridPasteProbe { DataContext = model };
        var window = new Window { Content = probe, Width = 650, Height = 230, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var grid = probe.Inventory;
            var rows = model.Rows;
            grid.CurrentCell = new DataGridCellInfo(rows[0], grid.Columns[0]);
            Check(grid.Columns[1].GetType() != typeof(DataGridTextColumn), "Expected the formatted numeric column.");
            Program.Render(probe, "grid-paste-before", 2);
            Check(!GridPaste.TryPaste(grid, "A\t1,25\r\nB\tbroken") && calls == 0, "Bad second row reached the application.");
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            Check(GridPaste.GetError(grid) is { RowIndex: 1, DisplayIndex: 1, Member: "Cost" } error &&
                probe.Message.Text == error.Description, $"Missing error location. {GridPaste.GetError(grid)}; text '{probe.Message.Text}'");
            Program.Render(probe, "grid-paste-rejected", 2);
            const string text = "\"Box\t\"\"A\"\"\r\nlevel\"\t1.234,50\t\tTrue\r\nB\t-1,25\t-7\t0\r\n";
            var anchor = (DataGridCell)grid.Columns[0].GetCellContent(rows[0]).Parent;
            Check(ApplicationCommands.Paste.CanExecute(text, anchor), "No paste command.");
            ApplicationCommands.Paste.Execute(text, anchor);
            Check(calls == 1 && proposal is IList<GridPasteCell> { Count: 8, IsReadOnly: true } &&
                GridPaste.GetError(grid) is null, "Expected one immutable rectangle.");
            Check(proposal!.Select(c => c.Value).SequenceEqual(new object?[] { "Box\t\"A\"\r\nlevel", 1234.5m, null, true, "B", -1.25m, -7, false }),
                "Quoted, localized and nullable fields were not decoded.");
            Check(proposal![0].Member == "Label" && proposal[1].Member == "Cost" &&
                proposal[2].Member == "Count" && proposal[3].Member == "Ready" && ReferenceEquals(proposal[7].Item, rows[1]),
                "The generated column bindings did not identify their properties.");
            Check(rows[0].Label == "Kit 1" && rows[0].Cost == 0, "GridPaste must never assign properties.");
            Check(!GridPaste.TryPaste(grid, "box\t0,00000000000000000000000000001") && calls == 1,
                "An unrepresentable decimal must not be silently rounded.");
            grid.CurrentCell = new DataGridCellInfo(rows[0], grid.Columns[4]);
            Check(!GridPaste.TryPaste(grid, "OnLoan") && calls == 1, "Unsupported generated combo reached the handler.");
            grid.CurrentCell = new DataGridCellInfo(rows[0], grid.Columns[0]);
            Check(grid.BeginEdit(), "Could not enter the cell editor.");
            Check(!GridPaste.TryPaste(grid, "x") && !ApplicationCommands.Paste.CanExecute(text, grid) && calls == 1,
                "Paste must not take over a WPF edit.");
            grid.CancelEdit(DataGridEditingUnit.Row);
            await VerifyStock(window);
            await VerifyRepeatedItem(window);
            await VerifyRowSources(window);
        }
        finally { window.Close(); }
    }

    private static void VerifyBeforeLayout()
    {
        var item = new PasteRow();
        var label = new DataGridTextColumn { Binding = new Binding(nameof(PasteRow.Label)) };
        var grid = new DataGrid
        {
            AutoGenerateColumns = false, ItemsSource = new[] { item },
            Columns = { label, new DataGridTextColumn { Binding = new Binding(nameof(PasteRow.Count)) } }
        };
        grid.CurrentCell = new DataGridCellInfo(item, label);
        IReadOnlyList<GridPasteCell>? received = null;
        GridPaste.SetHandler(grid, cells => { received = cells; return null; });
        Check(GridPaste.TryPaste(grid, "a\t1") && received is [{ DisplayIndex: 0 }, { DisplayIndex: 1 }],
            "Programmatic paste must resolve column positions before layout.");
        Check(!GridPaste.TryPaste(grid, "a\tinvalid") && GridPaste.GetError(grid)?.DisplayIndex == 1,
            "The error column must be accurate before layout.");
        grid.IsEnabled = false;
        received = null;
        Check(!GridPaste.TryPaste(grid, "b") && !ApplicationCommands.Paste.CanExecute("b", grid) && received is null,
            "A disabled grid must not accept paste before layout.");
    }

    private static async Task VerifyRepeatedItem(Window window)
    {
        var repeated = new PasteRow();
        var last = new PasteRow();
        var column = new DataGridTextColumn { Binding = new Binding(nameof(PasteRow.Label)) };
        var grid = new DataGrid
        {
            AutoGenerateColumns = false, Columns = { column }, ItemsSource = new[] { repeated, new PasteRow(), repeated, last }
        };
        window.Content = grid;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        IReadOnlyList<GridPasteCell>? received = null;
        GridPaste.SetHandler(grid, cells => { received = cells; return null; });
        grid.Items.MoveCurrentToFirst();
        var first = (DataGridCell)column.GetCellContent((DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0)).Parent;
        var second = (DataGridCell)column.GetCellContent((DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(2)).Parent;
        grid.CurrentCell = new DataGridCellInfo(second);
        Check(!ApplicationCommands.Paste.CanExecute("a", first) && ApplicationCommands.Paste.CanExecute("a", second),
            "Only the current occurrence of a repeated item should own the paste command.");
        ApplicationCommands.Paste.Execute("a\nb", second);
        Check(received is [{ RowIndex: 2 }, { RowIndex: 3 }] && ReferenceEquals(received[1].Item, last),
            "Pasting at the second occurrence of an item must not overwrite the row after its first occurrence.");
    }

    private static async Task VerifyRowSources(Window window)
    {
        var rows = Enumerable.Range(1, 80).Select(i => new PasteRow { Label = $"Kit {i}" }).ToArray();
        var label = new DataGridTextColumn { Binding = new Binding(nameof(PasteRow.Label)) };
        var ready = new DataGridCheckBoxColumn { Binding = new Binding(nameof(PasteRow.Ready)) { Source = null }, IsThreeState = true };
        var grid = new DataGrid
        {
            AutoGenerateColumns = false, Columns = { label, ready }, ItemsSource = rows, EnableRowVirtualization = true
        };
        window.Content = grid;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        int calls = 0;
        GridPaste.SetHandler(grid, _ => { calls++; return null; });
        grid.CurrentCell = new DataGridCellInfo(rows[0], label);
        Check(!GridPaste.TryPaste(grid, "x\t1") && calls == 0 && GridPaste.GetError(grid)?.DisplayIndex == 1,
            "A displayed checkbox bound to an explicit null must not target a row property.");
        label.ElementStyle = new Style(typeof(TextBlock)) { Setters = { new Setter(FrameworkElement.DataContextProperty, rows[1]) } };
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(!GridPaste.TryPaste(grid, "x") && calls == 0, "A cell bound to another row must reject paste.");
        label.ElementStyle = DataGridTextColumn.DefaultElementStyle;
        grid.ScrollIntoView(rows[^1]);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        grid.CurrentCell = new DataGridCellInfo(rows[^1], label);
        Check(grid.ItemContainerGenerator.ContainerFromIndex(0) is null && label.GetCellContent(rows[^1]) is TextBlock &&
            GridPaste.TryPaste(grid, "x") && calls == 1, "A recycled cell bound to the current row must accept paste.");
    }

    private static void VerifyLocalizedNumbers()
    {
        foreach (var (name, group) in new[] { ("nb-NO", "\u00A0"), ("fr-FR", "\u202F") })
        {
            var culture = new CultureInfo(name, useUserOverride: false);
            culture.NumberFormat.NumberGroupSeparator = group;
            var item = new PasteRow();
            var grid = new DataGrid { AutoGenerateColumns = false, ItemsSource = new[] { item } };
            foreach (var member in new[] { nameof(PasteRow.Weight), nameof(PasteRow.Ratio), nameof(PasteRow.Cost), nameof(PasteRow.Count) })
                grid.Columns.Add(new DataGridTextColumn { Binding = new Binding(member) { ConverterCulture = culture } });
            grid.CurrentCell = new DataGridCellInfo(item, grid.Columns[0]);
            IReadOnlyList<GridPasteCell>? received = null;
            GridPaste.SetHandler(grid, cells => { received = cells; return null; });
            Check(GridPaste.TryPaste(grid, $"1{group}234,5\t2{group}000e2\t7{group}008,10\t1{group}234") &&
                received is [{ Value: 1234.5d }, { Value: 200000f }, { Value: 7008.10m }, { Value: 1234 }],
                $"Valid {name} groups must be accepted for each numeric type.");
            Check(GridPaste.TryPaste(grid, "1,25E+2\t2,75e1") && received is [{ Value: 125d }, { Value: 27.5f }],
                $"Valid {name} exponents were rejected.");
            Check(GridPaste.TryPaste(grid, "0,0e-400\t0E-50") && received is [{ Value: 0d }, { Value: 0f }] &&
                GridPaste.TryPaste(grid, "5e-324\t1e-45") && received is [{ Value: double.Epsilon }, { Value: float.Epsilon }],
                $"Exact zeros and representable subnormal {name} values must survive conversion.");
            received = null;
            foreach (var bad in new[] { "1 5", "12 34,5", $"1{group}5", $"12{group}34,5", $"1E2{group}000",
                $"1,2{group}345", "1e999", "1,5e-400", culture.NumberFormat.NaNSymbol, culture.NumberFormat.PositiveInfinitySymbol })
            {
                Check(!GridPaste.TryPaste(grid, bad) && GridPaste.GetError(grid)?.DisplayIndex == 0 &&
                    !GridPaste.TryPaste(grid, "0\t" + bad) && GridPaste.GetError(grid)?.DisplayIndex == 1 && received is null,
                    $"Invalid {name} floating-point input '{bad}' must reject the whole rectangle.");
            }
            Check(!GridPaste.TryPaste(grid, "0\t1e99") && !GridPaste.TryPaste(grid, "0\t1e-50") &&
                !GridPaste.TryPaste(grid, "0\t0\t1 5") &&
                !GridPaste.TryPaste(grid, "0\t0\t1\t1 5") && received is null,
                $"Invalid {name} single, decimal or integer reached the handler.");
        }
    }

    private static async Task VerifyStock(Window window)
    {
        var rows = Enumerable.Range(1, 120).Select(i => new PasteRow { Count = i }).ToList();
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, ItemsSource = rows };
        var count = new DataGridTextColumn { Binding = new Binding(nameof(PasteRow.Count)), SortMemberPath = "Label" };
        var hidden = new DataGridTextColumn { Visibility = Visibility.Collapsed, IsReadOnly = true };
        var label = new DataGridTextColumn { Binding = new Binding(nameof(PasteRow.Label)) };
        var ready = new DataGridCheckBoxColumn { Binding = new Binding(nameof(PasteRow.Ready)), IsThreeState = true };
        grid.Columns.Add(count);
        grid.Columns.Add(hidden);
        grid.Columns.Add(label);
        grid.Columns.Add(ready);
        label.DisplayIndex = 0;
        grid.Items.Filter = item => ((PasteRow)item).Count % 2 == 0;
        grid.Items.SortDescriptions.Add(new SortDescription("Count", ListSortDirection.Descending));
        window.Content = grid;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        grid.CurrentCell = new DataGridCellInfo(rows[^1], label);
        Check(!GridPaste.TryPaste(grid, "x") && grid.CommandBindings.Count == 0, "Paste must be opt-in.");
        IReadOnlyList<GridPasteCell>? proposal = null;
        var calls = 0;
        GridPaste.SetHandler(grid, cells =>
        {
            calls++;
            proposal = cells;
            Check(!GridPaste.TryPaste(grid, "recursive"), "Recursive paste reached the handler.");
            return null;
        });
        Check(grid.ItemContainerGenerator.ContainerFromIndex(35) is null, "Expected an offscreen destination.");
        var block = string.Join("\n", Enumerable.Range(0, 36).Select(i => $"item {i}\t{i}\t"));
        Check(GridPaste.TryPaste(grid, block) && calls == 1 && proposal?.Count == 108, "Offscreen paste failed.");
        Check(grid.ItemContainerGenerator.ContainerFromIndex(35) is null, "Checking the binding must not realize offscreen rows.");
        Check(proposal![0].DisplayIndex == 0 && proposal[1].Member == "Count" &&
            proposal[2].Value is null && ReferenceEquals(proposal[^1].Item, rows[49]),
            "Paste must follow visible, sorted, filtered items and the actual bindings.");
        foreach (var bad in new[] { "", "\"open", "bad\"quote", "\"close\"junk", "ok\t1\0", "ok\t1\nragged",
            "ok\nextra\t2", "ok\t1\ttrue\tx", "ok\t2,5", "ok\t2147483648", "ok\t2\tmaybe",
            string.Join("\n", Enumerable.Repeat("outside", 61)) })
            Reject(bad);
        count.IsReadOnly = true;
        Reject("ok\t1");
        count.IsReadOnly = false;
        count.Binding = new Binding("Label");
        Reject("left\tright");
        count.Binding = new Binding("Weight");
        Reject("ok\tNaN");
        count.Binding = new Binding("Count") { Mode = BindingMode.OneWay };
        Reject("ok\t1");
        count.Binding = new Binding("Count") { Converter = new BooleanToVisibilityConverter() };
        Reject("ok\t1");
        count.Binding = new Binding("Nested.Count");
        Reject("ok\t1");
        grid.IsReadOnly = true;
        Reject("ok");
        grid.IsReadOnly = false;
        var changing = new ChangingCulture();
        count.Binding = new Binding("Count") { ConverterCulture = changing };
        ready.DisplayIndex = 0;
        grid.CurrentCell = new DataGridCellInfo(rows[^1], ready);
        changing.Change = () => ready.IsThreeState = false;
        Reject("\tbox\t1");
        Check(!ready.IsThreeState, $"The checkbox must have changed during conversion. {GridPaste.GetError(grid)}");
        grid.Items.Filter = null;
        grid.Items.SortDescriptions.Clear();
        grid.ItemsSource = new[] { rows[0], rows[0] };
        grid.CurrentCell = new DataGridCellInfo(rows[0], label);
        Reject("first\nsecond");
        Check(GridPaste.GetError(grid)?.RowIndex == 1, "Expected a duplicate row identity error.");
        var descriptor = TypeDescriptor.GetProperties(rows[0])[nameof(PasteRow.Label)]!;
        label.Binding = new Binding { Path = new PropertyPath("(0)", descriptor) };
        Reject("custom descriptor");
        var culture = new ChangingCulture();
        label.Binding = new Binding("Count") { ConverterCulture = culture };
        culture.Change = () => grid.IsReadOnly = true;
        Reject("2");
        Check(grid.IsReadOnly, $"The stale-view test did not change the target. {GridPaste.GetError(grid)}");
        grid.IsReadOnly = false;
        culture.Change = () => ((Binding)label.Binding).Path.Path = "Weight";
        Reject("2");
        Check(((Binding)label.Binding).Path.Path == "Weight", "The test must mutate the binding path in place.");
        GridPaste.SetHandler(grid, _ => throw new InvalidOperationException("Write failed."));
        ApplicationCommands.Paste.Execute("3", grid);
        Check(GridPaste.GetError(grid)?.Message.Contains("retrying", StringComparison.Ordinal) == true,
            "A handler failure must not escape the routed command.");
        GridPaste.SetHandler(grid, cells =>
        {
            GridPaste.SetHandler(grid, null);
            return new GridPasteError(cells[0], "Detached.");
        });
        Check(!GridPaste.TryPaste(grid, "3"), "A handler error must reject the paste.");
        Check(grid.CommandBindings.Count == 0 && GridPaste.GetError(grid) is null, "Detaching left stale state.");

        void Reject(string input) => Check(!GridPaste.TryPaste(grid, input) && calls == 1 && GridPaste.GetError(grid) is not null,
            $"Invalid input reached the application: {input}");
    }

    private sealed class ChangingCulture() : CultureInfo("en-US")
    {
        public Action? Change { get; set; }
        public override NumberFormatInfo NumberFormat
        {
            get
            {
                var change = Change;
                Change = null;
                change?.Invoke();
                return base.NumberFormat;
            }
            set => base.NumberFormat = value;
        }
    }

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }
}
