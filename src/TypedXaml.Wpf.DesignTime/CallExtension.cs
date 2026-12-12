using System;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Designer schema for a typed WPF event or command.</summary>
[MarkupExtensionReturnType(typeof(object))]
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

    /// <summary>Supplies an inert event delegate or command in a XAML preview.</summary>
    public override object? ProvideValue(IServiceProvider serviceProvider)
    {
        if (serviceProvider?.GetService(typeof(IProvideValueTarget)) is not IProvideValueTarget target)
            return null;

        if (ReferenceEquals(target.TargetProperty, InputBinding.CommandProperty) ||
            ReferenceEquals(target.TargetProperty, ButtonBase.CommandProperty) ||
            ReferenceEquals(target.TargetProperty, MenuItem.CommandProperty) ||
            ReferenceEquals(target.TargetProperty, Hyperlink.CommandProperty) ||
            target.TargetProperty is PropertyInfo { Name: nameof(ICommandSource.Command), DeclaringType: var owner } &&
            (owner == typeof(InputBinding) || owner == typeof(ButtonBase) || owner == typeof(MenuItem) || owner == typeof(Hyperlink)))
            return InactiveCommand.Instance;

        if (target.TargetProperty is not EventInfo { EventHandlerType: { } handlerType } ||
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

    private sealed class InactiveCommand : ICommand
    {
        internal static readonly InactiveCommand Instance = new();

        public event EventHandler? CanExecuteChanged { add { } remove { } }

        public bool CanExecute(object? parameter) => false;

        public void Execute(object? parameter) { }
    }
}
