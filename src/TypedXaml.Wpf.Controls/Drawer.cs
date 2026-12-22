using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace TypedXaml.Wpf.Controls;

/// <summary>Horizontal dock side for a <see cref="Drawer"/>.</summary>
public enum DrawerPlacement
{
    Right,
    Left
}

/// <summary>A collapsible side pane for detail views and inspectors.</summary>
[TemplatedControl]
public sealed partial class Drawer : HeaderedContentControl
{
    [Part] private partial Button? CloseButton { get; }

    [DependencyProperty(TwoWay = true)] public partial bool IsOpen { get; set; }
    [DependencyProperty(DrawerPlacement.Right)] public partial DrawerPlacement Placement { get; set; }
    [DependencyProperty(320.0, Validate = nameof(ValidWidth))] public partial double PaneWidth { get; set; }
    [DependencyProperty(true)] public partial bool CloseOnEscape { get; set; }
    [DependencyProperty(true)] public partial bool ShowCloseButton { get; set; }

    private static bool ValidWidth(double width) => width >= 0 && double.IsFinite(width);

    [OnClick(nameof(CloseButton))]
    private void OnCloseClick() => SetCurrentValue(IsOpenProperty, false);

    partial void OnIsOpenChanged(bool value)
    {
        if (!value) focus.Restore();
        else if (IsLoaded)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (!IsOpen || CloseButton is { IsVisible: true } close && close.Focus() || IsKeyboardFocusWithin) return;
                // Escape reaches the drawer only while it has the keyboard.
                if (!MoveFocus(new TraversalRequest(FocusNavigationDirection.First)) || !IsKeyboardFocusWithin) Focus();
            });
    }

    private readonly FocusReturn focus;

    public Drawer() => focus = new FocusReturn(this);

    protected override void OnPreviewGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        focus.Entering(e.OldFocus);
        base.OnPreviewGotKeyboardFocus(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape && IsOpen && CloseOnEscape)
        {
            SetCurrentValue(IsOpenProperty, false);
            e.Handled = true;
        }
    }
}
