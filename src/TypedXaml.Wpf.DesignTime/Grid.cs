using System.Windows;
using WpfDataGrid = System.Windows.Controls.DataGrid;
using WpfGrid = System.Windows.Controls.Grid;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Supplies editor metadata for compact WPF Grid layout and the DataGrid row type.</summary>
/// <remarks>Native expands layout literals during compilation. The editor stores them without changing layout.</remarks>
public static class Grid
{
    /// <summary>Identifies the minimum column width used to fit fields across the available space.</summary>
    public static readonly DependencyProperty MinColumnWidthProperty =
        DependencyProperty.RegisterAttached("MinColumnWidth", typeof(double), typeof(Grid));

    /// <summary>Gets the minimum column width used to fit fields across the available space.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfGrid))]
    public static double GetMinColumnWidth(WpfGrid target) => (double)target.GetValue(MinColumnWidthProperty);

    /// <summary>Sets the minimum column width used to fit fields across the available space.</summary>
    public static void SetMinColumnWidth(WpfGrid target, double value) => target.SetValue(MinColumnWidthProperty, value);

    /// <summary>Identifies the label position, Top or Left.</summary>
    public static readonly DependencyProperty LabelPositionProperty =
        DependencyProperty.RegisterAttached("LabelPosition", typeof(string), typeof(Grid));

    /// <summary>Gets the label position, Top or Left.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfGrid))]
    public static string? GetLabelPosition(WpfGrid target) => (string?)target.GetValue(LabelPositionProperty);

    /// <summary>Sets the label position, Top or Left.</summary>
    public static void SetLabelPosition(WpfGrid target, string? value) => target.SetValue(LabelPositionProperty, value);

    /// <summary>Identifies whether editable bindings update the source as the field changes.</summary>
    public static readonly DependencyProperty LiveEditingProperty =
        DependencyProperty.RegisterAttached("LiveEditing", typeof(bool), typeof(Grid));

    /// <summary>Gets whether editable bindings update the source as the field changes.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfGrid))]
    public static bool GetLiveEditing(WpfGrid target) => (bool)target.GetValue(LiveEditingProperty);

    /// <summary>Sets whether editable bindings update the source as the field changes.</summary>
    public static void SetLiveEditing(WpfGrid target, bool value) => target.SetValue(LiveEditingProperty, value);

    /// <summary>Identifies the gap between rows and columns.</summary>
    public static readonly DependencyProperty SpacingProperty =
        DependencyProperty.RegisterAttached("Spacing", typeof(string), typeof(Grid));

    /// <summary>Gets the gap between rows and columns.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfGrid))]
    public static string? GetSpacing(WpfGrid target) => (string?)target.GetValue(SpacingProperty);

    /// <summary>Sets the gap between rows and columns.</summary>
    public static void SetSpacing(WpfGrid target, string? value) => target.SetValue(SpacingProperty, value);

    /// <summary>Identifies the width below which children stack vertically.</summary>
    public static readonly DependencyProperty StackBelowProperty =
        DependencyProperty.RegisterAttached("StackBelow", typeof(double), typeof(Grid));

    /// <summary>Gets the width below which children stack vertically.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfGrid))]
    public static double GetStackBelow(WpfGrid target) => (double)target.GetValue(StackBelowProperty);

    /// <summary>Sets the width below which children stack vertically.</summary>
    public static void SetStackBelow(WpfGrid target, double value) => target.SetValue(StackBelowProperty, value);

    /// <summary>Identifies automatic row-major placement using Auto heights.</summary>
    public static readonly DependencyProperty AutoRowsProperty =
        DependencyProperty.RegisterAttached("AutoRows", typeof(string), typeof(Grid));

    /// <summary>Gets automatic row-major placement using Auto heights.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfGrid))]
    public static string? GetAutoRows(WpfGrid target) => (string?)target.GetValue(AutoRowsProperty);

    /// <summary>Sets automatic row-major placement using Auto heights.</summary>
    public static void SetAutoRows(WpfGrid target, string? value) => target.SetValue(AutoRowsProperty, value);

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
