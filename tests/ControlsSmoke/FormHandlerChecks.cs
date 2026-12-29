using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

public partial class FormHandlerProbe : UserControl
{
    public FormHandlerProbe() => InitializeComponent();
}

public sealed class HandlerLoan(string borrower) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Borrower
    {
        get => borrower;
        set { borrower = value; PropertyChanged?.Invoke(this, new(nameof(Borrower))); }
    }
}

public sealed class HandlerWorkspace : INotifyPropertyChanged
{
    // Workspaces can compare equal while owning separate request lifetimes.
    public int Account { get; init; } = 17;
    public override bool Equals(object? value) => value is HandlerWorkspace other && Account == other.Account;
    public override int GetHashCode() => Account;

    private HandlerLoan? draft;
    public event PropertyChangedEventHandler? PropertyChanged;
    public HandlerLoan? Draft
    {
        get => draft;
        set { draft = value; PropertyChanged?.Invoke(this, new(nameof(Draft))); }
    }

    private sealed class SaveGate : ICommand
    {
        public bool Enabled { get; set; } = true;
        public int Writes { get; private set; }
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => Enabled;
        public void Execute(object? parameter) => Writes++;
    }

    private readonly SaveGate gate = new();
    public ICommand Save => gate;
    internal bool Enabled { get => gate.Enabled; set => gate.Enabled = value; }
    internal int CommandWrites => gate.Writes;

    internal Task<IEnumerable<FormError>> Validation { get; set; } = Task.FromResult<IEnumerable<FormError>>([]);
    internal Task<FormSaveResult> Persistence { get; set; } = Task.FromResult(FormSaveResult.Saved());
    internal CancellationToken ValidationToken { get; private set; }
    internal CancellationToken WriteToken { get; private set; }
    internal HandlerLoan? Validated { get; private set; }
    internal HandlerLoan? Written { get; private set; }
    internal int Writes { get; private set; }

    internal Task<IEnumerable<FormError>> ValidateLoanAsync(HandlerLoan loan, CancellationToken token)
    {
        Validated = loan;
        ValidationToken = token;
        return Validation;
    }

    public Task<FormSaveResult> SaveLoanAsync(HandlerLoan loan, CancellationToken token)
    {
        Writes++;
        Written = loan;
        WriteToken = token;
        return Persistence;
    }
}

