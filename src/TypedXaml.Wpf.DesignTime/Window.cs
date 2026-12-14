using System.Windows;
using Target = System.Windows.Window;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Describes window placement to the XAML editor.</summary>
public static class Window
{
    /// <summary>Identifies the option to restore the last window placement.</summary>
    public static readonly DependencyProperty RememberPlacementProperty =
        DependencyProperty.RegisterAttached("RememberPlacement", typeof(bool), typeof(Window));

    /// <summary>Gets the editor's stored option.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetRememberPlacement(Target target) => (bool)target.GetValue(RememberPlacementProperty);

    /// <summary>Stores the option without applying it in the designer.</summary>
    public static void SetRememberPlacement(Target target, bool value) => target.SetValue(RememberPlacementProperty, value);
}
