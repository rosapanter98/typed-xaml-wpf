using System.Text;

namespace XamlToCSharpGenerator.WPF.Emission;

internal static class AsyncBindingEmitter
{
    internal const string HelperName = "__WXSG_AsyncBinding";

    internal static void EmitHelpers(StringBuilder builder, string indent, bool shared = false)
    {
        builder.AppendLine(indent + (shared ? "internal" : "private") + " static class " + HelperName);
        foreach (var line in """
            {
                internal static global::System.Windows.Data.MultiBinding Create(
                    global::System.Windows.Data.Binding taskBinding,
                    global::System.Func<global::System.Threading.Tasks.Task, object> read,
                    bool status, object fallback, object targetNull, string location) =>
                    Initialize(new global::System.Windows.Data.MultiBinding(), taskBinding, read, status, fallback, targetNull, location);

                internal static global::System.Windows.Data.MultiBinding Initialize(
                    global::System.Windows.Data.MultiBinding binding, global::System.Windows.Data.Binding taskBinding,
                    global::System.Func<global::System.Threading.Tasks.Task, object> read,
                    bool status, object fallback, object targetNull, string location)
                {
                    var observer = new Observer(read, status, location,
                        !global::System.Object.ReferenceEquals(targetNull, global::System.Windows.DependencyProperty.UnsetValue));
                    binding.Mode = global::System.Windows.Data.BindingMode.OneWay;
                    binding.ValidatesOnNotifyDataErrors = false;
                    binding.Converter = observer;
                    if (!global::System.Object.ReferenceEquals(fallback, global::System.Windows.DependencyProperty.UnsetValue))
                        binding.FallbackValue = fallback;
                    if (!global::System.Object.ReferenceEquals(targetNull, global::System.Windows.DependencyProperty.UnsetValue))
                        binding.TargetNullValue = targetNull;
                    taskBinding.Mode = global::System.Windows.Data.BindingMode.OneWay;
                    taskBinding.ValidatesOnNotifyDataErrors = false;
                    binding.Bindings.Add(taskBinding);
                    binding.Bindings.Add(new global::System.Windows.Data.Binding(nameof(Observer.Revision))
                        { Source = observer, ValidatesOnNotifyDataErrors = false });
                    binding.Bindings.Add(new global::System.Windows.Data.Binding
                        { RelativeSource = global::System.Windows.Data.RelativeSource.Self, ValidatesOnNotifyDataErrors = false });
                    return binding;
                }

                private sealed class Observer : global::System.Windows.Data.IMultiValueConverter,
                    global::System.ComponentModel.INotifyPropertyChanged
                {
                    private readonly global::System.Func<global::System.Threading.Tasks.Task, object> read;
                    private readonly bool status;
                    private readonly string location;
                    private readonly bool preserveNull;
                    // Sealed bindings may be reused by many template or style targets.
                    private readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                        global::System.Windows.DependencyObject, Observation> targets =
                        new global::System.Runtime.CompilerServices.ConditionalWeakTable<
                            global::System.Windows.DependencyObject, Observation>();
                    private readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                        global::System.Windows.Threading.Dispatcher, Refresh> refreshes =
                        new global::System.Runtime.CompilerServices.ConditionalWeakTable<
                            global::System.Windows.Threading.Dispatcher, Refresh>();
                    private int revision;

                    public Observer(global::System.Func<global::System.Threading.Tasks.Task, object> read,
                        bool status, string location, bool preserveNull)
                    {
                        this.read = read;
                        this.status = status;
                        this.location = location;
                        this.preserveNull = preserveNull;
                    }

                    public event global::System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
                    public int Revision => global::System.Threading.Volatile.Read(ref revision);

                    public object Convert(object[] values, global::System.Type targetType, object parameter,
                        global::System.Globalization.CultureInfo culture)
                    {
                        if (values is null || values.Length < 3 || values[2] is not global::System.Windows.DependencyObject target)
                            return global::System.Windows.DependencyProperty.UnsetValue;

                        var task = values[0] as global::System.Threading.Tasks.Task;
                        if (task is null)
                        {
                            if (targets.TryGetValue(target, out var previous))
                                previous.SetTask(null);
                            return global::System.Windows.DependencyProperty.UnsetValue;
                        }

                        var observation = targets.GetValue(target, Observe);
                        observation.SetTask(task);
                        var taskStatus = task.Status;
                        if (!status && taskStatus != global::System.Threading.Tasks.TaskStatus.RanToCompletion)
                        {
                            // The application retains ownership of observing its task exception.
                            if (taskStatus == global::System.Threading.Tasks.TaskStatus.Faulted && observation.MarkFaultReported(task))
                                TraceFailure("The task faulted.");
                            return global::System.Windows.DependencyProperty.UnsetValue;
                        }

                        try
                        {
                            var result = read(task);
                            if (global::System.Object.ReferenceEquals(result, global::System.Windows.DependencyProperty.UnsetValue) ||
                                global::System.Object.ReferenceEquals(result, global::System.Windows.Data.Binding.DoNothing))
                                return result;
                            return targetType == typeof(string) && !(preserveNull && result is null)
                                ? global::System.Convert.ToString(result, culture) : result;
                        }
                        catch (global::System.Exception error) when (error is global::System.InvalidCastException or
                            global::System.FormatException or global::System.ArithmeticException)
                        {
                            TraceFailure("Result conversion failed with " + error.GetType().Name + ".");
                            return global::System.Windows.DependencyProperty.UnsetValue;
                        }
                    }

                    private Observation Observe(global::System.Windows.DependencyObject target) =>
                        new Observation(refreshes.GetValue(target.Dispatcher, dispatcher => new Refresh(this, dispatcher)));

                    private void PublishRevision()
                    {
                        global::System.Threading.Interlocked.Increment(ref revision);
                        PropertyChanged?.Invoke(this, new global::System.ComponentModel.PropertyChangedEventArgs(nameof(Revision)));
                    }

                    private void TraceFailure(string reason) =>
                        global::System.Diagnostics.PresentationTraceSources.DataBindingSource.TraceEvent(
                            global::System.Diagnostics.TraceEventType.Warning, 403,
                            "TX0403 Async binding at " + location + ": " + reason);

                    public object[] ConvertBack(object value, global::System.Type[] targetTypes, object parameter,
                        global::System.Globalization.CultureInfo culture) => throw new global::System.NotSupportedException();

                    private sealed class Observation
                    {
                        private static readonly object RegisteredTask = new object();
                        private readonly Refresh refresh;
                        private readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                            global::System.Threading.Tasks.Task, object> registrations =
                            new global::System.Runtime.CompilerServices.ConditionalWeakTable<
                                global::System.Threading.Tasks.Task, object>();
                        private volatile global::System.WeakReference<global::System.Threading.Tasks.Task> currentTask;
                        private global::System.WeakReference<global::System.Threading.Tasks.Task> reportedFault;

                        public Observation(Refresh refresh) => this.refresh = refresh;

                        public void SetTask(global::System.Threading.Tasks.Task task)
                        {
                            if (task is null)
                            {
                                currentTask = null;
                                return;
                            }
                            if (!IsCurrent(task))
                                currentTask = new global::System.WeakReference<global::System.Threading.Tasks.Task>(task);

                            if (task.IsCompleted || registrations.TryGetValue(task, out _)) return;
                            registrations.Add(task, RegisteredTask);

                            // A pending task may outlive the view. Its continuation must not
                            // capture either the observation or the caller's ExecutionContext.
                            var suppressFlow = !global::System.Threading.ExecutionContext.IsFlowSuppressed();
                            var flow = suppressFlow ? global::System.Threading.ExecutionContext.SuppressFlow() : default;
                            try
                            {
                                task.ContinueWith(static (completed, state) =>
                                {
                                    var reference = (global::System.WeakReference<Observation>)state;
                                    if (reference.TryGetTarget(out var observer) && observer.IsCurrent(completed))
                                        observer.refresh.Queue();
                                }, new global::System.WeakReference<Observation>(this),
                                    global::System.Threading.CancellationToken.None,
                                    global::System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously,
                                    global::System.Threading.Tasks.TaskScheduler.Default);
                            }
                            finally
                            {
                                if (suppressFlow) flow.Undo();
                            }
                        }

                        private bool IsCurrent(global::System.Threading.Tasks.Task task)
                        {
                            var current = currentTask;
                            return current is not null && current.TryGetTarget(out var observed) &&
                                global::System.Object.ReferenceEquals(observed, task);
                        }

                        public bool MarkFaultReported(global::System.Threading.Tasks.Task task)
                        {
                            if (reportedFault is not null && reportedFault.TryGetTarget(out var previous) &&
                                global::System.Object.ReferenceEquals(previous, task))
                                return false;
                            reportedFault = new global::System.WeakReference<global::System.Threading.Tasks.Task>(task);
                            return true;
                        }
                    }

                    private sealed class Refresh
                    {
                        private readonly global::System.WeakReference<Observer> owner;
                        private readonly global::System.Windows.Threading.Dispatcher dispatcher;
                        private int queued;

                        public Refresh(Observer owner, global::System.Windows.Threading.Dispatcher dispatcher)
                        {
                            this.owner = new global::System.WeakReference<Observer>(owner);
                            this.dispatcher = dispatcher;
                        }

                        public void Queue()
                        {
                            if (dispatcher.HasShutdownStarted ||
                                global::System.Threading.Interlocked.Exchange(ref queued, 1) != 0)
                                return;
                            // Completion can race with conversion, so publish only when WPF can re-evaluate safely.
                            var operation = dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.DataBind,
                                new global::System.Action(Publish));
                            operation.Aborted += OnAborted;
                            if (operation.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)
                                OnAborted(null, null);
                        }

                        private void Publish()
                        {
                            global::System.Threading.Interlocked.Exchange(ref queued, 0);
                            if (owner.TryGetTarget(out var observer)) observer.PublishRevision();
                        }

                        private void OnAborted(object sender, global::System.EventArgs args) =>
                            global::System.Threading.Interlocked.Exchange(ref queued, 0);
                    }
                }
            }
            """.Split('\n'))
            builder.AppendLine(indent + line.TrimEnd('\r'));
    }
}
