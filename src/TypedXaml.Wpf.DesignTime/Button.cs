using System.Windows;
using Target = System.Windows.Controls.Button;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Stores Button options for the XAML editor without running the behavior.</summary>
public static class Button
{
    /// <summary>Identifies whether the shortcut appears in the button tooltip.</summary>
    public static readonly DependencyProperty ShowShortcutProperty =
        DependencyProperty.RegisterAttached("ShowShortcut", typeof(bool), typeof(Button));

    /// <summary>Gets whether the shortcut appears in the button tooltip.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetShowShortcut(Target target) => (bool)target.GetValue(ShowShortcutProperty);

    /// <summary>Sets whether the shortcut appears in the button tooltip.</summary>
    public static void SetShowShortcut(Target target, bool value) => target.SetValue(ShowShortcutProperty, value);

    /// <summary>Identifies the name of the form whose first invalid field receives focus.</summary>
    public static readonly DependencyProperty FocusFirstErrorProperty =
        DependencyProperty.RegisterAttached("FocusFirstError", typeof(string), typeof(Button));

    /// <summary>Gets the name of the form whose first invalid field receives focus.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static string? GetFocusFirstError(Target target) => (string?)target.GetValue(FocusFirstErrorProperty);

    /// <summary>Sets the name of the form whose first invalid field receives focus.</summary>
    public static void SetFocusFirstError(Target target, string? value) => target.SetValue(FocusFirstErrorProperty, value);

    /// <summary>Identifies the keyboard gesture for the button command.</summary>
    public static readonly DependencyProperty ShortcutProperty =
        DependencyProperty.RegisterAttached("Shortcut", typeof(string), typeof(Button));

    /// <summary>Gets the keyboard gesture for the button command.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static string? GetShortcut(Target target) => (string?)target.GetValue(ShortcutProperty);

    /// <summary>Sets the keyboard gesture for the button command.</summary>
    public static void SetShortcut(Target target, string? value) => target.SetValue(ShortcutProperty, value);

    /// <summary>Identifies whether to show progress while the command is running.</summary>
    public static readonly DependencyProperty ShowBusyProperty =
        DependencyProperty.RegisterAttached("ShowBusy", typeof(bool), typeof(Button));

    /// <summary>Gets whether to show progress while the command is running.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetShowBusy(Target target) => (bool)target.GetValue(ShowBusyProperty);

    /// <summary>Sets whether to show progress while the command is running.</summary>
    public static void SetShowBusy(Target target, bool value) => target.SetValue(ShowBusyProperty, value);
}
