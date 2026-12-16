using System.Windows;
using WpfContentControl = System.Windows.Controls.ContentControl;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Exposes tx:ContentControl.Load to the WPF editor schema.</summary>
/// <remarks>Native compilation handles deferred loading. The designer keeps the authored template.</remarks>
public static class ContentControl
{
    /// <summary>Identifies the named list whose selection supplies the detail.</summary>
    public static readonly DependencyProperty DetailOfProperty =
        DependencyProperty.RegisterAttached("DetailOf", typeof(string), typeof(ContentControl));

    /// <summary>Gets the source selector name.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfContentControl))]
    public static string? GetDetailOf(WpfContentControl control) => (string?)control.GetValue(DetailOfProperty);

    /// <summary>Stores the selector name for the editor.</summary>
    public static void SetDetailOf(WpfContentControl control, string? value) => control.SetValue(DetailOfProperty, value);

    /// <summary>Identifies the message for a detail with no selection.</summary>
    public static readonly DependencyProperty EmptyTextProperty =
        DependencyProperty.RegisterAttached("EmptyText", typeof(string), typeof(ContentControl));

    /// <summary>Gets the empty message.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfContentControl))]
    public static string? GetEmptyText(WpfContentControl control) => (string?)control.GetValue(EmptyTextProperty);

    /// <summary>Stores the empty message for the editor.</summary>
    public static void SetEmptyText(WpfContentControl control, string? value) => control.SetValue(EmptyTextProperty, value);

    /// <summary>Identifies the Boolean directive stored by the editor schema.</summary>
    public static readonly DependencyProperty LoadProperty =
        DependencyProperty.RegisterAttached("Load", typeof(bool), typeof(ContentControl), new PropertyMetadata(false));

    /// <summary>Gets the deferred-load directive on the editor's content control.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfContentControl))]
    public static bool GetLoad(WpfContentControl control) => (bool)control.GetValue(LoadProperty);

    /// <summary>Stores the directive without changing the template or visibility.</summary>
    public static void SetLoad(WpfContentControl control, bool value) => control.SetValue(LoadProperty, value);
}
