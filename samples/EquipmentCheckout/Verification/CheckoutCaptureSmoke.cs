using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed class CaptureDraft : ObservableObject
{
    private CaptureLine notes = new();

    public CaptureLine Notes
    {
        get => notes;
        set => SetProperty(ref notes, value);
    }
}

public sealed class CaptureLine : ObservableObject
{
    private string remark = "source remark";
    private string scanner = "source scanner";
    private string dockCode = "source dock";

    public string DockCode
    {
        set
        {
            if (value == "!invalid")
                throw new ArgumentException("Invalid dock code.");
            SetProperty(ref dockCode, value);
        }
    }

    internal string CapturedDockCode => dockCode;

    public string Remark
    {
        get => remark;
        set
        {
            if (value == "!invalid")
                throw new ArgumentException("Invalid dispatch note.");
            SetProperty(ref remark, value);
        }
    }

    public string Scanner
    {
        get => scanner;
        set => SetProperty(ref scanner, value);
    }
}

public sealed class ReceiptCaptureDraft
{
    public string Number { get; set; } = "source receipt";
    public ReceiptCaptureRecord Record { get; set; } = new();
}

public sealed class ReceiptCaptureRecord
{
    private string ticket = "source ticket";

    public string Ticket
    {
        set
        {
            if (value == "!invalid")
                throw new ArgumentException("Invalid weight ticket.");
            ticket = value;
        }
    }

    internal string CapturedTicket => ticket;
}

public partial class StockCaptureProbe : UserControl
{
    public StockCaptureProbe() => InitializeComponent();
}

public partial class CompiledCaptureProbe : UserControl
{
    public CompiledCaptureProbe() => InitializeComponent();
}

internal static class CheckoutCaptureSmoke
{
    internal static void Run(bool stockOnly = false)
    {
        var stock = Exercise(new StockCaptureProbe(), compiled: false);
        if (!stockOnly)
            Require(stock == Exercise(new CompiledCaptureProbe(), compiled: true),
                "Compiled source-only capture must follow stock WPF when replacing the nested source or the complete draft.");
    }

