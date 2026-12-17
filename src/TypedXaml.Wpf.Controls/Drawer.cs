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

    [DependencyProperty] public partial bool IsOpen { get; set; }
    [DependencyProperty(DrawerPlacement.Right)] public partial DrawerPlacement Placement { get; set; }
    [DependencyProperty(320.0)] public partial double PaneWidth { get; set; }
    [DependencyProperty(true)] public partial bool CloseOnEscape { get; set; }
    [DependencyProperty(true)] public partial bool ShowCloseButton { get; set; }

    [OnClick(nameof(CloseButton))]
    private void OnCloseClick() => IsOpen = false;

    partial void OnIsOpenChanged(bool value)
    {
        if (value && IsLoaded)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => CloseButton?.Focus());
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape && IsOpen && CloseOnEscape)
        {
            IsOpen = false;
            e.Handled = true;
        }
    }
}
