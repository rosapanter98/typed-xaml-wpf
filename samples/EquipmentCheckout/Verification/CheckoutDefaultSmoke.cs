using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed class DefaultDispatchDraft : ObservableObject
{
    private string caption = "Initial dispatch";
    private string status = "Queued";
    private int number = 3;

    public string Caption
    {
        get => caption;
        set
        {
            if (value == "!invalid")
                throw new ArgumentException("Invalid dispatch caption.");
            SetProperty(ref caption, value);
        }
    }

    public string Status => status;
    public void SetStatus(string value) => SetProperty(ref status, value, nameof(Status));

    public int Number
    {
        get => number;
        set => SetProperty(ref number, value);
    }
}

public class DefaultNumberBox : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(int), typeof(DefaultNumberBox), new FrameworkPropertyMetadata(0));

    public int Value
    {
        get => (int)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }
}

public sealed class EditableNumberBox : DefaultNumberBox
{
    static EditableNumberBox()
    {
        ValueProperty.OverrideMetadata(typeof(EditableNumberBox), new FrameworkPropertyMetadata(
            0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, null, null, false, UpdateSourceTrigger.PropertyChanged));
    }
}

public partial class StockDefaultProbe : UserControl
{
    public StockDefaultProbe() => InitializeComponent();
}

public partial class CompiledDefaultProbe : UserControl
{
    public CompiledDefaultProbe() => InitializeComponent();
}

internal static class CheckoutDefaultSmoke
{
    internal static void Run(bool stockOnly = false)
    {
        var stock = Exercise(new StockDefaultProbe(), compiled: false);
        if (!stockOnly)
            Require(stock == Exercise(new CompiledDefaultProbe(), compiled: true),
                "Stock and compiled defaults must produce the same read-only-editor failure.");
    }

    private static string Exercise(UserControl view, bool compiled)
    {
        var draft = new DefaultDispatchDraft();
        view.DataContext = draft;
        using var window = new HeadlessWindow(view, 320, 180);
        var editor = AppSmoke.Named<TextBox>(view, "Editor");
        var display = AppSmoke.Named<TextBlock>(view, "Display");
        var omitted = AppSmoke.Named<TextBox>(view, "Omitted");
        var indicator = AppSmoke.Named<DefaultNumberBox>(view, "Indicator");
        var adjuster = AppSmoke.Named<EditableNumberBox>(view, "Adjuster");
        var invalid = AppSmoke.Named<TextBox>(view, "RejectedEditor");

        RequireBinding(editor, TextBox.TextProperty, BindingMode.Default);
        RequireBinding(display, TextBlock.TextProperty, BindingMode.Default);
        RequireBinding(omitted, TextBox.TextProperty, BindingMode.OneWay);
        RequireBinding(indicator, DefaultNumberBox.ValueProperty, BindingMode.Default);
        RequireBinding(adjuster, DefaultNumberBox.ValueProperty, BindingMode.Default);
        Require(editor.Text == draft.Caption && omitted.Text == draft.Caption && display.Text == draft.Status &&
            indicator.Value == 3 && adjuster.Value == 3, "All default-mode controls must display their initial source values.");

        AppSmoke.SetText(editor, "Dispatch loaded");
        HeadlessWindow.Pump();
        Require(draft.Caption == "Dispatch loaded" && omitted.Text == draft.Caption,
            "WPF must pick two-way binding for TextBox.Text.");
        AppSmoke.SetText(editor, "!invalid");
        HeadlessWindow.Pump();
        Require(Validation.GetHasError(editor) && draft.Caption == "Dispatch loaded", "Default-mode source writes must use native validation.");
        AppSmoke.SetText(editor, "Dispatch confirmed");
        HeadlessWindow.Pump();
        Require(!Validation.GetHasError(editor) && draft.Caption == "Dispatch confirmed", "Correcting the editor must clear native validation.");
        draft.SetStatus("Loaded");
        HeadlessWindow.Pump();
        Require(display.Text == "Loaded", "A readable-only source must flow to a default-mode TextBlock.");

        AppSmoke.SetText(omitted, "Do not write");
        HeadlessWindow.Pump();
        Require(draft.Caption == "Dispatch confirmed", "The historical omitted compiled Mode must still select OneWay.");

        indicator.SetCurrentValue(DefaultNumberBox.ValueProperty, 6);
        HeadlessWindow.Pump();
        Require(draft.Number == 3 && adjuster.Value == 3, "The base dependency-property metadata must select one-way.");
        adjuster.SetCurrentValue(DefaultNumberBox.ValueProperty, 8);
        HeadlessWindow.Pump();
        Require(draft.Number == 8 && indicator.Value == 8, "The actual target's override must select two-way.");

        var replacement = new DefaultDispatchDraft { Number = 10 };
        replacement.SetStatus("Replacement");
        view.DataContext = replacement;
        HeadlessWindow.Pump();
        Require(display.Text == "Replacement" && editor.Text == replacement.Caption &&
            indicator.Value == 10 && adjuster.Value == 10, "Both metadata paths must follow a new DataContext.");
        adjuster.SetCurrentValue(DefaultNumberBox.ValueProperty, 11);
        HeadlessWindow.Pump();
        Require(replacement.Number == 11 && draft.Number == 8, "The overridden default must write only to the replacement draft.");

        string? failure = null;
        try
        {
            invalid.DataContext = replacement;
            HeadlessWindow.Pump();
        }
        catch (InvalidOperationException error) when (error.Message.Contains(nameof(DefaultDispatchDraft.Status), StringComparison.Ordinal))
        {
            failure = error.GetType().Name;
        }
        Require(failure is not null, "WPF must reject a read-only source when target metadata chooses writeback.");
        Console.WriteLine($"{(compiled ? "WXSG" : "stock WPF")}: metadata-selected direction, inherited override, read-only guard, validation and replacement passed.");
        return failure!;

        void RequireBinding(DependencyObject target, DependencyProperty property, BindingMode mode)
        {
            var expression = BindingOperations.GetBindingExpression(target, property);
            Require(expression is { Status: BindingStatus.Active } && expression.ParentBinding.Mode == mode &&
                expression.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "An active binding must preserve its authored mode and expected path representation.");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}