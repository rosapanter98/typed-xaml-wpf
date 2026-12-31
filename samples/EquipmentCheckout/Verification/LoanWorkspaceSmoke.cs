using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EquipmentCheckout.Data;
using EquipmentCheckout.Views;
#if CHECKOUT_CONTROLS_38
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
#endif
using TypedXaml.Wpf.Controls;

namespace EquipmentCheckout.Verification;

internal static class LoanWorkspaceSmoke
{
    internal static async Task VerifyAsync(string output)
    {
        // Workspace edits must not change the records used by the other probes.
        string path = Path.Combine(output, "controls-" + Guid.NewGuid().ToString("N") + ".sqlite");
#if CHECKOUT_CONTROLS_38
        var observer = new WriteObserver();
        var repository = observer.Open(path);
#else
        var repository = CheckoutRepository.ForSqlite(path);
#endif
#if CHECKOUT_CONTROLS_27
        var view = await LoanWorkspace.OpenAsync(repository);
        var model = (CheckoutViewModel)view.DataContext;
        // The sorted collection's current item must not take over a restored loan.
        var restored = new CheckoutViewModel(repository);
        var requested = model.Checkouts[1];
        restored.ApplyRows(model.Checkouts.ToList(), requested.Id);
        var reopened = new LoanWorkspace(restored);
        using (new HeadlessWindow(reopened, 1080, 540))
        {
            if (!ReferenceEquals(requested, reopened.Loans.SelectedItem) ||
                !ReferenceEquals(requested, restored.Selection) || !ReferenceEquals(requested, reopened.Details.Content) ||
                restored.Draft.Equipment != requested.Equipment)
                throw new InvalidOperationException("Opening a sorted grid replaced the restored loan or draft.");
        }
#else
        await repository.InitializeAsync();
        var model = new CheckoutViewModel(repository);
        await model.LoadAsync();
        var view = new LoanWorkspace(model);
#endif
        using var host = new HeadlessWindow(view, 1080, 540);
#if CHECKOUT_CONTROLS_39
        if (Form.GetSelectionKeyMatcher(view.Loans) is not { } match ||
            match("Id", model.Checkouts[0], model.Checkouts[0].Id) != true ||
            match("Borrower", model.Checkouts[0], model.Checkouts[0].Id) != null)
            throw new InvalidOperationException("The loan grid must match typed keys only for its declared path.");
#endif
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
#if CHECKOUT_CONTROLS_27
        if (view.Query.Template.FindName("PART_ClearButton", view.Query) is not Button { IsVisible: true } clear)
            throw new InvalidOperationException("Search must offer a clear button.");
#else
        if (Input.GetIcon(view.Query) != InputIcon.Search) throw new InvalidOperationException("Missing search icon.");
#endif
        if (model.LoanSearch != "tripod" ||
            view.Loans.Items.Count != 1 || model.Checkouts.Count != 4)
            throw new InvalidOperationException("Search must filter the view without modifying the source.");
#if CHECKOUT_CONTROLS_27
        clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
#else
        AppSmoke.SetText(view.Query, "");
#endif
        HeadlessWindow.Pump();
        CheckPlaceholder();
        if (view.Loans.Items.Count != 4 || model.LoanSearch.Length != 0)
            throw new InvalidOperationException("Clear should restore every loan.");
        view.Loans.SelectedIndex = 0;
        HeadlessWindow.Pump();
        if (view.Details.Content != view.Loans.SelectedItem || !ReferenceEquals(model.Selection, view.Loans.SelectedItem))
            throw new InvalidOperationException("The detail and draft must follow the same selected loan.");
        AppSmoke.Capture(view, Path.Combine(output, "workspace.png"), 1080, 540);
#if CHECKOUT_CONTROLS_27
        view.Commands.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        HeadlessWindow.Pump();
        var palette = view.Palette;
#if CHECKOUT_CONTROLS_39
        const int commandCount = 4;
        if (view.NewCheckout.Command is not GuardedCommand guard || guard.Form != view.LoanForm ||
            guard.Command != model.NewCheckoutCommand || view.NewAction.Command != guard ||
            view.NewAction.Gesture is not { Key: Key.N, Modifiers: ModifierKeys.Control } ||
            !Equals(view.NewCheckout.ToolTip, view.NewAction.DisplayShortcut) ||
            view.LoanForm.Validator == null || view.LoanForm.SaveHandler == null)
            throw new InvalidOperationException("The form handlers and both routes to New checkout must be bound.");
#else
        const int commandCount = 3;
#endif
        if (!palette.IsOpen || palette.Items.Count != commandCount || palette.SelectedIndex != 0 ||
            ((PaletteCommand)palette.Items[0]).Command != view.LoanForm.SubmitCommand ||
            ((PaletteCommand)palette.Items[1]).Command != view.LoanForm.DiscardCommand)
            throw new InvalidOperationException("Workspace commands must respect the form.");
        AppSmoke.Capture(view, Path.Combine(output, "workspace-commands.png"), 1080, 540);
        var filter = (TextBox)palette.Template.FindName("PART_Search", palette);
        AppSmoke.SetText(filter, "copy");
        HeadlessWindow.Pump();
        if (!palette.HasMatches || palette.SelectedItem is not PaletteCommand copy ||
            copy.Command != view.CopyId.Command || !copy.IsEnabled)
            throw new InvalidOperationException("Copy shortcut, button and palette must agree.");
#if CHECKOUT_CONTROLS_37
        if (palette.GestureScope != view.Workspace || view.InputBindings.Count != 0)
            throw new InvalidOperationException($"Unexpected palette scope {palette.GestureScope?.Name}, input bindings {view.InputBindings.Count}.");
        if (palette.OpenGesture is not { Key: System.Windows.Input.Key.K, Modifiers: System.Windows.Input.ModifierKeys.Control } ||
            copy.Gesture is not { Key: System.Windows.Input.Key.C,
                Modifiers: System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift })
            throw new InvalidOperationException("Workspace shortcuts must come from the palette.");
        if (!Equals(view.CopyId.ToolTip, copy.DisplayShortcut) || string.IsNullOrEmpty(palette.OpenGestureText) ||
            !Equals(view.Commands.ToolTip, palette.OpenGestureText))
            throw new InvalidOperationException($"Expected keyboard hints, got '{view.CopyId.ToolTip}' and '{view.Commands.ToolTip}'.");
#else
        if (view.InputBindings[0].Command != copy.Command)
            throw new InvalidOperationException("The workspace binding must use the palette command.");
#endif
        model.CopyText = _ => throw new System.Runtime.InteropServices.ExternalException();
        palette.Close();
        copy.Command.Execute(null);
        HeadlessWindow.Pump();
        if (!view.CopyFeedback.IsVisible || view.CopyFeedback.Text != "Clipboard busy. Try again." || !view.CopyId.IsEnabled)
            throw new InvalidOperationException("A failed copy should explain the failure and allow retry.");
        AppSmoke.Capture(view, Path.Combine(output, "workspace-clipboard-busy.png"), 1080, 540);
        string? copied = null;
        model.CopyText = value => copied = value;
        view.CopyId.Command.Execute(null);
        HeadlessWindow.Pump();
        if (copied != model.Selection!.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
            !view.CopyFeedback.IsVisible || view.CopyFeedback.Text != "ID copied")
            throw new InvalidOperationException("A successful retry must copy the saved ID and replace the error.");
        view.Loans.SelectedIndex = 1;
        HeadlessWindow.Pump();
        if (view.CopyFeedback.Text.Length != 0)
            throw new InvalidOperationException("Copy feedback belongs to the previously selected loan.");
        view.Loans.SelectedIndex = 0;
        HeadlessWindow.Pump();
#endif
        if (view.Quantity.Editor is not NumberBox { Minimum: 1, Maximum: 99 } number ||
            view.Borrower.Editor is not TextBox text)
            throw new InvalidOperationException("Incorrect inferred editors.");
#if CHECKOUT_FORMS_26
        LoanColumns26.Verify();
        var form = view.LoanForm;
        var original = model.Selection!;
#if CHECKOUT_CONTROLS_37
        if (Form.GetGuardSelection(view.Loans) != form || view.Unsaved.Target != form || view.Unsaved.HasItems)
            throw new InvalidOperationException("The clean draft must own the selection guard and an empty change summary.");
#endif
        var input = (TextBox)number.Template.FindName("PART_Input", number);
        AppSmoke.SetText(input, "bad");
        if (await form.TrySaveAsync()) throw new InvalidOperationException("An invalid quantity reached Save.");
        HeadlessWindow.Pump();
        AppSmoke.Capture(view, Path.Combine(output, "workspace-invalid.png"), 1080, 540);
        if (!ShowsUnsaved() || view.Reload.IsVisible || !form.IsDirty || !form.HasErrors)
            throw new InvalidOperationException("Rejected input should show a dirty draft without offering database reload.");
#if CHECKOUT_CONTROLS_37
        if (view.Unsaved.Items.Count != 1)
            throw new InvalidOperationException("A rejected quantity must appear in the change summary.");
        form.DiscardPrompt = () => false;
        view.Loans.SelectedIndex = 1;
        HeadlessWindow.Pump();
        if (input.Text != "bad" || !ReferenceEquals(view.Loans.SelectedItem, original) || model.Selection != original ||
            !form.HasErrors || !form.IsDirty || view.Unsaved.Items.Count != 1)
            throw new InvalidOperationException("Keeping a rejected quantity must restore the selection and pending input.");
        form.DiscardPrompt = () => true;
        view.Loans.SelectedIndex = 1;
        HeadlessWindow.Pump();
        if (model.Selection == original || !ReferenceEquals(model.Selection, view.Loans.SelectedItem) ||
            form.IsDirty || form.HasErrors || view.Unsaved.HasItems)
            throw new InvalidOperationException("Discarding a rejected quantity must load the selected record cleanly.");
        view.Loans.SelectedIndex = 0;
        HeadlessWindow.Pump();
        if (model.Selection != original || form.IsDirty)
            throw new InvalidOperationException("Returning to the saved checkout should not start a new draft.");
        // The form rebuilds its inferred editors when the selected draft changes.
        text = (TextBox)view.Borrower.Editor!;
        number = (NumberBox)view.Quantity.Editor!;
#endif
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
#if CHECKOUT_CONTROLS_37
        if (view.Unsaved.Items.Count != 2)
            throw new InvalidOperationException("Borrower and quantity must both be reviewable before saving.");
#endif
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
#if CHECKOUT_CONTROLS_38
        // A second connection changes the same loan after validation, immediately before the UPDATE.
        var draft = model.Draft;
        var current = model.Selection!;
        var competing = current with { Borrower = "Concurrent change" };
        AppSmoke.SetText((TextBox)view.Borrower.Editor!, "Local change");
        observer.BeforeSave = () => CheckoutRepository.ForSqlite(path).SaveAsync(competing);
        if (await form.TrySaveAsync() || !form.HasErrors || !form.IsDirty || model.IsBusy ||
            !ReferenceEquals(model.Draft, draft) || draft.Borrower != "Local change" ||
            !ReferenceEquals(model.Selection, current) || await repository.FindAsync(current.Id, default) != competing)
            throw new InvalidOperationException("A change after validation must preserve both the saved loan and the local draft.");
        HeadlessWindow.Pump();
#if CHECKOUT_CONTROLS_311
        if (form.Errors.Single() is not { MemberName: nameof(CheckoutDraft.Borrower), LinkText: "Review Borrower" } conflict ||
            view.Borrower.ErrorMessage != conflict.Message || form.IsRefreshPending)
            throw new InvalidOperationException("A rejected write must identify the conflicting field and keep the draft.");
        AppSmoke.Capture(view, Path.Combine(output, "workspace-write-conflict.png"), 1080, 540);
#endif
        if (!view.Reload.IsVisible || !view.Reload.ConfirmWhen || !view.Reload.IsEnabled)
            throw new InvalidOperationException("A conflict during the write must offer the same guarded reload.");
        await model.ReloadLoanCommand.ExecuteAsync(null);
        HeadlessWindow.Pump();
        if (model.Selection != competing || form.IsDirty || form.HasErrors || view.Reload.IsVisible)
            throw new InvalidOperationException("Reload after a write conflict must restore the latest loan.");
        Console.WriteLine("PASS  A competing SQLite update after validation preserved both edits and offered reload.");
#endif
        AppSmoke.SetText((TextBox)view.Borrower.Editor!, "Casey Berg");
        ((NumberBox)view.Quantity.Editor!).SetCurrentValue(NumberBox.ValueProperty, 8m);
        HeadlessWindow.Pump();
#if CHECKOUT_CONTROLS_38
        if (form.SaveHandler == null || !view.Unsaved.AllowRevert || !await form.TrySaveAsync())
            throw new InvalidOperationException("The guarded form must await the real save and support field reversion.");
#else
        if (!await form.TrySaveAsync() || model.SaveCommand.ExecutionTask is not { } write)
            throw new InvalidOperationException("Validated save was not dispatched.");
        await write;
#endif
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
#if !CHECKOUT_CONTROLS_38
        await model.SaveCommand.ExecutionTask!;
#endif
        HeadlessWindow.Pump();
        if (form.IsDirty || model.IsDirty || model.Draft.Borrower != "Casey Berg")
            throw new InvalidOperationException("Normalized save should reset the draft.");
        if (!Equals(view.Loans.SelectedItem, saved) || !Equals(view.Details.Content, saved))
            throw new InvalidOperationException("Normalized save dropped the selected loan or its details.");
#if CHECKOUT_CONTROLS_38
        var target = view.Loans.Items.Cast<Checkout>().First(row => row.Id != saved.Id);
        AppSmoke.SetText((TextBox)view.Borrower.Editor!, "Robin Berg");
        form.SelectionPrompt = () => FormSelectionChoice.Save;
        view.Loans.SelectedItem = target;
        HeadlessWindow.Pump();
        for (int i = 0; i < 200 && model.Selection?.Id != target.Id && !form.HasErrors; i++)
        {
            await Task.Delay(25);
            HeadlessWindow.Pump();
        }
        form.SelectionPrompt = null;
        if ((await repository.FindAsync(saved.Id, default))?.Borrower != "Robin Berg")
            throw new InvalidOperationException($"Guarded selection did not persist the write. Dirty {form.IsDirty}, errors {form.HasErrors}, status {model.Status}.");
        if (form.IsDirty || form.HasErrors || model.Selection?.Id != target.Id || ReferenceEquals(model.Selection, target) ||
            !ReferenceEquals(model.Selection, view.Loans.SelectedItem) || !ReferenceEquals(view.Details.Content, model.Selection))
            throw new InvalidOperationException($"Save and switch must resolve to the freshly loaded loan {target.Id}. Got {model.Selection?.Id}.");
#endif
#endif
#if CHECKOUT_CONTROLS_39
        await VerifyGuardedCommand(view, model, repository);
#else
        model.NewCheckoutCommand.Execute(null);
#endif
        HeadlessWindow.Pump();
#if CHECKOUT_CONTROLS_27
        if (view.CopyId.IsEnabled) throw new InvalidOperationException("New drafts have no saved ID.");
#endif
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
#if CHECKOUT_CONTROLS_38
        await RetryInterruptedInsert(path);
        Console.WriteLine("PASS  Save before switching and retry after an interrupted insert.");
#endif
#if CHECKOUT_CONTROLS_311
        await RetryRefreshOnly(view, model, observer, repository, output);
#endif
        Console.WriteLine("Controls workspace smoke passed.");
    }

#if CHECKOUT_CONTROLS_39
    private static async Task VerifyGuardedCommand(LoanWorkspace view, CheckoutViewModel model, CheckoutRepository repository)
    {
        var form = view.LoanForm;
        var original = model.Selection!;
        var draft = model.Draft;
        AppSmoke.SetText((TextBox)view.Borrower.Editor!, "Erin Holm");
        var prompts = 0;
        form.SelectionPrompt = () => { prompts++; return FormSelectionChoice.KeepEditing; };
        view.NewCheckout.Command.Execute(null);
        HeadlessWindow.Pump();
        if (prompts != 1 || !form.IsDirty || model.Draft != draft || model.Draft.Borrower != "Erin Holm" ||
            !ReferenceEquals(model.Selection, original) || (await repository.FindAsync(original.Id, default)) != original)
            throw new InvalidOperationException("Keep editing must leave the draft and the saved loan alone.");

        form.SelectionPrompt = () => { prompts++; return FormSelectionChoice.Save; };
        // Check the authored Ctrl+N above, then exercise its palette route with
        // an unmodified routed event so this probe needs no physical keys.
        var gesture = view.NewAction.Gesture;
        var shortcut = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(view.Workspace),
            Environment.TickCount, Key.F9) { RoutedEvent = Keyboard.KeyDownEvent };
        try
        {
            view.NewAction.Gesture = new KeyGesture(Key.F9);
            view.Workspace.RaiseEvent(shortcut);
        }
        finally { view.NewAction.Gesture = gesture; }
        if (!shortcut.Handled) throw new InvalidOperationException("The palette must handle the guarded shortcut.");
        for (int i = 0; i < 200 && model.Selection != null && !form.HasErrors; i++)
            await Task.Delay(25);
        form.SelectionPrompt = null;
        HeadlessWindow.Pump();
        if (prompts != 2 || model.Selection != null || form.IsDirty || form.HasErrors || model.SaveCommand.ExecutionTask != null ||
            (await repository.FindAsync(original.Id, default)) != (original with { Borrower = "Erin Holm" }))
            throw new InvalidOperationException($"New checkout must wait for its handler. Prompts {prompts}, status {model.Status}.");
        Console.WriteLine("PASS  Typed handlers and a shared guarded command preserved the draft and awaited the SQLite write.");
    }
