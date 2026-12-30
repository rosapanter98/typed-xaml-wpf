using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

public partial class GuardedCommandProbe : UserControl
{
    public GuardedCommandProbe() => InitializeComponent();
}

public sealed class GuardWorkspace : INotifyPropertyChanged
{
    // Equal workspaces can still have independent command lifetimes.
    public override bool Equals(object? value) => value is GuardWorkspace;
    public override int GetHashCode() => 1;

    public sealed class DraftRow
    {
        public string Borrower { get; set; } = "Ada";
        public int Quantity { get; set; } = 5;
    }

    private DraftRow draft = new();
    private ICommand command = new ActionCommand();
    public DraftRow Draft
    {
        get => draft;
        set { draft = value; PropertyChanged?.Invoke(this, new(nameof(Draft))); }
    }
    public ICommand NewCheckoutCommand
    {
        get => command;
        set { command = value; PropertyChanged?.Invoke(this, new(nameof(NewCheckoutCommand))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;

    public sealed class ActionCommand : ICommand
    {
        private bool enabled = true;
        public bool Enabled
        {
            get => enabled;
            set { enabled = value; CanExecuteChanged?.Invoke(this, EventArgs.Empty); }
        }
        public List<object?> Calls { get; } = [];
        public event EventHandler? CanExecuteChanged;
        public Action? Checking { get; set; }
        public bool CanExecute(object? parameter)
        {
            Checking?.Invoke();
            return Enabled && !Equals(parameter, "Blocked");
        }
        public void Execute(object? parameter) => Calls.Add(parameter);
    }
}

internal static class GuardedCommandChecks
{
    internal static async Task Run()
    {
        CheckSubmitObservations();
        var model = new GuardWorkspace();
        var command = (GuardWorkspace.ActionCommand)model.NewCheckoutCommand;
        var probe = new GuardedCommandProbe { DataContext = model };
        var form = probe.LoanForm;
        var window = new Window { ShowActivated = false, ShowInTaskbar = false, Width = 400, Height = 280, Content = probe };
        var unbound = new GuardedCommand { Command = command };
        Check(!unbound.CanExecute(null) && !await form.TryLeaveAsync(), "An unresolved or unloaded guard must fail closed.");
        try
        {
            window.Show();
            await Settle();
            var guarded = (GuardedCommand)probe.NewCheckout.Command;
            var shortcut = ((StackPanel)probe.Content).InputBindings[0];
            Check(guarded.Form == form && guarded.Command == command && shortcut.Command == guarded &&
                  probe.NewMenu.Command == guarded && guarded.CanExecute("Button") && !guarded.CanExecute("Blocked"),
                "The compiled command must bind to the outer model and share a guard with menu and key bindings.");
            guarded.Execute("Blocked");
            guarded.Execute("Button");
            Check(command.Calls is ["Button"] && await form.TryLeaveAsync(), "A clean draft runs the eligible command once.");
            command.Enabled = false;
            Check(!probe.NewCheckout.IsEnabled && !probe.NewMenu.IsEnabled, "CanExecuteChanged must reach every host.");
            shortcut.Command!.Execute(shortcut.CommandParameter);
            command.Enabled = true;
            Check(probe.NewCheckout.IsEnabled && command.Calls.Count == 1, "An unavailable command ran through its shortcut.");

            var text = (TextBox)probe.Borrower.Editor!;
            text.Text = "Grace";
            Check(form.IsDirty, "The command test needs an edited draft.");
            form.ConfirmDiscard = false;
            Check(!guarded.CanExecute(null) && !await form.TryLeaveAsync(), "Dirty leave requires ConfirmDiscard.");
            form.ConfirmDiscard = true;
            form.SelectionPrompt = () => FormSelectionChoice.KeepEditing;
            shortcut.Command.Execute(shortcut.CommandParameter);
            Check(command.Calls.Count == 1 && form.IsDirty && text.Text == "Grace", "A shortcut bypassed Keep editing.");
            form.SelectionPrompt = () =>
            {
                guarded.Execute("Recursive");
                return FormSelectionChoice.Discard;
            };
            probe.NewMenu.Command.Execute(probe.NewMenu.CommandParameter);
            Check(command.Calls is ["Button", "Menu"] && !form.IsDirty && model.Draft.Borrower == "Ada",
                "Discard must restore the draft once, before the menu action.");
            text.Text = "Sam";
            form.SelectionPrompt = null;
            form.DiscardPrompt = () => true;
            Check(await form.TryLeaveAsync() && model.Draft.Borrower == "Ada", "Custom discard confirmation was ignored.");
            form.DiscardPrompt = null;
            form.SelectionPrompt = () => FormSelectionChoice.Save;
            form.SaveCommand = new GuardWorkspace.ActionCommand();
            text.Text = "Jo";
            Check(!await form.TryLeaveAsync() && form.IsDirty, "A synchronous command dispatch cannot confirm a write.");
            form.SaveCommand = null;
            await CheckSaving(model, probe, guarded, command);
            var next = new GuardWorkspace();
            var explicitCommand = new GuardedCommand { Form = form };
            BindingOperations.SetBinding(explicitCommand, GuardedCommand.CommandProperty,
                new Binding(nameof(GuardWorkspace.NewCheckoutCommand)) { Source = model });
            command.Enabled = false;
            probe.DataContext = next;
            await Settle();
            Check(guarded.Form == form && guarded.Command == next.NewCheckoutCommand && guarded.CanExecute("Key"),
                "An equal replacement workspace must supply the new command.");
            Check(explicitCommand.Command == command && !explicitCommand.CanExecute(null),
                "An explicit source must retain its own command.");
            shortcut.Command.Execute(shortcut.CommandParameter);
            Check(((GuardWorkspace.ActionCommand)next.NewCheckoutCommand).Calls is ["Key"] && command.Calls.Count == 3,
                "A retained command ran against an old workspace.");
            await CheckSupersession(window);
        }
        finally
        {
            form.ConfirmDiscard = false;
            window.Close();
        }
    }

    private static async Task CheckSupersession(Window window)
    {
        var command = new GuardWorkspace.ActionCommand();
        var name = new Field { Bind = "Borrower" };
        var context = new object();
        var form = new Form
        {
            DataContext = context, ConfirmDiscard = true, Children = { name },
            SelectionPrompt = () => FormSelectionChoice.Save
        };
        var guard = new GuardedCommand { Form = form, Command = command };
        window.Content = form;
        try
        {
            await Settle();
            Check(form.Edit == null && guard.CanExecute("First") && await form.TryLeaveAsync(),
                "A clean loaded form with no record should allow starting a first draft.");
            guard.Execute("First");
            Check(command.Calls is ["First"], "New could not create the first draft.");
            command.Calls.Clear();
            await CheckCallbacks(form, name, guard, command);
            async Task ChangeWhileSaving(string scenario, Action change)
            {
                command.Enabled = true;
                form.Edit = new GuardWorkspace.DraftRow();
                await Settle();
                ((TextBox)name.Editor!).Text = "Grace";
                var write = new TaskCompletionSource<FormSaveResult>();
                form.SaveHandler = (_, _) => write.Task;
                guard.Execute(scenario);
                Check(form.IsSaving, $"Missing pending write for {scenario}.");
                change();
                await Settle();
                write.SetResult(FormSaveResult.Saved());
                await Settle();
                Check(command.Calls.Count == 0 && !form.IsSaving, $"Late completion executed after {scenario}.");
            }

            await ChangeWhileSaving("command replacement", () =>
            {
                guard.Command = new GuardWorkspace.ActionCommand();
                guard.Command = command;
            });
            await ChangeWhileSaving("form replacement", () =>
            {
                guard.Form = new Form();
                guard.Form = form;
            });
            await ChangeWhileSaving("context replacement", () =>
            {
                form.DataContext = new object();
                form.DataContext = context;
            });
            await ChangeWhileSaving("unconfirmed draft", () => form.Edit = new GuardWorkspace.DraftRow());
            await ChangeWhileSaving("silent CLR edit", () => ((GuardWorkspace.DraftRow)form.Edit!).Borrower = "Another edit");
            await ChangeWhileSaving("disabled command", () => command.Enabled = false);
            command.Enabled = true;
            var validation = new TaskCompletionSource<IEnumerable<FormError>>();
            var writes = 0;
            form.SaveHandler = (_, _) => { writes++; return Task.FromResult(FormSaveResult.Saved()); };
            form.Validator = (_, _) => validation.Task;
            ((TextBox)name.Editor!).Text = "Sam";
            guard.Execute("Disabled during validation");
            Check(form.IsValidating, "Expected to be waiting for validation.");
            command.Enabled = false;
            validation.SetResult([]);
            await Settle();
            Check(writes == 0 && command.Calls.Count == 0 && form.IsDirty, "A disabled request still wrote its draft.");
            form.Validator = null;
            await ChangeWhileSaving("form unload", () => window.Content = null);
        }
        finally { form.ConfirmDiscard = false; }
    }

    private sealed class NotifyingRow : INotifyPropertyChanged
    {
        private string borrower = "Ada";
        public string Borrower
        {
            get => borrower;
            set { borrower = value; PropertyChanged?.Invoke(this, new(nameof(Borrower))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private static async Task CheckCallbacks(Form form, Field name, GuardedCommand guard, GuardWorkspace.ActionCommand command)
    {
        var plain = new GuardWorkspace.DraftRow();
        form.Edit = plain;
        await Settle();
        ((TextBox)name.Editor!).Text = "Draft";
        form.SelectionPrompt = () => { plain.Borrower = "New"; return FormSelectionChoice.Discard; };
        Check(!await form.TryLeaveAsync() && plain.Borrower == "New" && form.IsDirty,
            "A prompt must not discard a newer silent edit.");
        var decided = false;
        form.SelectionPrompt = () => { decided = true; return FormSelectionChoice.Discard; };
        command.Checking = () => { if (decided) plain.Borrower = "Changed"; };
        guard.Execute("Discard");
        Check(plain.Borrower == "Changed" && command.Calls.Count == 0 && form.IsDirty,
            "A change during the final availability check invalidates discard.");
        command.Checking = () => guard.Execute("Nested");
        Check(guard.CanExecute(null) && command.Calls.Count == 0 && form.IsDirty,
            "Querying availability must not execute a nested request.");
        command.Checking = () => guard.Command = new GuardWorkspace.ActionCommand();
        Check(!guard.CanExecute(null), "A replaced command cannot approve its successor.");
        command.Checking = null;
        guard.Command = command;

        var row = new NotifyingRow();
        var writes = 0;
        form.Edit = row;
        await Settle();
        ((TextBox)name.Editor!).Text = "Valid";
        form.SelectionPrompt = () => FormSelectionChoice.Save;
        form.Validator = (_, _) => Task.FromResult<IEnumerable<FormError>>([]);
        form.SaveCommand = new GuardWorkspace.ActionCommand { Checking = () => row.Borrower = "Unvalidated" };
        form.SaveHandler = (_, _) => { writes++; return Task.FromResult(FormSaveResult.Saved()); };
        Check(!await form.TryLeaveAsync() && writes == 0 && row.Borrower == "Unvalidated" && form.IsDirty,
            "Save eligibility may not change a validated draft and then persist it.");
        form.Validator = null;
        form.SaveCommand = null;
    }

    private static async Task CheckSaving(GuardWorkspace model, GuardedCommandProbe probe, GuardedCommand guarded,
        GuardWorkspace.ActionCommand command)
    {
        var form = probe.LoanForm;
        var saves = 0;
        form.SaveHandler = (_, _) => { saves++; return Task.FromResult(FormSaveResult.Failed("Write denied.")); };
        var number = (NumberBox)probe.Quantity.Editor!;
        number.ApplyTemplate();
        var input = (TextBox)number.Template.FindName("PART_Input", number);
        input.Text = "bad";
        Check(!await form.TryLeaveAsync() && form.HasErrors && saves == 0 && input.Text == "bad",
            "An invalid pending editor cannot save the previous value.");
        input.Text = "8";
        Check(!await form.TryLeaveAsync() && saves == 1 && form.IsDirty && form.Errors.Any(e => e.Message == "Write denied."),
            "A failed save cannot approve leaving.");

        var validation = new TaskCompletionSource<IEnumerable<FormError>>();
        form.Validator = (_, _) => validation.Task;
        guarded.Execute("Key");
        var other = new GuardedCommand { Form = form, Command = command };
        other.Execute("Concurrent");
        Check(form.IsValidating && !other.CanExecute(null) && !await form.TryLeaveAsync(),
            "Competing actions must not supersede a guarded validation.");
        validation.SetResult([new FormError("Invalid draft.")]);
        await Settle();
        Check(form.HasErrors && form.IsDirty && saves == 1 && command.Calls.Count == 2, "Validation failed open.");
        form.Validator = null;

        using var cancellation = new CancellationTokenSource();
        var stalled = new TaskCompletionSource<FormSaveResult>();
        form.SaveHandler = (_, _) => stalled.Task;
        var pending = form.TryLeaveAsync(cancellation.Token);
        Check(form.IsSaving, "Expected a pending write.");
        cancellation.Cancel();
        try { await pending; throw new InvalidOperationException("Caller cancellation was lost."); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        stalled.SetResult(FormSaveResult.Saved());
        Check(form.IsDirty && !form.IsSaving, "A late cancelled write must not accept a dirty draft.");

        var write = new TaskCompletionSource<FormSaveResult>();
        form.SaveHandler = (_, _) => write.Task;
        guarded.Execute("Saved");
        Check(form.IsSaving && !guarded.CanExecute(null), "Guarded action should await the application write.");
        guarded.Execute("Duplicate");
        form.IsEnabled = command.Enabled = false;
        model.Draft = new GuardWorkspace.DraftRow { Borrower = "Jo", Quantity = 8 };
        await Settle();
        write.SetResult(FormSaveResult.Saved(model.Draft));
        form.IsEnabled = command.Enabled = true;
        await Settle();
        Check(command.Calls is ["Button", "Menu", "Saved"] && !form.IsDirty && guarded.CanExecute(null),
            "A confirmed replacement and transient busy state should allow one navigation.");
    }

    // Exercise the cross-package hook that an opted-in profiler discovers in the
    // release Controls assembly. No button is attached, so refresh cannot requery it.
    private static void CheckSubmitObservations()
    {
        var command = new GuardWorkspace.ActionCommand { Enabled = false };
        var form = new Form { Edit = new object(), SaveCommand = command };
        var submit = form.SubmitCommand;
        var inspect = submit.GetType().GetMethod("GetControlObservationsV1",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing Controls inspection hook.");
        bool Rejected() => ((string[])inspect.Invoke(submit, null)!).Contains("form-save-command-rejected");
        bool Query() => submit.CanExecute("unrelated button parameter");

        Check(!Rejected() && !Query() && Rejected(), "The isolated SaveCommand rejection should be observable.");
        command.Checking = () => throw new OperationCanceledException();
        Check(Rejected(), "Inspection must not run application predicates.");
        try { Query(); throw new InvalidOperationException("A throwing command must still throw."); }
        catch (OperationCanceledException) { }
        Check(!Rejected(), "Exceptions must clear a previous rejection.");
        command.Checking = () =>
        {
            command.Checking = null;
            Check(!Query() && !Rejected(), "Nested checks must not publish an observation.");
        };
        Check(!Query() && !Rejected(), "Nested checks invalidate the outer observation.");
        Check(!Query() && Rejected(), "A later independent query should recover.");
        command.Enabled = true;
        Check(!Rejected(), "CanExecuteChanged must invalidate the previous rejection.");
        command.Enabled = false;
        Check(!Query() && Rejected(), "The replacement test needs a current rejection.");
        form.Edit = new object();
        Check(!Rejected(), "An observation cannot move to another draft.");
        command.Checking = () => form.SaveCommand = new GuardWorkspace.ActionCommand();
        Check(!Query() && !Rejected() && Query(), "A replaced SaveCommand cannot publish a late rejection.");
    }

    private static async Task Settle() => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
