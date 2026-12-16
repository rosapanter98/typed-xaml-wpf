using System.IO;
using System.Windows;
using System.Windows.Controls;
using EquipmentCheckout.Data;
using EquipmentCheckout.Views;
using TypedXaml.Wpf.Controls;

namespace EquipmentCheckout.Verification;

internal static class LoanWorkspaceSmoke
{
    internal static async Task VerifyAsync(string output)
    {
        // Exercise the real save command against a private database, even in MySQL verification runs.
        string path = Path.Combine(output, "controls-" + Guid.NewGuid().ToString("N") + ".sqlite");
        var repository = CheckoutRepository.ForSqlite(path);
        await repository.InitializeAsync();
        var model = new CheckoutViewModel(repository);
        await model.LoadAsync();
        var view = new LoanWorkspace(model);
        using var host = new HeadlessWindow(view, 1080, 540);
        var sorted = model.Checkouts.OrderBy(r => r.Equipment).ThenBy(r => r.Borrower);
        if (!view.Loans.Items.Cast<Checkout>().SequenceEqual(sorted))
            throw new InvalidOperationException("Multi-key sort did not match the loan list.");
        void CheckPlaceholder()
        {
            var overlay = System.Windows.Documents.AdornerLayer.GetAdornerLayer(view.Query)?.GetAdorners(view.Query)?.Single();
            if (overlay == null || System.Windows.Media.VisualTreeHelper.GetChild(overlay, 0) is not TextBlock hint ||
                view.Query.Template.FindName("Glyph", view.Query) is not TextBlock icon ||
                hint.TranslatePoint(new Point(), view).X <= icon.TranslatePoint(new Point(icon.ActualWidth, 0), view).X)
                throw new InvalidOperationException("The placeholder must clear the leading search icon.");
        }
        CheckPlaceholder();
        AppSmoke.SetText(view.Query, "tripod");
        HeadlessWindow.Pump();
        if (Input.GetIcon(view.Query) != InputIcon.Search || model.LoanSearch != "tripod" ||
            view.Loans.Items.Count != 1 || model.Checkouts.Count != 4)
            throw new InvalidOperationException("Search must filter the view without modifying the source.");
        AppSmoke.SetText(view.Query, "");
        HeadlessWindow.Pump();
        CheckPlaceholder();
        view.Loans.SelectedIndex = 0;
        HeadlessWindow.Pump();
        if (view.Details.Content != view.Loans.SelectedItem || !ReferenceEquals(model.Selection, view.Loans.SelectedItem))
            throw new InvalidOperationException("The detail and draft must follow the same selected loan.");
        AppSmoke.Capture(view, Path.Combine(output, "workspace.png"), 1080, 540);
        if (view.Quantity.Editor is not NumberBox { Minimum: 1, Maximum: 99 } number ||
            view.Borrower.Editor is not TextBox text)
            throw new InvalidOperationException("Incorrect inferred editors.");
        AppSmoke.SetText(text, "Casey Berg");
        number.SetCurrentValue(NumberBox.ValueProperty, 8m);
        HeadlessWindow.Pump();
        if (model.Draft.Borrower != "Casey Berg" || model.Draft.Quantity != 8 ||
            !model.IsDirty || view.Query.IsEnabled || view.Hint.FontWeight != FontWeights.SemiBold)
            throw new InvalidOperationException("Live draft and condition mismatch.");
        AppSmoke.Capture(view, Path.Combine(output, "workspace-edit.png"), 1080, 540);
        if (view.Save.Command is not CommunityToolkit.Mvvm.Input.IAsyncRelayCommand save ||
            !save.CanExecute(null) || model.Selection is not { } selected)
            throw new InvalidOperationException("The primary action must target SaveCommand.");
        await save.ExecuteAsync(null);
        HeadlessWindow.Pump();
        var saved = (await repository.ListAsync()).Single(row => row.Id == selected.Id);
        if (saved is not { Borrower: "Casey Berg", Quantity: 8 } || !Equals(view.Details.Content, saved) ||
            model.IsDirty || !view.Query.IsEnabled || !view.Loans.IsEnabled)
            throw new InvalidOperationException("Saving must persist the draft, refresh detail and unblock the grid.");
        model.NewCheckoutCommand.Execute(null);
        HeadlessWindow.Pump();
        if (view.Details.Content != null || model.Selection != null || model.IsDirty ||
            view.Hint.FontWeight == FontWeights.SemiBold || view.Borrower.Editor is not TextBox { Text.Length: 0 })
            throw new InvalidOperationException("New checkout must reset the detail, draft and condition.");
        Console.WriteLine("Controls workspace smoke passed.");
    }
}
