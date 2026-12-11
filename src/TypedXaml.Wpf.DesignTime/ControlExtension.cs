using System;
using System.Windows.Data;
using System.Windows.Markup;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Designer schema for a binding to the owning UserControl.</summary>
/// <remarks>Native compilation supplies the owner. The designer uses the target property's default value.</remarks>
[MarkupExtensionReturnType(typeof(object))]
public sealed class ControlExtension : MarkupExtension
{
    /// <summary>Creates an owning-control binding with a named path.</summary>
    public ControlExtension() { }

    /// <summary>Creates an owning-control binding with a positional path.</summary>
    public ControlExtension(string path) => Path = path;

    /// <summary>Gets or sets the owning control's dependency property name.</summary>
    [ConstructorArgument("path")]
    public string Path { get; set; } = string.Empty;

    /// <summary>Gets or sets the WPF binding direction.</summary>
    public BindingMode Mode { get; set; } = BindingMode.Default;

    /// <summary>Gets or sets when WPF updates the owning control.</summary>
    public UpdateSourceTrigger UpdateSourceTrigger { get; set; }

    /// <summary>Gets or sets the source update delay in milliseconds.</summary>
    public int Delay { get; set; }

    /// <summary>Gets or sets the delay for PropertyChanged source updates.</summary>
    public int Debounce { get; set; }

    /// <summary>Gets or sets the value used when the binding cannot read a value.</summary>
    public object? FallbackValue { get; set; }

    /// <summary>Gets or sets the replacement for a null source value.</summary>
    public object? TargetNullValue { get; set; }

    /// <summary>Gets or sets the format applied to the binding value.</summary>
    public string? StringFormat { get; set; }

    /// <summary>Gets or sets the name of the WPF binding group.</summary>
    public string? BindingGroupName { get; set; }

    /// <summary>Gets or sets a converter supplied to the WPF binding.</summary>
    public IValueConverter? Converter { get; set; }

    /// <summary>Gets or sets the converter parameter.</summary>
    public object? ConverterParameter { get; set; }

    /// <summary>Gets or sets the IETF language tag for conversion.</summary>
    public string? ConverterCulture { get; set; }

    /// <summary>Gets or sets whether WPF reads the source asynchronously.</summary>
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

    /// <summary>Supplies a target default without reading the control or its data context.</summary>
    public override object? ProvideValue(IServiceProvider serviceProvider) => DesignPreview.GetDefault(serviceProvider);
}
