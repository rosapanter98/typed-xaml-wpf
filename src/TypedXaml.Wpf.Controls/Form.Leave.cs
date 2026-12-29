using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

public sealed partial class Form
{
    // A loaded workspace can legitimately have no selection yet. New may
    // start its first draft, but not while a binding has failed to resolve.
    private bool ReadyToLeave => IsLoaded && IsEnabled && !prompting && !resetting && !IsSaving && !IsValidating &&
        (Edit != null || !IsDirty && BindingOperations.GetBindingExpressionBase(this, EditProperty) is
            null or { Status: BindingStatus.Active });
    internal bool CanBeginLeave => !switching && ReadyToLeave && (!IsDirty || ConfirmDiscard);

    /// <summary>
    /// Ask before leaving a modified draft. A dirty form requires ConfirmDiscard.
    /// Save must complete through SaveHandler before the caller may leave.
    /// </summary>
    public Task<bool> TryLeaveAsync(CancellationToken cancellationToken = default) =>
        TryLeaveAsync(cancellationToken, null, null);

    // Keep the same exclusion as guarded grid selection until the command
    // actually runs. Releasing it first could run a second action on requery.
    internal async Task<bool> TryLeaveAsync(CancellationToken cancellationToken, Func<bool>? eligible, Action? leave)
    {
        VerifyAccess();
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanBeginLeave) return false;

        var draft = Edit;
        var context = DataContext;
        var owner = Window.GetWindow(this);
        var handler = SaveHandler;
        var save = SaveCommand;
        var validator = Validator;
        var confirm = ConfirmDiscard;
        var stale = false;
        void Unload(object sender, RoutedEventArgs args) => stale = true;
        void Rebind(object sender, DependencyPropertyChangedEventArgs args) => stale = true;
        bool Current() => !stale && ReadyToLeave &&
            ReferenceEquals(Edit, draft) && ReferenceEquals(DataContext, context) && Window.GetWindow(this) == owner &&
            SaveHandler == handler && SaveCommand == save && Validator == validator && ConfirmDiscard == confirm;
        bool Allowed()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Current()) return false;
            if (eligible == null) return true;
            var revision = editRevision;
            var values = CapturePlainValues();
            var enabled = eligible();
            cancellationToken.ThrowIfCancellationRequested();
            return enabled && Current() && Unchanged(values) && editRevision == revision;
        }

        switching = true;
        Unloaded += Unload;
        DataContextChanged += Rebind;
        try
        {
            RefreshActions();
            if (!Allowed()) return false;
            // A shortcut can run before focus leaves a LostFocus binding.
            FlushFocusedBinding();
            if (!Current()) return false;
            if (HasChanges() != IsDirty) RefreshDirty();
            if (IsDirty)
            {
                if (!confirm || !Allowed()) return false;
                var choice = SelectionPrompt != null || handler != null && DiscardPrompt == null
                    ? PromptChanges(AskToSwitch)
                    : ConfirmDiscardChanges() ? FormSelectionChoice.Discard : FormSelectionChoice.KeepEditing;
                if (!Allowed()) return false;
                switch (choice)
                {
                    case FormSelectionChoice.Discard:
                        Cancel();
                        break;
                    case FormSelectionChoice.Save:
                        // Dispatching an ICommand alone does not confirm a write.
                        if (handler == null || !await TrySaveAsync(cancellationToken, Allowed)) return false;
                        // PersistAsync accepts a replacement only when the handler
                        // explicitly returned that same clean draft.
                        draft = Edit;
                        var revision = editRevision;
                        await Dispatcher.Yield(DispatcherPriority.DataBind);
                        await StateOverlay.WaitForDismissal(this).WaitAsync(cancellationToken);
                        if (revision != editRevision) return false;
                        break;
                    default:
                        return false;
                }
            }
            if (!Allowed() || IsDirty || HasChanges()) return false;
            foreach (var error in TemplateErrors(content))
                if (error.BindingInError is BindingExpressionBase { IsDirty: true, Target: FrameworkElement target } &&
                    Owner(target) == this) return false;
            cancellationToken.ThrowIfCancellationRequested();
            leave?.Invoke();
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (Current()) ReportSaveError(error.GetBaseException().Message);
            return false;
        }
        finally
        {
            Unloaded -= Unload;
            DataContextChanged -= Rebind;
            switching = false;
            RefreshActions();
        }
    }
}
