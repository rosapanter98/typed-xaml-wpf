using System.Windows;
using Target = System.Windows.Controls.ComboBox;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Describes ComboBox options to the XAML editor.</summary>
public static class ComboBox
{
    /// <summary>Identifies whether to mark the labeled field as required without adding a validation rule.</summary>
    public static readonly DependencyProperty RequiredProperty =
        DependencyProperty.RegisterAttached("Required", typeof(bool), typeof(ComboBox));

    /// <summary>Gets whether to mark the labeled field as required without adding a validation rule.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetRequired(Target target) => (bool)target.GetValue(RequiredProperty);

    /// <summary>Sets whether to mark the labeled field as required without adding a validation rule.</summary>
    public static void SetRequired(Target target, bool value) => target.SetValue(RequiredProperty, value);

    /// <summary>Identifies the associated field label and access key.</summary>
    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.RegisterAttached("Label", typeof(string), typeof(ComboBox));

    /// <summary>Gets the associated field label and access key.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static string? GetLabel(Target target) => (string?)target.GetValue(LabelProperty);

    /// <summary>Sets the associated field label and access key.</summary>
    public static void SetLabel(Target target, string? value) => target.SetValue(LabelProperty, value);

    /// <summary>Identifies whether to display the current validation error.</summary>
    public static readonly DependencyProperty ShowValidationProperty =
        DependencyProperty.RegisterAttached("ShowValidation", typeof(bool), typeof(ComboBox));

    /// <summary>Gets whether to display the current validation error.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetShowValidation(Target target) => (bool)target.GetValue(ShowValidationProperty);

    /// <summary>Sets whether to display the current validation error.</summary>
    public static void SetShowValidation(Target target, bool value) => target.SetValue(ShowValidationProperty, value);

    /// <summary>Identifies the option to filter the choices as the user types.</summary>
    public static readonly DependencyProperty SearchableProperty =
        DependencyProperty.RegisterAttached("Searchable", typeof(bool), typeof(ComboBox));

    /// <summary>Gets the option to filter choices locally.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetSearchable(Target target) => (bool)target.GetValue(SearchableProperty);

    /// <summary>Stores the search option for the editor.</summary>
    public static void SetSearchable(Target target, bool value) => target.SetValue(SearchableProperty, value);
}
