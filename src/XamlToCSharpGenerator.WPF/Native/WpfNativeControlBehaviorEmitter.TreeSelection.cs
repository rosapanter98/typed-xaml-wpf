namespace XamlToCSharpGenerator.WPF.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private static string EmitTreeSelection(string owner) => $$"""
            // A binding whose first value is null must still subscribe to the first click.
            private static readonly object NoTreeBinding = new object();
            public static readonly global::System.Windows.DependencyProperty SelectedItemProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("SelectedItem", typeof(object),
                    typeof({{owner}}), new global::System.Windows.FrameworkPropertyMetadata(NoTreeBinding,
                        global::System.Windows.FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTreeSelectionChanged));

            public static object GetSelectedItem(global::System.Windows.Controls.TreeView tree) =>
                tree.GetValue(SelectedItemProperty);

            public static void SetSelectedItem(global::System.Windows.Controls.TreeView tree, object value) =>
                tree.SetValue(SelectedItemProperty, value);

            private static readonly global::System.Windows.DependencyProperty TreeLinkProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("TreeLink", typeof(TreeLink), typeof({{owner}}));

            private static void OnTreeSelectionChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target is global::System.Windows.Controls.TreeView tree) ||
                    global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(tree)) return;
                var link = (TreeLink)tree.GetValue(TreeLinkProperty);
                if (args.NewValue == NoTreeBinding)
                {
                    link?.Detach();
                    tree.ClearValue(TreeLinkProperty);
                    return;
                }
                if (link == null)
                {
                    link = new TreeLink(tree);
                    tree.SetValue(TreeLinkProperty, link);
                }
                link.QueueSelection();
            }

            private sealed class TreeLink
            {
                private readonly global::System.Windows.Controls.TreeView tree;
                private global::System.Windows.Threading.DispatcherOperation pending;
                private bool applying;

                internal TreeLink(global::System.Windows.Controls.TreeView tree)
                {
                    this.tree = tree;
                    tree.Loaded += Loaded;
                    tree.Unloaded += Cancel;
                    tree.SelectedItemChanged += Selected;
                }

                internal void Detach()
                {
                    Cancel(null, null);
                    tree.Loaded -= Loaded;
                    tree.Unloaded -= Cancel;
                    tree.SelectedItemChanged -= Selected;
                }

                private void Loaded(object sender, global::System.Windows.RoutedEventArgs args) => QueueSelection();

                private void Cancel(object sender, global::System.Windows.RoutedEventArgs args)
                {
                    pending?.Abort();
                    pending = null;
                }

                private void Selected(object sender, global::System.Windows.RoutedPropertyChangedEventArgs<object> args)
                {
                    if (!applying && args.OriginalSource == tree && !object.Equals(args.NewValue, GetSelectedItem(tree)))
                        tree.SetCurrentValue(SelectedItemProperty, args.NewValue);
                }

                internal void QueueSelection()
                {
                    if (!tree.IsLoaded || pending != null || object.Equals(tree.SelectedItem, GetSelectedItem(tree))) return;
                    pending = tree.Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Loaded,
                        new global::System.Action(Apply));
                }

                private void Apply()
                {
                    pending = null;
                    var requested = GetSelectedItem(tree);
                    if (!tree.IsLoaded || requested == NoTreeBinding || object.Equals(tree.SelectedItem, requested)) return;
                    applying = true;
                    try
                    {
                        var target = requested ?? tree.SelectedItem;
                        var ancestors = new global::System.Collections.Generic.List<object>();
                        var item = Find(tree, target, false, ancestors) ?? Find(tree, target, true, ancestors);
                        if (item == null) return;
                        item.SetCurrentValue(global::System.Windows.Controls.TreeViewItem.IsSelectedProperty, requested != null);
                        if (requested != null) item.BringIntoView();
                    }
                    finally { applying = false; }
                }

                // Prefer visible containers. Only open a collapsed branch when a visible lookup failed.
                private static global::System.Windows.Controls.TreeViewItem Find(
                    global::System.Windows.Controls.ItemsControl parent, object target, bool reveal,
                    global::System.Collections.Generic.List<object> ancestors)
                {
                    var generator = parent.ItemContainerGenerator;
                    var index = parent.Items.IndexOf(target);
                    if (index >= 0)
                        return generator.ContainerFromIndex(index) as global::System.Windows.Controls.TreeViewItem;
                    for (var i = 0; i < parent.Items.Count; i++)
                    {
                        if (!(generator.ContainerFromIndex(i) is global::System.Windows.Controls.TreeViewItem child) ||
                            !child.HasItems) continue;
                        var open = !child.IsExpanded;
                        if (open && !reveal) continue;
                        // A hierarchical template creates fresh containers for a back-reference.
                        // Check the data on this path only. Other branches can share the same node.
                        var node = parent.Items[i];
                        if (IsAncestor(node, ancestors)) continue;
                        if (open)
                        {
                            child.SetCurrentValue(global::System.Windows.Controls.TreeViewItem.IsExpandedProperty, true);
                            child.UpdateLayout();
                        }
                        ancestors.Add(node);
                        var result = Find(child, target, reveal, ancestors);
                        ancestors.RemoveAt(ancestors.Count - 1);
                        if (result != null) return result;
                        if (open) child.SetCurrentValue(global::System.Windows.Controls.TreeViewItem.IsExpandedProperty, false);
                    }
                    return null;
                }

                private static bool IsAncestor(object node, global::System.Collections.Generic.List<object> ancestors)
                {
                    if (node is global::System.ValueType) return ancestors.Contains(node);
                    foreach (var ancestor in ancestors)
                        if (object.ReferenceEquals(ancestor, node)) return true;
                    return false;
                }
            }
        """;
}
