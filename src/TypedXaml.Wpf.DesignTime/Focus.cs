using System.Windows;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Exposes tx:Focus.When to the WPF editor schema.</summary>
/// <remarks>The editor stores the flag without requesting keyboard focus.</remarks>
public static class Focus
{
    /// <summary>Identifies the Boolean focus directive.</summary>
    public static readonly DependencyProperty WhenProperty =
        DependencyProperty.RegisterAttached("When", typeof(bool), typeof(Focus), new PropertyMetadata(false));

    /// <summary>Gets the stored focus flag.</summary>
    [AttachedPropertyBrowsableForType(typeof(FrameworkElement))]
    public static bool GetWhen(FrameworkElement element) => (bool)element.GetValue(WhenProperty);

    /// <summary>Stores the flag without requesting keyboard focus.</summary>
    public static void SetWhen(FrameworkElement element, bool value) => element.SetValue(WhenProperty, value);
}
