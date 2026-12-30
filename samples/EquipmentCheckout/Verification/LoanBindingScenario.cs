#if TYPEDXAML_WPF_VERIFY && CHECKOUT_CONTROLS_39
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using EquipmentCheckout.Data;
using EquipmentCheckout.Views;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TypedXaml.Wpf.Diagnostics;

namespace EquipmentCheckout.Verification;

internal static class LoanBindingScenario
{
    internal static async Task EditAndSave(BindingCheck check)
    {
        Program.CreateApplication();
        // A separate database per process keeps the two runs independent of
        // one another and of the user's normal equipment log.
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var database = new CheckoutRepository(new DbContextOptionsBuilder<CheckoutDb>().UseSqlite(connection).Options);
        var view = await LoanWorkspace.OpenAsync(database);
        using var window = new HeadlessWindow(view, 1080, 540);
        var model = (CheckoutViewModel)view.DataContext;
        var id = model.Selection!.Id;
        var editor = (TextBox)view.Borrower.Editor!;
        check.Equal("Initial borrower", model.Selection.Borrower, editor.Text);
        check.True("Can save initial loan", view.Save.IsEnabled);

        editor.SetCurrentValue(TextBox.TextProperty, "");
        check.Drain();
        check.Equal("Cleared draft", "", model.Draft.Borrower);
        check.True("Dirty after edit", view.LoanForm.IsDirty);
        check.True("Save disabled for empty borrower", !view.Save.IsEnabled);
        using (var report = JsonDocument.Parse(BindingProfiler.Explain(view.Save, UIElement.IsEnabledProperty)))
        {
            var causes = report.RootElement.GetProperty("causes").EnumerateArray()
                .Select(cause => cause.GetProperty("code").GetString()).ToArray();
            check.True("Submit command identified", causes.Contains("form-submit"));
            check.True("Save rejection observed", causes.Contains("form-save-command-rejected"));
        }

        const string replacement = "Erin Holm";
        editor.SetCurrentValue(TextBox.TextProperty, replacement);
        check.Drain();
        check.True("Save enabled for corrected borrower", view.Save.IsEnabled);
        check.True("Submitted", await view.LoanForm.TrySaveAsync());
        check.Drain();
        check.Equal("Same selection", id, model.Selection!.Id);
        check.Equal("Reloaded borrower", replacement, ((TextBox)view.Borrower.Editor!).Text);
        check.Equal("Saved borrower", replacement, (await database.FindAsync(id, default))!.Borrower);
        check.True("Clean after save", !view.LoanForm.IsDirty);
        check.Observe("Editor hint", view.Hint.Text);
    }
}
#endif
