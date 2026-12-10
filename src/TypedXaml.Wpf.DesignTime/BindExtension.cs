using System;
using System.Windows.Data;
using System.Windows.Markup;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Designer schema for the Typed XAML compiled property binding.</summary>
/// <remarks>The designer uses a placeholder. The compiler checks the path and creates the executable binding.</remarks>
[MarkupExtensionReturnType(typeof(object))]
public sealed class BindExtension : MarkupExtension
{
    /// <summary>Creates a descriptor with a named path.</summary>
    public BindExtension() { }

    /// <summary>Creates a descriptor with a positional property path.</summary>
    /// <param name="path">The property path from the binding source.</param>
    public BindExtension(string path) => Path = path;

    /// <summary>Gets or sets the property path from the declared source type.</summary>
    [ConstructorArgument("path")]
    public string Path { get; set; } = string.Empty;

    /// <summary>Gets or sets the binding direction. Native supports Default on eligible targets.</summary>
    public BindingMode Mode { get; set; }

    /// <summary>Gets or sets the source update trigger on eligible Native targets.</summary>
    public UpdateSourceTrigger UpdateSourceTrigger { get; set; }

    /// <summary>Gets or sets the source update delay in milliseconds on eligible Native targets.</summary>
    public int Delay { get; set; }

    /// <summary>Gets or sets the delay in milliseconds for PropertyChanged source updates on eligible Native targets.</summary>
    public int Debounce { get; set; }

    /// <summary>Gets or sets the name of the source element in the active namescope.</summary>
    public string? ElementName { get; set; }

    /// <summary>Gets or sets a supported WPF relative source.</summary>
    public RelativeSource? RelativeSource { get; set; }

    /// <summary>Gets or sets the fallback used when the binding cannot read a value.</summary>
    public object? FallbackValue { get; set; }

    /// <summary>Gets or sets the replacement for a successfully read null value.</summary>
    public object? TargetNullValue { get; set; }

    /// <summary>Gets or sets the format applied to the binding value.</summary>
    public string? StringFormat { get; set; }

    /// <summary>Gets or sets the name of the WPF binding group.</summary>
    public string? BindingGroupName { get; set; }

    /// <summary>Gets or sets the IETF language tag supplied to conversion.</summary>
    public string? ConverterCulture { get; set; }

    /// <summary>Gets or sets the converter for a supported Native binding.</summary>
    public IValueConverter? Converter { get; set; }

    /// <summary>Gets or sets a Native binding's converter parameter.</summary>
    public object? ConverterParameter { get; set; }

    /// <summary>Gets or sets whether a supported Native binding evaluates its source asynchronously.</summary>
    public bool IsAsync { get; set; }

    /// <summary>Gets or sets whether WPF raises the source-updated event.</summary>
    public bool NotifyOnSourceUpdated { get; set; }

    /// <summary>Gets or sets whether WPF raises the target-updated event.</summary>
    public bool NotifyOnTargetUpdated { get; set; }

    /// <summary>Gets or sets whether WPF raises the validation error event on a supported target.</summary>
    public bool NotifyOnValidationError { get; set; }

    /// <summary>Gets or sets whether WPF checks IDataErrorInfo on a supported target.</summary>
    public bool ValidatesOnDataErrors { get; set; }

    /// <summary>Gets or sets whether WPF checks INotifyDataErrorInfo on a supported target.</summary>
    public bool ValidatesOnNotifyDataErrors { get; set; }

    /// <summary>Gets or sets whether WPF treats source update exceptions as validation errors on a supported target.</summary>
    public bool ValidatesOnExceptions { get; set; }

    /// <summary>Returns an inert preview value for the current target.</summary>
    public override object? ProvideValue(IServiceProvider serviceProvider) => DesignPreview.GetDefault(serviceProvider);
}
