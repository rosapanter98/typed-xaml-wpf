using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace TypedXaml.Wpf.Controls;

/// <summary>A themed placeholder block for async loading states.</summary>
[TemplatedControl]
public sealed partial class Skeleton : Control
{
    private static readonly Duration PulseDuration = new(TimeSpan.FromMilliseconds(900));

    [Part] private partial Border? Surface { get; }

    [DependencyProperty(true)] public partial bool IsAnimating { get; set; }
    [DependencyProperty(DefaultMember = nameof(DefaultRadius))] public partial CornerRadius CornerRadius { get; set; }
    [DependencyProperty] public partial bool IsCircular { get; set; }

    private static CornerRadius DefaultRadius => new(4);

    public Skeleton()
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
    partial void OnIsAnimatingChanged(bool value) => UpdateAnimation();

    private void UpdateAnimation()
    {
        var surface = Surface;
        if (surface is null) return;

        if (!IsVisible || !IsLoaded || !IsAnimating || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
        {
            StopAnimation();
            return;
        }

        var animation = new DoubleAnimation(1.0, 0.45, PulseDuration)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        surface.BeginAnimation(OpacityProperty, animation);
    }

    private void StopAnimation()
    {
        if (Surface is { } surface)
        {
            surface.BeginAnimation(OpacityProperty, null);
            surface.Opacity = 1.0;
        }
    }
}
