using System.Windows;
using Target = System.Windows.Controls.ItemsControl;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Stores ItemsControl options for the XAML editor without running the behavior.</summary>
public static class Items
{
    /// <summary>Identifies the template displayed while the collection is empty.</summary>
    public static readonly DependencyProperty EmptyTemplateProperty =
        DependencyProperty.RegisterAttached("EmptyTemplate", typeof(DataTemplate), typeof(Items));

    /// <summary>Gets the template displayed while the collection is empty.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static DataTemplate? GetEmptyTemplate(Target target) => (DataTemplate?)target.GetValue(EmptyTemplateProperty);

    /// <summary>Sets the template displayed while the collection is empty.</summary>
    public static void SetEmptyTemplate(Target target, DataTemplate? value) => target.SetValue(EmptyTemplateProperty, value);
}
