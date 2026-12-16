using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace TypedXaml.Wpf.Controls;

/// <summary>Displays the enclosing Form's errors. Activate a field error to return to the editor.</summary>
[TemplatedControl]
public sealed partial class ValidationSummary : ItemsControl
{
    public ValidationSummary() => AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(Navigate));

    private void Navigate(object sender, RoutedEventArgs args)
    {
        if (args.OriginalSource is FrameworkElement { DataContext: FormError error } &&
            Form.Owner(this)?.FocusError(error) == true)
            args.Handled = true;
    }
}
