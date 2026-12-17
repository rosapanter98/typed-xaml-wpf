namespace XamlToCSharpGenerator.WPF.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private const string AutoFitGrid = """

        private static void OnMinColumnWidthChanged(global::System.Windows.DependencyObject target, global::System.Windows.DependencyPropertyChangedEventArgs args)
        {
            ((global::System.Windows.Controls.Grid)target).Loaded += InitializeAutoFit;
        }

        private static void InitializeAutoFit(object sender, global::System.Windows.RoutedEventArgs args)
        {
            var grid = (global::System.Windows.Controls.Grid)sender;
            grid.Loaded -= InitializeAutoFit;
            var settings = GetMinColumnWidth(grid).Split(';');
            var culture = global::System.Globalization.CultureInfo.InvariantCulture;
            var minimum = double.Parse(settings[0], culture);
            var rowGap = double.Parse(settings[1], culture);
            var columnGap = double.Parse(settings[2], culture);
            // The compiler initially emits one Auto row per child.
            var columns = 1;
            void Resize()
            {
                var fit = (grid.ActualWidth + columnGap) / (minimum + columnGap);
                var next = (int)global::System.Math.Max(1, global::System.Math.Min(grid.Children.Count, fit));
                if (next == columns) return;
                columns = next;
                grid.ColumnDefinitions.Clear();
                grid.RowDefinitions.Clear();
                for (var column = 0; column < columns; column++)
                {
                    if (column > 0 && columnGap > 0)
                        grid.ColumnDefinitions.Add(new global::System.Windows.Controls.ColumnDefinition { Width = new global::System.Windows.GridLength(columnGap) });
                    grid.ColumnDefinitions.Add(new global::System.Windows.Controls.ColumnDefinition());
                }
                for (var i = 0; i < grid.Children.Count; i++)
                {
                    if (i % columns == 0)
                    {
                        if (i > 0 && rowGap > 0)
                            grid.RowDefinitions.Add(new global::System.Windows.Controls.RowDefinition { Height = new global::System.Windows.GridLength(rowGap) });
                        grid.RowDefinitions.Add(new global::System.Windows.Controls.RowDefinition { Height = global::System.Windows.GridLength.Auto });
                    }
                    global::System.Windows.Controls.Grid.SetRow(grid.Children[i], grid.RowDefinitions.Count - 1);
                    global::System.Windows.Controls.Grid.SetColumn(grid.Children[i], i % columns * (columnGap > 0 ? 2 : 1));
                }
            }
            grid.SizeChanged += (s, e) => { if (e.WidthChanged) Resize(); };
            Resize();
        }
    """;

    private const string ResponsiveGrid = """

        private static void OnStackBelowChanged(global::System.Windows.DependencyObject target, global::System.Windows.DependencyPropertyChangedEventArgs args)
        {
            var grid = (global::System.Windows.Controls.Grid)target;
            grid.Loaded += InitializeGrid;
        }

        private static void InitializeGrid(object sender, global::System.Windows.RoutedEventArgs args)
        {
            var grid = (global::System.Windows.Controls.Grid)sender;
            grid.Loaded -= InitializeGrid;
            var settings = GetStackBelow(grid).Split(';');
            var culture = global::System.Globalization.CultureInfo.InvariantCulture;
            var threshold = double.Parse(settings[0], culture);
            var gap = double.Parse(settings[1], culture);
            var columns = global::System.Linq.Enumerable.ToArray(grid.ColumnDefinitions);
            var rows = global::System.Linq.Enumerable.ToArray(grid.RowDefinitions);
            var positions = new global::System.Collections.Generic.Dictionary<global::System.Windows.UIElement, global::System.Tuple<int, int>>();
            foreach (global::System.Windows.UIElement child in grid.Children)
                positions.Add(child, global::System.Tuple.Create(global::System.Windows.Controls.Grid.GetRow(child), global::System.Windows.Controls.Grid.GetColumn(child)));

            bool stacked = false;
            global::System.Action resize = () =>
            {
                var narrow = grid.ActualWidth < threshold;
                if (stacked == narrow) return;
                stacked = narrow;
                grid.RowDefinitions.Clear();
                grid.ColumnDefinitions.Clear();
                if (!stacked)
                {
                    foreach (var column in columns) grid.ColumnDefinitions.Add(column);
                    foreach (var row in rows) grid.RowDefinitions.Add(row);
                }
                foreach (global::System.Windows.UIElement child in grid.Children)
                {
                    if (stacked)
                    {
                        if (gap > 0 && grid.RowDefinitions.Count > 0)
                            grid.RowDefinitions.Add(new global::System.Windows.Controls.RowDefinition { Height = new global::System.Windows.GridLength(gap) });
                        global::System.Windows.Controls.Grid.SetRow(child, grid.RowDefinitions.Count);
                        global::System.Windows.Controls.Grid.SetColumn(child, 0);
                        grid.RowDefinitions.Add(new global::System.Windows.Controls.RowDefinition { Height = global::System.Windows.GridLength.Auto });
                    }
                    else if (positions.TryGetValue(child, out var position))
                    {
                        global::System.Windows.Controls.Grid.SetRow(child, position.Item1);
                        global::System.Windows.Controls.Grid.SetColumn(child, position.Item2);
                    }
                }
            };
            grid.SizeChanged += (s, e) => { if (e.WidthChanged) resize(); };
            resize();
        }
    """;

    private const string Shortcut = """

        private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.Controls.Button, global::System.Action> ShortcutCleanups =
            new global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.Controls.Button, global::System.Action>();

        private static void DetachShortcut(global::System.Windows.Controls.Button button)
        {
            if (ShortcutCleanups.TryGetValue(button, out var cleanup))
            {
                ShortcutCleanups.Remove(button);
                cleanup();
            }
        }

        private static void OnShortcutChanged(global::System.Windows.DependencyObject target, global::System.Windows.DependencyPropertyChangedEventArgs args)
        {
            var button = (global::System.Windows.Controls.Button)target;
            DetachShortcut(button);
            button.Loaded -= RegisterShortcut;
            if (args.NewValue == null) return;
            button.Loaded += RegisterShortcut;
            if (button.IsLoaded) RegisterShortcut(button, null);
        }

        private static void RegisterShortcut(object sender, global::System.Windows.RoutedEventArgs args)
        {
            var button = (global::System.Windows.Controls.Button)sender;
            DetachShortcut(button);
            var window = global::System.Windows.PresentationSource.FromVisual(button)?.RootVisual as global::System.Windows.UIElement;
            if (window == null) return;
            var value = GetShortcut(button);
            if (string.IsNullOrEmpty(value)) return;
            var gesture = (global::System.Windows.Input.KeyGesture)new global::System.Windows.Input.KeyGestureConverter().ConvertFromInvariantString(value);
            global::System.Windows.Input.KeyEventHandler execute = (s, e) =>
            {
                if (e.Handled || e.IsRepeat || !button.IsEnabled || !button.IsVisible || !gesture.Matches(button, e)) return;
                var command = button.Command;
                var parameter = button.CommandParameter;
                if (command is global::System.Windows.Input.RoutedCommand routed)
                {
                    var target = button.CommandTarget ?? button;
                    if (!routed.CanExecute(parameter, target)) return;
                    e.Handled = true;
                    routed.Execute(parameter, target);
                }
                else if (command != null && command.CanExecute(parameter))
                {
                    e.Handled = true;
                    command.Execute(parameter);
                }
            };
            global::System.Windows.RoutedEventHandler detach = null;
            detach = (s, e) => DetachShortcut(button);
            window.KeyDown += execute;
            button.Unloaded += detach;
            ShortcutCleanups.Add(button, () =>
            {
                window.KeyDown -= execute;
                button.Unloaded -= detach;
            });
        }
    """;
}
