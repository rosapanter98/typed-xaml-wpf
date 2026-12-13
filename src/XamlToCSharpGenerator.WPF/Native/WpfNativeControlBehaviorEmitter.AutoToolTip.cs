namespace XamlToCSharpGenerator.WPF.Native;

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
                // A local value, binding (even null) or style always wins. Only undo our own current value.
                if (source.BaseValueSource != global::System.Windows.BaseValueSource.Default ||
                    source.IsCurrent && !global::System.Object.Equals(block.ToolTip, previous)) return;

                if (block.IsLoaded && block.ActualWidth > 0 && !string.IsNullOrEmpty(text) &&
                    block.TextWrapping == global::System.Windows.TextWrapping.NoWrap &&
                    block.TextTrimming != global::System.Windows.TextTrimming.None)
                {
                    var typeface = new global::System.Windows.Media.Typeface(
                        block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch);
                    var formatted = new global::System.Windows.Media.FormattedText(text, block.Language.GetEquivalentCulture(),
                        block.FlowDirection, typeface, block.FontSize, global::System.Windows.Media.Brushes.Black, null,
                        global::System.Windows.Media.TextOptions.GetTextFormattingMode(block),
                        global::System.Windows.Media.VisualTreeHelper.GetDpi(block).PixelsPerDip);
                    if (formatted.Width > block.ActualWidth - block.Padding.Left - block.Padding.Right)
                    {
                        if (!global::System.Object.Equals(block.ToolTip, text))
                            block.SetCurrentValue(property, text);
                        return;
                    }
                }
                if (source.IsCurrent) block.ClearValue(property);
            }
        """;
}
