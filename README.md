# Typed XAML for WPF

Add typed bindings, C# expressions, and visibility helpers to WPF XAML.
Typed XAML checks property paths and expression types at build time. With
the Native backend, WPF compiles and loads your views, styles, and resources.

## Try the checkout demo

Both editors run the same equipment loan workflow with a shared ViewModel and MySQL database.

[Build and run the demo](https://github.com/rosapanter98/typed-xaml-wpf/tree/main/samples/EquipmentCheckout) ·
[Stock WPF XAML](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/samples/EquipmentCheckout/Views/StockEditor.xaml) ·
[Typed XAML](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/samples/EquipmentCheckout/Views/CompiledEditor.xaml)

## What changes in your XAML

| In a stock WPF view | With Typed XAML |
| --- | --- |
| `Text="{Binding EditorTitle}"` | `Text="{tx:Bind EditorTitle}"` checks the property at build time. |
| A converter resource for Boolean visibility | `Visibility="{tx:Visible IsEmpty}"` |
| A converter or a calculated view-model property for a display label | `{tx:Expression ...}` handles small C# expressions and supported patterns. |
| Standard XAML namespace headers on each view | Selected pages can omit the standard headers. Assembly mappings can share app namespaces too. |
| Untyped bindings in templates, styles, and grid columns | Declare a type for the scope. `tx:RowType` can cover several DataGrid columns. |

You can start with one page and keep your WPF bindings, converters, and
`MultiBinding` or `PriorityBinding` where they fit. See the
[WPF before-and-after examples](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/SimpleXaml.md).

## Quickstart

Use Windows with the .NET 10.0.4xx or .NET 11 SDK. The Native backend was
tested with `net8.0-windows`, `net9.0-windows`, `net10.0-windows`, and `net11.0-windows`.
Your app can target .NET 8 while building with the newer SDK. NuGet reports
no framework assets because the package ships build tooling and analyzers.
See the [compatibility guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/NativeDevelopment.md#tested-compatibility)
for SourceGen and older SDK details.

### 1. Create a WPF project and install the packages

```powershell
dotnet new wpf -n CheckoutDemo
Set-Location CheckoutDemo
dotnet add package TypedXaml.Wpf --version 0.1.0
dotnet add package CommunityToolkit.Mvvm --version 8.4.2
```

### 2. Enable Native for one view

Add these groups inside the existing `<Project>` element of `CheckoutDemo.csproj`.
This lets WPF compile and load the view and enables Typed XAML on `MainWindow.xaml` only.
The package defaults to SourceGen when you enable it without selecting a backend.

```xml
<PropertyGroup>
  <WpfXsgEnabled>true</WpfXsgEnabled>
  <WpfXsgBackend>Native</WpfXsgBackend>
  <WpfXsgDefaultCompile>false</WpfXsgDefaultCompile>
</PropertyGroup>
<ItemGroup>
  <Page Update="MainWindow.xaml" WpfXsgCompile="true" />
</ItemGroup>
```

### 3. Replace the window and run it

Replace `MainWindow.xaml` with the following.

```xml
<Window x:Class="CheckoutDemo.MainWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:vm="clr-namespace:CheckoutDemo"
        xmlns:tx="urn:wxsg"
        x:DataType="vm:CheckoutViewModel"
        Title="Typed XAML quickstart" Width="340" Height="180">
    <StackPanel Margin="16">
        <TextBox Text="{tx:Bind EditorTitle, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
        <TextBlock Text='{tx:Expression ItemCount is > 0 ? "Items ready" : "No items"}' />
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
`WXSG0215` on the binding line. Restore the spelling to build again.

If you are migrating from LeXtudio's `XamlToCSharpGenerator.Generator.WPF`
package, replace the original reference with `TypedXaml.Wpf`.

[More XAML examples](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/SimpleXaml.md) ·
[Contributor guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/NativeDevelopment.md) ·
[SourceGen compatibility](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/SourceGen.md)

Based on [LeXtudio WXSG](https://github.com/lextudio/wxsg) and the
[shared XAML compiler](https://github.com/rosapanter98/XamlToCSharpGenerator/tree/wxsg-support).
[MIT license](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/LICENSE).
