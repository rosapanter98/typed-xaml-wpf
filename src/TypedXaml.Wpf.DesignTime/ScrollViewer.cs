using System.Windows;
using Target = System.Windows.Controls.ScrollViewer;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Describes scrolling options to the XAML editor.</summary>
public static class ScrollViewer
{
    /// <summary>Identifies the option to follow new content at the end of a viewer.</summary>
    public static readonly DependencyProperty AutoScrollProperty =
        DependencyProperty.RegisterAttached("AutoScroll", typeof(bool), typeof(ScrollViewer));

    /// <summary>Gets the option to follow appended content.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetAutoScroll(Target target) => (bool)target.GetValue(AutoScrollProperty);

    /// <summary>Stores the scrolling option for the editor.</summary>
    public static void SetAutoScroll(Target target, bool value) => target.SetValue(AutoScrollProperty, value);
}
