namespace TypedXaml.Wpf.Core.Native;

internal static partial class WpfNativeControlBehaviorEmitter
{
    private static string EmitFormDirty(string owner) => $$"""
            private static readonly object FormDirtyNoSelection = new object();

            // A nullable Boolean default ensures the initial False value from a bound
            // ViewModel still transitions null -> false and attaches the dirty tracker.
            public static readonly global::System.Windows.DependencyProperty IsDirtyProperty =
                global::System.Windows.DependencyProperty.RegisterAttached("IsDirty", typeof(bool?), typeof({{owner}}),
                    new global::System.Windows.FrameworkPropertyMetadata(null,
                        global::System.Windows.FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                        OnFormDirtyChanged));

            public static bool? GetIsDirty(global::System.Windows.FrameworkElement element) =>
                (bool?)element.GetValue(IsDirtyProperty);

            public static void SetIsDirty(global::System.Windows.FrameworkElement element, bool? value) =>
                element.SetValue(IsDirtyProperty, value);

            private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                global::System.Windows.FrameworkElement, FormDirtyTracker> FormDirtyTrackers =
                new global::System.Runtime.CompilerServices.ConditionalWeakTable<
                    global::System.Windows.FrameworkElement, FormDirtyTracker>();

            private static void OnFormDirtyChanged(global::System.Windows.DependencyObject target,
                global::System.Windows.DependencyPropertyChangedEventArgs args)
            {
                if (!(target is global::System.Windows.FrameworkElement form) ||
                    global::System.ComponentModel.DesignerProperties.GetIsInDesignMode(form)) return;
                if (args.NewValue == null &&
                    form.ReadLocalValue(IsDirtyProperty) == global::System.Windows.DependencyProperty.UnsetValue)
                {
                    if (FormDirtyTrackers.TryGetValue(form, out var existing))
                    {
                        existing.Dispose();
                        FormDirtyTrackers.Remove(form);
                    }
                    return;
                }
                var tracker = EnsureFormDirtyTracker(form);
                if (args.OldValue is bool oldVal && args.NewValue is bool newVal && oldVal && !newVal)
                    tracker.OnExternalReset();
            }

            private static FormDirtyTracker EnsureFormDirtyTracker(global::System.Windows.FrameworkElement form)
            {
                if (FormDirtyTrackers.TryGetValue(form, out var tracker))
                    return tracker;
                tracker = new FormDirtyTracker(form);
                FormDirtyTrackers.Add(form, tracker);
                if (form.IsLoaded)
                    tracker.AttachDeferred();
                return tracker;
            }

            private static bool HasOwnFormDirty(global::System.Windows.DependencyObject element)
            {
                if (element.ReadLocalValue(IsDirtyProperty) != global::System.Windows.DependencyProperty.UnsetValue)
                    return true;
                var local = element.GetLocalValueEnumerator();
                while (local.MoveNext())
                {
                    var dp = local.Current.Property;
                    if (dp != null && dp.Name == "IsDirty" && dp.OwnerType != null &&
                        dp.OwnerType.Name.StartsWith("__WXSG_Controls_", global::System.StringComparison.Ordinal))
                        return true;
                }
                return false;
            }

            private sealed class FormDirtyTracker
            {
                private readonly global::System.Windows.FrameworkElement form;
                private readonly global::System.Windows.Controls.TextChangedEventHandler textChangedHandler;
                private readonly global::System.Collections.Generic.List<FieldEntry> entries =
                    new global::System.Collections.Generic.List<FieldEntry>();
                private global::System.Windows.Threading.DispatcherOperation pendingReset;
                private bool attached;
                private bool hasSnapshot;
                private bool updating;
                private bool resetting;

                internal FormDirtyTracker(global::System.Windows.FrameworkElement form)
                {
                    this.form = form;
                    textChangedHandler = OnTextChanged;
                    form.Loaded += OnLoaded;
                    form.Unloaded += OnUnloaded;
                    form.DataContextChanged += OnDataContextChanged;
                }

                internal void Attach()
                {
                    if (attached) return;
                    attached = true;
                    CancelPendingReset();
                    resetting = false;
                    if (!hasSnapshot)
                    {
                        CaptureSnapshot();
                        hasSnapshot = true;
                    }
                    else
                    {
                        for (var i = 0; i < entries.Count; i++)
                            Subscribe(entries[i]);
                        Recompute();
                    }
                }

                internal void AttachDeferred()
                {
                    attached = true;
                    hasSnapshot = false;
                    resetting = true;
                    CancelPendingReset();
                    pendingReset = form.Dispatcher.BeginInvoke(
                        global::System.Windows.Threading.DispatcherPriority.Loaded,
                        new global::System.Action(CompleteDataContextReset));
                }

                internal void Dispose()
                {
                    CancelPendingReset();
                    DetachEntries(clearList: true);
                    attached = false;
                    hasSnapshot = false;
                    resetting = false;
                    form.Loaded -= OnLoaded;
                    form.Unloaded -= OnUnloaded;
                    form.DataContextChanged -= OnDataContextChanged;
                }

                internal void OnExternalReset()
                {
                    if (updating || resetting || !attached) return;
                    CaptureSnapshot();
                    hasSnapshot = true;
                }

                private void OnLoaded(object sender, global::System.Windows.RoutedEventArgs args)
                {
                    Attach();
                }

                private void OnUnloaded(object sender, global::System.Windows.RoutedEventArgs args)
                {
                    CancelPendingReset();
                    // Keep baselines across TabControl tab switches / reloads; only detach handlers.
                    DetachEntries(clearList: false);
                    attached = false;
                    resetting = false;
                }

                private void OnDataContextChanged(object sender, global::System.Windows.DependencyPropertyChangedEventArgs args)
                {
                    hasSnapshot = false;
                    if (!attached)
                    {
                        DetachEntries(clearList: true);
                        return;
                    }
                    resetting = true;
                    CancelPendingReset();
                    pendingReset = form.Dispatcher.BeginInvoke(
                        global::System.Windows.Threading.DispatcherPriority.Loaded,
                        new global::System.Action(CompleteDataContextReset));
                }

                private void CompleteDataContextReset()
                {
                    pendingReset = null;
                    if (!attached)
                    {
                        resetting = false;
                        return;
                    }
                    CaptureSnapshot();
                    hasSnapshot = true;
                    resetting = false;
                    if (GetIsDirty(form) == true)
                        SetDirty(false);
                }

                private void CancelPendingReset()
                {
                    if (pendingReset != null)
                    {
                        pendingReset.Abort();
                        pendingReset = null;
                    }
                }

                private void CaptureSnapshot()
                {
                    DetachEntries(clearList: true);
                    var visited = new global::System.Collections.Generic.HashSet<global::System.Windows.DependencyObject>();
                    var queue = new global::System.Collections.Generic.Queue<global::System.Windows.DependencyObject>();
                    queue.Enqueue(form);
                    while (queue.Count != 0)
                    {
                        var current = queue.Dequeue();
                        if (!visited.Add(current)) continue;
                        if (!global::System.Object.ReferenceEquals(current, form) && HasOwnFormDirty(current)) continue;
                        if (current is global::System.Windows.Controls.DataGrid ||
                            current is global::System.Windows.Controls.TreeView) continue;

                        var kind = Classify(current);
                        if (kind != 0)
                        {
                            var fe = current as global::System.Windows.FrameworkElement;
                            if (fe == null || !(fe.TemplatedParent is global::System.Windows.Controls.Control))
                            {
                                var entry = new FieldEntry(current, kind, ReadValue(current, kind));
                                Subscribe(entry);
                                entries.Add(entry);
                            }
                            continue;
                        }

                        if (current is global::System.Windows.Media.Visual ||
                            current is global::System.Windows.Media.Media3D.Visual3D)
                        {
                            var count = global::System.Windows.Media.VisualTreeHelper.GetChildrenCount(current);
                            for (var i = 0; i < count; i++)
                                queue.Enqueue(global::System.Windows.Media.VisualTreeHelper.GetChild(current, i));
                        }

                        foreach (var child in global::System.Windows.LogicalTreeHelper.GetChildren(current))
                        {
                            if (child is global::System.Windows.DependencyObject dep)
                                queue.Enqueue(dep);
                        }
                    }
                }

                private void DetachEntries(bool clearList)
                {
                    for (var i = 0; i < entries.Count; i++)
                        Unsubscribe(entries[i]);
                    if (clearList) entries.Clear();
                }

                private void Recompute()
                {
                    if (!attached || resetting) return;
                    var dirty = false;
                    for (var i = 0; i < entries.Count; i++)
                    {
                        var entry = entries[i];
                        if (!global::System.Object.Equals(ReadValue(entry.Control, entry.Kind), entry.Baseline))
                        {
                            dirty = true;
                            break;
                        }
                    }
                    if (dirty != (GetIsDirty(form) == true))
                        SetDirty(dirty);
                }

                private void SetDirty(bool value)
                {
                    updating = true;
                    try { form.SetCurrentValue(IsDirtyProperty, (bool?)value); }
                    finally { updating = false; }
                }

                private void OnTextChanged(object sender, global::System.Windows.Controls.TextChangedEventArgs args) => Recompute();
                private void OnRoutedChanged(object sender, global::System.Windows.RoutedEventArgs args) => Recompute();
                private void OnSelectionChanged(object sender, global::System.Windows.Controls.SelectionChangedEventArgs args) => Recompute();
                private void OnRangeValueChanged(object sender, global::System.Windows.RoutedPropertyChangedEventArgs<double> args) => Recompute();

                private void Subscribe(FieldEntry entry)
                {
                    switch (entry.Kind)
                    {
                        case 1:
                            ((global::System.Windows.Controls.TextBox)entry.Control).TextChanged += OnTextChanged;
                            break;
                        case 2:
                            var toggle = (global::System.Windows.Controls.Primitives.ToggleButton)entry.Control;
                            toggle.Checked += OnRoutedChanged;
                            toggle.Unchecked += OnRoutedChanged;
                            toggle.Indeterminate += OnRoutedChanged;
                            break;
                        case 3:
                            var sel = (global::System.Windows.Controls.Primitives.Selector)entry.Control;
                            sel.SelectionChanged += OnSelectionChanged;
                            if (sel is global::System.Windows.Controls.ComboBox combo)
                                combo.AddHandler(global::System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, textChangedHandler);
                            break;
                        case 4:
                            ((global::System.Windows.Controls.Primitives.RangeBase)entry.Control).ValueChanged += OnRangeValueChanged;
                            break;
                        case 5:
                            var picker = (global::System.Windows.Controls.DatePicker)entry.Control;
                            picker.SelectedDateChanged += OnSelectionChanged;
                            picker.AddHandler(global::System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, textChangedHandler);
                            break;
                        case 6:
                            ((global::System.Windows.Controls.PasswordBox)entry.Control).PasswordChanged += OnRoutedChanged;
                            break;
                    }
                }

                private void Unsubscribe(FieldEntry entry)
                {
                    switch (entry.Kind)
                    {
                        case 1:
                            ((global::System.Windows.Controls.TextBox)entry.Control).TextChanged -= OnTextChanged;
                            break;
                        case 2:
                            var toggle = (global::System.Windows.Controls.Primitives.ToggleButton)entry.Control;
                            toggle.Checked -= OnRoutedChanged;
                            toggle.Unchecked -= OnRoutedChanged;
                            toggle.Indeterminate -= OnRoutedChanged;
                            break;
                        case 3:
                            var sel = (global::System.Windows.Controls.Primitives.Selector)entry.Control;
                            sel.SelectionChanged -= OnSelectionChanged;
                            if (sel is global::System.Windows.Controls.ComboBox combo)
                                combo.RemoveHandler(global::System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, textChangedHandler);
                            break;
                        case 4:
                            ((global::System.Windows.Controls.Primitives.RangeBase)entry.Control).ValueChanged -= OnRangeValueChanged;
                            break;
                        case 5:
                            var picker = (global::System.Windows.Controls.DatePicker)entry.Control;
                            picker.SelectedDateChanged -= OnSelectionChanged;
                            picker.RemoveHandler(global::System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, textChangedHandler);
                            break;
                        case 6:
                            ((global::System.Windows.Controls.PasswordBox)entry.Control).PasswordChanged -= OnRoutedChanged;
                            break;
                    }
                }

                private static int Classify(global::System.Windows.DependencyObject node)
                {
                    if (node is global::System.Windows.Controls.TextBox) return 1;
                    if (node is global::System.Windows.Controls.PasswordBox) return 6;
                    if (node is global::System.Windows.Controls.DatePicker) return 5;
                    if (node is global::System.Windows.Controls.Primitives.ToggleButton) return 2;
                    if (node is global::System.Windows.Controls.Primitives.Selector &&
                        !(node is global::System.Windows.Controls.TabControl) &&
                        !(node is global::System.Windows.Controls.DataGrid)) return 3;
                    if (node is global::System.Windows.Controls.Primitives.RangeBase &&
                        !(node is global::System.Windows.Controls.Primitives.ScrollBar) &&
                        !(node is global::System.Windows.Controls.ProgressBar)) return 4;
                    return 0;
                }

                private static object ReadValue(global::System.Windows.DependencyObject control, int kind)
                {
                    switch (kind)
                    {
                        case 1:
                            return ((global::System.Windows.Controls.TextBox)control).Text ?? string.Empty;
                        case 2:
                            return ((global::System.Windows.Controls.Primitives.ToggleButton)control).IsChecked;
                        case 3:
                            var selector = (global::System.Windows.Controls.Primitives.Selector)control;
                            var value = selector.SelectedValue ?? selector.SelectedItem;
                            var selVal = value != null
                                ? value
                                : (selector.SelectedIndex >= 0 ? (object)new SelectorIndex(selector.SelectedIndex) : FormDirtyNoSelection);
                            if (selector is global::System.Windows.Controls.ComboBox comboBox && comboBox.IsEditable)
                                return new PairSnapshot(selVal, comboBox.Text ?? string.Empty);
                            return selVal;
                        case 4:
                            return ((global::System.Windows.Controls.Primitives.RangeBase)control).Value;
                        case 5:
                            var datePicker = (global::System.Windows.Controls.DatePicker)control;
                            return new PairSnapshot(datePicker.SelectedDate, datePicker.Text ?? string.Empty);
                        case 6:
                            return ((global::System.Windows.Controls.PasswordBox)control).Password ?? string.Empty;
                        default:
                            return null;
                    }
                }

                private readonly struct SelectorIndex : global::System.IEquatable<SelectorIndex>
                {
                    private readonly int index;
                    internal SelectorIndex(int index) => this.index = index;
                    public bool Equals(SelectorIndex other) => index == other.index;
                    public override bool Equals(object obj) => obj is SelectorIndex other && Equals(other);
                    public override int GetHashCode() => index;
                }

                private readonly struct PairSnapshot : global::System.IEquatable<PairSnapshot>
                {
                    private readonly object first;
                    private readonly string second;
                    internal PairSnapshot(object first, string second) { this.first = first; this.second = second; }
                    public bool Equals(PairSnapshot other) =>
                        global::System.Object.Equals(first, other.first) &&
                        string.Equals(second, other.second, global::System.StringComparison.Ordinal);
                    public override bool Equals(object obj) => obj is PairSnapshot other && Equals(other);
                    public override int GetHashCode() =>
                        ((first == null ? 0 : first.GetHashCode()) * 397) ^
                        (second == null ? 0 : global::System.StringComparer.Ordinal.GetHashCode(second));
                }

                private sealed class FieldEntry
                {
                    internal readonly global::System.Windows.DependencyObject Control;
                    internal readonly int Kind;
                    internal readonly object Baseline;

                    internal FieldEntry(global::System.Windows.DependencyObject control, int kind, object baseline)
                    {
                        Control = control;
                        Kind = kind;
                        Baseline = baseline;
                    }
                }
            }
        """;
}
