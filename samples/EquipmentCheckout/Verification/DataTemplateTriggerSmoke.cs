using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace EquipmentCheckout.Verification;

public partial class StockDataTemplateTriggerProbe : UserControl
{
    public StockDataTemplateTriggerProbe() => InitializeComponent();
}

public partial class CompiledDataTemplateTriggerProbe : UserControl
{
    public CompiledDataTemplateTriggerProbe() => InitializeComponent();
}

internal static class DataTemplateTriggerSmoke
{
    internal static void Run()
    {
        Exercise(new StockDataTemplateTriggerProbe(), "stock", compiled: false);
        Exercise(new CompiledDataTemplateTriggerProbe(), "compiled", compiled: true);
    }

    private static void Exercise(UserControl view, string variant, bool compiled)
    {
        var hostDraft = new DispatchTriggerDraft
        {
            Approved = true, Status = "Open",
            Line = new DispatchTriggerLine { Quantity = 99, Status = "Hold" }
        };
        view.DataContext = hostDraft;
        using var host = new HeadlessWindow(view, 340, 180);
        foreach (var location in new[] { "Local", "Merged" })
        {
            var first = AppSmoke.Named<ContentPresenter>(view, location + "First");
            var second = AppSmoke.Named<ContentPresenter>(view, location + "Second");
            var template = first.ContentTemplate;
            Require(ReferenceEquals(template, second.ContentTemplate), "Both presenters must share the same template.");
            var single = template.Triggers.OfType<DataTrigger>().Single();
            var multiple = template.Triggers.OfType<MultiDataTrigger>().Single();
            Require(single.Binding is Binding status && status.Path.PathParameters.Count == (compiled ? 2 : 0) &&
                (compiled ? multiple.Conditions[0].Binding is MultiBinding : multiple.Conditions[0].Binding is Binding) &&
                multiple.Conditions[1].Binding is MultiBinding quantity &&
                ((Binding)quantity.Bindings[0]).Path.PathParameters.Count == (compiled ? 2 : 0) &&
                ((Binding)quantity.Bindings[1]).Path.Path == nameof(DispatchTriggerDraft.Approved),
                "WPF must retain both triggers, the binding kinds, and the ordinary aggregate child.");

            var originalLine = new DispatchTriggerLine { Quantity = 4 };
            var original = new DispatchTriggerDraft { Approved = true, Line = originalLine };
            var replacement = new DispatchTriggerDraft
            {
                Line = new DispatchTriggerLine { Quantity = 20, Status = "Hold" }
            };
            first.Content = original;
            second.Content = replacement;
            Check(first, "Available", null);
            Check(second, "Held", null);

            originalLine.Quantity = 12;
            var originalCard = Check(first, "Available", "Ready");
            Check(second, "Held", null);
            original.Status = "Closed";
            Check(first, "Available", null);
            original.Status = "Open";
            Check(first, "Available", "Ready");
            originalCard.DataContext = new DispatchTriggerDraft();
            Check(first, "Available", "Ready", verifyCardContext: false);
            originalCard.ClearValue(FrameworkElement.DataContextProperty);
            Check(first, "Available", "Ready");
            originalCard.Tag = "Manual check";
            Check(first, "Available", "Manual check");
            originalCard.ClearValue(FrameworkElement.TagProperty);
            Check(first, "Available", "Ready");

            first.Content = replacement;
            originalLine.Status = "Hold";
            originalLine.Quantity = 30;
            hostDraft.Line!.Status = "Open";
            var switchedCard = Check(first, "Held", null);
            Require(ReferenceEquals(originalCard, switchedCard), "The fixture must reuse the existing card after item replacement.");
            replacement.Approved = true;
            replacement.Line!.Status = "Open";
            Check(first, "Available", "Ready");
            Check(second, "Available", "Ready");
            var retiredLine = replacement.Line;
            replacement.Line = null;
            retiredLine.Status = "Hold";
            retiredLine.Quantity = 55;
            Check(first, "Available", null);
            Check(second, "Available", null);
            replacement.Line = new DispatchTriggerLine { Quantity = 16 };
            Check(first, "Available", "Ready");
            Check(second, "Available", "Ready");

            Console.WriteLine($"{variant} {location}: DataTemplate triggers followed presented items, nested replacement and local precedence. Reused visual={ReferenceEquals(originalCard, switchedCard)}.");
        }
    }

    private static TextBlock Check(ContentPresenter presenter, string toolTip, string? tag, bool verifyCardContext = true)
    {
        HeadlessWindow.Pump();
        var card = presenter.ContentTemplate.FindName("Card", presenter) as TextBlock
            ?? throw new InvalidOperationException("The shared template did not materialize its named card.");
        Require((!verifyCardContext || ReferenceEquals(card.DataContext, presenter.Content)) &&
            Equals(card.ToolTip, toolTip) && Equals(card.Tag, tag),
            $"{presenter.Name}: expected '{toolTip}' / '{tag}', got '{card.ToolTip}' / '{card.Tag}'.");
        return card;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}