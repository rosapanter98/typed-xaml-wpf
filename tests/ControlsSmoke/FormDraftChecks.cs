using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static partial class FormDraftChecks
{
    private sealed class Loan(string borrower)
    {
        public int Id { get; init; }
        public Exception? RejectWrite { get; set; }
        public string Borrower
        {
            get;
            set => field = RejectWrite == null ? value : throw RejectWrite;
        } = borrower;
        public int Quantity { get; set; } = 1;
        public TimeSpan Duration { get; set; } = TimeSpan.FromHours(1);
        [System.ComponentModel.DataAnnotations.Required] public string Reference { get; set; } = "A";
    }

    private sealed class Workspace(Loan first) : INotifyPropertyChanged
    {
        public int Writes { get; private set; }
        public bool RejectSelection { get; set; }
        public event PropertyChangedEventHandler? PropertyChanged;
        private Loan? selection = first;
        public Loan? Selection
        {
            get => selection;
            set
            {
                if (RejectSelection) throw new InvalidOperationException("Selection rejected.");
                Writes++;
                Select(value);
            }
        }

        public void Select(Loan? row)
        {
            selection = row;
            PropertyChanged?.Invoke(this, new(nameof(Selection)));
        }
    }

    private sealed class SelectionRule : ValidationRule
    {
        public bool Blocked { get; set; }
        public override ValidationResult Validate(object value, System.Globalization.CultureInfo cultureInfo) =>
            Blocked ? new ValidationResult(false, "Selection unavailable.") : ValidationResult.ValidResult;
    }

    private sealed class SelectionConverter : IValueConverter
    {
        public object? Rejection { get; set; }
        public object Convert(object value, Type target, object parameter, System.Globalization.CultureInfo culture) => value;
        public object ConvertBack(object value, Type target, object parameter, System.Globalization.CultureInfo culture) =>
            Rejection ?? value;
    }

    internal static async Task Run()
    {
        Loan[] rows = [new("Ada"), new("Casey"), new("Lee")];
        var model = new Workspace(rows[0]);
        var grid = new DataGrid
        {
            ItemsSource = rows, DataContext = model, AutoGenerateColumns = false,
            SelectionMode = DataGridSelectionMode.Single, IsSynchronizedWithCurrentItem = false,
            IsReadOnly = true, CanUserAddRows = false,
            Columns = { new DataGridTextColumn { Binding = new Binding(nameof(Loan.Borrower)) } }
        };
        var rule = new SelectionRule { ValidationStep = ValidationStep.ConvertedProposedValue };
        var selection = (BindingExpression)grid.SetBinding(DataGrid.SelectedItemProperty, new Binding(nameof(Workspace.Selection))
        {
            Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit,
            ValidatesOnExceptions = true, ValidationRules = { rule }
        });
        var draft = new Loan("Ada");
        var name = new Field { Bind = nameof(Loan.Borrower), Label = "Issued to" };
        var quantity = new Field { Bind = nameof(Loan.Quantity) };
        var duplicate = new Field { Bind = nameof(Loan.Borrower) };
        var summary = new ChangeSummary();
        var form = new Form
        {
            Edit = draft, ConfirmDiscard = true, Children = { name, quantity, duplicate, summary }
        };
        Form.SetGuardSelection(grid, form);
        var window = new Window
        {
            Width = 480, Height = 520, ShowInTaskbar = false,
            Content = new StackPanel { Children = { grid, form } }
        };
        try
        {
            int prompts = 0;
            form.DiscardPrompt = () => { prompts++; return false; };
            window.Show();
            window.Activate();
            await Settle();
            Check(grid.SelectedIndex == 0 && model.Writes == 0 && prompts == 0 &&
                !summary.IsVisible, "Loading must leave the original selection and clean draft alone.");
            model.RejectSelection = true;
            grid.SelectedIndex = 1;
            await Settle();
            model.RejectSelection = false;
            Check(grid.SelectedItem == model.Selection && model.Writes == 0,
                "A rejected selection setter must return the grid to the row shown by the form.");

            var text = (TextBox)name.Editor!;
            var number = (NumberBox)quantity.Editor!;
            var input = (TextBox)number.Template.FindName("PART_Input", number);
            text.Text = "Private draft";
            input.Focus();
            input.Text = "bad";
            text.Focus();
            await Settle();
            var links = Children<Button>(summary).ToArray();
            var peer = UIElementAutomationPeer.CreatePeerForElement(summary);
            Check(form.IsDirty && summary.IsVisible && links.Length == 2 &&
                links.Select(AutomationProperties.GetName).SequenceEqual(["Issued to", "Quantity"]) &&
                AutomationProperties.GetLiveSetting(summary) == AutomationLiveSetting.Polite,
                "Show each changed property once in form order, including rejected input, without exposing draft values.");
            Check(peer?.GetName() == "Unsaved changes, Issued to, Quantity",
                $"The live region must announce changed labels. Got '{peer?.GetName()}'.");
            links[1].Focus();
            ((IInvokeProvider)new ButtonAutomationPeer(links[1])).Invoke();
            await Settle();
            Check(number.IsKeyboardFocusWithin, "Invoking the change link must focus its pending editor.");

            name.IsEnabled = false;
            links[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
            Check(duplicate.IsKeyboardFocusWithin && summary.Items.Count == 2,
                "A change link must find a usable duplicate when the original editor is disabled.");
            name.IsEnabled = true;

            rule.Blocked = true;
            form.DiscardPrompt = () => { prompts++; return true; };
            grid.SelectedIndex = 1;
            await Settle();
            rule.Blocked = false;
            Check(grid.SelectedIndex == 0 && model.Writes == 0 && prompts == 0 &&
                form.IsDirty && draft.Borrower == "Private draft" && input.Text == "bad",
                "A failed selection rule must leave pending input in place without asking to discard it.");
            form.DiscardPrompt = () => { rule.Blocked = true; return true; };
            grid.SelectedIndex = 1;
            await Settle();
            Check(rule.Blocked && grid.SelectedIndex == 0 && model.Writes == 0 && !selection.IsDirty &&
                form.IsDirty && draft.Borrower == "Private draft" && input.Text == "bad",
                "A row that becomes unavailable during confirmation must not cost the draft.");
            rule.Blocked = false;
            form.DiscardPrompt = () => { prompts++; return false; };
            grid.SelectedIndex = 1;
            await Settle();
            Check(grid.SelectedIndex == 0 && model.Selection == rows[0] && model.Writes == 0 && prompts == 1 &&
                form.IsDirty && draft.Borrower == "Private draft" && input.Text == "bad",
                "Refusing a row change must restore the selection and retain pending text.");
            var cell = Children<DataGridCell>(grid).Single(c => c.DataContext == rows[0]);
            Check(cell.Focus(), "The original row must take keyboard focus.");
            cell.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(cell), 0, Key.Down)
                { RoutedEvent = Keyboard.KeyDownEvent });
            await Settle();
            Check(prompts == 2 && grid.SelectedItem == rows[0] && grid.CurrentCell.Item == rows[0] &&
                cell.IsKeyboardFocusWithin && model.Writes == 0 && input.Text == "bad",
                "Refusing the down arrow must restore the active cell, focus and pending input.");

            form.DiscardPrompt = null;
            var dismissal = window.Dispatcher.InvokeAsync(() =>
                window.OwnedWindows.Cast<Window>().Single().Close(), DispatcherPriority.ApplicationIdle);
            grid.SelectedIndex = 1;
            await dismissal;
            await Settle();
            Check(grid.SelectedIndex == 0 && model.Writes == 0 && form.IsDirty && input.Text == "bad",
                "Closing the discard dialog must keep the selected row and the draft.");
            form.DiscardPrompt = () => { prompts++; return true; };
            form.IsEnabled = false;
            grid.SelectedIndex = 1;
            form.IsEnabled = true;
            form.ConfirmDiscard = false;
            grid.SelectedIndex = 1;
            form.ConfirmDiscard = true;
            grid.IsReadOnly = false;
            grid.SelectedIndex = 1;
            grid.IsReadOnly = true;
            grid.SelectionMode = DataGridSelectionMode.Extended;
            grid.SelectedIndex = 1;
            grid.SelectionMode = DataGridSelectionMode.Single;
            await Settle();
            Check(grid.SelectedIndex == 0 && model.Writes == 0 && prompts == 2 && form.IsDirty,
                "A disabled form, missing confirmation or unsupported grid must never discard a draft.");

            form.DiscardPrompt = () => { prompts++; grid.SelectedIndex = 2; return true; };
            grid.SelectedIndex = 1;
            await Settle();
            Check(grid.SelectedIndex == 0 && model.Writes == 0 && prompts == 3 && form.IsDirty,
                "A reentrant selection must invalidate the original confirmation.");
            form.DiscardPrompt = () => { prompts++; return true; };
            grid.SelectedIndex = 1;
            await Settle();
            Check(grid.SelectedIndex == 1 && model.Selection == rows[1] && model.Writes == 1 && prompts == 4 &&
                !form.IsDirty && draft.Borrower == "Ada" && input.Text == "1" && !summary.HasItems,
                "Confirmed navigation must revert the old draft and write the selected row once.");
            grid.SelectedIndex = 2;
            await Settle();
            Check(model.Selection == rows[2] && model.Writes == 2 && prompts == 4,
                "A clean selection changes immediately without prompting.");

            text.Text = "Keep this";
            model.Select(rows[0]);
            await Settle();
            Check(grid.SelectedIndex == 0 && model.Writes == 2 && prompts == 4 && form.IsDirty,
                "An application selection change must not call back into the model.");
            name.Label = "Contact";
            await Settle();
            Check(AutomationProperties.GetName(Children<Button>(summary).Single()) == "Contact",
                "A changed field label must update the existing summary.");
            var next = new Loan("Replacement");
            form.DiscardPrompt = () => { form.Edit = next; return true; };
            grid.SelectedIndex = 1;
            await Settle();
            Check(grid.SelectedIndex == 0 && model.Writes == 2 && form.Edit == next && !form.IsDirty &&
                !summary.HasItems && draft.Borrower == "Keep this", "A replacement draft must invalidate an open prompt.");
            var newName = (TextBox)name.Editor!;
            newName.Text = "First edit";
            form.DiscardPrompt = () => { newName.Text = "Newer edit"; return true; };
            grid.SelectedIndex = 1;
            await Settle();
            Check(grid.SelectedIndex == 0 && model.Writes == 2 && form.IsDirty && next.Borrower == "Newer edit",
                "An old prompt must not discard input entered while it was open.");
            var panel = (StackPanel)window.Content;
            form.DiscardPrompt = () => { panel.Children.Remove(form); return true; };
            grid.SelectedIndex = 1;
            await Settle();
            Check(grid.SelectedIndex == 0 && model.Writes == 2 && form.IsDirty && next.Borrower == "Newer edit",
                "Removing a form must invalidate a confirmation from its former window.");
            panel.Children.Add(form);
            await Settle();
            foreach (bool duringRollback in new[] { false, true })
            {
                var failure = new InvalidOperationException(duringRollback ? "Cannot undo." : "Prompt failed.");
                if (duringRollback) next.RejectWrite = failure;
                form.DiscardPrompt = () => duringRollback ? true : throw failure;
                try
                {
                    grid.SelectedIndex = 1;
                    throw new InvalidOperationException("The original discard exception must reach the caller.");
                }
                catch (InvalidOperationException error) when (error == failure) { }
                next.RejectWrite = null;
                await Settle();
                Check(grid.SelectedIndex == 0 && !selection.IsDirty && model.Writes == 2 &&
                    form.IsDirty && next.Borrower == "Newer edit",
                    "A failed prompt or rollback must restore the selected row and leave no pending selection write.");
            }

            var converter = new SelectionConverter { Rejection = DependencyProperty.UnsetValue };
            selection = (BindingExpression)grid.SetBinding(DataGrid.SelectedItemProperty, new Binding(nameof(Workspace.Selection))
            {
                Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit, Converter = converter
            });
            await Settle();
            form.DiscardPrompt = () => { prompts++; return true; };
            grid.SelectedIndex = 1;
            await Settle();
            Check(grid.SelectedIndex == 0 && !selection.IsDirty && model.Writes == 2 && prompts == 4 &&
                form.IsDirty && next.Borrower == "Newer edit",
                "A failed conversion must be caught before asking to discard the draft.");
            form.Cancel();
            converter.Rejection = Binding.DoNothing;
            grid.SelectedIndex = 1;
            await Settle();
            Check(grid.SelectedIndex == 0 && !selection.IsDirty && model.Writes == 2,
                "A converter declining the update must return the grid to the current model row.");
            Form.SetGuardSelection(grid, null);
            grid.SelectedIndex = 2;
            await Settle();
            Check(model.Writes == 2 && selection.IsDirty, "Removing the guard must leave explicit updates to the host.");

            var first = new TabItem { Header = "Overview" };
            var second = new TabItem { Header = "Details", Content = new Field { Bind = nameof(Loan.Quantity) } };
            var tabs = new TabControl { Items = { first, second }, SelectedIndex = 1 };
            var other = new Form { Edit = new Loan("Kai"), Children = { tabs } };
            panel.Children.Add(other);
            await Settle();
            var otherNumber = (NumberBox)((Field)second.Content).Editor!;
            otherNumber.SetCurrentValue(NumberBox.ValueProperty, 3m);
            tabs.SelectedIndex = 0;
            summary.Target = other;
            await Settle();
            var link = Children<Button>(summary).Single();
            link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
            Check(tabs.SelectedIndex == 1 && otherNumber.IsKeyboardFocusWithin,
                "An external summary must reveal the tab that owns the edit.");
            form.Children.Remove(summary);
            await Settle();
            Check(!summary.HasItems, "Unloading a summary must release the old editors.");
            panel.Children.Add(summary);
            await Settle();
            Check(summary.HasItems, "Reattaching a summary must show edits made before it loaded.");
            other.AcceptChanges();
            await Settle();
            Check(!summary.HasItems && !summary.IsVisible, "Accepted edits must leave no summary space.");
            await PendingDuplicate(window, templated: false);
            await PendingDuplicate(window, templated: true);
            await RejectedTemplateInput(window);
            await UncommittedTemplateInput(window);
            await CommittedTemplateAlias(window);
            await GroupedTemplateInput(window);
            await SaveAndSwitch(window);
            await CurrentPrompt(window);
        }
        finally
        {
            form.ConfirmDiscard = false;
            if (window.IsVisible) window.Close();
        }
    }

    private sealed class PartialNotifications : INotifyPropertyChanged
    {
        public string Name { get; set; } = "Ada";
        public string Team { get; set; } = "North";
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void NotifyTeam() => PropertyChanged?.Invoke(this, new(nameof(Team)));
    }

    private static async Task CommittedTemplateAlias(Window window)
    {
        var model = new PartialNotifications();
        var input = new FrameworkElementFactory(typeof(TextBox));
        input.SetBinding(TextBox.TextProperty, new Binding(nameof(model.Name))
        {
            Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
        });
        var custom = new Field { Bind = nameof(model.Name), EditorTemplate = new DataTemplate { VisualTree = input } };
        var ordinary = new Field { Bind = nameof(model.Name) };
        var summary = new ChangeSummary();
        var form = new Form
        {
            Edit = model, Children = { custom, ordinary, new Field { Bind = nameof(model.Team) }, summary }
        };
        window.Content = form;
        await Settle();
        var editor = Children<TextBox>(custom).Single();
        editor.Text = "Jo";
        await Settle();
        Check(model.Name == "Jo" && form.IsDirty && summary.Items.Count == 1,
            "An immediate template write without a model notification must dirty the shared property once.");
        editor.Text = "Ada";
        await Settle();
        Check(!form.IsDirty && !summary.HasItems, "Editing the template back to its baseline clears both aliases.");
        model.Name = "Mira";
        model.NotifyTeam();
        await Settle();
        Check(form.IsDirty && summary.Items.Count == 1, "Custom editors must recheck their values on a later notification.");
        form.Children.Remove(custom);
        form.Cancel();
        await Settle();
        Check(model.Name == "Ada" && !form.IsDirty && !summary.HasItems,
            "Retiring the template keeps the ordinary alias and the original baseline.");
    }

    private static async Task UncommittedTemplateInput(Window window)
    {
        var input = new FrameworkElementFactory(typeof(TextBox));
        input.SetBinding(TextBox.TextProperty, new Binding(nameof(Loan.Borrower))
        {
            Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit
        });
        var field = new Field { Bind = nameof(Loan.Borrower), EditorTemplate = new DataTemplate { VisualTree = input } };
        var draft = new Loan("Ada");
        var writes = new List<string>();
        var form = new Form
        {
            Edit = draft, ConfirmDiscard = true, Children = { field },
            SelectionPrompt = () => FormSelectionChoice.KeepEditing,
            SaveHandler = (_, _) => { writes.Add(draft.Borrower); return Task.FromResult(FormSaveResult.Saved()); }
        };
        var rows = new[] { draft, new Loan("Casey") };
        var model = new Workspace(draft);
        var grid = new DataGrid
        {
            ItemsSource = rows, DataContext = model, IsReadOnly = true, AutoGenerateColumns = false,
            SelectionMode = DataGridSelectionMode.Single, IsSynchronizedWithCurrentItem = false,
            Columns = { new DataGridTextColumn { Binding = new Binding(nameof(Loan.Borrower)) } }
        };
        grid.SetBinding(DataGrid.SelectedItemProperty, new Binding(nameof(Workspace.Selection))
        {
            Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit
        });
        Form.SetGuardSelection(grid, form);
        window.Content = new StackPanel { Children = { form, grid } };
        await Settle();
        var editor = Children<TextBox>(field).Single();
        editor.Text = "Sam";
        Check(form.IsDirty && draft.Borrower == "Ada", "A pending explicit edit must mark the form dirty without writing.");
        Check(!await form.TryLeaveAsync() && draft.Borrower == "Ada" && editor.Text == "Sam",
            "A valid explicit template edit was lost or written while trying to leave.");
        Check(!await form.TrySaveAsync() && writes.Count == 0 && draft.Borrower == "Ada",
            "Save must wait for the template to commit its own explicit input.");
        form.SelectionPrompt = () => { editor.Text = "Samira"; return FormSelectionChoice.Discard; };
        Check(!await form.TryLeaveAsync() && editor.Text == "Samira",
            "A decision about an earlier edit must not discard newer template input.");
        form.SelectionPrompt = () => FormSelectionChoice.Discard;
        Check(await form.TryLeaveAsync() && editor.Text == "Ada" && !form.IsDirty,
            "Discard must reset the template even when the model value did not change.");
        form.SelectionPrompt = () => FormSelectionChoice.KeepEditing;
        editor.Text = "Jo";
        grid.SelectedItem = rows[1];
        await Settle();
        Check(grid.SelectedItem == draft && model.Writes == 0 && editor.Text == "Jo",
            "A guarded selection must preserve an uncommitted template edit.");
        editor.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        Check(await form.TrySaveAsync() && writes is ["Jo"] && !form.IsDirty,
            "The template's explicit write must allow saving the new value.");
        var validation = new TaskCompletionSource<IEnumerable<FormError>>();
        form.Validator = (_, _) => validation.Task;
        var saving = form.TrySaveAsync();
        editor.Text = "Lee";
        validation.SetResult([]);
        Check(!await saving && writes is ["Jo"] && editor.Text == "Lee" && form.IsDirty,
            "A template edit during validation must supersede the pending save.");
        editor.GetBindingExpression(TextBox.TextProperty)!.UpdateTarget();
        await Settle();
        Check(editor.Text == "Jo" && !form.IsDirty, "Reverting explicit input must clear the pending change.");
        form.Validator = null;
        grid.Focus();
        editor.SetBinding(TextBox.TextProperty, new Binding(nameof(Loan.Borrower))
        {
            Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged, Delay = 60_000
        });
        editor.Text = "Taylor";
        Check(!await form.TrySaveAsync() && writes is ["Jo"] && draft.Borrower == "Jo",
            "An unfocused delayed binding must not save the old value.");
        form.Cancel();
        Check(editor.Text == "Jo" && !form.IsDirty, "Discard must retire delayed input.");
        form.ConfirmDiscard = false;
    }

    private static async Task GroupedTemplateInput(Window window)
    {
        var group = new BindingGroup { Name = "Loan" };
        Field Create(string path)
        {
            var input = new FrameworkElementFactory(typeof(TextBox));
            input.SetBinding(TextBox.TextProperty, new Binding(path)
            {
                Mode = BindingMode.TwoWay, BindingGroupName = group.Name, UpdateSourceTrigger = UpdateSourceTrigger.Explicit
            });
            return new Field { Bind = path, EditorTemplate = new DataTemplate { VisualTree = input } };
        }
        var name = Create(nameof(Loan.Borrower));
        var reference = Create(nameof(Loan.Reference));
        var summary = new ChangeSummary { AllowRevert = true };
        var draft = new Loan("Ada");
        int writes = 0;
        var form = new Form
        {
            Edit = draft, ConfirmDiscard = true, SelectionPrompt = () => FormSelectionChoice.KeepEditing,
            Children = { new StackPanel { BindingGroup = group, Children = { name, reference } }, summary },
            SaveHandler = (_, _) => { writes++; return Task.FromResult(FormSaveResult.Saved()); }
        };
        window.Content = form;
        await Settle();
        var editor = Children<TextBox>(name).Single();
        var other = Children<TextBox>(reference).Single();
        editor.Text = "Pat";
        other.Text = "B";
        await Settle();
        Check(group.IsDirty && draft.Borrower == "Ada" && draft.Reference == "A", "Expected uncommitted group input.");
        Check(!await form.TryLeaveAsync() && !await form.TrySaveAsync() && writes == 0,
            "An uncommitted template binding group must not lose input or save the old value.");
        await Revert(summary, "Borrower");
        Check(editor.Text == "Ada" && other.Text == "B" && form.IsDirty,
            "Reverting one field must preserve pending edits in the rest of the group.");
        form.Cancel();
        Check(other.Text == "A" && !form.IsDirty, "Discard must retire grouped template input.");
        form.ConfirmDiscard = false;
    }

    private static async Task RejectedTemplateInput(Window window)
    {
        var reference = new Field { Bind = nameof(Loan.Reference), Label = "Original" };
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.AppendChild(new FrameworkElementFactory(typeof(Button)));
        var text = new FrameworkElementFactory(typeof(TextBox));
        text.SetBinding(TextBox.TextProperty, new Binding(nameof(Loan.Quantity))
        {
            UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged, NotifyOnValidationError = true
        });
        panel.AppendChild(text);
        var quantity = new Field { Bind = nameof(Loan.Quantity), EditorTemplate = new DataTemplate { VisualTree = panel } };
        var summary = new ChangeSummary();
        var draft = new Loan("Ada");
        var form = new Form { Edit = draft, Children = { reference, quantity, summary } };
        window.Content = form;
        await Settle();
        var rejected = Children<TextBox>(quantity).Single();
        rejected.Text = "bad";
        await Settle();
        Check(form.FocusFirstError() && rejected.IsKeyboardFocused,
            "Validation must focus the rejected binding inside a composite template.");
        reference.Editor!.Focus();
        Children<Button>(summary).Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Settle();
        Check(rejected.IsKeyboardFocused, "A change link must focus the failed binding inside a composite template.");

        ((TextBox)reference.Editor!).Text = "";
        await Settle();
        reference.Label = "New label";
        await Settle();
        Check(reference.ErrorMessage?.Contains("New label") == true && draft.Reference == "A" &&
            form.Errors.Any(error => error.Message == reference.ErrorMessage) && rejected.Text == "bad",
            "Rename a required field's existing error without writing a rejected value or disturbing other inputs.");
        summary.AllowRevert = true;
        await Settle();
        await Revert(summary, "Quantity");
        Check(rejected.Text == "1" && form.HasErrors && form.IsDirty &&
            form.Errors.Any(error => error.Message == reference.ErrorMessage) && summary.Items.Count == 1,
            "Revert must clear a rejected template value and preserve the other field's validation error.");
    }

    private static async Task CurrentPrompt(Window window)
    {
        var first = new Field { Bind = nameof(Loan.Quantity) };
        var second = new Field { Bind = nameof(Loan.Duration) };
        var a = new Form { Edit = new Loan("A"), ConfirmDiscard = true, Children = { first } };
        var b = new Form { Edit = new Loan("B"), ConfirmDiscard = true, Children = { second } };
        window.Content = new StackPanel { Children = { a, b } };
        try
        {
            await Settle();
            var number = (NumberBox)first.Editor!;
            var input = (TextBox)number.Template.FindName("PART_Input", number);
            foreach (var prompt in new[] { "default", "custom", "edited" })
            {
                input.Focus();
                input.Text = "invalid";
                a.DiscardPrompt = prompt == "default" ? null : () =>
                {
                    if (prompt == "edited") input.Text = "new input";
                    return new ContentDialog().ShowDialog(window);
                };
                var reply = window.Dispatcher.InvokeAsync(() =>
                {
                    var dialog = (ContentDialog)window.OwnedWindows.Cast<Window>().Single().Content;
                    ((Button)dialog.Template.FindName("PART_Confirm", dialog)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }, DispatcherPriority.ApplicationIdle);
                var discarded = a.TryDiscard();
                await reply;
                Check(prompt == "edited" ? !discarded && input.Text == "new input" : discarded && input.Text == "1",
                    "Ignore ordinary modal blur while protecting newer input entered before opening a custom dialog.");
            }
            a.Cancel();

            var duration = (TextBox)second.Editor!;
            duration.Text = "pending";
            b.DiscardPrompt = () => { duration.Text = "new text"; return true; };
            Check(!b.TryDiscard() && duration.Text == "new text", "Discard must preserve a newer pending edit.");
            b.DiscardPrompt = () => { duration.Text = "edited again"; return true; };
            window.Close();
            Check(window.IsVisible && duration.Text == "edited again", "An obsolete prompt must not close a window.");

            number.SetCurrentValue(NumberBox.ValueProperty, 2m);
            int prompts = 0;
            a.DiscardPrompt = () => { if (++prompts == 2) duration.Text = "changed by A"; return true; };
            b.DiscardPrompt = () => { if (++prompts == 2) number.SetCurrentValue(NumberBox.ValueProperty, 3m); return true; };
            window.Close();
            Check(window.IsVisible && prompts == 2, "Closing must protect edits to a form already confirmed by another prompt.");

            a.DiscardPrompt = b.DiscardPrompt = null;
            input.Focus();
            input.Text = "invalid";
            prompts = 0;
            void ConfirmNext()
            {
                var dialog = (ContentDialog)window.OwnedWindows.Cast<Window>().Single().Content;
                if (++prompts < 2) window.Dispatcher.InvokeAsync(ConfirmNext, DispatcherPriority.ApplicationIdle);
                ((Button)dialog.Template.FindName("PART_Confirm", dialog)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            _ = window.Dispatcher.InvokeAsync(ConfirmNext, DispatcherPriority.ApplicationIdle);
            window.Close();
            Check(!window.IsVisible && prompts == 2, "A second dialog must accept the first editor losing focus again.");
        }
        finally { a.ConfirmDiscard = b.ConfirmDiscard = false; }
    }

    private static async Task PendingDuplicate(Window window, bool templated)
    {
        var first = new Field { Bind = nameof(Loan.Quantity), Label = "Loan quantity" };
        var second = new Field { Bind = nameof(Loan.Quantity), Label = " " };
        if (templated)
        {
            var factory = new FrameworkElementFactory(typeof(NumberBox));
            factory.SetBinding(NumberBox.ValueProperty, new Binding(nameof(Loan.Quantity)) { Mode = BindingMode.TwoWay });
            second.EditorTemplate = new DataTemplate { VisualTree = factory };
        }
        var name = new Field { Bind = nameof(Loan.Borrower) };
        var summary = new ChangeSummary();
        var form = new Form { Edit = new Loan("Ada"), Children = { first, second, name, summary } };
        window.Content = form;
        await Settle();
        var number = Children<NumberBox>(second).Single();
        var input = (TextBox)number.Template.FindName("PART_Input", number);
        ((TextBox)name.Editor!).Text = "Other";
        input.Focus();
        input.Text = "invalid";
        name.Editor.Focus();
        await Settle();
        Check(Children<Button>(summary).Select(AutomationProperties.GetName).SequenceEqual(["Quantity", "Borrower"]),
            "Pending inputs must keep form order and a readable summary name even with a blank label.");
        Check(second.Caption == " " && AutomationProperties.GetName(second.Editor!) == "Quantity" &&
            form.Errors.Any(e => e.MemberName == "Quantity" && e.Message.StartsWith("Quantity needs ", StringComparison.Ordinal)),
            "An explicitly blank caption must stay hidden while the editor and errors name the property.");
        Check(form.FocusFirstError() && number.IsKeyboardFocusWithin,
            "Validation must focus the duplicate editor that actually rejected the input.");

        first.Editor!.SetCurrentValue(NumberBox.ValueProperty, 2m);
        await Settle();
        input.Focus();
        input.Text = "second invalid";
        name.Editor.Focus();
        await Settle();
        var links = Children<Button>(summary).ToArray();
        Check(links.Length == 2 && input.Text == "second invalid", "Both editors must share one summary entry.");
        links[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Settle();
        Check(number.IsKeyboardFocusWithin, "A changed property must lead to the duplicate that has pending input.");
        AutomationProperties.SetName(second.Editor!, "Custom accessible name");
        second.Label = "Stock";
        await Settle();
        Check(AutomationProperties.GetName(second.Editor!) == "Custom accessible name" &&
            AutomationProperties.GetName(Children<Button>(summary).First()) == "Stock" &&
            (templated || second.ErrorMessage?.StartsWith("Stock needs ", StringComparison.Ordinal) == true) &&
            form.Errors.Any(e => e.Message.StartsWith("Stock needs ", StringComparison.Ordinal)),
            "Renaming a pending field must refresh the summary and errors while preserving its accessible name.");
        summary.AllowRevert = true;
        await Settle();
        await Revert(summary, "Stock");
        Check(((Loan)form.Edit!).Quantity == 1 && input.Text == "1" && ((NumberBox)first.Editor!).Value == 1 &&
            !form.HasErrors && summary.Items.Count == 1 && ((Loan)form.Edit).Borrower == "Other",
            "Reverting a duplicate field must restore both editors, clear invalid text and preserve other edits.");
    }

    private static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var item in Children<T>(child)) yield return item;
        }
    }

    private static async Task Settle() => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
