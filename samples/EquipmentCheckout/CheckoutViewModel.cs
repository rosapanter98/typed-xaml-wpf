using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EquipmentCheckout.Data;

namespace EquipmentCheckout;

public sealed class CheckoutDraft : ObservableObject
{
    private string equipment = "";
    private string borrower = "";
    private int quantity = 1;
    private bool returned;

    public string Equipment { get => equipment; set => SetProperty(ref equipment, value); }
    public string Borrower { get => borrower; set => SetProperty(ref borrower, value); }
    public bool Returned { get => returned; set => SetProperty(ref returned, value); }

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
            await LoadAsync(Selection?.Id);
            Status = "Loans reloaded";
        }
        catch (Exception error)
        {
            Status = "Reload failed. " + error.GetBaseException().Message;
        }
        finally { IsBusy = false; }
    }

    internal async Task<IEnumerable<TypedXaml.Wpf.Controls.FormError>> ValidateLoanAsync(object draft, CancellationToken token)
    {
        // Catch stale edits before dispatching Save. The database still owns write concurrency.
        if (Selection is not { } original) return [];
        var current = await repository.FindAsync(original.Id, token);
        token.ThrowIfCancellationRequested();
        LoanChanged = current != original;
        return !LoanChanged ? [] : [new("This loan changed since it was opened. Reload before saving.")];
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
    public bool IsDirty => Draft.Equipment != (Selection?.Equipment ?? "") ||
        Draft.Borrower != (Selection?.Borrower ?? "") ||
        Draft.Quantity != (Selection?.Quantity ?? 1) ||
        Draft.Returned != (Selection?.Returned ?? false);

    public string EditorHint => IsDirty ? "Unsaved changes" :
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
    private async Task SaveAsync()
    {
        var checkout = new Checkout(Selection?.Id ?? 0, Draft.Equipment.Trim(), Draft.Borrower.Trim(),
            Draft.Quantity, Draft.Returned);
        IsBusy = true;
        Status = "Saving checkout…";
        try
        {
            int id = await repository.SaveAsync(checkout);
            await LoadAsync(id);
            Status = "Checkout saved";
        }
        catch (Exception error)
        {
            Status = "Save failed. " + error.GetBaseException().Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseSavedLoan))]
    private async Task RemoveAsync()
    {
        int id = Selection!.Id;
        IsBusy = true;
        Status = "Removing checkout…";
        try
        {
            await repository.RemoveAsync(id);
            await LoadAsync();
            Status = "Checkout removed";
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
