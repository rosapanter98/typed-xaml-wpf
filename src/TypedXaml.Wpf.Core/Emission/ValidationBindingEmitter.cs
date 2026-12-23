using System.Text;

namespace TypedXaml.Wpf.Core.Emission;

internal static class ValidationBindingEmitter
{
    internal const string HelperName = "__WXSG_ValidationBinding";

    internal static void EmitHelpers(StringBuilder builder, string indent, bool shared = false)
    {
        builder.AppendLine(indent + (shared ? "internal" : "private") + " static class " + HelperName);
        foreach (var line in """
            {
                private static readonly global::System.Windows.DependencyPropertyKey RefreshProperty =
                    global::System.Windows.DependencyProperty.RegisterAttachedReadOnly("Refresh", typeof(Pulse),
                        typeof(__WXSG_ValidationBinding), new global::System.Windows.PropertyMetadata(null));

                internal static global::System.Windows.Data.MultiBinding Create<TModel>(
                    string propertyName, global::System.Type resultType, bool hidden, object fallback, string location)
                    where TModel : class, global::System.ComponentModel.INotifyDataErrorInfo =>
                    Initialize<TModel>(new global::System.Windows.Data.MultiBinding(), propertyName, resultType, hidden, fallback, location);

                internal static global::System.Windows.Data.MultiBinding Initialize<TModel>(
                    global::System.Windows.Data.MultiBinding binding, string propertyName, global::System.Type resultType, bool hidden, object fallback, string location)
                    where TModel : class, global::System.ComponentModel.INotifyDataErrorInfo
                {
                    var observer = new Observer<TModel>(propertyName, resultType, hidden, fallback, location);
                    binding.Mode = global::System.Windows.Data.BindingMode.OneWay;
                    binding.ValidatesOnNotifyDataErrors = false;
                    binding.Converter = observer;
                    if (!global::System.Object.ReferenceEquals(fallback, global::System.Windows.DependencyProperty.UnsetValue))
                        binding.FallbackValue = fallback;
                    binding.Bindings.Add(new global::System.Windows.Data.Binding(".") { ValidatesOnNotifyDataErrors = false });
                    binding.Bindings.Add(new global::System.Windows.Data.Binding
                    {
                        Path = new global::System.Windows.PropertyPath(RefreshProperty.DependencyProperty),
                        RelativeSource = global::System.Windows.Data.RelativeSource.Self,
                        Converter = new PulseFilter(observer.Address),
                        ValidatesOnNotifyDataErrors = false
                    });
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

                // The target keeps only an opaque address and pulse identity, never a
                // binding observer, notification history, or validation source.
                private sealed class Pulse
                {
                    internal readonly object Address;
                    internal Pulse(object address) => Address = address;
                }

                private sealed class PulseFilter : global::System.Windows.Data.IValueConverter
                {
                    private readonly object address;
                    internal PulseFilter(object address) => this.address = address;

                    public object Convert(object value, global::System.Type targetType, object parameter,
                        global::System.Globalization.CultureInfo culture) =>
                        value is Pulse pulse && !global::System.Object.ReferenceEquals(pulse.Address, address)
                            ? global::System.Windows.Data.Binding.DoNothing : value;

                    public object ConvertBack(object value, global::System.Type targetType, object parameter,
                        global::System.Globalization.CultureInfo culture) => throw new global::System.NotSupportedException();
                }

                private static readonly object valid = true;
                private static readonly object invalid = false;
                private static readonly object visible = global::System.Windows.Visibility.Visible;
                private static readonly object hiddenValue = global::System.Windows.Visibility.Hidden;
                private static readonly object collapsed = global::System.Windows.Visibility.Collapsed;

                private sealed class Observer<TModel> : global::System.Windows.Data.IMultiValueConverter
                    where TModel : class, global::System.ComponentModel.INotifyDataErrorInfo
                {
                    private readonly string propertyName;
                    private readonly global::System.Type resultType;
                    private readonly object hidden;
                    private readonly object fallback;
                    private readonly string location;
                    // WPF can share a sealed binding across style or template targets.
                    private readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                        global::System.Windows.DependencyObject, Observation> targets =
                        new global::System.Runtime.CompilerServices.ConditionalWeakTable<
                            global::System.Windows.DependencyObject, Observation>();
                    internal readonly object Address = new object();

                    public Observer(string propertyName, global::System.Type resultType, bool hidden, object fallback, string location)
                    {
                        this.propertyName = propertyName;
                        this.resultType = resultType;
                        this.hidden = hidden ? hiddenValue : collapsed;
                        this.fallback = fallback;
                        this.location = location;
                    }

                    private Observation Observe(global::System.Windows.DependencyObject target) =>
                        new Observation(this, target);

                    public object Convert(object[] values, global::System.Type targetType, object parameter,
                        global::System.Globalization.CultureInfo culture)
                    {
                        var model = values != null && values.Length > 0 ? values[0] as TModel : null;
                        Observation observation = null;
                        if (values != null && values.Length > 2 && values[2] is global::System.Windows.DependencyObject target)
                        {
                            if (model != null)
                            {
                                // Avoid allocating a factory delegate on every validation refresh.
                                if (!targets.TryGetValue(target, out observation))
                                    observation = targets.GetValue(target, Observe);
                            }
                            else if (targets.TryGetValue(target, out observation))
                                observation.SetSource(null);
                        }

                        if (model is null) return Unavailable();
                        var previous = global::System.Threading.Thread.GetData(readScope);
                        var previousRead = default(ReadState);
                        if (observation != null)
                        {
                            previousRead = observation.EnterRead(model, values[1] as Pulse);
                            global::System.Threading.Thread.SetData(readScope, observation.DuringRead);
                        }
                        try
                        {
                            var errors = model.GetErrors(propertyName);
                            // Arrays (including string[]) can be read without an IEnumerable enumerator.
                            if (errors is object[] array)
                            {
                                foreach (var error in array)
                                    if (error != null) return Project(error, culture);
                            }
                            else if (errors != null)
                            {
                                foreach (var error in errors)
                                    if (error != null) return Project(error, culture);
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

                    private object Project(object error, global::System.Globalization.CultureInfo culture) =>
                        resultType == typeof(bool) ? invalid :
                        resultType == typeof(global::System.Windows.Visibility) ? visible :
                        global::System.Convert.ToString(error, culture) ?? string.Empty;

                    private object Empty() => resultType == typeof(bool) ? valid :
                        resultType == typeof(global::System.Windows.Visibility) ? hidden : string.Empty;

                    private object Unavailable() =>
                        global::System.Object.ReferenceEquals(fallback, global::System.Windows.DependencyProperty.UnsetValue)
                            ? (resultType == typeof(bool) ? invalid : Empty())
                            : global::System.Windows.DependencyProperty.UnsetValue;

                    public object[] ConvertBack(object value, global::System.Type[] targetTypes, object parameter,
                        global::System.Globalization.CultureInfo culture) => throw new global::System.NotSupportedException();

                    private struct ReadState
                    {
                        internal TModel Source;
                        internal global::System.Predicate<object>[] Histories;
                        internal bool? MayBroadcast;
                    }

                    private sealed class Observation
                    {
                        private readonly Observer<TModel> owner;
                        private readonly global::System.WeakReference<global::System.Windows.DependencyObject> target;
                        private readonly object refreshLock = new object();
                        private readonly global::System.WeakReference<Observation> weakSelf;
                        private volatile global::System.WeakReference<TModel> source;
                        private RevisionSignal pending;
                        private RevisionSignal ready;
                        private ReadState read;
                        internal readonly global::System.Func<object, string, object, global::System.Predicate<object>[]> DuringRead;

                        public Observation(Observer<TModel> owner, global::System.Windows.DependencyObject target)
                        {
                            this.owner = owner;
                            this.target = new global::System.WeakReference<global::System.Windows.DependencyObject>(target);
                            DuringRead = RouteNotification;
                            weakSelf = new global::System.WeakReference<Observation>(this);
                        }

                        internal ReadState EnterRead(TModel model, Pulse notice)
                        {
                            var previous = read;
                            SetSource(model);
                            var histories = independent;
                            lock (refreshLock)
                            {
                                if (ready != null && global::System.Object.ReferenceEquals(ready.Notice, notice))
                                {
                                    histories = ready.Histories;
                                    ready = null;
                                }
                            }
                            read = new ReadState { Source = model, Histories = histories };
                            return previous;
                        }

                        internal void RestoreRead(ReadState previous) => read = previous;

                        internal void SetSource(TModel next)
                        {
                            TModel previous = null;
                            lock (refreshLock)
                            {
                                source?.TryGetTarget(out previous);
                                if (next is null ? source is null : global::System.Object.ReferenceEquals(previous, next)) return;
                                // The weak reference also identifies the current observation of
                                // this model, even if the target later returns to the same model.
                                source = next is null ? null : new global::System.WeakReference<TModel>(next);
                                pending = ready = null;
                            }
                            if (previous != null)
                                global::System.ComponentModel.ErrorsChangedEventManager.RemoveHandler(previous, OnErrorsChanged);
                            if (next != null)
                                global::System.ComponentModel.ErrorsChangedEventManager.AddHandler(next, OnErrorsChanged);
                        }

                        private void Queue(global::System.WeakReference<TModel> observed,
                            global::System.Predicate<object>[] histories)
                        {
                            if (!target.TryGetTarget(out var element)) return;
                            var dispatcher = element.Dispatcher;
                            if (dispatcher is null || dispatcher.HasShutdownStarted) return;

                            RevisionSignal next;
                            lock (refreshLock)
                            {
                                if (!global::System.Object.ReferenceEquals(source, observed)) return;
                                if (pending != null)
                                {
                                    pending.Include(histories);
                                    return;
                                }
                                next = pending = new RevisionSignal(owner.Address, histories, weakSelf);
                            }
                            next.Post(dispatcher);
                        }

                        // Use the revision itself as dispatcher state. A queued refresh must not
                        // retain its observation or publish a later revision after a source swap.
                        private sealed class RevisionSignal
                        {
                            private static readonly global::System.Threading.SendOrPostCallback publish = state =>
                            {
                                var next = (RevisionSignal)state;
                                if (next.observation.TryGetTarget(out var current)) current.Publish(next);
                            };
                            private readonly global::System.WeakReference<Observation> observation;
                            internal readonly Pulse Notice;
                            internal global::System.Predicate<object>[] Histories;

                            internal RevisionSignal(object address, global::System.Predicate<object>[] histories,
                                global::System.WeakReference<Observation> observation)
                            {
                                Notice = new Pulse(address);
                                Histories = histories;
                                this.observation = observation;
                            }

                            internal void Post(global::System.Windows.Threading.Dispatcher dispatcher)
                            {
                                var operation = dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.DataBind,
                                    publish, this);
                                operation.Aborted += OnAborted;
                                if (operation.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)
                                    OnAborted(operation, global::System.EventArgs.Empty);
                            }

                            private void OnAborted(object sender, global::System.EventArgs args)
                            {
                                if (observation.TryGetTarget(out var current)) current.Cancel(this);
                            }

                            internal void Include(global::System.Predicate<object>[] incoming)
                            {
                                // An independent notification refreshes from scratch. Two existing
                                // cascades share one read, which must be able to notify both.
                                if (incoming.Length == 0) Histories = independent;
                                else if (Histories.Length != 0 && !global::System.Object.ReferenceEquals(Histories, incoming))
                                    Histories = global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Union(Histories, incoming));
                            }
                        }

                        private void Publish(RevisionSignal next)
                        {
                            if (!target.TryGetTarget(out var element) || element.IsSealed)
                            {
                                Cancel(next);
                                return;
                            }
                            lock (refreshLock)
                            {
                                if (!global::System.Object.ReferenceEquals(pending, next)) return;
                                pending = null;
                                if (ready != null) next.Include(ready.Histories);
                                ready = next;
                            }
                            element.SetValue(RefreshProperty, next.Notice);
                        }

                        private void Cancel(RevisionSignal next)
                        {
                            lock (refreshLock)
                                if (global::System.Object.ReferenceEquals(pending, next)) pending = null;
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

                            var changedProperty = args?.PropertyName;
                            var broadcast = string.IsNullOrEmpty(changedProperty);
                            if (!broadcast && !string.Equals(changedProperty, owner.propertyName, global::System.StringComparison.Ordinal))
                                return;

                            var route = global::System.Threading.Thread.GetData(readScope) as
                                global::System.Func<object, string, object, global::System.Predicate<object>[]>;
                            var histories = route is null ? independent : route(sender, changedProperty, this);
                            if (histories != null) Queue(observed, histories);
                        }
                    }
                }
            }
            """.Split('\n'))
            builder.AppendLine(indent + line.TrimEnd('\r'));
    }
}
