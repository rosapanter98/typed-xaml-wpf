using System;
using System.Windows.Markup;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Designer schema for a Typed XAML reactive C# expression.</summary>
/// <remarks>The designer uses a placeholder. Expression text is compiled by Typed XAML.</remarks>
[MarkupExtensionReturnType(typeof(object))]
public sealed class ExpressionExtension : MarkupExtension
{
    /// <summary>Creates a descriptor with named expression text.</summary>
    public ExpressionExtension() { }

    /// <summary>Creates a descriptor with positional expression text.</summary>
    /// <param name="code">The reactive C# expression.</param>
    public ExpressionExtension(string code) => Code = code;

    /// <summary>Gets or sets the reactive C# expression.</summary>
    [ConstructorArgument("code")]
    public string Code { get; set; } = string.Empty;

    /// <summary>Gets or sets an optional source element name.</summary>
    public string? ElementName { get; set; }

    /// <summary>Gets or sets a literal or null fallback when the expression cannot be evaluated.</summary>
    public object? FallbackValue { get; set; }

    /// <summary>Gets or sets a literal or null replacement for a null result.</summary>
    public object? TargetNullValue { get; set; }

    /// <summary>Gets or sets the format applied to the expression result.</summary>
    public string? StringFormat { get; set; }

    /// <summary>Returns an inert preview value for the current target.</summary>
    public override object? ProvideValue(IServiceProvider serviceProvider) => DesignPreview.GetDefault(serviceProvider);
}

/// <summary>Designer schema for a checked, interpolated label.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class FormatExtension : MarkupExtension
{
    /// <summary>Creates a descriptor with a named pattern.</summary>
    public FormatExtension() { }

    /// <summary>Creates a descriptor with a positional pattern.</summary>
    public FormatExtension(string pattern) => Pattern = pattern;

    /// <summary>Gets or sets the label text with property placeholders.</summary>
    [ConstructorArgument("pattern")]
    public string Pattern { get; set; } = string.Empty;

    /// <summary>Gets or sets the fallback if evaluation fails.</summary>
    public object? FallbackValue { get; set; }

    /// <summary>Leaves the preview target at its default value.</summary>
    public override object? ProvideValue(IServiceProvider serviceProvider) => DesignPreview.GetDefault(serviceProvider);
}

/// <summary>Designer schema for a Typed XAML task result or status binding.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class AsyncExtension : MarkupExtension
{
    /// <summary>Creates a descriptor with a named task path.</summary>
    public AsyncExtension() { }

    /// <summary>Creates a descriptor with a positional task path.</summary>
    /// <param name="path">The property path to the task.</param>
    public AsyncExtension(string path) => Path = path;

    /// <summary>Gets or sets the property path to the task.</summary>
    [ConstructorArgument("path")]
    public string Path { get; set; } = string.Empty;

    /// <summary>Gets or sets whether the binding presents the task status.</summary>
    public bool Status { get; set; }

    /// <summary>Gets or sets the fallback when the task or result is unavailable.</summary>
    public object? FallbackValue { get; set; }

    /// <summary>Gets or sets the replacement for a successful null result.</summary>
    public object? TargetNullValue { get; set; }

    /// <summary>Returns an inert preview value for the current target.</summary>
    public override object? ProvideValue(IServiceProvider serviceProvider) => DesignPreview.GetDefault(serviceProvider);
}

/// <summary>Designer schema for displaying the validation error of a typed property.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class ErrorExtension : MarkupExtension
{
    /// <summary>Creates a descriptor with a named path.</summary>
    public ErrorExtension() { }

    /// <summary>Creates a descriptor with a positional property name.</summary>
    /// <param name="path">The property for which to display a validation error.</param>
    public ErrorExtension(string path) => Path = path;

    /// <summary>Gets or sets the property name.</summary>
    [ConstructorArgument("path")]
    public string Path { get; set; } = string.Empty;

    /// <summary>Gets or sets a literal fallback when the source is unavailable.</summary>
    public object? FallbackValue { get; set; }

    /// <summary>Returns an inert preview value for the current target.</summary>
    public override object? ProvideValue(IServiceProvider serviceProvider) => DesignPreview.GetDefault(serviceProvider);
}

/// <summary>Designer schema for projecting a Boolean expression to WPF visibility.</summary>
/// <remarks>The designer uses a placeholder. Expression text is compiled by Typed XAML.</remarks>
[MarkupExtensionReturnType(typeof(object))]
public sealed class VisibleExtension : MarkupExtension
{
    /// <summary>Creates a descriptor with named expression text.</summary>
    public VisibleExtension() { }

    /// <summary>Creates a descriptor with positional expression text.</summary>
    /// <param name="code">The Boolean C# expression.</param>
    public VisibleExtension(string code) => Code = code;

    /// <summary>Gets or sets the Boolean C# expression.</summary>
    [ConstructorArgument("code")]
    public string Code { get; set; } = string.Empty;

    /// <summary>Gets or sets an optional source element name.</summary>
    public string? ElementName { get; set; }

    /// <summary>Gets or sets a literal fallback when the expression cannot be evaluated.</summary>
    public object? FallbackValue { get; set; }

    /// <summary>Gets or sets the format applied by the compiled binding on supported targets.</summary>
    public string? StringFormat { get; set; }

    /// <summary>Gets or sets whether a false value produces Hidden instead of Collapsed.</summary>
    public bool Hidden { get; set; }

    /// <summary>Gets or sets the XAML type name of the WPF ancestor to find.</summary>
    public string? AncestorType { get; set; }

    /// <summary>Gets or sets the XAML type name of the ancestor's data context.</summary>
    public string? DataType { get; set; }

    /// <summary>Returns an inert preview value for the current target.</summary>
    public override object? ProvideValue(IServiceProvider serviceProvider) => DesignPreview.GetDefault(serviceProvider);
}

/// <summary>Designer schema for negating a Typed XAML Boolean expression.</summary>
/// <remarks>The designer uses a placeholder. Expression text is compiled by Typed XAML.</remarks>
[MarkupExtensionReturnType(typeof(object))]
public sealed class NotExtension : MarkupExtension
{
    /// <summary>Creates a descriptor with named expression text.</summary>
    public NotExtension() { }

    /// <summary>Creates a descriptor with positional expression text.</summary>
    /// <param name="code">The Boolean C# expression to negate.</param>
    public NotExtension(string code) => Code = code;

    /// <summary>Gets or sets the Boolean C# expression to negate.</summary>
    [ConstructorArgument("code")]
    public string Code { get; set; } = string.Empty;

    /// <summary>Gets or sets an optional source element name.</summary>
    public string? ElementName { get; set; }

    /// <summary>Gets or sets a literal fallback when the expression cannot be evaluated.</summary>
    public object? FallbackValue { get; set; }

    /// <summary>Gets or sets the format applied by the compiled binding on supported targets.</summary>
    public string? StringFormat { get; set; }

    /// <summary>Returns an inert preview value for the current target.</summary>
    public override object? ProvideValue(IServiceProvider serviceProvider) => DesignPreview.GetDefault(serviceProvider);
}
