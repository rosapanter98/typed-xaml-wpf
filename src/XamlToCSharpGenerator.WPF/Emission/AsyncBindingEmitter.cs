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
                // Each element stores only a pulse shared by its async bindings.
                private static readonly global::System.Windows.DependencyPropertyKey RefreshProperty =
                    global::System.Windows.DependencyProperty.RegisterAttachedReadOnly("Refresh", typeof(int),
                        typeof(__WXSG_AsyncBinding), new global::System.Windows.PropertyMetadata(0));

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
                    binding.Bindings.Add(new global::System.Windows.Data.Binding
                    {
                        Path = new global::System.Windows.PropertyPath(RefreshProperty.DependencyProperty),
                        RelativeSource = global::System.Windows.Data.RelativeSource.Self,
                        ValidatesOnNotifyDataErrors = false
                    });
                    binding.Bindings.Add(new global::System.Windows.Data.Binding
                        { RelativeSource = global::System.Windows.Data.RelativeSource.Self, ValidatesOnNotifyDataErrors = false });
                    return binding;
                }

                private sealed class Observer : global::System.Windows.Data.IMultiValueConverter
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

                    public Observer(global::System.Func<global::System.Threading.Tasks.Task, object> read,
                        bool status, string location, bool preserveNull)
                    {
                        this.read = read;
                        this.status = status;
                        this.location = location;
                        this.preserveNull = preserveNull;
                    }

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

                        var observation = targets.GetValue(target, static element => new Observation(element));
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

                    private void TraceFailure(string reason) =>
                        global::System.Diagnostics.PresentationTraceSources.DataBindingSource.TraceEvent(
                            global::System.Diagnostics.TraceEventType.Warning, 403,
                            "TX0403 Async binding at " + location + ": " + reason);

                    public object[] ConvertBack(object value, global::System.Type[] targetTypes, object parameter,
                        global::System.Globalization.CultureInfo culture) => throw new global::System.NotSupportedException();

                    private sealed class Observation
                    {
                        private static readonly object RegisteredTask = new object();
                        private readonly global::System.WeakReference<global::System.Windows.DependencyObject> target;
                        private readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<
                            global::System.Threading.Tasks.Task, object> registrations =
                            new global::System.Runtime.CompilerServices.ConditionalWeakTable<
                                global::System.Threading.Tasks.Task, object>();
                        private volatile global::System.WeakReference<global::System.Threading.Tasks.Task> currentTask;
                        private global::System.WeakReference<global::System.Threading.Tasks.Task> reportedFault;

                        public Observation(global::System.Windows.DependencyObject target) =>
                            this.target = new global::System.WeakReference<global::System.Windows.DependencyObject>(target);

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
                                    if (reference.TryGetTarget(out var observation))
                                        observation.QueueRefresh(completed);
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

                        private bool IsCurrent(global::System.Threading.Tasks.Task task) => MatchesTask(currentTask, task);

                        private static bool MatchesTask(global::System.WeakReference<global::System.Threading.Tasks.Task> observed,
                            global::System.Threading.Tasks.Task task) =>
                            observed is not null && observed.TryGetTarget(out var candidate) &&
                            global::System.Object.ReferenceEquals(candidate, task);

                        private void QueueRefresh(global::System.Threading.Tasks.Task completed)
                        {
                            var expected = currentTask;
                            if (!MatchesTask(expected, completed) || !target.TryGetTarget(out var element)) return;
                            var dispatcher = element.Dispatcher;
                            if (dispatcher is null || dispatcher.HasShutdownStarted) return;

                            // Completion may run inline on a caller's thread. Do not flow its context to WPF.
                            var suppressFlow = !global::System.Threading.ExecutionContext.IsFlowSuppressed();
                            var flow = suppressFlow ? global::System.Threading.ExecutionContext.SuppressFlow() : default;
                            try
                            {
                                dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.DataBind,
                                    new global::System.Action(() => Publish(expected)));
                            }
                            finally
                            {
                                if (suppressFlow) flow.Undo();
                            }
                        }

                        private void Publish(global::System.WeakReference<global::System.Threading.Tasks.Task> expected)
                        {
                            // A target can replace the task between queuing and dispatching the pulse.
                            if (!global::System.Object.ReferenceEquals(expected, currentTask) || !expected.TryGetTarget(out _) ||
                                !target.TryGetTarget(out var element) || element.IsSealed)
                                return;

                            var refresh = (int)element.GetValue(RefreshProperty.DependencyProperty);
                            element.SetValue(RefreshProperty, unchecked(refresh + 1));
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
                }
            }
            """.Split('\n'))
            builder.AppendLine(indent + line.TrimEnd('\r'));
    }
}
