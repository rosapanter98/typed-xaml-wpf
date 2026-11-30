using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;

[assembly: System.Windows.Markup.XmlnsDefinition("urn:checkout:conversion", "EquipmentCheckout.Verification")]

namespace EquipmentCheckout.Verification;

public sealed partial class DistanceDraft : ObservableObject
{
    [ObservableProperty]
    public partial decimal Metres { get; set; }
}

public sealed class DistanceUnit
{
    public string Suffix { get; set; } = string.Empty;
}

public sealed class DistanceConverter : IValueConverter
{
    public decimal Factor { get; set; } = 1;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is decimal metres
            ? (metres * Factor).ToString("0.##", culture) + Suffix(parameter)
            : DependencyProperty.UnsetValue;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var suffix = Suffix(parameter);
        return value is string text && text.EndsWith(suffix, StringComparison.Ordinal) &&
            decimal.TryParse(text.AsSpan(0, text.Length - suffix.Length), NumberStyles.Number, culture, out var quantity)
            ? quantity / Factor : DependencyProperty.UnsetValue;
    }

    private static string Suffix(object parameter) => parameter is DistanceUnit unit ? unit.Suffix : (string)parameter;
}

public static class BuiltInDistanceConverters
{
    public static object Centimetres { get; } = new DistanceConverter { Factor = 100 };
    public const string CentimetreSuffix = " cm";
}

public partial class StockDistanceProbe : UserControl
{
    public StockDistanceProbe() => InitializeComponent();
}

public partial class CompiledDistanceProbe : UserControl
{
    public CompiledDistanceProbe() => InitializeComponent();
}

internal static class CheckoutDistanceSmoke
{
    internal static void Run()
    {
        Exercise(new StockDistanceProbe(), "stock", compiled: false);
        Exercise(new CompiledDistanceProbe(), "compiled", compiled: true);
    }

