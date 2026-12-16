using System.Windows;
using System.Windows.Controls;

namespace TypedXaml.Wpf.Controls;

public enum ButtonVariant { Default, Secondary, Primary, Danger, Success, Ghost }
public enum ButtonSize { Default, Small, Normal, Large }
public enum ButtonIcon { None, Add, Edit, Save, Delete, Search, Check }

/// <summary>Opt in a stock WPF button without replacing its content, command or explicit style.</summary>
public static class ButtonStyle
{
    public static readonly DependencyProperty VariantProperty = DependencyProperty.RegisterAttached(
        "Variant", typeof(ButtonVariant), typeof(ButtonStyle), new PropertyMetadata(default(ButtonVariant), Apply));

    [AttachedPropertyBrowsableForType(typeof(Button))]
    public static ButtonVariant GetVariant(Button button) => (ButtonVariant)button.GetValue(VariantProperty);
    public static void SetVariant(Button button, ButtonVariant value) => button.SetValue(VariantProperty, value);

    public static readonly DependencyProperty SizeProperty = DependencyProperty.RegisterAttached(
        "Size", typeof(ButtonSize), typeof(ButtonStyle), new PropertyMetadata(default(ButtonSize), Apply));

    [AttachedPropertyBrowsableForType(typeof(Button))]
    public static ButtonSize GetSize(Button button) => (ButtonSize)button.GetValue(SizeProperty);
    public static void SetSize(Button button, ButtonSize value) => button.SetValue(SizeProperty, value);

    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon", typeof(ButtonIcon), typeof(ButtonStyle), new PropertyMetadata(default(ButtonIcon), Apply));

    [AttachedPropertyBrowsableForType(typeof(Button))]
    public static ButtonIcon GetIcon(Button button) => (ButtonIcon)button.GetValue(IconProperty);
    public static void SetIcon(Button button, ButtonIcon value) => button.SetValue(IconProperty, value);

    private static void Apply(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is Button button && button.ReadLocalValue(FrameworkElement.StyleProperty) == DependencyProperty.UnsetValue)
            button.SetResourceReference(FrameworkElement.StyleProperty, Theme.Key("Button"));
    }
}
