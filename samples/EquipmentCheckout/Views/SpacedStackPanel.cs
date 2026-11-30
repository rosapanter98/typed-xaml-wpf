using System.Windows;
using System.Windows.Controls;

namespace EquipmentCheckout.Views;

/// <summary>Stacks a small group of controls with uniform space between them.</summary>
public sealed class SpacedStackPanel : Panel
{
    public static readonly DependencyProperty OrientationProperty =
        StackPanel.OrientationProperty.AddOwner(typeof(SpacedStackPanel),
            new FrameworkPropertyMetadata(Orientation.Vertical, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SpacingProperty =
        DependencyProperty.Register(nameof(Spacing), typeof(double), typeof(SpacedStackPanel),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure),
            value => value is double distance && double.IsFinite(distance) && distance >= 0);

    public Orientation Orientation
    {
        get => (Orientation)GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var horizontal = Orientation == Orientation.Horizontal;
        var childConstraint = horizontal
            ? new Size(double.PositiveInfinity, availableSize.Height)
            : new Size(availableSize.Width, double.PositiveInfinity);

        double length = 0;
        double crossSize = 0;
        int count = 0;

        foreach (UIElement child in InternalChildren)
        {
            child.Measure(childConstraint);
            if (child.Visibility == Visibility.Collapsed)
                continue;

            var desired = child.DesiredSize;
            length += horizontal ? desired.Width : desired.Height;
            crossSize = Math.Max(crossSize, horizontal ? desired.Height : desired.Width);
            count++;
        }

        length += Math.Max(0, count - 1) * Spacing;
        return horizontal ? new Size(length, crossSize) : new Size(crossSize, length);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var horizontal = Orientation == Orientation.Horizontal;
        double offset = 0;

        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed)
                continue;

            var desired = child.DesiredSize;
            if (horizontal)
            {
                child.Arrange(new Rect(offset, 0, desired.Width, Math.Max(finalSize.Height, desired.Height)));
                offset += desired.Width + Spacing;
            }
            else
            {
                child.Arrange(new Rect(0, offset, Math.Max(finalSize.Width, desired.Width), desired.Height));
                offset += desired.Height + Spacing;
            }
        }

        return finalSize;
    }
}
