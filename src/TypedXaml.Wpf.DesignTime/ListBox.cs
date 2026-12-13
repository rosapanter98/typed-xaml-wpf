using System.Windows;
using Target = System.Windows.Controls.ListBox;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Describes multiple selection to the XAML editor.</summary>
public static class ListBox
{
    /// <summary>Identifies the mutable collection of selected rows.</summary>
    public static readonly DependencyProperty SelectedItemsProperty =
        DependencyProperty.RegisterAttached("SelectedItems", typeof(System.Collections.IList), typeof(ListBox));

    /// <summary>Gets the mutable collection of selected rows.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static System.Collections.IList? GetSelectedItems(Target target) => (System.Collections.IList?)target.GetValue(SelectedItemsProperty);

    /// <summary>Stores the mutable collection of selected rows for the editor.</summary>
    public static void SetSelectedItems(Target target, System.Collections.IList? value) => target.SetValue(SelectedItemsProperty, value);
}
