using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static partial class FormDraftChecks
{
    private static async Task Revert(ChangeSummary summary, string label)
    {
        var button = Children<Button>(summary).Single(b => AutomationProperties.GetName(b) == "Revert " + label);
        Check(button.IsEnabled, "A pending field must be individually revertible.");
        ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
        await Settle();
    }

    private static async Task SaveAndSwitch(Window window)
    {
        Loan[] rows = [new("Ada") { Id = 1 }, new("Casey") { Id = 2 }, new("Lee") { Id = 3 }];
        var model = new Workspace(rows[0]);
        var grid = new DataGrid
        {
            ItemsSource = rows, DataContext = model, AutoGenerateColumns = false,
            SelectionMode = DataGridSelectionMode.Single, IsSynchronizedWithCurrentItem = false,
            IsReadOnly = true, CanUserAddRows = false,
            Columns = { new DataGridTextColumn { Header = "Borrower", Binding = new Binding(nameof(Loan.Borrower)) } }
        };
        grid.SetBinding(DataGrid.SelectedItemProperty, new Binding(nameof(Workspace.Selection))
        {
            Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit
        });
        var name = new Field { Bind = nameof(Loan.Borrower), Margin = new Thickness(0, 0, 0, 8) };
        var quantity = new Field { Bind = nameof(Loan.Quantity) };
        var summary = new ChangeSummary { AllowRevert = true, Margin = new Thickness(0, 12, 0, 0) };
        var draft = new Loan("Ada");
        var form = new Form
        {
            Edit = draft, ConfirmDiscard = true, Children = { name, quantity, summary }
        };
        var panel = new Border { Background = Brushes.White, Padding = new Thickness(20), Child = form };
        var workspace = new Grid { Children = { new StackPanel { Children = { panel, grid } } } };
        window.Width = 580;
        window.Content = workspace;
        Form.SetGuardSelection(grid, form);
        Form.SetSelectionKeyPath(grid, nameof(Loan.Id));
        var calls = 0;
        form.SaveHandler = (value, token) =>
        {
            calls++;
            return Task.FromResult(FormSaveResult.Failed("Write denied."));
        };
        Check(!Form.SaveHandlerProperty.IsValidValue(form.SaveHandler + form.SaveHandler),
            "A form must not invoke a multicast save and observe only its final result.");
        try
        {
            await Settle();
            var text = (TextBox)name.Editor!;
            text.Text = "Morgan";
            quantity.Editor!.SetCurrentValue(NumberBox.ValueProperty, 7m);
            await Settle();
            Check(form.IsDirty && summary.Items.Count == 2, "Both form edits must be pending.");
            Program.Render(panel, "form-changes", scale: 2);

            async Task Choose(string button, bool capture = false)
            {
                var answer = window.Dispatcher.InvokeAsync(() =>
                {
                    var popup = window.OwnedWindows.Cast<Window>().Single();
                    try
                    {
                        var dialog = (ContentDialog)popup.Content;
                        if (capture) Program.Render(dialog, "form-switch", scale: 2);
                        ((Button)dialog.Template.FindName(button, dialog)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    finally { if (popup.IsVisible) popup.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                grid.SelectedIndex = 1;
                await answer;
                await Settle();
            }
            await Choose("PART_Cancel", capture: true);
            Check(model.Writes == 0 && grid.SelectedIndex == 0 && form.IsDirty, "Keep editing retains the draft.");
            await Choose("PART_Confirm");
            Check(calls == 1 && form.Errors.Any(e => e.Message == "Write denied.") && form.IsDirty &&
                model.Writes == 0 && grid.SelectedIndex == 0, "An explicit save failure must leave the draft selected.");

            draft.RejectWrite = new InvalidOperationException("Locked.");
            await Revert(summary, "Borrower");
            Check(draft.Borrower == "Morgan" && form.IsDirty && form.Errors.Any(e => e.MemberName == "Borrower"),
                "A rejecting setter must not mark the field as reverted.");
            draft.RejectWrite = null;
            await Revert(summary, "Borrower");
            Check(draft.Borrower == "Ada" && text.Text == "Ada" && draft.Quantity == 7 && form.IsDirty &&
                summary.Items.Count == 1 && !form.HasErrors, "Revert only the chosen property.");
            await Choose("PART_Secondary");
            Check(calls == 1 && model.Writes == 1 && grid.SelectedIndex == 1 && draft.Quantity == 1 && !form.IsDirty,
                "Discard restores the remaining property and changes rows without saving.");
            model.Select(rows[0]);
            text.Text = "A changed loan";
            await Settle();
            form.SelectionPrompt = () => FormSelectionChoice.Save;
            form.Validator = (_, _) => Task.FromResult<IEnumerable<FormError>>([new("Invalid borrower.", "Borrower")]);
            grid.SelectedIndex = 1;
            await Settle();
            Check(calls == 1 && model.Writes == 1 && grid.SelectedIndex == 0 && form.HasErrors && form.IsDirty,
                "A rejected draft must never reach persistence.");
            form.Validator = null;
            form.SaveHandler = (_, _) => throw new InvalidOperationException("Offline.");
            grid.SelectedIndex = 1;
            await Settle();
            Check(form.Errors.Any(e => e.Message == "Offline.") && model.Writes == 1 &&
                grid.SelectedIndex == 0 && form.IsDirty && !form.IsSaving, "Provider errors must not navigate.");

            var pending = new TaskCompletionSource<FormSaveResult>();
            form.SaveHandler = (_, _) => { calls++; return pending.Task; };
            var next = new GuardWorkspace.ActionCommand();
            var guarded = new GuardedCommand { Form = form, Command = next };
            var guardButton = new Button { Command = guarded };
            grid.SelectedIndex = 1;
            guarded.Execute("New");
            Check(!guardButton.IsEnabled && !guarded.CanExecute(null) && !await form.TryLeaveAsync() && next.Calls.Count == 0,
                "The grid owns the leave decision even before its deferred write starts.");
            await Settle();
            grid.SelectedIndex = 2;
            window.Close();
            Check(window.IsVisible && form.IsSaving && !text.IsEnabled && !form.DiscardCommand.CanExecute(null) &&
                !await form.TrySaveAsync() && !form.TryDiscard() && calls == 2 && model.Writes == 1 && grid.SelectedIndex == 0,
                "Do not allow a second click, write, discard or close to overtake the pending save.");
            // The busy overlay removes its "disabled" animation on the next WPF timing pass.
            var switched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void SelectionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (model.Selection == rows[1]) switched.TrySetResult();
            }
            model.PropertyChanged += SelectionChanged;
            State.SetLoading(workspace, true);
            Check(!grid.IsEnabled, "Loading must prevent navigation until the write completes.");
            State.SetLoading(workspace, false);
            pending.SetResult(FormSaveResult.Saved());
            await switched.Task.WaitAsync(TimeSpan.FromSeconds(3));
            model.PropertyChanged -= SelectionChanged;
            await Settle();
            Check(model.Writes == 2 && model.Selection == rows[1] && grid.SelectedIndex == 1 &&
                !form.IsDirty && !form.IsSaving && text.IsEnabled, "Save must accept and publish the first request exactly once.");
            Check(guardButton.IsEnabled && guarded.CanExecute(null) && next.Calls.Count == 0,
                "The command must become available again after the grid finishes switching.");
            text.Text = "New draft";
            form.Cancel();
            Check(text.Text == "A changed loan", "Successful persistence must establish the new baseline.");

            model.Select(rows[0]);
            text.Text = "Replacement";
            pending = new();
            grid.SelectedIndex = 1;
            await Settle();
            form.Edit = new Loan("Unrelated");
            pending.SetResult(FormSaveResult.Saved());
            await Settle();
            Check(model.Writes == 2 && grid.SelectedIndex == 0 && ((Loan)form.Edit).Borrower == "Unrelated",
                "An unrelated replacement must supersede the pending row change.");

            ((TextBox)name.Editor!).Text = "Again";
            pending = new();
            grid.SelectedIndex = 1;
            await Settle();
            ((TextBox)name.Editor!).Text = "Newer";
            pending.SetResult(FormSaveResult.Saved());
            await Settle();
            Check(form.IsDirty && model.Writes == 2 && ((Loan)form.Edit).Borrower == "Newer",
                "An older save must not accept or navigate over a newer edit.");

            pending = new();
            grid.SelectedIndex = 1;
            await Settle();
            ((Loan)form.Edit).Quantity = 15;
            pending.SetResult(FormSaveResult.Saved());
            await Settle();
            Check(form.IsDirty && model.Writes == 2 && ((Loan)form.Edit).Quantity == 15,
                "An unannounced model edit during a write must not be accepted as saved.");

            using (var cancel = new CancellationTokenSource())
            {
                pending = new();
                var writing = form.TrySaveAsync(cancel.Token);
                cancel.Cancel();
                pending.SetResult(FormSaveResult.Saved());
                try
                {
                    await writing;
                    throw new InvalidOperationException("Save cancellation was lost.");
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
                Check(form.IsDirty && !form.IsSaving, "Cancellation must preserve the draft.");
            }

            var attempts = calls;
            var compared = 0;
            Form.SetSelectionKeyMatcher(grid, (path, row, key) =>
            {
                if (path != nameof(Loan.Id)) return null;
                compared++;
                return ((Loan)row).Id == (int)key;
            });
            Form.SetSelectionKeyPath(grid, nameof(Loan.Quantity));
            grid.SelectedIndex = 1;
            await Settle();
            Check(form.IsDirty && form.HasErrors && calls == attempts && model.Writes == 2 && grid.SelectedIndex == 0,
                "Reject an ambiguous destination before submitting the write.");
            Form.SetSelectionKeyPath(grid, nameof(Loan.Id));

            Loan[] fresh = [new("Updated B") { Id = 2 }, new("Updated A") { Id = 1 }, new("Updated C") { Id = 3 }];
            form.SaveHandler = (_, _) =>
            {
                grid.ItemsSource = fresh;
                model.Select(fresh[1]);
                form.Edit = new Loan("Saved A");
                return Task.FromResult(FormSaveResult.Saved(form.Edit));
            };
            grid.SelectedIndex = 1;
            await Settle();
            Check(model.Selection == fresh[0] && model.Writes == 3 && grid.SelectedIndex == 0 &&
                compared == rows.Length + fresh.Length,
                "The selected key must survive replacing the draft and reordering every row.");

            ((TextBox)name.Editor!).Text = "No destination";
            form.SaveHandler = (_, _) =>
            {
                grid.ItemsSource = new[] { fresh[0], fresh[2] };
                model.Select(fresh[0]);
                return Task.FromResult(FormSaveResult.Saved());
            };
            grid.SelectedIndex = 1;
            await Settle();
            Check(model.Writes == 3 && model.Selection == fresh[0] && !form.IsDirty,
                "A deleted target must not select its neighbour after saving.");

            ((TextBox)name.Editor!).Text = "New conflict";
            form.SaveHandler = (_, _) =>
            {
                grid.ItemsSource = new[] { fresh[0], fresh[2], new Loan("Extra") { Id = 3 } };
                model.Select(fresh[0]);
                return Task.FromResult(FormSaveResult.Saved());
            };
            grid.SelectedIndex = 1;
            await Settle();
            Check(model.Writes == 3 && model.Selection == fresh[0] && !form.IsDirty,
                "Never choose between two reloaded rows with the requested key.");

            var field = new TextBox();
            form.Children.Add(field);
            field.SetBinding(TextBox.TextProperty, new Binding(nameof(Loan.Borrower))
            {
                Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus
            });
            await Settle();
            Check(field.Focus(), "Focus the pending editor.");
            field.Text = "Last input";
            string? written = null;
            form.SaveHandler = (draft, _) =>
            {
                written = ((Loan)draft).Borrower;
                return Task.FromResult(FormSaveResult.Saved());
            };
            Check(await form.TrySaveAsync() && written == "Last input",
                "A save requested from a focused editor must include its final text.");

            field.SetBinding(TextBox.TextProperty, new Binding(nameof(Loan.Quantity))
            {
                Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus,
                ValidatesOnExceptions = true
            });
            Check(field.Focus(), "Focus the numeric editor.");
            field.Text = "not a number";
            written = null;
            Check(!await form.TrySaveAsync() && written == null && Validation.GetHasError(field) &&
                field.Text == "not a number", "Rejected focused input must not save the previous model value.");
            Check(name.Editor!.Focus(), "Leave the rejected input before retrying.");
            Check(!await form.TrySaveAsync() && written == null && field.IsKeyboardFocused,
                "Retrying from another control must return to the rejected input without writing.");
            field.Text = "8";
            Check(await form.TrySaveAsync() && ((Loan)form.Edit!).Quantity == 8,
                "Correcting rejected focused input must allow a retry.");

            pending = new();
            form.SaveHandler = (_, _) => pending.Task;
            var cleanWrite = form.TrySaveAsync();
            Check(form.IsSaving && !form.IsDirty, "Start a write for a clean draft.");
            ((Loan)form.Edit!).Quantity++;
            pending.SetResult(FormSaveResult.Saved());
            Check(!await cleanWrite && form.IsDirty && form.DiscardCommand.CanExecute(null),
                "A change discovered during a write must activate the discard guard even on an initially clean draft.");
            form.Cancel();
            Check(((Loan)form.Edit!).Quantity == 8, "A superseded write must preserve the previous baseline.");

            var validation = new TaskCompletionSource<IEnumerable<FormError>>();
            form.Validator = (_, _) => validation.Task;
            var checking = form.TrySaveAsync();
            ((Loan)form.Edit!).Quantity++;
            validation.SetResult([new("This error belongs to the previous quantity.", nameof(Loan.Quantity))]);
            Check(!await checking && form.IsDirty, "A stale validator must not leave a changed draft unguarded.");
            await Settle();
            Check(!form.HasErrors, "The stale validation message must be retired with its input.");
            form.Validator = null;
            form.Cancel();

            pending = new();
            CancellationToken request = default;
            form.SaveHandler = (_, token) => { request = token; return pending.Task; };
            ((TextBox)name.Editor!).Text = "Detached edit";
            var detached = form.TrySaveAsync();
            window.Content = null;
            await Settle();
            pending.TrySetResult(FormSaveResult.Saved());
            Check(request.IsCancellationRequested && !await detached && !form.IsSaving,
                "Detaching the form must cancel a pending write and ignore a late success.");
        }
        finally { form.ConfirmDiscard = false; }
    }
}
