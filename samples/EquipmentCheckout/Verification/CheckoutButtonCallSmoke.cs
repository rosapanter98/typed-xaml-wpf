using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace EquipmentCheckout.Verification;

public sealed partial class CheckoutLoan : ObservableObject
{
    [ObservableProperty]
    public partial bool CanReturn { get; set; }
}

public sealed partial class ButtonCallDraft : ObservableObject
{
    public CheckoutLoan[] Loans { get; } = [new() { CanReturn = true }, new()];
    internal CheckoutLoan? LastReturned { get; private set; }

    public ButtonCallDraft()
    {
        // Stock WPF needs a command notification when an individual loan changes.
        foreach (var loan in Loans)
            loan.PropertyChanged += (_, _) => ReturnCommand.NotifyCanExecuteChanged();
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReturnCommand))]
    public partial bool CanEdit { get; set; }

    private bool CanReturn(CheckoutLoan? loan) => CanEdit && loan is { CanReturn: true };

    [RelayCommand(CanExecute = nameof(CanReturn))]
    public void Return(CheckoutLoan loan)
    {
        LastReturned = loan;
        loan.CanReturn = false;
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool CanSave { get; set; }

    internal int SaveCount { get; private set; }
    internal TaskCompletionSource SaveFinished { get; } = new();

    [RelayCommand(CanExecute = nameof(CanSave))]
    public Task SaveAsync()
    {
        SaveCount++;
        return SaveFinished.Task;
    }
}

public partial class StockButtonCallProbe : UserControl
{
    public StockButtonCallProbe() => InitializeComponent();
}

public partial class CompiledButtonCallProbe : UserControl
{
    public CompiledButtonCallProbe() => InitializeComponent();
}

internal static class CheckoutButtonCallSmoke
{
    internal static void Run()
    {
        Exercise(new StockButtonCallProbe());
        Exercise(new CompiledButtonCallProbe());
        Console.WriteLine("PASS  stock and tx:Call buttons guarded saves and returned the correct loan on both drafts.");
    }

    private static void ExerciseReturns(UserControl view, ButtonCallDraft draft)
    {
        var list = AppSmoke.Named<ItemsControl>(view, "LoanList");
        list.UpdateLayout();
        var first = ReturnButton(0);
        var second = ReturnButton(1);
        CheckRows(false, false, "before editing");
        draft.CanEdit = true;
        CheckRows(true, false, "after enabling edits");
        draft.Loans[1].CanReturn = true;
        CheckRows(true, true, "after enabling the second loan");

        var invoke = (IInvokeProvider)new ButtonAutomationPeer(second).GetPattern(PatternInterface.Invoke);
        invoke.Invoke();
        CheckRows(true, false, "after returning the second loan");
        if (!ReferenceEquals(draft.LastReturned, draft.Loans[1]))
            throw new InvalidOperationException($"{view.GetType().Name} did not return the current draft's second loan.");

        Button ReturnButton(int index)
        {
            var presenter = list.ItemContainerGenerator.ContainerFromIndex(index) as ContentPresenter
                ?? throw new InvalidOperationException($"{view.GetType().Name} did not realize loan {index + 1}.");
            presenter.ApplyTemplate();
            return (Button)list.ItemTemplate.FindName("ReturnButton", presenter);
        }

        void CheckRows(bool firstEnabled, bool secondEnabled, string stage)
        {
            HeadlessWindow.Pump();
            if (first.IsEnabled != firstEnabled || second.IsEnabled != secondEnabled)
                throw new InvalidOperationException($"{view.GetType().Name} had incorrect Return buttons {stage}.");
        }
    }

    private static void Exercise(UserControl view)
    {
        var first = new ButtonCallDraft();
        view.DataContext = first;
        using var window = new HeadlessWindow(view, 240, 120);
        var save = AppSmoke.Named<Button>(view, "Save");
        var invoke = (IInvokeProvider)new ButtonAutomationPeer(save).GetPattern(PatternInterface.Invoke);

        CheckEnabled(false, "before editing");
        first.CanSave = true;
        CheckEnabled(true, "after editing");

        // Both clicks are queued before WPF dispatches the first one.
        invoke.Invoke();
        invoke.Invoke();
        CheckEnabled(false, "during the pending save");
        if (first.SaveCount != 1)
            throw new InvalidOperationException($"{view.GetType().Name} started {first.SaveCount} saves for two queued clicks.");
        first.SaveFinished.SetResult();
        CheckEnabled(true, "after the save finished");
        ExerciseReturns(view, first);

        var replacement = new ButtonCallDraft();
        view.DataContext = replacement;
        CheckEnabled(false, "after replacing the draft");
        replacement.CanSave = true;
        CheckEnabled(true, "after editing the replacement");
        invoke.Invoke();
        CheckEnabled(false, "while saving the replacement");
        if (first.SaveCount != 1 || replacement.SaveCount != 1)
            throw new InvalidOperationException($"{view.GetType().Name} did not save only the current draft.");
        replacement.SaveFinished.SetResult();
        CheckEnabled(true, "after the replacement save finished");
        ExerciseReturns(view, replacement);

        void CheckEnabled(bool expected, string stage)
        {
            HeadlessWindow.Pump();
            if (save.IsEnabled != expected || save.Command?.CanExecute(null) != expected)
                throw new InvalidOperationException($"{view.GetType().Name} expected Save enabled = {expected} {stage}.");
        }
    }
}
