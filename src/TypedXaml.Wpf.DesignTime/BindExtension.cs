using System;
using System.Text.RegularExpressions;
using System.Windows.Data;
using System.Windows.Markup;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Designer schema for the Typed XAML compiled property binding.</summary>
/// <remarks>Native compilation checks the path and creates the executable binding. Designer values are opt-in.</remarks>
[MarkupExtensionReturnType(typeof(object))]
public sealed class BindExtension : MarkupExtension
{
    private static readonly Regex DisplayPath = new(@"\A[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*\z");

    /// <summary>Creates a descriptor with a named path.</summary>
    public BindExtension() { }

    /// <summary>Creates a descriptor with a positional property path or function call.</summary>
    /// <param name="path">The property path or function call on the binding source.</param>
    public BindExtension(string path) => Path = path;

    /// <summary>Gets or sets a property path, a #Name.Path reference to a named element, or a function call.</summary>
    [ConstructorArgument("path")]
    public string Path { get; set; } = string.Empty;

    /// <summary>Gets or sets the method that handles target edits in a two-way function binding.</summary>
    public string? BindBack { get; set; }

    /// <summary>Gets or sets the binding direction. Native supports Default on eligible targets.</summary>
    public BindingMode Mode { get; set; } = BindingMode.Default;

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

    /// <summary>Returns a read-only display binding in opted-in Designer views, or an inert target default.</summary>
    public override object? ProvideValue(IServiceProvider serviceProvider)
    {
        if (Mode is BindingMode.Default or BindingMode.OneWay && BindBack is null &&
            ElementName is null && RelativeSource is null && Converter is null && ConverterCulture is null &&
            ConverterParameter is null && FallbackValue is null && TargetNullValue is null && StringFormat is null &&
            BindingGroupName is null && UpdateSourceTrigger == UpdateSourceTrigger.Default && Delay == 0 && Debounce == 0 &&
            !IsAsync && !NotifyOnSourceUpdated && !NotifyOnTargetUpdated && !NotifyOnValidationError &&
            !ValidatesOnDataErrors && !ValidatesOnNotifyDataErrors && !ValidatesOnExceptions &&
            !string.IsNullOrEmpty(Path) && DisplayPath.IsMatch(Path) && DesignPreview.CanReadDisplayValue(serviceProvider))
        {
            return new Binding(Path)
            {
                Mode = BindingMode.OneWay,
                BindsDirectlyToSource = true,
                ValidatesOnNotifyDataErrors = false
            }.ProvideValue(serviceProvider);
        }

        return DesignPreview.GetDefault(serviceProvider);
    }
}
