using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Build.Framework;

namespace TypedXaml.Wpf.Build.Tasks;

/// <summary>Base for an exact-interface forwarding proxy used by the stock WPF task.</summary>
public abstract class NativeBuildEngineProxy
{
    protected readonly IBuildEngine Original;
    private readonly NativeDiagnosticMapper mapper;

    protected NativeBuildEngineProxy(IBuildEngine original)
    {
        Original = original;
        var projectFile = original.ProjectFileOfTaskNode;
        var projectDirectory = string.IsNullOrEmpty(projectFile) ? null : Path.GetDirectoryName(projectFile);
        mapper = new NativeDiagnosticMapper(string.IsNullOrEmpty(projectDirectory)
            ? Directory.GetCurrentDirectory() : projectDirectory!);
    }

    protected BuildErrorEventArgs MapError(BuildErrorEventArgs error) => mapper.MapError(error);
    internal bool HasWarnings { get; private set; }

    protected BuildWarningEventArgs MapWarning(BuildWarningEventArgs warning)
    {
        HasWarnings = true;
        return mapper.MapWarning(warning);
    }
}

internal sealed class NativeBuildEngineProxyFactory
{
    private readonly Dictionary<Type, ConstructorInfo> constructors = new();
    private ModuleBuilder? module;

    internal IBuildEngine Create(IBuildEngine original)
    {
        ConstructorInfo constructor;
        lock (constructors)
        {
            if (!constructors.TryGetValue(original.GetType(), out constructor!))
            {
                constructor = CreateConstructor(original.GetType());
                constructors.Add(original.GetType(), constructor);
            }
        }
        return (IBuildEngine)constructor.Invoke(new object[] { original });
    }

    private ConstructorInfo CreateConstructor(Type engineType)
    {
        if (module == null)
        {
            var assemblyName = new AssemblyName("Wxsg.NativeBuildEngineProxy." + Guid.NewGuid().ToString("N"));
#if NETFRAMEWORK
            var assembly = AppDomain.CurrentDomain.DefineDynamicAssembly(assemblyName, AssemblyBuilderAccess.Run);
#else
            var assembly = AssemblyBuilder.DefineDynamicAssembly(assemblyName, AssemblyBuilderAccess.Run);
#endif
            module = assembly.DefineDynamicModule(assemblyName.Name!);
        }

        var interfaces = engineType.GetInterfaces().Where(type => type.IsVisible
            && typeof(IBuildEngine).IsAssignableFrom(type)).ToArray();
        var builder = module.DefineType("NativeBuildEngine" + constructors.Count,
            TypeAttributes.Public | TypeAttributes.Sealed, typeof(NativeBuildEngineProxy), interfaces);
        var constructor = builder.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard,
            new[] { typeof(IBuildEngine) });
        var il = constructor.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, typeof(NativeBuildEngineProxy).GetConstructor(
            BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(IBuildEngine) }, null)!);
        il.Emit(OpCodes.Ret);

        var originalField = typeof(NativeBuildEngineProxy).GetField("Original",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (var contract in interfaces)
        foreach (var method in contract.GetMethods())
        {
            if (method.IsGenericMethodDefinition)
                throw new NotSupportedException("Generic BuildEngine service methods are not supported: " + method);

            var parameters = method.GetParameters();
            var attributes = MethodAttributes.Private | MethodAttributes.Final | MethodAttributes.Virtual
                | MethodAttributes.NewSlot | MethodAttributes.HideBySig;
            if (method.IsSpecialName) attributes |= MethodAttributes.SpecialName;
            var forwarding = builder.DefineMethod(contract.FullName + "." + method.Name, attributes,
                method.ReturnType, parameters.Select(parameter => parameter.ParameterType).ToArray());
            for (var index = 0; index < parameters.Length; index++)
                forwarding.DefineParameter(index + 1, parameters[index].Attributes, parameters[index].Name);
            il = forwarding.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, originalField);
            il.Emit(OpCodes.Castclass, contract);
            for (var index = 0; index < parameters.Length; index++)
            {
                if (contract == typeof(IBuildEngine) && (method.Name == nameof(IBuildEngine.LogErrorEvent)
                    || method.Name == nameof(IBuildEngine.LogWarningEvent)))
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldarg, index + 1);
                    il.Emit(OpCodes.Call, typeof(NativeBuildEngineProxy).GetMethod(
                        method.Name == nameof(IBuildEngine.LogErrorEvent) ? "MapError" : "MapWarning",
                        BindingFlags.NonPublic | BindingFlags.Instance)!);
                }
                else il.Emit(OpCodes.Ldarg, index + 1);
            }
            il.Emit(OpCodes.Callvirt, method);
            il.Emit(OpCodes.Ret);
            builder.DefineMethodOverride(forwarding, method);
        }
        return builder.CreateType()!.GetConstructor(new[] { typeof(IBuildEngine) })!;
    }
}