    private static void Exercise(UserControl view, string variant, bool compiled)
    {
        var draft = new DistanceDraft { Metres = 1.25m };
        view.DataContext = draft;
        using var window = new HeadlessWindow(view, 240, 160);
        var cm = AppSmoke.Named<TextBox>(view, "Centimetres");
        var mm = AppSmoke.Named<TextBox>(view, "Millimetres");
        var scope = AppSmoke.Named<StackPanel>(view, "UnitScope");
        var card = AppSmoke.Named<ContentPresenter>(view, "DistanceCard");
        var independent = new ContentPresenter
        {
            Content = new DistanceDraft { Metres = 3m },
            ContentTemplate = card.ContentTemplate
        };
        scope.Children.Add(independent);
        HeadlessWindow.Pump();
        var template = card.ContentTemplate;
        var badge = AppSmoke.Named<TextBlock>(view, "StyledDistance");
        var derivedBadge = AppSmoke.Named<TextBlock>(view, "DerivedStyledDistance");
        var independentDraft = new DistanceDraft { Metres = 3m };
        derivedBadge.DataContext = independentDraft;
        HeadlessWindow.Pump();
        var badgeStyle = badge.Style;
        CheckBinding(badge.GetBindingExpression(TextBlock.TextProperty),
            (DistanceConverter)badgeStyle.Resources["Distance"], badgeStyle.Resources["DistanceParameter"]);
        CheckBinding(derivedBadge.GetBindingExpression(TextBlock.TextProperty),
            (DistanceConverter)badgeStyle.Resources["Distance"], badgeStyle.Resources["DistanceParameter"]);
        Require(ReferenceEquals(derivedBadge.Style.BasedOn, badgeStyle) && badge.Text == "12.5 dm" && derivedBadge.Text == "30 dm",
            "The direct and derived styles must use the base style's converter and each control's model.");
        var dm = TemplateEditor(card);
        var otherDm = TemplateEditor(independent);
        CheckBinding(dm.GetBindingExpression(TextBox.TextProperty), (DistanceConverter)template.Resources["Distance"], template.Resources["DistanceParameter"]);
        CheckBinding(otherDm.GetBindingExpression(TextBox.TextProperty), (DistanceConverter)template.Resources["Distance"], template.Resources["DistanceParameter"]);
        CheckBinding(cm.GetBindingExpression(TextBox.TextProperty), (DistanceConverter)view.Resources["Distance"], " cm");
        CheckBinding(mm.GetBindingExpression(TextBox.TextProperty), (DistanceConverter)scope.Resources["Distance"], scope.Resources["MillimetreParameter"]);
        Require(cm.Text == "125 cm" && mm.Text == "1250 mm" && dm.Text == "12.5 dm" && otherDm.Text == "30 dm",
            "The inner view and deferred template must use their own resource definitions.");

        AppSmoke.SetText(cm, "245 cm");
        Require(draft.Metres == 2.45m && mm.Text == "2450 mm", "Centimetre input must update the model and the other unit.");
        AppSmoke.SetText(mm, "2450 cm");
        Require(draft.Metres == 2.45m && Validation.GetHasError(mm), "An invalid suffix must block the write.");
        AppSmoke.SetText(mm, "750 mm");
        Require(draft.Metres == 0.75m && cm.Text == "75 cm" && !Validation.GetHasError(mm),
            "Corrected millimetre input must update both editors.");

        var replacement = new DistanceDraft { Metres = 0.5m };
        view.DataContext = replacement;
        HeadlessWindow.Pump();
        Require(cm.Text == "50 cm" && mm.Text == "500 mm", "Each converter must follow the replacement draft.");
        AppSmoke.SetText(cm, "80 cm");
        Require(replacement.Metres == 0.8m && draft.Metres == 0.75m && mm.Text == "800 mm" &&
            TemplateEditor(card).Text == "8 dm" && otherDm.Text == "30 dm" && badge.Text == "8 dm" && derivedBadge.Text == "30 dm",
            "A converted write must reach the replacement model only.");
        badge.Text = "Local reading";
        replacement.Metres = 1.2m;
        independentDraft.Metres = 4m;
        HeadlessWindow.Pump();
        Require(badge.Text == "Local reading" && derivedBadge.Text == "40 dm",
            "A local value must beat the style without affecting the other styled control.");
        badge.ClearValue(TextBlock.TextProperty);
        HeadlessWindow.Pump();
        Require(badge.Text == "12 dm" && derivedBadge.Text == "40 dm",
            "Clearing the local value must restore the style using the active model.");
        CheckBinding(badge.GetBindingExpression(TextBlock.TextProperty),
            (DistanceConverter)badgeStyle.Resources["Distance"], badgeStyle.Resources["DistanceParameter"]);
        var staticEditor = AppSmoke.Named<TextBox>(view, "StaticCentimetres");
        var staticBinding = staticEditor.GetBindingExpression(TextBox.TextProperty);
        CheckBinding(staticBinding, (DistanceConverter)BuiltInDistanceConverters.Centimetres, BuiltInDistanceConverters.CentimetreSuffix);
        Require(staticEditor.Text == "120 cm", "A static converter and parameter must format the current source.");
        AppSmoke.SetText(staticEditor, "90 cm");
        Require(replacement.Metres == 0.9m && draft.Metres == 0.75m && cm.Text == "90 cm" &&
            badge.Text == "9 dm" && derivedBadge.Text == "40 dm",
            "Converted input from the static converter must update only the active draft.");
        Console.WriteLine($"{variant}: resource-backed converters worked in local and deferred templates and shared styles, with independent models and native precedence.");
        Console.WriteLine($"{variant}: static converter member and parameter preserved identity and converted in both directions.");

        void CheckBinding(BindingExpression? binding, DistanceConverter expected, object parameter)
        {
            Require(binding is { Status: BindingStatus.Active } && ReferenceEquals(binding.ParentBinding.Converter, expected) &&
                Equals(binding.ParentBinding.ConverterParameter, parameter) &&
                binding.ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0),
                "The converter and parameter must come from the expected XAML scope.");
        }
    }

    private static TextBox TemplateEditor(ContentPresenter presenter)
    {
        presenter.ApplyTemplate();
        return (TextBox)presenter.ContentTemplate.FindName("TemplateDistance", presenter);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
