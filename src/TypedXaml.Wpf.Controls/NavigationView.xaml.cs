using System.Collections;
using System.Windows;
using System.Windows.Controls;

namespace TypedXaml.Wpf.Controls;

/// <summary>The list owns keyboard navigation. The presenter uses PageTemplate or WPF's implicit templates.</summary>
[TemplatedControl]
public partial class NavigationView : Control
{
    [DependencyProperty] public partial IEnumerable? ItemsSource { get; set; }
    [DependencyProperty] public partial Style? RailItemStyle { get; set; }
    [DependencyProperty] public partial DataTemplate? NavigationItemTemplate { get; set; }
    [DependencyProperty] public partial DataTemplate? PageTemplate { get; set; }

    [DependencyProperty(TwoWay = true)]
    public partial object? SelectedItem { get; set; }

    [DependencyProperty(Default = 180d, Validate = nameof(ValidWidth))]
    public partial double PaneWidth { get; set; }

    [DependencyProperty] public partial bool IsCompact { get; set; }
    [DependencyProperty] public partial DataTemplate? CompactItemTemplate { get; set; }

    [DependencyProperty(Default = 64d, Validate = nameof(ValidWidth))]
    public partial double CompactPaneWidth { get; set; }

    private static bool ValidWidth(double width) => width >= 0 && double.IsFinite(width);
}
