# How to replace a WPF value converter with an inline expression

If a label only needs to distinguish an empty list from a nonempty one,
put the rule beside the label. Typed XAML checks the expression against
the view model at build time.

Install with `dotnet add package TypedXaml.Wpf --version 1.2.0`. Start with
the [C# WPF quickstart](Quickstart.md). Its `ItemCount` starts at one
and its **Clear** button sets the count to zero.

## Before · a converter resource

A conventional WPF implementation might have this converter in
`CheckoutDemo`.

~~~csharp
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

Register the converter and reference it from the binding.

~~~xml
<StackPanel>
    <StackPanel.Resources>
        <vm:CountLabel x:Key="Status" />
    </StackPanel.Resources>
    <TextBlock Text="{Binding ItemCount, Converter={StaticResource Status}}" />
    <Button Content="Clear" Command="{Binding ClearCommand}" />
</StackPanel>
~~~

## After · one display expression

Keep `xmlns:tx="urn:typed-xaml"` and `tx:Scope.DataType="vm:CheckoutViewModel"`
on the window. Single quotes around the XML attribute let you read both
strings without escaping them.

~~~xml
<StackPanel>
    <TextBlock Text='{tx:Expression ItemCount is > 0 ? "Items ready" : "No items"}' />
    <Button Content="Clear" Command="{Binding ClearCommand}" />
</StackPanel>
~~~

Run `dotnet run` and press **Clear**. The label should change from
**Items ready** to **No items**. If the editor flags the quotes, the
[quickstart](Quickstart.md) shows the explicit `Code=` spelling.

Keep a converter when you need `ConvertBack`, culture-specific formatting,
or a shared translation rule. For a simple show/hide condition, see
[visibility without a converter resource](SimpleXaml.md#skip-simple-converter-resources).
