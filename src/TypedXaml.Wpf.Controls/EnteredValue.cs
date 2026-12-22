using System.Windows;

namespace TypedXaml.Wpf.Controls;

internal static class EnteredValue
{
    // WPF treats SetCurrentValue as a coercion. The next change to a limit coerces again from the value
    // underneath, which would discard what the user entered. A bound property still has to update its source.
    internal static void SetEntered(this DependencyObject target, DependencyProperty property, object? value)
    {
        if (DependencyPropertyHelper.GetValueSource(target, property).IsExpression) target.SetCurrentValue(property, value);
        else target.SetValue(property, value);
    }
}
