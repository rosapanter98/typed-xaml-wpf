using System;
using System.Collections.Generic;
using System.Text;

namespace TypedXaml.Wpf.Core.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private static void EmitFindMatcher(WpfNativeCollectionPlan plan, StringBuilder factories, Func<string, string, string> contains)
    {
        factories.AppendLine($"    private static global::System.Predicate<object> Find{plan.Id}(global::System.Windows.Controls.DataGrid grid, string term)");
        factories.AppendLine("    {");
        var matches = new List<string>();
        foreach (var member in plan.SearchMembers)
        {
            if (member.LookupId < 0)
            {
                matches.Add(contains(member.Read, "term"));
                continue;
            }
            // Use the column's display index. Enumerating all labels before each scan
            // would defeat bounded navigation for grids with large choice sets.
            var label = "label" + member.LookupId;
            factories.AppendLine($"        var {label} = {member.LookupType}.FindLabel<{member.KeyType}>(grid, {member.LookupId}, term);");
            matches.Add($"{label}({member.Read})");
        }
        factories.AppendLine("        return item =>");
        factories.AppendLine("        {");
        factories.AppendLine($"            try {{ return item is {plan.RowType} row && ({string.Join(" || ", matches)}); }}");
        factories.AppendLine("            " + RecoverableFilterFailure);
        factories.AppendLine("        };");
        factories.AppendLine("    }");
    }

    private const string GridFindSupport = """
            // Navigation is independent of the view's filter and currency. Never realize
            // intermediate rows, assign selection or move focus to reveal a match.
            private sealed class GridFind
            {
                private readonly global::System.Windows.Controls.DataGrid grid;
                private readonly global::System.Func<global::System.Windows.Controls.DataGrid, string, global::System.Predicate<object>> matcher;
                private global::System.Windows.Threading.DispatcherOperation pending;
                private global::System.Windows.Controls.DataGridRow markedRow;
                private FindMarker marker;
                private string status;
                private int generation;
                private int position = -1;
                private bool active;

                internal GridFind(global::System.Windows.Controls.DataGrid grid,
                    global::System.Func<global::System.Windows.Controls.DataGrid, string, global::System.Predicate<object>> matcher)
                {
                    this.grid = grid;
                    this.matcher = matcher;
                }

                internal void Attach()
                {
                    grid.Loaded += Load;
                    grid.Unloaded += Unload;
                    if (grid.IsLoaded) Load(null, null);
                }

                internal void Detach()
                {
                    grid.Loaded -= Load;
                    grid.Unloaded -= Unload;
                    Unload(null, null);
                }

                private void Load(object sender, global::System.Windows.RoutedEventArgs args)
                {
                    if (active) return;
                    active = true;
                    grid.KeyDown += KeyDown;
                    grid.LoadingRow += LoadingRow;
                    grid.UnloadingRow += UnloadingRow;
                    ((global::System.Collections.Specialized.INotifyCollectionChanged)grid.Items).CollectionChanged += ItemsChanged;
                    ((global::System.ComponentModel.INotifyPropertyChanged)grid.Items).PropertyChanged += EditChanged;
                    Restart();
                }

                private void Unload(object sender, global::System.Windows.RoutedEventArgs args)
                {
                    if (!active) return;
                    active = false;
                    grid.KeyDown -= KeyDown;
                    grid.LoadingRow -= LoadingRow;
                    grid.UnloadingRow -= UnloadingRow;
                    ((global::System.Collections.Specialized.INotifyCollectionChanged)grid.Items).CollectionChanged -= ItemsChanged;
                    ((global::System.ComponentModel.INotifyPropertyChanged)grid.Items).PropertyChanged -= EditChanged;
                    Cancel();
                }

                private void ItemsChanged(object sender, global::System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
                {
                    if (!string.IsNullOrWhiteSpace(GetSearch(grid))) Restart();
                }

                private bool IsEditing => grid.Items is global::System.ComponentModel.IEditableCollectionView view &&
                    (view.IsEditingItem || view.IsAddingNew);

                private void EditChanged(object sender, global::System.ComponentModel.PropertyChangedEventArgs args)
                {
                    // A committed edit need not move the row or reset the view.
                    if ((args.PropertyName == "IsEditingItem" || args.PropertyName == "IsAddingNew" || string.IsNullOrEmpty(args.PropertyName)) &&
                        !IsEditing && !string.IsNullOrWhiteSpace(GetSearch(grid))) Restart();
                }

                private void KeyDown(object sender, global::System.Windows.Input.KeyEventArgs args)
                {
                    if (args.Key != global::System.Windows.Input.Key.F3 || IsEditing || string.IsNullOrWhiteSpace(GetSearch(grid))) return;
                    var keys = args.KeyboardDevice.Modifiers;
                    if (keys != global::System.Windows.Input.ModifierKeys.None && keys != global::System.Windows.Input.ModifierKeys.Shift) return;
                    // A child grid should never drive navigation in an ancestor grid.
                    var source = args.OriginalSource as global::System.Windows.DependencyObject;
                    while (source != grid)
                    {
                        if (source is global::System.Windows.Controls.DataGrid) return;
                        if (source is global::System.Windows.Media.Visual visual) source = global::System.Windows.Media.VisualTreeHelper.GetParent(visual);
                        else if (source is global::System.Windows.FrameworkContentElement content) source = content.Parent;
                        else return;
                    }
                    args.Handled = true;
                    if (pending == null || pending.Status != global::System.Windows.Threading.DispatcherOperationStatus.Pending)
                        Navigate(position, keys == global::System.Windows.Input.ModifierKeys.Shift);
                }

                internal void Restart()
                {
                    if (active) Navigate(-1, false);
                }

                private void Cancel()
                {
                    generation++;
                    position = -1;
                    var op = pending;
                    pending = null;
                    RemoveMarker();
                    Report(null);
                    op?.Abort();
                }

                private void Navigate(int index, bool backwards)
                {
                    var ticket = generation + 1;
                    Cancel();
                    var term = GetSearch(grid)?.Trim();
                    if (ticket != generation || string.IsNullOrEmpty(term)) return;
                    int count = 0, left = 0;
                    global::System.Predicate<object> matches = null;
                    global::System.Action scan = null;
                    Post();

                    void Post()
                    {
                        if (scan == null) scan = Scan;
                        var op = grid.Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Background, scan);
                        if (ticket == generation) pending = op;
                        else op.Abort();
                    }

                    void Scan()
                    {
                        if (ticket != generation) return;
                        pending = null;
                        if (IsEditing) return;
                        if (matches == null)
                        {
                            matches = matcher(grid, term);
                            if (ticket != generation) return;
                            left = count = grid.Items.Count;
                        }
                        var start = global::System.Diagnostics.Stopwatch.GetTimestamp();
                        for (var n = 0; n < 256 && left > 0; n++)
                        {
                            index = backwards ? (index <= 0 ? count - 1 : index - 1) : (index >= count - 1 ? 0 : index + 1);
                            left--;
                            var item = grid.Items[index];
                            var hit = matches(item);
                            // A getter can replace the view, mutate it or change the search term.
                            if (ticket != generation) return;
                            if (hit)
                            {
                                if (IsEditing) { Restart(); return; }
                                Reveal(index, item, count, ticket);
                                return;
                            }
                            if (global::System.Diagnostics.Stopwatch.GetTimestamp() - start >= global::System.Diagnostics.Stopwatch.Frequency / 250)
                                break;
                        }
                        if (left != 0) Post();
                        else Report("No matches");
                    }
                }

                private void Reveal(int index, object item, int count, int ticket)
                {
                    position = index;
                    ScrollToMatch(index, item);
                    if (ticket != generation) return;
                    if (grid.ItemContainerGenerator.ContainerFromIndex(index) is global::System.Windows.Controls.DataGridRow row)
                        ShowMarker(row);
                    var number = index + 1;
                    if (grid.Items is global::System.ComponentModel.IEditableCollectionView view)
                    {
                        if (view.NewItemPlaceholderPosition != global::System.ComponentModel.NewItemPlaceholderPosition.None) count--;
                        if (view.NewItemPlaceholderPosition == global::System.ComponentModel.NewItemPlaceholderPosition.AtBeginning) number--;
                    }
                    Report("Match in row " + number + " of " + count);
                }

                private void ScrollToMatch(int index, object item)
                {
                    var rows = RowsPanel(grid);
                    // Without a DataGridRowsPresenter WPF can measure virtualized cells
                    // against a zero-width viewport. With a row header this can leave
                    // cells blank or throw during arrange. Keep reporting matches and
                    // let LoadingRow outline them without changing the app's panel.
                    if (rows != null && !(rows is global::System.Windows.Controls.Primitives.DataGridRowsPresenter) &&
                        grid.EnableColumnVirtualization && grid.CellsPanelHorizontalOffset > 0) return;

                    // ScrollIntoView(item) searches by equality, so it can reveal the
                    // wrong occurrence of a repeated row and can walk the whole view.
                    if (grid.ItemContainerGenerator.ContainerFromIndex(index) is global::System.Windows.Controls.DataGridRow realized)
                        realized.BringIntoView();
                    else if (rows != null) rows.BringIndexIntoViewPublic(index);
                    else grid.ScrollIntoView(item);
                }

                private global::System.Windows.Controls.VirtualizingPanel RowsPanel(global::System.Windows.DependencyObject parent)
                {
                    var count = global::System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
                    for (var i = 0; i < count; i++)
                    {
                        var child = global::System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                        if (child is global::System.Windows.Controls.VirtualizingPanel rows &&
                            global::System.Windows.Controls.ItemsControl.GetItemsOwner(rows) == grid) return rows;
                        if (!(child is global::System.Windows.Controls.ItemsControl))
                        {
                            var nested = RowsPanel(child);
                            if (nested != null) return nested;
                        }
                    }
                    return null;
                }

                private void LoadingRow(object sender, global::System.Windows.Controls.DataGridRowEventArgs args)
                {
                    if (position >= 0 && args.Row.GetIndex() == position) ShowMarker(args.Row);
                }

                private void UnloadingRow(object sender, global::System.Windows.Controls.DataGridRowEventArgs args)
                {
                    if (markedRow == args.Row) RemoveMarker();
                }

                private void RowLoaded(object sender, global::System.Windows.RoutedEventArgs args)
                {
                    if (sender == markedRow && position >= 0 && markedRow.GetIndex() == position) AddOutline();
                }

                private void ShowMarker(global::System.Windows.Controls.DataGridRow row)
                {
                    if (markedRow == row)
                    {
                        if (marker == null && row.IsLoaded) AddOutline();
                        return;
                    }
                    RemoveMarker();
                    markedRow = row;
                    row.Loaded += RowLoaded;
                    if (row.IsLoaded) AddOutline();
                }

                private void AddOutline()
                {
                    if (marker != null) return;
                    var layer = global::System.Windows.Documents.AdornerLayer.GetAdornerLayer(markedRow);
                    if (layer != null) layer.Add(marker = new FindMarker(markedRow));
                }

                private void RemoveMarker()
                {
                    if (markedRow != null) markedRow.Loaded -= RowLoaded;
                    markedRow = null;
                    var old = marker;
                    marker = null;
                    if (old != null && global::System.Windows.Media.VisualTreeHelper.GetParent(old) is global::System.Windows.Documents.AdornerLayer layer)
                        layer.Remove(old);
                }

                private void Report(string message)
                {
                    if (message == null && status == null) return;
                    var ticket = generation;
                    var property = global::System.Windows.Automation.AutomationProperties.ItemStatusProperty;
                    var source = global::System.Windows.DependencyPropertyHelper.GetValueSource(grid, property);
                    // Authored bindings, style values and later app changes take precedence.
                    if (source.BaseValueSource == global::System.Windows.BaseValueSource.Default && !source.IsExpression &&
                        (!source.IsCurrent || global::System.Object.ReferenceEquals(grid.GetValue(property), status)))
                    {
                        status = message;
                        if (message == null) grid.ClearValue(property);
                        else grid.SetCurrentValue(property, message);
                    }
                    else status = null;
                    if (message != null && ticket == generation)
                        global::System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(grid)?.RaiseNotificationEvent(
                            global::System.Windows.Automation.AutomationNotificationKind.Other,
                            global::System.Windows.Automation.AutomationNotificationProcessing.MostRecent, message, "TypedXaml.GridFind");
                }
            }

            private sealed class FindMarker : global::System.Windows.Documents.Adorner
            {
                private static readonly global::System.Windows.DependencyProperty StrokeProperty =
                    global::System.Windows.DependencyProperty.Register("Stroke", typeof(global::System.Windows.Media.Brush), typeof(FindMarker),
                        new global::System.Windows.FrameworkPropertyMetadata(null, global::System.Windows.FrameworkPropertyMetadataOptions.AffectsRender));

                internal FindMarker(global::System.Windows.Controls.DataGridRow row) : base(row)
                {
                    IsClipEnabled = true;
                    IsHitTestVisible = false;
                    Focusable = false;
                    SnapsToDevicePixels = true;
                    SetResourceReference(StrokeProperty, global::System.Windows.SystemColors.HighlightBrushKey);
                }

                protected override void OnRender(global::System.Windows.Media.DrawingContext drawing)
                {
                    if (ActualWidth < 4 || ActualHeight < 4) return;
                    var bounds = new global::System.Windows.Rect(1.5, 1.5, ActualWidth - 3, ActualHeight - 3);
                    drawing.DrawRectangle(null, new global::System.Windows.Media.Pen(global::System.Windows.SystemColors.HighlightTextBrush, 3), bounds);
                    drawing.DrawRectangle(null, new global::System.Windows.Media.Pen((global::System.Windows.Media.Brush)GetValue(StrokeProperty), 2), bounds);
                }
            }
        """;
}
