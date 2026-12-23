using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed class DefaultDispatchDraft : ObservableObject
{
    private string caption = "Initial dispatch";
    private string status = "Queued";
    private int number = 3;
    private bool detailsExpanded;

    public bool DetailsExpanded
    {
        get => detailsExpanded;
        set => SetProperty(ref detailsExpanded, value);
    }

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
        Exercise(new StockDefaultProbe(), compiled: false);
        VerifyStockRejectsReadOnlySource();
        if (!stockOnly)
            Exercise(new CompiledDefaultProbe(), compiled: true);
    }

    private static void VerifyStockRejectsReadOnlySource()
    {
        var editor = new TextBox();
        using var window = new HeadlessWindow(editor, 160, 32);
        BindingOperations.SetBinding(editor, TextBox.TextProperty, new Binding(nameof(DefaultDispatchDraft.Status)));
        try
        {
            editor.DataContext = new DefaultDispatchDraft();
            HeadlessWindow.Pump();
        }
        catch (InvalidOperationException error) when (error.Message.Contains(nameof(DefaultDispatchDraft.Status), StringComparison.Ordinal))
        {
            return;
        }

        throw new InvalidOperationException("Stock WPF must reject a read-only source when target metadata chooses writeback.");
    }

    private static void Exercise(UserControl view, bool compiled)
    {
        var draft = new DefaultDispatchDraft();
        view.DataContext = draft;
        using var window = new HeadlessWindow(view, 320, 180);
        var editor = AppSmoke.Named<TextBox>(view, "Editor");
        var display = AppSmoke.Named<TextBlock>(view, "Display");
        var preview = AppSmoke.Named<TextBox>(view, "Preview");
        var indicator = AppSmoke.Named<DefaultNumberBox>(view, "Indicator");
        var adjuster = AppSmoke.Named<EditableNumberBox>(view, "Adjuster");
        var statusPreview = AppSmoke.Named<TextBox>(view, "StatusPreview");
        var details = AppSmoke.Named<Expander>(view, "Details");
        var showDetails = AppSmoke.Named<MenuItem>(view, "ShowDetails");

        RequireBinding(editor, TextBox.TextProperty, BindingMode.Default);
        RequireBinding(display, TextBlock.TextProperty, BindingMode.Default);
        RequireBinding(preview, TextBox.TextProperty, BindingMode.OneWay);
        RequireBinding(indicator, DefaultNumberBox.ValueProperty, BindingMode.Default);
        RequireBinding(adjuster, DefaultNumberBox.ValueProperty, BindingMode.Default);
        RequireBinding(statusPreview, TextBox.TextProperty, BindingMode.OneWay);
        RequireBinding(details, Expander.IsExpandedProperty, BindingMode.Default);
        RequireBinding(showDetails, MenuItem.IsCheckedProperty, BindingMode.Default);
        Require(details.Background is SolidColorBrush accent && accent.Color == Colors.OrangeRed &&
            details.TryFindResource("DetailsAccent") is Color laterColor && laterColor == Colors.Blue,
            "A later parent Resources declaration must stay invisible to the earlier StaticResource lookup.");
        Require(editor.Text == draft.Caption && preview.Text == draft.Caption &&
            display.Text == draft.Status && statusPreview.Text == draft.Status &&
            indicator.Value == 3 && adjuster.Value == 3, "All controls must display their initial source values.");

        AppSmoke.SetText(editor, "Dispatch loaded");
        HeadlessWindow.Pump();
        Require(draft.Caption == "Dispatch loaded" && preview.Text == draft.Caption,
            "WPF must pick two-way binding for TextBox.Text.");
        AppSmoke.SetText(editor, "!invalid");
        HeadlessWindow.Pump();
        Require(Validation.GetHasError(editor) && draft.Caption == "Dispatch loaded", "Default-mode source writes must use native validation.");
        AppSmoke.SetText(editor, "Dispatch confirmed");
        HeadlessWindow.Pump();
        Require(!Validation.GetHasError(editor) && draft.Caption == "Dispatch confirmed", "Correcting the editor must clear native validation.");
        draft.SetStatus("Loaded");
        HeadlessWindow.Pump();
        Require(display.Text == "Loaded" && statusPreview.Text == "Loaded",
            "A get-only source must update the default-mode TextBlock and the OneWay TextBox.");

        AppSmoke.SetText(preview, "Do not write");
        AppSmoke.SetText(statusPreview, "Do not write status");
        HeadlessWindow.Pump();
        Require(draft.Caption == "Dispatch confirmed" && draft.Status == "Loaded",
            "The OneWay previews must leave the draft unchanged.");

        indicator.SetCurrentValue(DefaultNumberBox.ValueProperty, 6);
        HeadlessWindow.Pump();
        Require(draft.Number == 3 && adjuster.Value == 3, "The base dependency-property metadata must select one-way.");
        adjuster.SetCurrentValue(DefaultNumberBox.ValueProperty, 8);
        HeadlessWindow.Pump();
        Require(draft.Number == 8 && indicator.Value == 8, "The actual target's override must select two-way.");

        draft.DetailsExpanded = true;
        HeadlessWindow.Pump();
        Require(details.IsExpanded, "The expanded state must follow source notifications.");
        details.SetCurrentValue(Expander.IsExpandedProperty, false);
        HeadlessWindow.Pump();
        Require(!draft.DetailsExpanded && !showDetails.IsChecked, "Collapsing details must clear the model and menu check.");
        showDetails.SetCurrentValue(MenuItem.IsCheckedProperty, true);
        HeadlessWindow.Pump();
        Require(draft.DetailsExpanded && details.IsExpanded, "Checking the menu item must expand details through the model.");

        var replacement = new DefaultDispatchDraft { Number = 10 };
        replacement.SetStatus("Replacement");
        view.DataContext = replacement;
        HeadlessWindow.Pump();
        Require(display.Text == "Replacement" && statusPreview.Text == "Replacement" && editor.Text == replacement.Caption &&
            indicator.Value == 10 && adjuster.Value == 10, "Both metadata paths must follow a new DataContext.");
        Require(!showDetails.IsChecked && draft.DetailsExpanded, "The menu must follow the replacement draft.");
        adjuster.SetCurrentValue(DefaultNumberBox.ValueProperty, 11);
        HeadlessWindow.Pump();
        Require(replacement.Number == 11 && draft.Number == 8, "The overridden default must write only to the replacement draft.");

        Console.WriteLine($"{(compiled ? "Typed XAML" : "stock WPF")}: metadata-selected direction, inherited override, OneWay previews, validation and replacement passed.");

        void RequireBinding(DependencyObject target, DependencyProperty property, BindingMode mode)
        {
            var expression = BindingOperations.GetBindingExpression(target, property);
#if CHECKOUT_DIRECT
            if (compiled && (target == display || target == preview || target == statusPreview ||
                (target == details && AppSmoke.DirectEditors)))
            {
                Require(expression is null, "Direct assignments should not install a WPF Binding.");
                return;
            }
#endif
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