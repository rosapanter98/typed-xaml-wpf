namespace XamlToCSharpGenerator.WPF.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private static string EmitClearButton(string owner) => $$"""
            public static readonly global::System.Windows.DependencyProperty ClearButtonProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("ClearButton", typeof(bool),
                    typeof({{owner}}), new global::System.Windows.PropertyMetadata(false, OnClearButtonChanged));

            public static bool GetClearButton(global::System.Windows.Controls.TextBox box) =>
                (bool)box.GetValue(ClearButtonProperty);

            public static void SetClearButton(global::System.Windows.Controls.TextBox box, bool value) =>
                box.SetValue(ClearButtonProperty, value);

            private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                global::System.Windows.Controls.TextBox, ClearAdorner> ClearAdorners = new();

            private static void OnClearButtonChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target is global::System.Windows.Controls.TextBox box) ||
                    global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(box)) return;
                if ((bool)args.NewValue)
                {
                    box.Loaded += AddClearButton;
                    box.Unloaded += RemoveClearButton;
                    if (box.IsLoaded) AddClearButton(box, null);
                }
                else
                {
                    box.Loaded -= AddClearButton;
                    box.Unloaded -= RemoveClearButton;
                    RemoveClearButton(box, null);
                }
            }

            private static void AddClearButton(object sender, global::System.Windows.RoutedEventArgs args)
            {
                var box = (global::System.Windows.Controls.TextBox)sender;
                var layer = global::System.Windows.Documents.AdornerLayer.GetAdornerLayer(box);
                if (layer == null || ClearAdorners.TryGetValue(box, out _)) return;
                var adorner = new ClearAdorner(box);
                ClearAdorners.Add(box, adorner);
                layer.Add(adorner);
            }

            private static void RemoveClearButton(object sender, global::System.Windows.RoutedEventArgs args)
            {
                var box = (global::System.Windows.Controls.TextBox)sender;
                if (!ClearAdorners.TryGetValue(box, out var adorner)) return;
                ClearAdorners.Remove(box);
                adorner.ReleaseSpace();
                if (global::System.Windows.Media.VisualTreeHelper.GetParent(adorner) is global::System.Windows.Documents.AdornerLayer layer)
                    layer.Remove(adorner);
            }

            private sealed class ClearAdorner : global::System.Windows.Documents.Adorner
            {
                private const double ButtonWidth = 20;
                private readonly global::System.Windows.Controls.Button button;
                private global::System.Windows.FrameworkElement host;
                private bool reserved;

                internal ClearAdorner(global::System.Windows.Controls.TextBox box) : base(box)
                {
                    ClipToBounds = true;
                    IsClipEnabled = true;
                    button = new global::System.Windows.Controls.Button
                    {
                        Style = null, Content = "×", ToolTip = "Clear text", Focusable = false, IsTabStop = false,
                        Padding = new global::System.Windows.Thickness(0),
                        BorderThickness = new global::System.Windows.Thickness(0),
                        Background = global::System.Windows.Media.Brushes.Transparent
                    };
                    global::System.Windows.Automation.AutomationProperties.SetName(button, "Clear text");
                    button.Click += (sender, args) =>
                    {
                        args.Handled = true;
                        if (IsVisible && box.IsEnabled && !box.IsReadOnly && GetClearButton(box)) box.Clear();
                    };
                    AddVisualChild(button);
                    IsVisibleChanged += (sender, args) =>
                    {
                        if (IsVisible) ReserveSpace(box);
                        else ReleaseSpace();
                    };
                    Style = new global::System.Windows.Style(typeof(ClearAdorner))
                    {
                        Triggers =
                        {
                            HideWhen(IsVisibleProperty, false),
                            HideWhen(IsEnabledProperty, false),
                            HideWhen(global::System.Windows.Controls.TextBox.IsReadOnlyProperty, true),
                            HideWhen(global::System.Windows.Controls.TextBox.TextProperty, string.Empty)
                        }
                    };

                    global::System.Windows.DataTrigger HideWhen(global::System.Windows.DependencyProperty property, object value) =>
                        new global::System.Windows.DataTrigger
                        {
                            Binding = new global::System.Windows.Data.Binding
                            {
                                Source = box, Path = new global::System.Windows.PropertyPath(property),
                                Mode = global::System.Windows.Data.BindingMode.OneWay, ValidatesOnNotifyDataErrors = false
                            },
                            Value = value,
                            Setters = { new global::System.Windows.Setter(VisibilityProperty, global::System.Windows.Visibility.Collapsed) }
                        };
                }

                // Reserve the trailing edge inside the existing template. Leave the box's Padding and binding alone.
                private void ReserveSpace(global::System.Windows.Controls.TextBox box)
                {
                    if (host != null || !(box.Template?.FindName("PART_ContentHost", box) is global::System.Windows.FrameworkElement content)) return;
                    host = content;
                    content.Unloaded += OnHostUnloaded;
                    // A custom template may bind Margin two ways or animate it. Do not write through to the source.
                    var source = global::System.Windows.DependencyPropertyHelper.GetValueSource(content, MarginProperty);
                    if (source.IsExpression || source.IsCoerced || source.IsAnimated) return;
                    var margin = content.Margin;
                    reserved = true;
                    content.SetCurrentValue(MarginProperty, new global::System.Windows.Thickness(
                        margin.Left, margin.Top, margin.Right + ButtonWidth, margin.Bottom));
                }

                private void OnHostUnloaded(object sender, global::System.Windows.RoutedEventArgs args)
                {
                    // Replacing the template can leave the TextBox and this adorner loaded.
                    ReleaseSpace();
                    Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Loaded, new global::System.Action(() =>
                    {
                        if (IsVisible && AdornedElement is global::System.Windows.Controls.TextBox box && box.IsLoaded)
                            ReserveSpace(box);
                    }));
                }

                internal void ReleaseSpace()
                {
                    if (host == null) return;
                    host.Unloaded -= OnHostUnloaded;
                    if (reserved && global::System.Windows.DependencyPropertyHelper.GetValueSource(host, MarginProperty).IsCurrent)
                        host.InvalidateProperty(MarginProperty);
                    reserved = false;
                    host = null;
                }

                protected override int VisualChildrenCount => 1;

                protected override global::System.Windows.Media.Visual GetVisualChild(int index) =>
                    index == 0 ? button : throw new global::System.ArgumentOutOfRangeException(nameof(index));

                protected override global::System.Windows.Size MeasureOverride(global::System.Windows.Size constraint)
                {
                    var size = AdornedElement.RenderSize;
                    button.Measure(new global::System.Windows.Size(ButtonWidth, size.Height));
                    return size;
                }

                protected override global::System.Windows.Size ArrangeOverride(global::System.Windows.Size size)
                {
                    var border = ((global::System.Windows.Controls.TextBox)AdornedElement).BorderThickness;
                    var width = global::System.Math.Min(ButtonWidth, global::System.Math.Max(0, size.Width - border.Left - border.Right));
                    button.Arrange(new global::System.Windows.Rect(size.Width - width - border.Right, border.Top,
                        width, global::System.Math.Max(0, size.Height - border.Top - border.Bottom)));
                    return size;
                }
            }
        """;
}
