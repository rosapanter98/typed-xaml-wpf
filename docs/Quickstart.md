# Quickstart

For a new C# WPF project on Windows, use .NET SDK 10 or 11 and Visual Studio
2026 or the .NET CLI. Typed XAML adds no app runtime DLLs.
[Check legacy SDK and IDE compatibility](NativeDevelopment.md#tested-compatibility).

## 1. Create a WPF project and install the packages

```powershell
dotnet new wpf -n CheckoutDemo
Set-Location CheckoutDemo
dotnet add package TypedXaml.Wpf
dotnet add package CommunityToolkit.Mvvm --version 8.4.2
```

This installs the latest stable library. The example uses explicit syntax
that works on 1.8 and 2.0. [Review the 2.0 defaults](Upgrade2.md) before
upgrading an existing app.

Typed XAML discovers views that declare `xmlns:tx="urn:typed-xaml"`.
No project file edits are required. The MVVM Toolkit supplies the observable
properties and command in this example.

## 2. Replace the window and run it

In `MainWindow.xaml`, `tx:Scope.DataType` tells the compiler which view model
to check. The code-behind sets the runtime `DataContext`.

```xml
<Window x:Class="CheckoutDemo.MainWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:vm="clr-namespace:CheckoutDemo"
        xmlns:tx="urn:typed-xaml"
        tx:Scope.DataType="vm:CheckoutViewModel"
        Title="Typed XAML quickstart" Width="340" Height="180">
    <StackPanel Margin="16" tx:StackPanel.Spacing="8">
        <TextBox Text="{tx:Bind EditorTitle, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
        <TextBlock
            Text="{tx:Expression Code='ItemCount is > 0 ? &quot;Items ready&quot; : &quot;No items&quot;'}" />
        <Button Content="Clear" Command="{tx:Bind ClearCommand}" />
    </StackPanel>
</Window>
```

Replace `MainWindow.xaml.cs` with the following.

```csharp
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Windows;

namespace CheckoutDemo;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new CheckoutViewModel();
    }
}

public sealed partial class CheckoutViewModel : ObservableObject
{
    [ObservableProperty]
    private string editorTitle = "New checkout";

    [ObservableProperty]
    private int itemCount = 1;

    [RelayCommand]
    private void Clear() => ItemCount = 0;
}
```

Run `dotnet run`. You can edit the title, and **Clear** changes the label
from “Items ready” to “No items”.

To see the compile-time check, close the window, change `EditorTitle` to
`EditorTtile` in `MainWindow.xaml`, and run `dotnet build`. Expect
`TX0215` on the binding line. Restore the spelling to build again.

## Use Typed XAML in an existing app

Install just `TypedXaml.Wpf` if you already have a view model. Keep the
existing `DataContext` and add the `tx` declaration, your model namespace
and `tx:Scope.DataType` to one view. Ordinary `{Binding}` still works
alongside `{tx:Bind}`.

The [repository README](../README.md) uses [build-time shorthand](SimpleXaml.md#wpf-before-and-after).
In Visual Studio, use `tx:StackPanel.Spacing` for `tx:Spacing` and
`tx:Expression` for `{= ...}` if the editor flags them.

If you are migrating from LeXtudio's `XamlToCSharpGenerator.Generator.WPF`
package, replace the original reference with `TypedXaml.Wpf`.

[Syntax index](README.md) · [Full XAML reference](SimpleXaml.md) ·
[Build diagnostics](Diagnostics.md) · [WPF compatibility](WpfCompatibility.md)

## Try the checkout demo

Equipment Checkout is a standalone sample in this repository. Its stock WPF
and Typed XAML editors share a ViewModel so you can compare the XAML for the
same workflow. EF Core, SQLite, and optional MySQL support belong to the sample.

To run it against the published NuGet package, clone the repository and run
these commands on Windows with the .NET 11 SDK installed.

~~~powershell
Set-Location samples/EquipmentCheckout
dotnet run
~~~

[Build and run the demo](../samples/EquipmentCheckout) ·
[Stock WPF XAML](../samples/EquipmentCheckout/Views/StockEditor.xaml) ·
[Typed XAML 1.0](../samples/EquipmentCheckout/Views/CompiledEditor.xaml)

[See validation, placeholders and empty states in one view](../samples/EquipmentCheckout/Verification/CompiledValidationProbe.xaml).

## Optional tools

[Install the migration CLI and Visual Studio extension](Migration.md#install-the-cli-and-visual-studio-extension)
to preview binding conversions, [find references](Migration.md#navigate-between-xaml-and-c)
and [complete typed paths](Migration.md#complete-a-typed-property-path).
See [editor tools](Migration.md#typed-xaml-editor-tools) for automatic namespace
imports, method arguments, tooltips and XAML colors.

## For coding agents

Start with the [syntax index](README.md) or give your assistant the
[plain-text guide](https://rosapanter98.github.io/typed-xaml-wpf/llms.txt).
For an existing app, try this prompt.

> Read the Typed XAML syntax index. Convert the search box and results list
> in this view. Check the actual view-model types, keep the existing update
> timing and validation, and build the WPF project. Show me the XAML diff.
