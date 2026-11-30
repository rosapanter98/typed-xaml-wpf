using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EquipmentCheckout.Verification;

public sealed class QuantityRangeProbeModel : ObservableObject
{
    private int available = 16;
    private ProbeLeaf draft = new() { Number = 8 };

    public int Available { get => available; set => SetProperty(ref available, value); }
    public ProbeLeaf Draft { get => draft; set => SetProperty(ref draft, value); }
}

public partial class StockQuantityRangeProbes : UserControl
{
    public StockQuantityRangeProbes() => InitializeComponent();
}

public partial class CompiledQuantityRangeProbes : UserControl
{
    public CompiledQuantityRangeProbes() => InitializeComponent();
}

internal static class QuantityRangeSmoke
{
    private sealed record Sample(string Stage, double Maximum, double Slider, int Draft, string Editor, bool ValidationError);

    internal static void Run()
    {
        var stock = Exercise(new StockQuantityRangeProbes());
        var compiled = Exercise(new CompiledQuantityRangeProbes());
        if (!stock.SequenceEqual(compiled))
            throw new InvalidOperationException("Slider behavior differs between stock and compiled WPF bindings." +
                Environment.NewLine + "Stock: " + string.Join(" | ", stock) +
                Environment.NewLine + "Compiled: " + string.Join(" | ", compiled));

        Console.WriteLine("PASS  stock and compiled sliders match across a changing limit, invalid text, and draft replacement");
        foreach (var sample in stock.Where(item => item.Stage is "lower limit" or "raise limit"))
            Console.WriteLine($"{sample.Stage}: maximum={sample.Maximum}, slider={sample.Slider}, draft={sample.Draft}");
    }

    private static List<Sample> Exercise(UserControl view)
    {
        var inventory = new QuantityRangeProbeModel();
        view.DataContext = inventory;
        var slider = AppSmoke.Named<Slider>(view, "QuantitySlider");
        var editor = AppSmoke.Named<TextBox>(view, "QuantityEditor");
        using var host = new HeadlessWindow(view, 360, 160);
        var samples = new List<Sample>();
        Observe("initial");
        Require(slider.Value == 8 && slider.Maximum == 16, "The bounds and initial draft reach the slider.");

        Slider.IncreaseSmall.Execute(null, slider);
        Observe("slider edit");
        Require(inventory.Draft.Number == 9 && editor.Text == "9", "The slider command writes through and updates the text editor.");

        inventory.Available = 6;
        Observe("lower limit");
        Require(slider.Value == 6 && slider.Maximum == 6, "The live upper bound clamps the slider.");
        inventory.Available = 20;
        Observe("raise limit");
        Require(slider.Maximum == 20, "The upper bound expands again.");

        int before = inventory.Draft.Number;
        AppSmoke.SetText(editor, "not a quantity");
        Observe("invalid text");
        Require(inventory.Draft.Number == before && Validation.GetHasError(editor), "Invalid text has no source write.");
        AppSmoke.SetText(editor, "14");
        Observe("corrected text");
        Require(slider.Value == 14 && inventory.Draft.Number == 14 && !Validation.GetHasError(editor),
            "A corrected value clears the error and updates the slider.");

        var retired = inventory.Draft;
        inventory.Draft = new ProbeLeaf { Number = 4 };
        Observe("replacement");
        Require(editor.Text == "4" && slider.Value == 4, "Both editors change to the replacement draft.");
        Slider.IncreaseSmall.Execute(null, slider);
        Observe("replacement slider edit");
        Require(inventory.Draft.Number == 5 && retired.Number == 14, "The slider writes only the current draft.");
        return samples;

        void Observe(string stage)
        {
            HeadlessWindow.Pump();
            samples.Add(new Sample(stage, slider.Maximum, slider.Value, inventory.Draft.Number,
                editor.Text, Validation.GetHasError(editor)));
        }
    }

    private static void Require(bool accepted, string message)
    {
        if (!accepted)
            throw new InvalidOperationException(message);
    }
}
