using System.Windows;
using System.Windows.Controls;

namespace EquipmentCheckout.Verification;

public partial class StockTriggerProbes : UserControl
{
    public StockTriggerProbes() => InitializeComponent();
}

public partial class CompiledTriggerProbes : UserControl
{
    public CompiledTriggerProbes() => InitializeComponent();
}

internal static class TriggerLifecycleSmoke
{
    internal static void Run()
    {
        Exercise(new StockTriggerProbes());
        Console.WriteLine("stock: shared trigger transitions, fallback, and native property precedence passed.");
        Exercise(new CompiledTriggerProbes());
        Console.WriteLine("compiled: shared trigger transitions, fallback, and native property precedence passed.");
    }

    private static void Exercise(UserControl view)
    {
        const string waiting = "Waiting for checkout";
        const string ready = "Ready for collection";
        const string batch = "Batch quantity";
        const string quantity = "Enter a quantity";
        const string missing = "No draft selected";

        var primary = AppSmoke.Named<Button>(view, "Primary");
        var secondary = AppSmoke.Named<Button>(view, "Secondary");
        var first = new ProbeModel { Flag = true };
        var second = new ProbeModel();
        primary.DataContext = first;
        secondary.DataContext = second;
        using var host = new HeadlessWindow(view, 420, 180);
        AssertStatus(primary, waiting, quantity);
        AssertStatus(secondary, waiting, quantity);

        var retired = first.Leaf!;
        retired.Number = 10;
        AssertStatus(primary, ready, batch);
        AssertStatus(secondary, waiting, quantity);

        primary.Content = "Manual review";
        first.Flag = false;
        AssertStatus(primary, "Manual review", batch);
        first.Flag = true;
        AssertStatus(primary, "Manual review", batch);
        primary.ClearValue(ContentControl.ContentProperty);
        AssertStatus(primary, ready, batch);

        first.Leaf = null;
        AssertStatus(primary, waiting, missing);
        retired.Number = 8;
        retired.Number = 10;
        AssertStatus(primary, waiting, missing);
        first.Leaf = new ProbeLeaf { Number = 10 };
        AssertStatus(primary, ready, batch);

        primary.DataContext = second;
        AssertStatus(primary, waiting, quantity);
        first.Flag = false;
        first.Leaf.Number = 10;
        AssertStatus(primary, waiting, quantity);
        second.Leaf!.Number = 10;
        AssertStatus(primary, waiting, batch);
        AssertStatus(secondary, waiting, batch);
        second.Flag = true;
        AssertStatus(primary, ready, batch);
        AssertStatus(secondary, ready, batch);
        primary.DataContext = null;
        AssertStatus(primary, waiting, missing);
        AssertStatus(secondary, ready, batch);
    }

    private static void AssertStatus(Button button, string content, string toolTip)
    {
        HeadlessWindow.Pump();
        if (!Equals(button.Content, content) || !Equals(button.ToolTip, toolTip))
            throw new InvalidOperationException(
                $"{button.Name}: expected '{content}' / '{toolTip}', got '{button.Content}' / '{button.ToolTip}'.");
    }
}
