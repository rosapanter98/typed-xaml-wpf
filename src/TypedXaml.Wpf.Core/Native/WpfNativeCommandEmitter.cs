using System.Text;

namespace TypedXaml.Wpf.Core.Native;

internal static class WpfNativeCommandEmitter
{
    private const string BusyProperties = "\n        public bool IsRunning => running;\n        public event global::System.ComponentModel.PropertyChangedEventHandler PropertyChanged;";
    private const string NotifyRunning = "\n                PropertyChanged?.Invoke(this, new global::System.ComponentModel.PropertyChangedEventArgs(nameof(IsRunning)));";
    internal const string ConverterName = "__WXSG_MethodCommandConverter";

    internal static void EmitHelpers(StringBuilder builder, string indent, bool exposeRunning, bool profile)
    {
        string Observe(string line) => profile ? "\n            " + line : "";
        builder.AppendLine(indent + "private sealed class " + ConverterName + "<TModel, TParent> : global::System.Windows.Data.IMultiValueConverter");
        foreach (var line in $$"""
            where TModel : class
            where TParent : class
            {
                private readonly global::System.Action<TModel, TParent> invoke;
                private readonly global::System.Func<TModel, TParent, global::System.Threading.Tasks.Task> invokeAsync;
                private readonly global::System.Func<TModel, TParent, bool> guard;
                private readonly bool usesParent;
                private readonly global::System.Windows.DependencyProperty attachedCommand;
                private readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.DependencyObject, MethodCommand>
                    commands = new global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.DependencyObject, MethodCommand>();

                internal __WXSG_MethodCommandConverter(global::System.Action<TModel, TParent> invoke,
                    global::System.Func<TModel, TParent, global::System.Threading.Tasks.Task> invokeAsync,
                    global::System.Func<TModel, TParent, bool> guard, bool usesParent,
                    global::System.Windows.DependencyProperty attachedCommand = null)
                {
                    this.invoke = invoke;
                    this.invokeAsync = invokeAsync;
                    this.guard = guard;
                    this.usesParent = usesParent;
                    this.attachedCommand = attachedCommand;
                }

                public object Convert(object[] values, global::System.Type targetType, object parameter, global::System.Globalization.CultureInfo culture)
                {
                    if (values.Length < (usesParent ? 3 : 2) || !(values[1] is global::System.Windows.DependencyObject target))
                        return global::System.Windows.DependencyProperty.UnsetValue;

                    var command = commands.GetValue(target, CreateCommand);
                    // Additional children observe When. WPF transfers again when they change.
                    command.Update(values[0] as TModel, usesParent ? values[2] as TParent : null);
                    return command;
                }

                public object[] ConvertBack(object value, global::System.Type[] targetTypes, object parameter, global::System.Globalization.CultureInfo culture) =>
                    throw new global::System.NotSupportedException();

                private MethodCommand CreateCommand(global::System.Windows.DependencyObject target) => new MethodCommand(target, this);

                private sealed class MethodCommand : global::System.Windows.Input.ICommand{{(exposeRunning ? ", global::System.ComponentModel.INotifyPropertyChanged" : "")}}
                {
                    private readonly global::System.WeakReference<global::System.Windows.DependencyObject> target;
                    private readonly global::System.WeakReference<TModel> context = new global::System.WeakReference<TModel>(null);
                    private readonly global::System.WeakReference<TParent> parentContext;
                    private readonly __WXSG_MethodCommandConverter<TModel, TParent> converter;
                    private bool running;{{(exposeRunning ? BusyProperties : "")}}{{Observe("private readonly global::TypedXaml.Wpf.Diagnostics.BindingProfiler.MethodState observation;")}}

                    internal MethodCommand(global::System.Windows.DependencyObject target, __WXSG_MethodCommandConverter<TModel, TParent> converter)
                    {
                        this.target = new global::System.WeakReference<global::System.Windows.DependencyObject>(target);
                        this.converter = converter;{{Observe("    observation = global::TypedXaml.Wpf.Diagnostics.BindingProfiler.ObserveMethod(this);")}}
                        if (converter.usesParent)
                            parentContext = new global::System.WeakReference<TParent>(null);
                    }

                    public event global::System.EventHandler CanExecuteChanged;

                    internal void Update(TModel model, TParent parent)
                    {
                        context.SetTarget(model);{{Observe("    observation.Reset();")}}
                        parentContext?.SetTarget(parent);
                        OnCanExecuteChanged();
                    }

                    public bool CanExecute(object parameter) => TryGetCurrentModel(parameter, out _, out _, out _);

                    public void Execute(object parameter)
                    {
                        if (!TryGetCurrentModel(parameter, out var binding, out var model, out var parent))
                            return;

                        if (converter.invoke != null)
                            converter.invoke(model, parent);
                        else
                            // Start on the WPF synchronization context even for a direct ICommand caller.
                            binding.Dispatcher.Invoke(new global::System.Action(() => RunAsync(model, parent)));
                    }

                    private bool TryGetCurrentModel(object parameter, out global::System.Windows.DependencyObject binding, out TModel model, out TParent parent)
                    {
                        binding = null;
                        model = null;
                        parent = null;
                        if (running || !target.TryGetTarget(out binding) || !binding.CheckAccess())
                            return false;{{Observe("    observation.Reset();")}}
                        var current = converter.attachedCommand == null
                            ? (binding as global::System.Windows.Input.ICommandSource)?.Command
                            : binding.GetValue(converter.attachedCommand);
                        if (!global::System.Object.ReferenceEquals(current, this) || !context.TryGetTarget(out model))
                            return false;

                        // WPF can disconnect a recycled container without transferring its MultiBinding.
                        if (!(binding is global::System.Windows.Input.InputBinding) &&
                            !global::System.Object.ReferenceEquals(model, binding.GetValue(global::System.Windows.FrameworkElement.DataContextProperty)))
                            return false;
                        if (parentContext != null)
                        {
                            if (!parentContext.TryGetTarget(out parent)) return false;
                            var container = global::System.Windows.Controls.ItemsControl.ContainerFromElement(null, binding);
                            var owner = container == null ? null : global::System.Windows.Controls.ItemsControl.ItemsControlFromItemContainer(container);
                            if (owner == null || !global::System.Object.ReferenceEquals(owner.DataContext, parent) ||
                                !global::System.Object.ReferenceEquals(owner.ItemContainerGenerator.ItemFromContainer(container), model))
                                return false;
                        }
                        // Row actions receive the clicked item only for this invocation.
                        else if (converter.attachedCommand != null)
                            parent = parameter as TParent;
                        return GuardAllows(model, parent);
                    }

                    private bool GuardAllows(TModel model, TParent parent)
                    {
                        try
                        {
                            return {{(profile ? "observation.Check(converter.guard, model, parent)" : "converter.guard == null || converter.guard(model, parent)")}};
                        }
                        {{WpfNativeEventCalls.GuardExceptionFilter}}
                        {
                            // Match reactive binding fallback for an unavailable guard. Method faults are outside this check.
                            return false;
                        }
                    }

                    private async void RunAsync(TModel model, TParent parent)
                    {
                        running = true;{{Observe("    observation.Running = true;")}}
                        try
                        {
                            OnCanExecuteChanged();{{(exposeRunning ? NotifyRunning : "")}}
                            await converter.invokeAsync(model, parent);
                        }
                        finally
                        {
                            running = false;{{Observe("        observation.Running = false;")}}
                            OnCanExecuteChanged();{{(exposeRunning ? NotifyRunning : "")}}
                        }
                    }

                    private void OnCanExecuteChanged() => CanExecuteChanged?.Invoke(this, global::System.EventArgs.Empty);
                }
            }
            """.Replace("\r\n", "\n").Split('\n'))
            builder.AppendLine(indent + line);
    }
}
