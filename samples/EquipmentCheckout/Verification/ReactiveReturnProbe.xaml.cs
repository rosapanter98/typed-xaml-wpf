using System.ComponentModel.DataAnnotations;
using System.Windows.Controls;
using TypedXaml.Wpf;
using static EquipmentCheckout.Verification.AppSmoke;

namespace EquipmentCheckout.Verification;

public sealed partial class ReceiptLine
{
    [State] private bool selected;
}

public sealed partial class ReturnRequest
{
    [State] private CheckoutDraft draft = new();
    [State, Required, EmailAddress] private string? email;
    [State, Required, Compare(nameof(Email))] public partial string? Confirmation { get; set; }

    public string Summary => $"Return for {Draft.Borrower}";
    [State(Batch = true)] private System.Collections.ObjectModel.ObservableCollection<ReceiptLine> lines = new();
    [DependsOn("Lines[].Selected")] public int SelectedCount => Lines.Count(line => line.Selected);
    public bool CanSend => !HasErrors && Draft.Borrower.Length > 0 && SelectedCount > 0;
    [DependsOn(nameof(Email))] public string Destination => FormatRecipient();
    private string FormatRecipient() => Email?.Trim() ?? "";

    internal (string? Previous, string? Current) LastChange { get; private set; }
    partial void OnEmailChanged(string? oldValue, string? newValue) => LastChange = (oldValue, newValue);

    internal TaskCompletionSource Receipt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal int Attempts { get; private set; }
    internal CancellationToken AttemptToken { get; private set; }

    internal IProgress<double> Report { get; private set; } = null!;
    [Command(CanExecute = nameof(CanSend), Cancelable = true, Progress = true)]
    private async Task SendAsync(IProgress<double> progress, CancellationToken token)
    {
        Attempts++;
        AttemptToken = token;
        Report = progress;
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
        request.Lines.Add(new ReceiptLine { Selected = true });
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

        int refreshes = 0;
        request.SendCommand.CanExecuteChanged += (_, _) => refreshes++;
        using (request.DeferLinesNotifications())
        {
            request.Lines.Clear();
            for (int i = 0; i < 1_024; i++) request.Lines.Add(new ReceiptLine());
            Require(refreshes == 0 && request.SelectedCount == 0, "Read current rows while holding dependent notifications.");
        }
        HeadlessWindow.Pump();
        Require(refreshes == 1 && !view.Save.IsEnabled, "A whole receipt replacement must invalidate the guard once.");
        using (request.DeferLinesNotifications())
            foreach (var line in request.Lines) line.Selected = true;
        HeadlessWindow.Pump();
        Require(refreshes == 2 && view.Save.IsEnabled && view.Heading.Tag is 1024,
            "Item changes should refresh the bound selection count and command once per batch.");

        void CheckBusy(bool busy)
        {
            CheckoutLoanFeedbackSmoke.CheckOverlay<ProgressBar>(view.Save, busy);
            Require(view.Status.IsEnabled == busy && view.Stop.IsEnabled == busy && view.Save.IsEnabled != busy,
                "The command, typed status, cancellation and overlay must agree.");
        }

        CheckBusy(false);
        int availability = 0;
        request.SendCancelCommand.CanExecuteChanged += (_, _) => availability++;
        const int retries = 5;
        for (int attempt = 1; attempt <= retries; attempt++)
        {
            view.Save.Command.Execute(null);
            view.Save.Command.Execute(null);
            CheckBusy(true);
            Require(request.Attempts == attempt, "A second send started while busy.");
            var pending = request.SendCommand.ExecutionTask!;
            Require(view.Progress.Value == 0, "A new attempt must start at zero.");
            var reporter = request.Report;
            reporter.Report(25);
            HeadlessWindow.Pump();
            Require(view.Progress.Value == 25, "The progress bar must follow the active operation.");
            var token = request.AttemptToken;
            view.Stop.Command.Execute(null);
            view.Stop.Command.Execute(null);
            try { await pending.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (OperationCanceledException error) when (pending.IsCanceled)
            {
                Require(error.CancellationToken == token, "ExecutionTask lost the receipt cancellation token.");
            }
            Require(pending.IsCanceled && token.IsCancellationRequested, "The send did not observe cancellation.");
            CheckBusy(false);
            reporter.Report(95);
            HeadlessWindow.Pump();
            Require(view.Progress.Value == 25, "Retired progress must not change a cancelled receipt.");
            Require(availability == attempt * 2, "Cancel availability should change once per transition.");
        }
        view.Save.Command.Execute(null);
        CheckBusy(true);
        int uiThread = Environment.CurrentManagedThreadId;
        int progressThread = 0;
        request.SendCommand.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == "Progress") progressThread = Environment.CurrentManagedThreadId;
        };
        var active = request.Report;
        await Task.Run(() => { for (int i = 1; i <= 100; i++) active.Report(i); });
        HeadlessWindow.Pump();
        Require(progressThread == uiThread && view.Progress.Value == 100, "Background progress must arrive on the UI thread.");
        request.Receipt.SetResult();
        await request.SendCommand.ExecutionTask!.WaitAsync(TimeSpan.FromSeconds(3));
        CheckBusy(false);
        Require(request.Attempts == retries + 1 && !request.AttemptToken.IsCancellationRequested &&
            availability == (retries + 1) * 2, "Retry after cancellation failed.");
        Console.WriteLine("PASS  Reactive cross-field validation, nested draft, busy overlay, cancellation and retry.");
    }
}
