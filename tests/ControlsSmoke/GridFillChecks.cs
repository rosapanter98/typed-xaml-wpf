using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

public partial class GridFillProbe : UserControl
{
    public GridFillProbe() => InitializeComponent();
}

public sealed class FillModel
{
    public FillRow[] Rows { get; } = Enumerable.Range(0, 80).Select(_ => new FillRow()).ToArray();
    public record Supplier(int Id, string Name);
    public Supplier[] Suppliers { get; } = [new(1, "North Marine"), new(2, "Sound Survey")];
    public required GridPasteHandler Handler { get; init; }
}

public sealed class FillRow : INotifyPropertyChanged
{
    public decimal Cost { get; set; }
    public int SupplierId { get; set; } = 1;
    public PasteStatus Status { get; set; }
    public bool? Ready { get; set; } = true;
    public DateTime Due { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
}

internal static class GridFillChecks
{
    internal static async Task Run()
    {
        CheckSelection();
        CheckInvalidTargets();
        CheckReentry();
        var calls = 0;
        var reject = true;
        IReadOnlyList<GridPasteCell>? proposal = null;
        var model = new FillModel
        {
            Handler = cells =>
            {
                calls++;
                proposal = cells;
                return reject ? new GridPasteError(cells[^1], "Not available.") : null;
            }
        };
        var source = model.Rows[0];
        source.Cost = 25.5789m;
        source.SupplierId = 2;
        source.Status = PasteStatus.OnLoan;
        source.Ready = null;
        source.Due = new DateTime(2031, 9, 3, 13, 42, 1, DateTimeKind.Utc).AddTicks(983);
        var probe = new GridFillProbe { DataContext = model };
        var window = new Window { Content = probe, Width = 680, Height = 220, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var grid = probe.Loans;
            var cell = (DataGridCell)grid.Columns[0].GetCellContent(model.Rows[1]).Parent;
            grid.CurrentCell = new DataGridCellInfo(cell);
            grid.SelectAllCells();
            var anchor = grid.CurrentCell;
            var selected = grid.SelectedCells.ToArray();
            var command = grid.CommandBindings.Cast<CommandBinding>().Select(b => b.Command).OfType<RoutedCommand>()
                .Single(c => c.OwnerType == typeof(GridPaste));
            Check(command.InputGestures.Cast<KeyGesture>().Single() is { Key: Key.D, Modifiers: ModifierKeys.Control } &&
                command.CanExecute(null, cell), "The explicit Ctrl+D opt-in did not reach the current cell.");
            command.Execute(null, cell);
            Check(calls == 1 && proposal is IList<GridPasteCell> { IsReadOnly: true, Count: 395 } &&
                proposal[^1].Item == model.Rows[^1] && GridPaste.GetError(grid) is { RowIndex: 79, DisplayIndex: 4, Member: "Due" },
                $"Reject the final offscreen cell once. {GridPaste.GetError(grid)}");
            Check(grid.CurrentCell == anchor && grid.SelectedCells.SequenceEqual(selected) &&
                grid.ItemContainerGenerator.ContainerFromIndex(79) is null &&
                model.Rows.Skip(1).All(r => r.Cost == 0 && r.SupplierId == 1 && r.Ready == true && r.Due == default),
                "A failed fill navigated, materialized the last row or changed the model.");
            Check(proposal!.Take(5).Select(c => c.Value).SequenceEqual(
                    new object?[] { source.Cost, 2, PasteStatus.OnLoan, null, source.Due }) &&
                proposal![4].Value is DateTime { Kind: DateTimeKind.Utc } && proposal.All(c => !ReferenceEquals(c.Item, source)),
                "Fill must use raw decimal, lookup key, enum, nullable flag and date values, excluding the source.");
            reject = false;
            Check(GridPaste.TryFillDown(grid) && calls == 2 && GridPaste.GetError(grid) is null && grid.CurrentCell == anchor &&
                model.Rows[^1].Cost == 0, "Only the accepting application handler may commit changes.");
            foreach (var index in new[] { 1, 2 })
            {
                var display = (TextBlock)grid.Columns[index].GetCellContent(source);
                Check(!command.CanExecute(null, display), "A child element must not own the grid shortcut.");
                display.DataContext = model.Rows[1];
                Check(!GridPaste.TryFillDown(grid) && calls == 2 && GridPaste.GetError(grid)?.DisplayIndex == index,
                    "Generated lookup and enum displays must bind to the selected row.");
                display.ClearValue(FrameworkElement.DataContextProperty);
            }
            Check(grid.BeginEdit(), "Could not start editing the first numeric destination.");
            Check(!command.CanExecute(null, grid) && !GridPaste.TryFillDown(grid) && calls == 2,
                "Ctrl+D must leave active row edits alone.");
            grid.CancelEdit(DataGridEditingUnit.Row);
            GridPaste.SetFillDown(grid, false);
            Check(!command.CanExecute(null, grid) && GridPaste.GetHandler(grid) is not null,
                "Disabling Ctrl+D must preserve ordinary paste.");
            GridPaste.SetFillDown(grid, true);
            GridPaste.SetHandler(grid, null);
            Check(!command.CanExecute(null, grid) && !GridPaste.TryFillDown(grid), "Removing the handler must release Ctrl+D.");
            await CheckSourceChange(window);
        }
        finally { window.Close(); }
    }

