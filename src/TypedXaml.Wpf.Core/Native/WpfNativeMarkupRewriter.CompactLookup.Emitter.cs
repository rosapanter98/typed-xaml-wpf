using System.Globalization;
using System.Linq;
using System.Text;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    private string EmitLookupColumn(string label)
    {
        var realLookups = lookupColumns!.Values.Where(c => c.Id >= 0).ToArray();
        var builder = new StringBuilder();
        if (realLookups.Length > 0)
        {
            var name = realLookups[0].Name.LocalName;
            var keys = string.Join("\n", realLookups.Where(c => c.ReadKey is not null).OrderBy(c => c.Id)
                .Select(c => "                case " + c.Id.ToString(CultureInfo.InvariantCulture) + ": { return " + c.ReadKey + "; }"));
            var labels = string.Join("\n", realLookups.Where(c => c.ReadLabel is not null).OrderBy(c => c.Id)
                .Select(c => "                case " + c.Id.ToString(CultureInfo.InvariantCulture) + ": { return " + c.ReadLabel + "; }"));
            var renameProperties = string.Join(" || ", realLookups.Where(c => c.RenameProperty is not null).OrderBy(c => c.Id)
                .Select(c => "(LookupId == " + c.Id.ToString(CultureInfo.InvariantCulture) + " && property.PropertyName == \"" + c.RenameProperty + "\")"));
            var canRename = renameProperties.Length != 0;
            var searchCondition = lookupSearchIds is null ? "" : "owner != null && !readingSearch && (" +
                string.Join(" || ", lookupSearchIds.Values.OrderBy(id => id).Select(id => "LookupId == " + id.ToString(CultureInfo.InvariantCulture))) + ")";
            var checkSearch = lookupSearchIds is null ? "" :
                "var refreshSearch = changed && " + searchCondition + " && SearchChanged(" + behaviorOwner + ".GetSearch(owner)?.Trim());";
            var refreshSearch = lookupSearchIds is null ? "" : "if (refreshSearch && owner != null) " + behaviorOwner + ".LookupChanged(owner);";
            builder.Append($$"""
            public sealed class {{name}} : global::System.Windows.Controls.DataGridComboBoxColumn,
                global::System.Windows.Data.IValueConverter
            {
                public global::System.Windows.Data.Binding ChoicesBinding { get; set; }
                public int LookupId { get; set; } = -1;
                private global::System.Windows.Controls.DataGrid owner;
                private global::System.Windows.Data.Binding selection;
                private global::System.Windows.Data.Binding selectionSource;
                private global::System.Windows.Data.BindingBase clipboardBinding;
                private global::System.ComponentModel.ICollectionView view;
                private readonly object refreshGate = new object();
                private bool refreshPending;
                private bool retryRefresh;
                private long refreshVersion;
                private readonly struct WatchKey : global::System.IEquatable<WatchKey>
                {
                    internal readonly global::System.ComponentModel.INotifyPropertyChanged Source;
                    internal readonly string Name;

                    internal WatchKey(global::System.ComponentModel.INotifyPropertyChanged source, string name)
                    {
                        Source = source;
                        Name = name;
                    }

                    public bool Equals(WatchKey other) =>
                        global::System.Object.ReferenceEquals(Source, other.Source) &&
                        string.Equals(Name, other.Name, global::System.StringComparison.Ordinal);

                    public override bool Equals(object obj) => obj is WatchKey other && Equals(other);

                    public override int GetHashCode() =>
                        unchecked(global::System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Source) * 397) ^
                        global::System.StringComparer.Ordinal.GetHashCode(Name ?? string.Empty);
                }

                private global::System.Collections.Generic.HashSet<WatchKey> watches =
                    new global::System.Collections.Generic.HashSet<WatchKey>();
                private global::System.Collections.Generic.HashSet<WatchKey> nextWatches =
                    new global::System.Collections.Generic.HashSet<WatchKey>();
                // A key can move between choices with the same label while a cell is being edited.
                private readonly struct Choice
                {
                    internal readonly object Item;
                    internal readonly object Label;

                    internal Choice(object item, object label)
                    {
                        Item = item;
                        Label = label;
                    }
                }

                private global::System.Collections.Generic.Dictionary<object, Choice> choices =
                    new global::System.Collections.Generic.Dictionary<object, Choice>();
                private global::System.Collections.Generic.Dictionary<object, Choice> nextChoices =
                    new global::System.Collections.Generic.Dictionary<object, Choice>();

            {{(lookupSearchIds is null ? "" : EmitLookupSearch(name))}}
                private void EnsureSelection()
                {
                    var binding = (SelectedValueBinding ?? SelectedItemBinding) as global::System.Windows.Data.Binding;
                    if (global::System.Object.ReferenceEquals(selectionSource, binding)) return;
                    selectionSource = binding;
                    selection = binding == null ? null : new global::System.Windows.Data.Binding
                    {
                        Path = binding.Path,
                        Mode = global::System.Windows.Data.BindingMode.OneWay,
                        Converter = this
                    };
                }

                public override global::System.Windows.Data.BindingBase ClipboardContentBinding
                {
                    get
                    {
                        if (clipboardBinding != null) return clipboardBinding;
                        EnsureSelection();
                        return selection ?? base.ClipboardContentBinding;
                    }
                    set
                    {
                        clipboardBinding = value;
                        base.ClipboardContentBinding = value;
                    }
                }

                public override object OnCopyingCellClipboardContent(object item)
                {
                    if (clipboardBinding == null && ChoicesBinding != null)
                    {
                        Connect();
                        DrainChanges(apply: true);
                    }
                    return base.OnCopyingCellClipboardContent(item);
                }

                // DataGridColumn is outside the tree. Resolve its source once through its owner,
                // preserving the compiled path descriptors and following DataContext replacement.
                private void Connect()
                {
                    EnsureSelection();
                    if (global::System.Object.ReferenceEquals(owner, DataGridOwner)) return;
                    if (owner != null)
                        global::System.Collections.Specialized.CollectionChangedEventManager.RemoveHandler(owner.Columns, ColumnsChanged);
                    owner = DataGridOwner;
                    if (owner == null || ChoicesBinding == null)
                    {
                        global::System.Windows.Data.BindingOperations.ClearBinding(this, ItemsSourceProperty);
                        return;
                    }
                    global::System.Collections.Specialized.CollectionChangedEventManager.AddHandler(owner.Columns, ColumnsChanged);
                    var path = ChoicesBinding.Path;
                    var count = path.PathParameters.Count;
                    global::System.Windows.PropertyPath choicesPath;
                    if (count == 0)
                        choicesPath = new global::System.Windows.PropertyPath("DataContext." + path.Path);
                    else
                    {
                        var args = new object[count];
                        path.PathParameters.CopyTo(args, 0);
                        choicesPath = new global::System.Windows.PropertyPath("DataContext." + path.Path, args);
                    }
                    try
                    {
                        global::System.Windows.Data.BindingOperations.SetBinding(this, ItemsSourceProperty,
                            new global::System.Windows.Data.Binding
                            {
                                Source = owner, Mode = global::System.Windows.Data.BindingMode.OneWay,
                                Path = choicesPath
                            });
                    }
                    catch
                    {
                        global::System.Collections.Specialized.CollectionChangedEventManager.RemoveHandler(owner.Columns, ColumnsChanged);
                        owner = null;
                        throw;
                    }
                }

                private void ColumnsChanged(object sender, global::System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
                {
                    if (owner == null || owner.Columns.Contains(this)) return;
                    global::System.Collections.Specialized.CollectionChangedEventManager.RemoveHandler(owner.Columns, ColumnsChanged);
                    owner = null;
                    global::System.Windows.Data.BindingOperations.ClearBinding(this, ItemsSourceProperty);
                }

                protected override void OnPropertyChanged(global::System.Windows.DependencyPropertyChangedEventArgs args)
                {
                    base.OnPropertyChanged(args);
                    if (args.Property != ItemsSourceProperty) return;
                    DrainChanges(apply: false);
                    if (view != null)
                        global::System.Collections.Specialized.CollectionChangedEventManager.RemoveHandler(view, ChoicesChanged);
                    view = ItemsSource == null ? null : global::System.Windows.Data.CollectionViewSource.GetDefaultView(ItemsSource);
                    if (view != null)
                        global::System.Collections.Specialized.CollectionChangedEventManager.AddHandler(view, ChoicesChanged);
                    Rebuild();
                }

                // PropertyChanged may be raised on a worker thread. Read keys, labels and
                // view membership only on the dispatcher, including a synchronous copy.
                private void ChoicesChanged(object sender, global::System.EventArgs args)
                {
                    long version;
                    lock (refreshGate)
                    {
                        {{(canRename ? "TrackRenames(sender, args);" : "")}}
                        if (refreshPending) return;
                        refreshPending = true;
                        version = unchecked(++refreshVersion);
                    }
                    ScheduleRefresh(version);
                }

                private void ScheduleRefresh(long version)
                {
                    try
                    {
                        var op = Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.DataBind,
                            (global::System.Action)(() => DrainChanges(apply: true, version)));
                        op.Aborted += (_, __) => DrainChanges(apply: false, version);
                        if (op.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)
                            DrainChanges(apply: false, version);
                    }
                    catch
                    {
                        DrainChanges(apply: false, version);
                        throw;
                    }
                }

                private void DrainChanges(bool apply, long? version = null)
                {
                    {{(canRename ? "global::System.Collections.Generic.HashSet<WatchKey> renames;" : "")}}
                    lock (refreshGate)
                    {
                        // Copy can consume an operation before it runs. Its later callback
                        // or abort must not consume the next batch.
                        if (version.HasValue && (!refreshPending || version.Value != refreshVersion)) return;
                        if (!refreshPending && !retryRefresh) return;
                        refreshPending = false;
                        {{(canRename ? "renames = retryRefresh ? null : pendingRenames; pendingRenames = null;" : "")}}
                        retryRefresh = !apply && version.HasValue;
                    }
                    if (!apply) return;
                    {{(canRename ? "if (renames != null && TryRename(renames)) return;" : "")}}
                    Rebuild();
                }

            {{(canRename ? EmitLookupRename(renameProperties, searchCondition, refreshSearch) : "")}}
                private T Watch<T>(T value, string property)
                {
                    if (!typeof(T).IsValueType && value is global::System.ComponentModel.INotifyPropertyChanged source)
                    {
                        var key = new WatchKey(source, property);
                        if (nextWatches.Add(key) && !watches.Remove(key))
                            global::System.ComponentModel.PropertyChangedEventManager.AddHandler(source, ChoicesChanged, property);
                    }
                    return value;
                }

                private object ReadKey(object item, bool track = true)
                {
                    {{(keys.Length == 0 ? "" : "T Watch<T>(T source, string property) => track ? this.Watch(source, property) : source;")}}
                    switch (LookupId)
                    {
            {{keys}}
                        default: return item;
                    }
                }

                private object ReadLabel(object item{{(canRename ? ", bool track = true" : "")}})
                {
                    {{(canRename ? "T Watch<T>(T source, string property) => track ? this.Watch(source, property) : source;" : "")}}
                    switch (LookupId)
                    {
            {{labels}}
                        // Without a display path the label comes from the item's ToString().
                        // Any of its properties may contribute to that text.
                        default: return Watch(item, string.Empty);
                    }
                }

                private static bool SameLabel(object previous, object current)
                {
                    if (previous == null) return current == null;
                    if (current == null) return false;
                    if (previous is string a && current is string b)
                        return string.Equals(a, b, global::System.StringComparison.Ordinal);
                    if (previous is global::System.DateTimeOffset first && current is global::System.DateTimeOffset second)
                        return first.EqualsExact(second);
                    if (previous is decimal da && current is decimal db)
                        return da == db && da.ToString(global::System.Globalization.CultureInfo.InvariantCulture) == db.ToString(global::System.Globalization.CultureInfo.InvariantCulture);
                    return previous.GetType().IsValueType && global::System.Object.Equals(previous, current);
                }

                private void Rebuild()
                {
                    // A lookup is shared by every row. The first match wins, as in a WPF Selector.
                    {{(canRename ? "indexReady = false;" : "")}}
                    if (view == null && watches.Count == 0 && choices.Count == 0) return;
                    nextChoices.Clear();
                    nextWatches.Clear();
                    try
                    {
                        if (view != null)
                        {
                            foreach (var item in view)
                            {
                                var key = ReadKey(item);
                                if (key != null && !nextChoices.ContainsKey(key))
                                    nextChoices.Add(key, new Choice(item, ReadLabel(item)));
                            }
                        }
                    }
                    catch
                    {
                        watches.UnionWith(nextWatches);
                        nextWatches.Clear();
                        nextChoices.Clear();
                        throw;
                    }
                    if (watches.Count != 0)
                    {
                        foreach (var stale in watches)
                            global::System.ComponentModel.PropertyChangedEventManager.RemoveHandler(stale.Source, ChoicesChanged, stale.Name);
                        watches.Clear();
                    }
                    var swapWatches = watches;
                    watches = nextWatches;
                    nextWatches = swapWatches;

                    var changed = choices.Count != nextChoices.Count;
                    if (!changed)
                    {
                        foreach (var pair in nextChoices)
                        {
                            if (!choices.TryGetValue(pair.Key, out var previous) ||
                                !global::System.Object.ReferenceEquals(previous.Item, pair.Value.Item) ||
                                !SameLabel(previous.Label, pair.Value.Label))
                            {
                                changed = true;
                                break;
                            }
                        }
                    }
                    {{checkSearch}}
                    var swapChoices = choices;
                    choices = nextChoices;
                    nextChoices = swapChoices;
                    // A detached column might never rebuild again. Release retired keys and labels now.
                    nextChoices.Clear();
                    {{(canRename ? "indexReady = ItemsSource is global::System.Collections.Specialized.INotifyCollectionChanged;" : "")}}
                    if (changed) NotifyPropertyChanged("LookupIndex");
                    {{refreshSearch}}
                }

                object global::System.Windows.Data.IValueConverter.Convert(object value, global::System.Type type,
                    object parameter, global::System.Globalization.CultureInfo culture)
                {
                    if (value == null || !choices.TryGetValue(value, out var choice) || choice.Label == null) return "";
                    var textValue = choice.Label;
                    if (textValue is string text) return text;
                    return textValue is global::System.IFormattable formattable
                        ? formattable.ToString(null, culture)
                        : textValue.ToString();
                }

                object global::System.Windows.Data.IValueConverter.ConvertBack(object value, global::System.Type type,
                    object parameter, global::System.Globalization.CultureInfo culture)
                    => global::System.Windows.Data.Binding.DoNothing;

                protected override void RefreshCellContent(global::System.Windows.FrameworkElement element, string propertyName)
                {
                    // The stock refresh code expects a ComboBox. During first realization
                    // the ItemsSource binding can fire before the cell even has content.
                    if (!(element is global::System.Windows.Controls.DataGridCell cell)) return;
                    if (cell.Content is {{label}} text)
                    {
                        if (propertyName == "LookupIndex")
                            text.GetBindingExpression(global::System.Windows.Controls.TextBlock.TextProperty)?.UpdateTarget();
                        else if (propertyName == "SelectedValueBinding" || propertyName == "SelectedItemBinding")
                        {
                            EnsureSelection();
                            if (selection != null)
                                text.SetBinding(global::System.Windows.Controls.TextBlock.TextProperty, selection);
                            else
                                global::System.Windows.Data.BindingOperations.ClearBinding(text, global::System.Windows.Controls.TextBlock.TextProperty);
                        }
                    }
                    else if (cell.Content is Editor editor)
                    {
                        if (propertyName == "ItemsSource") editor.ItemsSource = ItemsSource;
                        else if (propertyName == "LookupIndex") editor.RefreshKey(this);
                        else base.RefreshCellContent(element, propertyName);
                    }
                }

                protected override global::System.Windows.FrameworkElement GenerateElement(
                    global::System.Windows.Controls.DataGridCell cell, object item)
                {
                    Connect();
                    var text = new {{label}}();
                    if (selection != null)
                        text.SetBinding(global::System.Windows.Controls.TextBlock.TextProperty, selection);
                    return text;
                }

                protected override global::System.Windows.FrameworkElement GenerateEditingElement(
                    global::System.Windows.Controls.DataGridCell cell, object item)
                {
                    Connect();
                    var editor = new Editor
                    {
                        IsSynchronizedWithCurrentItem = false
                    };
                    var style = EditingElementStyle;
                    if (style != null) editor.Style = style;
                    var display = DisplayMemberPath;
                    if (!string.IsNullOrEmpty(display)) editor.DisplayMemberPath = display;
                    var valuePath = SelectedValuePath;
                    if (!string.IsNullOrEmpty(valuePath)) editor.SelectedValuePath = valuePath;
                    editor.ItemsSource = ItemsSource;
                    editor.Selection = SelectedValueBinding == null
                        ? global::System.Windows.Controls.Primitives.Selector.SelectedItemProperty
                        : global::System.Windows.Controls.Primitives.Selector.SelectedValueProperty;
                    var editBinding = SelectedValueBinding ?? SelectedItemBinding;
                    if (editBinding != null) editor.SetBinding(editor.Selection, editBinding);
                    return editor;
                }

                private sealed class Editor : global::System.Windows.Controls.ComboBox
                {
                    internal global::System.Windows.DependencyProperty Selection;
                    private bool refreshing;
                    private bool hasPending;
                    private object pending;

                    // A choice can change its key without raising CollectionChanged. Restore
                    // a temporarily missing edit before resolving the row's stored key.
                    internal void RefreshKey({{name}} column)
                    {
                        if (refreshing || Selection != SelectedValueProperty) return;
                        var binding = GetBindingExpression(Selection);
                        if (binding == null) return;
                        var key = hasPending ? pending : SelectedValue;
                        if (key != null && column.choices.TryGetValue(key, out var choice))
                        {
                            // The fallback item can acquire the pending key without changing
                            // SelectedItem or raising SelectionChanged.
                            if (hasPending && !global::System.Object.Equals(SelectedValue, key))
                            {
                                SetCurrentValue(Selection, key);
                                if (global::System.Object.Equals(SelectedValue, key)) { hasPending = false; pending = null; }
                                return;
                            }
                            // Assigning the same SelectedValue again need not change SelectedItem.
                            // Select the new owner of the key without a transient null value.
                            // Keep a selected duplicate when it still owns the right key. Only
                            // Rebuild may change subscriptions for the shared choice index.
                            if (!global::System.Object.ReferenceEquals(SelectedItem, choice.Item) &&
                                !global::System.Object.Equals(column.ReadKey(SelectedItem, track: false), key))
                                SetCurrentValue(SelectedItemProperty, choice.Item);
                            return;
                        }
                        if (hasPending || binding.ParentBinding.Mode == global::System.Windows.Data.BindingMode.OneWayToSource) return;
                        if (binding.IsDirty)
                        {
                            if (key == null) return;
                            // The edited key disappeared. Treat this like a remove/add replacement.
                            pending = key;
                            hasPending = true;
                        }
                        refreshing = true;
                        try { binding.UpdateTarget(); }
                        finally { refreshing = false; }
                    }

                    // A Selector can clear its selection while processing a collection change.
                    // Do not turn that transient null into a row edit, even on immediate commit.
                    protected override void OnItemsChanged(global::System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
                    {
                        var binding = Selection == null ? null : GetBindingExpression(Selection);
                        if (binding == null)
                        {
                            base.OnItemsChanged(args);
                            return;
                        }
                        var dirty = hasPending || binding.IsDirty;
                        var value = hasPending ? pending : GetValue(Selection);
                        var parentBinding = binding.ParentBinding;
                        var oneWayToSource = parentBinding != null &&
                            parentBinding.Mode == global::System.Windows.Data.BindingMode.OneWayToSource;
                        var immediate = parentBinding != null &&
                            parentBinding.Mode != global::System.Windows.Data.BindingMode.OneWay &&
                            parentBinding.Mode != global::System.Windows.Data.BindingMode.OneTime &&
                            args.Action != global::System.Collections.Specialized.NotifyCollectionChangedAction.Add &&
                            (parentBinding.UpdateSourceTrigger == global::System.Windows.Data.UpdateSourceTrigger.PropertyChanged ||
                             (parentBinding.UpdateSourceTrigger == global::System.Windows.Data.UpdateSourceTrigger.Default && binding.BindingGroup == null));
                        refreshing = true;
                        try
                        {
                            if (immediate)
                                global::System.Windows.Data.BindingOperations.ClearBinding(this, Selection);
                            try
                            {
                                base.OnItemsChanged(args);
                            }
                            finally
                            {
                                if (immediate)
                                {
                                    SetBinding(Selection, parentBinding);
                                    binding = GetBindingExpression(Selection);
                                }
                            }
                            if (dirty || oneWayToSource)
                            {
                                SetCurrentValue(Selection, value);
                                if (global::System.Object.Equals(GetValue(Selection), value))
                                {
                                    hasPending = false;
                                    pending = null;
                                    return;
                                }
                                // Keep an outstanding edit across a remove/add replacement.
                                hasPending = true;
                                pending = value;
                            }
                            if (!oneWayToSource) binding?.UpdateTarget();
                        }
                        finally { refreshing = false; }
                    }

                    protected override void OnSelectionChanged(global::System.Windows.Controls.SelectionChangedEventArgs args)
                    {
                        if (!refreshing) { hasPending = false; pending = null; }
                        base.OnSelectionChanged(args);
                    }
                }
            }
            """);
        }
        if (formatConverterName is not null)
        {
            if (builder.Length > 0) builder.AppendLine();
            builder.Append(EmitFormatConverter(formatConverterName));
        }
        return builder.ToString();
    }

    private string EmitLookupRename(string properties, string searchCondition, string refreshSearch) => $$"""
                private bool indexReady;
                private global::System.Collections.Generic.HashSet<WatchKey> pendingRenames;

                private void TrackRenames(object sender, global::System.EventArgs args)
                {
                    // Once a key, collection or wildcard notification requires a full rebuild,
                    // no later rename in this batch can narrow it again. Bound bulk-edit scratch.
                    if (refreshPending && pendingRenames == null) return;
                    if (sender is global::System.ComponentModel.INotifyPropertyChanged source &&
                        args is global::System.ComponentModel.PropertyChangedEventArgs property &&
                        property.GetType() == typeof(global::System.ComponentModel.PropertyChangedEventArgs) &&
                        ({{properties}}) &&
                        (pendingRenames == null || pendingRenames.Count < 256))
                    {
                        if (pendingRenames == null) pendingRenames = new global::System.Collections.Generic.HashSet<WatchKey>();
                        pendingRenames.Add(new WatchKey(source, property.PropertyName));
                    }
                    else pendingRenames = null;
                }

                private bool TryRename(global::System.Collections.Generic.HashSet<WatchKey> renames)
                {
                    if (!indexReady) return false;
                    // If a getter throws, the next batch must recheck every choice.
                    indexReady = false;
                    var index = choices;
                    {{(searchCondition.Length == 0 ? "" : "var term = " + searchCondition + " ? " + behaviorOwner + ".GetSearch(owner)?.Trim() : null;")}}
                    {{(searchCondition.Length == 0 ? "" : "var refreshSearch = false;")}}
                    // Validate the entire batch before mutating the index. Getters can throw,
                    // and a key can move to another item even while its old owner is queued.
                    var updates = new (object Key, Choice Choice)[renames.Count];
                    var count = 0;
                    foreach (var change in renames)
                    {
                        if (!watches.Contains(change)) return false;
                        var key = ReadKey(change.Source, track: false);
                        if (key == null || !index.TryGetValue(key, out var previous) ||
                            !global::System.Object.ReferenceEquals(previous.Item, change.Source)) return false;
                        var label = ReadLabel(change.Source, track: false);
                        if (SameLabel(previous.Label, label)) continue;
                        {{(searchCondition.Length == 0 ? "" : "if (!string.IsNullOrEmpty(term) && MatchesLabel(previous.Label, term) != MatchesLabel(label, term)) refreshSearch = true;")}}
                        updates[count++] = (key, new Choice(change.Source, label));
                    }
                    if (!global::System.Object.ReferenceEquals(index, choices)) return false;
                    indexReady = true;
                    if (count == 0) return true;
                    for (var i = 0; i < count; i++) index[updates[i].Key] = updates[i].Choice;
                    NotifyPropertyChanged("LookupIndex");
                    {{refreshSearch}}
                    return true;
                }

        """;

    private string EmitLookupSearch(string name) => $$"""
                private bool readingSearch;

                private static bool MatchesLabel(object value, string term) =>
                    value is string label && label.IndexOf(term, global::System.StringComparison.CurrentCultureIgnoreCase) >= 0;

                // A rename still repaints cells. Avoid resetting the whole view when
                // all keys are unchanged and both labels answer the current search alike.
                private bool SearchChanged(string term)
                {
                    if (string.IsNullOrEmpty(term)) return false;
                    if (choices.Count != nextChoices.Count) return true;
                    foreach (var pair in nextChoices)
                    {
                        if (!choices.TryGetValue(pair.Key, out var previous)) return true;
                        if (!global::System.Object.ReferenceEquals(previous.Label, pair.Value.Label) &&
                            MatchesLabel(previous.Label, term) != MatchesLabel(pair.Value.Label, term)) return true;
                    }
                    return false;
                }

                private static {{name}} SearchLookup(global::System.Windows.Controls.ItemsControl list, int id, bool drain)
                {
                    foreach (var column in ((global::System.Windows.Controls.DataGrid)list).Columns)
                    {
                        if (!(column is {{name}} lookup) || lookup.LookupId != id) continue;
                        lookup.readingSearch = true;
                        try
                        {
                            lookup.Connect();
                            if (drain) lookup.DrainChanges(apply: true);
                        }
                        finally { lookup.readingSearch = false; }
                        return lookup;
                    }
                    return null;
                }

        """ + (collectionPlans?.Any(p => !p.Find && p.SearchMembers.Any(m => m.LookupId >= 0)) == true ? """
                // Only the matching keys can be retained by a view that outlives its grid.
                internal static global::System.Collections.Generic.HashSet<T> MatchingKeys<T>(
                    global::System.Windows.Controls.ItemsControl list, int id, string term)
                {
                    if (string.IsNullOrEmpty(term)) return null;
                    var lookup = SearchLookup(list, id, drain: false);
                    if (lookup == null) return null;
                    var matches = new global::System.Collections.Generic.HashSet<T>();
                    foreach (var pair in lookup.choices)
                        if (MatchesLabel(pair.Value.Label, term) && pair.Key is T key)
                            matches.Add(key);
                    return matches;
                }

        """ : "") + (collectionPlans?.Any(p => p.Find && p.SearchMembers.Any(m => m.LookupId >= 0)) == true ? """
                // Find probes rows on demand, so use the live index instead of scanning every choice.
                internal static global::System.Predicate<T> FindLabel<T>(
                    global::System.Windows.Controls.ItemsControl list, int id, string term)
                {
                    if (string.IsNullOrEmpty(term)) return _ => false;
                    var lookup = SearchLookup(list, id, drain: true);
                    if (lookup == null) return _ => false;
                    return key => key is object value && lookup.choices.TryGetValue(value, out var choice) &&
                        MatchesLabel(choice.Label, term);
                }

        """ : "");

    private static string EmitFormatConverter(string name) => $$"""
            [global::System.CodeDom.Compiler.GeneratedCodeAttribute("TypedXaml.Wpf.ColumnFormat", "{{typeof(WpfNativeMarkupRewriter).Assembly.GetName().Version}}")]
            internal sealed class {{name}} : global::System.Windows.Data.IValueConverter
            {
                internal static readonly {{name}} Instance = new {{name}}();

                public object Convert(object value, global::System.Type targetType,
                    object parameter, global::System.Globalization.CultureInfo culture)
                {
                    if (targetType == typeof(string) || value == null) return value;
                    if (!(parameter is string format)) return value;
                    try { return string.Format(culture, format, value); }
                    catch (global::System.FormatException) { return value; }
                }

                public object ConvertBack(object value, global::System.Type targetType,
                    object parameter, global::System.Globalization.CultureInfo culture) => value;
            }
        """;
}
