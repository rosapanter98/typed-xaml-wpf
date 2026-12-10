using System.Windows;
using System.Windows.Controls;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Supplies attached-property schema metadata for the DataGrid row type.</summary>
/// <remarks>
/// Use tx:Grid.RowType to expose the row hint to WPF's editor schema. Native
/// accepts the compiler directive tx:RowType as another spelling of the same hint.
/// </remarks>
public static class Grid
{
    /// <summary>Identifies the tooling property that stores the literal row type token.</summary>
    public static readonly DependencyProperty RowTypeProperty =
        DependencyProperty.RegisterAttached("RowType", typeof(string), typeof(Grid), new PropertyMetadata((string?)null));

    /// <summary>Gets the design-time row type token.</summary>
    /// <param name="grid">The grid that carries the token.</param>
    /// <returns>The literal row type token, if present.</returns>
    [AttachedPropertyBrowsableForType(typeof(DataGrid))]
    public static string? GetRowType(DataGrid grid) => (string?)grid.GetValue(RowTypeProperty);

    /// <summary>Sets the design-time row type token.</summary>
    /// <param name="grid">The grid that carries the token.</param>
    /// <param name="value">The literal row type token.</param>
    public static void SetRowType(DataGrid grid, string? value) => grid.SetValue(RowTypeProperty, value);
}
