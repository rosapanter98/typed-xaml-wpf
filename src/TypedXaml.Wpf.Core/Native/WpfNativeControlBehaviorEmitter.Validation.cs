namespace TypedXaml.Wpf.Core.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private static string EmitFormNavigation(WpfControlBehavior features, string owner)
    {
        var summary = (features & WpfControlBehavior.ValidationSummary) != 0;
        var first = (features & WpfControlBehavior.FocusFirstError) != 0;
        if (!summary && !first) return "";
        return ErrorNavigation + (first ? EmitFocusFirstError(owner, (features & WpfControlBehavior.ControlsFormFocus) != 0) : "") + (summary ? EmitValidationSummary(owner) : "");
    }

    private const string ErrorNavigation = """

            // Walk only after the invalid set changes or the user asks to navigate.
            // The order is the form's current visual order, never error arrival order.
            private static global::System.Collections.Generic.IEnumerable<global::System.Windows.FrameworkElement>
                FormElements(global::System.Windows.FrameworkElement form)
            {
                var visited = new global::System.Collections.Generic.HashSet<global::System.Windows.DependencyObject>();
                var pending = new global::System.Collections.Generic.Queue<global::System.Windows.DependencyObject>();
                pending.Enqueue(form);
                while (pending.Count != 0)
                    foreach (var element in Walk(pending.Dequeue()))
                        yield return element;

                global::System.Collections.Generic.IEnumerable<global::System.Windows.FrameworkElement>
                    Walk(global::System.Windows.DependencyObject root)
                {
                    if (!visited.Add(root)) yield break;
                    if (root is global::System.Windows.FrameworkElement field)
                        yield return field;
                    if (root is global::System.Windows.Controls.Expander hiddenExp &&
                        (!hiddenExp.IsEnabled || hiddenExp.Visibility != global::System.Windows.Visibility.Visible))
                        yield break;
                    var isVisual = root is global::System.Windows.Media.Visual || root is global::System.Windows.Media.Media3D.Visual3D;
                    var visualCount = isVisual ? global::System.Windows.Media.VisualTreeHelper.GetChildrenCount(root) : 0;
                    if (visualCount > 0)
                    {
                        for (var i = 0; i < visualCount; i++)
                            foreach (var child in Walk(global::System.Windows.Media.VisualTreeHelper.GetChild(root, i)))
                                yield return child;
                    }
                    else if (root is global::System.Windows.Controls.TabControl unrealizedTabs && unrealizedTabs.ItemsSource == null &&
                             unrealizedTabs.IsEnabled && unrealizedTabs.Visibility == global::System.Windows.Visibility.Visible)
                    {
                        foreach (var item in unrealizedTabs.Items)
                            if (item is global::System.Windows.Controls.TabItem { IsSelected: true, IsEnabled: true } selected &&
                                selected.Visibility == global::System.Windows.Visibility.Visible &&
                                selected.Content is global::System.Windows.DependencyObject selectedContent)
                                foreach (var child in Walk(selectedContent))
                                    yield return child;
                    }
                    else
                    {
                        foreach (var logical in global::System.Windows.LogicalTreeHelper.GetChildren(root))
                            if (logical is global::System.Windows.DependencyObject child)
                                foreach (var descendant in Walk(child))
                                    yield return descendant;
                    }

                    if (root is global::System.Windows.Controls.TabControl tabs && tabs.ItemsSource == null &&
                        tabs.IsEnabled && tabs.Visibility == global::System.Windows.Visibility.Visible)
                    {
                        foreach (var item in tabs.Items)
                            if (item is global::System.Windows.Controls.TabItem { IsSelected: false, IsEnabled: true } tab &&
                                tab.Visibility == global::System.Windows.Visibility.Visible &&
                                tab.Content is global::System.Windows.DependencyObject content)
                                pending.Enqueue(content);
                    }
                    else if (root is global::System.Windows.Controls.Expander { IsExpanded: false, IsEnabled: true } exp &&
                             exp.Visibility == global::System.Windows.Visibility.Visible &&
                             exp.Content is global::System.Windows.DependencyObject expContent)
                    {
                        pending.Enqueue(expContent);
                    }
                }
            }

            private static bool NavigateToError(global::System.Windows.FrameworkElement field)
            {
                if (!field.IsEnabled || !field.IsVisible || !field.Focusable ||
                    !global::System.Windows.Controls.Validation.GetHasError(field)) return false;
                field.BringIntoView();
                return field.Focus() || field.IsKeyboardFocusWithin;
            }

            private static bool RevealError(global::System.Windows.FrameworkElement field)
            {
                if (field.IsVisible) return NavigateToError(field);
                var path = new global::System.Collections.Generic.Stack<global::System.Windows.DependencyObject>();
                for (global::System.Windows.DependencyObject current = field; current != null;
                    current = global::System.Windows.LogicalTreeHelper.GetParent(current) ??
                        (current is global::System.Windows.Media.Visual || current is global::System.Windows.Media.Media3D.Visual3D
                            ? global::System.Windows.Media.VisualTreeHelper.GetParent(current) : null))
                {
                    if (current is global::System.Windows.UIElement ui &&
                        (!ui.IsEnabled || (ui.Visibility != global::System.Windows.Visibility.Visible &&
                            !(ui is global::System.Windows.FrameworkElement { TemplatedParent: global::System.Windows.Controls.Expander { IsExpanded: false } }))))
                        return false;
                    if (current is global::System.Windows.Controls.TabItem { IsSelected: false } tab) path.Push(tab);
                    else if (current is global::System.Windows.Controls.Expander { IsExpanded: false } expander) path.Push(expander);
                }
                return path.Count > 0 && OpenNext();

                // Open outer tabs and expanders first. Roll back each change if focus fails.
                bool OpenNext()
                {
                    if (path.Count == 0) return NavigateToError(field);
                    var container = path.Pop();
                    if (container is global::System.Windows.Controls.Expander expander)
                    {
                        expander.SetCurrentValue(global::System.Windows.Controls.Expander.IsExpandedProperty, true);
                        expander.UpdateLayout();
                        if (!expander.IsExpanded) return false;
                        if (OpenNext()) return true;
                        expander.SetCurrentValue(global::System.Windows.Controls.Expander.IsExpandedProperty, false);
                        return false;
                    }
                    var tab = (global::System.Windows.Controls.TabItem)container;
                    if (global::System.Windows.Controls.ItemsControl.ItemsControlFromItemContainer(tab) is not global::System.Windows.Controls.TabControl owner)
                        return false;
                    var previous = owner.SelectedItem;
                    tab.SetCurrentValue(global::System.Windows.Controls.TabItem.IsSelectedProperty, true);
                    owner.UpdateLayout();
                    if (!tab.IsSelected) return false;
                    if (OpenNext()) return true;
                    owner.SetCurrentValue(global::System.Windows.Controls.Primitives.Selector.SelectedItemProperty, previous);
                    return false;
                }
            }

        """;

    private static string EmitFocusFirstError(string owner, bool controlsForm) => $$"""
            public static readonly global::System.Windows.DependencyProperty FocusFirstErrorProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("FocusFirstError", typeof(string), typeof({{owner}}),
                    new global::System.Windows.PropertyMetadata(null, OnFocusFirstErrorChanged));

            public static string GetFocusFirstError(global::System.Windows.Controls.Button button) =>
                (string)button.GetValue(FocusFirstErrorProperty);

            public static void SetFocusFirstError(global::System.Windows.Controls.Button button, string value) =>
                button.SetValue(FocusFirstErrorProperty, value);

            private static void OnFocusFirstErrorChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                var button = (global::System.Windows.Controls.Button)target;
                button.Click -= FocusFirstErrorClick;
                if (args.NewValue != null) button.Click += FocusFirstErrorClick;
            }

            private static void FocusFirstErrorClick(object sender, global::System.Windows.RoutedEventArgs args)
            {
                var button = (global::System.Windows.Controls.Button)sender;
                var targetName = GetFocusFirstError(button)?.Trim();
                if (string.IsNullOrEmpty(targetName) || button.FindName(targetName) is not global::System.Windows.FrameworkElement form) return;
                {{(controlsForm ? "if (form is global::TypedXaml.Wpf.Controls.Form editor) { editor.FocusFirstError(); return; }" : "")}}

                // Some Expander templates keep collapsed content in the visual tree.
                // Try visible editors before opening containers or changing the tree.
                global::System.Collections.Generic.List<global::System.Windows.FrameworkElement> hidden = null;
                foreach (var field in FormElements(form))
                {
                    if (!field.IsEnabled || !field.Focusable || !global::System.Windows.Controls.Validation.GetHasError(field)) continue;
                    if (field.IsVisible)
                    {
                        if (NavigateToError(field)) return;
                    }
                    else
                    {
                        hidden ??= new global::System.Collections.Generic.List<global::System.Windows.FrameworkElement>();
                        hidden.Add(field);
                    }
                }
                if (hidden != null)
                    foreach (var field in hidden)
                        if (RevealError(field)) return;
            }

        """;

    private static string EmitValidationSummary(string owner) => $$"""
            public static readonly global::System.Windows.DependencyProperty ValidationSummaryProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("ValidationSummary",
                    typeof(global::System.WeakReference<global::System.Windows.FrameworkElement>), typeof({{owner}}),
                    new global::System.Windows.PropertyMetadata(null, OnValidationSummaryChanged));

            public static global::System.WeakReference<global::System.Windows.FrameworkElement>
                GetValidationSummary(global::System.Windows.Controls.ItemsControl list) =>
                    (global::System.WeakReference<global::System.Windows.FrameworkElement>)list.GetValue(ValidationSummaryProperty);

            public static void SetValidationSummary(global::System.Windows.Controls.ItemsControl list,
                global::System.WeakReference<global::System.Windows.FrameworkElement> value) =>
                    list.SetValue(ValidationSummaryProperty, value);

            private static void OnValidationSummaryChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                var list = (global::System.Windows.Controls.ItemsControl)target;
                if (args.OldValue == null)
                {
                    list.Loaded += SummaryLoaded;
                    list.Unloaded += SummaryUnloaded;
                }
                if (args.NewValue == null)
                {
                    list.Loaded -= SummaryLoaded;
                    list.Unloaded -= SummaryUnloaded;
                }

                // Let WPF complete reparenting before enumerating the visual tree.
                // Only the latest change in this dispatcher turn needs to render.
                if (list.IsLoaded)
                    list.Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.DataBind, new global::System.Action(() =>
                    {
                        if (list.IsLoaded && global::System.Object.ReferenceEquals(GetValidationSummary(list), args.NewValue))
                            RefreshSummary(list);
                    }));
            }

            private static void SummaryLoaded(object sender, global::System.Windows.RoutedEventArgs args)
            {
                var list = (global::System.Windows.Controls.ItemsControl)sender;
                // Only the error links belong in the default Tab order. Respect local
                // values, styles and bindings that opt the container into navigation.
                var tabStop = global::System.Windows.Input.KeyboardNavigation.IsTabStopProperty;
                if (global::System.Windows.DependencyPropertyHelper.GetValueSource(list, tabStop).BaseValueSource ==
                    global::System.Windows.BaseValueSource.Default)
                    list.SetCurrentValue(tabStop, false);
                RefreshSummary(list);
            }

            private static void SummaryUnloaded(object sender, global::System.Windows.RoutedEventArgs args) =>
                ((global::System.Windows.Controls.ItemsControl)sender).Items.Clear();

            private static void RefreshSummary(global::System.Windows.Controls.ItemsControl list)
            {
                list.Items.Clear();
                var source = GetValidationSummary(list);
                if (source == null || !source.TryGetTarget(out var form)) return;
                var labels = new global::System.Collections.Generic.Dictionary<global::System.Windows.UIElement, string>();
                var fields = new global::System.Collections.Generic.List<global::System.Windows.FrameworkElement>();
                foreach (var element in FormElements(form))
                {
                    if (element is global::System.Windows.Controls.Label label && label.Target != null && label.Content is string caption)
                        labels[label.Target] = caption;
                    if (global::System.Windows.Controls.Validation.GetHasError(element))
                        fields.Add(element);
                }
                foreach (var field in fields)
                {
                    labels.TryGetValue(field, out var text);
                    var button = new global::System.Windows.Controls.Button();
                    button.Click += (sender, args) => { if (field.IsEnabled && field.Focusable) RevealError(field); };
                    // The first message may change while HasError remains true.
                    button.SetBinding(global::System.Windows.Controls.ContentControl.ContentProperty,
                        new global::System.Windows.Data.Binding
                        {
                            Source = field, Mode = global::System.Windows.Data.BindingMode.OneWay,
                            Path = new global::System.Windows.PropertyPath("(0)[0].ErrorContent",
                                global::System.Windows.Controls.Validation.ErrorsProperty),
                            Converter = new ErrorCaption(field, text), ValidatesOnNotifyDataErrors = false
                        });
                    list.Items.Add(button);
                }
            }

            private sealed class ErrorCaption : global::System.Windows.Data.IValueConverter
            {
                private readonly string caption;

                internal ErrorCaption(global::System.Windows.FrameworkElement field, string label)
                {
                    caption = global::System.Windows.Automation.AutomationProperties.GetName(field);
                    if (!string.IsNullOrEmpty(caption)) return;
                    if (!string.IsNullOrEmpty(label))
                        caption = label.Replace("_", "");
                    else if (!string.IsNullOrEmpty(field.Name) && !field.Name.StartsWith("__txField", global::System.StringComparison.Ordinal))
                        caption = field.Name;
                }

                public object Convert(object value, global::System.Type type, object parameter, global::System.Globalization.CultureInfo culture)
                {
                    var message = global::System.Convert.ToString(value, culture);
                    if (string.IsNullOrEmpty(caption)) return message;
                    return string.IsNullOrEmpty(message) ? caption : caption + ": " + message;
                }

                public object ConvertBack(object value, global::System.Type type, object parameter, global::System.Globalization.CultureInfo culture) =>
                    throw new global::System.NotSupportedException();
            }

        """;
}
