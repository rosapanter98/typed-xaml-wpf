using System.Windows;
using WpfStackPanel = System.Windows.Controls.StackPanel;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Exposes tx:StackPanel.Spacing to the WPF editor schema.</summary>
/// <remarks>Native compilation expands the literal spacing into stock WPF margins.</remarks>
public static class StackPanel
{
    /// <summary>Identifies the spacing value stored by the editor schema.</summary>
    public static readonly DependencyProperty SpacingProperty =
        DependencyProperty.RegisterAttached("Spacing", typeof(string), typeof(StackPanel), new PropertyMetadata((string?)null));

    /// <summary>Gets the authored spacing value.</summary>
    /// <param name="panel">The panel carrying the value.</param>
    /// <returns>The authored length token.</returns>
    [AttachedPropertyBrowsableForType(typeof(WpfStackPanel))]
    public static string? GetSpacing(WpfStackPanel panel) => (string?)panel.GetValue(SpacingProperty);

    /// <summary>Stores the spacing value for the editor without changing layout.</summary>
    /// <param name="panel">The panel that carries the value.</param>
    /// <param name="value">The authored length token.</param>
    public static void SetSpacing(WpfStackPanel panel, string? value) => panel.SetValue(SpacingProperty, value);
}
