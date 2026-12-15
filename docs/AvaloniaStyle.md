# Avalonia-style spacing and text fields in WPF

If you like [Avalonia StackPanel spacing](https://docs.avaloniaui.net/controls/layout/panels/stackpanel),
you can use the same layout idea with WPF controls. Typed XAML adds a
build step and requires no Avalonia runtime.

In a C# WPF project, run `dotnet add package TypedXaml.Wpf`
and add `xmlns:tx="urn:typed-xaml"` to the window.

## Before · margins on each child

~~~xml
<StackPanel Margin="16">
    <Label Content="_Search" Target="{Binding ElementName=SearchBox}" Margin="0,0,0,8" />
    <TextBox x:Name="SearchBox" Margin="0,0,0,8" />
    <Button Content="Find equipment" />
</StackPanel>
~~~

## After · set the gap once

~~~xml
<StackPanel Margin="16" tx:StackPanel.Spacing="8">
    <Label Content="_Search" Target="{Binding ElementName=SearchBox}" />
    <TextBox x:Name="SearchBox" />
    <Button Content="Find equipment" />
</StackPanel>
~~~

The outer margin still belongs to the panel. The spacing goes between
its children. You can move the button without moving a trailing margin.

## Give the input a hint

Replace the text box in the second version with this field. Keep the label
so the field still has a name when the hint disappears.

~~~xml
<TextBox x:Name="SearchBox"
         tx:TextBox.Placeholder="Name or asset number"
         tx:TextBox.SelectAllOnFocus="True" />
~~~

Run `dotnet run`. Type an asset number, tab to the button, then press
Shift+Tab to return. The text should be selected for replacement.

Prefer `Spacing="8"`? [Prefix-free properties](NativeDevelopment.md#control-properties-without-the-tx-prefix)
are enabled by default in 2.0 and available by opt-in from 1.1.
The attached form above is easier for the stock Visual Studio XAML
editor to recognize. See also [compact Grid layouts](SimplerXaml.md).
