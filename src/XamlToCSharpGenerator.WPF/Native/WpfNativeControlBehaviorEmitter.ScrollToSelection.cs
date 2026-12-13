namespace XamlToCSharpGenerator.WPF.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private static string EmitScrollToSelection(string owner) => $$"""
            public static readonly global::System.Windows.DependencyProperty ScrollToSelectionProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("ScrollToSelection", typeof(bool),
                    typeof({{owner}}), new global::System.Windows.PropertyMetadata(false, OnScrollToSelectionChanged));

            public static bool GetScrollToSelection(global::System.Windows.Controls.ListBox list) =>
                (bool)list.GetValue(ScrollToSelectionProperty);

            public static void SetScrollToSelection(global::System.Windows.Controls.ListBox list, bool value) =>
                list.SetValue(ScrollToSelectionProperty, value);

            private static readonly global::System.Windows.DependencyProperty PendingScrollProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("PendingScroll",
                    typeof(PendingScroll), typeof({{owner}}));

            private static void OnScrollToSelectionChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target is global::System.Windows.Controls.ListBox list) ||
                    global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(list)) return;
                if ((bool)args.NewValue)
                {
                    list.Loaded += QueueSelectionScroll;
                    list.SelectionChanged += QueueSelectionScroll;
                    list.Unloaded += CancelSelectionScroll;
                    QueueSelectionScroll(list, null);
                }
                else
                {
                    list.Loaded -= QueueSelectionScroll;
                    list.SelectionChanged -= QueueSelectionScroll;
                    list.Unloaded -= CancelSelectionScroll;
                    CancelSelectionScroll(list, null);
                }
            }

            private static void CancelSelectionScroll(object sender, global::System.Windows.RoutedEventArgs args)
            {
                var list = (global::System.Windows.Controls.ListBox)sender;
                if (list.GetValue(PendingScrollProperty) is PendingScroll pending)
                {
                    pending.Operation.Abort();
                    list.ClearValue(PendingScrollProperty);
                }
            }

            private sealed class PendingScroll
            {
                internal object Item;
                internal global::System.Windows.Threading.DispatcherOperation Operation;
            }

            private static void QueueSelectionScroll(object sender, global::System.Windows.RoutedEventArgs args)
            {
                var list = (global::System.Windows.Controls.ListBox)sender;
                if (!list.IsLoaded || (args != null && args.OriginalSource != sender)) return;

                // In multiple selection SelectedItem can stay on the first row. Follow the
                // latest addition and let removal-only events leave the viewport alone.
                var items = args is global::System.Windows.Controls.SelectionChangedEventArgs change
                    ? change.AddedItems : list.SelectedItems;
                if (items.Count == 0) return;
                var item = items[items.Count - 1];
                if (list.GetValue(PendingScrollProperty) is PendingScroll pending)
                {
                    pending.Item = item;
                    return;
                }

                var scroll = new PendingScroll { Item = item };
                scroll.Operation = list.Dispatcher.BeginInvoke(
                    global::System.Windows.Threading.DispatcherPriority.Loaded, new global::System.Action(() =>
                    {
                        list.ClearValue(PendingScrollProperty);
                        if (list.IsLoaded && GetScrollToSelection(list) && scroll.Item != null &&
                            list.SelectedItems.Contains(scroll.Item))
                            list.ScrollIntoView(scroll.Item);
                    }));
                list.SetValue(PendingScrollProperty, scroll);
            }
        """;
}
