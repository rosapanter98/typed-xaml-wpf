using System.Windows;
using WpfDataGrid = System.Windows.Controls.DataGrid;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Describes the row type and read-only column list to the XAML editor.</summary>
public static class DataGrid
{
    /// <summary>Identifies the command receiving the double-clicked row.</summary>
    public static readonly DependencyProperty RowDoubleClickProperty =
        DependencyProperty.RegisterAttached("RowDoubleClick", typeof(System.Windows.Input.ICommand), typeof(DataGrid));

    /// <summary>Gets the command receiving the double-clicked row.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfDataGrid))]
    public static System.Windows.Input.ICommand? GetRowDoubleClick(WpfDataGrid target) => (System.Windows.Input.ICommand?)target.GetValue(RowDoubleClickProperty);

    /// <summary>Stores the command receiving the double-clicked row for the editor.</summary>
    public static void SetRowDoubleClick(WpfDataGrid target, System.Windows.Input.ICommand? value) => target.SetValue(RowDoubleClickProperty, value);

    /// <summary>Identifies the mutable collection of selected rows.</summary>
    public static readonly DependencyProperty SelectedItemsProperty =
        DependencyProperty.RegisterAttached("SelectedItems", typeof(System.Collections.IList), typeof(DataGrid));

    /// <summary>Gets the mutable collection of selected rows.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfDataGrid))]
    public static System.Collections.IList? GetSelectedItems(WpfDataGrid target) => (System.Collections.IList?)target.GetValue(SelectedItemsProperty);

    /// <summary>Stores the mutable collection of selected rows for the editor.</summary>
    public static void SetSelectedItems(WpfDataGrid target, System.Collections.IList? value) => target.SetValue(SelectedItemsProperty, value);

    /// <summary>Identifies the literal row type used to check column bindings.</summary>
    public static readonly DependencyProperty RowTypeProperty =
        DependencyProperty.RegisterAttached("RowType", typeof(string), typeof(DataGrid));

    /// <summary>Gets the design-time row type token.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfDataGrid))]
    public static string? GetRowType(WpfDataGrid grid) => (string?)grid.GetValue(RowTypeProperty);

    /// <summary>Stores the design-time row type token.</summary>
    public static void SetRowType(WpfDataGrid grid, string? value) => grid.SetValue(RowTypeProperty, value);

    /// <summary>Identifies the selected row properties.</summary>
    public static readonly DependencyProperty ColumnsProperty =
        DependencyProperty.RegisterAttached("Columns", typeof(string), typeof(DataGrid));

    /// <summary>Gets the comma-separated row property names.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfDataGrid))]
    public static string? GetColumns(WpfDataGrid grid) => (string?)grid.GetValue(ColumnsProperty);

    /// <summary>Stores the list for the editor without constructing columns.</summary>
    public static void SetColumns(WpfDataGrid grid, string? value) => grid.SetValue(ColumnsProperty, value);
}
