using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed class DesignerProbeDraft : ObservableObject
{
    public string Name => "Checkout design-time draft";
    public string SecondaryName => "Alternate unsaved checkout draft";
}

public partial class StockDesignerProbe : UserControl
{
    public StockDesignerProbe() => InitializeComponent();
}

public partial class CompiledDesignerProbe : UserControl
{
    public CompiledDesignerProbe() => InitializeComponent();
}

public sealed class DesignerProbeReadout : TextBlock
{
    public string Variant { get; set; } = "";

    public DesignerProbeReadout()
    {
        Loaded += (_, _) => Record();
        var text = DependencyPropertyDescriptor.FromProperty(TextProperty, typeof(DesignerProbeReadout));
        text.AddValueChanged(this, (_, _) => { if (IsLoaded) Record(); });
    }

    private void Record()
    {
        if (!DesignerProperties.GetIsInDesignMode(this))
            return;
        var path = Environment.GetEnvironmentVariable("CHECKOUT_DESIGNER_PROBE_LOG");
        if (!string.IsNullOrEmpty(path))
        {
            var binding = BindingOperations.GetBindingExpressionBase(this, TextProperty);
            var context = DataContext?.GetType().Name ?? "none";
            var local = ReadLocalValue(TextProperty).GetType().Name;
            File.AppendAllText(path, $"{Environment.ProcessId}|{Variant}|{Text}|context={context}|binding={binding?.Status.ToString() ?? "none"}|local={local}|type={binding?.ParentBindingBase.GetType().Name ?? "none"}{Environment.NewLine}");
        }
    }
}
internal static class CheckoutDesignerProbe
{
    internal static void VerifyRuntime()
    {
        Check(new StockDesignerProbe(), false);
        Check(new CompiledDesignerProbe(), true);
        Console.WriteLine("PASS  runtime designer fixtures read the same draft and keep their authored binding paths");
    }

    private static void Check(UserControl view, bool compiled)
    {
        view.DataContext = new DesignerProbeDraft();
        using var host = new HeadlessWindow(view, 340, 160);
        var readout = (DesignerProbeReadout)((StackPanel)view.Content).Children[1];
        var binding = readout.GetBindingExpression(TextBlock.TextProperty);
#if CHECKOUT_DIRECT
        if (compiled)
        {
            if (readout.Text != "Checkout design-time draft" || binding is not null)
                throw new InvalidOperationException("Expected the runtime draft through the direct reader.");
            view.DataContext = null;
            if (readout.Text != "")
                throw new InvalidOperationException("The direct reader retained the previous draft.");
            return;
        }
#endif
        if (readout.Text != "Checkout design-time draft" ||
            binding is not { Status: BindingStatus.Active } ||
            binding.ParentBinding.Path.PathParameters.Count != (compiled ? 1 : 0))
            throw new InvalidOperationException("The design hint changed the runtime binding.");
    }
}