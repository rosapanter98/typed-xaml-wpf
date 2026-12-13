using System.Windows;
using Target = System.Windows.Controls.TextBlock;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Describes trimmed text behavior to the XAML editor.</summary>
public static class TextBlock
{
    /// <summary>Identifies the option to show the full text when trimmed.</summary>
    public static readonly DependencyProperty AutoToolTipProperty =
        DependencyProperty.RegisterAttached("AutoToolTip", typeof(bool), typeof(TextBlock));

    /// <summary>Gets the option to show the full text when trimmed.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetAutoToolTip(Target target) => (bool)target.GetValue(AutoToolTipProperty);

    /// <summary>Stores the option to show the full text when trimmed for the editor.</summary>
    public static void SetAutoToolTip(Target target, bool value) => target.SetValue(AutoToolTipProperty, value);
}
