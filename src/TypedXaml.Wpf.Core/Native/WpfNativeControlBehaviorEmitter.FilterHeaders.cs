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
        var delayed = plans.Where(plan => plan.FilterHeaderDelay > 0)
            .Select(plan => "definition.Plan == " + plan.Id).ToArray();
        var delayKeys = delayed.Length == 0 ? "" : $$"""
                bool composing = false;
                if (input is global::System.Windows.Controls.TextBox && ({{string.Join(" || ", delayed)}}))
                {
                    DelayedHeaders Headers() =>
                        input.GetBindingExpression(property)?.DataItem is global::System.Windows.Controls.DataGrid grid
                            ? DelayedHeaders.Get(grid) : null;
                    void Compose(bool value)
                    {
                        if (composing == value) return;
                        composing = value;
                        Headers()?.Compose(definition.Slot, value);
                    }
                    void Composition(object source, global::System.Windows.Input.TextCompositionEventArgs e) =>
                        Compose(e.RoutedEvent == global::System.Windows.Input.TextCompositionManager.PreviewTextInputStartEvent);
                    input.AddHandler(global::System.Windows.Input.TextCompositionManager.PreviewTextInputStartEvent,
                        new global::System.Windows.Input.TextCompositionEventHandler(Composition), true);
                    input.AddHandler(global::System.Windows.Input.TextCompositionManager.PreviewTextInputEvent,
                        new global::System.Windows.Input.TextCompositionEventHandler(Composition), true);
                    void CancelComposition()
                    {
                        if (!composing) return;
                        composing = false;
                        Headers()?.CancelComposition(definition.Slot);
                    }
                    input.LostKeyboardFocus += (s, e) => CancelComposition();
                    panel.Unloaded += (s, e) => CancelComposition();
                    input.PreviewKeyDown += (s, e) =>
                    {
                        if (composing || e.Key != global::System.Windows.Input.Key.Enter) return;
                        Headers()?.Apply();
                        e.Handled = true;
                    };
                }
            """;
        var skipComposition = delayed.Length == 0 ? "" : "if (composing) return;";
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
        {{delayKeys}}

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
                    {{(delayed.Length == 0 ? "" : "DelayedHeaders.Get(grid)?.CancelComposition(all ? null : definition.Slot);")}}
                    if (!all) grid.ClearValue(definition.Slot);
                    else foreach (var filter in HeaderFilters)
                        if (filter.Plan == definition.Plan) grid.ClearValue(filter.Slot);
                }

                clear.Click += (s, e) => { e.Handled = true; Clear(false); };
                var clearAll = (global::System.Windows.Controls.MenuItem)clear.ContextMenu.Items[0];
                clearAll.Click += (s, e) => { e.Handled = true; Clear(true); };
                panel.PreviewKeyDown += (s, e) =>
                {
                    {{skipComposition}}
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
                    {{skipComposition}}
                    if (e.Key == global::System.Windows.Input.Key.Enter ||
                        e.Key == global::System.Windows.Input.Key.Space && !(input is global::System.Windows.Controls.TextBox))
                        e.Handled = true;
                };
                panel.MouseLeftButtonDown += (s, e) => e.Handled = true;
                panel.MouseLeftButtonUp += (s, e) => e.Handled = true;
            }
        """;
    }

    // Keep the draft on the grid, even if WPF replaces the header mid-keystroke.
    // Other query changes can still run against the last applied text.
    private const string TextHeaderDelay = """
            private static void OnDelayedHeaderChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (target.GetValue(QueryStateProperty) is QueryState query)
                    query.TextHeaders?.Changed(args.Property, args.OldValue as string, args.NewValue as string);
            }

            private sealed class DelayedHeaders
            {
                private static readonly global::System.Windows.DependencyProperty StateProperty =
                    global::System.Windows.DependencyProperty.RegisterAttached("State", typeof(DelayedHeaders), typeof(DelayedHeaders));
                private readonly global::System.Windows.Controls.ItemsControl grid;
                private QueryState query;
                private readonly global::System.Windows.Threading.DispatcherTimer timer;
                private readonly global::System.Collections.Generic.Dictionary<global::System.Windows.DependencyProperty, string> applied =
                    new global::System.Collections.Generic.Dictionary<global::System.Windows.DependencyProperty, string>();
                private global::System.Windows.DependencyProperty composing;

                private DelayedHeaders(global::System.Windows.Controls.ItemsControl grid)
                {
                    this.grid = grid;
                    timer = new global::System.Windows.Threading.DispatcherTimer(
                        global::System.Windows.Threading.DispatcherPriority.Background, grid.Dispatcher);
                    timer.Tick += (s, e) => Apply();
                    grid.SetValue(StateProperty, this);
                }

                internal static DelayedHeaders Get(global::System.Windows.Controls.ItemsControl grid) =>
                    grid.GetValue(StateProperty) as DelayedHeaders;

                internal static DelayedHeaders Attach(global::System.Windows.Controls.ItemsControl grid, QueryState query, int milliseconds)
                {
                    var state = Get(grid) ?? new DelayedHeaders(grid);
                    state.query = query;
                    state.timer.Interval = global::System.TimeSpan.FromMilliseconds(milliseconds);
                    grid.Loaded += state.Resume;
                    grid.Unloaded += state.Pause;
                    return state;
                }

                internal void Detach()
                {
                    timer.Stop();
                    grid.Loaded -= Resume;
                    grid.Unloaded -= Pause;
                    query = null;
                    // The editor can outlive a source swap. A new query starts with
                    // the current terms except for unfinished IME composition.
                    var previous = composing != null && applied.TryGetValue(composing, out var text) ? text : null;
                    applied.Clear();
                    if (previous != null) applied[composing] = previous;
                }

                private void Resume(object sender, global::System.Windows.RoutedEventArgs e) => Restart();
                private void Pause(object sender, global::System.Windows.RoutedEventArgs e) => timer.Stop();

                private void Restart()
                {
                    timer.Stop();
                    if (query != null && applied.Count != 0 && composing == null && grid.IsLoaded) timer.Start();
                }

                internal string Applied(global::System.Windows.DependencyProperty slot) =>
                    applied.TryGetValue(slot, out var term) ? term : (grid.GetValue(slot) as string)?.Trim();

                internal void Changed(global::System.Windows.DependencyProperty slot, string before, string after)
                {
                    before = before?.Trim() ?? "";
                    after = after?.Trim() ?? "";
                    if (before == after) return;
                    if (!applied.TryGetValue(slot, out var previous)) previous = before;
                    // IME composition can temporarily replace the old term with empty text.
                    if (previous == after || (after.Length == 0 && composing != slot))
                    {
                        applied.Remove(slot);
                        if (applied.Count == 0) timer.Stop();
                        if (previous != after) query.FilterChanged();
                        return;
                    }
                    applied[slot] = previous;
                    Restart();
                }

                internal void Compose(global::System.Windows.DependencyProperty slot, bool active)
                {
                    if (active) composing = slot;
                    else if (composing == slot) composing = null;
                    if (query == null) applied.Clear();
                    Restart();
                }

                internal void CancelComposition(global::System.Windows.DependencyProperty slot)
                {
                    var current = composing;
                    if (current == null || slot != null && current != slot) return;
                    composing = null;
                    if (applied.TryGetValue(current, out var previous)) grid.SetCurrentValue(current, previous);
                    if (query == null) applied.Clear();
                    Restart();
                }

                internal void Apply()
                {
                    timer.Stop();
                    if (query == null || applied.Count == 0 || composing != null) return;
                    applied.Clear();
                    query.Update();
                }
            }
        """;
}
