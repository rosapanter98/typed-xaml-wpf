using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TypedXaml.Wpf.Controls;

/// <summary>Width-dependent options for direct children of WPF panels.</summary>
public static class Layout
{
    public static readonly DependencyProperty HideBelowProperty = DependencyProperty.RegisterAttached(
        "HideBelow", typeof(double), typeof(Layout), new PropertyMetadata(0d, ThresholdChanged),
        value => (double)value >= 0 && double.IsFinite((double)value));

    [AttachedPropertyBrowsableForType(typeof(FrameworkElement))]
    public static double GetHideBelow(FrameworkElement element) => (double)element.GetValue(HideBelowProperty);
    public static void SetHideBelow(FrameworkElement element, double value) => element.SetValue(HideBelowProperty, value);

    private static readonly DependencyProperty RuleProperty = DependencyProperty.RegisterAttached(
        "Rule", typeof(WidthRule), typeof(Layout));

    private static void ThresholdChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement child) return;
        var rule = (WidthRule?)child.GetValue(RuleProperty);
        if ((double)args.NewValue == 0)
        {
            rule?.Detach();
            child.ClearValue(RuleProperty);
            return;
        }
        if (rule is null)
        {
            rule = new WidthRule(child);
            child.SetValue(RuleProperty, rule);
        }
        rule.Update();
    }

    private sealed class WidthRule
    {
        private readonly FrameworkElement child;
        private Panel? parent;
        private EventHandler? layoutHandler;
        private bool hidden;

        internal WidthRule(FrameworkElement child)
        {
            this.child = child;
            child.Loaded += Loaded;
            child.Unloaded += Unloaded;
            if (child.IsLoaded) TrackParent();
            else WatchLayout();
        }

        internal void Detach()
        {
            child.Loaded -= Loaded;
            child.Unloaded -= Unloaded;
            StopTracking();
        }

        private void WatchLayout()
        {
            if (layoutHandler != null) return;
            // UIElement.LayoutUpdated registers on ContextLayoutManager; avoid rooting an unloaded element.
            var weak = new WeakReference<WidthRule>(this);
            layoutHandler = (_, _) => { if (weak.TryGetTarget(out var rule)) rule.Update(); };
            child.LayoutUpdated += layoutHandler;
        }

        private void UnwatchLayout()
        {
            if (layoutHandler == null) return;
            child.LayoutUpdated -= layoutHandler;
            layoutHandler = null;
        }

        private void Loaded(object sender, RoutedEventArgs args)
        {
            TrackParent();
            Update();
        }

        private void Unloaded(object sender, RoutedEventArgs args) => StopTracking();

        private void TrackParent()
        {
            UnwatchLayout();
            if (parent is not null) parent.SizeChanged -= ParentSizeChanged;
            parent = VisualTreeHelper.GetParent(child) as Panel;
            if (parent is not null) parent.SizeChanged += ParentSizeChanged;
        }

        private void StopTracking()
        {
            UnwatchLayout();
            if (parent is not null) parent.SizeChanged -= ParentSizeChanged;
            parent = null;
            Hide(false);
        }

        private void ParentSizeChanged(object sender, SizeChangedEventArgs args) => Hide(args.NewSize.Width < GetHideBelow(child));

        internal void Update()
        {
            var panel = VisualTreeHelper.GetParent(child) as Panel;
            if (panel is null) Hide(false);
            else if (panel.IsArrangeValid) Hide(panel.ActualWidth < GetHideBelow(child));
        }

        private void Hide(bool value)
        {
            if (hidden == value) return;
            if (value)
            {
                // An animation overlays the current binding, including TwoWay, without writing
                // to its source. Never replace an animation the application already owns.
                if (DependencyPropertyHelper.GetValueSource(child, UIElement.VisibilityProperty).IsAnimated) return;
                var animation = new ObjectAnimationUsingKeyFrames { Duration = TimeSpan.Zero };
                animation.KeyFrames.Add(new DiscreteObjectKeyFrame(Visibility.Collapsed, TimeSpan.Zero));
                var clock = animation.CreateClock();
                child.ApplyAnimationClock(UIElement.VisibilityProperty, clock);
                clock.Controller!.SeekAlignedToLastTick(TimeSpan.Zero, TimeSeekOrigin.BeginTime);
            }
            else child.BeginAnimation(UIElement.VisibilityProperty, null);
            hidden = value;
        }
    }
}
