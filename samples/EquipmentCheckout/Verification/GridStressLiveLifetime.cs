using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Windows.Controls;

namespace EquipmentCheckout.Verification;

internal static partial class GridStress
{
    private static async Task ExerciseLiveLifetimeAsync(DataGrid grid, ObservableCollection<CheckoutDraft> rows)
    {
        var retired = ReplaceLiveSources(grid, rows);
        await BindingLifetimeSmoke.RequireCollectedAsync(retired);
        Require(grid.IsLoaded && ReferenceEquals(grid.ItemsSource, rows) && grid.Items.Count == rows.Count,
            "The original grid and source must stay live during collection.");
        CheckLiveRow(grid, Realized(grid, 0), rows[0]);
        Console.WriteLine($"{GridName(grid)}: collected {retired.Count} rows from replaced sources.");
    }

    // Keep temporary models and their visual containers out of the async state machine.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<(string Label, WeakReference Reference)> ReplaceLiveSources(
        DataGrid grid, ObservableCollection<CheckoutDraft> rows)
    {
        const int batches = 8;
        const int batchSize = 6;
        var retired = new List<(string, WeakReference)>();
        ObservableCollection<CheckoutDraft>? previous = null;
        for (int batch = 0; batch <= batches; batch++)
        {
            var current = batch == batches ? rows : new ObservableCollection<CheckoutDraft>(
                Enumerable.Range(rows.Count + batch * batchSize, batchSize).Select(CreateRow));
            grid.ItemsSource = current;
            grid.ScrollIntoView(current[0]);
            grid.UpdateLayout();
            HeadlessWindow.Pump();
            for (int i = 0; i < batchSize; i++)
                CheckLiveRow(grid, Realized(grid, i), current[i]);

            // WPF can keep CurrentCell.Item on the old source. Move it even on the final restore
            // so the lifetime check measures subscriptions, not a deliberate current-item reference.
            grid.CurrentCell = new DataGridCellInfo(current[0], grid.Columns[1]);
            HeadlessWindow.Pump();

            // Include an actual edit in every source that must be released. The grid stays mounted.
            if (batch < batches)
            {
                Require(grid.BeginEdit(), "Cannot edit a temporary row before replacing the source.");
                HeadlessWindow.Pump();
                var value = $"Temporary borrower {batch}";
                AppSmoke.SetText(BorrowerEditor(grid.Columns[1], Realized(grid, 0)), value);
                Require(grid.CommitEdit(DataGridEditingUnit.Row, true) && current[0].Borrower == value,
                    "The temporary row must commit before its source is replaced.");
                HeadlessWindow.Pump();
            }

            if (previous is not null)
            {
                var expected = current.Take(batchSize).Select(row => (row.Equipment, row.Borrower)).ToArray();
                for (int i = 0; i < previous.Count; i++)
                {
                    var detached = previous[i];
                    retired.Add(($"source {batch - 1} row {i}", new WeakReference(detached)));
                    detached.Equipment = $"Retired tool {batch}-{i}";
                    detached.Borrower = $"Retired borrower {batch}-{i}";
                }
                previous.Add(CreateRow(-1));
                HeadlessWindow.Pump();
                Require(grid.Items.Count == current.Count, $"Detached collection changed the grid at swap {batch}.");
                for (int i = 0; i < batchSize; i++)
                {
                    Require((current[i].Equipment, current[i].Borrower) == expected[i],
                        $"Detached row changed the current model at swap {batch}, row {i}.");
                    CheckLiveRow(grid, Realized(grid, i), current[i]);
                }
            }
            previous = current;
        }
        return retired;
    }
}