#endif

#if CHECKOUT_CONTROLS_38
    private static async Task RetryInterruptedInsert(string path)
    {
        using var cancel = new CancellationTokenSource();
        var observer = new WriteObserver();
        var repository = observer.Open(path);
        var model = new CheckoutViewModel(repository);
        var draft = model.Draft;
        draft.Equipment = "Spare lens";
        draft.Borrower = "Morgan";
        var count = (await repository.ListAsync()).Count;
        try
        {
            await model.SaveLoanAsync(draft, new CancellationToken(canceled: true));
            throw new InvalidOperationException("The save should have been cancelled before submission.");
        }
        catch (OperationCanceledException) { }
        if ((await repository.ListAsync()).Count != count)
            throw new InvalidOperationException("A pre-cancelled loan reached the database.");

        // Interrupt after the actual insert, before the new row can become the selection.
        observer.OnSaved = () => { draft.Borrower = "Revised"; cancel.Cancel(); };
        var interrupted = await model.SaveLoanAsync(draft, cancel.Token);
        var inserted = (await repository.ListAsync()).Single(row => row.Equipment == "Spare lens");
#if CHECKOUT_CONTROLS_311
        if (!interrupted.Succeeded || !interrupted.IsRefreshPending ||
#else
        if (interrupted.Succeeded ||
#endif
            !ReferenceEquals(draft, model.Draft) || model.Selection != null ||
            inserted.Borrower != "Morgan" || draft.Borrower != "Revised")
            throw new InvalidOperationException("A late cancellation replaced newer input.");
        if ((await model.ValidateLoanAsync(draft, default)).Any())
            throw new InvalidOperationException("Retrying a committed insert reported a false conflict.");

        // The retry has no selection. It must compare against the committed insert
        // even when the competing change predates the new write context.
        var competing = inserted with { Returned = true };
        await repository.SaveAsync(competing, inserted);
        if ((await model.SaveLoanAsync(draft, default)).Succeeded || !model.LoanChanged ||
            draft.PendingRefresh != inserted || await repository.FindAsync(inserted.Id, default) != competing)
            throw new InvalidOperationException("A stale retry must not overwrite a checkout returned by another user.");
        await repository.SaveAsync(inserted, competing);
        var retried = await model.SaveLoanAsync(draft, default);
        var rows = await repository.ListAsync();
        if (!retried.Succeeded || model.Selection?.Id != inserted.Id || rows.Count != count + 1 ||
            rows.Single(row => row.Id == inserted.Id).Borrower != "Revised")
            throw new InvalidOperationException("Retry must update the committed row exactly once.");
    }

#if CHECKOUT_CONTROLS_311
    private static async Task RetryRefreshOnly(LoanWorkspace view, CheckoutViewModel model, WriteObserver observer,
        CheckoutRepository repository, string output)
    {
        model.NewCheckoutCommand.Execute(null);
        var form = view.LoanForm;
        var draft = model.Draft;
        draft.Equipment = "Inspection camera";
        draft.Borrower = "Haley ";
        HeadlessWindow.Pump();
        double Center(FrameworkElement editor) => editor.TranslatePoint(new Point(0, editor.ActualHeight / 2), view).Y;
        if (view.Returned.Editor is not CheckBox box || Math.Abs(Center(box) - Center(view.Borrower.Editor!)) > 1)
            throw new InvalidOperationException("The generated checkbox must align with its neighboring editor.");
        var top = form.TranslatePoint(new Point(), view).Y;
        var count = (await repository.ListAsync()).Count;
        int writes = observer.Writes;
        observer.OnSaved = () => observer.Reads.FailNext = true;
        if (await form.TrySaveAsync())
            throw new InvalidOperationException("A failed refresh must not authorize navigation.");
        HeadlessWindow.Pump();
        AppSmoke.Capture(view, Path.Combine(output, "workspace-refresh.png"), 1080, 540);
        if (!form.IsRefreshPending || !view.RefreshNotice.IsVisible || !view.RetryRefresh.IsEnabled ||
            view.RetryRefresh.Command != form.RetryRefreshCommand || string.IsNullOrWhiteSpace(view.RefreshMessage.Text) ||
            form.HasErrors || form.IsDirty || model.IsDirty || view.Save.IsVisible || await form.TrySaveAsync() ||
            draft.PendingRefresh is not { Borrower: "Haley" } committed || !ReferenceEquals(draft, model.Draft))
            throw new InvalidOperationException("An insert with a failed read must offer refresh instead of another write.");
        if (Math.Abs(form.TranslatePoint(new Point(), view).Y - top) > 1)
            throw new InvalidOperationException("A retry that fits the footer must not move the editor.");
        view.RefreshNotice.MaxWidth = 300;
        HeadlessWindow.Pump();
        var messageEnd = view.RefreshMessage.TranslatePoint(new Point(view.RefreshMessage.ActualWidth, 0), view.RefreshNotice).X;
        if (view.RefreshMessage.ActualHeight <= view.RetryRefresh.ActualHeight ||
            messageEnd >= view.RetryRefresh.TranslatePoint(new Point(), view.RefreshNotice).X)
            throw new InvalidOperationException("A narrow footer must wrap the notice and keep the retry action clear.");
        view.RefreshNotice.ClearValue(FrameworkElement.MaxWidthProperty);
        draft.Borrower = "Different borrower";
        HeadlessWindow.Pump();
        if (view.RefreshNotice.IsVisible || !view.Save.IsVisible || !form.IsDirty || await form.TryRefreshAsync())
            throw new InvalidOperationException("A newer edit must show ordinary actions without the saved notice.");
        form.Cancel();
        HeadlessWindow.Pump();
        observer.Reads.FailNext = true;
        if (await form.TryRefreshAsync() || !form.IsRefreshPending || !view.RetryRefresh.IsEnabled ||
            !ReferenceEquals(model.Draft, draft) || observer.Writes != writes + 1)
            throw new InvalidOperationException("Even a second failed read must remain retryable without another insert.");
        view.RetryRefresh.Command.Execute(null);
        for (int i = 0; i < 200 && form.IsRefreshing; i++) await Task.Delay(25);
        HeadlessWindow.Pump();
        var rows = await repository.ListAsync();
        if (form.IsRefreshPending || view.RefreshNotice.IsVisible || form.IsDirty || form.HasErrors ||
            model.Selection != committed || model.Draft == draft || observer.Writes != writes + 1 ||
            rows.Count != count + 1 || rows.Single(x => x.Id == committed.Id) != committed || await form.TryRefreshAsync())
            throw new InvalidOperationException("Retry must select the committed checkout without another insert or update.");
        Console.WriteLine("PASS  A committed checkout survived two failed reads. Refresh selected it with exactly one SQLite write.");
    }

    private sealed class ReadObserver : DbCommandInterceptor
    {
        public bool FailNext { get; set; }
        public override ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command, CommandEventData eventData,
            InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new InvalidOperationException("The list is temporarily unavailable.");
            }
            return ValueTask.FromResult(result);
        }
    }
#endif

    private sealed class WriteObserver : SaveChangesInterceptor
    {
#if CHECKOUT_CONTROLS_311
        public ReadObserver Reads { get; } = new();
        public int Writes { get; private set; }
        internal CheckoutRepository Open(string path) => new(new DbContextOptionsBuilder<CheckoutDb>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = path }.ToString()).AddInterceptors(this, Reads).Options);
#else
        internal CheckoutRepository Open(string path) => new(new DbContextOptionsBuilder<CheckoutDb>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = path }.ToString()).AddInterceptors(this).Options);
#endif

        public Func<Task>? BeforeSave { get; set; }
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var before = BeforeSave;
            BeforeSave = null;
            if (before != null) await before();
            return result;
        }

        public Action? OnSaved { get; set; }
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
#if CHECKOUT_CONTROLS_311
            Writes++;
#endif
            OnSaved?.Invoke();
            OnSaved = null;
            return ValueTask.FromResult(result);
        }
    }
#endif
}
