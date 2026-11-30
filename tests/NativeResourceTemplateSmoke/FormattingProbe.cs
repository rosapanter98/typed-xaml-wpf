using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;

namespace Wxsg.NativeResourceTemplates;

internal static partial class Program
{
    private const string ArithmeticFormat = "value={0:N1}";

    private static void RunFormatting()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var controls = new List<TextBlock>();
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var assembly = Assembly.GetExecutingAssembly();
            var uri = new Uri($"/{assembly.GetName().Name};component/Formatting.xaml", UriKind.Relative);
            var dictionary = (ResourceDictionary)Application.LoadComponent(uri);
            var template = (DataTemplate)dictionary["Format"];
            var first = (TextBlock)template.LoadContent();
            var second = (TextBlock)template.LoadContent();
            var empty = (TextBlock)((DataTemplate)dictionary["Empty"]).LoadContent();
            var absent = (TextBlock)((DataTemplate)dictionary["Null"]).LoadContent();
            first.Language = empty.Language = absent.Language = XmlLanguage.GetLanguage("en-US");
            second.Language = XmlLanguage.GetLanguage("de-DE");
            var nativeFirst = FormattingOracle("en-US", ArithmeticFormat, asText: false);
            var nativeSecond = FormattingOracle("de-DE", ArithmeticFormat, asText: false);
            var nativeEmpty = FormattingOracle("en-US", "", asText: true);
            var nativeNull = FormattingOracle("en-US", null, asText: true);
            controls.AddRange([first, second, empty, absent, nativeFirst, nativeSecond, nativeEmpty, nativeNull]);
            var one = new Model { Count = 1234 };
            var two = new Model { Count = 2345 };
            var formattedBinding = FormattingBinding(first);
            var raw = FormattingRaw(formattedBinding, one, CultureInfo.CurrentCulture);
            Check(dictionary.Count == 3 && template.DataType == typeof(Model)
                && formattedBinding.Mode == BindingMode.OneWay && formattedBinding.StringFormat == ArithmeticFormat
                && raw is double number && number == 1234.5,
                "Nonempty StringFormat retains native MultiBinding formatting and a raw numeric converter result");

            first.DataContext = nativeFirst.DataContext = one;
            second.DataContext = nativeSecond.DataContext = two;
            Pump();
            Check(FormattingMatches(first, nativeFirst, one, "en-US")
                && first.Text != string.Format(CultureInfo.CurrentCulture, ArithmeticFormat, one.Count + 0.5),
                "en-US target Language controls numeric formatting while thread culture is fr-FR");
            Check(FormattingMatches(second, nativeSecond, two, "de-DE")
                && second.Text != string.Format(CultureInfo.CurrentCulture, ArithmeticFormat, two.Count + 0.5),
                "de-DE target Language controls grouping and decimal separators while thread culture differs");

            one.Count = 42;
            Pump();
            var firstChangedAlone = FormattingMatches(first, nativeFirst, one, "en-US")
                && FormattingMatches(second, nativeSecond, two, "de-DE");
            two.Count = 9000;
            Pump();
            Check(firstChangedAlone && FormattingMatches(first, nativeFirst, one, "en-US")
                && FormattingMatches(second, nativeSecond, two, "de-DE") && !ReferenceEquals(first, second)
                && !ReferenceEquals(BindingOperations.GetMultiBindingExpression(first, TextBlock.TextProperty),
                    BindingOperations.GetMultiBindingExpression(second, TextBlock.TextProperty)),
                "Independent template instances and Count notifications retain native formatted values");

