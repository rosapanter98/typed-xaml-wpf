using System.Windows;
using System.Windows.Data;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>A completed write. Return the new draft only when the write itself refreshed the editor.</summary>
public readonly record struct FormSaveResult
{
    /// <summary>The write committed, even when loading the new state still needs to be retried.</summary>
    public bool Succeeded { get; }
    public object? ReplacementDraft { get; }
    public string? Error { get; }
    private readonly IReadOnlyList<FormError>? errors;
    public IReadOnlyList<FormError> Errors => errors ?? Array.Empty<FormError>();
    public bool IsRefreshPending => LoadRefresh != null;
    public string? RefreshMessage { get; }
    internal Func<CancellationToken, Task<Func<object?>>>? LoadRefresh { get; }

    private FormSaveResult(bool succeeded, object? replacementDraft = null, string? error = null,
        IReadOnlyList<FormError>? errors = null, Func<CancellationToken, Task<Func<object?>>>? load = null,
        string? message = null)
    {
        Succeeded = succeeded;
        ReplacementDraft = replacementDraft;
        Error = error;
        this.errors = errors;
        LoadRefresh = load;
        RefreshMessage = message;
    }

    public static FormSaveResult Saved(object? replacementDraft = null) => new(true, replacementDraft);
    public static FormSaveResult Failed(string? error = null) => new(false, error: error);

    /// <summary>The server rejected the write. Member names are Field.Bind paths.</summary>
    public static FormSaveResult Rejected(params FormError[] errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Length == 0 || Array.Exists(errors, error => error == null || string.IsNullOrWhiteSpace(error.Message)))
            throw new ArgumentException("Supply at least one error and a message for each error.", nameof(errors));
        return new(false, error: errors[0].Message, errors: Array.AsReadOnly((FormError[])errors.Clone()));
    }

    /// <summary>
    /// The write committed. Load only the missing data on retry, without changing the draft.
    /// Apply runs on the UI thread only if the draft is still current. Return the installed
    /// replacement draft, or null if the same draft remains in use.
    /// </summary>
    public static FormSaveResult SavedPendingRefresh<T>(Func<CancellationToken, Task<T>> load,
        Func<T, object?> apply, string? message = null)
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(apply);
        return new(true, load: async token =>
        {
            var data = await load(token);
            return () => apply(data);
        }, message: message);
    }
}

public sealed partial class Form
{
    /// <summary>Awaits the actual write. If SaveCommand is also set, only its CanExecute is used.</summary>
    [DependencyProperty(Validate = nameof(ValidSaveHandler))]
    public partial Func<object, CancellationToken, Task<FormSaveResult>>? SaveHandler { get; set; }
    [DependencyProperty] public partial bool IsSaving { get; private set; }

    private CancellationTokenSource? saving;

    // Multicast delegates return only the last task, making earlier writes unobservable.
    private static bool ValidSaveHandler(Func<object, CancellationToken, Task<FormSaveResult>>? value) =>
        value == null || value.GetInvocationList().Length == 1;

    partial void OnSaveHandlerChanged(Func<object, CancellationToken, Task<FormSaveResult>>? value)
    {
        CancelRequest(saving);
        ClearPendingRefresh();
        RefreshActions();
    }

    internal bool Busy => IsSaving || IsRefreshing || refreshing != null;

    partial void OnIsSavingChanged(bool value) => UpdateBusy();
    partial void OnIsRefreshingChanged(bool value) => UpdateBusy();

    private void UpdateBusy()
    {
        // Keep the application's IsEnabled binding intact and lock only this draft while writing.
        content.IsEnabled = !Busy;
        RefreshActions();
        CommandManager.InvalidateRequerySuggested();
    }

