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