internal static class FormHandlerChecks
{
    internal static async Task Run()
    {
        var first = new HandlerWorkspace();
        var probe = new FormHandlerProbe { DataContext = first };
        var form = probe.LoanForm;
        var window = new Window { Content = probe, Width = 420, Height = 250, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            await Settle();
            Check(form.Edit == null && !form.SubmitCommand.CanExecute(null) && !await form.TrySaveAsync() &&
                first.Validated == null && first.Writes == 0, "An absent draft must not dispatch a handler.");
            var loan = new HandlerLoan("Ada");
            first.Draft = loan;
            await Settle();
            Check(form.DataContext == first && form.Edit == loan && probe.Borrower.DataContext == loan &&
                form.Validator != null && form.SaveHandler != null && form.SaveCommand == first.Save,
                "The form must use the outer workspace and the nested section must use the draft.");
            Check(probe.Snapshot.Edit == null && probe.Snapshot.SaveCommand == first.Save,
                "OneTime must ignore a later property notification on the same owner.");
            var input = (TextBox)probe.Borrower.Editor!;
            input.SetCurrentValue(TextBox.TextProperty, "Grace");
            await Settle();
            Check(loan.Borrower == "Grace" && form.IsDirty, "The compiled field must edit the draft.");
            first.Enabled = false;
            Check(!form.SubmitCommand.CanExecute(null) && !await form.TrySaveAsync() && first.Writes == 0,
                "SaveCommand.CanExecute must gate persistence.");
            first.Enabled = true;
            first.Validation = Task.FromResult<IEnumerable<FormError>>([new("Unavailable", nameof(HandlerLoan.Borrower))]);
            Check(!await form.TrySaveAsync() && first.Validated == loan && first.Writes == 0 && form.IsDirty &&
                form.Errors.Single() == new FormError("Unavailable", nameof(HandlerLoan.Borrower)),
                "A member error from the typed validator must block the write.");
            first.Validation = Task.FromException<IEnumerable<FormError>>(new InvalidOperationException("Validation offline"));
            Check(!await form.TrySaveAsync() && first.Writes == 0 && form.Errors.Single().Message == "Validation offline",
                "Faulted validation must not reach persistence.");

            var validating = new TaskCompletionSource<IEnumerable<FormError>>(TaskCreationOptions.RunContinuationsAsynchronously);
            first.Validation = validating.Task;
            var staleValidation = form.TrySaveAsync();
            Check(form.IsValidating && first.ValidationToken.CanBeCanceled, "The validator must receive the request token.");
            var replacement = new HandlerLoan("Morgan");
            first.Draft = replacement;
            await Settle();
            Check(first.ValidationToken.IsCancellationRequested && !await Finish(staleValidation) && !form.IsValidating,
                "Changing drafts must cancel pending validation even when the provider ignores cancellation.");
            validating.SetResult([new("Previous draft")]);
            await Settle();
            Check(form.Edit == replacement && !form.HasErrors && first.Writes == 0,
                "A late validation result must not affect the new draft.");

            first.Validation = Task.FromResult<IEnumerable<FormError>>([]);
            first.Persistence = Task.FromResult(FormSaveResult.Failed("Rejected"));
            replacement.Borrower = "Alex";
            await Settle();
            Check(!await form.TrySaveAsync() && first.Validated == replacement && first.Written == replacement &&
                first.Writes == 1 && form.IsDirty && form.Errors.Single().Message == "Rejected",
                "An explicit failed result must retain the new edit.");
            first.Persistence = Task.FromException<FormSaveResult>(new InvalidOperationException("Store offline"));
            Check(!await form.TrySaveAsync() && first.Writes == 2 && form.IsDirty &&
                !form.IsSaving && form.Errors.Single().Message == "Store offline",
                "A failed task must restore the editor and surface the provider error.");

            var writing = new TaskCompletionSource<FormSaveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            first.Persistence = writing.Task;
            var staleWrite = form.TrySaveAsync();
            Check(form.IsSaving && !await form.TrySaveAsync() && first.Writes == 3,
                "A second submission must not overtake an active write.");
            // Reuse the same draft so only the outer owner and its handlers change.
            var next = new HandlerWorkspace { Draft = replacement };
            first.Enabled = false;
            probe.DataContext = next;
            await Settle();
            Check(first.WriteToken.IsCancellationRequested && !await Finish(staleWrite) && !form.IsSaving,
                "Swapping workspaces must retire the previous save handler.");
            writing.SetResult(FormSaveResult.Failed("Previous workspace"));
            await Settle();
            Check(!form.HasErrors && form.IsDirty && form.Edit == replacement,
                "Late persistence errors must not affect the replacement workspace.");
            Check(form.DataContext == next && form.SaveCommand == next.Save && form.SubmitCommand.CanExecute(null),
                "SaveCommand must follow the active workspace even when the owners compare equal.");
            Check(probe.Snapshot.Edit == replacement && probe.Snapshot.SaveCommand == next.Save,
                "OneTime must take a new snapshot when an equal but distinct owner replaces the first.");
            var active = new HandlerLoan("Taylor");
            next.Draft = active;
            await Settle();
            first.Draft = new HandlerLoan("Previous workspace");
            await Settle();
            Check(form.Edit == active && probe.Borrower.DataContext == active,
                "Only the active workspace may replace the draft after an equal-owner swap.");
            Check(probe.Snapshot.Edit == replacement,
                "OneTime must keep the replacement owner's initial draft across later changes.");
            active.Borrower = "Kim";
            await Settle();

            var accepted = new TaskCompletionSource<FormSaveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            next.Persistence = accepted.Task;
            var saving = form.TrySaveAsync();
            Check(form.IsSaving && next.Validated == active && next.Written == active && next.WriteToken.CanBeCanceled,
                "Only the new outer workspace can validate and save its current draft.");
            accepted.SetResult(FormSaveResult.Saved());
            Check(await Finish(saving) && !form.IsDirty && !form.IsSaving && next.Writes == 1 && first.Writes == 3 &&
                first.CommandWrites == 0 && next.CommandWrites == 0, "A save handler must never duplicate a command write.");
            active.Borrower = "Changed again";
            form.Cancel();
            Check(active.Borrower == "Kim", "Successful typed persistence must establish the new baseline.");

            probe.DataContext = new object();
            await Settle();
            Check(form.Validator == null && form.SaveHandler == null,
                "An incompatible context must not retain a handler from another workspace.");
            probe.DataContext = null;
            await Settle();
            Check(form.Edit == null && form.Validator == null && form.SaveHandler == null && !await form.TrySaveAsync(),
                "Clearing the workspace must detach both handlers.");
        }
        finally { window.Close(); }
    }

    private static Task<bool> Finish(Task<bool> operation) => operation.WaitAsync(TimeSpan.FromSeconds(3));

    private static async Task Settle() => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
