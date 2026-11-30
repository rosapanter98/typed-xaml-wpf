using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed partial class DispatchTriggerDraft : ObservableObject
{
    [ObservableProperty]
    public partial bool Approved { get; set; }

    [ObservableProperty]
    public partial DispatchTriggerLine? Line { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "Open";
}

public sealed partial class DispatchTriggerLine : ObservableObject
{
    [ObservableProperty]
    public partial int Quantity { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "Open";
}

public sealed class DispatchReadyConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        => values is [int quantity, true] && quantity >= 10;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public partial class StockStyleBindingProbes : UserControl
{
    public StockStyleBindingProbes() => InitializeComponent();
}

public partial class CompiledStyleBindingProbes : UserControl
{
    public CompiledStyleBindingProbes() => InitializeComponent();
}

internal static class StyleBindingCollectionSmoke
{
    internal static void Run()
    {
        var stockFallbackStates = Exercise(new StockStyleBindingProbes(), "stock", compiled: false);
        Exercise(new CompiledStyleBindingProbes(), "compiled", compiled: true, stockFallbackStates);
    }

    private static Dictionary<(string Location, string Phase), string> Exercise(UserControl view,
        string variant, bool compiled, IReadOnlyDictionary<(string Location, string Phase), string>? stockFallbackStates = null)
    {
        using var host = new HeadlessWindow(view, 300, 150);
        var observedFallbackStates = new Dictionary<(string Location, string Phase), string>();
        foreach (var location in new[] { "Local", "Merged" })
        {
            var primary = AppSmoke.Named<Button>(view, location + "Primary");
            var secondary = AppSmoke.Named<Button>(view, location + "Secondary");
            var style = primary.Style.BasedOn ?? primary.Style;
            Require(ReferenceEquals(style, secondary.Style), "The two controls must share the same base style.");
            var triggers = style.Triggers.OfType<DataTrigger>().ToArray();
            var multi = triggers[0].Binding as MultiBinding;
            var priority = triggers[1].Binding as PriorityBinding;
            Require(multi is { Converter: DispatchReadyConverter } && priority is not null &&
                    multi.Bindings.Count == 2 && priority.Bindings.Count == 2 &&
                    ((Binding)multi.Bindings[0]).Path.PathParameters.Count == (compiled ? 2 : 0) &&
                    ((Binding)priority.Bindings[0]).Path.PathParameters.Count == (compiled ? 2 : 0) &&
                    ((Binding)multi.Bindings[1]).Path.Path == nameof(DispatchTriggerDraft.Approved) &&
                    ((Binding)priority.Bindings[1]).Path.Path == nameof(DispatchTriggerDraft.Status),
                "Both binding collections must preserve native trigger ownership and child path kinds.");

            var initialFallback = new DispatchTriggerDraft { Status = "Hold" };
            secondary.DataContext = initialFallback;
            Check(secondary, "Waiting", "Dispatch held");
            initialFallback.Status = "Open";
            CheckFallbackTransition(secondary, location, "initial fallback");

            var firstLine = new DispatchTriggerLine { Quantity = 2 };
            var first = new DispatchTriggerDraft { Line = firstLine, Approved = true, Status = "Hold" };
            var second = new DispatchTriggerDraft { Status = "Open" };
            primary.DataContext = first;
            secondary.DataContext = second;
            Check(primary, "Waiting", "Dispatch open");
            Check(secondary, "Waiting", "Dispatch open");
            firstLine.Quantity = 12;
            firstLine.Status = "Hold";
            Check(primary, "Batch ready", "Dispatch held");
            Check(secondary, "Waiting", "Dispatch open");

            primary.Content = "Supervisor review";
            first.Approved = false;
            Check(primary, "Supervisor review", "Dispatch held");
            first.Approved = true;
            primary.ClearValue(ContentControl.ContentProperty);
            Check(primary, "Batch ready", "Dispatch held");

            first.Line = null;
            Check(primary, "Waiting", "Dispatch held");
            firstLine.Quantity = 20;
            firstLine.Status = "Open";
            Check(primary, "Waiting", "Dispatch held");
            first.Status = "Open";
            CheckFallbackTransition(primary, location, "fallback after primary loss");

            primary.DataContext = second;
            first.Line = new DispatchTriggerLine { Quantity = 15, Status = "Hold" };
            Check(primary, "Waiting", "Dispatch open");
            second.Line = new DispatchTriggerLine { Quantity = 14 };
            second.Approved = true;
            Check(primary, "Batch ready", "Dispatch open");
            Check(secondary, "Batch ready", "Dispatch open");
            primary.DataContext = null;
            Check(primary, "Waiting", "Dispatch held");
            Check(secondary, "Batch ready", "Dispatch open");

            ExerciseConditions(primary, secondary, style, compiled: compiled);
            Console.WriteLine($"{variant} {location}: MultiDataTrigger conditions kept per-control drafts and native setter precedence.");
            Console.WriteLine($"{variant} {location}: shared DataTrigger binding collections followed each control, fallback, and native precedence.");
        }
        return observedFallbackStates;

        void CheckFallbackTransition(Button button, string location, string phase)
        {
            HeadlessWindow.Pump();
            var toolTip = button.ToolTip as string;
            Require(Equals(button.Content, "Waiting") && toolTip is "Dispatch open" or "Dispatch held",
                "The fallback check must still show the waiting content and a known dispatch state.");
            if (stockFallbackStates is not null)
                Check(button, "Waiting", stockFallbackStates[(location, phase)]);
            observedFallbackStates.Add((location, phase), toolTip!);
            Console.WriteLine($"{variant} {location}: WPF priority trigger after {phase} changed to Open: {toolTip}.");
        }
    }

    private static void ExerciseConditions(Button primary, Button secondary, Style style, bool compiled)
    {
        var conditions = style.Triggers.OfType<MultiDataTrigger>().Single().Conditions;
        Require(conditions.Count == 3 &&
                conditions[0].Binding is Binding status && status.Path.PathParameters.Count == (compiled ? 1 : 0) &&
                conditions[1].Binding is MultiBinding aggregate && aggregate.Converter is DispatchReadyConverter &&
                ((Binding)aggregate.Bindings[0]).Path.PathParameters.Count == (compiled ? 2 : 0) &&
                ((Binding)aggregate.Bindings[1]).Path.Path == nameof(DispatchTriggerDraft.Approved) &&
                (compiled ? conditions[2].Binding is MultiBinding : conditions[2].Binding is Binding),
            "WPF must keep each condition and recognize ordinary, compiled, and expression binding forms.");

        var originalLine = new DispatchTriggerLine { Quantity = 3 };
        var original = new DispatchTriggerDraft { Line = originalLine, Approved = true };
        var other = new DispatchTriggerDraft { Line = new DispatchTriggerLine { Quantity = 20 } };
        primary.DataContext = original;
        secondary.DataContext = other;
        CheckTag(primary, null);
        CheckTag(secondary, null);

        originalLine.Quantity = 12;
        CheckTag(primary, "Dispatch verified");
        CheckTag(secondary, null);
        originalLine.Status = "Hold";
        CheckTag(primary, null);
        originalLine.Status = "Open";
        CheckTag(primary, "Dispatch verified");
        original.Status = "Hold";
        CheckTag(primary, null);

        primary.Tag = "Manual check";
        original.Status = "Open";
        CheckTag(primary, "Manual check");
        primary.ClearValue(FrameworkElement.TagProperty);
        CheckTag(primary, "Dispatch verified");

        primary.DataContext = other;
        originalLine.Quantity = 23;
        original.Status = "Hold";
        CheckTag(primary, null);
        other.Approved = true;
        CheckTag(primary, "Dispatch verified");
        CheckTag(secondary, "Dispatch verified");
        var retired = other.Line!;
        other.Line = null;
        retired.Quantity = 99;
        CheckTag(primary, null);
        CheckTag(secondary, null);
        other.Line = new DispatchTriggerLine { Quantity = 17 };
        CheckTag(primary, "Dispatch verified");
        primary.DataContext = null;
        CheckTag(primary, null);
        CheckTag(secondary, "Dispatch verified");

        static void CheckTag(Button button, string? expected)
        {
            HeadlessWindow.Pump();
            Require(Equals(button.Tag, expected), $"{button.Name}: expected condition tag '{expected}', got '{button.Tag}'.");
        }
    }

    private static void Check(Button button, string content, string toolTip)
    {
        HeadlessWindow.Pump();
        Require(Equals(button.Content, content) && Equals(button.ToolTip, toolTip),
            $"{button.Name}: expected '{content}' / '{toolTip}', got '{button.Content}' / '{button.ToolTip}'.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}