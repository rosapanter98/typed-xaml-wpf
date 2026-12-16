using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using TypedXaml.Wpf.Controls;

namespace ControlsSmoke;

internal static class LayoutChecks
{
    internal static void Run()
    {
        var panel = new ResponsiveWrapPanel { Spacing = 12, ItemMinWidth = 220 };
        var first = new Border { Height = 20 };
        var second = new Border { Height = 30 };
        var third = new Border { Height = 16 };
        panel.Children.Add(first);
        panel.Children.Add(second);
        panel.Children.Add(third);
        Arrange(panel, 500);
        Check(first.ActualWidth == 244 && Slot(second).X == 256 && Slot(third).Y == 42 &&
            third.ActualWidth == 244 && panel.DesiredSize.Height == 58, "Uniform slots and tallest row");
        Arrange(panel, 452);
        Check(Slot(second).X == 232 && Slot(second).Y == 0, "Two slots fit at the exact breakpoint");
        Arrange(panel, 451);
        Check(Slot(second).X == 0 && Slot(second).Y == 32 && Slot(third).Y == 74, "Wrap below breakpoint");
        Arrange(panel, 120);
        Check(first.ActualWidth == 120, "One slot can shrink below the requested minimum");

        second.Visibility = Visibility.Collapsed;
        Arrange(panel, 500);
        Check(Slot(third).X == 256 && panel.DesiredSize.Height == 20, "Collapsed children leave no gaps");
        second.Visibility = Visibility.Hidden;
        Arrange(panel, 500);
        Check(Slot(third).Y == 42, "Hidden children reserve space");

        panel.StretchItems = false;
        first.Width = 270;
        Arrange(panel, 500);
        Check(Slot(second).Y == 32 && Slot(third).X == 232, "Natural widths can change line breaks");
        panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Check(panel.DesiredSize == new Size(734, 30), "An unconstrained row uses natural widths and two gaps");
        panel.Children.Clear();
        Arrange(panel, 500);
        Check(panel.DesiredSize == new Size(), "An empty panel adds no gaps");

        VerifyVisibility(new ResponsiveWrapPanel());
        VerifyVisibility(new Grid());
        VerifyVisibility(new StackPanel());
    }

    private static void VerifyVisibility(Panel panel)
    {
        var model = new Border();
        var child = new Border { Height = 24 };
        var expression = child.SetBinding(UIElement.VisibilityProperty,
            new Binding(nameof(UIElement.Visibility)) { Source = model, Mode = BindingMode.TwoWay });
        Layout.SetHideBelow(child, 400);
        panel.Children.Add(child);
        Arrange(panel, 400);
        Check(child.Visibility == Visibility.Visible, "Threshold is inclusive");
        Arrange(panel, 399);
        Check(child.Visibility == Visibility.Collapsed && model.Visibility == Visibility.Visible,
            "Narrow layout cannot write back to the source");
        model.Visibility = Visibility.Hidden;
        Check(child.Visibility == Visibility.Collapsed, "Model changes remain hidden while narrow");
        Arrange(panel, 500);
        Check(child.Visibility == Visibility.Hidden && child.GetBindingExpression(UIElement.VisibilityProperty) == expression,
            "Restore the latest source value and the original binding");
        model.Visibility = Visibility.Visible;
        Layout.SetHideBelow(child, 600);
        Check(child.Visibility == Visibility.Collapsed, "Changing the threshold reapplies the rule");
        child.ClearValue(Layout.HideBelowProperty);
        Check(child.Visibility == Visibility.Visible, "Removing the rule releases visibility");
        Arrange(panel, 300);
        Check(child.Visibility == Visibility.Visible, "Detached rule no longer handles resize");
    }

    private static Rect Slot(FrameworkElement child) => LayoutInformation.GetLayoutSlot(child);

    private static void Arrange(Panel panel, double width)
    {
        panel.Measure(new Size(width, 300));
        panel.Arrange(new Rect(0, 0, width, 300));
        panel.UpdateLayout();
    }

    private static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }
}
