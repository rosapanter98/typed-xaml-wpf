using System.Windows;
using System.Windows.Controls;

namespace TypedXaml.Wpf.Controls;

/// <summary>A closed interval with separately focusable native sliders.</summary>
[TemplatedControl]
public sealed partial class RangeSlider : Control
{
    [DependencyProperty(Changed = nameof(Refresh), Validate = nameof(Finite))]
    public partial double Minimum { get; set; }

    [DependencyProperty(100d, Changed = nameof(Refresh), Validate = nameof(Finite), Coerce = nameof(ClampMaximum))]
    public partial double Maximum { get; set; }

    [DependencyProperty(1d, Changed = nameof(Refresh), Validate = nameof(Positive))]
    public partial double SmallChange { get; set; }

    [DependencyProperty(100d, TwoWay = true, Changed = nameof(Refresh), Validate = nameof(Finite), Coerce = nameof(ClampUpper))]
    public partial double UpperValue { get; set; }

    [DependencyProperty(TwoWay = true, Changed = nameof(Refresh), Validate = nameof(Finite), Coerce = nameof(ClampLower))]
    public partial double LowerValue { get; set; }

    [Part, PartEvent(nameof(Slider.ValueChanged), nameof(Changed))]
    private partial Slider? Lower { get; }

    [Part, PartEvent(nameof(Slider.ValueChanged), nameof(Changed))]
    private partial Slider? Upper { get; }

    private bool synchronizing;

    static partial void OnStyleInitialized() =>
        FocusableProperty.OverrideMetadata(typeof(RangeSlider), new FrameworkPropertyMetadata(false));

    private static bool Finite(double value) => double.IsFinite(value);
    private static bool Positive(double value) => Finite(value) && value > 0;
    private double ClampMaximum(double value) => Math.Max(Minimum, value);
    private double ClampUpper(double value) => Math.Clamp(value, Minimum, Maximum);
    private double ClampLower(double value) => Math.Clamp(value, Minimum, UpperValue);

    private static void Refresh(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.Property == MinimumProperty) sender.CoerceValue(MaximumProperty);
        if (args.Property == MinimumProperty || args.Property == MaximumProperty) sender.CoerceValue(UpperValueProperty);
        if (args.Property != LowerValueProperty) sender.CoerceValue(LowerValueProperty);
        ((RangeSlider)sender).Synchronize();
    }

    partial void OnPartsApplied() => Synchronize();

    private void Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (synchronizing) return;
        var property = sender == Lower ? LowerValueProperty : UpperValueProperty;
        var value = sender == Lower ? Math.Min(UpperValue, e.NewValue) : Math.Max(LowerValue, e.NewValue);
        // SetCurrentValue is itself a coercion. A subsequent bounds change would
        // otherwise resurrect the previous unbound local value.
        if (DependencyPropertyHelper.GetValueSource(this, property).IsExpression) SetCurrentValue(property, value);
        else SetValue(property, value);
        Synchronize();
    }

    private void Synchronize()
    {
        if (synchronizing) return;
        synchronizing = true;
        try
        {
            Configure(Lower, LowerValue);
            Configure(Upper, UpperValue);
            if (Lower != null && Upper != null)
            {
                bool lowerOnTop = LowerValue == UpperValue && UpperValue > (Minimum + Maximum) / 2.0;
                Panel.SetZIndex(Lower, lowerOnTop ? 2 : 0);
                Panel.SetZIndex(Upper, 1);
            }
        }
        finally { synchronizing = false; }
    }

    private void Configure(Slider? part, double value)
    {
        if (part == null) return;
        part.SetCurrentValue(Slider.MinimumProperty, Minimum);
        part.SetCurrentValue(Slider.MaximumProperty, Maximum);
        part.SetCurrentValue(Slider.TickFrequencyProperty, SmallChange);
        part.SetCurrentValue(Slider.SmallChangeProperty, SmallChange);
        part.SetCurrentValue(Slider.ValueProperty, value);
    }
}
