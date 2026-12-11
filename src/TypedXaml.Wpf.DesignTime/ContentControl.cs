using System.Windows;
using WpfContentControl = System.Windows.Controls.ContentControl;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Exposes tx:ContentControl.Load to the WPF editor schema.</summary>
/// <remarks>Native compilation handles deferred loading. The designer keeps the authored template.</remarks>
public static class ContentControl
{
    /// <summary>Identifies the Boolean directive stored by the editor schema.</summary>
    public static readonly DependencyProperty LoadProperty =
        DependencyProperty.RegisterAttached("Load", typeof(bool), typeof(ContentControl), new PropertyMetadata(false));

    /// <summary>Gets the deferred-load directive on the editor's content control.</summary>
    [AttachedPropertyBrowsableForType(typeof(WpfContentControl))]
    public static bool GetLoad(WpfContentControl control) => (bool)control.GetValue(LoadProperty);

    /// <summary>Stores the directive without changing the template or visibility.</summary>
    public static void SetLoad(WpfContentControl control, bool value) => control.SetValue(LoadProperty, value);
}
