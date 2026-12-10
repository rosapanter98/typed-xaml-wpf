using System;
using System.Windows.Markup;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Designer schema for a Typed XAML lookup of a literal string resource key.</summary>
/// <remarks>The designer uses a placeholder. The compiled view uses WPF resource lookup.</remarks>
[MarkupExtensionReturnType(typeof(object))]
public sealed class ResourceExtension : MarkupExtension
{
    /// <summary>Creates a descriptor with a named resource key.</summary>
    public ResourceExtension() { }

    /// <summary>Creates a descriptor with a positional resource key.</summary>
    /// <param name="key">The literal resource key.</param>
    public ResourceExtension(string key) => Key = key;

    /// <summary>Gets or sets the literal string resource key.</summary>
    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    /// <summary>Returns an inert preview value for the current target.</summary>
    public override object? ProvideValue(IServiceProvider serviceProvider) => DesignPreview.GetDefault(serviceProvider);
}
