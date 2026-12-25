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
        Unloaded += (_, _) => StopAnimations();
        PresentationSource.AddSourceChangedHandler(this, OnSourceChanged);
    }

    private Transform? activeTransform;
    private AnimationClock? activeFade;
    private bool ownsRenderTransformOrigin;

    partial void OnPartsDetaching() => StopAnimations();
    partial void OnTransitionChanged(ContentTransition value) => StopAnimations();
    partial void OnDurationMillisecondsChanged(int value) => StopAnimations();

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (oldContent is not null && newContent is not null && !ReferenceEquals(oldContent, newContent))
            PlayTransition();
        else
            StopAnimations();
    }

    private void OnSourceChanged(object? sender, SourceChangedEventArgs e)
    {
        if (e.NewSource is null)
            StopAnimations();
    }

    /// <summary>Plays the configured transition on the current content host.</summary>
    public void PlayTransition()
    {
        StopAnimations();
        if (ContentHost is not { } host || !IsLoaded || Transition == ContentTransition.None ||
            DurationMilliseconds <= 0 || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
            return;

        var duration = new Duration(TimeSpan.FromMilliseconds(Math.Clamp(DurationMilliseconds, 16, 2000)));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var targetOpacity = host.GetAnimationBaseValue(OpacityProperty) is double baseOpacity ? baseOpacity : 1.0;
        var fade = new DoubleAnimation(0, targetOpacity, duration) { EasingFunction = ease };
        activeFade = fade.CreateClock();
        activeFade.Completed += OnFadeCompleted;
        host.ApplyAnimationClock(OpacityProperty, activeFade, HandoffBehavior.Compose);

        // Preserve a template's transform and never try to animate a frozen resource.
        if (host.RenderTransform is { Value.IsIdentity: false }) return;

        switch (Transition)
        {
            case ContentTransition.SlideUp:
            {
                var translate = new TranslateTransform(0, 14);
                host.SetCurrentValue(RenderTransformProperty, activeTransform = translate);
                translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, duration) { EasingFunction = ease });
                break;
            }
            case ContentTransition.SlideLeft:
            {
                var translate = new TranslateTransform(18, 0);
                host.SetCurrentValue(RenderTransformProperty, activeTransform = translate);
                translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(18, 0, duration) { EasingFunction = ease });
                break;
            }
            case ContentTransition.Scale:
            {
                var scale = new ScaleTransform(0.96, 0.96);
                ownsRenderTransformOrigin = true;
                host.SetCurrentValue(RenderTransformOriginProperty, new Point(0.5, 0.5));
                host.SetCurrentValue(RenderTransformProperty, activeTransform = scale);
                var anim = new DoubleAnimation(0.96, 1.0, duration) { EasingFunction = ease };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
                break;
            }
        }
    }

    private void OnFadeCompleted(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, activeFade)) StopAnimations();
    }

    private void StopAnimations()
    {
        if (activeFade is { } clock)
        {
            activeFade = null;
            clock.Completed -= OnFadeCompleted;
            clock.Controller?.Remove();
        }
        if (activeTransform is { } transform)
        {
            activeTransform = null;
            switch (transform)
            {
                case TranslateTransform translate:
                    translate.BeginAnimation(TranslateTransform.XProperty, null);
                    translate.BeginAnimation(TranslateTransform.YProperty, null);
                    break;
                case ScaleTransform scale:
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    break;
            }
            if (ContentHost is { } host && ReferenceEquals(host.RenderTransform, transform))
                host.InvalidateProperty(RenderTransformProperty);
        }
        if (ownsRenderTransformOrigin)
        {
            ownsRenderTransformOrigin = false;
            ContentHost?.InvalidateProperty(RenderTransformOriginProperty);
        }
    }
}