            var replacement = new Model { Count = 7 };
            first.DataContext = nativeFirst.DataContext = replacement;
            one.Count = 999;
            Pump();
            var replaced = FormattingMatches(first, nativeFirst, replacement, "en-US");
            first.DataContext = nativeFirst.DataContext = null;
            Pump();
            var nullGenerated = first.Text;
            var nullNative = nativeFirst.Text;
            replacement.Count = 11;
            first.DataContext = nativeFirst.DataContext = replacement;
            Pump();
            Check(replaced && nullGenerated == nullNative && nullNative.Contains("no model", StringComparison.Ordinal)
                && FormattingMatches(first, nativeFirst, replacement, "en-US")
                && FormattingMatches(second, nativeSecond, two, "de-DE"),
                $"Root replacement, null fallback and recovery match native formatting (null: '{nullGenerated}' / '{nullNative}')");

            empty.DataContext = absent.DataContext = nativeEmpty.DataContext = nativeNull.DataContext = replacement;
            Pump();
            var emptyBinding = FormattingBinding(empty);
            var nullBinding = FormattingBinding(absent);
            var legacyText = (replacement.Count + 0.5).ToString(CultureInfo.CurrentCulture);
            Check(string.IsNullOrEmpty(emptyBinding.StringFormat) && string.IsNullOrEmpty(nullBinding.StringFormat)
                && FormattingRaw(emptyBinding, replacement, CultureInfo.CurrentCulture) is string emptyRaw && emptyRaw == legacyText
                && FormattingRaw(nullBinding, replacement, CultureInfo.CurrentCulture) is string nullRaw && nullRaw == legacyText
                && empty.Text == nativeEmpty.Text && absent.Text == nativeNull.Text
                && empty.Text == (replacement.Count + 0.5).ToString(CultureInfo.GetCultureInfo("en-US"))
                && absent.Text == empty.Text,
                "Empty and explicit x:Null formats retain the existing string converter behavior");

            foreach (var element in controls)
            {
                BindingOperations.ClearAllBindings(element);
                element.DataContext = null;
            }
            Pump();
            Check(Application.Current is null && controls.All(element =>
                BindingOperations.GetBindingBase(element, TextBlock.TextProperty) is null
                && !element.IsLoaded && PresentationSource.FromVisual(element) is null
                && !element.IsKeyboardFocusWithin && Window.GetWindow(element) is null)
                && !AppDomain.CurrentDomain.GetAssemblies().Any(loaded => IsCompiler(loaded.GetName().Name ?? "")),
                "Formatting lifetimes clear without Application, presentation, input or runtime compiler");
        }
        finally
        {
            foreach (var element in controls)
            {
                BindingOperations.ClearAllBindings(element);
                element.DataContext = null;
            }
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    private static MultiBinding FormattingBinding(TextBlock target)
        => BindingOperations.GetMultiBinding(target, TextBlock.TextProperty)
            ?? throw new InvalidOperationException("The formatting target has no MultiBinding.");

    private static object FormattingRaw(MultiBinding binding, Model model, CultureInfo culture)
        => binding.Converter.Convert([model, model.Count], typeof(string), null!, culture);

    private static bool FormattingMatches(TextBlock generated, TextBlock native, Model model, string language)
        => generated.Text == native.Text && native.Text == string.Format(
            CultureInfo.GetCultureInfo(language), ArithmeticFormat, model.Count + 0.5);

    private static TextBlock FormattingOracle(string language, string? format, bool asText)
    {
        var target = new TextBlock { Language = XmlLanguage.GetLanguage(language) };
        var binding = new MultiBinding
        {
            Mode = BindingMode.OneWay, StringFormat = format, FallbackValue = "no model",
            Converter = new ArithmeticOracle(asText)
        };
        binding.Bindings.Add(new Binding(nameof(Model.Count)) { Mode = BindingMode.OneWay });
        BindingOperations.SetBinding(target, TextBlock.TextProperty, binding);
        return target;
    }

    private sealed class ArithmeticOracle(bool asText) : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length != 1 || values[0] is not int count) return DependencyProperty.UnsetValue;
            var number = count + 0.5;
            // WPF expects the converter's unformatted result to already match a string target.
            return asText ? number.ToString(culture) : number;
        }
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
