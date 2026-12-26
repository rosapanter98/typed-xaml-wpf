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
                // Inheritance signals additions, removals and reparenting without
                // polling LayoutUpdated or listening to individual container types.
                private static readonly global::System.Windows.DependencyProperty ScopeProperty =
                    global::System.Windows.DependencyProperty.RegisterAttached("FormDirtyScope", typeof(FormDirtyTracker), typeof({{owner}}),
                        new global::System.Windows.FrameworkPropertyMetadata(null,
                            global::System.Windows.FrameworkPropertyMetadataOptions.Inherits, ScopeChanged, LimitScope));

                private static object LimitScope(global::System.Windows.DependencyObject node, object scope) =>
                    node is global::System.Windows.Controls.DataGrid || node is global::System.Windows.Controls.TreeView ? null : scope;

                private static void ScopeChanged(global::System.Windows.DependencyObject node,
                    global::System.Windows.DependencyPropertyChangedEventArgs args)
                {
                    if (Classify(node) == 0 ||
                        node is global::System.Windows.FrameworkElement fe && fe.TemplatedParent is global::System.Windows.Controls.Control) return;
                    (args.OldValue as FormDirtyTracker)?.ScheduleFieldRefresh();
                    (args.NewValue as FormDirtyTracker)?.ScheduleFieldRefresh();
                }

                private readonly global::System.Windows.FrameworkElement form;
                private readonly global::System.Windows.RoutedEventHandler inputChanged;
                private global::System.Collections.Generic.List<FieldEntry> entries =
                    new global::System.Collections.Generic.List<FieldEntry>();
                private global::System.Windows.Threading.DispatcherOperation pendingRefresh;
                private global::System.WeakReference previousContext;
                // A selected item can itself refer to the view model. Keep a detached
                // baseline alive only for as long as its original model is alive.
                private global::System.Runtime.CompilerServices.ConditionalWeakTable<object,
                    global::System.Collections.Generic.List<FieldEntry>> suspended;
                private bool attached;
                private bool hasSnapshot;
                private bool updating;
                private bool resetting;
                private int revision;

                internal FormDirtyTracker(global::System.Windows.FrameworkElement form)
                {
                    this.form = form;
                    inputChanged = (sender, args) => Recompute(sender);
                    form.Loaded += OnLoaded;
                    form.Unloaded += OnUnloaded;
                    form.DataContextChanged += OnDataContextChanged;
                    form.SetValue(ScopeProperty, this);
                }

                internal void Attach()
                {
                    if (attached) return;
                    attached = true;
                    CancelPendingRefresh();
                    resetting = false;
                    if (!hasSnapshot)
                    {
                        CaptureInitialSnapshot(deferred: false);
                    }
                    else
                    {
                        CaptureSnapshot(preserveExisting: true);
                        Recompute();
                    }
                }

                internal void AttachDeferred()
                {
                    attached = true;
                    hasSnapshot = false;
                    resetting = true;
                    CancelPendingRefresh();
                    pendingRefresh = form.Dispatcher.BeginInvoke(
                        global::System.Windows.Threading.DispatcherPriority.Loaded,
                        new global::System.Action(CompleteDataContextReset));
                }

                internal void Dispose()
                {
                    CancelPendingRefresh();
                    TakeSuspendedSnapshot();
                    DetachEntries(clearList: true);
                    attached = false;
                    hasSnapshot = false;
                    resetting = false;
                    form.Loaded -= OnLoaded;
                    form.Unloaded -= OnUnloaded;
                    form.DataContextChanged -= OnDataContextChanged;
                    form.ClearValue(ScopeProperty);
                }

                internal void OnExternalReset()
                {
                    if (updating || resetting || !hasSnapshot) return;
                    // Save can finish while a tab is hidden. Accept values now, so
                    // subsequent changes before Loaded still count as edits.
                    CancelPendingRefresh();
                    CaptureSnapshot();
                }

                private void OnLoaded(object sender, global::System.Windows.RoutedEventArgs args)
                {
                    Attach();
                }

                private void OnUnloaded(object sender, global::System.Windows.RoutedEventArgs args)
                {
                    if (resetting) CancelPendingRefresh();
                    // Keep baselines across TabControl tab switches / reloads; only detach handlers.
                    DetachEntries(clearList: false);
                    attached = false;
                    resetting = false;
                }

                private void OnDataContextChanged(object sender, global::System.Windows.DependencyPropertyChangedEventArgs args)
                {
                    // A hidden tab can temporarily lose its inherited context. A
                    // rebind to the same draft is not a save or a new baseline.
                    if (hasSnapshot && args.OldValue != null)
                    {
                        previousContext = new global::System.WeakReference(args.OldValue);
                        if (!attached && args.NewValue == null)
                        {
                            // Keep any queued removal so detached fields can retire during the gap.
                            suspended = new global::System.Runtime.CompilerServices.ConditionalWeakTable<object,
                                global::System.Collections.Generic.List<FieldEntry>>();
                            suspended.Add(args.OldValue, entries);
                            entries = new global::System.Collections.Generic.List<FieldEntry>();
                        }
                    }
                    if (suspended != null && args.NewValue != null &&
                        !global::System.Object.ReferenceEquals(previousContext.Target, args.NewValue))
                        TakeSuspendedSnapshot();
                    DetachEntries(clearList: true);
                    hasSnapshot = false;
                    if (attached) AttachDeferred();
                }

                private bool TakeSuspendedSnapshot()
                {
                    if (suspended == null) return false;
                    var snapshot = suspended;
                    suspended = null;
                    var model = previousContext.Target;
                    if (model == null || !snapshot.TryGetValue(model, out var saved)) return false;
                    entries = saved;
                    return true;
                }

                private void CompleteDataContextReset()
                {
                    pendingRefresh = null;
                    if (!attached)
                    {
                        resetting = false;
                        return;
                    }
                    CaptureInitialSnapshot(deferred: true);
                }

                private void CaptureInitialSnapshot(bool deferred)
                {
                    if (suspended != null && form.DataContext == null)
                        return;
                    resetting = true;
                    var pending = suspended;
                    try
                    {
                        var resume = TakeSuspendedSnapshot() && GetIsDirty(form) == true &&
                            global::System.Object.ReferenceEquals(previousContext.Target, form.DataContext);
                        CaptureSnapshot(preserveExisting: resume);
                        hasSnapshot = true;
                    }
                    catch when (pending != null)
                    {
                        // A later tree change can retry a failed reconnect. Keep the
                        // original weak baseline until a traversal actually succeeds.
                        suspended = pending;
                        entries = new global::System.Collections.Generic.List<FieldEntry>();
                        throw;
                    }
                    finally { resetting = false; }
                    var clear = previousContext == null ? deferred :
                        !global::System.Object.ReferenceEquals(previousContext.Target, form.DataContext);
                    previousContext = null;
                    if (clear && GetIsDirty(form) == true)
                        SetDirty(false);
                }

                private void ScheduleFieldRefresh()
                {
                    if ((!hasSnapshot && !attached && suspended == null) || resetting || pendingRefresh != null) return;
                    // Let inherited bindings settle and finish moves within the same form.
                    pendingRefresh = form.Dispatcher.BeginInvoke(
                        global::System.Windows.Threading.DispatcherPriority.Loaded,
                        new global::System.Action(RefreshFields));
                }

                private void RefreshFields()
                {
                    pendingRefresh = null;
                    if (resetting) return;
                    if (!hasSnapshot)
                    {
                        if (suspended != null && previousContext.Target is object model &&
                            suspended.TryGetValue(model, out var saved))
                            RetireRemoved(saved);
                        // Loaded can precede a restored DataContext or a failed traversal.
                        if (attached) CaptureInitialSnapshot(deferred: false);
                        return;
                    }
                    // Retire removed controls even when the tab remains hidden.
                    CaptureSnapshot(preserveExisting: true);
                    Recompute();
                }

                private void CancelPendingRefresh()
                {
                    if (pendingRefresh == null) return;
                    pendingRefresh.Abort();
                    pendingRefresh = null;
                }

                private void RetireRemoved(global::System.Collections.Generic.List<FieldEntry> fields)
                {
                    for (var i = fields.Count - 1; i >= 0; i--)
                    {
                        if (global::System.Object.ReferenceEquals(fields[i].Control.GetValue(ScopeProperty), this)) continue;
                        DetachEntry(fields[i], discard: true);
                        fields.RemoveAt(i);
                    }
                }

                private void CaptureSnapshot(bool preserveExisting = false)
                {
                    global::System.Collections.Generic.Dictionary<global::System.Windows.DependencyObject, FieldEntry> previous = null;
                    if (preserveExisting)
                    {
                        previous = new global::System.Collections.Generic.Dictionary<global::System.Windows.DependencyObject, FieldEntry>();
                        foreach (var entry in entries) previous.Add(entry.Control, entry);
                    }
                    // A custom LogicalChildren getter can throw mid-traversal. Stage all
                    // values before replacing any baseline or installing new listeners.
                    var next = new global::System.Collections.Generic.List<FieldEntry>(entries.Count);
                    try { CaptureFields(next, previous); }
                    catch
                    {
                        foreach (var entry in next)
                            if (entry.Kind == 6 && (previous == null || !previous.ContainsKey(entry.Control)))
                                ((global::System.Security.SecureString)entry.Baseline).Dispose();
                        // An unsuccessful refresh must still release controls that left this form.
                        RetireRemoved(entries);
                        throw;
                    }

                    if (previous == null) DetachEntries(clearList: true);
                    foreach (var entry in next)
                    {
                        previous?.Remove(entry.Control);
                        if (attached) Listen(entry, true);
                    }
                    if (previous != null)
                        foreach (var removed in previous.Values) DetachEntry(removed, discard: true);
                    entries = next;
                }

                private void CaptureFields(global::System.Collections.Generic.List<FieldEntry> next,
                    global::System.Collections.Generic.Dictionary<global::System.Windows.DependencyObject, FieldEntry> previous)
                {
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
                                if (previous != null && previous.TryGetValue(current, out var existing))
                                {
                                    next.Add(existing);
                                }
                                else
                                {
                                    var selection = MultipleItems(current);
                                    var baseline = selection != null ? new MultipleSelection(selection) : ReadValue(current, kind);
                                    next.Add(new FieldEntry(current, kind, baseline));
                                }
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
                    unchecked { revision++; }
                    for (var i = 0; i < entries.Count; i++)
                        DetachEntry(entries[i], clearList);
                    if (clearList) entries.Clear();
                }

                private void DetachEntry(FieldEntry entry, bool discard)
                {
                    Listen(entry, false);
                    if (discard && entry.Kind == 6)
                        ((global::System.Security.SecureString)entry.Baseline).Dispose();
                }

                private void Recompute(object changed = null)
                {
                    if (!attached || resetting) return;
                    // Selection comparisons can run application code which may
                    // replace the model, save, or edit another field synchronously.
                    var version = unchecked(++revision);
                    var dirty = false;
                    for (var i = 0; i < entries.Count; i++)
                    {
                        var entry = entries[i];
                        // A removed field can still raise events until the queued refresh.
                        if (pendingRefresh != null && !global::System.Object.ReferenceEquals(entry.Control.GetValue(ScopeProperty), this))
                            continue;
                        if (entry.Kind == 6 || entry.Baseline is MultipleSelection)
                        {
                            // Don't reread passwords or entire selections on unrelated edits.
                            if (!entry.Changed.HasValue || changed == null || global::System.Object.ReferenceEquals(changed, entry.Control))
                            {
                                var differs = entry.Baseline is MultipleSelection selection
                                    ? !selection.Matches((global::System.Windows.Controls.ListBox)entry.Control)
                                    : !MatchesPassword((global::System.Windows.Controls.PasswordBox)entry.Control,
                                        (global::System.Security.SecureString)entry.Baseline);
                                if (version != revision) return;
                                entry.Changed = differs;
                            }
                            dirty |= entry.Changed == true;
                        }
                        else if (!dirty)
                            dirty = MultipleItems(entry.Control) != null ||
                                !global::System.Object.Equals(ReadValue(entry.Control, entry.Kind), entry.Baseline);
                        if (version != revision) return;
                    }
                    if (dirty != (GetIsDirty(form) == true))
                        SetDirty(dirty);
                }

                private static bool MatchesPassword(global::System.Windows.Controls.PasswordBox box,
                    global::System.Security.SecureString baseline)
                {
                    using (var current = box.SecurePassword)
                    {
                        var length = baseline.Length;
                        if (current.Length != length) return false;
                        if (length == 0) return true;

                        // SecureString has no value comparison. Compare every UTF-16 code
                        // unit (including embedded nulls) without creating managed strings.
                        var left = global::System.Runtime.InteropServices.Marshal.SecureStringToBSTR(baseline);
                        var right = global::System.IntPtr.Zero;
                        try
                        {
                            right = global::System.Runtime.InteropServices.Marshal.SecureStringToBSTR(current);
                            var difference = 0;
                            for (var i = 0; i < length; i++)
                                difference |= global::System.Runtime.InteropServices.Marshal.ReadInt16(left, 2 * i) ^
                                    global::System.Runtime.InteropServices.Marshal.ReadInt16(right, 2 * i);
                            return difference == 0;
                        }
                        finally
                        {
                            global::System.Runtime.InteropServices.Marshal.ZeroFreeBSTR(left);
                            if (right != global::System.IntPtr.Zero)
                                global::System.Runtime.InteropServices.Marshal.ZeroFreeBSTR(right);
                        }
                    }
                }

                private void SetDirty(bool value)
                {
                    var before = updating;
                    updating = true;
                    try { form.SetCurrentValue(IsDirtyProperty, (bool?)value); }
                    finally { updating = before; }
                }

                private void Listen(FieldEntry entry, bool attach)
                {
                    // Reused fields may already be wired during a live tree refresh.
                    if (entry.Listening == attach) return;
                    entry.Listening = attach;
                    // A password or selection can change without events while hidden.
                    if (!attach) entry.Changed = null;
                    var input = (global::System.Windows.UIElement)entry.Control;
                    void Observe(global::System.Windows.RoutedEvent routedEvent)
                    {
                        // The value has changed even if an earlier handler consumed the event.
                        if (attach) input.AddHandler(routedEvent, inputChanged, true);
                        else input.RemoveHandler(routedEvent, inputChanged);
                    }
                    switch (entry.Kind)
                    {
                        case 1:
                            Observe(global::System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent);
                            break;
                        case 2:
                            Observe(global::System.Windows.Controls.Primitives.ToggleButton.CheckedEvent);
                            Observe(global::System.Windows.Controls.Primitives.ToggleButton.UncheckedEvent);
                            Observe(global::System.Windows.Controls.Primitives.ToggleButton.IndeterminateEvent);
                            break;
                        case 3:
                            Observe(global::System.Windows.Controls.Primitives.Selector.SelectionChangedEvent);
                            if (input is global::System.Windows.Controls.ComboBox)
                                Observe(global::System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent);
                            break;
                        case 4:
                            Observe(global::System.Windows.Controls.Primitives.RangeBase.ValueChangedEvent);
                            break;
                        case 5:
                            Observe(global::System.Windows.Controls.DatePicker.SelectedDateChangedEvent);
                            Observe(global::System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent);
                            break;
                        case 6:
                            Observe(global::System.Windows.Controls.PasswordBox.PasswordChangedEvent);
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
                            return ((global::System.Windows.Controls.PasswordBox)control).SecurePassword;
                        default:
                            return null;
                    }
                }

                // A mode switch alone isn't an edit. Keep scalar SelectedValue
                // semantics until a second item is actually selected.
                private static global::System.Collections.IList MultipleItems(global::System.Windows.DependencyObject control) =>
                    control is global::System.Windows.Controls.ListBox list &&
                    list.SelectionMode != global::System.Windows.Controls.SelectionMode.Single &&
                    list.SelectedItems.Count > 1 ? list.SelectedItems : null;

                // SelectedItem describes only the first selection. Selection order
                // can change when an item is deselected and then selected again.
                private sealed class MultipleSelection
                {
                    private readonly object[] original;

                    internal MultipleSelection(global::System.Collections.IList items)
                    {
                        original = new object[items.Count];
                        items.CopyTo(original, 0);
                    }

                    internal bool Matches(global::System.Windows.Controls.ListBox list)
                    {
                        if (list.SelectionMode == global::System.Windows.Controls.SelectionMode.Single ||
                            list.SelectedItems.Count != original.Length) return false;
                        var remaining = new global::System.Collections.Generic.Dictionary<object, int>(original.Length);
                        foreach (var item in original)
                        {
                            var key = item ?? FormDirtyNoSelection;
                            remaining.TryGetValue(key, out var count);
                            remaining[key] = count + 1;
                        }
                        foreach (var item in list.SelectedItems)
                        {
                            var key = item ?? FormDirtyNoSelection;
                            if (!remaining.TryGetValue(key, out var count) || count == 0) return false;
                            remaining[key] = count - 1;
                        }
                        return true;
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
                    internal bool Listening;
                    internal bool? Changed = false;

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
