using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using static EquipmentCheckout.Verification.AppSmoke;

namespace EquipmentCheckout.Verification;

public partial class Validation32Probe : UserControl
{
    public Validation32Probe() => InitializeComponent();

    // Observe error text and validity on one target, with no editor reading the same model.
    private static void MeasureMessages(DataTemplate template)
    {
        var label = (TextBlock)template.LoadContent();
        var draft = new Validation32Draft();
        label.DataContext = draft;
        using var host = new HeadlessWindow(label, 240, 48);
        Require(label.Text == "Required" && !label.IsEnabled, "Initial validation projections are missing.");
        Task.Run(() => draft.Report("Retired")).GetAwaiter().GetResult();
        label.DataContext = new Validation32Draft { Borrower = "Ada" };
        HeadlessWindow.Pump();
        Require(label.Text == "" && label.IsEnabled, "Retired errors reached the new draft.");
        label.DataContext = draft;
        HeadlessWindow.Pump();

        string[] invalid = ["Unavailable"];
        const int changes = 500;
        for (int pass = 0; pass <= 5; pass++)
        {
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < changes; i++)
            {
                bool valid = (i & 1) == 0;
                draft.Report(valid ? Array.Empty<string>() : invalid);
                HeadlessWindow.Pump();
                Require(label.Text == (valid ? "" : "Unavailable") && label.IsEnabled == valid,
                    "Validation message and validity diverged.");
            }
            var elapsed = Stopwatch.GetElapsedTime(start);
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            if (pass > 0)
                Console.WriteLine(FormattableString.Invariant($"messages pass={pass} changes={changes} ms={elapsed.TotalMilliseconds:F2} bytes={bytes}"));
        }
    }

    internal static void Measure()
    {
        var view = new Validation32Probe();
        MeasureMessages((DataTemplate)view.Resources["Status"]);
        var stock = new Validation32Draft();
        var typed = new Validation32Draft();
        view.Stock.DataContext = stock;
        view.Typed.DataContext = typed;
        var stockOptOut = new Validation32Draft();
        var typedOptOut = new Validation32Draft();
        view.StockOptOut.DataContext = stockOptOut;
        view.DataContext = typedOptOut;
        using var host = new HeadlessWindow(view, 360, 120);
        Require(view.IsLoaded, "Validation probe did not load.");
        Verify(view.Stock, stock, model => view.Stock.DataContext = model, "Borrower");
        Verify(view.Typed, typed, model => view.Typed.DataContext = model, "(0)");
        Require(view.StockOptOut.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.ValidatesOnNotifyDataErrors == false,
            "Stock comparison must disable notify-data validation.");
#if CHECKOUT_DIRECT_TWOWAY
        Require(!BindingOperations.IsDataBound(view.TypedOptOut, TextBox.TextProperty), "Expected a direct opt-out editor.");
        const string optOut = "direct-opt-out";
#else
        Require(view.TypedOptOut.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.ValidatesOnNotifyDataErrors == false,
            "Compiled comparison must disable notify-data validation.");
        const string optOut = "typed-wpf-opt-out";
#endif
        Require(!Validation.GetHasError(view.TypedOptOut) && !Validation.GetHasError(view.StockOptOut)
            && typedOptOut.ErrorListeners == 0 && stockOptOut.ErrorListeners == 0, "Opt-out editor displays validation.");

        foreach (bool invalid in new[] { false, true })
        {
            // One warmup can leave WPF's tiered JIT promotion in the middle of the
            // valid edit comparison. Warm all four routes first, then give each
            // editor three measured turns in each position.
            int warmupPasses = invalid ? 1 : 6;
            for (int pass = 1 - warmupPasses; pass <= 6; pass++)
            {
                if (pass % 2 == 0) Run(view.Stock, stock, "stock");
                Run(view.Typed, typed, "typed-wpf");
                if (pass % 2 != 0) Run(view.Stock, stock, "stock");
                if (pass % 2 == 0) Run(view.StockOptOut, stockOptOut, "stock-opt-out");
                Run(view.TypedOptOut, typedOptOut, optOut);
                if (pass % 2 != 0) Run(view.StockOptOut, stockOptOut, "stock-opt-out");

                void Run(TextBox editor, Validation32Draft model, string route)
                {
                    const int edits = 2000;
                    editor.SetCurrentValue(TextBox.TextProperty, "start");
                    HeadlessWindow.Pump();
                    int writes = model.Writes;
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    for (int i = 0; i < edits; i++)
                    {
                        editor.SelectAll();
                        editor.SelectedText = (i & 1) == 0 ? (invalid ? "" : "Ada") : "Lin";
                    }
                    var elapsed = Stopwatch.GetElapsedTime(start);
                    long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                    Require(model.Writes - writes == edits && model.Borrower == "Lin" && !Validation.GetHasError(editor),
                        "Validation run lost writes or failed to clear errors.");
                    if (pass > 0)
                        Console.WriteLine(FormattableString.Invariant($"validation route={route} alternating_error={invalid} pass={pass} edits={edits} ms={elapsed.TotalMilliseconds:F2} bytes={bytes}"));
                }
            }
        }
    }

    private static void Verify(TextBox editor, Validation32Draft model, Action<Validation32Draft?> swap, string path)
    {
        var binding = editor.GetBindingExpression(TextBox.TextProperty);
        Require(binding?.ParentBinding.Path.Path == path && binding.ParentBinding.ValidatesOnNotifyDataErrors,
            "Expected a validation-aware WPF Text binding with path " + path);
        Check("", "Required", "Too short");
        editor.SetCurrentValue(TextBox.TextProperty, " Ada ");
        Check("Ada");
        editor.SetCurrentValue(TextBox.TextProperty, "reject");
        Require(model.Borrower == "Ada", "Rejected value reached the model.");
        Check("reject", "Unavailable");
        editor.SetCurrentValue(TextBox.TextProperty, "Lin");
        Check("Lin");
        Task.Run(() => model.Report("Reserved")).GetAwaiter().GetResult();
        Check("Lin", "Reserved");
        Task.Run(() => model.Report()).GetAwaiter().GetResult();
        Check("Lin");
        // Drain WPF validation before replacing the source. A queued worker event can outlive the swap in stock WPF.
        Task.Run(() => model.Report("Retired")).GetAwaiter().GetResult();
        Check("Lin", "Retired");
        var replacement = new Validation32Draft { Borrower = "Bea" };
        swap(replacement);
        Check("Bea");
        Task.Run(() => model.Report("Old")).GetAwaiter().GetResult();
        Check("Bea");
        Require(model.ErrorListeners == 0, "Retired model still has a validation listener.");
        replacement.Report("Busy");
        Check("Bea", "Busy");
        swap(null);
        Check("");
        model.Report();
        swap(model);
        Check("Lin");
        Require(model.ErrorListeners == 1 && replacement.ErrorListeners == 0, "Incorrect validation listener count.");

        void Check(string text, params string[] errors)
        {
            HeadlessWindow.Pump();
            var actual = Validation.GetErrors(editor);
            Require(editor.Text == text && Validation.GetHasError(editor) == (errors.Length > 0)
                && actual.All(error => error.RuleInError is NotifyDataErrorValidationRule && error.BindingInError == binding)
                && actual.Select(error => error.ErrorContent).Order().SequenceEqual(errors.Order()),
                $"Expected {editor.Name} '{text}' with [{string.Join(", ", errors)}], got '{editor.Text}' with [{string.Join(", ", actual.Select(e => e.ErrorContent))}].");
        }
    }
}

