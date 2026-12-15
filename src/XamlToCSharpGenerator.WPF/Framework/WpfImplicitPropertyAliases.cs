using System.Collections.Generic;

namespace XamlToCSharpGenerator.WPF.Framework;

// The MSBuild selector and the compiler must agree on the supported bare names.
internal static class WpfImplicitPropertyAliases
{
    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["Virtualize"] = "Items.Virtualize",
        ["EmptyText"] = "Items.EmptyText",
        ["ShowBusy"] = "Button.ShowBusy",
        ["InheritDataContext"] = "ContextMenu.InheritDataContext",
        ["Spacing"] = "StackPanel.Spacing",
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
        ["ScrollToSelection"] = "ListBox.ScrollToSelection",
        ["DoubleClick"] = "ListBox.DoubleClick",
        ["RowDoubleClick"] = "DataGrid.RowDoubleClick"
    };

    // Leave Style metadata and qualified attached properties to the WPF parser.
    internal static bool IsStyleSetter(string name) =>
        name is not ("TargetType" or "BasedOn" or "Resources" or "Setters" or "Triggers" or "IsSealed" or "Dispatcher") &&
        name.IndexOf('.') < 0;

    internal static bool IsGridPlacement(string name) => name is "Cell" or "Row" or "Column";

    internal static bool MatchesOwner(string name, string owner, string? element) => owner switch
    {
        "Items" when name == "Virtualize" => element is "ListBox" or "ListView" or "DataGrid",
        "Items" => element is "ItemsControl" or "ListBox" or "ListView" or "DataGrid" or "TreeView",
        _ => owner == element
    };

    internal static IEnumerable<string> Names => Aliases.Keys;

    // The editor and the migration preview must offer the same spelling.
    internal static string? GetAlias(string canonicalName)
    {
        foreach (var alias in Aliases)
            if (alias.Value == canonicalName) return alias.Key;
        return null;
    }

    internal static string? GetCanonicalName(string name) => Aliases.TryGetValue(name, out var property) ? property : null;
    internal static string? GetOwner(string name) => GetCanonicalName(name) is { } property
        ? property.Substring(0, property.IndexOf('.')) : null;
}
