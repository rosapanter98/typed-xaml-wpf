using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace TypedXaml.Wpf.Controls;

/// <summary>Opt-in behaviors for stock WPF <see cref="DataGrid"/> controls.</summary>
public static class DataGridBehaviors
{
    public static readonly DependencyProperty ColumnChooserProperty = DependencyProperty.RegisterAttached(
        "ColumnChooser", typeof(bool), typeof(DataGridBehaviors),
        new PropertyMetadata(false, OnColumnChooserChanged));

    public static bool GetColumnChooser(DataGrid grid) => (bool)grid.GetValue(ColumnChooserProperty);
    public static void SetColumnChooser(DataGrid grid, bool value) => grid.SetValue(ColumnChooserProperty, value);

    private static void OnColumnChooserChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid) return;
        grid.ContextMenuOpening -= OnContextMenuOpening;
        if ((bool)e.NewValue)
            grid.ContextMenuOpening += OnContextMenuOpening;
    }

    private static void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not DataGrid grid) return;
        if (FindAncestor<DataGridColumnHeader>(e.OriginalSource as DependencyObject) is not { } header) return;

        var menu = BuildColumnChooserMenu(grid);
        if (menu.Items.Count == 0) return;

        menu.PlacementTarget = header;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(header.ContextMenu, menu))
                header.ClearValue(FrameworkElement.ContextMenuProperty);
        };
        header.ContextMenu = menu;
        menu.IsOpen = true;
        e.Handled = true;
    }

    internal static ContextMenu BuildColumnChooserMenu(DataGrid grid)
    {
        var menu = new ContextMenu();
        var namedColumns = grid.Columns.Where(c => !string.IsNullOrWhiteSpace(c.Header?.ToString())).ToList();
        var visibleCount = namedColumns.Count(c => c.Visibility == Visibility.Visible);

        foreach (var column in namedColumns)
        {
            var title = column.Header!.ToString();
            var isVisible = column.Visibility == Visibility.Visible;
            var item = new MenuItem
            {
                // A single underscore would mark an access key.
                Header = title!.Replace("_", "__"),
                IsCheckable = true,
                IsChecked = isVisible,
                IsEnabled = !isVisible || visibleCount > 1
            };
            var captured = column;
            item.Click += (_, _) =>
            {
                var currentlyVisible = captured.Visibility == Visibility.Visible;
                if (currentlyVisible && namedColumns.Count(c => c.Visibility == Visibility.Visible) <= 1)
                    return;
                captured.SetCurrentValue(DataGridColumn.VisibilityProperty, currentlyVisible ? Visibility.Collapsed : Visibility.Visible);
            };
            menu.Items.Add(item);
        }

        if (menu.Items.Count > 0 && visibleCount < namedColumns.Count)
        {
            menu.Items.Add(new Separator());
            var reset = new MenuItem { Header = "Show all columns" };
            reset.Click += (_, _) =>
            {
                foreach (var column in namedColumns)
                    column.SetCurrentValue(DataGridColumn.VisibilityProperty, Visibility.Visible);
            };
            menu.Items.Add(reset);
        }
        return menu;
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match) return match;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : current is ContentElement content
                    ? ContentOperations.GetParent(content) ?? LogicalTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }
}
