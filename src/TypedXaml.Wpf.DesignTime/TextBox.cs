using System.Windows;
using Target = System.Windows.Controls.TextBox;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Stores TextBox options for the XAML editor without running the behavior.</summary>
public static class TextBox
{
    /// <summary>Identifies the hint shown when the text is empty.</summary>
    public static readonly DependencyProperty PlaceholderProperty =
        DependencyProperty.RegisterAttached("Placeholder", typeof(string), typeof(TextBox));

    /// <summary>Gets the hint shown when the text is empty.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static string? GetPlaceholder(Target target) => (string?)target.GetValue(PlaceholderProperty);

    /// <summary>Sets the hint shown when the text is empty.</summary>
    public static void SetPlaceholder(Target target, string? value) => target.SetValue(PlaceholderProperty, value);

    /// <summary>Identifies the option to select the text when keyboard focus arrives.</summary>
    public static readonly DependencyProperty SelectAllOnFocusProperty =
        DependencyProperty.RegisterAttached("SelectAllOnFocus", typeof(bool), typeof(TextBox));

    /// <summary>Gets the option to select the text when keyboard focus arrives.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetSelectAllOnFocus(Target target) => (bool)target.GetValue(SelectAllOnFocusProperty);

    /// <summary>Sets the option to select the text when keyboard focus arrives.</summary>
    public static void SetSelectAllOnFocus(Target target, bool value) => target.SetValue(SelectAllOnFocusProperty, value);
}
