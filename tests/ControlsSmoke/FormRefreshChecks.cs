using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static partial class FormChecks
{
    private static async Task CheckRefresh(Window window)
    {
        var draft = new Loan();
        var borrower = new Field { Bind = nameof(Loan.Borrower) };
        var quantity = new Field { Bind = nameof(Loan.Quantity) };
        var summary = new ValidationSummary();
        var actions = new FormActions();
        var form = new Form
        {
            Edit = draft, ConfirmDiscard = true, SelectionPrompt = () => FormSelectionChoice.Save,
            Children = { borrower, quantity, summary, actions }
        };
        window.Content = form;
        window.Width = 630;
        window.Height = 430;
        await Settle();
        var input = (TextBox)borrower.Editor!;
        input.Text = "Bea";
        var reasons = new FormError[] { new("Unavailable", nameof(Loan.Borrower)), new("Account on hold") };
        var rejected = FormSaveResult.Rejected(reasons);
        reasons[0] = new("Mutated");
        form.SaveHandler = (_, _) => Task.FromResult(rejected);
        Check(!await form.TrySaveAsync() && form.IsDirty && !form.IsRefreshPending &&
            borrower.ErrorMessage == "Unavailable" && form.Errors.Count == 2 && form.FocusFirstError() &&
            input.IsKeyboardFocused, "Persistence rejects the original fields and routes focus through the summary");
        await Settle();
        Check(summary.Items.Count == 2 && !await form.TryRefreshAsync(), "Rejected writes cannot be retried as reads");
        input.Text = "Cara";
        await Settle();
        Check(!form.HasErrors && borrower.ErrorMessage == null, "Correcting a rejected draft clears server messages");

        int writes = 0, reads = 0, applied = 0;
        var load = new TaskCompletionSource<Loan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var saved = FormSaveResult.SavedPendingRefresh(_ => { reads++; return load.Task; }, refreshed =>
        {
            applied++;
            form.Edit = refreshed;
            return refreshed;
        }, "Saved. Reload the record.");
        form.SaveHandler = (_, _) => { writes++; return Task.FromResult(saved); };
        Check(!await form.TryLeaveAsync() && form.IsRefreshPending && !form.HasErrors && !form.IsDirty &&
            form.RefreshMessage == "Saved. Reload the record." && !form.SubmitCommand.CanExecute(null) &&
            !await form.TrySaveAsync() && form.RetryRefreshCommand.CanExecute(null) && writes == 1 && reads == 0,
            "A committed write blocks the pending navigation and never invites another submission");
        await Settle();
        var retry = actions.Children.OfType<Button>().Single(button => button.Command == form.RetryRefreshCommand);
        Check(retry.IsVisible && retry.IsEnabled, "Default form actions expose the refresh-only command");
        var refresh = form.TryRefreshAsync();
        Check(form.IsRefreshing && !form.IsSaving && !input.IsEnabled && !await form.TryRefreshAsync() &&
            !await form.TrySaveAsync() && !form.TryDiscard() && !await form.TryLeaveAsync(),
            "A pending refresh blocks further reads, writes and navigation");
        draft.Borrower = "Updated externally";
        load.SetResult(new Loan { Borrower = "Stale" });
        Check(!await refresh && form.IsDirty && form.IsRefreshPending && !form.IsRefreshing && applied == 0 &&
            !form.RetryRefreshCommand.CanExecute(null) && draft.Borrower == "Updated externally" &&
            !retry.IsVisible && ((Button)actions.Children[0]).IsVisible,
            "A late read never applies over newer edits");
        form.Cancel();
        Check(draft.Borrower == "Cara" && !form.IsDirty && form.IsRefreshPending && retry.IsVisible,
            "Discard after a committed write restores the submitted baseline");
        load = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var cancellation = new CancellationTokenSource())
        {
            refresh = form.TryRefreshAsync(cancellation.Token);
            cancellation.Cancel();
            try { await refresh; throw new InvalidOperationException("Refresh cancellation was lost."); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            load.SetResult(new());
            await Settle();
            Check(form.IsRefreshPending && !form.IsRefreshing && applied == 0, "Late canceled reads cannot run apply");
        }
        load = new(TaskCreationOptions.RunContinuationsAsynchronously);
        refresh = form.TryRefreshAsync();
        var replacement = new Loan { Borrower = "Cara" };
        load.SetResult(replacement);
        Check(await refresh && form.Edit == replacement && !form.IsRefreshPending && !form.IsDirty &&
            form.RefreshMessage == null && applied == 1 && writes == 1 && reads == 3 && !await form.TryRefreshAsync(),
            "Only one refresh can install the committed draft");

        var late = new TaskCompletionSource<FormSaveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        form.SaveHandler = (_, _) => late.Task;
        replacement.Borrower = "Submitted";
        var write = form.TrySaveAsync();
        replacement.Borrower = "Still editing";
        late.SetResult(saved);
        Check(!await write && form.IsDirty && form.IsRefreshPending && replacement.Borrower == "Still editing" &&
            !await form.TryRefreshAsync(), "A commit acknowledgement cannot accept edits made during the write");
        form.Cancel();
        Check(replacement.Borrower == "Submitted", "The submitted value became the baseline for the next discard");
        load = new(TaskCreationOptions.RunContinuationsAsynchronously);
        refresh = form.TryRefreshAsync();
        var another = new Loan();
        form.Edit = another;
        load.SetResult(new());
        Check(!await refresh && applied == 1 && form.Edit == another && !form.IsRefreshPending && !form.IsRefreshing,
            "Moving to another draft releases the stale retry without applying it");

        var deferred = new TaskCompletionSource<FormSaveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        form.SaveHandler = (_, _) => deferred.Task;
        another.Borrower = "First";
        var saving = form.TrySaveAsync();
        another.Borrower = "Corrected";
        deferred.SetResult(rejected);
        Check(!await saving && !form.HasErrors && borrower.ErrorMessage == null && form.IsDirty,
            "A stale rejection must not label newer input");

        load = new(TaskCreationOptions.RunContinuationsAsynchronously);
        form.SaveHandler = (_, _) => Task.FromResult(saved);
        Check(!await form.TrySaveAsync() && form.IsRefreshPending, "Second commit awaits its read");
        refresh = form.TryRefreshAsync();
        another.Quantity = 7; // No notification until the application raises one.
        load.SetResult(new());
        Check(!await refresh && form.IsDirty && form.Edit == another && applied == 1 && another.Quantity == 7,
            "A late read checks the values even if the change notification has not arrived");

        foreach (var result in new[] { rejected, FormSaveResult.Saved() })
        {
            form.AcceptChanges();
            var response = new TaskCompletionSource<FormSaveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            form.SaveHandler = (_, _) => response.Task;
            var submitted = another.Quantity;
            saving = form.TrySaveAsync();
            another.Quantity++;
            response.SetResult(result);
            Check(!await saving && !form.HasErrors && borrower.ErrorMessage == null && form.IsDirty,
                "A silent edit during the write cannot be accepted or labeled with stale server errors");
            form.Cancel();
            Check(another.Quantity == submitted, "Discard keeps the baseline from before the silent edit");
        }
        var validation = new TaskCompletionSource<IEnumerable<FormError>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writesBefore = writes;
        form.Validator = (_, _) => validation.Task;
        form.SaveHandler = (_, _) => { writes++; return Task.FromResult(FormSaveResult.Saved()); };
        saving = form.TrySaveAsync();
        another.Quantity++;
        validation.SetResult([]);
        Check(!await saving && form.IsDirty && writes == writesBefore,
            "A delayed notification cannot let unvalidated values reach the handler");

        await CheckRetiredRefresh(window);
    }

    private static async Task CheckRetiredRefresh(Window window)
    {
        var draft = new Loan();
        var nextWrite = new TaskCompletionSource<FormSaveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int writes = 0, reads = 0;
        var committed = FormSaveResult.SavedPendingRefresh(_ => Task.FromResult(++reads), _ => null);
        var form = new Form
        {
            Edit = draft, Children = { new Field { Bind = nameof(Loan.Borrower) } },
            SaveHandler = (_, _) => ++writes == 1 ? Task.FromResult(committed) : nextWrite.Task
        };
        window.Content = form;
        await Settle();
        draft.Borrower = "First";
        Check(!await form.TrySaveAsync() && form.IsRefreshPending, "First write needs a retry");
        draft.Borrower = "Second";
        var save = form.TrySaveAsync();
        draft.Borrower = "Still editing";
        nextWrite.SetResult(FormSaveResult.Saved());
        Check(!await save && form.IsDirty && !form.IsRefreshPending && draft.Borrower == "Still editing",
            "A newer commit retires the previous read without accepting later edits");
        form.Cancel();
        Check(!await form.TryRefreshAsync() && reads == 0, "Discard cannot revive a read for an older write");

        var replacement = new Loan();
        form.SaveHandler = (_, _) => Task.FromResult(committed);
        var property = DependencyPropertyDescriptor.FromProperty(Form.RefreshMessageProperty, typeof(Form));
        void SwapDraft(object? sender, EventArgs args)
        {
            if (form.RefreshMessage != null) form.Edit = replacement;
        }
        property.AddValueChanged(form, SwapDraft);
        try { await form.TrySaveAsync(); }
        finally { property.RemoveValueChanged(form, SwapDraft); }
        Check(ReferenceEquals(form.Edit, replacement) && !form.IsRefreshPending && form.RefreshMessage == null &&
            !form.RetryRefreshCommand.CanExecute(null) && form.SubmitCommand.CanExecute(null),
            "A binding that switches drafts during publication cannot strand the new draft in retry mode");

        var read = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        form.SaveHandler = (_, _) => Task.FromResult(FormSaveResult.SavedPendingRefresh(token =>
        {
            token.Register(() => throw new InvalidOperationException("Retired callback"));
            return read.Task;
        }, _ => throw new InvalidOperationException("A retired result must never be applied.")));
        await form.TrySaveAsync();
        var retry = form.TryRefreshAsync();
        Check(form.IsRefreshing, "The retry is active");
        form.Edit = draft;
        read.SetResult(1);
        Check(!await retry && !form.IsRefreshPending && !form.IsRefreshing &&
            ReferenceEquals(((Field)form.Children[0]).DataContext, draft),
            "A throwing cancellation callback cannot interrupt the switch to another draft");
    }

    private static async Task CheckSparseChanges(Window window)
    {
        var owners = Enumerable.Range(0, 20).Select(_ => new Loan()).ToArray();
        var summary = new ChangeSummary();
        var form = new Form { Edit = owners, Children = { summary } };
        foreach (var owner in owners)
            form.Children.Add(new Field { DataContext = owner, Bind = nameof(Loan.Borrower), Label = $"Owner {form.Children.Count}" });
        var alias = new Field { DataContext = owners[0], Bind = nameof(Loan.Borrower), Label = "Alias" };
        form.Children.Add(alias);
        window.Content = new ScrollViewer { Content = form };
        await Settle();
        owners[^1].Borrower = "Last";
        owners[0].Borrower = "First";
        await Settle();
        string Labels() => string.Join(", ", summary.Items.Cast<object>());
        var first = (Field)form.Children[1];
        var last = (Field)form.Children[20];
        Check(Labels() == $"{first.Caption}, {last.Caption}", $"Sparse changes retain form order, got {Labels()}");
        ((TextBox)alias.Editor!).Text = "";
        await Settle();
        Check(Labels() == $"{alias.Caption}, {last.Caption}", "A pending alias is the summary target");
        form.Children.Remove(alias);
        await Settle();
        Check(Labels() == $"{first.Caption}, {last.Caption}" && !form.HasErrors, "Removing an invalid alias restores the surviving target");
        first.DataContext = owners[1];
        owners[0].Borrower = "Retired";
        await Settle();
        Check(Labels() == last.Caption, "Rebound and retired owners cannot leave links behind");
        owners[^1].Borrower = "Ada";
        await Settle();
        Check(!form.IsDirty && summary.Items.Count == 0, "Clearing the last dirty owner immediately cleans the form");
        var input = (TextBox)last.Editor!;
        input.Text = "";
        await Settle();
        Check(form.HasErrors && form.IsDirty && summary.Items.Count == 1, "A rejected value is still a change");
        input.GetBindingExpression(TextBox.TextProperty)!.UpdateTarget();
        await Settle();
        Check(input.Text == "Ada" && !form.HasErrors && !form.IsDirty && summary.Items.Count == 0,
            "Retracting rejected text without a source update removes the stale summary entry");
    }
}
