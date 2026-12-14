using System.Windows;
using Target = System.Windows.Controls.TextBlock;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Describes text behaviors to the XAML editor.</summary>
public static class TextBlock
{
    /// <summary>Identifies the option to select and copy text.</summary>
    public static readonly DependencyProperty SelectableProperty =
        DependencyProperty.RegisterAttached("Selectable", typeof(bool), typeof(TextBlock));

    /// <summary>Gets the editor's stored option.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetSelectable(Target target) => (bool)target.GetValue(SelectableProperty);

    /// <summary>Stores the option without applying it in the designer.</summary>
    public static void SetSelectable(Target target, bool value) => target.SetValue(SelectableProperty, value);

    /// <summary>Identifies the option to show the full text when trimmed.</summary>
    public static readonly DependencyProperty AutoToolTipProperty =
        DependencyProperty.RegisterAttached("AutoToolTip", typeof(bool), typeof(TextBlock));

    /// <summary>Gets the option to show the full text when trimmed.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetAutoToolTip(Target target) => (bool)target.GetValue(AutoToolTipProperty);

    /// <summary>Stores the option to show the full text when trimmed for the editor.</summary>
    public static void SetAutoToolTip(Target target, bool value) => target.SetValue(AutoToolTipProperty, value);
}
