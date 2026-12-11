using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Designer schema for a Native Boolean data trigger.</summary>
/// <remarks>The compiler owns the condition. Designer setters remain inactive.</remarks>
[ContentProperty(nameof(DataTrigger.Setters))]
public sealed class Trigger : DataTrigger
{
    /// <summary>Creates an inactive stock data trigger for preview.</summary>
    public Trigger()
    {
        Binding = new Binding { Source = false, Mode = BindingMode.OneTime };
        Value = true;
    }

    /// <summary>Gets or sets the Boolean expression compiled by Typed XAML.</summary>
    public string When { get; set; } = string.Empty;
}
