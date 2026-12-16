using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace EquipmentCheckout.Verification;

public partial class CheckoutProductivityProbe : UserControl
{
    public CheckoutProductivityProbe() => InitializeComponent();

    internal static void Verify(string output)
    {
        var model = new CheckoutFormModel();
        var view = new CheckoutProductivityProbe { DataContext = model };
        using var host = new HeadlessWindow(view, 610, 380);
        static void Check(bool passed, string reason)
        {
            if (!passed) throw new InvalidOperationException(reason);
        }

        void Resize(int width)
        {
            view.Width = width;
            view.Measure(new Size(width, 380));
            view.Arrange(new Rect(0, 0, width, 380));
            HeadlessWindow.Pump();
            view.UpdateLayout();
        }

        Point Position(FrameworkElement field) => field.TranslatePoint(new Point(), view.Editor);
        Check(AutomationProperties.GetIsRequiredForForm(view.Equipment) &&
              AutomationProperties.GetIsRequiredForForm(view.Amount) &&
              !AutomationProperties.GetIsRequiredForForm(view.Due), "Required metadata on labeled fields.");
        var targets = AppSmoke.LogicalLabels(view.Editor).Select(l => l.Target);
        Check(targets.SequenceEqual(new UIElement[] { view.Equipment, view.Due, view.Amount }),
            "Access keys should target the original inputs in source order.");
        Check(view.Errors.Items.Count == 0 && Position(view.Due).X > Position(view.Equipment).X &&
              Math.Abs(Position(view.Amount).X - Position(view.Equipment).X) < 1, "Two columns with shared captions.");
        AppSmoke.Capture(view, Path.Combine(output, "adaptive-wide.png"), 610, 250);
        AppSmoke.SetText(view.Amount, "0");
        Resize(340);
        Check(Position(view.Due).Y > Position(view.Equipment).Y &&
              Math.Abs(Position(view.Due).X - Position(view.Amount).X) < 1 &&
              view.Amount.Text == "0" && view.Errors.Items.Count == 1, "Stack without losing invalid input.");
        var quantityLabel = AppSmoke.LogicalLabels(view.Editor).Single(label => label.Target == view.Amount);
        var marker = ((StackPanel)quantityLabel.Parent).Children.OfType<TextBlock>().Single();
        Check(Position(marker).Y + marker.ActualHeight <= Position(quantityLabel).Y + quantityLabel.ActualHeight + 1 &&
              Position(marker).Y + marker.ActualHeight <= Position(view.Amount).Y + view.Amount.ActualHeight,
            "The required marker belongs beside the label even when the error message wraps.");
        var item = (Button)view.Errors.Items[0];
        Check(item.Content is string caption && caption.Contains("Quantity") && caption.Contains("positive quantity"),
            $"Show the field and its validation message. Got {item.Content}.");
        int requests = 0;
        view.Amount.RequestBringIntoView += (_, _) => requests++;
        foreach (var button in new[] { item, view.First })
        {
            requests = 0;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(requests > 0, "Both navigation actions must bring the invalid field into view.");
        }
        AppSmoke.Capture(view, Path.Combine(output, "adaptive-narrow.png"), 340, 360);
        AppSmoke.SetText(view.Amount, "2");
        Resize(610);
        Check(view.Errors.Items.Count == 0 && model.Quantity == 2 && Position(view.Due).X > Position(view.Equipment).X,
            "Correct live and return to the wider layout.");
        Console.WriteLine("PASS  Adaptive editor preserves input, accessible labels and error navigation.");
    }
}
