using System.Windows;
using System.Windows.Controls;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Stores the text editing policy for a form without applying it in the designer.</summary>
public static class Form
{
    /// <summary>Identifies the name of the form whose validation errors are listed.</summary>
    public static readonly DependencyProperty ValidationSummaryProperty =
        DependencyProperty.RegisterAttached("ValidationSummary", typeof(string), typeof(Form));

    /// <summary>Gets the name of the form whose validation errors are listed.</summary>
    [AttachedPropertyBrowsableForType(typeof(ItemsControl))]
    public static string? GetValidationSummary(ItemsControl target) => (string?)target.GetValue(ValidationSummaryProperty);

    /// <summary>Sets the name of the form whose validation errors are listed.</summary>
    public static void SetValidationSummary(ItemsControl target, string? value) => target.SetValue(ValidationSummaryProperty, value);

    /// <summary>Identifies the inherited text editing option.</summary>
    public static readonly DependencyProperty IsTextReadOnlyProperty =
        DependencyProperty.RegisterAttached("IsTextReadOnly", typeof(bool), typeof(Form));

    /// <summary>Gets the editor's stored option.</summary>
    [AttachedPropertyBrowsableForType(typeof(Panel))]
    [AttachedPropertyBrowsableForType(typeof(Border))]
    [AttachedPropertyBrowsableForType(typeof(GroupBox))]
    [AttachedPropertyBrowsableForType(typeof(UserControl))]
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Window))]
    public static bool GetIsTextReadOnly(FrameworkElement element) => (bool)element.GetValue(IsTextReadOnlyProperty);

    /// <summary>Stores the option for the editor.</summary>
    public static void SetIsTextReadOnly(FrameworkElement element, bool value) => element.SetValue(IsTextReadOnlyProperty, value);

    /// <summary>Identifies the automatic dirty-tracking state for a form container.</summary>
    public static readonly DependencyProperty IsDirtyProperty =
        DependencyProperty.RegisterAttached("IsDirty", typeof(bool), typeof(Form));

    /// <summary>Gets whether any tracked editor in the form has been modified.</summary>
    [AttachedPropertyBrowsableForType(typeof(Panel))]
    [AttachedPropertyBrowsableForType(typeof(Border))]
    [AttachedPropertyBrowsableForType(typeof(GroupBox))]
    [AttachedPropertyBrowsableForType(typeof(ScrollViewer))]
    [AttachedPropertyBrowsableForType(typeof(UserControl))]
    [AttachedPropertyBrowsableForType(typeof(System.Windows.Window))]
    public static bool GetIsDirty(FrameworkElement element) => (bool)element.GetValue(IsDirtyProperty);

    /// <summary>Sets the dirty state for the form container.</summary>
    public static void SetIsDirty(FrameworkElement element, bool value) => element.SetValue(IsDirtyProperty, value);
}
