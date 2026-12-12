using System.Text;

namespace XamlToCSharpGenerator.WPF.Native;

internal static class WpfNativeCommandEmitter
{
    internal const string ConverterName = "__WXSG_MethodCommandConverter";

    internal static void EmitHelpers(StringBuilder builder, string indent)
    {
        builder.AppendLine(indent + "private sealed class " + ConverterName + "<TModel, TParent> : global::System.Windows.Data.IMultiValueConverter");
        foreach (var line in """
            where TModel : class
            where TParent : class
            {
                private readonly global::System.Action<TModel, TParent> invoke;
                private readonly global::System.Func<TModel, TParent, global::System.Threading.Tasks.ValueTask> invokeAsync;
                private readonly global::System.Func<TModel, TParent, bool> guard;
                private readonly bool usesParent;
                private readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.DependencyObject, MethodCommand>
                    commands = new global::System.Runtime.CompilerServices.ConditionalWeakTable<global::System.Windows.DependencyObject, MethodCommand>();

                internal __WXSG_MethodCommandConverter(global::System.Action<TModel, TParent> invoke,
                    global::System.Func<TModel, TParent, global::System.Threading.Tasks.ValueTask> invokeAsync,
                    global::System.Func<TModel, TParent, bool> guard, bool usesParent)
                {
                    this.invoke = invoke;
                    this.invokeAsync = invokeAsync;
                    this.guard = guard;
                    this.usesParent = usesParent;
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

                private sealed class MethodCommand : global::System.Windows.Input.ICommand
                {
                    private readonly global::System.WeakReference<global::System.Windows.DependencyObject> target;
                    private readonly global::System.WeakReference<TModel> context = new global::System.WeakReference<TModel>(null);
                    private readonly global::System.WeakReference<TParent> parentContext;
                    private readonly __WXSG_MethodCommandConverter<TModel, TParent> converter;
                    private bool running;

                    internal MethodCommand(global::System.Windows.DependencyObject target, __WXSG_MethodCommandConverter<TModel, TParent> converter)
                    {
                        this.target = new global::System.WeakReference<global::System.Windows.DependencyObject>(target);
                        this.converter = converter;
                        if (converter.usesParent)
                            parentContext = new global::System.WeakReference<TParent>(null);
                    }

                    public event global::System.EventHandler CanExecuteChanged;

                    internal void Update(TModel model, TParent parent)
                    {
                        context.SetTarget(model);
                        parentContext?.SetTarget(parent);
                        OnCanExecuteChanged();
                    }

                    public bool CanExecute(object parameter) => TryGetCurrentModel(out _, out _, out _);

                    public void Execute(object parameter)
                    {
                        if (!TryGetCurrentModel(out var binding, out var model, out var parent))
                            return;

                        if (converter.invoke != null)
                            converter.invoke(model, parent);
                        else
                            // Start on the WPF synchronization context even for a direct ICommand caller.
                            binding.Dispatcher.Invoke(new global::System.Action(() => RunAsync(model, parent)));
                    }

                    private bool TryGetCurrentModel(out global::System.Windows.DependencyObject binding, out TModel model, out TParent parent)
                    {
                        binding = null;
                        model = null;
                        parent = null;
                        if (running || !target.TryGetTarget(out binding) || !binding.CheckAccess() ||
                            !(binding is global::System.Windows.Input.ICommandSource source) ||
                            !global::System.Object.ReferenceEquals(source.Command, this) || !context.TryGetTarget(out model))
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
                        return GuardAllows(model, parent);
                    }

                    private bool GuardAllows(TModel model, TParent parent)
                    {
                        try
                        {
                            return converter.guard == null || converter.guard(model, parent);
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

                    private async void RunAsync(TModel model, TParent parent)
                    {
                        running = true;
                        try
                        {
                            OnCanExecuteChanged();
                            await converter.invokeAsync(model, parent);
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
