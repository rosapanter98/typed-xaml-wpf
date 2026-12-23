namespace TypedXaml.Wpf.Core.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private static string EmitAutoToolTip(string owner) => $$"""
            public static readonly global::System.Windows.DependencyProperty AutoToolTipProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("AutoToolTip", typeof(bool),
                    typeof({{owner}}), new global::System.Windows.PropertyMetadata(false, OnAutoToolTipChanged));

            public static bool GetAutoToolTip(global::System.Windows.Controls.TextBlock block) =>
                (bool)block.GetValue(AutoToolTipProperty);

            public static void SetAutoToolTip(global::System.Windows.Controls.TextBlock block, bool value) =>
                block.SetValue(AutoToolTipProperty, value);

            private static readonly global::System.Windows.DependencyProperty ObservedTextProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("ObservedText", typeof(string),
                    typeof({{owner}}), new global::System.Windows.PropertyMetadata(null, OnObservedTextChanged));

            private static readonly global::System.Windows.DependencyProperty TrimMeasurementProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("TrimMeasurement", typeof(TrimMeasurement), typeof({{owner}}));

            private static void OnAutoToolTipChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target is global::System.Windows.Controls.TextBlock block) ||
                    global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(block)) return;
                if ((bool)args.NewValue)
                {
                    block.Loaded += EnableTrimObserver;
                    block.Unloaded += DisableTrimObserver;
                    if (block.IsLoaded) EnableTrimObserver(block, null);
                }
                else
                {
                    block.Loaded -= EnableTrimObserver;
                    block.Unloaded -= DisableTrimObserver;
                    DisableTrimObserver(block, null);
                }
            }

            private static void EnableTrimObserver(object sender, global::System.Windows.RoutedEventArgs args)
            {
                var block = (global::System.Windows.Controls.TextBlock)sender;
                if (global::System.Windows.Data.BindingOperations.IsDataBound(block, ObservedTextProperty)) return;
                // A single self-binding observes edits and recycling without a global LayoutUpdated listener.
                block.SetBinding(ObservedTextProperty, new global::System.Windows.Data.Binding
                {
                    RelativeSource = global::System.Windows.Data.RelativeSource.Self,
                    Path = new global::System.Windows.PropertyPath(global::System.Windows.Controls.TextBlock.TextProperty),
                    Mode = global::System.Windows.Data.BindingMode.OneWay
                });
                block.SizeChanged += RecheckTrimming;
                block.MouseEnter += RecheckTrimming;
                block.GotKeyboardFocus += RecheckTrimming;
            }

            private static void DisableTrimObserver(object sender, global::System.Windows.RoutedEventArgs args)
            {
                var block = (global::System.Windows.Controls.TextBlock)sender;
                block.SizeChanged -= RecheckTrimming;
                block.MouseEnter -= RecheckTrimming;
                block.GotKeyboardFocus -= RecheckTrimming;
                block.ClearValue(TrimMeasurementProperty);
                global::System.Windows.Data.BindingOperations.ClearBinding(block, ObservedTextProperty);
            }

            private static void OnObservedTextChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args) =>
                RefreshTrimmedText((global::System.Windows.Controls.TextBlock)target, args.OldValue, (string)args.NewValue);

            private static void RecheckTrimming(object sender, global::System.Windows.RoutedEventArgs args)
            {
                var block = (global::System.Windows.Controls.TextBlock)sender;
                RefreshTrimmedText(block, block.Text, block.Text);
            }

            private static void RefreshTrimmedText(global::System.Windows.Controls.TextBlock block, object previous, string text)
            {
                var property = global::System.Windows.FrameworkElement.ToolTipProperty;
                var source = global::System.Windows.DependencyPropertyHelper.GetValueSource(block, property);
                var measurement = (TrimMeasurement)block.GetValue(TrimMeasurementProperty);
                // Retire the previous label even if a style now owns the tooltip.
                if (measurement != null && !global::System.Object.ReferenceEquals(measurement.Text, text))
                    measurement.Text = null;

                // A local value, binding (even null) or style always wins. Only undo our own current value.
                if (source.BaseValueSource != global::System.Windows.BaseValueSource.Default ||
                    source.IsCurrent && !global::System.Object.Equals(block.ToolTip, previous)) return;

                if (block.IsLoaded && block.ActualWidth > 0 && !string.IsNullOrEmpty(text) &&
                    block.TextWrapping == global::System.Windows.TextWrapping.NoWrap &&
                    block.TextTrimming != global::System.Windows.TextTrimming.None)
                {
                    if (measurement == null)
                    {
                        measurement = new TrimMeasurement();
                        block.SetValue(TrimMeasurementProperty, measurement);
                    }
                    if (measurement.Measure(block, text) > block.ActualWidth - block.Padding.Left - block.Padding.Right)
                    {
                        if (!global::System.Object.Equals(block.ToolTip, text))
                            block.SetCurrentValue(property, text);
                        return;
                    }
                }
                if (source.IsCurrent) block.ClearValue(property);
            }

            // Only the unconstrained width is reusable. Each resize still tests the current
            // content area, and a recycled block holds at most one measurement.
            private sealed class TrimMeasurement
            {
                internal string Text;
                private global::System.Windows.Media.Typeface typeface;
                private (global::System.Globalization.CultureInfo, global::System.Windows.FlowDirection,
                    double, global::System.Windows.Media.TextFormattingMode, double) format;
                private double width;

                internal double Measure(global::System.Windows.Controls.TextBlock block, string text)
                {
                    var current = (culture: block.Language.GetEquivalentCulture(), block.FlowDirection, block.FontSize,
                        mode: global::System.Windows.Media.TextOptions.GetTextFormattingMode(block),
                        dpi: global::System.Windows.Media.VisualTreeHelper.GetDpi(block).PixelsPerDip);
                    // Anonymous composite families can change in place.
                    if (typeface == null || !global::System.Object.ReferenceEquals(typeface.FontFamily, block.FontFamily) ||
                        typeface.Style != block.FontStyle || typeface.Weight != block.FontWeight ||
                        typeface.Stretch != block.FontStretch || string.IsNullOrEmpty(block.FontFamily.Source))
                        typeface = new global::System.Windows.Media.Typeface(
                            block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch);
                    else if (global::System.Object.ReferenceEquals(Text, text) && format == current)
                        return width;

                    var formatted = new global::System.Windows.Media.FormattedText(text, current.culture,
                        current.FlowDirection, typeface, current.FontSize, global::System.Windows.Media.Brushes.Black, null,
                        current.mode, current.dpi);
                    width = formatted.Width;
                    format = current;
                    Text = text;
                    return width;
                }
            }
        """;
}
