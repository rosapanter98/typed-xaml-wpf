using System;
using System.Windows.Markup;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Describes a validation, save or suggestion method on the view model.</summary>
[MarkupExtensionReturnType(typeof(Delegate))]
public sealed class HandlerExtension : MarkupExtension
{
    /// <summary>Names the method to compile for this control.</summary>
    public HandlerExtension(string method) => Method = method;

    /// <summary>Gets the method name written in XAML.</summary>
    [ConstructorArgument("method")]
    public string Method { get; }

    /// <summary>Leave the handler unset in design previews.</summary>
    public override object? ProvideValue(IServiceProvider serviceProvider) => null;
}
