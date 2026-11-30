using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace EquipmentCheckout.Verification;

public partial class StockControlTemplateTriggerProbe : UserControl
{
    public StockControlTemplateTriggerProbe() => InitializeComponent();
}

public partial class CompiledControlTemplateTriggerProbe : UserControl
{
    public CompiledControlTemplateTriggerProbe() => InitializeComponent();
}

internal static class ControlTemplateTriggerSmoke
{
    internal static void Run()
    {
        Exercise(new StockControlTemplateTriggerProbe(), "stock", compiled: false);
        Exercise(new CompiledControlTemplateTriggerProbe(), "compiled", compiled: true);
    }

    private static void Exercise(UserControl view, string variant, bool compiled)
    {
        var hostDraft = new DispatchTriggerDraft { Approved = true, Line = new DispatchTriggerLine { Quantity = 99 } };
        view.DataContext = hostDraft;
        var alternate = (ControlTemplate)view.Resources["AlternateCard"];
        using var host = new HeadlessWindow(view, 340, 180);
        foreach (var location in new[] { "Local", "Merged" })
        {
            var first = AppSmoke.Named<Button>(view, location + "First");
            var second = AppSmoke.Named<Button>(view, location + "Second");
            var template = first.Template;
            Require(ReferenceEquals(template, second.Template), "Both buttons must share the same control template.");
            var single = template.Triggers.OfType<DataTrigger>().Single();
            var conditions = template.Triggers.OfType<MultiDataTrigger>().Single().Conditions;
            Require(single.Binding is Binding status && status.Path.PathParameters.Count == (compiled ? 2 : 0) &&
                (compiled ? conditions[0].Binding is MultiBinding : conditions[0].Binding is Binding) &&
                conditions[1].Binding is Binding self && self.RelativeSource?.Mode == RelativeSourceMode.Self &&
                conditions[2].Binding is MultiBinding quantity &&
                ((Binding)quantity.Bindings[0]).Path.PathParameters.Count == (compiled ? 2 : 0) &&
                ((Binding)quantity.Bindings[1]).Path.Path == nameof(DispatchTriggerDraft.Approved),
                "WPF must retain the trigger binding kinds and the stock RelativeSource condition.");

            var original = new DispatchTriggerDraft
            {
                Approved = true, Line = new DispatchTriggerLine { Quantity = 4 }
            };
            var replacement = new DispatchTriggerDraft
            {
                Approved = false, Line = new DispatchTriggerLine { Quantity = 20, Status = "Hold" }
            };
            first.DataContext = original;
            second.DataContext = replacement;
            Check(first, "Primary checkout", "Available", null);
            Check(second, "Secondary checkout", "Held", null);

            original.Line!.Quantity = 12;
            var originalCard = Check(first, "Primary checkout", "Available", "Ready");
            Check(second, "Secondary checkout", "Held", null);
            first.Tag = "Closed";
            Check(first, "Primary checkout", "Available", null);
            first.Tag = "Open";
            originalCard.DataContext = new DispatchTriggerDraft { Status = "Closed" };
            Check(first, "Primary checkout", "Available", "Ready");
            originalCard.Tag = "Manual check";
            Check(first, "Primary checkout", "Available", "Manual check");
            originalCard.ClearValue(FrameworkElement.TagProperty);

            first.DataContext = replacement;
            original.Line.Status = "Hold";
            original.Line.Quantity = 35;
            hostDraft.Status = "Closed";
            Require(ReferenceEquals(originalCard, Check(first, "Primary checkout", "Held", null)),
                "Replacing the button context must preserve the current template instance.");
            replacement.Approved = true;
            replacement.Line!.Status = "Open";
            Check(first, "Primary checkout", "Available", "Ready");
            Check(second, "Secondary checkout", "Available", "Ready");

            first.Template = alternate;
            Check(first, "Alternate template", "Alternate", null);
            replacement.Line.Status = "Hold";
            Check(first, "Alternate template", "Alternate", null);
            Check(second, "Secondary checkout", "Held", "Ready");
            first.Template = template;
            var rebuilt = Check(first, "Primary checkout", "Held", "Ready");
            Require(!ReferenceEquals(originalCard, rebuilt), "Switching templates must materialize a new named visual.");
            replacement.Line = null;
            Check(first, "Primary checkout", "Available", null);
            Check(second, "Secondary checkout", "Available", null);

            Console.WriteLine($"{variant} {location}: ControlTemplate triggers followed the control and native RelativeSource through context and template replacement.");
        }
    }

    private static TextBlock Check(Button button, string text, string toolTip, string? tag)
    {
        button.ApplyTemplate();
        HeadlessWindow.Pump();
        var card = button.Template.FindName("Card", button) as TextBlock
            ?? throw new InvalidOperationException("The selected control template did not materialize the Card.");
        Require(card.Text == text && Equals(card.ToolTip, toolTip) && Equals(card.Tag, tag),
            $"{button.Name}: expected '{text}' / '{toolTip}' / '{tag}', got '{card.Text}' / '{card.ToolTip}' / '{card.Tag}'.");
        return card;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}