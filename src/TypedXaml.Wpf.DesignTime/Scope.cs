using System.Xaml;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Exposes tx:Scope.DataType to the WPF editor schema.</summary>
/// <remarks>
/// Typed XAML uses this type hint during Native compilation. The design-time
/// hint can be attached to controls, styles, and templates.
/// </remarks>
public static class Scope
{
    private static readonly AttachableMemberIdentifier DataTypeMember = new(typeof(Scope), "DataType");

    /// <summary>Gets the authored source type token for the current scope.</summary>
    /// <param name="target">The XAML object that declares the type.</param>
    /// <returns>The authored type token, if present.</returns>
    public static string? GetDataType(object target)
        => AttachablePropertyServices.TryGetProperty<string>(target, DataTypeMember, out var value) ? value : null;

    /// <summary>Stores the source type hint without changing the object's data context.</summary>
    /// <param name="target">The XAML object that declares the type.</param>
    /// <param name="value">The authored type token.</param>
    public static void SetDataType(object target, string? value)
        => AttachablePropertyServices.SetProperty(target, DataTypeMember, value);
}
