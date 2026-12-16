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
        bool ShowsUnsaved() =>
#if CHECKOUT_FORMS_26
            view.Unsaved.IsVisible && !view.Hint.IsVisible;
#else
            view.Hint.FontWeight == FontWeights.SemiBold;
#endif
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
#if CHECKOUT_FORMS_26
        LoanColumns26.Verify();
        var form = view.LoanForm;
        var original = model.Selection!;
        var input = (TextBox)number.Template.FindName("PART_Input", number);
        AppSmoke.SetText(input, "bad");
        if (await form.TrySaveAsync()) throw new InvalidOperationException("An invalid quantity reached Save.");
        HeadlessWindow.Pump();
        AppSmoke.Capture(view, Path.Combine(output, "workspace-invalid.png"), 1080, 540);
        if (!ShowsUnsaved() || view.Reload.IsVisible || !form.IsDirty || !form.HasErrors)
            throw new InvalidOperationException("Rejected input should show a dirty draft without offering database reload.");
        form.Cancel();
        HeadlessWindow.Pump();
        AppSmoke.SetText(text, "Keep this draft");
        HeadlessWindow.Pump();
        form.DiscardPrompt = () => false;
        view.Loans.SelectedIndex = 1;
        HeadlessWindow.Pump();
        if (!form.IsDirty || model.Selection != original || !Equals(view.Loans.SelectedItem, original) ||
            !Equals(view.Details.Content, original) || model.Draft.Borrower != "Keep this draft")
            throw new InvalidOperationException("Refusing navigation should preserve draft, selection and details.");
        form.DiscardPrompt = () => true;
        form.DiscardCommand.Execute(null);
        HeadlessWindow.Pump();
        if (form.IsDirty || model.IsDirty || text.Text != original.Borrower)
            throw new InvalidOperationException("Discard should restore the saved borrower.");
#endif
        AppSmoke.SetText(text, "Casey Berg");
        number.SetCurrentValue(NumberBox.ValueProperty, 8m);
        HeadlessWindow.Pump();
        if (model.Draft.Borrower != "Casey Berg" || model.Draft.Quantity != 8 ||
            !model.IsDirty || view.Query.IsEnabled || !ShowsUnsaved())
            throw new InvalidOperationException("Live draft and condition mismatch.");
        AppSmoke.Capture(view, Path.Combine(output, "workspace-edit.png"), 1080, 540);
#if CHECKOUT_FORMS_26
        if (view.Save.Command != form.SubmitCommand || !view.Save.IsEnabled || model.Selection is not { } selected)
            throw new InvalidOperationException("Save must go through form validation.");
        await repository.SaveAsync(selected with { Borrower = "Another user" });
        if (await form.TrySaveAsync() || !form.HasErrors || !form.IsDirty || model.Draft.Borrower != "Casey Berg" ||
            (await repository.FindAsync(selected.Id, default))?.Borrower != "Another user")
            throw new InvalidOperationException("Stale checkout must block save and preserve both edits.");
        HeadlessWindow.Pump();
        AppSmoke.Capture(view, Path.Combine(output, "workspace-validation.png"), 1080, 540);
        if (!view.Reload.IsVisible || !view.Reload.ConfirmWhen || view.Reload.Command != model.ReloadLoanCommand)
            throw new InvalidOperationException("Reload must be available and guarded for stale edits.");
        await model.ReloadLoanCommand.ExecuteAsync(null);
        HeadlessWindow.Pump();
        if (model.Draft.Borrower != "Another user" || form.IsDirty || view.Reload.IsVisible)
            throw new InvalidOperationException("Reload must rebase the draft on the latest saved loan.");
        AppSmoke.SetText((TextBox)view.Borrower.Editor!, "Casey Berg");
        ((NumberBox)view.Quantity.Editor!).SetCurrentValue(NumberBox.ValueProperty, 8m);
        HeadlessWindow.Pump();
        if (!await form.TrySaveAsync() || model.SaveCommand.ExecutionTask is not { } write)
            throw new InvalidOperationException("Validated save was not dispatched.");
        await write;
        if (form.HasErrors || form.IsDirty) throw new InvalidOperationException("Save did not reset the form.");
#else
        if (view.Save.Command is not CommunityToolkit.Mvvm.Input.IAsyncRelayCommand save ||
            !save.CanExecute(null) || model.Selection is not { } selected)
            throw new InvalidOperationException("The primary action must target SaveCommand.");
        await save.ExecuteAsync(null);
#endif
        HeadlessWindow.Pump();
        var saved = (await repository.ListAsync()).Single(row => row.Id == selected.Id);
        if (saved is not { Borrower: "Casey Berg", Quantity: 8 } || !Equals(view.Details.Content, saved) ||
            model.IsDirty || !view.Query.IsEnabled || !view.Loans.IsEnabled)
            throw new InvalidOperationException("Saving must persist the draft, refresh detail and unblock the grid.");
#if CHECKOUT_FORMS_26
        AppSmoke.SetText((TextBox)view.Borrower.Editor!, "Casey Berg ");
        if (!await form.TrySaveAsync()) throw new InvalidOperationException("Trimmed save did not dispatch.");
        await model.SaveCommand.ExecutionTask!;
        HeadlessWindow.Pump();
        if (form.IsDirty || model.IsDirty || model.Draft.Borrower != "Casey Berg")
            throw new InvalidOperationException("Normalized save should reset the draft.");
        if (!Equals(view.Loans.SelectedItem, saved) || !Equals(view.Details.Content, saved))
            throw new InvalidOperationException("Normalized save dropped the selected loan or its details.");
#endif
        model.NewCheckoutCommand.Execute(null);
        HeadlessWindow.Pump();
        if (view.Details.Content != null || model.Selection != null || model.IsDirty ||
            ShowsUnsaved() || view.Borrower.Editor is not TextBox { Text.Length: 0 })
            throw new InvalidOperationException("New checkout must reset the detail, draft and condition.");
#if CHECKOUT_FORMS_26
        AppSmoke.SetText((TextBox)view.Borrower.Editor!, "New draft");
        form.DiscardPrompt = () => false;
        view.Loans.SelectedIndex = 0;
        HeadlessWindow.Pump();
        if (model.Selection != null || view.Loans.SelectedItem != null || model.Draft.Borrower != "New draft")
            throw new InvalidOperationException("A new unsaved loan was lost.");
        form.DiscardPrompt = () => true;
        view.Loans.SelectedIndex = 0;
        HeadlessWindow.Pump();
        if (model.Selection == null || form.IsDirty || model.Draft.Borrower != model.Selection.Borrower)
            throw new InvalidOperationException("Confirmed navigation must start a fresh draft.");
#endif
        Console.WriteLine("Controls workspace smoke passed.");
    }
}
