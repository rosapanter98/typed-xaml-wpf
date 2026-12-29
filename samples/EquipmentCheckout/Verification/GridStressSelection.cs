#if CHECKOUT_CONTROLS_38
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Threading;
using EquipmentCheckout.Data;
using EquipmentCheckout.Views;
using Microsoft.EntityFrameworkCore;
using TypedXaml.Wpf.Controls;

namespace EquipmentCheckout.Verification;

internal static partial class GridStress
{
    private static async Task MeasureSaveAndSwitchAsync(int count, int steps)
    {
        Require(CheckoutProbeDesktop.IsPrivate(), "Use the private Checkout desktop.");
        // A missing database provider makes any accidental I/O in this workload fail.
        var model = new CheckoutViewModel(new CheckoutRepository(new DbContextOptionsBuilder<CheckoutDb>().Options));
        model.ApplyRows(Enumerable.Range(1, count).Select(i => new Checkout(i, $"Camera {i:D7}", "Casey", 1, false)).ToList());
        var view = new LoanWorkspace(model);
        using var host = new HeadlessWindow(view, 1080, 540);
        var grid = view.Loans;
        var form = view.LoanForm;
        Require(grid.Items.Count == count && Form.GetSelectionKeyPath(grid) == nameof(Checkout.Id) &&
            Form.GetGuardSelection(grid) == form, "Missing keyed selection guard.");
#if CHECKOUT_CONTROLS_39
        Require(Form.GetSelectionKeyMatcher(grid) != null, "Expected the compiled key comparison.");
#endif
        var saves = 0;
        form.Validator = null;
        form.SelectionPrompt = () => FormSelectionChoice.Save;
        form.SaveHandler = (draft, _) =>
        {
            Require(ReferenceEquals(draft, model.Draft) && ((CheckoutDraft)draft).Borrower == "Morgan",
                "The guard saved the wrong draft.");
            saves++;
            return Task.FromResult(FormSaveResult.Saved());
        };

        const int warmup = 8;
        var elapsed = new Samples();
        var peak = 0;
        for (var step = -warmup; step < steps; step++)
        {
            var target = (Checkout)grid.Items[ReferenceEquals(grid.SelectedItem, grid.Items[0]) ? 1 : 0];
            AppSmoke.SetText((TextBox)view.Borrower.Editor!, "Morgan");
            Require(form.IsDirty && model.IsDirty, "Expected pending edits before switching.");
            var start = Sample.Start();
            grid.SelectedItem = target;
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            if (step >= 0) elapsed.Add(start);
            Require(saves == step + warmup + 1 && !form.HasErrors && !form.IsDirty &&
                ReferenceEquals(model.Selection, target) && ReferenceEquals(grid.SelectedItem, target) &&
                ReferenceEquals(view.Details.Content, target) && model.Draft.Borrower == target.Borrower,
                "The new draft must open once, after the previous draft was saved.");
            var realized = HeadlessWindow.Descendants<DataGridRow>(grid).Count();
            Require(realized is > 0 and <= 40, "Unexpected row realization during selection.");
            peak = Math.Max(peak, realized);
        }
        Console.WriteLine("GRID " + JsonSerializer.Serialize(new
        {
            Grid = "SaveAndSwitch", Rows = count, Steps = steps, Warmup = warmup,
            PeakRealized = peak, Saves = saves, Switch = elapsed.Summary()
        }));
    }
}
#endif