    private static async Task CheckSourceChange(Window window)
    {
        var source = new Source { Label = "Top" };
        var other = new Source { Label = "Other" };
        var grid = Make(new[] { source, other }, "Label", "Cost");
        window.Content = grid;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var label = (TextBlock)grid.Columns[0].GetCellContent(source);
        var calls = 0;
        GridPaste.SetHandler(grid, _ => { calls++; return null; });
        grid.SelectAllCells();
        source.OnRead = () => label.DataContext = other;
        Check(!GridPaste.TryFillDown(grid) && calls == 0 && ReferenceEquals(label.DataContext, other) &&
            GridPaste.GetError(grid) is { RowIndex: 0, DisplayIndex: 0, Member: "Label" },
            "A later getter changed the source of an earlier displayed cell.");
        label.ClearValue(FrameworkElement.DataContextProperty);
        source.OnRead = () => label.SetBinding(TextBlock.TextProperty, new Binding("Label") { Source = other });
        Check(!GridPaste.TryFillDown(grid) && calls == 0 && ReferenceEquals(label.DataContext, source) &&
            GridPaste.GetError(grid) is { RowIndex: 0, DisplayIndex: 0, Member: "Label" },
            "A replaced display binding kept its DataContext but switched to another row.");
        source.OnRead = null;
        label.SetBinding(TextBlock.TextProperty, new Binding("Cost"));
        Check(!GridPaste.TryFillDown(grid) && calls == 0, "A displayed cell switched to a different source property.");
    }

    private static void CheckSelection()
    {
        var rows = Enumerable.Range(0, 6).Select(i => new PasteRow { Cost = i, Label = $"Kit {i}" }).ToArray();
        var grid = Make(rows, "Label", "Count", "Cost");
        grid.Items.Filter = item => ((PasteRow)item).Cost != 3;
        grid.Items.SortDescriptions.Add(new SortDescription("Cost", ListSortDirection.Descending));
        var label = grid.Columns[0];
        var cost = grid.Columns[2];
        grid.Columns[1].Visibility = Visibility.Collapsed;
        cost.DisplayIndex = 0;
        var calls = 0;
        IReadOnlyList<GridPasteCell>? proposal = null;
        GridPaste.SetHandler(grid, cells => { calls++; proposal = cells; return null; });
        Check(!GridPaste.GetFillDown(grid) && grid.CommandBindings.Cast<CommandBinding>()
            .All(b => b.Command == ApplicationCommands.Paste), "Paste alone must not intercept Ctrl+D.");
        grid.SelectedCells.Add(new DataGridCellInfo(rows[1], label));
        grid.SelectedCells.Add(new DataGridCellInfo(rows[1], cost));
        Check(!GridPaste.TryFillDown(grid), "A single row cannot fill itself.");
        grid.SelectedCells.Add(new DataGridCellInfo(rows[4], cost));
        grid.SelectedCells.Add(new DataGridCellInfo(rows[4], label));
        Check(!GridPaste.TryFillDown(grid), "Disjoint rows should fail.");
        grid.SelectedCells.Add(new DataGridCellInfo(rows[2], label));
        Check(!GridPaste.TryFillDown(grid) && calls == 0, "An incomplete rectangle reached the handler.");
        grid.SelectedCells.Add(new DataGridCellInfo(rows[2], cost));
        Check(GridPaste.TryFillDown(grid) && calls == 1 && proposal is
            [{ RowIndex: 2, Member: "Cost", Value: 4m }, { RowIndex: 2, Member: "Label", Value: "Kit 4" },
             { RowIndex: 3, Member: "Cost", Value: 4m }, { RowIndex: 3, Member: "Label", Value: "Kit 4" }] &&
            ReferenceEquals(proposal[0].Item, rows[2]) && ReferenceEquals(proposal[^1].Item, rows[1]),
            $"Fill did not follow visible display and sorted, filtered view order. {GridPaste.GetError(grid)}");
        grid.IsEnabled = false;
        Check(!GridPaste.TryFillDown(grid) && calls == 1, "A disabled grid accepted fill.");
        grid.IsEnabled = true;
        grid.SelectionUnit = DataGridSelectionUnit.FullRow;
        grid.SelectedItems.Add(rows[1]);
        grid.SelectedItems.Add(rows[2]);
        Check(GridPaste.TryFillDown(grid) && calls == 2 && proposal is [{ Value: 2m }, { Value: "Kit 2" }],
            "Whole-row fill must also skip hidden columns and respect filtered view order.");
    }