    private void FlushFocusedBinding()
    {
        if (Keyboard.FocusedElement is not DependencyObject focused || Owner(focused) != this) return;
        // Flush any pending LostFocus binding before disabling content for the save.
        var enumerator = focused.GetLocalValueEnumerator();
        while (enumerator.MoveNext())
        {
            var entry = enumerator.Current;
            if (BindingOperations.GetBindingExpressionBase(focused, entry.Property) is not { IsDirty: true } binding)
                continue;
            if (binding is PriorityBindingExpression priority)
            {
                if (priority.ActiveBindingExpression is not { } active) continue;
                binding = active;
            }
            if (binding.ParentBindingBase is Binding { UpdateSourceTrigger: UpdateSourceTrigger.Explicit }
                or MultiBinding { UpdateSourceTrigger: UpdateSourceTrigger.Explicit }) continue;
            binding.UpdateSource();
        }
    }

    private async Task<bool> PersistAsync(object draft, Func<object, CancellationToken, Task<FormSaveResult>> handler,
        Func<bool> sameDraft, (Snapshot Snapshot, object? Value)[] submitted, CancellationToken cancellationToken)
    {
        var revision = editRevision;
        var context = DataContext;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        saving = request;
        bool CurrentDraft() => editRevision == revision && sameDraft();
        bool focusRejected = false;
        object accepted;
        try
        {
            IsSaving = true;
            if (!CurrentDraft() || request.IsCancellationRequested) return false;
            FormSaveResult result;
            Task<FormSaveResult>? write = null;
            try
            {
                write = handler(draft, request.Token);
                result = await write.WaitAsync(request.Token);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                if (write != null) _ = write.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                cancellationToken.ThrowIfCancellationRequested();
                return false;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                result = FormSaveResult.Failed(error.GetBaseException().Message);
            }
            bool SameOwner() => ReferenceEquals(Edit, draft) && ReferenceEquals(context, DataContext) && handler == SaveHandler;
            if (result.LoadRefresh != null && SameOwner())
            {
                // A durable write must not be replayed. Only the values submitted
                // were saved, even if another edit arrived during the write.
                var message = string.IsNullOrWhiteSpace(result.RefreshMessage)
                    ? ControlText.Get(this, "RefreshPending", "Saved. Refresh to see the latest data.") : result.RefreshMessage;
                if (!SameOwner()) return false;
                foreach (var (snapshot, value) in submitted) snapshot.Accept(value);
                pendingRefresh = result.LoadRefresh;
                // Either property can cause an application binding to replace Edit.
                // Never republish a pending state that EditChanged just cleared.
                IsRefreshPending = true;
                if (ReferenceEquals(pendingRefresh, result.LoadRefresh)) RefreshMessage = message;
                if (ReferenceEquals(pendingRefresh, result.LoadRefresh)) Edited();
                cancellationToken.ThrowIfCancellationRequested();
                // Never automatically resume a navigation after an incomplete reload.
                return false;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (request.IsCancellationRequested) return false;
            if (!result.Succeeded)
            {
                if (CurrentDraft())
                {
                    if (result.Errors.Count == 0) ReportSaveError(result.Error);
                    else
                    {
                        ReportFieldErrors(result.Errors);
                        focusRejected = true;
                    }
                }
                return false;
            }

            // A refresh may replace the entire list and its selected draft. Never accept or
            // navigate away from an unrelated replacement or edits made during the write.
            accepted = result.ReplacementDraft ?? draft;
            if (ReferenceEquals(accepted, draft))
            {
                // A newer successful write supersedes any previous read, even
                // if edits made during this write prevent accepting its values.
                if (SameOwner()) ClearPendingRefresh();
                if (!CurrentDraft()) return false;
                foreach (var (snapshot, value) in submitted) snapshot.Accept(value);
                Edited();
            }
            else if (!ReferenceEquals(Edit, accepted) || IsDirty) return false;
        }
        finally
        {
            saving = null;
            IsSaving = false;
            if (focusRejected && CurrentDraft() && HasErrors) FocusFirstError();
        }
        return ReferenceEquals(context, DataContext) && ReferenceEquals(Edit, accepted) && !IsDirty;
    }

    private void ReportSaveError(string? message)
    {
        validatorErrors = [new FormError(string.IsNullOrWhiteSpace(message)
            ? ControlText.Get(this, "SaveFailed", "The changes could not be saved.") : message)];
        RefreshErrors();
    }
}
