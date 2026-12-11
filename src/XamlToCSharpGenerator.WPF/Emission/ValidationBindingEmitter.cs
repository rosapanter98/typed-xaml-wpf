using System.Text;

namespace XamlToCSharpGenerator.WPF.Emission;

internal static class ValidationBindingEmitter
{
    internal const string HelperName = "__WXSG_ValidationBinding";

    internal static void EmitHelpers(StringBuilder builder, string indent, bool shared = false)
    {
        builder.AppendLine(indent + (shared ? "internal" : "private") + " static class " + HelperName);
        foreach (var line in """
            {
                internal static global::System.Windows.Data.MultiBinding Create<TModel>(
                    string propertyName, bool visibility, bool hidden, object fallback, string location)
                    where TModel : class, global::System.ComponentModel.INotifyDataErrorInfo =>
                    Initialize<TModel>(new global::System.Windows.Data.MultiBinding(), propertyName, visibility, hidden, fallback, location);

                internal static global::System.Windows.Data.MultiBinding Initialize<TModel>(
                    global::System.Windows.Data.MultiBinding binding, string propertyName, bool visibility, bool hidden, object fallback, string location)
                    where TModel : class, global::System.ComponentModel.INotifyDataErrorInfo
                {
                    var observer = new Observer<TModel>(propertyName, visibility, hidden, fallback, location);
                    binding.Mode = global::System.Windows.Data.BindingMode.OneWay;
                    binding.ValidatesOnNotifyDataErrors = false;
                    binding.Converter = observer;
                    if (!global::System.Object.ReferenceEquals(fallback, global::System.Windows.DependencyProperty.UnsetValue))
                        binding.FallbackValue = fallback;
                    binding.Bindings.Add(new global::System.Windows.Data.Binding(".") { ValidatesOnNotifyDataErrors = false });
                    binding.Bindings.Add(new global::System.Windows.Data.Binding(nameof(Observer<TModel>.Revision))
                        { Source = observer, ValidatesOnNotifyDataErrors = false });
                    binding.Bindings.Add(new global::System.Windows.Data.Binding
                        { RelativeSource = global::System.Windows.Data.RelativeSource.Self, ValidatesOnNotifyDataErrors = false });
                    return binding;
                }

                // The named slot lets separately generated views share the current synchronous
                // GetErrors callback. Both its signature and the histories it returns are BCL types.
                private static readonly global::System.LocalDataStoreSlot readScope =
                    global::System.Threading.Thread.GetNamedDataSlot("TypedXaml.Wpf.Validation.ReadScope.v2");
                private static readonly global::System.Predicate<object>[] independent =
                    global::System.Array.Empty<global::System.Predicate<object>>();

                private sealed class BroadcastHistory
                {
                    private readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<object, object> readers =
                        new global::System.Runtime.CompilerServices.ConditionalWeakTable<object, object>();

                    internal bool FirstBroadcast(object reader)
                    {
                        lock (readers)
                        {
                            if (readers.TryGetValue(reader, out _)) return false;
                            readers.Add(reader, readers);
                            return true;
                        }
                    }
                }

                private sealed class RevisionSignal
                {
                    internal global::System.Predicate<object>[] Histories;
                    internal RevisionSignal(global::System.Predicate<object>[] histories) => Histories = histories;

                    internal void Include(global::System.Predicate<object>[] incoming)
                    {
                        // An independent notification refreshes from scratch. Two existing
                        // cascades share one read, which must be able to notify both.
                        if (incoming.Length == 0) Histories = independent;
                        else if (Histories.Length != 0 && !global::System.Object.ReferenceEquals(Histories, incoming))
                            Histories = global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Union(Histories, incoming));
                    }
                }

                private sealed class Observer<TModel> : global::System.Windows.Data.IMultiValueConverter,
                    global::System.ComponentModel.INotifyPropertyChanged
                    where TModel : class, global::System.ComponentModel.INotifyDataErrorInfo
                {
                    private readonly string propertyName;
                    private readonly bool visibility;
                    private readonly global::System.Windows.Visibility hidden;
                    private readonly object fallback;
                    private readonly string location;
                    // WPF can share a sealed binding across style or template targets.
                    private readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                        global::System.Windows.DependencyObject, Observation> targets =
                        new global::System.Runtime.CompilerServices.ConditionalWeakTable<
                            global::System.Windows.DependencyObject, Observation>();
                    private readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                        global::System.Windows.Threading.Dispatcher, Refresh> refreshes =
                        new global::System.Runtime.CompilerServices.ConditionalWeakTable<
                            global::System.Windows.Threading.Dispatcher, Refresh>();
                    private static readonly RevisionSignal initialRevision = new RevisionSignal(independent);

                    public Observer(string propertyName, bool visibility, bool hidden, object fallback, string location)
                    {
                        this.propertyName = propertyName;
                        this.visibility = visibility;
                        this.hidden = hidden ? global::System.Windows.Visibility.Hidden : global::System.Windows.Visibility.Collapsed;
                        this.fallback = fallback;
                        this.location = location;
                    }

                    // WPF subscribes to and reads the synchronous revision binding on its
                    // target's dispatcher. Keep that notification and its histories together.
                    public event global::System.ComponentModel.PropertyChangedEventHandler PropertyChanged
                    {
                        add
                        {
                            var dispatcher = ListeningDispatcher;
                            if (dispatcher != null) RefreshFor(dispatcher).PropertyChanged += value;
                        }
                        remove
                        {
                            var refresh = CurrentRefresh;
                            if (refresh != null) refresh.PropertyChanged -= value;
                        }
                    }

                    public object Revision => CurrentRefresh?.Revision ?? initialRevision;

                    private static global::System.Windows.Threading.Dispatcher ListeningDispatcher =>
                        global::System.Windows.Threading.Dispatcher.FromThread(global::System.Threading.Thread.CurrentThread);

                    private Refresh CurrentRefresh
                    {
                        get
                        {
                            var dispatcher = ListeningDispatcher;
                            return dispatcher != null && refreshes.TryGetValue(dispatcher, out var refresh) ? refresh : null;
                        }
                    }

                    private Refresh RefreshFor(global::System.Windows.Threading.Dispatcher dispatcher) =>
                        refreshes.GetValue(dispatcher, owner => new Refresh(this, owner));

                    private Observation Observe(global::System.Windows.DependencyObject target) =>
                        new Observation(this, RefreshFor(target.Dispatcher));

                    public object Convert(object[] values, global::System.Type targetType, object parameter,
                        global::System.Globalization.CultureInfo culture)
                    {
                        var model = values != null && values.Length > 0 ? values[0] as TModel : null;
                        Observation observation = null;
                        if (values != null && values.Length > 2 && values[2] is global::System.Windows.DependencyObject target)
                        {
                            if (model != null)
                                observation = targets.GetValue(target, Observe);
                            else if (targets.TryGetValue(target, out observation))
                                observation.SetSource(null, null);
                        }

                        if (model is null) return Unavailable();
                        var previous = global::System.Threading.Thread.GetData(readScope);
                        var previousRead = default(ReadState);
                        if (observation != null)
                        {
                            previousRead = observation.EnterRead(model, values[1] as RevisionSignal);
                            global::System.Threading.Thread.SetData(readScope, observation.DuringRead);
                        }
                        try
                        {
                            var errors = model.GetErrors(propertyName);
                            if (errors != null)
                            {
                                foreach (var error in errors)
                                {
                                    if (error is null) continue;
                                    return visibility ? (object)global::System.Windows.Visibility.Visible :
                                        global::System.Convert.ToString(error, culture) ?? string.Empty;
                                }
                            }
                            return Empty();
                        }
                        catch (global::System.Exception error) when (error is global::System.InvalidOperationException ||
                            error is global::System.ArgumentException)
                        {
                            global::System.Diagnostics.PresentationTraceSources.DataBindingSource.TraceEvent(
                                global::System.Diagnostics.TraceEventType.Warning, 401,
                                "TX0401 Validation binding at " + location + " for '" + propertyName +
                                "' could not read errors (" + error.GetType().Name + ").");
                            return Unavailable();
                        }
                        finally
                        {
                            if (observation != null)
                            {
                                global::System.Threading.Thread.SetData(readScope, previous);
                                observation.RestoreRead(previousRead);
                            }
                        }
                    }

                    private object Empty() => visibility ? (object)hidden : string.Empty;

                    private object Unavailable() =>
                        global::System.Object.ReferenceEquals(fallback, global::System.Windows.DependencyProperty.UnsetValue)
                            ? Empty() : global::System.Windows.DependencyProperty.UnsetValue;

                    public object[] ConvertBack(object value, global::System.Type[] targetTypes, object parameter,
                        global::System.Globalization.CultureInfo culture) => throw new global::System.NotSupportedException();

                    private sealed class Refresh
                    {
                        private readonly global::System.WeakReference<Observer<TModel>> owner;
                        private readonly global::System.Windows.Threading.Dispatcher dispatcher;
                        private readonly object refreshLock = new object();
                        private RevisionSignal revision = initialRevision;
                        private RevisionSignal pending;

                        internal Refresh(Observer<TModel> owner, global::System.Windows.Threading.Dispatcher dispatcher)
                        {
                            this.owner = new global::System.WeakReference<Observer<TModel>>(owner);
                            this.dispatcher = dispatcher;
                        }

                        internal event global::System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
                        internal RevisionSignal Revision => global::System.Threading.Volatile.Read(ref revision);

                        internal void Queue(global::System.Predicate<object>[] histories)
                        {
                            if (dispatcher.HasShutdownStarted) return;
                            RevisionSignal next;
                            lock (refreshLock)
                            {
                                if (pending != null)
                                {
                                    pending.Include(histories);
                                    return;
                                }
                                next = pending = new RevisionSignal(histories);
                            }
                            var operation = dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.DataBind,
                                new global::System.Action(() => Publish(next)));
                            operation.Aborted += (_, __) => Cancel(next);
                            if (operation.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)
                                Cancel(next);
                        }

                        private void Publish(RevisionSignal next)
                        {
                            lock (refreshLock)
                            {
                                if (!global::System.Object.ReferenceEquals(pending, next)) return;
                                pending = null;
                                global::System.Threading.Volatile.Write(ref revision, next);
                            }
                            if (owner.TryGetTarget(out var observer))
                                PropertyChanged?.Invoke(observer, new global::System.ComponentModel.PropertyChangedEventArgs(nameof(Revision)));
                        }

                        private void Cancel(RevisionSignal next)
                        {
                            lock (refreshLock)
                                if (global::System.Object.ReferenceEquals(pending, next)) pending = null;
                        }
                    }

                    private struct ReadState
                    {
                        internal TModel Source;
                        internal global::System.Predicate<object>[] Histories;
                        internal bool? MayBroadcast;
                    }

                    private sealed class Observation
                    {
                        private readonly Observer<TModel> owner;
                        private readonly Refresh refresh;
                        private volatile global::System.WeakReference<TModel> source;
                        private RevisionSignal lastRevision;
                        private ReadState read;
                        internal readonly global::System.Func<object, string, object, global::System.Predicate<object>[]> DuringRead;

                        public Observation(Observer<TModel> owner, Refresh refresh)
                        {
                            this.owner = owner;
                            this.refresh = refresh;
                            DuringRead = RouteNotification;
                        }

                        internal ReadState EnterRead(TModel model, RevisionSignal signal)
                        {
                            var previous = read;
                            read = new ReadState { Source = model, Histories = SetSource(model, signal) };
                            return previous;
                        }

                        internal void RestoreRead(ReadState previous) => read = previous;

                        internal global::System.Predicate<object>[] SetSource(TModel next, RevisionSignal signal)
                        {
                            var histories = global::System.Object.ReferenceEquals(lastRevision, signal) ? independent : signal?.Histories ?? independent;
                            lastRevision = signal;
                            TModel previous = null;
                            source?.TryGetTarget(out previous);
                            if (global::System.Object.ReferenceEquals(previous, next)) return histories;
                            if (previous != null)
                                global::System.ComponentModel.ErrorsChangedEventManager.RemoveHandler(previous, OnErrorsChanged);
                            source = next is null ? null : new global::System.WeakReference<TModel>(next);
                            if (next != null)
                                global::System.ComponentModel.ErrorsChangedEventManager.AddHandler(next, OnErrorsChanged);
                            return independent;
                        }

                        private global::System.Predicate<object>[] RouteNotification(object sender, string changedProperty, object recipient)
                        {
                            if (!global::System.Object.ReferenceEquals(read.Source, sender)) return independent;
                            if (!string.IsNullOrEmpty(changedProperty))
                                return string.Equals(changedProperty, owner.propertyName, global::System.StringComparison.Ordinal)
                                    ? null : read.Histories;
                            if (global::System.Object.ReferenceEquals(this, recipient)) return null;

                            // Limit outgoing broadcasts from a read, not incoming updates to a
                            // property. A sibling can change a property that has already been read.
                            if (!read.MayBroadcast.HasValue)
                            {
                                if (read.Histories.Length == 0)
                                    read.Histories = new global::System.Predicate<object>[] { new BroadcastHistory().FirstBroadcast };
                                bool propagate = false;
                                foreach (var firstBroadcast in read.Histories)
                                    propagate |= firstBroadcast(this);
                                read.MayBroadcast = propagate;
                            }
                            return read.MayBroadcast.Value ? read.Histories : null;
                        }

                        private void OnErrorsChanged(object sender, global::System.ComponentModel.DataErrorsChangedEventArgs args)
                        {
                            var observed = source;
                            if (observed is null || !observed.TryGetTarget(out var current) ||
                                !global::System.Object.ReferenceEquals(current, sender))
                                return;

                            var changedProperty = args.PropertyName;
                            var broadcast = string.IsNullOrEmpty(changedProperty);
                            if (!broadcast && !string.Equals(changedProperty, owner.propertyName, global::System.StringComparison.Ordinal))
                                return;

                            var route = global::System.Threading.Thread.GetData(readScope) as
                                global::System.Func<object, string, object, global::System.Predicate<object>[]>;
                            var histories = route is null ? independent : route(sender, changedProperty, this);
                            if (histories != null) refresh.Queue(histories);
                        }
                    }
                }
            }
            """.Split('\n'))
            builder.AppendLine(indent + line.TrimEnd('\r'));
    }
}
