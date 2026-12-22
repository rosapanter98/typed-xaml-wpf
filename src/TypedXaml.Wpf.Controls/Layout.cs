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
        private SizeChangedEventHandler? parentSizeChanged;
        private bool hidden;

        internal WidthRule(FrameworkElement child)
        {
            this.child = child;
            child.Loaded += Loaded;
            child.Unloaded += Unloaded;
            child.SizeChanged += ChildSizeChanged;
            TrackParent();
        }

        internal void Detach()
        {
            child.Loaded -= Loaded;
            child.Unloaded -= Unloaded;
            child.SizeChanged -= ChildSizeChanged;
            StopTracking();
        }

        private void ChildSizeChanged(object sender, SizeChangedEventArgs args)
        {
            if (!ReferenceEquals(parent, VisualTreeHelper.GetParent(child))) TrackParent();
            Update();
        }

        private void Loaded(object sender, RoutedEventArgs args)
        {
            TrackParent();
            Update();
        }

        private void Unloaded(object sender, RoutedEventArgs args) => StopTracking();

        private void TrackParent()
        {
            if (parent is not null && parentSizeChanged is not null)
                parent.SizeChanged -= parentSizeChanged;
            parent = VisualTreeHelper.GetParent(child) as Panel;
            parentSizeChanged = null;
            if (parent is not null)
            {
                var weak = new WeakReference<WidthRule>(this);
                var currentParent = parent;
                SizeChangedEventHandler? relay = null;
                relay = (s, e) =>
                {
                    if (weak.TryGetTarget(out var target)) target.ParentSizeChanged(s, e);
                    else currentParent.SizeChanged -= relay;
                };
                parentSizeChanged = relay;
                currentParent.SizeChanged += relay;
            }
        }

        private void StopTracking()
        {
            if (parent is not null && parentSizeChanged is not null)
                parent.SizeChanged -= parentSizeChanged;
            parent = null;
            parentSizeChanged = null;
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
