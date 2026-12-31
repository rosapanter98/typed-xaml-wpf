# How to get strongly typed bindings in WPF

A binding typo can leave a WPF label blank. With Typed XAML for WPF, you
can make that typo fail `dotnet build` and get the location in the XAML file.

In a C# WPF project on Windows, run `dotnet add package TypedXaml.Wpf`.
This example uses the [MVVM Toolkit window and view model](Quickstart.md#use-the-mvvm-toolkit).

## Start with a working label

In ordinary WPF the label reads `EditorTitle` from its inherited `DataContext`.

~~~xml
<TextBlock Text="{Binding EditorTitle}" />
~~~

Keep the existing assignment to `DataContext`. Declare its type on the
window and change just the label to `tx:Bind`. Here is the whole view.

~~~xml
<Window x:Class="CheckoutDemo.MainWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:vm="clr-namespace:CheckoutDemo"
        xmlns:tx="urn:typed-xaml"
        tx:Scope.DataType="vm:CheckoutViewModel"
        Title="Checkout" Width="320" Height="140">
    <TextBlock Margin="16" Text="{tx:Bind EditorTitle}" />
</Window>
~~~

Run `dotnet run`. The quickstart model supplies **New checkout**.

## Break the binding deliberately

Change `EditorTitle` in the XAML to `EditorTtile` and run `dotnet build`.
Look for [TX0215](Diagnostics.md#tx0215) on the label. Check the source
type named in the diagnostic. If it is the window model but the label
belongs to an item, check the scope of the item template first.

Restore the spelling and rebuild. You can leave the other labels on
[ordinary WPF bindings](CompiledBindings.md) while converting one view at a time.
