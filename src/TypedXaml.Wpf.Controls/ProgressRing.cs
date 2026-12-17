using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TypedXaml.Wpf.Controls;

/// <summary>A themed circular loading indicator that respects Windows animation and High Contrast settings.</summary>
[TemplatedControl]
public sealed partial class ProgressRing : Control
{
    private static readonly Duration SpinDuration = new(TimeSpan.FromMilliseconds(1100));

    [Part] private partial FrameworkElement? Arc { get; }

    [DependencyProperty(true)] public partial bool IsActive { get; set; }
    [DependencyProperty(3.0)] public partial double StrokeThickness { get; set; }

    public ProgressRing()
    {
        IsVisibleChanged += (_, _) => UpdateAnimation();
        Loaded += (_, _) => UpdateAnimation();
        Unloaded += (_, _) => StopAnimation();
        PresentationSource.AddSourceChangedHandler(this, OnSourceChanged);
    }

    private void OnSourceChanged(object? sender, SourceChangedEventArgs e)
    {
        if (e.NewSource is null) StopAnimation();
    }

    partial void OnPartsApplied() => UpdateAnimation();
    partial void OnPartsDetaching() => StopAnimation();
    partial void OnIsActiveChanged(bool value) => UpdateAnimation();

    private void UpdateAnimation()
    {
        var arc = Arc;
        if (arc is null) return;

        if (!IsVisible || !IsLoaded || !IsActive || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
        {
            StopAnimation();
            return;
        }

        if (arc.RenderTransform is not RotateTransform rotation || rotation.IsFrozen)
        {
            rotation = new RotateTransform(0);
            arc.RenderTransform = rotation;
            arc.RenderTransformOrigin = new Point(0.5, 0.5);
        }

        var spin = new DoubleAnimation(0, 360, SpinDuration)
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        rotation.BeginAnimation(RotateTransform.AngleProperty, spin);
    }

    private void StopAnimation()
    {
        if (Arc?.RenderTransform is RotateTransform rotation && !rotation.IsFrozen)
        {
            rotation.BeginAnimation(RotateTransform.AngleProperty, null);
            rotation.Angle = 0;
        }
    }
}
