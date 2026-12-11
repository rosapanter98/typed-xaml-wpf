using System.Text;

namespace XamlToCSharpGenerator.WPF.Native;

internal static class WpfNativeShortcutCommandEmitter
{
    internal const string ConverterName = "__WXSG_ShortcutCommandConverter";

    internal static void EmitHelpers(StringBuilder builder, string indent)
    {
        builder.AppendLine(indent + "private sealed class " + ConverterName + "<TModel> : global::System.Windows.Data.IMultiValueConverter");
        foreach (var line in """
            where TModel : class
            {
                private readonly global::System.Action<TModel> invoke;
                private readonly global::System.Func<TModel, global::System.Threading.Tasks.ValueTask> invokeAsync;
                private readonly global::System.Func<TModel, bool> guard;
                private readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.Input.KeyBinding, ShortcutCommand>
                    commands = new global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.Input.KeyBinding, ShortcutCommand>();

                internal __WXSG_ShortcutCommandConverter(global::System.Action<TModel> invoke,
                    global::System.Func<TModel, global::System.Threading.Tasks.ValueTask> invokeAsync, global::System.Func<TModel, bool> guard)
                {
                    this.invoke = invoke;
                    this.invokeAsync = invokeAsync;
                    this.guard = guard;
                }

                public object Convert(object[] values, global::System.Type targetType, object parameter, global::System.Globalization.CultureInfo culture)
                {
                    if (values.Length < 2 || !(values[1] is global::System.Windows.Input.KeyBinding target))
                        return global::System.Windows.DependencyProperty.UnsetValue;

                    var command = commands.GetValue(target, CreateCommand);
                    // Additional children observe When. WPF transfers again when they change.
                    command.Update(values[0] as TModel);
                    return command;
                }

                public object[] ConvertBack(object value, global::System.Type[] targetTypes, object parameter, global::System.Globalization.CultureInfo culture) =>
                    throw new global::System.NotSupportedException();

                private ShortcutCommand CreateCommand(global::System.Windows.Input.KeyBinding target) =>
                    new ShortcutCommand(target, invoke, invokeAsync, guard);

                private sealed class ShortcutCommand : global::System.Windows.Input.ICommand
                {
                    private readonly global::System.WeakReference<global::System.Windows.Input.KeyBinding> target;
                    private readonly global::System.WeakReference<TModel> context = new global::System.WeakReference<TModel>(null);
                    private readonly global::System.Action<TModel> invoke;
                    private readonly global::System.Func<TModel, global::System.Threading.Tasks.ValueTask> invokeAsync;
                    private readonly global::System.Func<TModel, bool> guard;
                    private bool running;

                    internal ShortcutCommand(global::System.Windows.Input.KeyBinding target, global::System.Action<TModel> invoke,
                        global::System.Func<TModel, global::System.Threading.Tasks.ValueTask> invokeAsync, global::System.Func<TModel, bool> guard)
                    {
                        this.target = new global::System.WeakReference<global::System.Windows.Input.KeyBinding>(target);
                        this.invoke = invoke;
                        this.invokeAsync = invokeAsync;
                        this.guard = guard;
                    }

                    public event global::System.EventHandler CanExecuteChanged;

                    internal void Update(TModel model)
                    {
                        context.SetTarget(model);
                        OnCanExecuteChanged();
                    }

                    public bool CanExecute(object parameter) => TryGetCurrentModel(out _, out _);

                    public void Execute(object parameter)
                    {
                        if (!TryGetCurrentModel(out var binding, out var model))
                            return;

                        if (invoke != null)
                            invoke(model);
                        else
                            // Start on the WPF synchronization context even for a direct ICommand caller.
                            binding.Dispatcher.Invoke(new global::System.Action(() => RunAsync(model)));
                    }

                    private bool TryGetCurrentModel(out global::System.Windows.Input.KeyBinding binding, out TModel model)
                    {
                        binding = null;
                        model = null;
                        return !running && target.TryGetTarget(out binding) && binding.CheckAccess() &&
                            // A retained command must stop working if its target replaced the command.
                            global::System.Object.ReferenceEquals(binding.Command, this) &&
                            context.TryGetTarget(out model) && GuardAllows(model);
                    }

                    private bool GuardAllows(TModel model)
                    {
                        try
                        {
                            return guard == null || guard(model);
                        }
                        catch (global::System.Exception error) when (error is global::System.NullReferenceException or
                            global::System.IndexOutOfRangeException or global::System.ArgumentOutOfRangeException or
                            global::System.Collections.Generic.KeyNotFoundException or global::System.InvalidCastException or
                            global::System.DivideByZeroException or global::System.OverflowException or global::System.FormatException or
                            global::System.InvalidOperationException)
                        {
                            // Match reactive binding fallback for an unavailable guard. Method faults are outside this check.
                            return false;
                        }
                    }

                    private async void RunAsync(TModel model)
                    {
                        running = true;
                        try
                        {
                            OnCanExecuteChanged();
                            await invokeAsync(model);
                        }
                        finally
                        {
                            running = false;
                            OnCanExecuteChanged();
                        }
                    }

                    private void OnCanExecuteChanged() => CanExecuteChanged?.Invoke(this, global::System.EventArgs.Empty);
                }
            }
            """.Replace("\r\n", "\n").Split('\n'))
            builder.AppendLine(indent + line);
    }
}