    private static void CheckInvalidTargets()
    {
        var item = new PasteRow();
        var rows = new[] { item, new PasteRow() };
        foreach (var grid in new[]
        {
            Make(rows, "Cost", "Cost"),
            Make(rows, "Cost", "Label.Length"),
            Make(new object[] { item, new { Cost = 12m } }, "Cost"),
            Make(new[] { item, new PasteRow(), item }, "Label"),
            Make(new[] { new PasteRow { Weight = double.NaN }, item }, "Weight")
        })
        {
            GridPaste.SetHandler(grid, _ => throw new InvalidOperationException("Invalid destination reached the handler."));
            grid.SelectAllCells();
            Check(!GridPaste.TryFillDown(grid), "Invalid targets should reject the block.");
        }
        var duplicate = Make(new[] { item, new PasteRow(), item }, "Cost");
        GridPaste.SetHandler(duplicate, _ => throw new InvalidOperationException("Ambiguous source."));
        duplicate.SelectedCells.Add(new DataGridCellInfo(item, duplicate.Columns[0]));
        duplicate.SelectedCells.Add(new DataGridCellInfo(duplicate.Items[1], duplicate.Columns[0]));
        Check(!GridPaste.TryFillDown(duplicate), "A repeated item outside the selection is still ambiguous.");
    }

    private sealed class Source : INotifyPropertyChanged
    {
        public Action? OnRead;
        public string Label { get; set; } = "";
        public decimal Cost { get { OnRead?.Invoke(); return 3; } set { } }
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Cost)));
        public bool HasListener => PropertyChanged is not null;
    }

    private static void CheckReentry()
    {
        var source = new Source();
        var grid = Make(new[] { source, new Source() }, "Cost");
        var calls = 0;
        GridPaste.SetHandler(grid, _ => { calls++; return null; });
        grid.SelectAllCells();
        source.OnRead = () => { grid.UnselectAllCells(); grid.SelectAllCells(); };
        Check(!GridPaste.TryFillDown(grid) && calls == 0, "Selection changed during fill.");
        source.OnRead = () => throw new InvalidOperationException();
        Check(!GridPaste.TryFillDown(grid) && calls == 0 && !source.HasListener,
            "A throwing source getter must not publish a proposal or retain a listener.");
        source.OnRead = source.Notify;
        Check(!GridPaste.TryFillDown(grid) && calls == 0 && !source.HasListener, "The source changed during fill.");
        source.OnRead = () => grid.Items.Refresh();
        Check(!GridPaste.TryFillDown(grid) && calls == 0, "A refreshed view invalidates the proposal.");
        grid.SelectAllCells();
        source.OnRead = () =>
        {
            if (GridPaste.TryFillDown(grid) || GridPaste.TryPaste(grid, "2"))
                throw new InvalidOperationException("Reentrant proposal.");
        };
        Check(GridPaste.TryFillDown(grid) && calls == 1, "Busy state leaked after rejection.");
    }

    private static DataGrid Make(object[] rows, params string[] paths)
    {
        var grid = new DataGrid
        {
            AutoGenerateColumns = false, CanUserAddRows = false, ItemsSource = rows, SelectionUnit = DataGridSelectionUnit.Cell
        };
        foreach (var path in paths) grid.Columns.Add(new DataGridTextColumn { Binding = new Binding(path) });
        return grid;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
