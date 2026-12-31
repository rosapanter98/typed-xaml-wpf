using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EquipmentCheckout.Data;
using Microsoft.EntityFrameworkCore;
#if CHECKOUT_CONTROLS_38
using TypedXaml.Wpf.Controls;
#endif

namespace EquipmentCheckout;

public sealed partial class CheckoutDraft : ObservableObject
{
    private int quantity = 1;
    // A committed insert needs an identity even when the refresh is interrupted.
    // An unrelated draft always starts without this write.
    internal Checkout? PendingRefresh { get; set; }

    [ObservableProperty]
    public partial string Equipment { get; set; } = "";

    [ObservableProperty]
    public partial string Borrower { get; set; } = "";

    [ObservableProperty]
    public partial bool Returned { get; set; }

    public int Quantity
    {
        get => quantity;
        set
        {
            if (value is < 1 or > 99)
                throw new ArgumentOutOfRangeException(nameof(value), "Enter a quantity from 1 to 99.");
            SetProperty(ref quantity, value);
        }
    }

    internal static CheckoutDraft From(Checkout? checkout)
        => checkout is null ? new() : new()
        {
            Equipment = checkout.Equipment,
            Borrower = checkout.Borrower,
            Quantity = checkout.Quantity,
            Returned = checkout.Returned
        };
}

public sealed partial class CheckoutViewModel : ObservableObject
{
    private const string LoanConflict = "This loan changed since it was opened. Reload before saving.";
    private readonly CheckoutRepository repository;
    private Checkout? selection;
    private CheckoutDraft draft = new();
    private bool isBusy;

    [ObservableProperty]
    private string status = "Ready";

#if CHECKOUT_CONTROLS_25
    [ObservableProperty]
    private string loanSearch = "";

#if CHECKOUT_FORMS_26
    [ObservableProperty]
    private bool loanChanged;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task ReloadLoanAsync()
    {
        IsBusy = true;
        try
        {
            Status = "Reloading loans…";
            await LoadAsync(Draft.PendingRefresh?.Id ?? Selection?.Id);
            Status = "Loans reloaded";
        }
        catch (Exception error)
        {
            Status = "Reload failed. " + error.GetBaseException().Message;
        }
        finally { IsBusy = false; }
    }

    internal async Task<IEnumerable<TypedXaml.Wpf.Controls.FormError>> ValidateLoanAsync(CheckoutDraft draft, CancellationToken token)
    {
        // Catch stale edits before dispatching Save. The database still owns write concurrency.
        if ((draft.PendingRefresh ?? Selection) is not { } original) return [];
        var current = await repository.FindAsync(original.Id, token);
        token.ThrowIfCancellationRequested();
        LoanChanged = current != original;
        return !LoanChanged ? [] : [new(LoanConflict)];
    }
#endif
#endif

    public ObservableCollection<Checkout> Checkouts { get; } = [];

    internal CheckoutViewModel(CheckoutRepository repository)
    {
        this.repository = repository;
        draft.PropertyChanged += OnDraftChanged;
    }

    public Checkout? Selection
    {
        get => selection;
        set
        {
            if (SetProperty(ref selection, value))
                ResetDraft();
        }
    }

    public CheckoutDraft Draft => draft;
    public bool HasSelection => Selection is not null;
    public string EditorTitle => HasSelection ? "Edit checkout" : "New checkout";
    public bool IsDirty
    {
        get
        {
            if (Draft.PendingRefresh is { } saved)
                return Draft.Equipment.Trim() != saved.Equipment || Draft.Borrower.Trim() != saved.Borrower ||
                    Draft.Quantity != saved.Quantity || Draft.Returned != saved.Returned;
            return Draft.Equipment != (Selection?.Equipment ?? "") ||
                Draft.Borrower != (Selection?.Borrower ?? "") ||
                Draft.Quantity != (Selection?.Quantity ?? 1) ||
                Draft.Returned != (Selection?.Returned ?? false);
        }
    }

