using System.Windows;
using System.Windows.Controls;

namespace TypedXaml.Wpf.Controls;

/// <summary>Flows children into rows with a minimum slot width and an optional uniform column layout.</summary>
public sealed partial class ResponsiveWrapPanel : Panel
{
    [DependencyProperty(AffectsMeasure = true, Validate = nameof(ValidSpacing))]
    public partial double Spacing { get; set; }

    [DependencyProperty(Default = 160d, AffectsMeasure = true, Validate = nameof(ValidWidth))]
    public partial double ItemMinWidth { get; set; }

    [DependencyProperty(Default = true, AffectsMeasure = true)]
    public partial bool StretchItems { get; set; }

    private static bool ValidSpacing(double value) => value >= 0 && double.IsFinite(value);
    private static bool ValidWidth(double value) => value > 0 && double.IsFinite(value);

    protected override Size MeasureOverride(Size availableSize) => Flow(availableSize.Width, measure: true);

    protected override Size ArrangeOverride(Size finalSize)
    {
        Flow(finalSize.Width, measure: false);
        return finalSize;
    }

    private Size Flow(double width, bool measure)
    {
        double gap = Spacing, minimum = ItemMinWidth;
        int columns = 0;
        double slot = width;
        if (StretchItems && double.IsFinite(width))
        {
            var count = 0;
            foreach (UIElement child in InternalChildren)
                if (child.Visibility != Visibility.Collapsed) count++;
            if (count == 0) return new Size();
            columns = (int)Math.Clamp(Math.Floor((width + gap) / (minimum + gap)), 1, count);
            slot = (width - gap * (columns - 1)) / columns;
        }

        double x = 0, y = 0, rowHeight = 0, widest = 0;
        int rowCount = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            if (measure) child.Measure(new Size(slot, double.PositiveInfinity));
            var size = child.DesiredSize;
            double itemWidth = columns > 0 ? slot : Math.Min(width, Math.Max(minimum, size.Width));
            if (rowCount > 0 && (columns > 0 ? rowCount == columns : x + gap + itemWidth > width))
            {
                y += rowHeight + gap;
                rowHeight = x = 0;
                rowCount = 0;
            }

            if (rowCount++ > 0) x += gap;
            if (!measure) child.Arrange(new Rect(x, y, itemWidth, size.Height));
            x += itemWidth;
            rowHeight = Math.Max(rowHeight, size.Height);
            widest = Math.Max(widest, x);
        }
        return new Size(widest, y + rowHeight);
    }
}
