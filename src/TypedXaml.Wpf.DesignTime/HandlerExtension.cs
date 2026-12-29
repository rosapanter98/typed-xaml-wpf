using System;
using System.Windows.Markup;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Describes an asynchronous validation or save method on the form's view model.</summary>
[MarkupExtensionReturnType(typeof(Delegate))]
public sealed class HandlerExtension : MarkupExtension
{
    /// <summary>Names the method to compile for this form.</summary>
    public HandlerExtension(string method) => Method = method;

    /// <summary>Gets the method name written in XAML.</summary>
    [ConstructorArgument("method")]
    public string Method { get; }

    /// <summary>Leave the handler unset in design previews.</summary>
    public override object? ProvideValue(IServiceProvider serviceProvider) => null;
}
