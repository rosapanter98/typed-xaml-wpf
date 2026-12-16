using System.Windows;
using Target = System.Windows.Controls.TextBox;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Stores TextBox options for the XAML editor without running the behavior.</summary>
public static class TextBox
{
    /// <summary>Identifies whether to mark the labeled field as required without adding a validation rule.</summary>
    public static readonly DependencyProperty RequiredProperty =
        DependencyProperty.RegisterAttached("Required", typeof(bool), typeof(TextBox));

    /// <summary>Gets whether to mark the labeled field as required without adding a validation rule.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetRequired(Target target) => (bool)target.GetValue(RequiredProperty);

    /// <summary>Sets whether to mark the labeled field as required without adding a validation rule.</summary>
    public static void SetRequired(Target target, bool value) => target.SetValue(RequiredProperty, value);

    /// <summary>Identifies whether to display the current validation error.</summary>
    public static readonly DependencyProperty ShowValidationProperty =
        DependencyProperty.RegisterAttached("ShowValidation", typeof(bool), typeof(TextBox));

    /// <summary>Gets whether to display the current validation error.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetShowValidation(Target target) => (bool)target.GetValue(ShowValidationProperty);

    /// <summary>Sets whether to display the current validation error.</summary>
    public static void SetShowValidation(Target target, bool value) => target.SetValue(ShowValidationProperty, value);

    /// <summary>Identifies the associated field label and access key.</summary>
    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.RegisterAttached("Label", typeof(string), typeof(TextBox));

    /// <summary>Gets the associated field label and access key.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static string? GetLabel(Target target) => (string?)target.GetValue(LabelProperty);

    /// <summary>Sets the associated field label and access key.</summary>
    public static void SetLabel(Target target, string? value) => target.SetValue(LabelProperty, value);

    /// <summary>Identifies the option to clear an editable field.</summary>
    public static readonly DependencyProperty ClearButtonProperty =
        DependencyProperty.RegisterAttached("ClearButton", typeof(bool), typeof(TextBox));

    /// <summary>Gets the option to clear an editable field.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetClearButton(Target target) => (bool)target.GetValue(ClearButtonProperty);

    /// <summary>Stores the option to clear an editable field for the editor.</summary>
    public static void SetClearButton(Target target, bool value) => target.SetValue(ClearButtonProperty, value);

    /// <summary>Identifies the command invoked by Enter in a single-line field.</summary>
    public static readonly DependencyProperty SubmitProperty =
        DependencyProperty.RegisterAttached("Submit", typeof(System.Windows.Input.ICommand), typeof(TextBox));

    /// <summary>Gets the command invoked by Enter in a single-line field.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static System.Windows.Input.ICommand? GetSubmit(Target target) => (System.Windows.Input.ICommand?)target.GetValue(SubmitProperty);

    /// <summary>Stores the command invoked by Enter in a single-line field for the editor.</summary>
    public static void SetSubmit(Target target, System.Windows.Input.ICommand? value) => target.SetValue(SubmitProperty, value);

    /// <summary>Identifies the hint shown when the text is empty.</summary>
    public static readonly DependencyProperty PlaceholderProperty =
        DependencyProperty.RegisterAttached("Placeholder", typeof(string), typeof(TextBox));

    /// <summary>Gets the hint shown when the text is empty.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static string? GetPlaceholder(Target target) => (string?)target.GetValue(PlaceholderProperty);

    /// <summary>Sets the hint shown when the text is empty.</summary>
    public static void SetPlaceholder(Target target, string? value) => target.SetValue(PlaceholderProperty, value);

    /// <summary>Identifies the option to select the text when keyboard focus arrives.</summary>
    public static readonly DependencyProperty SelectAllOnFocusProperty =
        DependencyProperty.RegisterAttached("SelectAllOnFocus", typeof(bool), typeof(TextBox));

    /// <summary>Gets the option to select the text when keyboard focus arrives.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static bool GetSelectAllOnFocus(Target target) => (bool)target.GetValue(SelectAllOnFocusProperty);

    /// <summary>Sets the option to select the text when keyboard focus arrives.</summary>
    public static void SetSelectAllOnFocus(Target target, bool value) => target.SetValue(SelectAllOnFocusProperty, value);
}
