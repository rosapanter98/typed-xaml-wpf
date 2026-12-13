namespace XamlToCSharpGenerator.WPF.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private static string EmitSelectedItems(string owner) => $$"""
            public static readonly global::System.Windows.DependencyProperty SelectedItemsProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("SelectedItems", typeof(global::System.Collections.IList),
                    typeof({{owner}}), new global::System.Windows.PropertyMetadata(null, OnSelectedItemsChanged));

            public static global::System.Collections.IList GetSelectedItems(global::System.Windows.Controls.Primitives.Selector target) =>
                (global::System.Collections.IList)target.GetValue(SelectedItemsProperty);

            public static void SetSelectedItems(global::System.Windows.Controls.Primitives.Selector target, global::System.Collections.IList value) =>
                target.SetValue(SelectedItemsProperty, value);

            private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                global::System.Windows.Controls.Primitives.Selector, SelectionLink> SelectionLinks = new();

            private static void OnSelectedItemsChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target is global::System.Windows.Controls.Primitives.Selector selector) ||
                    global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(selector)) return;
                if (SelectionLinks.TryGetValue(selector, out var previous))
                {
                    previous.Detach();
                    SelectionLinks.Remove(selector);
                }
                if (args.NewValue == null)
                {
                    if (selector.IsLoaded) RowSelection(selector)?.Clear();
                    return;
                }
                if (!(args.NewValue is global::System.Collections.IList model) || model.IsReadOnly || model.IsFixedSize ||
                    !(model is global::System.Collections.Specialized.INotifyCollectionChanged changes)) return;
                var link = new SelectionLink(selector, model, changes);
                SelectionLinks.Add(selector, link);
                link.Attach();
            }

            private static global::System.Collections.IList RowSelection(global::System.Windows.Controls.Primitives.Selector selector)
            {
                if (selector is global::System.Windows.Controls.ListBox list &&
                    list.SelectionMode != global::System.Windows.Controls.SelectionMode.Single) return list.SelectedItems;
                if (selector is global::System.Windows.Controls.DataGrid grid &&
                    grid.SelectionUnit == global::System.Windows.Controls.DataGridSelectionUnit.FullRow &&
                    grid.SelectionMode == global::System.Windows.Controls.DataGridSelectionMode.Extended) return grid.SelectedItems;
                return null;
            }

            private sealed class SelectionLink
            {
                private readonly global::System.Windows.Controls.Primitives.Selector selector;
                private readonly global::System.Collections.IList model;
                private readonly global::System.Collections.Specialized.INotifyCollectionChanged changes;
                private global::System.Collections.IEnumerable itemsSource;
                private bool connected;
                private bool updating;

                internal SelectionLink(global::System.Windows.Controls.Primitives.Selector selector,
                    global::System.Collections.IList model, global::System.Collections.Specialized.INotifyCollectionChanged changes)
                {
                    this.selector = selector;
                    this.model = model;
                    this.changes = changes;
                }

                internal void Attach()
                {
                    selector.Loaded += Load;
                    selector.Unloaded += Unload;
                    if (selector.IsLoaded) Connect();
                }

                internal void Detach()
                {
                    selector.Loaded -= Load;
                    selector.Unloaded -= Unload;
                    Disconnect();
                }

                private void Load(object sender, global::System.Windows.RoutedEventArgs args) => Connect();
                private void Unload(object sender, global::System.Windows.RoutedEventArgs args) => Disconnect();

                private void Connect()
                {
                    if (connected) return;
                    connected = true;
                    itemsSource = selector.ItemsSource;
                    selector.SelectionChanged += OnSelection;
                    ((global::System.Collections.Specialized.INotifyCollectionChanged)selector.Items).CollectionChanged += OnItems;
                    global::System.Collections.Specialized.CollectionChangedEventManager.AddHandler(changes, OnModel);
                    Apply(null);
                }

                private void Disconnect()
                {
                    if (!connected) return;
                    connected = false;
                    selector.SelectionChanged -= OnSelection;
                    ((global::System.Collections.Specialized.INotifyCollectionChanged)selector.Items).CollectionChanged -= OnItems;
                    global::System.Collections.Specialized.CollectionChangedEventManager.RemoveHandler(changes, OnModel);
                    itemsSource = null;
                }

                private void OnSelection(object sender, global::System.Windows.Controls.SelectionChangedEventArgs args)
                {
                    // A source swap can deselect the old rows before the selection binding has changed.
                    if (updating || !connected || args.OriginalSource != selector || RowSelection(selector) == null ||
                        model == itemsSource) return;
                    if (itemsSource != selector.ItemsSource)
                    {
                        // Let the selection binding follow a DataContext change first. A new search
                        // may instead keep this link alive and replace just the available rows.
                        var removed = args.RemovedItems;
                        if (removed.Count != 0)
                            selector.Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.DataBind,
                                new global::System.Action(() =>
                                {
                                    if (!connected || model == selector.ItemsSource || RowSelection(selector) == null) return;
                                    foreach (var row in removed)
                                        if (!selector.Items.Contains(row))
                                            while (connected && model.Contains(row)) model.Remove(row);
                                }));
                        return;
                    }
                    updating = true;
                    try
                    {
                        foreach (var row in args.RemovedItems)
                            while (connected && model.Contains(row)) model.Remove(row);
                        foreach (var row in args.AddedItems)
                            if (connected && row != global::System.Windows.Data.CollectionView.NewItemPlaceholder &&
                                !model.Contains(row)) model.Add(row);
                    }
                    finally { updating = false; }
                }

                private void OnItems(object sender, global::System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
                {
                    itemsSource = selector.ItemsSource;
                    // WPF reports removed selections. Added rows can satisfy an earlier model selection.
                    if (args.Action == global::System.Collections.Specialized.NotifyCollectionChangedAction.Reset) Apply(null);
                    else if (args.NewItems != null && model.Count != 0)
                        Apply(args.NewItems);
                }

                private void OnModel(object sender, global::System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
                {
                    if (args.Action == global::System.Collections.Specialized.NotifyCollectionChangedAction.Move) return;
                    Apply(args.NewItems, args.OldItems);
                }

                private void Apply(global::System.Collections.IList additions, global::System.Collections.IList removals = null)
                {
                    if (updating || !connected) return;
                    var selected = RowSelection(selector);
                    if (selected == null) return;
                    updating = true;
                    try
                    {
                        if (removals != null)
                        {
                            foreach (var row in removals)
                                if (connected && !model.Contains(row)) selected.Remove(row);
                            if (additions == null) return;
                        }
                        else if (additions == null)
                        {
                            if (model.Count == 0)
                            {
                                if (selected.Count != 0) selected.Clear();
                                return;
                            }
                            for (int i = selected.Count - 1; i >= 0 && connected; i--)
                                if (!model.Contains(selected[i])) selected.RemoveAt(i);
                        }
                        foreach (var row in additions ?? model)
                        {
                            if (!connected) break;
                            if (row != null && row != global::System.Windows.Data.CollectionView.NewItemPlaceholder &&
                                !selected.Contains(row) && (additions == null || model.Contains(row)) &&
                                selector.Items.Contains(row)) selected.Add(row);
                        }
                    }
                    finally { updating = false; }
                }
            }
        """;
}
