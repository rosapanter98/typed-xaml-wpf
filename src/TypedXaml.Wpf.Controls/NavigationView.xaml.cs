using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace TypedXaml.Wpf.Controls;

/// <summary>The list owns keyboard navigation. The presenter uses PageTemplate or WPF's implicit templates.</summary>
[TemplatedControl]
public sealed partial class NavigationView : Control
{
    [DependencyProperty] public partial IEnumerable? ItemsSource { get; set; }
    [DependencyProperty] public partial Style? RailItemStyle { get; set; }
    [DependencyProperty] public partial DataTemplate? NavigationItemTemplate { get; set; }
    [DependencyProperty] public partial DataTemplate? PageTemplate { get; set; }

    [DependencyProperty(TwoWay = true)]
    public partial object? SelectedItem { get; set; }

    [DependencyProperty(180d, Validate = nameof(ValidWidth))]
    public partial double PaneWidth { get; set; }

    [DependencyProperty(true, TwoWay = true)]
    public partial bool IsPaneOpen { get; set; }

    [Part] private partial ListBox? Rail { get; }
    [Part("PaneToggle")] private partial ToggleButton? PaneToggle { get; }

    partial void OnIsPaneOpenChanged(bool value)
    {
        if (!value && Rail?.IsKeyboardFocusWithin == true && PaneToggle?.IsVisible == true)
            PaneToggle.Focus();
    }

    [DependencyProperty] public partial bool IsPaneToggleVisible { get; set; }

    [DependencyProperty("Navigation pane")]
    public partial string PaneToggleText { get; set; }

    [DependencyProperty] public partial bool IsCompact { get; set; }
    [DependencyProperty] public partial DataTemplate? CompactItemTemplate { get; set; }

    [DependencyProperty(64d, Validate = nameof(ValidWidth))]
    public partial double CompactPaneWidth { get; set; }

    private static bool ValidWidth(double width) => width >= 0 && double.IsFinite(width);
}
