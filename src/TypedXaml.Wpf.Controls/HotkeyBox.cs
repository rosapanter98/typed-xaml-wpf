using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>An interactive keyboard shortcut recorder that captures a <see cref="KeyGesture"/>.</summary>
[TemplatedControl]
public sealed partial class HotkeyBox : Control
{
    [Part] private partial Button? ClearButton { get; }

    [DependencyProperty(TwoWay = true)] public partial KeyGesture? Gesture { get; set; }
    [DependencyProperty("Press shortcut...")] public partial string Placeholder { get; set; }
    [DependencyProperty("")] public partial string DisplayText { get; set; }
    [DependencyProperty(false)] public partial bool IsRecording { get; set; }
    [DependencyProperty(true)] public partial bool ShowClearButton { get; set; }

    public HotkeyBox()
    {
        Focusable = true;
        GotKeyboardFocus += (_, _) => SetCurrentValue(IsRecordingProperty, true);
        LostKeyboardFocus += (_, _) => SetCurrentValue(IsRecordingProperty, false);
        MouseLeftButtonDown += OnMouseLeftButtonDown;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(HotkeyBox owner) : FrameworkElementAutomationPeer(owner), IValueProvider
    {
        protected override string GetClassNameCore() => nameof(HotkeyBox);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Edit;
        protected override string GetNameCore() =>
            base.GetNameCore() is { Length: > 0 } name ? name : ((HotkeyBox)Owner).Placeholder ?? "";
        public override object? GetPattern(PatternInterface pattern) =>
            pattern == PatternInterface.Value ? this : base.GetPattern(pattern);
        // A shortcut is recorded from the keyboard, not typed as text.
        public bool IsReadOnly => true;
        public string Value => ((HotkeyBox)Owner).DisplayText ?? "";
        public void SetValue(string value) => throw new InvalidOperationException("Press the shortcut to record it.");
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsEnabled) return;
        if (!IsKeyboardFocused)
            Focus();
    }

    partial void OnGestureChanged(KeyGesture? value) => UpdateDisplayText(value);

    [OnClick(nameof(ClearButton))]
    private void OnClearClick()
    {
        SetCurrentValue(GestureProperty, null);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsEnabled || !IsKeyboardFocused) return;

        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.DeadCharProcessed => e.DeadCharProcessedKey,
            _ => e.Key
        };
        if (key == Key.None || IsModifierKey(key))
        {
            e.Handled = true;
            return;
        }

        var modifiers = Keyboard.Modifiers;
        if (key == Key.Tab && modifiers is ModifierKeys.None or ModifierKeys.Shift)
            return; // Allow normal forward/reverse keyboard navigation out of the control.

        if (modifiers == ModifierKeys.None)
        {
            if (key == Key.Escape)
            {
                Keyboard.ClearFocus();
                e.Handled = true;
                return;
            }
            if (key is Key.Back or Key.Delete)
            {
                SetCurrentValue(GestureProperty, null);
                e.Handled = true;
                return;
            }
        }

        // KeyGesture requires a modifier unless it's a function key (F1..F24)
        var isFunctionKey = key is >= Key.F1 and <= Key.F24;
        if (modifiers == ModifierKeys.None && !isFunctionKey)
        {
            e.Handled = true;
            return;
        }

        try
        {
            var gesture = new KeyGesture(key, modifiers);
            SetCurrentValue(GestureProperty, gesture);
            e.Handled = true;
        }
        catch (NotSupportedException)
        {
            e.Handled = true;
        }
    }

    private void UpdateDisplayText(KeyGesture? gesture)
    {
        var previous = DisplayText;
        SetCurrentValue(DisplayTextProperty, FormatGesture(gesture));
        UIElementAutomationPeer.FromElement(this)?.RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, previous, DisplayText);
    }

    internal static string FormatGesture(KeyGesture? gesture)
    {
        if (gesture is null) return string.Empty;
        var sb = new StringBuilder();
        if (gesture.Modifiers.HasFlag(ModifierKeys.Control)) sb.Append("Ctrl + ");
        if (gesture.Modifiers.HasFlag(ModifierKeys.Alt)) sb.Append("Alt + ");
        if (gesture.Modifiers.HasFlag(ModifierKeys.Shift)) sb.Append("Shift + ");
        if (gesture.Modifiers.HasFlag(ModifierKeys.Windows)) sb.Append("Win + ");
        sb.Append(gesture.Key.ToString());
        return sb.ToString();
    }

    private static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin or
        Key.System;
}
