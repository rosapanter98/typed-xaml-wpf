using System.Collections.Generic;
using System.Linq;
using TypedXaml.Wpf.Core.Emission;

namespace TypedXaml.Wpf.Core.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private static string EmitFilterHeaders(string owner, IReadOnlyList<WpfNativeCollectionPlan> plans)
    {
        var definitions = plans.SelectMany(plan => plan.ColumnFilters
            .Where(f => f.HeaderSlot >= 0).Select(f => (plan.Id, Filter: f)))
            .OrderBy(item => item.Filter.HeaderSlot)
            .Select(item => $"new HeaderFilterDefinition({item.Id}, HeaderFilter{item.Filter.HeaderSlot}Property, typeof({item.Filter.ValueType}), {CodeGenUtilities.EscapeStringLiteral(item.Filter.Member)})")
            .ToArray();
        if (definitions.Length == 0) return "";
        return $$"""
            // Each header instance owns only the controls. The grid retains the value
            // when WPF recycles an off-screen header or replaces its template.
            private sealed class HeaderFilterDefinition : global::System.Windows.Data.IValueConverter
            {
                internal readonly int Plan;
                internal readonly global::System.Windows.DependencyProperty Slot;
                internal readonly global::System.Type ValueType;
                private readonly string member;
                internal HeaderFilterDefinition(int plan, global::System.Windows.DependencyProperty slot, global::System.Type type, string member)
                {
                    Plan = plan;
                    Slot = slot;
                    ValueType = type;
                    this.member = member;
                }

                // Keep the accessible name in sync with a localized or replaced header.
                // An intentionally blank caption still needs a distinct field name.
                internal global::System.Windows.Data.Binding Label(string action) =>
                    new global::System.Windows.Data.Binding { Converter = this, ConverterParameter = action, FallbackValue = action + member };
                public object Convert(object value, global::System.Type type, object parameter,
                    global::System.Globalization.CultureInfo culture)
                {
                    var title = global::System.Convert.ToString(value, culture);
                    return (string)parameter + (string.IsNullOrWhiteSpace(title) ? member : title);
                }
                public object ConvertBack(object value, global::System.Type type, object parameter,
                    global::System.Globalization.CultureInfo culture) => global::System.Windows.Data.Binding.DoNothing;
            }

            private static readonly HeaderFilterDefinition[] HeaderFilters =
            {
                {{string.Join(",\n        ", definitions)}}
            };

            // A DataGrid cannot prepare a null item. Mutable and observable
            // lists can introduce one between refreshes, even via Replace.
            private static bool CanShowUnfiltered(global::System.Collections.IEnumerable source)
            {
                if (!(source is global::System.Collections.IList list) ||
                    source is global::System.Collections.Specialized.INotifyCollectionChanged)
                    return false;
                try { return list.IsReadOnly && list.IsFixedSize && !list.Contains(null); }
                {{RecoverableFilterFailure}}
            }

            // A typed IEnumerable can switch to a BindingList or an existing
            // collection view at runtime. The grid deliberately leaves both alone.
            private sealed class HeaderFilterAvailable : global::System.Windows.Data.IValueConverter
            {
                internal static readonly HeaderFilterAvailable Instance = new HeaderFilterAvailable();
                public object Convert(object value, global::System.Type type, object parameter,
                    global::System.Globalization.CultureInfo culture) =>
                    value is QueryState state && state.Source.View?.CanFilter == true;
                public object ConvertBack(object value, global::System.Type type, object parameter,
                    global::System.Globalization.CultureInfo culture) => global::System.Windows.Data.Binding.DoNothing;
            }

            public static readonly global::System.Windows.DependencyProperty HeaderEditorProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("HeaderEditor", typeof(int), typeof({{owner}}),
                    new global::System.Windows.PropertyMetadata(-1, HeaderEditorChanged));
            public static int GetHeaderEditor(global::System.Windows.Controls.DockPanel panel) =>
                (int)panel.GetValue(HeaderEditorProperty);
            public static void SetHeaderEditor(global::System.Windows.Controls.DockPanel panel, int value) =>
                panel.SetValue(HeaderEditorProperty, value);

            private static void HeaderEditorChanged(global::System.Windows.DependencyObject sender,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if ((int)args.NewValue >= 0)
                    ((global::System.Windows.Controls.DockPanel)sender).Loaded += InitializeHeaderEditor;
            }

            private static void InitializeHeaderEditor(object sender, global::System.Windows.RoutedEventArgs args)
            {
                var panel = (global::System.Windows.Controls.DockPanel)sender;
                panel.Loaded -= InitializeHeaderEditor;
                int index = GetHeaderEditor(panel);
                if (index < 0 || index >= HeaderFilters.Length) return;
                var definition = HeaderFilters[index];
                // WPF creates the button and input as part of the header template.
                var clear = (global::System.Windows.Controls.Button)panel.Children[0];
                var input = (global::System.Windows.Controls.Control)panel.Children[1];
                input.SetBinding(global::System.Windows.Automation.AutomationProperties.NameProperty, definition.Label("Filter "));
                clear.SetBinding(global::System.Windows.Automation.AutomationProperties.NameProperty, definition.Label("Clear filter for "));
                global::System.Windows.DependencyProperty property;
                object empty;
                if (input is global::System.Windows.Controls.TextBox text)
                {
                    text.TextChanged += (s, e) => ShowClear(!string.IsNullOrWhiteSpace(text.Text));
                    property = global::System.Windows.Controls.TextBox.TextProperty;
                    empty = "";
                }
                else
                {
                    var choices = new global::System.Collections.Generic.List<object> { "All" };
                    if (definition.ValueType == typeof(bool)) { choices.Add(true); choices.Add(false); }
                    else
                    {
                        if (global::System.Enum.IsDefined(definition.ValueType, "All")) choices[0] = "All values";
                        foreach (var value in global::System.Enum.GetValues(definition.ValueType))
                            if (!choices.Contains(value)) choices.Add(value);
                    }
                    var combo = (global::System.Windows.Controls.ComboBox)input;
                    combo.ItemsSource = choices;
                    combo.SelectionChanged += (s, e) => ShowClear(combo.SelectedIndex > 0);
                    property = global::System.Windows.Controls.Primitives.Selector.SelectedItemProperty;
                    empty = choices[0];
                }

                // The default header sizes its content to the selected text. Stretch
                // only the stock default, and restore it before the header is reused.
                global::System.Windows.Controls.Primitives.DataGridColumnHeader stretched = null;
                var alignment = global::System.Windows.Controls.Control.HorizontalContentAlignmentProperty;
                void Attach()
                {
                    global::System.Windows.Controls.Primitives.DataGridColumnHeader header = null;
                    for (var parent = global::System.Windows.Media.VisualTreeHelper.GetParent(panel); parent != null;
                        parent = global::System.Windows.Media.VisualTreeHelper.GetParent(parent))
                    {
                        if (parent is global::System.Windows.Controls.Primitives.DataGridColumnHeader owner)
                            header = owner;
                        if (!(parent is global::System.Windows.Controls.DataGrid grid)) continue;
                        bool active = GetQueryPlan(grid) == definition.Plan;
                        panel.Visibility = active ? global::System.Windows.Visibility.Visible : global::System.Windows.Visibility.Collapsed;
                        if (!active) return;
                        panel.SetBinding(global::System.Windows.UIElement.IsEnabledProperty, new global::System.Windows.Data.Binding
                        {
                            Source = grid, Path = new global::System.Windows.PropertyPath(QueryStateProperty),
                            Mode = global::System.Windows.Data.BindingMode.OneWay, Converter = HeaderFilterAvailable.Instance
                        });
                        input.SetBinding(property, new global::System.Windows.Data.Binding
                        {
                            Source = grid, Path = new global::System.Windows.PropertyPath(definition.Slot),
                            Mode = global::System.Windows.Data.BindingMode.TwoWay, TargetNullValue = empty,
                            UpdateSourceTrigger = global::System.Windows.Data.UpdateSourceTrigger.PropertyChanged
                        });
                        if (header == null) return;
                        var source = global::System.Windows.DependencyPropertyHelper.GetValueSource(header, alignment);
                        if (source.BaseValueSource == global::System.Windows.BaseValueSource.Default && !source.IsCurrent)
                        {
                            stretched = header;
                            header.SetCurrentValue(alignment, global::System.Windows.HorizontalAlignment.Stretch);
                        }
                        break;
                    }
                }
                Attach();
                panel.Loaded += (s, e) => Attach();
                panel.Unloaded += (s, e) =>
                {
                    global::System.Windows.Data.BindingOperations.ClearBinding(input, property);
                    global::System.Windows.Data.BindingOperations.ClearBinding(panel, global::System.Windows.UIElement.IsEnabledProperty);
                    if (stretched == null) return;
                    var source = global::System.Windows.DependencyPropertyHelper.GetValueSource(stretched, alignment);
                    if (source.BaseValueSource == global::System.Windows.BaseValueSource.Default && source.IsCurrent &&
                        stretched.HorizontalContentAlignment == global::System.Windows.HorizontalAlignment.Stretch)
                        stretched.ClearValue(alignment);
                    stretched = null;
                };

                void ShowClear(bool active) => clear.Visibility = active
                    ? global::System.Windows.Visibility.Visible : global::System.Windows.Visibility.Hidden;
                void Clear(bool all)
                {
                    var grid = input.GetBindingExpression(property)?.DataItem as global::System.Windows.Controls.DataGrid;
                    if (grid == null || GetQueryPlan(grid) != definition.Plan) return;
                    if (!all) grid.ClearValue(definition.Slot);
                    else foreach (var filter in HeaderFilters)
                        if (filter.Plan == definition.Plan) grid.ClearValue(filter.Slot);
                }

                clear.Click += (s, e) => { e.Handled = true; Clear(false); };
                var clearAll = (global::System.Windows.Controls.MenuItem)clear.ContextMenu.Items[0];
                clearAll.Click += (s, e) => { e.Handled = true; Clear(true); };
                panel.PreviewKeyDown += (s, e) =>
                {
                    var all = e.Key == global::System.Windows.Input.Key.Delete &&
                        e.KeyboardDevice.Modifiers == (global::System.Windows.Input.ModifierKeys.Control | global::System.Windows.Input.ModifierKeys.Shift);
                    if (!all && (e.Key != global::System.Windows.Input.Key.Escape ||
                        input is global::System.Windows.Controls.ComboBox box && box.IsDropDownOpen)) return;
                    Clear(all);
                    e.Handled = true;
                };
                // Handle only input that bubbles out of an editor. The title and
                // grippers retain the stock sort, drag and resize behavior.
                panel.KeyDown += (s, e) =>
                {
                    if (e.Key == global::System.Windows.Input.Key.Enter ||
                        e.Key == global::System.Windows.Input.Key.Space && !(input is global::System.Windows.Controls.TextBox))
                        e.Handled = true;
                };
                panel.MouseLeftButtonDown += (s, e) => e.Handled = true;
                panel.MouseLeftButtonUp += (s, e) => e.Handled = true;
            }
        """;
    }
}
