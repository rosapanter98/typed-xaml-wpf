using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using System.Xaml;

[assembly: XmlnsDefinition("urn:typed-xaml", "TypedXaml.Wpf.DesignTime")]
[assembly: XmlnsPrefix("urn:typed-xaml", "tx")]

namespace TypedXaml.Wpf.DesignTime;

internal static class DesignPreview
{
    internal static bool CanReadDisplayValue(IServiceProvider? services) =>
        services?.GetService(typeof(IProvideValueTarget)) is IProvideValueTarget
        {
            TargetObject: FrameworkElement target,
            TargetProperty: DependencyProperty { PropertyType: var type, ReadOnly: false }
        } &&
        type == typeof(string) &&
        services.GetService(typeof(IRootObjectProvider)) is IRootObjectProvider { RootObject: DependencyObject root } &&
        Scope.GetPreviewBindings(root) &&
        (DesignerProperties.GetIsInDesignMode(root) || DesignerProperties.GetIsInDesignMode(target));

    internal static object? GetDefault(IServiceProvider? services)
    {
        if (services?.GetService(typeof(IProvideValueTarget)) is not IProvideValueTarget target)
            return null;

        // WPF supplies the collection itself while adding aggregate binding children.
        if (target.TargetProperty is null && target.TargetObject is Collection<BindingBase>)
            return CreateInertBinding();

        // A style setter can supply its dependency property through the target
        // object even when the current CLR property is Setter.Value.
        var property = target.TargetProperty as DependencyProperty ?? (target.TargetObject as Setter)?.Property;
        if (property is not null)
            return target.TargetObject is DependencyObject owner
                ? property.GetMetadata(owner.DependencyObjectType).DefaultValue
                : property.DefaultMetadata.DefaultValue;

        if (target.TargetProperty is not PropertyInfo member)
            return null;

        // A setter can receive its value before WPF resolves its property.
        // WPF accepts a binding here and uses the eventual target's default.
        if (target.TargetObject is Setter && member.DeclaringType == typeof(Setter) && member.Name == nameof(Setter.Value))
            return CreateInertBinding();

        var propertyType = member.PropertyType;
        if (typeof(BindingBase).IsAssignableFrom(propertyType) && propertyType.IsAssignableFrom(typeof(Binding)))
            return CreateInertBinding();
        // An array element gives a boxed default without calling a user-defined struct constructor.
        return propertyType.IsValueType ? Array.CreateInstance(propertyType, 1).GetValue(0) : null;
    }

    private static Binding CreateInertBinding() => new() { Source = null, Mode = BindingMode.OneTime };
}
