using System.Windows;
using Target = System.Windows.Controls.ItemsControl;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Stores ItemsControl options for the XAML editor without running the behavior.</summary>
public static class Items
{
    /// <summary>Identifies the stock WPF recycling and virtualization preset.</summary>
    public static readonly DependencyProperty VirtualizeProperty =
        DependencyProperty.RegisterAttached("Virtualize", typeof(bool), typeof(Items));

    /// <summary>Gets whether the preset is requested.</summary>
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.ListBox))]
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.DataGrid))]
    public static bool GetVirtualize(Target target) => (bool)target.GetValue(VirtualizeProperty);

    /// <summary>Sets whether to enable the preset at build time.</summary>
    public static void SetVirtualize(Target target, bool value) => target.SetValue(VirtualizeProperty, value);

    /// <summary>Text matched against the selected row properties.</summary>
    public static readonly DependencyProperty SearchProperty =
        DependencyProperty.RegisterAttached("Search", typeof(string), typeof(Items));

    /// <summary>Gets the Search setting.</summary>
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.ListBox))]
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.DataGrid))]
    public static string? GetSearch(Target target) => (string?)target.GetValue(SearchProperty);

    /// <summary>Sets the Search setting.</summary>
    public static void SetSearch(Target target, string? value) => target.SetValue(SearchProperty, value);

    /// <summary>Comma-separated row properties to search.</summary>
    public static readonly DependencyProperty SearchMembersProperty =
        DependencyProperty.RegisterAttached("SearchMembers", typeof(string), typeof(Items));

    /// <summary>Gets the SearchMembers setting.</summary>
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.ListBox))]
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.DataGrid))]
    public static string? GetSearchMembers(Target target) => (string?)target.GetValue(SearchMembersProperty);

    /// <summary>Sets the SearchMembers setting.</summary>
    public static void SetSearchMembers(Target target, string? value) => target.SetValue(SearchMembersProperty, value);

    /// <summary>Comma-separated row properties, each optionally followed by asc or desc.</summary>
    public static readonly DependencyProperty SortByProperty =
        DependencyProperty.RegisterAttached("SortBy", typeof(string), typeof(Items));

    /// <summary>Gets the SortBy setting.</summary>
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.ListBox))]
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.DataGrid))]
    public static string? GetSortBy(Target target) => (string?)target.GetValue(SortByProperty);

    /// <summary>Sets the SortBy setting.</summary>
    public static void SetSortBy(Target target, string? value) => target.SetValue(SortByProperty, value);

    /// <summary>Comma-separated row properties, from outermost to innermost group.</summary>
    public static readonly DependencyProperty GroupByProperty =
        DependencyProperty.RegisterAttached("GroupBy", typeof(string), typeof(Items));

    /// <summary>Gets the GroupBy setting.</summary>
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.ListBox))]
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.DataGrid))]
    public static string? GetGroupBy(Target target) => (string?)target.GetValue(GroupByProperty);

    /// <summary>Sets the GroupBy setting.</summary>
    public static void SetGroupBy(Target target, string? value) => target.SetValue(GroupByProperty, value);

    /// <summary>Boolean row property that determines which rows to include.</summary>
    public static readonly DependencyProperty FilterProperty =
        DependencyProperty.RegisterAttached("Filter", typeof(string), typeof(Items));

    /// <summary>Gets the Filter setting.</summary>
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.ListBox))]
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.DataGrid))]
    public static string? GetFilter(Target target) => (string?)target.GetValue(FilterProperty);

    /// <summary>Sets the Filter setting.</summary>
    public static void SetFilter(Target target, string? value) => target.SetValue(FilterProperty, value);

    /// <summary>Ask WPF to update sorting when row properties change.</summary>
    public static readonly DependencyProperty LiveSortingProperty =
        DependencyProperty.RegisterAttached("LiveSorting", typeof(bool), typeof(Items));

    /// <summary>Gets the LiveSorting setting.</summary>
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.ListBox))]
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.DataGrid))]
    public static bool GetLiveSorting(Target target) => (bool)target.GetValue(LiveSortingProperty);

    /// <summary>Sets the LiveSorting setting.</summary>
    public static void SetLiveSorting(Target target, bool value) => target.SetValue(LiveSortingProperty, value);

    /// <summary>Ask WPF to update grouping when row properties change.</summary>
    public static readonly DependencyProperty LiveGroupingProperty =
        DependencyProperty.RegisterAttached("LiveGrouping", typeof(bool), typeof(Items));

    /// <summary>Gets the LiveGrouping setting.</summary>
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.ListBox))]
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.DataGrid))]
    public static bool GetLiveGrouping(Target target) => (bool)target.GetValue(LiveGroupingProperty);

    /// <summary>Sets the LiveGrouping setting.</summary>
    public static void SetLiveGrouping(Target target, bool value) => target.SetValue(LiveGroupingProperty, value);

    /// <summary>Ask WPF to update filtering when row properties change.</summary>
    public static readonly DependencyProperty LiveFilteringProperty =
        DependencyProperty.RegisterAttached("LiveFiltering", typeof(bool), typeof(Items));

    /// <summary>Gets the LiveFiltering setting.</summary>
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.ListBox))]
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.DataGrid))]
    public static bool GetLiveFiltering(Target target) => (bool)target.GetValue(LiveFilteringProperty);

    /// <summary>Sets the LiveFiltering setting.</summary>
    public static void SetLiveFiltering(Target target, bool value) => target.SetValue(LiveFilteringProperty, value);

    /// <summary>Whether the list is loading.</summary>
    public static readonly DependencyProperty LoadingProperty =
        DependencyProperty.RegisterAttached("Loading", typeof(bool), typeof(Items));

    /// <summary>Gets the Loading setting.</summary>
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.ListBox))]
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.DataGrid))]
    public static bool GetLoading(Target target) => (bool)target.GetValue(LoadingProperty);

    /// <summary>Sets the Loading setting.</summary>
    public static void SetLoading(Target target, bool value) => target.SetValue(LoadingProperty, value);

    /// <summary>Message shown while loading the list.</summary>
    public static readonly DependencyProperty LoadingTextProperty =
        DependencyProperty.RegisterAttached("LoadingText", typeof(string), typeof(Items));

    /// <summary>Gets the LoadingText setting.</summary>
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.ListBox))]
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Controls.DataGrid))]
    public static string? GetLoadingText(Target target) => (string?)target.GetValue(LoadingTextProperty);

    /// <summary>Sets the LoadingText setting.</summary>
    public static void SetLoadingText(Target target, string? value) => target.SetValue(LoadingTextProperty, value);

    /// <summary>Identifies the message displayed while the collection is empty.</summary>
    public static readonly DependencyProperty EmptyTextProperty =
        DependencyProperty.RegisterAttached("EmptyText", typeof(string), typeof(Items));

    /// <summary>Gets the message displayed while the collection is empty.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static string? GetEmptyText(Target target) => (string?)target.GetValue(EmptyTextProperty);

    /// <summary>Sets the message displayed while the collection is empty.</summary>
    public static void SetEmptyText(Target target, string? value) => target.SetValue(EmptyTextProperty, value);

    /// <summary>Identifies the template displayed while the collection is empty.</summary>
    public static readonly DependencyProperty EmptyTemplateProperty =
        DependencyProperty.RegisterAttached("EmptyTemplate", typeof(DataTemplate), typeof(Items));

    /// <summary>Gets the template displayed while the collection is empty.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static DataTemplate? GetEmptyTemplate(Target target) => (DataTemplate?)target.GetValue(EmptyTemplateProperty);

    /// <summary>Sets the template displayed while the collection is empty.</summary>
    public static void SetEmptyTemplate(Target target, DataTemplate? value) => target.SetValue(EmptyTemplateProperty, value);
}
