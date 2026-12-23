using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace EquipmentCheckout.Verification;

public partial class GridStressTyped : DataGrid
{
    public GridStressTyped() => InitializeComponent();
}

public partial class GridStressStock : DataGrid
{
    public GridStressStock() => InitializeComponent();
}

internal static partial class GridStress
{
    private const int Count = 50_000;
    private const int Jumps = 128;

    internal static async Task RunAsync()
    {
        CheckRowGroups();
        var stock = await RunAsync(new GridStressStock());
        var typed = await RunAsync(new GridStressTyped());
        Require(stock.SequenceEqual(typed), "Stock and typed grids produced different final rows.");
    }

    private static async Task<(string Equipment, string Borrower)[]> RunAsync(DataGrid grid)
    {
        var rows = new ObservableCollection<CheckoutDraft>(Enumerable.Range(0, Count).Select(CreateRow));
        grid.ItemsSource = rows;
        using var host = new HeadlessWindow(grid, 560, 330);
        var retired = Exercise(grid, rows);
        await BindingLifetimeSmoke.RequireCollectedAsync(retired);
        Require(grid.IsLoaded && grid.Items.Count == Count, "The grid must remain live during row collection.");
        return rows.Select(row => (row.Equipment, row.Borrower)).ToArray();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<(string Label, WeakReference Reference)> Exercise(DataGrid grid, ObservableCollection<CheckoutDraft> rows)
    {
        var presenter = BindingSmoke.FindChild<DataGridRowsPresenter>(grid)
            ?? throw new InvalidOperationException("Missing grid rows presenter.");
        var retired = new List<(string Label, WeakReference Reference)>();
        var previous = new Dictionary<TextBox, CheckoutDraft>();
        var random = new Random(72931);
        int peak = 0, reused = 0, edits = 0;
        for (int step = 0; step < Jumps; step++)
        {
            int index = (step % 8) switch
            {
                0 => 0,
                1 => Count - 1,
                2 => Count / 2,
                _ => random.Next(Count)
            };
            var item = rows[index];
            grid.ScrollIntoView(item);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            int realized = VisualTreeHelper.GetChildrenCount(presenter);
            Require(realized is > 0 and < 64, $"Unexpected viewport size of {realized} rows.");
            peak = Math.Max(peak, realized);

            // Track actual template instances, since recycling a row alone may recreate its content.
            for (int i = 0; i < realized; i++)
            {
                if (VisualTreeHelper.GetChild(presenter, i) is not DataGridRow { Item: CheckoutDraft current } row)
                    continue;
                var editor = CheckRow(grid, row, current);
                if (previous.TryGetValue(editor, out var old) && old != current)
                {
                    reused++;
                    if (reused % 16 == 1)
                        CheckRecycledEditor(editor, old, current, step);
                }
                previous[editor] = current;
            }

            CheckRow(grid, Realized(grid, index), item);
            if (step % 4 == 3)
            {
                rows[index] = CreateRow(Count + step);
                HeadlessWindow.Pump();
                item.Equipment = "Retired";
                item.Borrower = "Retired";
                HeadlessWindow.Pump();
                retired.Add(($"replaced row {index}", new WeakReference(item)));
                item = rows[index];
                CheckRow(grid, Realized(grid, index), item);
            }

            item.Equipment = $"Tool {index} revision {step}";
            item.Borrower = $"Borrower {index} revision {step}";
            HeadlessWindow.Pump();
            CheckRow(grid, Realized(grid, index), item);
            if (step % 2 == 1)
            {
                grid.CurrentCell = new DataGridCellInfo(item, grid.Columns[1]);
                grid.UpdateLayout();
                HeadlessWindow.Pump();
                Require(grid.BeginEdit(), $"Cannot start edit at row {index}.");
                HeadlessWindow.Pump();
                var editor = TemplateChild<TextBox>(grid.Columns[1], Realized(grid, index));
                CheckRoute(grid, editor, TextBox.TextProperty, item, nameof(item.Borrower));
                Require(editor.Text == item.Borrower, $"Stale edit value at row {index}.");
                AppSmoke.SetText(editor, $"Edited {step}");
                Require(item.Borrower == $"Edited {step}" && grid.CommitEdit(DataGridEditingUnit.Row, true),
                    $"Cannot write and commit row {index}.");
                HeadlessWindow.Pump();
                CheckRow(grid, Realized(grid, index), item);
                edits++;
            }
        }
        // Give the last replacement the same trip out of the viewport as the earlier ones.
        grid.CurrentCell = new DataGridCellInfo(rows[0], grid.Columns[1]);
        grid.ScrollIntoView(rows[0]);
        grid.UpdateLayout();
        HeadlessWindow.Pump();
        CheckRow(grid, Realized(grid, 0), rows[0]);
        Require(reused >= Jumps, $"Only {reused} recycled template editors across {Jumps} jumps.");
        Console.WriteLine($"{grid.GetType().Name}: {Count} rows, {Jumps} jumps, peak {peak} realized, {reused} editor reuses, {edits} commits, {retired.Count} replacements.");
        return retired;
    }

    private static void CheckRecycledEditor(TextBox editor, CheckoutDraft old, CheckoutDraft current, int step)
    {
        string previousName = old.Equipment;
        string currentName = current.Equipment;
        old.Equipment = $"Old tool {step}";
        HeadlessWindow.Pump();
        Require(editor.Text == currentName, $"Recycled editor observed a previous row at step {step}.");
        AppSmoke.SetText(editor, $"New tool {step}");
        Require(current.Equipment == $"New tool {step}" && old.Equipment == $"Old tool {step}",
            $"Recycled editor wrote to the wrong row at step {step}.");
        AppSmoke.SetText(editor, currentName);
        old.Equipment = previousName;
    }

    private static CheckoutDraft CreateRow(int index) => new() { Equipment = $"Tool {index}", Borrower = $"Borrower {index}" };

    private static DataGridRow Realized(DataGrid grid, int index) =>
        grid.ItemContainerGenerator.ContainerFromIndex(index) as DataGridRow
            ?? throw new InvalidOperationException($"Row {index} did not materialize.");

    private static T TemplateChild<T>(DataGridColumn column, DataGridRow row) where T : FrameworkElement =>
        BindingSmoke.FindChild<T>(column.GetCellContent(row))
            ?? throw new InvalidOperationException($"Missing {typeof(T).Name} in {column.Header}.");

    private static TextBox CheckRow(DataGrid grid, DataGridRow row, CheckoutDraft item)
    {
        var equipment = (TextBlock)grid.Columns[0].GetCellContent(row);
        var borrower = TemplateChild<TextBlock>(grid.Columns[1], row);
        var editor = TemplateChild<TextBox>(grid.Columns[2], row);
        Require(row.Item == item && equipment.Text == item.Equipment && borrower.Text == item.Borrower &&
            editor.Text == item.Equipment, $"{grid.GetType().Name} has stale cells at row {row.GetIndex()}.");
        CheckRoute(grid, equipment, TextBlock.TextProperty, item, nameof(item.Equipment), template: false);
        CheckRoute(grid, borrower, TextBlock.TextProperty, item, nameof(item.Borrower));
        CheckRoute(grid, editor, TextBox.TextProperty, item, nameof(item.Equipment));
        return editor;
    }

    private static void CheckRoute(DataGrid grid, FrameworkElement target, DependencyProperty property,
        CheckoutDraft item, string path, bool template = true)
    {
#if CHECKOUT_DIRECT
        // The display can use direct transfers while the editor still uses WPF.
        if (grid is GridStressTyped && template && (target is TextBlock || AppSmoke.DirectEditors))
        {
            Require(!BindingOperations.IsDataBound(target, property), $"Expected direct template assignment for {path}.");
            return;
        }
#endif
        var binding = target.GetBindingExpression(property);
        Require(binding?.DataItem == item && binding.ParentBinding.Path.Path == (grid is GridStressStock ? path : "(0)"),
            $"Unexpected {grid.GetType().Name} binding route for {path}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
