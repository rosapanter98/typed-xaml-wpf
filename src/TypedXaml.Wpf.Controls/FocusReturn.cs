using System.Windows;
using System.Windows.Input;

namespace TypedXaml.Wpf.Controls;

/// <summary>Remembers what had the keyboard before a pane took it, and gives it back when the pane closes.</summary>
internal sealed class FocusReturn(UIElement pane)
{
    private WeakReference<UIElement>? previous;

    internal void Entering(IInputElement? from)
    {
        if (!pane.IsKeyboardFocusWithin && from is UIElement element) previous = new(element);
    }

    internal void Restore()
    {
        if (!pane.IsKeyboardFocusWithin || previous?.TryGetTarget(out var element) != true) return;
        previous = null;
        if (element is { IsVisible: true, IsEnabled: true, Focusable: true }) element.Focus();
    }
}
