using System.Windows;
using Target = System.Windows.Controls.ComboBox;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Describes ComboBox options to the XAML editor.</summary>
public static class ComboBox
{
    /// <summary>Identifies the option to filter the choices as the user types.</summary>
    public static readonly DependencyProperty SearchableProperty =
        DependencyProperty.RegisterAttached("Searchable", typeof(bool), typeof(ComboBox));

    /// <summary>Gets the option to filter choices locally.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetSearchable(Target target) => (bool)target.GetValue(SearchableProperty);

    /// <summary>Stores the search option for the editor.</summary>
    public static void SetSearchable(Target target, bool value) => target.SetValue(SearchableProperty, value);
}
