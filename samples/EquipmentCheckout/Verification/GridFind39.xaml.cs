using System.Collections.Specialized;
using System.Globalization;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace EquipmentCheckout.Verification;

public partial class GridFind39 : DataGrid
{
    public GridFind39() => InitializeComponent();
}

internal static partial class GridStress
{
    private sealed partial class WorkflowRun
    {
        internal async Task FindAsync()
        {
            Require(CheckoutProbeDesktop.IsPrivate(), "Use the private Checkout desktop.");
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var model = new WorkflowLoans(count, seed);
            var grid = new GridFind39();
            using var host = Host(grid, model);
            grid.SelectedItem = model.Rows[1];
            grid.Items.MoveCurrentToPosition(2);
            var hits = new Samples();
            var misses = new Samples();
            var input = new Samples();
            var resets = 0;
            ((INotifyCollectionChanged)grid.Items).CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Reset) resets++;
            };
            const int warmup = 3;
            for (var step = -warmup; step < steps; step++)
            {
                // An input callback queued during a scan replaces the query. No row
                // from the abandoned search should be revealed afterwards.
                model.EquipmentFilter = model.Rows[count - 2].Equipment;
                await Dispatcher.Yield(DispatcherPriority.Background);
                await Dispatcher.Yield(DispatcherPriority.Input);
                Require(AutomationProperties.GetItemStatus(grid) == "", "A stale result was shown before cancellation.");
                await MeasureAsync("not an equipment number", "No matches", misses);
                await MeasureAsync(model.Rows[^1].Equipment, $"Match in row {count} of {count}", hits);
                Require(grid.ItemContainerGenerator.ContainerFromIndex(count - 1) is DataGridRow row &&
                    ReferenceEquals(row.Item, model.Rows[^1]), "Expected the last match in the viewport.");
                model.EquipmentFilter = "";
                grid.ScrollIntoView(model.Rows[0]);
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                CheckRealization(grid);

                async Task MeasureAsync(string query, string expected, Samples samples)
                {
                    var begin = Sample.Start();
                    model.EquipmentFilter = query;
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    var posted = Sample.Start();
                    await Dispatcher.Yield(DispatcherPriority.Input);
                    if (step >= 0) input.Add(posted);
                    Require(AutomationProperties.GetItemStatus(grid) == "", "Find blocked input until the end of a scan.");
                    await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                    if (step >= 0) samples.Add(begin);
                    var actual = AutomationProperties.GetItemStatus(grid);
                    Require(actual == expected, $"Expected '{expected}', got '{actual}'.");
                    Require(grid.Items.Count == count && resets == 0 && grid.SelectedItem == model.Rows[1] &&
                        grid.Items.CurrentItem == model.Rows[2], "Find changed the view, selection or currency.");
                    CheckRealization(grid);
                }
            }
            Console.WriteLine("GRID " + JsonSerializer.Serialize(new
            {
                Grid = "Find", Rows = count, Steps = steps, Seed = seed, Warmup = warmup, Resets = resets,
                PeakRealized = peak, LastRow = hits.Summary(), Missing = misses.Summary(), InputWait = input.Summary()
            }));
        }
    }
}
