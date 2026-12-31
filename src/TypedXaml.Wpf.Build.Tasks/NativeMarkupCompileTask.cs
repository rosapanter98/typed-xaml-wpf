using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Build.Framework;

namespace TypedXaml.Wpf.Build.Tasks;

/// <summary>Forwards MSBuild's generated-task property dispatch to the stock WPF task.</summary>
public class NativeMarkupCompileTask : IGeneratedTask
{
    private readonly ITask stockTask;
    private readonly IReadOnlyDictionary<string, PropertyInfo> properties;
    private readonly NativeBuildEngineProxyFactory proxyFactory;
    private IBuildEngine? buildEngine;
#if NET8_0_OR_GREATER
    private readonly Dictionary<string, object> inputs = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, object>? outputs;
#endif

    internal NativeMarkupCompileTask(ITask stockTask, IReadOnlyDictionary<string, PropertyInfo> properties,
        NativeBuildEngineProxyFactory proxyFactory)
    {
        this.stockTask = stockTask;
        this.properties = properties;
        this.proxyFactory = proxyFactory;
    }

    public IBuildEngine BuildEngine
    {
        get => buildEngine!;
        set
        {
            buildEngine = value;
            stockTask.BuildEngine = value == null ? null! : proxyFactory.Create(value);
        }
    }

    public ITaskHost HostObject
    {
        get => stockTask.HostObject;
        set => stockTask.HostObject = value;
    }

    public bool Execute()
    {
#if NET8_0_OR_GREATER
        if (stockTask is not ICancelableTask && HostObject == null && buildEngine is IBuildEngine6 engine)
            return NativeMarkupReuse.Execute(engine, stockTask, properties, inputs, out outputs);
#endif
        return stockTask.Execute();
    }

    public void SetPropertyValue(TaskPropertyInfo property, object value)
    {
        if (property.Name.Equals(nameof(BuildEngine), StringComparison.OrdinalIgnoreCase))
        {
            BuildEngine = (IBuildEngine)value;
            return;
        }
        if (property.Name.Equals(nameof(HostObject), StringComparison.OrdinalIgnoreCase))
        {
            HostObject = (ITaskHost)value;
            return;
        }
        Invoke(() => { properties[property.Name].SetValue(stockTask, value, null); return (object?)null; });
#if NET8_0_OR_GREATER
        inputs[property.Name] = value;
#endif
    }

    public object GetPropertyValue(TaskPropertyInfo property)
    {
        if (property.Name.Equals(nameof(BuildEngine), StringComparison.OrdinalIgnoreCase))
            return BuildEngine;
        if (property.Name.Equals(nameof(HostObject), StringComparison.OrdinalIgnoreCase))
            return HostObject;
#if NET8_0_OR_GREATER
        if (outputs != null && outputs.TryGetValue(property.Name, out var result)) return result;
#endif
        return Invoke(() => properties[property.Name].GetValue(stockTask, null))!;
    }

    private static object? Invoke(Func<object?> operation)
    {
        try { return operation(); }
        catch (TargetInvocationException exception) when (exception.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }
}

/// <summary>Advertises cancellation only when the installed stock task supports it.</summary>
public sealed class NativeCancelableMarkupCompileTask : NativeMarkupCompileTask, ICancelableTask
{
    private readonly ICancelableTask cancellable;

    internal NativeCancelableMarkupCompileTask(ITask stockTask, ICancelableTask cancellable,
        IReadOnlyDictionary<string, PropertyInfo> properties, NativeBuildEngineProxyFactory proxyFactory)
        : base(stockTask, properties, proxyFactory)
    {
        this.cancellable = cancellable;
    }

    public void Cancel() => cancellable.Cancel();
}
