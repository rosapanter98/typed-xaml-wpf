using System.Windows;
using Target = System.Windows.Controls.ListBox;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Describes multiple selection to the XAML editor.</summary>
public static class ListBox
{
    /// <summary>Identifies the option to reveal the selected item.</summary>
    public static readonly DependencyProperty ScrollToSelectionProperty =
        DependencyProperty.RegisterAttached("ScrollToSelection", typeof(bool), typeof(ListBox));

    /// <summary>Gets the option to reveal the selected item.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetScrollToSelection(Target target) => (bool)target.GetValue(ScrollToSelectionProperty);

    /// <summary>Stores the option to reveal the selected item for the editor.</summary>
    public static void SetScrollToSelection(Target target, bool value) => target.SetValue(ScrollToSelectionProperty, value);

    /// <summary>Identifies the command receiving the double-clicked item.</summary>
    public static readonly DependencyProperty DoubleClickProperty =
        DependencyProperty.RegisterAttached("DoubleClick", typeof(System.Windows.Input.ICommand), typeof(ListBox));

    /// <summary>Gets the command receiving the double-clicked item.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static System.Windows.Input.ICommand? GetDoubleClick(Target target) => (System.Windows.Input.ICommand?)target.GetValue(DoubleClickProperty);

    /// <summary>Stores the command receiving the double-clicked item for the editor.</summary>
    public static void SetDoubleClick(Target target, System.Windows.Input.ICommand? value) => target.SetValue(DoubleClickProperty, value);

    /// <summary>Identifies the mutable collection of selected rows.</summary>
    public static readonly DependencyProperty SelectedItemsProperty =
        DependencyProperty.RegisterAttached("SelectedItems", typeof(System.Collections.IList), typeof(ListBox));

    /// <summary>Gets the mutable collection of selected rows.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static System.Collections.IList? GetSelectedItems(Target target) => (System.Collections.IList?)target.GetValue(SelectedItemsProperty);

    /// <summary>Stores the mutable collection of selected rows for the editor.</summary>
    public static void SetSelectedItems(Target target, System.Collections.IList? value) => target.SetValue(SelectedItemsProperty, value);
}
