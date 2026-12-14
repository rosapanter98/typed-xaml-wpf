using System.Windows;
using Target = System.Windows.Controls.TreeView;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Describes synchronized tree selection to the XAML editor.</summary>
public static class TreeView
{
    /// <summary>Identifies the item selected in a tree.</summary>
    public static readonly DependencyProperty SelectedItemProperty =
        DependencyProperty.RegisterAttached("SelectedItem", typeof(object), typeof(TreeView),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    /// <summary>Gets the selected item.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static object? GetSelectedItem(Target target) => target.GetValue(SelectedItemProperty);

    /// <summary>Stores the selected item for the editor.</summary>
    public static void SetSelectedItem(Target target, object? value) => target.SetValue(SelectedItemProperty, value);
}
