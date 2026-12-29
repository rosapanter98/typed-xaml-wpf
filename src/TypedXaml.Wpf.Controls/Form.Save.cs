using System.Windows;
using System.Windows.Data;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>A completed write. Return the new draft only when the write itself refreshed the editor.</summary>
public readonly record struct FormSaveResult
{
    public bool Succeeded { get; }
    public object? ReplacementDraft { get; }
    public string? Error { get; }

    private FormSaveResult(bool succeeded, object? replacementDraft, string? error)
        => (Succeeded, ReplacementDraft, Error) = (succeeded, replacementDraft, error);

    public static FormSaveResult Saved(object? replacementDraft = null) => new(true, replacementDraft, null);
    public static FormSaveResult Failed(string? error = null) => new(false, null, error);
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
        saving?.Cancel();
        RefreshActions();
    }

    partial void OnIsSavingChanged(bool value)
    {
        // Keep the application's IsEnabled binding intact and lock only this draft while writing.
        content.IsEnabled = !value;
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
        Func<bool> sameDraft, CancellationToken cancellationToken)
    {
        var revision = editRevision;
        var context = DataContext;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        saving = request;
        bool CurrentDraft() => editRevision == revision && sameDraft();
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
            cancellationToken.ThrowIfCancellationRequested();
            if (request.IsCancellationRequested) return false;
            if (!result.Succeeded)
            {
                if (CurrentDraft()) ReportSaveError(result.Error);
                return false;
            }

            // A refresh may replace the entire list and its selected draft. Never accept or
            // navigate away from an unrelated replacement or edits made during the write.
            accepted = result.ReplacementDraft ?? draft;
            if (ReferenceEquals(accepted, draft))
            {
                if (!CurrentDraft()) return false;
                AcceptChanges();
            }
            else if (!ReferenceEquals(Edit, accepted) || IsDirty) return false;
        }
        finally
        {
            saving = null;
            IsSaving = false;
        }
        return ReferenceEquals(context, DataContext) && ReferenceEquals(Edit, accepted) && !IsDirty;
    }

    private void ReportSaveError(string? message)
    {
        validatorErrors = [new FormError(string.IsNullOrWhiteSpace(message) ? "The changes could not be saved." : message)];
        RefreshErrors();
    }
}
