using System.Windows;
using System.Xaml;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Exposes the Native resource-key declaration to the WPF editor.</summary>
public static class ResourceKeys
{
    private static readonly AttachableMemberIdentifier ClassMember = new(typeof(ResourceKeys), "Class");

    /// <summary>Gets the qualified name of the generated resource-key class.</summary>
    public static string? GetClass(ResourceDictionary target)
        => AttachablePropertyServices.TryGetProperty<string>(target, ClassMember, out var value) ? value : null;

    /// <summary>Sets the qualified name of the generated resource-key class.</summary>
    public static void SetClass(ResourceDictionary target, string? value)
        => AttachablePropertyServices.SetProperty(target, ClassMember, value);
}
