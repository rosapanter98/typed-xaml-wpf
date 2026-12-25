using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>Opt in to a hint and focused Caps Lock feedback without reading the password.</summary>
public static class Password
{
    public static readonly DependencyProperty HintProperty = DependencyProperty.RegisterAttached(
        "Hint", typeof(string), typeof(Password), new PropertyMetadata(null, HintChanged));

    [AttachedPropertyBrowsableForType(typeof(PasswordBox))]
    public static string? GetHint(PasswordBox box) => (string?)box.GetValue(HintProperty);
    public static void SetHint(PasswordBox box, string? value) => box.SetValue(HintProperty, value);

    public static readonly DependencyProperty CapsLockTextProperty = DependencyProperty.RegisterAttached(
        "CapsLockText", typeof(string), typeof(Password), new PropertyMetadata("Caps Lock is on"));

    [AttachedPropertyBrowsableForType(typeof(PasswordBox))]
    public static string GetCapsLockText(PasswordBox box) => (string)box.GetValue(CapsLockTextProperty);
    public static void SetCapsLockText(PasswordBox box, string value) => box.SetValue(CapsLockTextProperty, value);

    private static readonly DependencyPropertyKey IsCapsLockOnKey = DependencyProperty.RegisterAttachedReadOnly(
        "IsCapsLockOn", typeof(bool), typeof(Password), new PropertyMetadata(false));
    public static readonly DependencyProperty IsCapsLockOnProperty = IsCapsLockOnKey.DependencyProperty;

    [AttachedPropertyBrowsableForType(typeof(PasswordBox))]
    public static bool GetIsCapsLockOn(PasswordBox box) => (bool)box.GetValue(IsCapsLockOnProperty);

    private static void HintChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not PasswordBox box) return;
        if (args.NewValue == null)
        {
            box.IsKeyboardFocusedChanged -= FocusChanged;
            box.PreviewKeyDown -= KeyChanged;
            box.PreviewKeyUp -= KeyChanged;
            box.ClearValue(IsCapsLockOnKey);
        }
        else if (args.OldValue == null)
        {
            if (box.ReadLocalValue(FrameworkElement.StyleProperty) == DependencyProperty.UnsetValue)
                box.SetResourceReference(FrameworkElement.StyleProperty, Theme.Key("PasswordBox"));
            if (box.ReadLocalValue(AutomationProperties.HelpTextProperty) == DependencyProperty.UnsetValue)
                box.SetBinding(AutomationProperties.HelpTextProperty, new System.Windows.Data.Binding
                {
                    Path = new PropertyPath(HintProperty), Source = box, Mode = System.Windows.Data.BindingMode.OneWay
                });
            box.IsKeyboardFocusedChanged += FocusChanged;
            box.PreviewKeyDown += KeyChanged;
            box.PreviewKeyUp += KeyChanged;
            Refresh(box);
        }
    }

    private static void FocusChanged(object sender, DependencyPropertyChangedEventArgs args) => Refresh((PasswordBox)sender);

    private static void KeyChanged(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.CapsLock) Refresh((PasswordBox)sender);
    }

    private static void Refresh(PasswordBox box)
    {
        bool on = box.IsKeyboardFocused && Keyboard.IsKeyToggled(Key.CapsLock);
        if (on == GetIsCapsLockOn(box)) return;
        box.SetValue(IsCapsLockOnKey, on);
        if (on && AutomationPeer.ListenerExists(AutomationEvents.Notification))
            UIElementAutomationPeer.CreatePeerForElement(box)?.RaiseNotificationEvent(
                AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, GetCapsLockText(box), "CapsLock");
    }
}
