using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

public sealed partial class Form
{
    /// <summary>The write committed but the view still needs to load the saved data.</summary>
    [DependencyProperty] public partial bool IsRefreshPending { get; private set; }
    [DependencyProperty] public partial bool IsRefreshing { get; private set; }
    [DependencyProperty] public partial string? RefreshMessage { get; private set; }
    public ICommand RetryRefreshCommand { get; }

    private Func<CancellationToken, Task<Func<object?>>>? pendingRefresh;
    private CancellationTokenSource? refreshing;
    private bool CanRefresh => IsRefreshPending && pendingRefresh != null && !IsDirty && Edit != null &&
        !Busy && !IsValidating && !switching && !resetting && !prompting;

    private static void CancelRequest(CancellationTokenSource? request)
    {
        try { request?.Cancel(); }
        catch (AggregateException) when (request?.IsCancellationRequested == true)
        {
            // Registrations run inline. A retired handler must not interrupt
            // binding the next draft or unloading the form.
        }
    }

    private void ClearPendingRefresh()
    {
        if (pendingRefresh == null) return;
        pendingRefresh = null;
        IsRefreshPending = false;
        RefreshMessage = null;
        CancelRequest(refreshing);
    }

    /// <summary>Retry just the read after a committed save. Never invokes SaveCommand or SaveHandler.</summary>
    public async Task<bool> TryRefreshAsync(CancellationToken cancellationToken = default)
    {
        VerifyAccess();
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanRefresh || pendingRefresh is not { } load) return false;
        var draft = Edit;
        var context = DataContext;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        refreshing = request;
        var revision = editRevision;
        Task<Func<object?>>? read = null;
        bool Current() => ReferenceEquals(pendingRefresh, load) && ReferenceEquals(Edit, draft) &&
            ReferenceEquals(DataContext, context) && revision == editRevision && !request.IsCancellationRequested;
        try
        {
            FlushFocusedBinding();
            InvalidateSnapshots();
            RefreshDirty();
            if (!Current() || IsDirty || IsValidating || switching || resetting || prompting) return false;
            IsRefreshing = true;
            if (!Current()) return false;
            read = load(request.Token);
            var apply = await read.WaitAsync(request.Token);
            cancellationToken.ThrowIfCancellationRequested();
            if (!Current()) return false;
            // A plain setter may not notify, and a cross-thread notification may still be queued.
            InvalidateSnapshots();
            RefreshDirty();
            if (!Current() || IsDirty) return false;
            // The callback may itself install a new Edit, which retires this request.
            refreshing = null;
            var accepted = apply() ?? draft;
            if (!ReferenceEquals(context, DataContext) || !ReferenceEquals(Edit, accepted) || IsDirty) return false;
            ClearPendingRefresh();
            return true;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (read != null) _ = read.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Current()) RefreshMessage = ControlText.Get(this, "RefreshFailed", "Saved. Refresh failed. {0}",
                error.GetBaseException().Message);
            return false;
        }
        finally
        {
            refreshing = null;
            if (IsRefreshing) IsRefreshing = false;
            else RefreshActions();
        }
    }

    private sealed class RefreshCommand(Form form) : ICommand
    {
        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter) => form.CanRefresh;
        public async void Execute(object? parameter) => await form.TryRefreshAsync();
        internal void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
