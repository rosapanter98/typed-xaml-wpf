using System.Windows;
using System.Windows.Media;

namespace TypedXaml.Wpf.Controls;

/// <summary>Attached rounded-corner clipping behavior for any <see cref="FrameworkElement"/> (such as <see cref="System.Windows.Controls.Image"/> or <see cref="System.Windows.Controls.Grid"/>).</summary>
public static class Clip
{
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.RegisterAttached(
        "Radius", typeof(double), typeof(Clip), new PropertyMetadata(0.0, OnRadiusChanged));

    public static double GetRadius(FrameworkElement element) => (double)element.GetValue(RadiusProperty);
    public static void SetRadius(FrameworkElement element, double value) => element.SetValue(RadiusProperty, value);

    private static readonly DependencyProperty ControllerProperty = DependencyProperty.RegisterAttached(
        "Controller", typeof(ClipController), typeof(Clip));

    private static void OnRadiusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        var radius = (double)e.NewValue;
        var controller = (ClipController?)element.GetValue(ControllerProperty);
        if (radius <= 0 || double.IsNaN(radius) || double.IsInfinity(radius))
        {
            controller?.Detach();
            element.ClearValue(ControllerProperty);
            return;
        }
        if (controller is null)
        {
            controller = new ClipController(element);
            element.SetValue(ControllerProperty, controller);
        }
        controller.Update(radius);
    }

    private sealed class ClipController
    {
        private readonly FrameworkElement element;
        private double radius;
        private RectangleGeometry? applied;

        internal ClipController(FrameworkElement element)
        {
            this.element = element;
            element.SizeChanged += OnSizeChanged;
            element.Loaded += OnLoaded;
        }

        internal void Update(double nextRadius)
        {
            radius = nextRadius;
            ApplyClip();
        }

        internal void Detach()
        {
            element.SizeChanged -= OnSizeChanged;
            element.Loaded -= OnLoaded;
            if (applied is not null && ReferenceEquals(element.Clip, applied))
                element.InvalidateProperty(UIElement.ClipProperty);
            applied = null;
        }

        private void OnLoaded(object sender, RoutedEventArgs e) => ApplyClip();
        private void OnSizeChanged(object sender, SizeChangedEventArgs e) => ApplyClip();

        private void ApplyClip()
        {
            var width = element.ActualWidth;
            var height = element.ActualHeight;
            if (radius <= 0) return;
            var geometry = new RectangleGeometry(new Rect(0, 0, width, height), radius, radius);
            geometry.Freeze();
            applied = geometry;
            element.SetCurrentValue(UIElement.ClipProperty, geometry);
        }
    }
}
