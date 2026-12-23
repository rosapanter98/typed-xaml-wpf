namespace TypedXaml.Wpf.Core.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private const string AutoFitGrid = """

        private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.Controls.Grid, global::System.Action> AutoFitCleanups =
            new global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.Controls.Grid, global::System.Action>();

        private static void OnMinColumnWidthChanged(global::System.Windows.DependencyObject target, global::System.Windows.DependencyPropertyChangedEventArgs args)
        {
            var grid = (global::System.Windows.Controls.Grid)target;
            if (AutoFitCleanups.TryGetValue(grid, out var existing))
            {
                AutoFitCleanups.Remove(grid);
                existing();
            }
            if (args.NewValue is not string raw || raw.Length == 0) return;

            // The compiler emits one Auto row per child. A new setting can change every gap.
            var columns = existing == null ? 1 : 0;
            global::System.Windows.SizeChangedEventHandler sizeChanged = null;
            void Setup()
            {
                var current = GetMinColumnWidth(grid);
                if (string.IsNullOrEmpty(current)) return;
                var settings = current.Split(';');
                var culture = global::System.Globalization.CultureInfo.InvariantCulture;
                var minimum = double.Parse(settings[0], culture);
                var rowGap = double.Parse(settings[1], culture);
                var columnGap = double.Parse(settings[2], culture);
                if (columns == 0)
                {
                    grid.ColumnDefinitions.Clear();
                    grid.RowDefinitions.Clear();
                }
                void Resize()
                {
                    var fit = (grid.ActualWidth + columnGap) / (minimum + columnGap);
                    var next = (int)global::System.Math.Max(1, global::System.Math.Min(grid.Children.Count, fit));
                    if (next == columns) return;
                    columns = next;
                    // Reuse the leading Auto/star tracks and their spacers across breakpoints.
                    var columnStep = columnGap > 0 ? 2 : 1;
                    var rowStep = rowGap > 0 ? 2 : 1;
                    var columnCount = 1 + (columns - 1) * columnStep;
                    var rowCount = grid.Children.Count == 0 ? 0 : 1 + (grid.Children.Count - 1) / columns * rowStep;
                    var widths = grid.ColumnDefinitions;
                    var heights = grid.RowDefinitions;
                    if (widths.Count > columnCount) widths.RemoveRange(columnCount, widths.Count - columnCount);
                    if (heights.Count > rowCount) heights.RemoveRange(rowCount, heights.Count - rowCount);
                    while (widths.Count < columnCount)
                    {
                        var column = new global::System.Windows.Controls.ColumnDefinition();
                        if (widths.Count % columnStep != 0) column.Width = new global::System.Windows.GridLength(columnGap);
                        widths.Add(column);
                    }
                    while (heights.Count < rowCount)
                        heights.Add(new global::System.Windows.Controls.RowDefinition
                        {
                            Height = heights.Count % rowStep == 0 ? global::System.Windows.GridLength.Auto : new global::System.Windows.GridLength(rowGap)
                        });
                    for (var i = 0; i < grid.Children.Count; i++)
                    {
                        global::System.Windows.Controls.Grid.SetRow(grid.Children[i], i / columns * rowStep);
                        global::System.Windows.Controls.Grid.SetColumn(grid.Children[i], i % columns * columnStep);
                    }
                }
                sizeChanged = (s, e) => { if (e.WidthChanged) Resize(); };
                grid.SizeChanged += sizeChanged;
                Resize();
            }
            void OnLoaded(object sender, global::System.Windows.RoutedEventArgs e)
            {
                grid.Loaded -= OnLoaded;
                Setup();
            }
            AutoFitCleanups.Add(grid, () =>
            {
                grid.Loaded -= OnLoaded;
                if (sizeChanged != null) grid.SizeChanged -= sizeChanged;
            });
            if (grid.IsLoaded) Setup();
            else grid.Loaded += OnLoaded;
        }
    """;

    private const string ResponsiveGrid = """

        private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.Controls.Grid, global::System.Action> ResponsiveCleanups =
            new global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.Controls.Grid, global::System.Action>();

        private static void OnStackBelowChanged(global::System.Windows.DependencyObject target, global::System.Windows.DependencyPropertyChangedEventArgs args)
        {
            var grid = (global::System.Windows.Controls.Grid)target;
            if (ResponsiveCleanups.TryGetValue(grid, out var existing))
            {
                ResponsiveCleanups.Remove(grid);
                existing();
            }
            if (args.NewValue is not string raw || raw.Length == 0) return;

            global::System.Windows.SizeChangedEventHandler sizeChanged = null;
            void Setup()
            {
                var current = GetStackBelow(grid);
                if (string.IsNullOrEmpty(current)) return;
                var settings = current.Split(';');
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
                sizeChanged = (s, e) => { if (e.WidthChanged) resize(); };
                grid.SizeChanged += sizeChanged;
                resize();
            }
            void OnLoaded(object sender, global::System.Windows.RoutedEventArgs e)
            {
                grid.Loaded -= OnLoaded;
                Setup();
            }
            ResponsiveCleanups.Add(grid, () =>
            {
                grid.Loaded -= OnLoaded;
                if (sizeChanged != null) grid.SizeChanged -= sizeChanged;
            });
            if (grid.IsLoaded) Setup();
            else grid.Loaded += OnLoaded;
        }
    """;

    private const string Shortcut = """

        private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.Controls.Control, global::System.Action> ShortcutCleanups =
            new global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.Controls.Control, global::System.Action>();

        private static void DetachShortcut(global::System.Windows.Controls.Control target)
        {
            if (ShortcutCleanups.TryGetValue(target, out var cleanup))
            {
                ShortcutCleanups.Remove(target);
                cleanup();
            }
        }

        private static void OnShortcutChanged(global::System.Windows.DependencyObject target, global::System.Windows.DependencyPropertyChangedEventArgs args)
        {
            var element = (global::System.Windows.Controls.Control)target;
            DetachShortcut(element);
            element.Loaded -= RegisterShortcut;
            var text = args.NewValue as string;
            if (element is global::System.Windows.Controls.MenuItem menuItem && !string.IsNullOrEmpty(text) && string.IsNullOrEmpty(menuItem.InputGestureText))
                menuItem.InputGestureText = text;
            if (args.NewValue == null) return;
            element.Loaded += RegisterShortcut;
            if (element.IsLoaded) RegisterShortcut(element, null);
        }

        private static global::System.Windows.UIElement ShortcutRoot(global::System.Windows.Controls.Control element) =>
            global::System.Windows.PresentationSource.FromVisual(element)?.RootVisual as global::System.Windows.UIElement
                ?? global::System.Windows.Window.GetWindow(element);

        private static void RegisterShortcut(object sender, global::System.Windows.RoutedEventArgs args)
        {
            var element = (global::System.Windows.Controls.Control)sender;
            DetachShortcut(element);
            var window = ShortcutRoot(element);
            if (window == null) return;
            var value = GetShortcut(element);
            if (string.IsNullOrEmpty(value)) return;
            var gesture = (global::System.Windows.Input.KeyGesture)new global::System.Windows.Input.KeyGestureConverter().ConvertFromInvariantString(value);
            global::System.Windows.Input.KeyEventHandler execute = (s, e) =>
            {
                if (e.Handled || e.IsRepeat || !element.IsEnabled || !gesture.Matches(element, e)) return;
                // Unloaded can still be pending after a move to a different presentation source.
                if (!global::System.Object.ReferenceEquals(window, ShortcutRoot(element))) return;
                if (element is global::System.Windows.Controls.Button button)
                {
                    if (!button.IsVisible) return;
                    ExecuteShortcutCommand(button, button.Command, button.CommandParameter, button.CommandTarget, e);
                }
                else if (element is global::System.Windows.Controls.MenuItem menuItem)
                {
                    if (menuItem.Command != null)
                        ExecuteShortcutCommand(menuItem, menuItem.Command, menuItem.CommandParameter, menuItem.CommandTarget, e);
                    else
                    {
                        e.Handled = true;
                        menuItem.RaiseEvent(new global::System.Windows.RoutedEventArgs(global::System.Windows.Controls.MenuItem.ClickEvent, menuItem));
                    }
                }
            };
            global::System.Windows.RoutedEventHandler detach = null;
            detach = (s, e) => DetachShortcut(element);
            window.KeyDown += execute;
            element.Unloaded += detach;
            ShortcutCleanups.Add(element, () =>
            {
                window.KeyDown -= execute;
                element.Unloaded -= detach;
            });
        }

        private static void ExecuteShortcutCommand(global::System.Windows.IInputElement source, global::System.Windows.Input.ICommand command,
            object parameter, global::System.Windows.IInputElement commandTarget, global::System.Windows.Input.KeyEventArgs e)
        {
            if (command is global::System.Windows.Input.RoutedCommand routed)
            {
                var target = commandTarget ?? source;
                if (!routed.CanExecute(parameter, target)) return;
                e.Handled = true;
                routed.Execute(parameter, target);
            }
            else if (command != null && command.CanExecute(parameter))
            {
                e.Handled = true;
                command.Execute(parameter);
            }
        }
    """;
}
