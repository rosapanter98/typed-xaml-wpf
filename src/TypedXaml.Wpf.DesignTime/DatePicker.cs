using System.Windows;
using Target = System.Windows.Controls.DatePicker;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Describes DatePicker options to the XAML editor.</summary>
public static class DatePicker
{
    /// <summary>Identifies whether to mark the labeled field as required without adding a validation rule.</summary>
    public static readonly DependencyProperty RequiredProperty =
        DependencyProperty.RegisterAttached("Required", typeof(bool), typeof(DatePicker));

    /// <summary>Gets whether to mark the labeled field as required without adding a validation rule.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetRequired(Target target) => (bool)target.GetValue(RequiredProperty);

    /// <summary>Sets whether to mark the labeled field as required without adding a validation rule.</summary>
    public static void SetRequired(Target target, bool value) => target.SetValue(RequiredProperty, value);

    /// <summary>Identifies the associated field label and access key.</summary>
    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.RegisterAttached("Label", typeof(string), typeof(DatePicker));

    /// <summary>Gets the associated field label and access key.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static string? GetLabel(Target target) => (string?)target.GetValue(LabelProperty);

    /// <summary>Sets the associated field label and access key.</summary>
    public static void SetLabel(Target target, string? value) => target.SetValue(LabelProperty, value);

    /// <summary>Identifies whether to display the current validation error.</summary>
    public static readonly DependencyProperty ShowValidationProperty =
        DependencyProperty.RegisterAttached("ShowValidation", typeof(bool), typeof(DatePicker));

    /// <summary>Gets whether to display the current validation error.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetShowValidation(Target target) => (bool)target.GetValue(ShowValidationProperty);

    /// <summary>Sets whether to display the current validation error.</summary>
    public static void SetShowValidation(Target target, bool value) => target.SetValue(ShowValidationProperty, value);
}