public sealed class Validation32Draft : INotifyPropertyChanged, INotifyDataErrorInfo
{
    private static readonly PropertyChangedEventArgs Changed = new(nameof(Borrower));
    private static readonly DataErrorsChangedEventArgs Errors = new(nameof(Borrower));
    private static readonly string[] Required = ["Required", "Too short"];
    private string[] errors = Required;
    private string borrower = "";
    private event EventHandler<DataErrorsChangedEventArgs>? changed;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged
    {
        add => changed += value;
        remove => changed -= value;
    }

    internal int ErrorListeners => changed?.GetInvocationList().Length ?? 0;
    internal int Writes { get; private set; }
    public bool HasErrors => errors.Length != 0;
    public IEnumerable GetErrors(string? propertyName) => propertyName == nameof(Borrower) ? errors : Array.Empty<string>();

    public string Borrower
    {
        get => borrower;
        set
        {
            Writes++;
            if (value == "reject")
            {
                Report("Unavailable");
                throw new ArgumentException("Unavailable");
            }
            borrower = value.Trim();
            Report(borrower.Length == 0 ? Required : Array.Empty<string>());
            PropertyChanged?.Invoke(this, Changed);
        }
    }

    internal void Report(params string[] next)
    {
        if (ReferenceEquals(errors, next)) return;
        errors = next;
        changed?.Invoke(this, Errors);
    }
}
