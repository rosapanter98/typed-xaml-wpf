namespace XamlToCSharpGenerator.WPF.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private const string RowActions = """
            private static void OnRowActionChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target is global::System.Windows.Controls.ItemsControl control) ||
                    global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(control)) return;
                control.PreviewMouseDoubleClick -= InvokeRowAction;
                if (args.NewValue != null) control.PreviewMouseDoubleClick += InvokeRowAction;
            }

            private static void InvokeRowAction(object sender, global::System.Windows.Input.MouseButtonEventArgs args)
            {
                if (args.Handled || args.ChangedButton != global::System.Windows.Input.MouseButton.Left ||
                    !(sender is global::System.Windows.Controls.ItemsControl control) || !control.IsEnabled ||
                    !(args.OriginalSource is global::System.Windows.DependencyObject hit)) return;

                // Walk from the hit, not SelectedItem. Template content, recycled rows and
                // a nested selector can all have a different data context from the control.
                while (hit != null && hit != control)
                {
                    if (hit is global::System.Windows.Controls.Primitives.ButtonBase ||
                        hit is global::System.Windows.Controls.Primitives.TextBoxBase ||
                        hit is global::System.Windows.Controls.Primitives.Selector ||
                        hit is global::System.Windows.Controls.PasswordBox ||
                        hit is global::System.Windows.Documents.Hyperlink ||
                        hit is global::System.Windows.Controls.Primitives.RangeBase ||
                        hit is global::System.Windows.Controls.DataGridCell cell && cell.IsEditing) return;
                    if (hit is global::System.Windows.Controls.ListBoxItem || hit is global::System.Windows.Controls.DataGridRow)
                    {
                        if (global::System.Windows.Controls.ItemsControl.ItemsControlFromItemContainer(hit) != control ||
                            !((global::System.Windows.UIElement)hit).IsEnabled ||
                            hit is global::System.Windows.Controls.DataGridRow row && row.IsEditing) return;
                        var item = control.ItemContainerGenerator.ItemFromContainer(hit);
                        if (item == null || item == global::System.Windows.DependencyProperty.UnsetValue ||
                            item == global::System.Windows.Data.CollectionView.NewItemPlaceholder) return;
                        var command = GetRowAction(control);
                        if (command is global::System.Windows.Input.RoutedCommand routed)
                        {
                            if (!routed.CanExecute(item, control)) return;
                            args.Handled = true;
                            routed.Execute(item, control);
                        }
                        else if (command != null && command.CanExecute(item))
                        {
                            args.Handled = true;
                            command.Execute(item);
                        }
                        return;
                    }
                    if (hit is global::System.Windows.ContentElement content)
                        hit = global::System.Windows.ContentOperations.GetParent(content) ??
                              (content as global::System.Windows.FrameworkContentElement)?.Parent;
                    else if (hit is global::System.Windows.Media.Visual || hit is global::System.Windows.Media.Media3D.Visual3D)
                        hit = global::System.Windows.Media.VisualTreeHelper.GetParent(hit);
                    else return;
                }
            }
        """;
}
