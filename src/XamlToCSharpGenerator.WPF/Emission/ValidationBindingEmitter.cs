using System.Text;

namespace XamlToCSharpGenerator.WPF.Emission;

internal static class ValidationBindingEmitter
{
    internal const string HelperName = "__WXSG_ValidationBinding";

    internal static void EmitHelpers(StringBuilder builder, string indent)
    {
        foreach (var line in """
            private static class __WXSG_ValidationBinding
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

                private sealed class Observer<TModel> : global::System.Windows.Data.IMultiValueConverter,
                    global::System.ComponentModel.INotifyPropertyChanged
                    where TModel : class, global::System.ComponentModel.INotifyDataErrorInfo
                {
                    private readonly string propertyName;
                    private readonly bool visibility;
                    private readonly global::System.Windows.Visibility hidden;
                    private readonly object fallback;
                    private readonly string location;
                    // Avoid a refresh loop when GetErrors raises a synchronous event during a read.
                    [global::System.ThreadStatic]
                    private static TModel readingSource;
                    [global::System.ThreadStatic]
                    private static string readingProperty;
                    // WPF can share a sealed binding across style or template targets.
                    private readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                        global::System.Windows.DependencyObject, Observation> targets =
                        new global::System.Runtime.CompilerServices.ConditionalWeakTable<
                            global::System.Windows.DependencyObject, Observation>();
                    private int revision;
                    private int refreshQueued;

                    public Observer(string propertyName, bool visibility, bool hidden, object fallback, string location)
                    {
                        this.propertyName = propertyName;
                        this.visibility = visibility;
                        this.hidden = hidden ? global::System.Windows.Visibility.Hidden : global::System.Windows.Visibility.Collapsed;
                        this.fallback = fallback;
                        this.location = location;
                    }

                    public event global::System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
                    public int Revision => global::System.Threading.Volatile.Read(ref revision);

                    public object Convert(object[] values, global::System.Type targetType, object parameter,
                        global::System.Globalization.CultureInfo culture)
                    {
                        var model = values != null && values.Length > 0 ? values[0] as TModel : null;
                        if (values != null && values.Length > 2 && values[2] is global::System.Windows.DependencyObject target)
                        {
                            if (model != null)
                                targets.GetValue(target, owner => new Observation(this, owner.Dispatcher)).SetSource(model);
                            else if (targets.TryGetValue(target, out var observation))
                                observation.SetSource(null);
                        }

                        if (model is null) return Unavailable();
                        var previousSource = readingSource;
                        var previousProperty = readingProperty;
                        readingSource = model;
                        readingProperty = propertyName;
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
                            readingSource = previousSource;
                            readingProperty = previousProperty;
                        }
                    }

                    private object Empty() => visibility ? (object)hidden : string.Empty;

                    private object Unavailable() =>
                        global::System.Object.ReferenceEquals(fallback, global::System.Windows.DependencyProperty.UnsetValue)
                            ? Empty() : global::System.Windows.DependencyProperty.UnsetValue;

                    private void Invalidate(global::System.Windows.Threading.Dispatcher dispatcher)
                    {
                        if (dispatcher.HasShutdownStarted || global::System.Threading.Interlocked.Exchange(ref refreshQueued, 1) != 0)
                            return;
                        var operation = dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.DataBind,
                            new global::System.Action(PublishRevision));
                        operation.Aborted += ResetPendingRefresh;
                        if (operation.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)
                            ResetPendingRefresh(null, null);
                    }

                    private void PublishRevision()
                    {
                        global::System.Threading.Interlocked.Exchange(ref refreshQueued, 0);
                        global::System.Threading.Interlocked.Increment(ref revision);
                        PropertyChanged?.Invoke(this, new global::System.ComponentModel.PropertyChangedEventArgs(nameof(Revision)));
                    }

                    private void ResetPendingRefresh(object sender, global::System.EventArgs args) =>
                        global::System.Threading.Interlocked.Exchange(ref refreshQueued, 0);

                    public object[] ConvertBack(object value, global::System.Type[] targetTypes, object parameter,
                        global::System.Globalization.CultureInfo culture) => throw new global::System.NotSupportedException();

                    private sealed class Observation
                    {
                        private readonly Observer<TModel> owner;
                        private readonly global::System.Windows.Threading.Dispatcher dispatcher;
                        private volatile global::System.WeakReference<TModel> source;

                        public Observation(Observer<TModel> owner, global::System.Windows.Threading.Dispatcher dispatcher)
                        {
                            this.owner = owner;
                            this.dispatcher = dispatcher;
                        }

                        public void SetSource(TModel next)
                        {
                            TModel previous = null;
                            source?.TryGetTarget(out previous);
                            if (global::System.Object.ReferenceEquals(previous, next)) return;
                            if (previous != null)
                                global::System.ComponentModel.ErrorsChangedEventManager.RemoveHandler(previous, OnErrorsChanged);
                            source = next is null ? null : new global::System.WeakReference<TModel>(next);
                            if (next != null)
                                global::System.ComponentModel.ErrorsChangedEventManager.AddHandler(next, OnErrorsChanged);
                        }

                        private void OnErrorsChanged(object sender, global::System.ComponentModel.DataErrorsChangedEventArgs args)
                        {
                            var observed = source;
                            if (observed is null || !observed.TryGetTarget(out var current) ||
                                !global::System.Object.ReferenceEquals(current, sender))
                                return;

                            var changedProperty = args.PropertyName;
                            var broadcast = string.IsNullOrEmpty(changedProperty);
                            if (global::System.Object.ReferenceEquals(current, readingSource) &&
                                (broadcast || string.Equals(changedProperty, readingProperty, global::System.StringComparison.Ordinal)))
                                return;
                            if (broadcast || string.Equals(changedProperty, owner.propertyName, global::System.StringComparison.Ordinal))
                                owner.Invalidate(dispatcher);
                        }
                    }
                }
            }
            """.Split('\n'))
            builder.AppendLine(indent + line.TrimEnd('\r'));
    }
}
