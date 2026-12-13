# Typed XAML for WPF

[![Windows CI](https://github.com/rosapanter98/typed-xaml-wpf/actions/workflows/windows-ci.yml/badge.svg?branch=main)](https://github.com/rosapanter98/typed-xaml-wpf/actions/workflows/windows-ci.yml)
[![NuGet version](https://img.shields.io/nuget/v/TypedXaml.Wpf)](https://www.nuget.org/packages/TypedXaml.Wpf)
[![NuGet downloads](https://img.shields.io/nuget/dt/TypedXaml.Wpf)](https://www.nuget.org/packages/TypedXaml.Wpf)

**Write less WPF markup. Catch binding mistakes at build time.**

[Quickstart](#quickstart) · [Syntax index](docs/README.md) · [WPF before & after](https://rosapanter98.github.io/typed-xaml-wpf/) · [Checkout demo](#try-the-checkout-demo) · [For coding agents](#for-coding-agents)

```xml
<StackPanel tx:StackPanel.Spacing="8">
    <TextBox tx:TextBox.Placeholder="Search equipment"
             Text="{tx:Bind Query, Mode=TwoWay, Debounce=250}" />
    <TextBlock Text="{tx:Format 'Showing {VisibleCount} of {TotalCount} items'}" />
    <Button Content="Export" Command="{tx:Call ExportAsync(), When='VisibleCount > 0'}" />
</StackPanel>
```

Here, WPF waits 250 ms after typing to update `Query`. Export stays disabled
when there are no results or while the call is running. Misspell `VisibleCount`
and the build points to the XAML.

Add [TypedXaml.Wpf](https://www.nuget.org/packages/TypedXaml.Wpf) to a C# WPF
project. Declare `xmlns:tx="urn:typed-xaml"` and `tx:Scope.DataType="vm:CheckoutViewModel"`
on your view, with `vm` mapped to your model namespace. Keep setting `DataContext`
as usual. You can adopt one view at a time, mix in ordinary `{Binding}` and
keep your existing controls, styles and converters. No extra app runtime DLLs.

## What you can skip

### The visibility converter

**Stock WPF** can use a shared Boolean converter. Here it lives in the panel resources.

```xml
<StackPanel>
    <StackPanel.Resources>
        <BooleanToVisibilityConverter x:Key="BoolToVisibility" />
    </StackPanel.Resources>
    <TextBlock Text="No results"
               Visibility="{Binding IsEmpty, Converter={StaticResource BoolToVisibility}}" />
</StackPanel>
```

**Typed XAML** checks the Boolean property and collapses the element when false.

```xml
<TextBlock Text="No results" Visibility="{tx:Visible IsEmpty}" />
```

### Grid definitions and repeated margins

```xml
<Grid tx:Grid.Rows="Auto,*" tx:Grid.Columns="Auto,*"
      tx:Grid.RowSpacing="8" tx:Grid.ColumnSpacing="12">
    <Label Content="_Search" tx:Label.For="SearchBox" />
    <TextBox x:Name="SearchBox" tx:Grid.Cell="0,1" Text="{tx:Bind Query}" />
    <DataGrid tx:Grid.Cell="1,0,1,2" ItemsSource="{tx:Bind Loans}"
              IsReadOnly="True" tx:DataGrid.Columns="Equipment,Borrower,Returned" />
</Grid>
```

`Cell` takes row, column and optional spans. Here the DataGrid spans both columns.
[Read-only columns](docs/SimpleXaml.md#infer-a-row-type-from-itemssource)
follow the list order and Boolean properties get checkboxes.

### Walking up the tree to find a command

```xml
<ItemsControl ItemsSource="{tx:Bind Loans}">
    <ItemsControl.ItemTemplate>
        <DataTemplate>
            <Button Content="Return" Command="{tx:Call Parent.Return(Item)}" />
        </DataTemplate>
    </ItemsControl.ItemTemplate>
</ItemsControl>
```

In an [inline item template](docs/SimpleXaml.md#call-the-parent-view-model-from-an-item-template),
`Parent` is the list's view model and `Item` is the current loan.
The compiler checks the argument against `Return(Loan loan)`.

### A view-model property just for a caption

```xml
<TextBlock Text='{= ItemCount is > 0 ? "Items ready" : "No items"}' />
```

This is [build-time shorthand](docs/SimpleXaml.md#put-small-display-expressions-in-xaml).
The stock XAML editor may flag `{= ...}`. The quickstart uses the editor-friendly
`tx:Expression` form. For reusable logic, keep a property and bind to it.

[Browse more recipes](docs/README.md) for form validation, keyboard shortcuts,
async results, typed resources, templates and shared namespaces.

## Quickstart

For a new C# WPF project on Windows, use .NET SDK 10 or 11 and Visual Studio
2026 or the .NET CLI. Typed XAML 1.0 discovers typed
views automatically and adds no app runtime DLLs.
[Check legacy SDK and IDE compatibility](docs/NativeDevelopment.md#tested-compatibility).

### 1. Create a WPF project and install the packages

```powershell
dotnet new wpf -n CheckoutDemo
Set-Location CheckoutDemo
dotnet add package TypedXaml.Wpf --version 1.0.0
dotnet add package CommunityToolkit.Mvvm --version 8.4.2
```

No `.csproj` edits are required—Native mode automatically detects views that
use `urn:typed-xaml`.

### 2. Replace the window and run it

Replace `MainWindow.xaml` with the following.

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

If you are migrating from LeXtudio's `XamlToCSharpGenerator.Generator.WPF`
package, replace the original reference with `TypedXaml.Wpf`.

[Syntax index](docs/README.md) · [Full XAML reference](docs/SimpleXaml.md) ·
[Build diagnostics](docs/Diagnostics.md) · [WPF compatibility](docs/WpfCompatibility.md)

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

[Build and run the demo](samples/EquipmentCheckout) ·
[Stock WPF XAML](samples/EquipmentCheckout/Views/StockEditor.xaml) ·
[Typed XAML 1.0](samples/EquipmentCheckout/Views/CompiledEditor.xaml)

[See validation, placeholders and empty states in one view](samples/EquipmentCheckout/Verification/CompiledValidationProbe.xaml).

## For coding agents

Start with the [syntax index](docs/README.md) or give your assistant the
[plain-text guide](https://rosapanter98.github.io/typed-xaml-wpf/llms.txt).
For an existing app, try this prompt.

> Read the Typed XAML syntax index. Convert the search box and results list
> in this view. Check the actual view-model types, keep the existing update
> timing and validation, and build the WPF project. Show me the XAML diff.

## Optional migration and editor tools

Install the matching migration CLI with
`dotnet tool install --global TypedXaml.Wpf.Tool --version 1.0.0`.
Before renaming a view model property, preview its uses in [direct bindings,
nested paths, and expressions](docs/Migration.md#preview-xaml-references-before-renaming-a-viewmodel-property).

Use [`analyze` and `migrate`](docs/Migration.md) to review existing WPF
bindings and preview conversions. The CLI can also
[eject a Native project](docs/Migration.md#eject-a-native-project).

For Visual Studio 2026, download and open
`TypedXaml.Wpf.VisualStudio.vsix` from the matching [GitHub release](https://github.com/rosapanter98/typed-xaml-wpf/releases).
Use [Go to Definition and Find References in XAML](docs/Migration.md#navigate-between-xaml-and-c) under `Ctrl+.`.
Use [List Members](docs/Migration.md#complete-a-typed-property-path) for typed
binding paths. The 1.0.0 VSIX also offers method and argument
completion in `tx:Call`, named targets for `tx:Label.For` and row properties
for `tx:DataGrid.Columns`. Hover a bound property for its type and summary.
[Editor setup and examples](docs/Migration.md#typed-xaml-editor-tools) cover
automatic `xmlns:tx` imports and the XAML color settings.

## Releases and compatibility

Native uses `urn:typed-xaml`, `TypedXaml*` MSBuild settings and `TX*` diagnostics.
Version 1.0 uses Native exclusively. Builds that select
SourceGen fail with [TX0317](docs/Diagnostics.md#tx0317). Projects that
depend on SourceGen can stay on [0.9.0](docs/SourceGen.md). Visual Basic
projects can [stay on 0.7.0](docs/SourceGen.md#visual-basic-projects).

Upgrading from `0.1.0`? Rename `WpfXsg*` properties, `urn:wxsg`, and `WXSG*`
suppressions (`TX0302` / `TX0229` flag any remaining legacy settings). See the
[compatibility guide](docs/NativeDevelopment.md#tested-compatibility)
for SDK and IDE coverage.

Starting with 1.0, the [compatibility contract](docs/WpfCompatibility.md#what-stays-compatible-in-1x)
covers documented XAML, including [shorthand](docs/SimpleXaml.md#wpf-before-and-after),
binding defaults, supported project settings, resource key constants, CLI
commands and diagnostic IDs. Compiler process reuse remains experimental.
See [upgrading project settings](docs/Migration.md#upgrading-project-settings)
for the 1.0 setting names.
[Changelog](CHANGELOG.md) · [Roadmap](docs/Roadmap.md)

[Contributor guide](docs/NativeDevelopment.md) ·
[Inspect generated bindings](docs/NativePublication.md#read-a-generated-binding) ·
[Compare WPF binding libraries](docs/BindingComparison.md)

## Performance measurements

Build-time checks add work. In a 500-view project, a one-view edit took
7.43 s with Typed XAML and 4.93 s with stock WPF. An unchanged build took
0.89 s and 0.66 s respectively.

<details>
<summary>Build and DataGrid measurements, methodology and reproduction steps</summary>

Since 0.6.0, editing one view can
[reuse the prepared XAML and binding code for unchanged views](docs/NativePublication.md#reuse-after-editing-a-view).
WPF still runs its own markup and C# compilation steps.

For projects that keep their view models in a referenced library, an
implementation-only change can rebuild the model DLL and reuse the prepared
XAML. [When a C# edit rebuilds typed XAML](docs/NativeDevelopment.md#when-a-c-edit-rebuilds-typed-xaml)

We measured 500 views on Windows x64 with SDK 10.0.405 and
`net10.0-windows`. Each view had two one-way bindings and a local control
that required WPF's second markup pass.

| Project layout | Compiler | Clean build | Edit one view | No changes |
| --- | --- | ---: | ---: | ---: |
| One project | Stock WPF | 4.96 s | 4.93 s | 0.66 s |
| One project | Typed XAML | 17.03 s | 7.43 s | 0.89 s |
| Seven projects | Stock WPF | 9.24 s | 5.74 s | 1.40 s |
| Seven projects | Typed XAML | 16.01 s | 7.56 s | 1.51 s |

These are medians of three Release builds per case on the development
branch. We alternated build order, disabled build servers and excluded
restore and clean commands. The XAML edit changed a single `Tag`.
Clean builds varied most. The single-project Typed XAML timings ranged
from 12.16 to 33.21 seconds.

In the single project, editing an unrelated C# method took 4.84 seconds
with stock WPF and 9.06 seconds with Typed XAML. Native ran preparation
again for each C# edit and reused its outputs on all unchanged builds.

The seven-project test used a host, a shared MVVM Toolkit model and five
100-view libraries. Both apps loaded every view and checked property
updates before and after each XAML edit.

For runtime measurements, we used two detached WPF DataGrids on .NET 10.0.16
with 10,000 source rows. Each value is the median of seven alternating
pairs following three warm-up pairs. Both grids realized up to 24 rows
at the final scroll position.

| DataGrid workload | Stock WPF | Typed XAML |
| --- | ---: | ---: |
| Scroll to 100 positions and check the bound cells | 248.74 ms | 264.29 ms |
| Increment 10,000 values and let the grid settle | 0.63 ms | 0.65 ms |

Scrolling includes layout, virtualization and binding work. The update
test checks the last visible cell after the model changes.
[Reproduce the single-project and DataGrid benchmarks](docs/NativeDevelopment.md#benchmark-wpf-builds).

</details>

Based on [LeXtudio WXSG](https://github.com/lextudio/wxsg) and the
[shared XAML compiler](https://github.com/rosapanter98/XamlToCSharpGenerator/tree/typed-xaml-support).
[MIT license](LICENSE).
