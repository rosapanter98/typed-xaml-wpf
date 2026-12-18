using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TypedXaml.Wpf.Controls;

/// <summary>Animation style used by <see cref="TransitionContentControl"/> when its content changes.</summary>
public enum ContentTransition
{
    None,
    Fade,
    SlideUp,
    SlideLeft,
    Scale
}

/// <summary>A <see cref="ContentControl"/> that animates content swaps smoothly while respecting OS animation preferences.</summary>
[TemplatedControl]
public sealed partial class TransitionContentControl : ContentControl
{
    [Part] private partial ContentPresenter? ContentHost { get; }

    [DependencyProperty(ContentTransition.Fade)] public partial ContentTransition Transition { get; set; }
    [DependencyProperty(180)] public partial int DurationMilliseconds { get; set; }

    public TransitionContentControl()
    {
        Focusable = false;
        PresentationSource.AddSourceChangedHandler(this, OnSourceChanged);
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (oldContent is not null && newContent is not null && !ReferenceEquals(oldContent, newContent))
            PlayTransition();
    }

    private void OnSourceChanged(object? sender, SourceChangedEventArgs e)
    {
        if (e.NewSource is null)
            StopAnimations();
    }

    /// <summary>Plays the configured transition on the current content host.</summary>
    public void PlayTransition()
    {
        if (ContentHost is not { } host || !IsLoaded || Transition == ContentTransition.None ||
            DurationMilliseconds <= 0 || !SystemParameters.ClientAreaAnimation)
            return;

        StopAnimations();

        var duration = new Duration(TimeSpan.FromMilliseconds(Math.Clamp(DurationMilliseconds, 16, 2000)));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var fade = new DoubleAnimation(0, 1, duration) { EasingFunction = ease };
        host.BeginAnimation(OpacityProperty, fade);

        switch (Transition)
        {
            case ContentTransition.SlideUp:
            {
                var translate = new TranslateTransform(0, 14);
                host.RenderTransform = translate;
                host.RenderTransformOrigin = new Point(0.5, 0.5);
                translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, duration) { EasingFunction = ease });
                break;
            }
            case ContentTransition.SlideLeft:
            {
                var translate = new TranslateTransform(18, 0);
                host.RenderTransform = translate;
                host.RenderTransformOrigin = new Point(0.5, 0.5);
                translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(18, 0, duration) { EasingFunction = ease });
                break;
            }
            case ContentTransition.Scale:
            {
                var scale = new ScaleTransform(0.96, 0.96);
                host.RenderTransform = scale;
                host.RenderTransformOrigin = new Point(0.5, 0.5);
                var anim = new DoubleAnimation(0.96, 1.0, duration) { EasingFunction = ease };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
                break;
            }
        }
    }

    private void StopAnimations()
    {
        if (ContentHost is not { } host) return;
        host.BeginAnimation(OpacityProperty, null);
        if (host.RenderTransform is TranslateTransform t)
        {
            t.BeginAnimation(TranslateTransform.XProperty, null);
            t.BeginAnimation(TranslateTransform.YProperty, null);
        }
        else if (host.RenderTransform is ScaleTransform s)
        {
            s.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            s.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        }
        host.RenderTransform = Transform.Identity;
    }
}
