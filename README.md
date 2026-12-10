# Typed XAML for WPF

[![Windows CI](https://github.com/rosapanter98/typed-xaml-wpf/actions/workflows/windows-ci.yml/badge.svg?branch=main)](https://github.com/rosapanter98/typed-xaml-wpf/actions/workflows/windows-ci.yml)
[![NuGet version](https://img.shields.io/nuget/v/TypedXaml.Wpf)](https://www.nuget.org/packages/TypedXaml.Wpf)
[![NuGet downloads](https://img.shields.io/nuget/dt/TypedXaml.Wpf)](https://www.nuget.org/packages/TypedXaml.Wpf)

Typed XAML brings x:Bind-style compiled bindings, inline C# expressions, and
visibility helpers to WPF. It checks property paths and expression types at build
time. With the Native backend, WPF compiles and loads the views, styles, and
resources.

## Try the checkout demo

Both editors run the same equipment loan workflow with a shared ViewModel.
The demo uses SQLite by default and supports an optional MySQL connection.
From a clone on Windows with the .NET 11 SDK installed, run the sample with
the published package.

~~~powershell
Set-Location samples/EquipmentCheckout
dotnet run
~~~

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

This quickstart uses the published 0.1.0 package. Use Windows with the .NET
10.0.4xx or .NET 11 SDK. The Native backend was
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
[WPF feature coverage](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/WpfCompatibility.md) ·
[Migration and package-free ejection](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Migration.md) ·
[SourceGen compatibility](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/SourceGen.md) ·
[Compare WPF binding libraries](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/BindingComparison.md)

[Build the local examples gallery](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/NativeDevelopment.md#build-and-publish-the-documentation-site) to compare stock WPF with the 0.2 development build.

## Releases and compatibility

The quickstart above targets the published 0.1.0 package. The 0.2 development
build uses `urn:typed-xaml`, the `TypedXaml*` MSBuild settings, and `TX*`
diagnostics. It defaults to Native and discovers typed pages from their markup.
See the [0.2 development guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/NativeDevelopment.md#try-the-02-development-build)
for installation and the SDK and IDE test coverage. The
[0.2 one-view quickstart](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/NativeDevelopment.md#start-with-one-typed-view)
shows the new setup with the .NET 8 SDK.

The 0.x series may change these contracts. Starting with 1.0, patch and minor
releases preserve the documented XAML syntax, MSBuild settings, diagnostic IDs,
and build host requirements for valid projects. Compatibility-breaking changes
require a new major version and migration notes.
[Changelog](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/CHANGELOG.md).

## Performance measurements

The build benchmark used `0.2.0-alpha.82` on one Windows x64 workstation.
Both build variants target `net8.0-windows` with SDK 10.0.405. Each view has
two one-way bindings and a local control that exercises WPF's second markup
pass. The table reports median elapsed seconds from three Release runs per case.
Restore and MSBuild Clean run outside the timer. The edit changes one literal
`Tag` attribute, and the no-op build runs again without a source change.

| Views | Clean, stock / Native | One XAML edit, stock / Native | No-op, stock / Native |
| ---: | ---: | ---: | ---: |
| 10 | 2.39 / 4.05 | 2.30 / 3.88 | 0.49 / 0.58 |
| 100 | 2.81 / 6.13 | 2.80 / 5.09 | 0.51 / 0.66 |
| 500 | 4.26 / 14.75 | 4.26 / 9.53 | 0.54 / 0.98 |

The detached DataGrid benchmark used `0.2.0-alpha.82`, SDK 10.0.405, and
.NET 8.0.34. Each grid held 10,000 source rows. All runs had 24 realized rows
at the final scroll position. The table reports median milliseconds from
seven measured pairs after three alternating warm-up pairs.

| DataGrid workload | Stock WPF | Typed XAML |
| --- | ---: | ---: |
| Scroll to 100 positions and check the bound cell values | 277.67 | 266.92 |
| Increment 10,000 source values and settle the realized bindings | 0.70 | 0.68 |

Scroll samples ranged from 265.81 to 283.73 ms for stock WPF and 262.91 to
278.85 ms for Typed XAML. The fixture measures layout, virtualization, and
binding updates together. [Reproduce the benchmarks](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/NativeDevelopment.md#benchmark-wpf-builds).

Based on [LeXtudio WXSG](https://github.com/lextudio/wxsg) and the
[shared XAML compiler](https://github.com/rosapanter98/XamlToCSharpGenerator/tree/typed-xaml-support).
[MIT license](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/LICENSE).