    private static RebindResult Exercise(UserControl view, bool compiled)
    {
        var draft = new CaptureDraft();
        view.DataContext = draft;
        using var window = new HeadlessWindow(view, 320, 120);
        var note = AppSmoke.Named<TextBox>(view, "DispatchNote");
        var scanner = AppSmoke.Named<TextBox>(view, "Scanner");
        var dockCode = AppSmoke.Named<TextBox>(view, "DockCode");
        var original = draft.Notes;
        Require(typeof(CaptureLine).GetProperty(nameof(CaptureLine.DockCode)) is { CanRead: false, CanWrite: true },
            "The authored source property must expose its setter only.");
        var dockBinding = RequireBinding(dockCode, original, UpdateSourceTrigger.Explicit);
        var beforeDockEdit = original.CapturedDockCode;
        AppSmoke.SetText(dockCode, "Dock-07");
        HeadlessWindow.Pump();
        Require(original.CapturedDockCode == beforeDockEdit, "The setter-only property must keep an explicit edit pending.");
        dockBinding.UpdateSource();
        HeadlessWindow.Pump();
        Require(original.CapturedDockCode == "Dock-07" && !Validation.GetHasError(dockCode),
            "The binding must write the dock code through its setter.");
        original.DockCode = "Dispatch changed";
        HeadlessWindow.Pump();
        Require(dockCode.Text == "Dock-07", "A source-only notification must preserve the editor text.");
        AppSmoke.SetText(dockCode, "!invalid");
        dockBinding.UpdateSource();
        HeadlessWindow.Pump();
        Require(Validation.GetHasError(dockCode) && original.CapturedDockCode == "Dispatch changed",
            "A write rejected by the setter must leave the source and report validation.");
        AppSmoke.SetText(dockCode, "Dock-09");
        dockBinding.UpdateSource();
        HeadlessWindow.Pump();
        Require(!Validation.GetHasError(dockCode) && original.CapturedDockCode == "Dock-09",
            "Correcting the setter-only edit must replace the source value and clear validation.");
        var activeNote = RequireBinding(note, original, UpdateSourceTrigger.Explicit);
        RequireBinding(scanner, original, UpdateSourceTrigger.PropertyChanged);

        var initial = original.Remark;
        AppSmoke.SetText(note, "Ready for pickup");
        HeadlessWindow.Pump();
        Require(original.Remark == initial, "Explicit editing must leave the note pending.");
        activeNote.UpdateSource();
        AppSmoke.SetText(scanner, "SCN-41");
        HeadlessWindow.Pump();
        Require(original.Remark == "Ready for pickup" && original.Scanner == "SCN-41",
            "Explicit commit and immediate capture must write to the current line.");

        original.Remark = "server remark";
        original.Scanner = "server scanner";
        HeadlessWindow.Pump();
        Require(note.Text == "Ready for pickup" && scanner.Text == "SCN-41",
            "Source notifications must leave both editor values in place.");

        AppSmoke.SetText(note, "!invalid");
        activeNote.UpdateSource();
        HeadlessWindow.Pump();
        Require(Validation.GetHasError(note) && original.Remark == "server remark",
            "WPF must surface a rejected write without changing the source.");
        AppSmoke.SetText(note, "Corrected remark");
        activeNote.UpdateSource();
        HeadlessWindow.Pump();
        Require(!Validation.GetHasError(note) && original.Remark == "Corrected remark",
            "The next valid explicit write must clear the validation error.");

        var newLine = new CaptureLine();
        draft.Notes = newLine;
        HeadlessWindow.Pump();
        var nestedArrival = (newLine.Remark, newLine.Scanner);
        var priorScanner = original.Scanner;
        AppSmoke.SetText(scanner, "SCN-42");
        HeadlessWindow.Pump();
        var scannerSource = scanner.GetBindingExpression(TextBox.TextProperty)?.ResolvedSource;
        var writesToReplacement = ReferenceEquals(scannerSource, newLine);
        Require(writesToReplacement
            ? newLine.Scanner == "SCN-42" && original.Scanner == priorScanner
            : ReferenceEquals(scannerSource, original) && original.Scanner == "SCN-42" && newLine.Scanner == nestedArrival.Scanner,
            "The scanner must write only to WPF's resolved receiver after an intermediate change.");
        Console.WriteLine("Intermediate Notes replacement: scanner resolved " +
            (writesToReplacement ? "replacement line" : "original line"));

        var newDraft = new CaptureDraft();
        view.DataContext = newDraft;
        HeadlessWindow.Pump();
        var rootArrival = (newDraft.Notes.Remark, newDraft.Notes.Scanner);
        var newNote = RequireBinding(note, newDraft.Notes, UpdateSourceTrigger.Explicit);
        RequireBinding(scanner, newDraft.Notes, UpdateSourceTrigger.PropertyChanged);
        AppSmoke.SetText(note, "New draft remark");
        newNote.UpdateSource();
        HeadlessWindow.Pump();
        Require(newDraft.Notes.Remark == "New draft remark" && newLine.Remark == nestedArrival.Remark &&
            original.Remark == "Corrected remark", "Replacing the draft must redirect writes to its new note.");
        var replacementDockBinding = RequireBinding(dockCode, newDraft.Notes, UpdateSourceTrigger.Explicit);
        AppSmoke.SetText(dockCode, "Dock-12");
        replacementDockBinding.UpdateSource();
        HeadlessWindow.Pump();
        Require(newDraft.Notes.CapturedDockCode == "Dock-12" && original.CapturedDockCode == "Dock-09",
            "The setter-only binding must write only to the new draft after context replacement.");
        Console.WriteLine((compiled ? "WXSG" : "stock WPF") + ": setter-only explicit writes, validation, and new draft capture passed.");
        ExerciseReceipt(view, compiled);
        var result = new RebindResult(initial, nestedArrival, rootArrival, writesToReplacement);
        Console.WriteLine($"{(compiled ? "WXSG" : "stock WPF")}: explicit/instant writes, source-only direction, rejected write recovery, and source replacement passed. {result}");
        return result;

        BindingExpression RequireBinding(TextBox target, CaptureLine expected, UpdateSourceTrigger trigger)
        {
            var expression = target.GetBindingExpression(TextBox.TextProperty);
            Require(expression is { Status: BindingStatus.Active } &&
                ReferenceEquals(expression.ResolvedSource, expected) &&
                expression.ParentBinding.Mode == BindingMode.OneWayToSource &&
                expression.ParentBinding.UpdateSourceTrigger == trigger &&
                expression.ParentBinding.Path.PathParameters.Count == (compiled ? 2 : 0),
                "The OneWayToSource binding must be active on the intended receiver and path.");
            return expression!;
        }
    }

