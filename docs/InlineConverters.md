# How to replace a WPF value converter with an inline expression

If a label only needs to distinguish an empty list from a nonempty one,
put the rule beside the label. Typed XAML checks the expression against
the view model at build time.

Start with the [MVVM Toolkit example](Quickstart.md#use-the-mvvm-toolkit).
Its `ItemCount` starts at three
and its **Clear** button sets the count to zero.

## Before · a converter resource

To try the converter, add this class to `CountLabel.cs` in `CheckoutDemo`.

~~~csharp
namespace CheckoutDemo;

public sealed class CountLabel : System.Windows.Data.IValueConverter
{
    public object Convert(object value, System.Type targetType,
        object parameter, System.Globalization.CultureInfo culture)
        => value is int count && count > 0 ? "Items ready" : "No items";

    public object ConvertBack(object value, System.Type targetType,
        object parameter, System.Globalization.CultureInfo culture)
        => throw new System.NotSupportedException();
}
~~~

Replace the window's `StackPanel` with this one. The button calls the
existing `Clear()` method in both examples.

~~~xml
<StackPanel>
    <StackPanel.Resources>
        <vm:CountLabel x:Key="Status" />
    </StackPanel.Resources>
    <TextBlock Text="{Binding ItemCount, Converter={StaticResource Status}}" />
    <Button Content="Clear" Command="{tx:Call Clear(), When='ItemCount > 0'}" />
</StackPanel>
~~~

## After · one display expression

Keep `xmlns:tx="urn:typed-xaml"` and `tx:Scope.DataType="vm:CheckoutViewModel"`
on the window. Single quotes around the XML attribute let you read both
strings without escaping them.

~~~xml
<StackPanel>
    <TextBlock Text='{= ItemCount > 0 ? "Items ready" : "No items"}' />
    <Button Content="Clear" Command="{tx:Call Clear(), When='ItemCount > 0'}" />
</StackPanel>
~~~

Run `dotnet run` and press **Clear**. The label should change from
**Items ready** to **No items**.

Keep a converter when you need `ConvertBack`, culture-specific formatting,
or a shared translation rule. For a simple show/hide condition, see
[visibility without a converter resource](SimpleXaml.md#skip-simple-converter-resources).
