using System;
using System.Windows.Data;
using System.Windows.Markup;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Designer schema for a typed WPF binding to the templated parent.</summary>
/// <remarks>Native compilation checks the ControlTemplate's target type. The designer uses the target default.</remarks>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TemplateBindExtension : MarkupExtension
{
    /// <summary>Creates a typed template binding with a named path or expression.</summary>
    public TemplateBindExtension() { }

    /// <summary>Creates a typed template binding with a positional path.</summary>
    public TemplateBindExtension(string path) => Path = path;

    /// <summary>Gets or sets the property path on the templated parent.</summary>
    [ConstructorArgument("path")]
    public string Path { get; set; } = string.Empty;

    /// <summary>Gets or sets the one-way C# expression evaluated against the templated parent.</summary>
    public string? Code { get; set; }

    /// <summary>Gets or sets the WPF binding direction for a property path.</summary>
    public BindingMode Mode { get; set; } = BindingMode.Default;

    /// <summary>Gets or sets when WPF updates the source of a property path binding.</summary>
    public UpdateSourceTrigger UpdateSourceTrigger { get; set; }

    /// <summary>Gets or sets the source update delay in milliseconds.</summary>
    public int Delay { get; set; }

    /// <summary>Gets or sets the delay for PropertyChanged source updates.</summary>
    public int Debounce { get; set; }

    /// <summary>Gets or sets the value used when the binding cannot read a value.</summary>
    public object? FallbackValue { get; set; }

    /// <summary>Gets or sets the replacement for a null result.</summary>
    public object? TargetNullValue { get; set; }

    /// <summary>Gets or sets the format applied to the binding result.</summary>
    public string? StringFormat { get; set; }

    /// <summary>Gets or sets the name of the WPF binding group for a property path.</summary>
    public string? BindingGroupName { get; set; }

    /// <summary>Gets or sets a converter for a property path binding.</summary>
    public IValueConverter? Converter { get; set; }

    /// <summary>Gets or sets the converter parameter.</summary>
    public object? ConverterParameter { get; set; }

    /// <summary>Gets or sets the IETF language tag for conversion.</summary>
    public string? ConverterCulture { get; set; }

    /// <summary>Gets or sets whether WPF reads a property path asynchronously.</summary>
    public bool IsAsync { get; set; }

    /// <summary>Gets or sets whether WPF raises the source-updated event.</summary>
    public bool NotifyOnSourceUpdated { get; set; }

    /// <summary>Gets or sets whether WPF raises the target-updated event.</summary>
    public bool NotifyOnTargetUpdated { get; set; }

    /// <summary>Gets or sets whether WPF raises the validation error event.</summary>
    public bool NotifyOnValidationError { get; set; }

    /// <summary>Gets or sets whether WPF checks IDataErrorInfo.</summary>
    public bool ValidatesOnDataErrors { get; set; }

    /// <summary>Gets or sets whether WPF checks INotifyDataErrorInfo.</summary>
    public bool ValidatesOnNotifyDataErrors { get; set; }

    /// <summary>Gets or sets whether source update exceptions become WPF validation errors.</summary>
    public bool ValidatesOnExceptions { get; set; }

    /// <summary>Supplies a target default for preview without evaluating the parent or its data context.</summary>
    public override object? ProvideValue(IServiceProvider serviceProvider) => DesignPreview.GetDefault(serviceProvider);
}