    public string EditorHint => IsDirty ? "Unsaved changes" :
        Draft.PendingRefresh is { } committed ? $"Checkout #{committed.Id:D3}" :
        HasSelection ? $"Checkout #{Selection!.Id:D3}" : "Add a record to the equipment log";
    public int OnLoanCount => Checkouts.Count(row => !row.Returned);
    public int ReturnedCount => Checkouts.Count(row => row.Returned);
    public bool CanEdit => !IsBusy;

    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (SetProperty(ref isBusy, value))
            {
                OnPropertyChanged(nameof(CanEdit));
                RefreshCommands();
            }
        }
    }

    private void ResetDraft()
    {
#if CHECKOUT_CONTROLS_27
        CopyMessage = "";
#endif
#if CHECKOUT_FORMS_26
        LoanChanged = false;
#endif
        draft.PropertyChanged -= OnDraftChanged;
        draft = CheckoutDraft.From(Selection);
        draft.PropertyChanged += OnDraftChanged;
        OnPropertyChanged(nameof(Draft));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(EditorTitle));
        OnPropertyChanged(nameof(EditorHint));
        OnPropertyChanged(nameof(IsDirty));
        RefreshCommands();
    }

    private void OnDraftChanged(object? sender, PropertyChangedEventArgs args)
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(EditorHint));
        SaveCommand.NotifyCanExecuteChanged();
    }

    private void RefreshCommands()
    {
        SaveCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
#if CHECKOUT_CONTROLS_27
        CopyLoanIdCommand.NotifyCanExecuteChanged();
#endif
        NewCheckoutCommand.NotifyCanExecuteChanged();
#if CHECKOUT_FORMS_26
        ReloadLoanCommand.NotifyCanExecuteChanged();
#endif
        CancelCommand.NotifyCanExecuteChanged();
    }

    internal async Task LoadAsync(int? selectedId = null)
    {
        ApplyRows(await repository.ListAsync(), selectedId);
    }

    internal void ApplyRows(List<Checkout> rows, int? selectedId = null)
    {
        Checkouts.Clear();
        foreach (var row in rows)
            Checkouts.Add(row);

        // Clearing the list clears the grid selection. Republish even an equal record
        // so the grid and details point at the freshly loaded row.
        selection = rows.FirstOrDefault(row => row.Id == selectedId) ?? rows.FirstOrDefault();
        OnPropertyChanged(nameof(Selection));
        ResetDraft();
        OnPropertyChanged(nameof(OnLoanCount));
        OnPropertyChanged(nameof(ReturnedCount));
    }

    private bool CanUseSavedLoan() => CanEdit && HasSelection;

