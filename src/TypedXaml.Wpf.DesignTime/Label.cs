using System.Windows;
using WpfLabel = System.Windows.Controls.Label;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Exposes the label target name to the editor without performing a name lookup.</summary>
public static class Label
{
    /// <summary>Identifies the target name in authored XAML.</summary>
    public static readonly DependencyProperty ForProperty =
        DependencyProperty.RegisterAttached("For", typeof(string), typeof(Label));

    /// <summary>Gets the target name.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfLabel))]
    public static string? GetFor(WpfLabel label) => (string?)label.GetValue(ForProperty);

    /// <summary>Stores the name for Native compilation.</summary>
    public static void SetFor(WpfLabel label, string? value) => label.SetValue(ForProperty, value);
}
