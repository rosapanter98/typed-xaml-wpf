using System;
using System.Reflection;
using System.Windows.Markup;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Designer schema for a typed WPF event-to-method binding.</summary>
[MarkupExtensionReturnType(typeof(Delegate))]
public sealed class CallExtension : MarkupExtension
{
    private static readonly MethodInfo IgnoreHandler = typeof(CallExtension)
        .GetMethod(nameof(IgnoreEvent), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>Describes the invocation written in XAML.</summary>
    public CallExtension(string invocation) => Code = invocation;

    /// <summary>Gets or sets the method invocation to compile.</summary>
    [ConstructorArgument("invocation")]
    [MarkupExtensionBracketCharacters('(', ')')]
    public string Code { get; set; }

    /// <summary>Gets or sets the optional Boolean guard.</summary>
    public string? When { get; set; }

    /// <summary>Supplies an inert delegate of the target event's type in a XAML preview.</summary>
    public override object? ProvideValue(IServiceProvider serviceProvider)
    {
        if (serviceProvider?.GetService(typeof(IProvideValueTarget)) is not IProvideValueTarget
            { TargetProperty: EventInfo { EventHandlerType: { } handlerType } } ||
            handlerType.GetMethod("Invoke") is not { ReturnType: var returnType } invoke ||
            returnType != typeof(void) ||
            invoke.GetParameters() is not { Length: 2 } parameters ||
            IsUnsupported(parameters[0].ParameterType) || IsUnsupported(parameters[1].ParameterType))
            return null;

        return IgnoreHandler.MakeGenericMethod(parameters[0].ParameterType, parameters[1].ParameterType)
            .CreateDelegate(handlerType);
    }

    private static bool IsUnsupported(Type type) => type.IsByRef || type.IsPointer || type.ContainsGenericParameters;

    private static void IgnoreEvent<TSender, TArgs>(TSender sender, TArgs args) { }
}
