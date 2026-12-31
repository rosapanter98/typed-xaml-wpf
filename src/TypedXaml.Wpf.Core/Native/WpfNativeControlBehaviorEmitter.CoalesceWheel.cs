namespace TypedXaml.Wpf.Core.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private const string CoalesceWheel = """

            private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                global::System.Windows.Controls.DataGrid, WheelBatch> WheelBatches =
                new global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.Controls.DataGrid, WheelBatch>();

            private static void OnCoalesceWheelChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target is global::System.Windows.Controls.DataGrid grid) ||
                    global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(grid)) return;
                if ((bool)args.NewValue) WheelBatches.Add(grid, new WheelBatch(grid));
                else if (WheelBatches.TryGetValue(grid, out var batch))
                {
                    batch.Detach();
                    WheelBatches.Remove(grid);
                }
            }

            private sealed class WheelBatch
            {
                private readonly global::System.Windows.Controls.DataGrid grid;
                private readonly global::System.Windows.Threading.DispatcherTimer timer =
                    new global::System.Windows.Threading.DispatcherTimer(global::System.Windows.Threading.DispatcherPriority.Input);
                private global::System.Windows.Controls.Primitives.DataGridRowsPresenter panel;
                private global::System.Windows.Controls.ScrollViewer viewer;
                private double target, requested;
                private long last;
                private int fraction;

                internal WheelBatch(global::System.Windows.Controls.DataGrid grid)
                {
                    this.grid = grid;
                    timer.Tick += (sender, args) => Flush();
                    grid.PreviewMouseWheel += Wheel;
                    grid.PreviewMouseDown += Cancel;
                    grid.PreviewKeyDown += Cancel;
                    grid.Unloaded += Cancel;
                    ((global::System.Collections.Specialized.INotifyCollectionChanged)grid.Items).CollectionChanged += Reset;
                }

                internal void Detach()
                {
                    Clear();
                    grid.PreviewMouseWheel -= Wheel;
                    grid.PreviewMouseDown -= Cancel;
                    grid.PreviewKeyDown -= Cancel;
                    grid.Unloaded -= Cancel;
                    ((global::System.Collections.Specialized.INotifyCollectionChanged)grid.Items).CollectionChanged -= Reset;
                }

                private void Reset(object sender, global::System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
                    => Clear();

                private void Cancel(object sender, global::System.Windows.RoutedEventArgs args) => Clear();

                private void Clear()
                {
                    timer.Stop();
                    if (viewer != null) viewer.ScrollChanged -= Scrolled;
                    if (panel != null) panel.Unloaded -= Cancel;
                    panel = null;
                    viewer = null;
                    fraction = 0;
                    last = 0;
                }

                private void Scrolled(object sender, global::System.Windows.Controls.ScrollChangedEventArgs e)
                {
                    // A new viewport, keyboard move or scrollbar drag supersedes any pending target.
                    if (e.OriginalSource == viewer && (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0 ||
                        (e.VerticalChange != 0 && e.VerticalOffset != requested))) Clear();
                }

                private void Wheel(object sender, global::System.Windows.Input.MouseWheelEventArgs e)
                {
                    if (e.Delta == 0 || grid.IsGrouping || !grid.EnableRowVirtualization ||
                        global::System.Windows.Controls.VirtualizingPanel.GetScrollUnit(grid) != global::System.Windows.Controls.ScrollUnit.Item ||
                        global::System.Windows.Input.Keyboard.Modifiers != global::System.Windows.Input.ModifierKeys.None) return;

                    // Only take wheel input over this grid's own logical rows. Leave nested
                    // viewers, headers, custom panels and pixel scrolling to their normal handlers.
                    var node = e.OriginalSource as global::System.Windows.DependencyObject;
                    while (node is global::System.Windows.Media.Visual && node != grid)
                    {
                        if (node is global::System.Windows.Controls.ScrollViewer ||
                            node is global::System.Windows.Controls.DataGrid) return;
                        if (node is global::System.Windows.Controls.Primitives.DataGridRowsPresenter) break;
                        node = global::System.Windows.Media.VisualTreeHelper.GetParent(node);
                    }
                    if (!(node is global::System.Windows.Controls.Primitives.DataGridRowsPresenter rows) ||
                        rows.GetType() != typeof(global::System.Windows.Controls.Primitives.DataGridRowsPresenter) ||
                        global::System.Windows.Controls.ItemsControl.GetItemsOwner(rows) != grid ||
                        !(rows.ScrollOwner is global::System.Windows.Controls.ScrollViewer scroller) ||
                        !scroller.CanContentScroll || !rows.CanVerticallyScroll || scroller.ScrollableHeight <= 0) return;

                    if (rows != panel || scroller != viewer)
                    {
                        Clear();
                        panel = rows;
                        panel.Unloaded += Cancel;
                        viewer = scroller;
                        viewer.ScrollChanged += Scrolled;
                        target = requested = viewer.VerticalOffset;
                    }
                    e.Handled = true;
                    int lines = global::System.Windows.SystemParameters.WheelScrollLines;
                    if (lines < 0) lines = global::System.Math.Max(1, (int)viewer.ViewportHeight);
                    long units = fraction - (long)e.Delta * lines;
                    double end = viewer.ScrollableHeight;
                    target = global::System.Math.Max(0, global::System.Math.Min(end, target + units / 120));
                    fraction = (int)(units % 120);
                    if ((target == 0 && fraction < 0) || (target == end && fraction > 0)) fraction = 0;
                    if (target == requested) return;

                    // Apply isolated notches immediately. Under sustained input keep only
                    // the latest destination, even when the dispatcher is behind.
                    double elapsed = (global::System.Diagnostics.Stopwatch.GetTimestamp() - last) *
                        1000.0 / global::System.Diagnostics.Stopwatch.Frequency;
                    if (last == 0 || elapsed >= 16) Flush();
                    else if (!timer.IsEnabled)
                    {
                        timer.Interval = global::System.TimeSpan.FromMilliseconds(global::System.Math.Ceiling(16 - elapsed));
                        timer.Start();
                    }
                }

                private void Flush()
                {
                    timer.Stop();
                    if (panel == null || target == requested || !panel.IsLoaded || panel.ScrollOwner != viewer) return;
                    last = global::System.Diagnostics.Stopwatch.GetTimestamp();
                    requested = target;
                    // ScrollViewer queues commands. An older command can finish after a newer
                    // burst and overwrite its destination. Set the existing panel's offset directly.
                    panel.SetVerticalOffset(requested);
                }
            }
        """;
}