#if CHECKOUT_CONTROLS_27
    [ObservableProperty]
    private string copyMessage = "";

    internal Action<string> CopyText { get; set; } = System.Windows.Clipboard.SetText;

    [RelayCommand(CanExecute = nameof(CanUseSavedLoan))]
    private void CopyLoanId()
    {
        if (Selection is not { } loan || IsBusy) return;
        try
        {
            CopyText(loan.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            CopyMessage = "ID copied";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            CopyMessage = "Clipboard busy. Try again.";
        }
    }
#endif
    private bool CanSave() => CanEdit &&
        Draft.Equipment.Trim().Length is > 0 and <= 100 &&
        Draft.Borrower.Trim().Length is > 0 and <= 100;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void NewCheckout()
    {
        if (Selection is null)
            ResetDraft();
        else
            Selection = null;

        Status = "New draft";
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void Cancel()
    {
        ResetDraft();
        Status = "Draft discarded";
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync() => await SaveDraftAsync(Draft, default);

#if CHECKOUT_CONTROLS_38
    internal async Task<FormSaveResult> SaveLoanAsync(CheckoutDraft draft, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(draft, Draft) || !CanSave())
            return FormSaveResult.Failed("This loan cannot be saved.");
        var result = await SaveDraftAsync(draft, token);
        if (result.Saved != null) return FormSaveResult.Saved(result.Saved);
#if CHECKOUT_CONTROLS_311
        if (result.Committed is { } committed)
        {
            // The insert has an identity. Retrying the read must never issue another write.
            return FormSaveResult.SavedPendingRefresh(repository.ListAsync, rows =>
            {
                if (Draft != draft || draft.PendingRefresh != committed || !rows.Any(row => row.Id == committed.Id))
                    throw new InvalidOperationException("The saved checkout is no longer available.");
                ApplyRows(rows, committed.Id);
                Status = "Checkout saved";
                return Draft;
            }, $"Checkout #{committed.Id:D3} saved. Refresh to see it in the list.");
        }
        if (result.Conflict is { } original && ReferenceEquals(draft, Draft) &&
            await repository.FindAsync(original.Id, token) is { } current)
        {
            var errors = new List<FormError>();
            void Conflict(string name) => errors.Add(new($"{name} changed. Reload to see the saved value.", name)
                { LinkText = $"Review {name}" });
            if (current.Equipment != original.Equipment) Conflict(nameof(draft.Equipment));
            if (current.Borrower != original.Borrower) Conflict(nameof(draft.Borrower));
            if (current.Quantity != original.Quantity) Conflict(nameof(draft.Quantity));
            if (current.Returned != original.Returned) Conflict(nameof(draft.Returned));
            if (errors.Count > 0) return FormSaveResult.Rejected(errors.ToArray());
        }
#endif
        return FormSaveResult.Failed(Status);
    }
#endif

    private readonly record struct SaveOutcome(CheckoutDraft? Saved = null, Checkout? Committed = null, Checkout? Conflict = null);

    private async Task<SaveOutcome> SaveDraftAsync(CheckoutDraft draft, CancellationToken token)
    {
        var original = draft.PendingRefresh ?? Selection;
        Checkout ReadDraft() => new(original?.Id ?? 0, draft.Equipment, draft.Borrower, draft.Quantity, draft.Returned);
        var input = ReadDraft();
        var checkout = input with { Equipment = input.Equipment.Trim(), Borrower = input.Borrower.Trim() };
        var committed = checkout == draft.PendingRefresh;
        IsBusy = true;
        Status = "Saving checkout…";
        try
        {
            token.ThrowIfCancellationRequested();
            if (!committed)
            {
                int writtenId = await repository.SaveAsync(checkout, original);
                checkout = checkout with { Id = writtenId };
                draft.PendingRefresh = checkout;
                committed = true;
            }
            var rows = await repository.ListAsync();
            if (token.IsCancellationRequested || !ReferenceEquals(Draft, draft) || input != ReadDraft())
            {
                Status = "Checkout saved. The current draft was kept.";
                return new(Committed: checkout);
            }
            if (!rows.Any(row => row.Id == checkout.Id))
            {
                Status = "The saved loan is no longer available.";
                return new(Committed: checkout);
            }
            ApplyRows(rows, checkout.Id);
            Status = "Checkout saved";
            return new(Saved: Draft);
        }
        catch (DbUpdateConcurrencyException) when (!committed)
        {
#if CHECKOUT_FORMS_26
            if (ReferenceEquals(draft, Draft)) LoanChanged = true;
#endif
            Status = LoanConflict;
            return new(Conflict: original);
        }
        catch (Exception error)
        {
            Status = (committed ? "Checkout saved. Refresh failed. " : "Save failed. ") + error.GetBaseException().Message;
            return new(Committed: committed ? checkout : null);
        }
        finally
        {
            if (committed && ReferenceEquals(draft, Draft))
            {
                OnPropertyChanged(nameof(IsDirty));
                OnPropertyChanged(nameof(EditorHint));
            }
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseSavedLoan))]
    private async Task RemoveAsync()
    {
        if (IsBusy || Selection is not { } selected) return;
        var original = Draft.PendingRefresh ?? selected;
        IsBusy = true;
        Status = "Removing checkout…";
        try
        {
            await repository.RemoveAsync(original);
            await LoadAsync();
            Status = "Checkout removed";
        }
        catch (DbUpdateConcurrencyException)
        {
#if CHECKOUT_FORMS_26
            if (ReferenceEquals(Selection, selected)) LoanChanged = true;
#endif
            Status = "This checkout changed or was already removed. Reload to see the latest loans.";
        }
        catch (Exception error)
        {
            Status = "Remove failed. " + error.GetBaseException().Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
