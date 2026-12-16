using System.Windows;
using Target = System.Windows.Controls.Image;

namespace TypedXaml.Wpf.DesignTime;

/// <summary>Describes optional deferred image loading to the XAML editor.</summary>
public static class Image
{
    /// <summary>Identifies the loading phase for a direct image source binding.</summary>
    public static readonly DependencyProperty PhaseProperty =
        DependencyProperty.RegisterAttached("Phase", typeof(int), typeof(Image));

    /// <summary>Gets the image binding phase.</summary>
    [AttachedPropertyBrowsableForType(typeof(Target))]
    public static int GetPhase(Target target) => (int)target.GetValue(PhaseProperty);

    /// <summary>Set to 1 to postpone the initial binding until the dispatcher reaches background priority.</summary>
    public static void SetPhase(Target target, int value) => target.SetValue(PhaseProperty, value);
}
