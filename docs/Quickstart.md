# Quickstart

**TypedXaml.Wpf** checks WPF bindings at build time and compiles into your app with **no extra runtime DLLs**. Works with C# WPF projects on Windows (.NET 8+ SDK).

## 1. Create a WPF project and install the packages

```powershell
dotnet new wpf -n CheckoutDemo
Set-Location CheckoutDemo
dotnet add package TypedXaml.Wpf
dotnet add package CommunityToolkit.Mvvm --version 8.4.2
```

Typed XAML automatically discovers views that declare `xmlns:tx="urn:typed-xaml"` (or use 2.0 compact syntax) — no `.csproj` edits required. `CommunityToolkit.Mvvm` is optional and only used here for observable properties.

## 2. Replace the window and run it

In `MainWindow.xaml`, `tx:Scope.DataType` tells the compiler which view model to check while WPF reads the runtime `DataContext` as usual.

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
        <TextBlock Text='{= ItemCount > 0 ? "Items ready" : "No items"}' />
        <Button Content="Clear" Command="{tx:Call Clear(), When='ItemCount > 0'}" />
    </StackPanel>
</Window>
```

Replace `MainWindow.xaml.cs` with the following:

```csharp
using CommunityToolkit.Mvvm.ComponentModel;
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
    private int itemCount = 3;

    public void Clear() => ItemCount = 0;
}
```

Run `dotnet run`. Edit the title or click **Clear** — the button disables automatically when `ItemCount` reaches `0`.

To see the build-time check, change `EditorTitle` to `EditorTtile` in `MainWindow.xaml` and run `dotnet build`. You’ll get `TX0215` pointing directly at the XAML attribute.

## Use Typed XAML in an existing app

Install just `TypedXaml.Wpf` — existing views and ordinary `{Binding}` keep working untouched. Add `xmlns:tx="urn:typed-xaml"` and `tx:Scope.DataType` to one view at a time.

- [2.0 compact syntax defaults](Upgrade2.md) — omit `tx:` prefixes (`Spacing="8"`, `{Bind Name}`, `<Column Bind="Equipment" />`).
- [Syntax index](README.md) · [XAML reference](SimpleXaml.md) · [Diagnostics](Diagnostics.md) · [WPF compatibility](WpfCompatibility.md)
- Migrating from `XamlToCSharpGenerator.Generator.WPF`? Replace that package reference with `TypedXaml.Wpf`.

## Try the checkout demo

Equipment Checkout is a standalone sample in this repository with side-by-side stock WPF and Typed XAML views sharing the same ViewModel:

```powershell
Set-Location samples/EquipmentCheckout
dotnet run
```

[Equipment Checkout sample](../samples/EquipmentCheckout) · [Stock WPF XAML](../samples/EquipmentCheckout/Views/StockEditor.xaml) · [Typed XAML](../samples/EquipmentCheckout/Views/CompiledEditor.xaml)

## Optional tools

[Install the CLI and Visual Studio extension](Migration.md#install-the-cli-and-visual-studio-extension) for binding audits (`dotnet typed-xaml analyze`), `F12` Go to Definition between XAML and C#, `Ctrl+Space` path completion, and `Ctrl+.` typo fixes.

## For coding agents

Point your assistant at the [syntax index](README.md) or [llms.txt](https://rosapanter98.github.io/typed-xaml-wpf/llms.txt). Example prompt for an existing view:

> Read the Typed XAML syntax index. Convert the search box and results list in this view. Check the actual view-model types, keep the existing update timing and validation, and build the WPF project. Show me the XAML diff.