    private static void ExerciseReceipt(UserControl view, bool compiled)
    {
        var scope = AppSmoke.Named<StackPanel>(view, "ReceiptDraft");
        var number = AppSmoke.Named<TextBox>(view, "ReceiptNumber");
        var ticket = AppSmoke.Named<TextBox>(view, "ReceiptTicket");
        Require(!typeof(System.ComponentModel.INotifyPropertyChanged).IsAssignableFrom(typeof(ReceiptCaptureDraft)) &&
            !typeof(System.ComponentModel.INotifyPropertyChanged).IsAssignableFrom(typeof(ReceiptCaptureRecord)),
            "Both receipt sources must be plain CLR classes.");
        var draft = new ReceiptCaptureDraft();
        scope.DataContext = draft;
        HeadlessWindow.Pump();
        var oldRecord = draft.Record;
        var binding = CheckBinding(ticket, oldRecord, steps: 2);
        CheckBinding(number, draft, steps: 1);
        var initialTicket = oldRecord.CapturedTicket;
        AppSmoke.SetText(number, "R-42");
        AppSmoke.SetText(ticket, "T-42");
        HeadlessWindow.Pump();
        Require(draft.Number == "R-42" && oldRecord.CapturedTicket == initialTicket,
            "The plain receipt number must transfer immediately while the ticket stays pending.");
        binding.UpdateSource();
        HeadlessWindow.Pump();
        Require(oldRecord.CapturedTicket == "T-42", "Explicit transfer must write the setter-only ticket.");
        AppSmoke.SetText(ticket, "!invalid");
        binding.UpdateSource();
        HeadlessWindow.Pump();
        Require(Validation.GetHasError(ticket) && oldRecord.CapturedTicket == "T-42",
            "A rejected plain-object write must leave the value and surface validation.");

        var replacementRecord = new ReceiptCaptureRecord();
        draft.Record = replacementRecord;
        HeadlessWindow.Pump();
        AppSmoke.SetText(ticket, "T-43");
        binding.UpdateSource();
        HeadlessWindow.Pump();
        CheckBinding(ticket, oldRecord, steps: 2);
        Require(oldRecord.CapturedTicket == "T-43" && replacementRecord.CapturedTicket == "source ticket" &&
            !Validation.GetHasError(ticket),
            "Nested replacement must retain WPF's original source-only receiver until rebinding.");

        var replacement = new ReceiptCaptureDraft();
        scope.DataContext = replacement;
        HeadlessWindow.Pump();
        CheckBinding(number, replacement, steps: 1);
        var replacementBinding = CheckBinding(ticket, replacement.Record, steps: 2);
        AppSmoke.SetText(number, "R-55");
        AppSmoke.SetText(ticket, "T-55");
        replacementBinding.UpdateSource();
        HeadlessWindow.Pump();
        Require(replacement.Number == "R-55" && replacement.Record.CapturedTicket == "T-55" &&
            draft.Number == "R-42" && oldRecord.CapturedTicket == "T-43",
            "Replacing the receipt data context must redirect both fields without mutating the former receipt.");
        Console.WriteLine((compiled ? "WXSG" : "stock WPF") +
            ": plain receipt direct and setter-only nested writes, validation, and source replacement passed.");

        BindingExpression CheckBinding(TextBox target, object receiver, int steps)
        {
            var expression = target.GetBindingExpression(TextBox.TextProperty);
            Require(expression is { Status: BindingStatus.Active } &&
                ReferenceEquals(expression.ResolvedSource, receiver) &&
                expression.ParentBinding.Mode == BindingMode.OneWayToSource &&
                expression.ParentBinding.Path.PathParameters.Count == (compiled ? steps : 0),
                "The receipt editor must use the expected receiver and native binding direction.");
            return expression!;
        }
    }

    private readonly record struct RebindResult(string InitialRemark,
        (string Remark, string Scanner) Nested, (string Remark, string Scanner) Root, bool WritesToReplacement);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}