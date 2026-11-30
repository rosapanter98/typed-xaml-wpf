using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed partial class MultiDraft : ObservableObject
{
    [ObservableProperty]
    public partial int Quantity { get; set; }

    [ObservableProperty]
    public partial string Equipment { get; set; } = string.Empty;

    [ObservableProperty]
    public partial MultiDraft? Primary { get; set; }

    [ObservableProperty]
    public partial MultiDraft? Backup { get; set; }
}

public sealed class CheckoutSummaryConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        => values is [int quantity, string equipment] ? quantity.ToString(culture) + ": " + equipment : DependencyProperty.UnsetValue;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        if (TryReadQuantity(value, culture, out var quantity) && quantity >= 0)
            return [quantity, Binding.DoNothing];
        return [Binding.DoNothing, Binding.DoNothing];
    }

    internal static bool TryReadQuantity(object value, CultureInfo culture, out int quantity)
    {
        quantity = 0;
        return value is string text && text.IndexOf(':') is var separator && separator > 0 &&
            int.TryParse(text.AsSpan(0, separator), NumberStyles.Integer, culture, out quantity);
    }
}

public partial class StockMultiProbe : UserControl
{
    public StockMultiProbe() => InitializeComponent();
}

public partial class CompiledMultiProbe : UserControl
{
    public CompiledMultiProbe() => InitializeComponent();
}

internal static class CheckoutMultiSmoke
{
    internal static void Run()
    {
        Exercise(new StockMultiProbe(), "stock", compiled: false);
        Exercise(new CompiledMultiProbe(), "compiled", compiled: true);
        ExercisePriority(new StockMultiProbe(), "stock", compiled: false);
        ExercisePriority(new CompiledMultiProbe(), "compiled", compiled: true);
    }

    private static void Exercise(UserControl view, string variant, bool compiled)
    {
        var draft = new MultiDraft { Quantity = 2, Equipment = "Clamp" };
        view.DataContext = draft;
        using var window = new HeadlessWindow(view, 260, 150);
        var editor = AppSmoke.Named<TextBox>(view, "SummaryEditor");
        var mirror = AppSmoke.Named<TextBlock>(view, "SummaryMirror");
        var converter = (CheckoutSummaryConverter)view.Resources["SummaryConverter"];
        CheckChildren(editor, TextBox.TextProperty, draft, BindingMode.TwoWay);
        CheckChildren(mirror, TextBlock.TextProperty, draft, BindingMode.OneWay);
        Require(editor.Text == "2: Clamp" && mirror.Text == "2: Clamp", "Both native binding forms must display the same summary.");

        AppSmoke.SetText(editor, "7: text that must not overwrite equipment");
        Require(draft.Quantity == 7 && draft.Equipment == "Clamp" && mirror.Text == "7: Clamp",
            "ConvertBack must update only the writable quantity child.");
        AppSmoke.SetText(editor, "invalid");
        Require(draft.Quantity == 7 && draft.Equipment == "Clamp" && mirror.Text == "7: Clamp",
            "Rejected input must leave both source properties unchanged.");
        draft.Equipment = "Chain";
        HeadlessWindow.Pump();
        Require(editor.Text == "7: Chain" && mirror.Text == "7: Chain",
            "The stock child must still refresh both projections.");

        var replacement = new MultiDraft { Quantity = 5, Equipment = "Hoist" };
        view.DataContext = replacement;
        HeadlessWindow.Pump();
        CheckChildren(editor, TextBox.TextProperty, replacement, BindingMode.TwoWay);
        CheckChildren(mirror, TextBlock.TextProperty, replacement, BindingMode.OneWay);
        draft.Quantity = 99;
        draft.Equipment = "Retired";
        HeadlessWindow.Pump();
        Require(editor.Text == "5: Hoist" && mirror.Text == "5: Hoist",
            "The old draft must stop contributing after data context replacement.");
        AppSmoke.SetText(editor, "8: ignored caption");
        Require(replacement.Quantity == 8 && replacement.Equipment == "Hoist" && draft.Quantity == 99 && mirror.Text == "8: Hoist",
            "The converter must write only to the current draft's quantity.");
        Console.WriteLine($"{variant}: native MultiBinding mixed child paths, converted back selectively, and followed draft replacement.");

        void CheckChildren(DependencyObject target, DependencyProperty property, MultiDraft expected, BindingMode mode)
        {
            var multi = BindingOperations.GetMultiBindingExpression(target, property);
            Require(multi is not null && ReferenceEquals(multi.ParentMultiBinding.Converter, converter) && multi.ParentMultiBinding.Mode == mode,
                "WPF must own the outer MultiBinding and its resource converter.");
            var children = multi!.BindingExpressions.Cast<BindingExpression>().ToArray();
            Require(children.Length == 2 && children.All(child => ReferenceEquals(child.DataItem, expected)) &&
                children[0].ParentBinding.Mode == mode &&
                children[0].ParentBinding.Path.PathParameters.Count == (compiled ? 1 : 0) &&
                children[1].ParentBinding.Path.PathParameters.Count == 0 && children[1].ParentBinding.Path.Path == "Equipment",
                "The first child must use the expected typed path while the second stays an ordinary WPF binding.");
        }
    }

