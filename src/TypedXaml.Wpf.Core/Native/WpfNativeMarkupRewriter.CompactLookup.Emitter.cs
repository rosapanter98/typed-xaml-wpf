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
                private global::System.Action refreshCallback;
                private global::System.EventHandler abortCallback;
                private global::System.ComponentModel.ICollectionView view;
                private int refreshPending;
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
                        (global::System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Source) * 397) ^
                        global::System.StringComparer.Ordinal.GetHashCode(Name ?? string.Empty);
                }

                private global::System.Collections.Generic.HashSet<WatchKey> watches =
                    new global::System.Collections.Generic.HashSet<WatchKey>();
                private global::System.Collections.Generic.HashSet<WatchKey> nextWatches =
                    new global::System.Collections.Generic.HashSet<WatchKey>();
                private global::System.Collections.Generic.Dictionary<object, object> choices =
                    new global::System.Collections.Generic.Dictionary<object, object>();
                private global::System.Collections.Generic.Dictionary<object, object> nextChoices =
                    new global::System.Collections.Generic.Dictionary<object, object>();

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
                        if (global::System.Threading.Interlocked.CompareExchange(ref refreshPending, 0, 1) == 1)
                            Rebuild();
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
                    if (view != null)
                        global::System.Collections.Specialized.CollectionChangedEventManager.RemoveHandler(view, ChoicesChanged);
                    view = ItemsSource == null ? null : global::System.Windows.Data.CollectionViewSource.GetDefaultView(ItemsSource);
                    if (view != null)
                        global::System.Collections.Specialized.CollectionChangedEventManager.AddHandler(view, ChoicesChanged);
                    Rebuild();
                }

                // Rebuild once for a burst of additions, removals or key/display notifications.
                // PropertyChanged may be raised on a worker thread.
                private void ChoicesChanged(object sender, global::System.EventArgs args)
                {
                    if (global::System.Threading.Interlocked.Exchange(ref refreshPending, 1) != 0) return;
                    var callback = refreshCallback;
                    if (callback == null)
                        refreshCallback = callback = () =>
                        {
                            global::System.Threading.Interlocked.Exchange(ref refreshPending, 0);
                            Rebuild();
                        };
                    var onAbort = abortCallback;
                    if (onAbort == null)
                        abortCallback = onAbort = (_, __) => global::System.Threading.Interlocked.Exchange(ref refreshPending, 0);
                    global::System.Windows.Threading.DispatcherOperation op;
                    try
                    {
                        op = Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.DataBind, callback);
                    }
                    catch
                    {
                        global::System.Threading.Interlocked.Exchange(ref refreshPending, 0);
                        throw;
                    }
                    op.Aborted += onAbort;
                    if (op.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)
                        global::System.Threading.Interlocked.Exchange(ref refreshPending, 0);
                }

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

                private object ReadKey(object item)
                {
                    switch (LookupId)
                    {
            {{keys}}
                        default: return item;
                    }
                }

                private object ReadLabel(object item)
                {
                    switch (LookupId)
                    {
            {{labels}}
                        default: return item;
                    }
                }

                private static bool SameLabel(object previous, object current)
                {
                    if (previous == null) return current == null;
                    if (current == null) return false;
                    if (previous is string a && current is string b)
                        return string.Equals(a, b, global::System.StringComparison.Ordinal);
                    if (previous is decimal da && current is decimal db)
                        return da == db && da.ToString(global::System.Globalization.CultureInfo.InvariantCulture) == db.ToString(global::System.Globalization.CultureInfo.InvariantCulture);
                    return previous.GetType().IsValueType && global::System.Object.Equals(previous, current);
                }

                private void Rebuild()
                {
                    // A lookup is shared by every row. The first match wins, as in a WPF Selector.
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
                                    nextChoices.Add(key, ReadLabel(item));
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
                            if (!choices.TryGetValue(pair.Key, out var previous) || !SameLabel(previous, pair.Value))
                            {
                                changed = true;
                                break;
                            }
                        }
                    }
                    var swapChoices = choices;
                    choices = nextChoices;
                    nextChoices = swapChoices;
                    if (changed) NotifyPropertyChanged("LookupIndex");
                }

                object global::System.Windows.Data.IValueConverter.Convert(object value, global::System.Type type,
                    object parameter, global::System.Globalization.CultureInfo culture)
                {
                    if (value == null || !choices.TryGetValue(value, out var textValue) || textValue == null) return "";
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
                        else if (propertyName != "LookupIndex") base.RefreshCellContent(element, propertyName);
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

    private static string EmitFormatConverter(string name) => $$"""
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
