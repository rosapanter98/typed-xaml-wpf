using System.Windows;
using Target = System.Windows.Controls.ContextMenu;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Stores ContextMenu options for the XAML editor without running the behavior.</summary>
public static class ContextMenu
{
    /// <summary>Identifies whether to follow the placement target’s data context.</summary>
    public static readonly DependencyProperty InheritDataContextProperty =
        DependencyProperty.RegisterAttached("InheritDataContext", typeof(bool), typeof(ContextMenu));

    /// <summary>Gets whether to follow the placement target’s data context.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetInheritDataContext(Target target) => (bool)target.GetValue(InheritDataContextProperty);

    /// <summary>Sets whether to follow the placement target’s data context.</summary>
    public static void SetInheritDataContext(Target target, bool value) => target.SetValue(InheritDataContextProperty, value);
}
