using System.Collections.Generic;

namespace TypedXaml.Wpf.Core.Framework;

// The MSBuild selector and the compiler must agree on the supported bare names.
internal static class WpfImplicitPropertyAliases
{
    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["DetailOf"] = "ContentControl.DetailOf",
        ["Phase"] = "Image.Phase",
        ["Virtualize"] = "Items.Virtualize",
        ["Search"] = "Items.Search",
        ["SearchMembers"] = "Items.SearchMembers",
        ["SortBy"] = "Items.SortBy",
        ["GroupBy"] = "Items.GroupBy",
        ["Filter"] = "Items.Filter",
        ["LiveSorting"] = "Items.LiveSorting",
        ["LiveGrouping"] = "Items.LiveGrouping",
        ["LiveFiltering"] = "Items.LiveFiltering",
        ["Loading"] = "Items.Loading",
        ["LoadingText"] = "Items.LoadingText",
        ["EmptyText"] = "Items.EmptyText",
        ["ShowBusy"] = "Button.ShowBusy",
        ["InheritDataContext"] = "ContextMenu.InheritDataContext",
        ["Spacing"] = "StackPanel.Spacing",
        ["AutoRows"] = "Grid.AutoRows",
        ["StackBelow"] = "Grid.StackBelow",
        ["MinColumnWidth"] = "Grid.MinColumnWidth",
        ["LabelPosition"] = "Grid.LabelPosition",
        ["LiveEditing"] = "Grid.LiveEditing",
        ["Required"] = "TextBox.Required",
        ["ValidationSummary"] = "Form.ValidationSummary",
        ["FocusFirstError"] = "Button.FocusFirstError",
        ["ShowShortcut"] = "Button.ShowShortcut",
        ["Label"] = "TextBox.Label",
        ["ShowValidation"] = "TextBox.ShowValidation",
        ["Shortcut"] = "Button.Shortcut",
        ["RowSpacing"] = "Grid.RowSpacing",
        ["ColumnSpacing"] = "Grid.ColumnSpacing",
        ["Rows"] = "Grid.Rows",
        ["Columns"] = "Grid.Columns",
        ["Row"] = "Grid.Row",
        ["Column"] = "Grid.Column",
        ["Cell"] = "Grid.Cell",
        ["For"] = "Label.For",
        ["Placeholder"] = "TextBox.Placeholder",
        ["SelectAllOnFocus"] = "TextBox.SelectAllOnFocus",
        ["Submit"] = "TextBox.Submit",
        ["ClearButton"] = "TextBox.ClearButton",
        ["AutoToolTip"] = "TextBlock.AutoToolTip",
        ["AutoScroll"] = "ScrollViewer.AutoScroll",
        ["Searchable"] = "ComboBox.Searchable",
        ["Selectable"] = "TextBlock.Selectable",
        ["RememberPlacement"] = "Window.RememberPlacement",
        ["RememberLayout"] = "DataGrid.RememberLayout",
        ["CoalesceWheel"] = "DataGrid.CoalesceWheel",
        ["SearchMode"] = "DataGrid.SearchMode",
        ["FilterHeaders"] = "DataGrid.FilterHeaders",
        ["FilterHeaderDelay"] = "DataGrid.FilterHeaderDelay",
        ["DeferFilterRefresh"] = "DataGrid.DeferFilterRefresh",
        ["ScrollToSelection"] = "ListBox.ScrollToSelection",
        ["DoubleClick"] = "ListBox.DoubleClick",
        ["RowDoubleClick"] = "DataGrid.RowDoubleClick"
    };

    // Leave Style metadata and qualified attached properties to the WPF parser.
    internal static bool IsStyleSetter(string name) =>
        name is not ("TargetType" or "BasedOn" or "Resources" or "Setters" or "Triggers" or "IsSealed" or "Dispatcher") &&
        name.IndexOf('.') < 0;

    internal static readonly string[] OptionalNames =
        { "HideBelow", "Loading", "LoadingText", "Error", "RetryCommand", "Prefix", "Suffix", "Icon", "Hint", "Variant", "Size" };

    internal static string? OptionalControlProperty(string name, string? control) => name switch
    {
        "Prefix" or "Suffix" or "Icon" or "Hint" when control == "TextBox" => "Input." + name,
        "Variant" or "Size" or "Icon" when control == "Button" => "ButtonStyle." + name,
        "HideBelow" => "Layout.HideBelow",
        "Loading" or "LoadingText" or "Error" or "RetryCommand" when control == "Grid" => "State." + name,
        _ => null
    };

    internal static bool IsGridPlacement(string name) => name is "Cell" or "Row" or "Column";

    internal static bool MatchesOwner(string name, string owner, string? element) => owner switch
    {
        "Items" when name is "Virtualize" or "Search" or "SearchMembers" or "SortBy" or "GroupBy" or "Filter"
            or "LiveSorting" or "LiveGrouping" or "LiveFiltering" or "Loading" or "LoadingText" => element is "ListBox" or "ListView" or "DataGrid",
        "Items" => element is "ItemsControl" or "ListBox" or "ListView" or "DataGrid" or "TreeView",
        "Scope" => element is "Window" or "UserControl",
        "Form" => element == "ItemsControl",
        _ => owner == element
    };

    internal static IEnumerable<string> Names => Aliases.Keys;

    // The editor and the migration preview must offer the same spelling.
    internal static string? GetAlias(string canonicalName)
    {
        var dot = canonicalName.IndexOf('.');
        if (dot > 0)
        {
            var name = canonicalName.Substring(dot + 1);
            if (canonicalName == "Scope.LiveEditing" || GetCanonicalName(name, canonicalName.Substring(0, dot)) == canonicalName)
                return name;
        }
        return null;
    }

    internal static string? GetCanonicalName(string name) => Aliases.TryGetValue(name, out var property) ? property : null;
    internal static string? GetCanonicalName(string name, string? element) =>
        name switch
        {
            "EmptyText" when element == "ContentControl" => "ContentControl.EmptyText",
            "Spacing" when element == "Grid" => "Grid.Spacing",
            "Spacing" when element == "WrapPanel" => "WrapPanel.Spacing",
            "LiveEditing" when element is "Window" or "UserControl" => "Scope.LiveEditing",
            "ShowValidation" when element == "DataGrid" => "DataGrid.ShowValidation",
            "Label" or "ShowValidation" or "Required" when element is "ComboBox" or "DatePicker" => element + "." + name,
            "Shortcut" when element == "MenuItem" => "MenuItem.Shortcut",
            _ => GetCanonicalName(name)
        };

    internal static string? GetOwner(string name, string? element = null) => GetCanonicalName(name, element) is { } property
        ? property.Substring(0, property.IndexOf('.')) : null;
}
