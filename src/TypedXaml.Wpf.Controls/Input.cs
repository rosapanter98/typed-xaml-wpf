using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace TypedXaml.Wpf.Controls;

public enum InputIcon { None, Search, Person, Calendar, Mail, Location, Clock }

/// <summary>Adornments on stock TextBox controls. Explicit styles keep ownership of their templates.</summary>
public static class Input
{
    public static readonly DependencyProperty PrefixProperty = Register("Prefix");
    public static readonly DependencyProperty SuffixProperty = Register("Suffix");
    public static readonly DependencyProperty HintProperty = Register("Hint");
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon", typeof(InputIcon), typeof(Input), new PropertyMetadata(InputIcon.None, Changed));

    private static DependencyProperty Register(string name) =>
        DependencyProperty.RegisterAttached(name, typeof(string), typeof(Input), new PropertyMetadata(null, Changed));

    [AttachedPropertyBrowsableForType(typeof(TextBox))]
    public static string? GetPrefix(TextBox element) => (string?)element.GetValue(PrefixProperty);
    public static void SetPrefix(TextBox element, string? value) => element.SetValue(PrefixProperty, value);
    [AttachedPropertyBrowsableForType(typeof(TextBox))]
    public static string? GetSuffix(TextBox element) => (string?)element.GetValue(SuffixProperty);
    public static void SetSuffix(TextBox element, string? value) => element.SetValue(SuffixProperty, value);
    [AttachedPropertyBrowsableForType(typeof(TextBox))]
    public static string? GetHint(TextBox element) => (string?)element.GetValue(HintProperty);
    public static void SetHint(TextBox element, string? value) => element.SetValue(HintProperty, value);
    [AttachedPropertyBrowsableForType(typeof(TextBox))]
    public static InputIcon GetIcon(TextBox element) => (InputIcon)element.GetValue(IconProperty);
    public static void SetIcon(TextBox element, InputIcon value) => element.SetValue(IconProperty, value);

    private static void Changed(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not TextBox box) return;
        if (box.GetType() == typeof(TextBox) && box.ReadLocalValue(FrameworkElement.StyleProperty) == DependencyProperty.UnsetValue)
            box.SetResourceReference(FrameworkElement.StyleProperty, Theme.Key("TextBox"));
        if (args.Property == HintProperty &&
            box.ReadLocalValue(AutomationProperties.HelpTextProperty) == DependencyProperty.UnsetValue)
            box.SetBinding(AutomationProperties.HelpTextProperty, new System.Windows.Data.Binding
            {
                Path = new PropertyPath(HintProperty), Source = box, Mode = System.Windows.Data.BindingMode.OneWay
            });
    }
}
