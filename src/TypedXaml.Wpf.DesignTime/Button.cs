using System.Windows;
using Target = System.Windows.Controls.Button;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Stores Button options for the XAML editor without running the behavior.</summary>
public static class Button
{
    /// <summary>Identifies whether to show progress while the command is running.</summary>
    public static readonly DependencyProperty ShowBusyProperty =
        DependencyProperty.RegisterAttached("ShowBusy", typeof(bool), typeof(Button));

    /// <summary>Gets whether to show progress while the command is running.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetShowBusy(Target target) => (bool)target.GetValue(ShowBusyProperty);

    /// <summary>Sets whether to show progress while the command is running.</summary>
    public static void SetShowBusy(Target target, bool value) => target.SetValue(ShowBusyProperty, value);
}
