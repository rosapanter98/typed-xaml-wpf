namespace XamlToCSharpGenerator.WPF.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private const string Searchable = """

            private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                global::System.Windows.Controls.ComboBox, ComboSearch> Searches = new();

            private static void OnSearchableChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target is global::System.Windows.Controls.ComboBox combo) ||
                    global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(combo)) return;
                if ((bool)args.NewValue) Searches.Add(combo, new ComboSearch(combo));
                else if (Searches.TryGetValue(combo, out var search))
                {
                    search.Detach();
                    Searches.Remove(combo);
                }
            }

            private sealed class ComboSearch
            {
                private readonly global::System.Windows.Controls.ComboBox combo;
                private readonly bool madeEditable;
                private readonly bool disabledPrefixSearch;
                private global::System.Collections.IEnumerable source;
                private global::System.ComponentModel.ICollectionView view;
                private global::System.Collections.ArrayList matches;
                private global::System.Windows.Threading.DispatcherOperation pending;
                private bool updating;

                internal ComboSearch(global::System.Windows.Controls.ComboBox combo)
                {
                    this.combo = combo;
                    madeEditable = !combo.IsEditable && !global::System.Windows.Data.BindingOperations.IsDataBound(
                        combo, global::System.Windows.Controls.ComboBox.IsEditableProperty);
                    disabledPrefixSearch = combo.IsTextSearchEnabled && !global::System.Windows.Data.BindingOperations.IsDataBound(
                        combo, global::System.Windows.Controls.ItemsControl.IsTextSearchEnabledProperty);
                    if (madeEditable) combo.SetCurrentValue(global::System.Windows.Controls.ComboBox.IsEditableProperty, true);
                    if (disabledPrefixSearch) combo.SetCurrentValue(global::System.Windows.Controls.ItemsControl.IsTextSearchEnabledProperty, false);
                    combo.AddHandler(global::System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
                        new global::System.Windows.Controls.TextChangedEventHandler(OnTextChanged), true);
                    combo.DropDownClosed += Reset;
                    combo.Unloaded += Reset;
                    ((global::System.Collections.Specialized.INotifyCollectionChanged)combo.Items).CollectionChanged += ItemsChanged;
                }

                internal void Detach()
                {
                    combo.RemoveHandler(global::System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
                        new global::System.Windows.Controls.TextChangedEventHandler(OnTextChanged));
                    combo.DropDownClosed -= Reset;
                    combo.Unloaded -= Reset;
                    ((global::System.Collections.Specialized.INotifyCollectionChanged)combo.Items).CollectionChanged -= ItemsChanged;
                    Reset(null, null);
                    if (madeEditable) combo.InvalidateProperty(global::System.Windows.Controls.ComboBox.IsEditableProperty);
                    if (disabledPrefixSearch) combo.InvalidateProperty(global::System.Windows.Controls.ItemsControl.IsTextSearchEnabledProperty);
                }

                private void OnTextChanged(object sender, global::System.Windows.Controls.TextChangedEventArgs args)
                {
                    if (updating || !combo.IsLoaded || combo.ItemsSource == null ||
                        args.OriginalSource != combo.Template?.FindName("PART_EditableTextBox", combo)) return;
                    QueueSearch();
                }

                private void ItemsChanged(object sender, global::System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
                {
                    // A binding has delivered a new source. Never restore the stale one over it.
                    if (!updating && view != null && combo.ItemsSource != matches) Reset(null, null);
                }

                private void SourceChanged(object sender, global::System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
                    => QueueSearch();

                private void QueueSearch()
                {
                    if (pending != null) return;
                    // Let ComboBox finish synchronizing its text and selection before updating the items.
                    pending = combo.Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.DataBind,
                        new global::System.Action(Search));
                }

                private void Search()
                {
                    pending = null;
                    if (!(combo.Template?.FindName("PART_EditableTextBox", combo) is global::System.Windows.Controls.TextBox editor)
                        || combo.ItemsSource == null || !combo.IsLoaded) return;
                    // SetCurrentValue preserves the binding, but a write-back binding would
                    // publish our temporary list to the model. Leave these sources alone.
                    var binding = global::System.Windows.Data.BindingOperations.GetBindingBase(combo,
                        global::System.Windows.Controls.ItemsControl.ItemsSourceProperty);
                    if (binding != null && !(binding is global::System.Windows.Data.Binding
                        { Mode: global::System.Windows.Data.BindingMode.Default or global::System.Windows.Data.BindingMode.OneWay
                            or global::System.Windows.Data.BindingMode.OneTime })) return;
                    var query = editor.Text;
                    var path = global::System.Windows.Controls.TextSearch.GetTextPath(combo);
                    if (string.IsNullOrEmpty(path)) path = combo.DisplayMemberPath;
                    var members = string.IsNullOrEmpty(path) ? null : path.Split('.');
                    if (query.Length == 0 || (combo.SelectedItem != null && query == Label(combo.SelectedItem, members)))
                    {
                        Reset(null, null);
                        return;
                    }

                    // Never set Filter on the shared default view. Project its visible items in the
                    // same order into a control-local list, with its own WPF view, only during search.
                    if (view == null)
                    {
                        source = combo.ItemsSource;
                        view = global::System.Windows.Data.CollectionViewSource.GetDefaultView(source);
                        global::System.Collections.Specialized.CollectionChangedEventManager.AddHandler(view, SourceChanged);
                        matches = new global::System.Collections.ArrayList();
                    }
                    matches.Clear();
                    foreach (var item in view)
                        if (Label(item, members).IndexOf(query, global::System.StringComparison.CurrentCultureIgnoreCase) >= 0)
                            matches.Add(item);

                    updating = true;
                    try
                    {
                        var start = editor.SelectionStart;
                        var length = editor.SelectionLength;
                        if (combo.ItemsSource == matches) combo.Items.Refresh();
                        else combo.SetCurrentValue(global::System.Windows.Controls.ItemsControl.ItemsSourceProperty, matches);
                        if (editor.IsKeyboardFocused && !combo.IsDropDownOpen)
                            combo.SetCurrentValue(global::System.Windows.Controls.ComboBox.IsDropDownOpenProperty, true);
                        if (editor.Text != query) editor.SetCurrentValue(global::System.Windows.Controls.TextBox.TextProperty, query);
                        editor.Select(start, length);
                    }
                    finally { updating = false; }
                }

                private static string Label(object item, string[] members)
                {
                    if (members != null)
                        foreach (var member in members)
                        {
                            if (item == null) return string.Empty;
                            item = global::System.ComponentModel.TypeDescriptor.GetProperties(item)[member]?.GetValue(item);
                        }
                    return item?.ToString() ?? string.Empty;
                }

                private void Reset(object sender, global::System.EventArgs args)
                {
                    pending?.Abort();
                    pending = null;
                    if (view == null) return;
                    global::System.Collections.Specialized.CollectionChangedEventManager.RemoveHandler(view, SourceChanged);
                    view = null;
                    updating = true;
                    try
                    {
                        if (combo.ItemsSource == matches)
                            combo.SetCurrentValue(global::System.Windows.Controls.ItemsControl.ItemsSourceProperty, source);
                    }
                    finally { updating = false; source = null; matches = null; }
                }
            }
        """;
}
