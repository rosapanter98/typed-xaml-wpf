using System.Windows;
using System.Windows.Controls;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Stores the text editing policy for a form without applying it in the designer.</summary>
public static class Form
{
    /// <summary>Identifies the inherited text editing option.</summary>
    public static readonly DependencyProperty IsTextReadOnlyProperty =
        DependencyProperty.RegisterAttached("IsTextReadOnly", typeof(bool), typeof(Form));

    /// <summary>Gets the editor's stored option.</summary>
    [AttachedPropertyBrowsableForType(typeof(Panel))]
    [AttachedPropertyBrowsableForType(typeof(Border))]
    [AttachedPropertyBrowsableForType(typeof(GroupBox))]
    [AttachedPropertyBrowsableForType(typeof(UserControl))]
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Window))]
    public static bool GetIsTextReadOnly(FrameworkElement element) => (bool)element.GetValue(IsTextReadOnlyProperty);

    /// <summary>Stores the option for the editor.</summary>
    public static void SetIsTextReadOnly(FrameworkElement element, bool value) => element.SetValue(IsTextReadOnlyProperty, value);
}
