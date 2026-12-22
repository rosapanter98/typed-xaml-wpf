using System.ComponentModel.DataAnnotations;
using System.Windows.Controls;
using TypedXaml.Wpf;
using static EquipmentCheckout.Verification.AppSmoke;

namespace EquipmentCheckout.Verification;

public sealed partial class ReturnRequest
{
    [State] private CheckoutDraft draft = new();
    [State, Required, EmailAddress] private string? email;
    [State, Required, Compare(nameof(Email))] public partial string? Confirmation { get; set; }

    public string Summary => $"Return for {Draft.Borrower}";
    public bool CanSend => !HasErrors && Draft.Borrower.Length > 0;
    [DependsOn(nameof(Email))] public string Destination => FormatRecipient();
    private string FormatRecipient() => Email?.Trim() ?? "";

    internal (string? Previous, string? Current) LastChange { get; private set; }
    partial void OnEmailChanged(string? oldValue, string? newValue) => LastChange = (oldValue, newValue);

    internal TaskCompletionSource Receipt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal int Attempts { get; private set; }

    [Command(CanExecute = nameof(CanSend), Cancelable = true)]
    private async Task SendAsync(CancellationToken token)
    {
        Attempts++;
        await Receipt.Task.WaitAsync(token);
    }
}

public partial class ReactiveReturnProbe : UserControl
{
    public ReactiveReturnProbe() => InitializeComponent();

    internal static async Task VerifyAsync()
    {
        var request = new ReturnRequest();
        var view = new ReactiveReturnProbe { DataContext = request };
        using var host = new HeadlessWindow(view, 400, 220);
        var original = request.Draft;
        original.Borrower = "Ada";
        HeadlessWindow.Pump();
        Require(view.Heading.Text == "Return for Ada" && request.HasErrors && !view.Save.IsEnabled,
            "The initial empty address must block sending.");
        SetText(view.Address, "bad");
        SetText(view.RepeatAddress, "bad");
        Require(Validation.GetHasError(view.Address) && !Validation.GetHasError(view.RepeatAddress) &&
            !view.Save.IsEnabled, "Matching addresses must still pass the email rule.");

        const string recipient = "ada@example.org";
        SetText(view.Address, recipient);
        Require(!Validation.GetHasError(view.Address) && Validation.GetHasError(view.RepeatAddress) &&
            request.HasErrors && !view.Save.IsEnabled, "The error must move to the untouched confirmation.");
        Require(request.LastChange == ("bad", recipient) && view.Recipient.Text == recipient,
            "Old/new hooks and explicit dependencies must refresh together.");
        SetText(view.RepeatAddress, recipient);
        Require(!Validation.GetHasError(view.RepeatAddress) && !request.HasErrors && view.Save.IsEnabled,
            "Confirming a valid address must clear the error and enable sending.");

        SetText(view.Address, "grace@example.org");
        Require(Validation.GetHasError(view.RepeatAddress) && !view.Save.IsEnabled,
            "Changing a valid address must invalidate its previous confirmation.");
        int notifications = 0;
        request.ErrorsChanged += (_, _) => notifications++;
        request.ValidateAllProperties();
        view.Save.Command.Execute(null);
        Require(notifications == 0 && request.HasErrors && request.Attempts == 0,
            "An unchanged validation pass must preserve the error and block execution without duplicate events.");
        SetText(view.RepeatAddress, view.Address.Text);
        Require(notifications == 1 && !Validation.GetHasError(view.RepeatAddress) && view.Save.IsEnabled,
            "Correcting the confirmation must clear its error exactly once.");

        request.Draft = new CheckoutDraft();
        original.Borrower = "Retired";
        HeadlessWindow.Pump();
        Require(!view.Save.IsEnabled && view.Heading.Text == "Return for ", "Retired draft changed the command.");
        request.Draft.Borrower = "Grace";
        HeadlessWindow.Pump();
        Require(view.Save.IsEnabled && view.Heading.Text == "Return for Grace", "Nested draft edits must enable sending.");

        void CheckBusy(bool busy)
        {
            CheckoutLoanFeedbackSmoke.CheckOverlay<ProgressBar>(view.Save, busy);
            Require(view.Status.IsEnabled == busy && view.Stop.IsEnabled == busy && view.Save.IsEnabled != busy,
                "The command, typed status, cancellation and overlay must agree.");
        }

        CheckBusy(false);
        view.Save.Command.Execute(null);
        view.Save.Command.Execute(null);
        CheckBusy(true);
        Require(request.Attempts == 1, "A second send started while busy.");
        var pending = request.SendCommand.ExecutionTask!;
        view.Stop.Command.Execute(null);
        try { await pending.WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (OperationCanceledException) when (pending.IsCanceled) { }
        Require(pending.IsCanceled, "The cancellation token did not reach the send operation.");
        CheckBusy(false);
        view.Save.Command.Execute(null);
        CheckBusy(true);
        request.Receipt.SetResult();
        await request.SendCommand.ExecutionTask!.WaitAsync(TimeSpan.FromSeconds(3));
        CheckBusy(false);
        Require(request.Attempts == 2, "Retry after cancellation failed.");
        Console.WriteLine("PASS  Reactive cross-field validation, nested draft, busy overlay, cancellation and retry.");
    }
}
