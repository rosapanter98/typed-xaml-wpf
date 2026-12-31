using System.Windows;
using WpfDataGrid = System.Windows.Controls.DataGrid;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Describes the row type and read-only column list to the XAML editor.</summary>
public static class DataGrid
{
    /// <summary>Identifies how Search handles matches. Filter is the default. Find reveals matches in the current view.</summary>
    public static readonly DependencyProperty SearchModeProperty =
        DependencyProperty.RegisterAttached("SearchMode", typeof(string), typeof(DataGrid), new PropertyMetadata("Filter"));

    /// <summary>Gets the requested search mode.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfDataGrid))]
    public static string GetSearchMode(WpfDataGrid grid) => (string)grid.GetValue(SearchModeProperty);

    /// <summary>Stores the search mode for the editor.</summary>
    public static void SetSearchMode(WpfDataGrid grid, string value) => grid.SetValue(SearchModeProperty, value);

    /// <summary>Identifies grids that show filter editors on eligible compact columns.</summary>
    public static readonly DependencyProperty FilterHeadersProperty =
        DependencyProperty.RegisterAttached("FilterHeaders", typeof(bool), typeof(DataGrid));

    /// <summary>Gets whether this grid requests filter headers.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfDataGrid))]
    public static bool GetFilterHeaders(WpfDataGrid grid) => (bool)grid.GetValue(FilterHeadersProperty);

    /// <summary>Stores the filter header option for the editor.</summary>
    public static void SetFilterHeaders(WpfDataGrid grid, bool value) => grid.SetValue(FilterHeadersProperty, value);

    /// <summary>Identifies the delay in milliseconds after typing in generated text filter headers.</summary>
    public static readonly DependencyProperty FilterHeaderDelayProperty =
        DependencyProperty.RegisterAttached("FilterHeaderDelay", typeof(int), typeof(DataGrid));

    /// <summary>Gets the requested text filter delay, or zero to filter immediately.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfDataGrid))]
    public static int GetFilterHeaderDelay(WpfDataGrid grid) => (int)grid.GetValue(FilterHeaderDelayProperty);

    /// <summary>Stores the text filter delay for the editor.</summary>
    public static void SetFilterHeaderDelay(WpfDataGrid grid, int value) => grid.SetValue(FilterHeaderDelayProperty, value);

    /// <summary>Identifies grids that apply multiple filter changes in one dispatcher turn.</summary>
    public static readonly DependencyProperty DeferFilterRefreshProperty =
        DependencyProperty.RegisterAttached("DeferFilterRefresh", typeof(bool), typeof(DataGrid));

    /// <summary>Gets whether the grid requests deferred filtering.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfDataGrid))]
    public static bool GetDeferFilterRefresh(WpfDataGrid grid) => (bool)grid.GetValue(DeferFilterRefreshProperty);

    /// <summary>Stores the refresh option for the editor.</summary>
    public static void SetDeferFilterRefresh(WpfDataGrid grid, bool value) => grid.SetValue(DeferFilterRefreshProperty, value);

    /// <summary>Identifies grids that expose validation messages on generated cell editors.</summary>
    public static readonly DependencyProperty ShowValidationProperty =
        DependencyProperty.RegisterAttached("ShowValidation", typeof(bool), typeof(DataGrid));

    /// <summary>Gets whether generated editors expose validation messages.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfDataGrid))]
    public static bool GetShowValidation(WpfDataGrid grid) => (bool)grid.GetValue(ShowValidationProperty);

    /// <summary>Stores the error presentation option for the editor.</summary>
    public static void SetShowValidation(WpfDataGrid grid, bool value) => grid.SetValue(ShowValidationProperty, value);

    /// <summary>Identifies a grid whose column widths, order and visibility are saved for this user.</summary>
    public static readonly DependencyProperty RememberLayoutProperty =
        DependencyProperty.RegisterAttached("RememberLayout", typeof(string), typeof(DataGrid));

    /// <summary>Gets the stable key for this grid layout.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfDataGrid))]
    public static string? GetRememberLayout(WpfDataGrid grid) => (string?)grid.GetValue(RememberLayoutProperty);

    /// <summary>Stores the layout key for the editor.</summary>
    public static void SetRememberLayout(WpfDataGrid grid, string? value) => grid.SetValue(RememberLayoutProperty, value);

    /// <summary>Identifies the option for combining rapid wheel input.</summary>
    public static readonly DependencyProperty CoalesceWheelProperty =
        DependencyProperty.RegisterAttached("CoalesceWheel", typeof(bool), typeof(DataGrid));

    /// <summary>Gets the wheel option for the editor.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfDataGrid))]
    public static bool GetCoalesceWheel(WpfDataGrid grid) => (bool)grid.GetValue(CoalesceWheelProperty);

    /// <summary>Stores the wheel option for the editor.</summary>
    public static void SetCoalesceWheel(WpfDataGrid grid, bool value) => grid.SetValue(CoalesceWheelProperty, value);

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
