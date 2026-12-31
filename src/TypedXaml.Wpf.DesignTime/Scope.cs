using System.Windows.Data;
using System.Xaml;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Exposes Typed XAML scope metadata to the WPF editor schema.</summary>
/// <remarks>
/// Typed XAML uses this type hint during Native compilation. The design-time
/// hint can be attached to controls, styles, and templates.
/// </remarks>
public static class Scope
{
    private static readonly AttachableMemberIdentifier LiveEditingMember = new(typeof(Scope), "LiveEditing");
    private static readonly AttachableMemberIdentifier DataTypeMember = new(typeof(Scope), "DataType");
    private static readonly AttachableMemberIdentifier DefaultBindModeMember = new(typeof(Scope), "DefaultBindMode");
    private static readonly AttachableMemberIdentifier DefaultUpdateSourceTriggerMember = new(typeof(Scope), "DefaultUpdateSourceTrigger");
    private static readonly AttachableMemberIdentifier PreviewBindingsMember = new(typeof(Scope), "PreviewBindings");

    /// <summary>Gets whether editable bindings update the source as the field changes.</summary>
    public static bool GetLiveEditing(object target)
        => AttachablePropertyServices.TryGetProperty<bool>(target, LiveEditingMember, out var value) && value;

    /// <summary>Stores the live editing default without enabling writes in Designer previews.</summary>
    public static void SetLiveEditing(object target, bool value)
        => AttachablePropertyServices.SetProperty(target, LiveEditingMember, value);

    /// <summary>Gets the authored source type token for the current scope.</summary>
    /// <param name="target">The XAML object that declares the type.</param>
    /// <returns>The authored type token, if present.</returns>
    public static string? GetDataType(object target)
        => AttachablePropertyServices.TryGetProperty<string>(target, DataTypeMember, out var value) ? value : null;

    /// <summary>Stores the source type hint without changing the object's data context.</summary>
    /// <param name="target">The XAML object that declares the type.</param>
    /// <param name="value">The authored type token, or Auto on a view root with an unambiguous constructor assignment.</param>
    public static void SetDataType(object target, string? value)
        => AttachablePropertyServices.SetProperty(target, DataTypeMember, value);

    /// <summary>Gets the compiler default mode declared on a Native view or resource dictionary root.</summary>
    public static BindingMode GetDefaultBindMode(object target)
        => AttachablePropertyServices.TryGetProperty<BindingMode>(target, DefaultBindModeMember, out var value)
            ? value : BindingMode.Default;

    /// <summary>Stores the compiler default without changing preview bindings.</summary>
    public static void SetDefaultBindMode(object target, BindingMode value)
        => AttachablePropertyServices.SetProperty(target, DefaultBindModeMember, value);

    /// <summary>Gets the default source update trigger declared on a Native view root.</summary>
    public static UpdateSourceTrigger GetDefaultUpdateSourceTrigger(object target)
        => AttachablePropertyServices.TryGetProperty<UpdateSourceTrigger>(target, DefaultUpdateSourceTriggerMember, out var value)
            ? value : UpdateSourceTrigger.Default;

    /// <summary>Stores the compiler default without enabling writes in Designer previews.</summary>
    public static void SetDefaultUpdateSourceTrigger(object target, UpdateSourceTrigger value)
        => AttachablePropertyServices.SetProperty(target, DefaultUpdateSourceTriggerMember, value);

    /// <summary>Gets whether a Designer view opts into read-only preview bindings.</summary>
    public static bool GetPreviewBindings(object target)
        => AttachablePropertyServices.TryGetProperty<bool>(target, PreviewBindingsMember, out var value) && value;

    /// <summary>Sets the preview opt-in on the Designer view root.</summary>
    public static void SetPreviewBindings(object target, bool value)
        => AttachablePropertyServices.SetProperty(target, PreviewBindingsMember, value);
}