    private static void ExercisePriority(UserControl view, string variant, bool compiled)
    {
        var draft = new MultiDraft { Equipment = "Pickup desk" };
        view.DataContext = draft;
        using var window = new HeadlessWindow(view, 280, 180);
        var editor = AppSmoke.Named<TextBox>(view, "PriorityEditor");
        var status = AppSmoke.Named<TextBlock>(view, "PriorityStatus");
        var binding = BindingOperations.GetPriorityBindingExpression(editor, TextBox.TextProperty)
            ?? throw new InvalidOperationException("The editor must have a native PriorityBinding.");
        var statusBinding = BindingOperations.GetPriorityBindingExpression(status, TextBlock.TextProperty)
            ?? throw new InvalidOperationException("The status must have a native PriorityBinding.");
        var first = (BindingExpression)binding.BindingExpressions[0];
        var second = (BindingExpression)binding.BindingExpressions[1];
        Require(first.ParentBinding.Path.PathParameters.Count == (compiled ? 2 : 0) &&
                second.ParentBinding.Path.Path == "Equipment", "The two children must retain their expected path order.");
        Require(ReferenceEquals(binding.ActiveBindingExpression, second) && editor.Text == "Pickup desk" &&
                status.Text == "No supplier", "With both nested paths missing, the editor uses its backup and the status its fallback.");
        Write("Central pickup");
        Require(draft.Equipment == "Central pickup", "A write during failover must reach the active backup source.");

        var backup = new MultiDraft { Equipment = "Backup supplier" };
        draft.Backup = backup;
        HeadlessWindow.Pump();
        Require(status.Text == "Backup supplier" && ReferenceEquals(statusBinding.ActiveBindingExpression,
            statusBinding.BindingExpressions[1]), "The status selects the backup when it becomes available.");

        var primary = new MultiDraft { Equipment = "Main supplier" };
        draft.Primary = primary;
        HeadlessWindow.Pump();
        Require(ReferenceEquals(binding.ActiveBindingExpression, first) && editor.Text == "Main supplier" &&
                status.Text == "Main supplier", "Both targets must promote the primary when it resolves.");
        Write("Primary pickup");
        Require(primary.Equipment == "Primary pickup" && draft.Equipment == "Central pickup" &&
                backup.Equipment == "Backup supplier" && status.Text == "Primary pickup",
            "After promotion the write must reach only the primary.");

        draft.Primary = null;
        HeadlessWindow.Pump();
        primary.Equipment = "Retired";
        HeadlessWindow.Pump();
        Require(ReferenceEquals(binding.ActiveBindingExpression, second) && editor.Text == "Central pickup" &&
                status.Text == "Backup supplier", "Removing the primary restores both fallbacks and detaches the obsolete instance.");

        var replacement = new MultiDraft { Equipment = "Current pickup", Primary = new MultiDraft { Equipment = "Current supplier" } };
        view.DataContext = replacement;
        HeadlessWindow.Pump();
        Write("Current updated");
        Require(replacement.Primary.Equipment == "Current updated" && replacement.Equipment == "Current pickup" &&
                draft.Equipment == "Central pickup" && primary.Equipment == "Retired" && status.Text == "Current updated",
            "Replacing the draft must route edits and reads to the new active source.");
        Console.WriteLine($"{variant}: native PriorityBinding fallback, promotion, and active-child writes followed the current draft.");

        void Write(string value)
        {
            editor.SetCurrentValue(TextBox.TextProperty, value);
            binding.UpdateSource();
            HeadlessWindow.Pump();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
