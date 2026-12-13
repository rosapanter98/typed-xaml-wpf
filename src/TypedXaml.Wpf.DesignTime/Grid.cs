using System.Windows;
using WpfDataGrid = System.Windows.Controls.DataGrid;
using WpfGrid = System.Windows.Controls.Grid;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Supplies editor metadata for compact WPF Grid layout and the DataGrid row type.</summary>
/// <remarks>Native expands layout literals during compilation. The editor stores them without changing layout.</remarks>
public static class Grid
{
    /// <summary>Identifies the compact row heights.</summary>
    public static readonly DependencyProperty RowsProperty =
        DependencyProperty.RegisterAttached("Rows", typeof(string), typeof(Grid));

    /// <summary>Gets the comma-separated row heights.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfGrid))]
    public static string? GetRows(WpfGrid grid) => (string?)grid.GetValue(RowsProperty);

    /// <summary>Sets the comma-separated row heights, such as Auto,*.</summary>
    public static void SetRows(WpfGrid grid, string? value) => grid.SetValue(RowsProperty, value);

    /// <summary>Identifies the compact column widths.</summary>
    public static readonly DependencyProperty ColumnsProperty =
        DependencyProperty.RegisterAttached("Columns", typeof(string), typeof(Grid));

    /// <summary>Gets the comma-separated column widths.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfGrid))]
    public static string? GetColumns(WpfGrid grid) => (string?)grid.GetValue(ColumnsProperty);

    /// <summary>Sets the comma-separated column widths, such as 200,*.</summary>
    public static void SetColumns(WpfGrid grid, string? value) => grid.SetValue(ColumnsProperty, value);

    /// <summary>Identifies the gap between rows.</summary>
    public static readonly DependencyProperty RowSpacingProperty =
        DependencyProperty.RegisterAttached("RowSpacing", typeof(string), typeof(Grid));

    /// <summary>Gets the authored gap between rows.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfGrid))]
    public static string? GetRowSpacing(WpfGrid grid) => (string?)grid.GetValue(RowSpacingProperty);

    /// <summary>Stores the gap for the editor without changing the layout.</summary>
    public static void SetRowSpacing(WpfGrid grid, string? value) => grid.SetValue(RowSpacingProperty, value);

    /// <summary>Identifies the gap between columns.</summary>
    public static readonly DependencyProperty ColumnSpacingProperty =
        DependencyProperty.RegisterAttached("ColumnSpacing", typeof(string), typeof(Grid));

    /// <summary>Gets the authored gap between columns.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfGrid))]
    public static string? GetColumnSpacing(WpfGrid grid) => (string?)grid.GetValue(ColumnSpacingProperty);

    /// <summary>Stores the gap for the editor without changing the layout.</summary>
    public static void SetColumnSpacing(WpfGrid grid, string? value) => grid.SetValue(ColumnSpacingProperty, value);

    /// <summary>Identifies a child's compact Grid placement.</summary>
    public static readonly DependencyProperty CellProperty =
        DependencyProperty.RegisterAttached("Cell", typeof(string), typeof(Grid));

    /// <summary>Gets the row, column and optional spans.</summary>
    [AttachedPropertyBrowsableForType(typeof(UIElement))]
    public static string? GetCell(UIElement child) => (string?)child.GetValue(CellProperty);

    /// <summary>Sets row,column or row,column,rowSpan,columnSpan on a Grid child.</summary>
    public static void SetCell(UIElement child, string? value) => child.SetValue(CellProperty, value);

    /// <summary>Compatibility spelling for the DataGrid.RowType attached property.</summary>
    public static readonly DependencyProperty RowTypeProperty = DataGrid.RowTypeProperty.AddOwner(typeof(Grid));

    /// <summary>Gets the design-time row type token.</summary>
    /// <param name="grid">The grid that carries the token.</param>
    /// <returns>The literal row type token, if present.</returns>
    [AttachedPropertyBrowsableForType(typeof(WpfDataGrid))]
    public static string? GetRowType(WpfDataGrid grid) => (string?)grid.GetValue(RowTypeProperty);

    /// <summary>Sets the design-time row type token.</summary>
    /// <param name="grid">The grid that carries the token.</param>
    /// <param name="value">The literal row type token.</param>
    public static void SetRowType(WpfDataGrid grid, string? value) => grid.SetValue(RowTypeProperty, value);
}
