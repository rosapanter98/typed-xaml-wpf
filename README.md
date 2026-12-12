# Typed XAML for WPF

[![Windows CI](https://github.com/rosapanter98/typed-xaml-wpf/actions/workflows/windows-ci.yml/badge.svg?branch=main)](https://github.com/rosapanter98/typed-xaml-wpf/actions/workflows/windows-ci.yml)
[![NuGet version](https://img.shields.io/nuget/v/TypedXaml.Wpf)](https://www.nuget.org/packages/TypedXaml.Wpf)
[![NuGet downloads](https://img.shields.io/nuget/dt/TypedXaml.Wpf)](https://www.nuget.org/packages/TypedXaml.Wpf)

Typed XAML brings x:Bind-style compiled bindings, inline C# expressions, and
visibility helpers to WPF. It checks property paths and expression types at build
time. With the Native backend, WPF compiles and loads the views, styles, and
resources.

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
[Typed XAML](samples/EquipmentCheckout/Views/CompiledEditor.xaml)

## What changes in your XAML

| In a stock WPF view | With Typed XAML |
| --- | --- |
| `Text="{Binding EditorTitle}"` | `Text="{tx:Bind EditorTitle}"` checks the property at build time. |
| A converter resource for Boolean visibility | `Visibility="{tx:Visible IsEmpty}"` |
| An editable field with a formatting and parsing converter | [`{tx:Bind FormatKm(DistanceMeters), BindBack=ParseKm, Mode=TwoWay}`](docs/SimpleXaml.md#write-an-edited-value-back-through-a-method). |
| A converter or a calculated view-model property for a display label | `{tx:Expression Code="ItemCount > 0"}` checks the expression at build time. |
| An event handler that forwards to the view model | [`{tx:Call SearchAsync()}`](docs/SimpleXaml.md#call-a-view-model-method-from-a-wpf-event) checks the method and its arguments. |
| A command property for a single button | [`Command="{tx:Call SaveAsync(), When='CanSave'}"`](docs/SimpleXaml.md#call-a-view-model-method-from-a-command) disables the button while saving. |
| An ancestor binding and a command parameter on a row button | [`Command="{tx:Call Parent.Return(Item)}"`](docs/SimpleXaml.md#call-the-parent-view-model-from-an-item-template) passes the row to the parent view model. |
| Standard XAML namespace headers on each view | Selected pages can omit the standard headers. Assembly mappings can share app namespaces too. |
| Untyped bindings in templates, styles, and grid columns | Use `tx:Scope.DataType` for a scope and `tx:Grid.RowType` for DataGrid columns. |
| Repeated child margins in a stack panel | Set `tx:StackPanel.Spacing="8"` on the panel. |

You can start with one page and keep your WPF bindings, converters, and
`MultiBinding` or `PriorityBinding` where they fit. See the
[WPF before-and-after examples](docs/SimpleXaml.md).

## Quickstart

Use a C# WPF project on Windows with the .NET 8, 9, 10, or 11 SDK. Native is the
default, discovers typed XAML pages automatically from their markup, and adds
no app runtime DLL. See the
[Compatibility guide](docs/NativeDevelopment.md#development-build-compatibility-and-settings)
for tested SDKs, IDE coverage, and SourceGen details.

### 1. Create a WPF project and install the packages

```powershell
dotnet new wpf -n CheckoutDemo
Set-Location CheckoutDemo
dotnet add package TypedXaml.Wpf --version 0.9.0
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
        <TextBlock Text="{tx:Expression Code='ItemCount is > 0 ? &quot;Items ready&quot; : &quot;No items&quot;'}" />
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

[More XAML examples](docs/SimpleXaml.md) ·
[Contributor guide](docs/NativeDevelopment.md) ·
[WPF feature coverage](docs/WpfCompatibility.md) ·
[Migration and package-free ejection](docs/Migration.md) ·
[SourceGen deprecation and migration](docs/SourceGen.md) ·
[Inspect generated bindings](docs/NativePublication.md#read-a-generated-binding) ·
[Compare WPF binding libraries](docs/BindingComparison.md)

Compare stock WPF and Typed XAML side by side in the [examples gallery](https://rosapanter98.github.io/typed-xaml-wpf/).
The [syntax reference](docs/SimpleXaml.md) leads with the forms the Visual Studio
XAML schema understands and labels the shortcuts Native accepts at build time.

## Optional migration and editor tools

Install the matching migration CLI with
`dotnet tool install --global TypedXaml.Wpf.Tool --version 0.9.0`.
Before renaming a view model property, preview its uses in [direct bindings,
nested paths, and expressions](docs/Migration.md#preview-xaml-references-before-renaming-a-viewmodel-property).

For projects using the deprecated C# SourceGen backend, scan the solution and
[preview the switch to Native](docs/Migration.md#switch-one-project-to-native)
for one project at a time.

~~~powershell
dotnet typed-xaml analyze .\Orders.sln --sourcegen
dotnet typed-xaml migrate .\Orders.csproj --sourcegen
~~~

Add `--apply` to the second command to edit the project. The CLI checks the
Native build and rolls back the edit if verification fails.

For Visual Studio 17.8 or later, download and open
`TypedXaml.Wpf.VisualStudio.vsix` from the matching [GitHub release](https://github.com/rosapanter98/typed-xaml-wpf/releases).
Use [Go to Definition and Find References in XAML](docs/Migration.md#navigate-between-xaml-and-c) under `Ctrl+.`.

## Releases and compatibility

Native uses `urn:typed-xaml`, `TypedXaml*` MSBuild settings and `TX*` diagnostics.
C# projects that rely on [SourceGen features](docs/SourceGen.md) can keep
using that backend during migration. Visual Basic projects that need Typed
XAML should [stay on 0.7.0](docs/SourceGen.md#visual-basic-projects).

Upgrading from `0.1.0`? Rename `WpfXsg*` properties, `urn:wxsg`, and `WXSG*`
suppressions (`TX0302` / `TX0229` flag any remaining legacy settings). See the
[compatibility guide](docs/NativeDevelopment.md#development-build-compatibility-and-settings)
for SDK and IDE coverage.

The 0.x series may change these contracts. Starting with 1.0, patch and minor
releases preserve the documented XAML syntax, MSBuild settings, diagnostic IDs,
and build host requirements for valid projects. Compatibility-breaking changes
require a new major version and migration notes.
[Changelog](CHANGELOG.md).

## Performance measurements

Since 0.6.0, editing one view can
[reuse the prepared XAML and binding code for unchanged views](docs/NativePublication.md#reuse-after-editing-a-view).
WPF still runs its own markup and C# compilation steps.

For projects that keep their view models in a referenced library, an
implementation-only change can rebuild the model DLL and reuse the prepared
XAML. [When a C# edit rebuilds typed XAML](docs/NativeDevelopment.md#when-a-c-edit-rebuilds-typed-xaml)

We measured warm Release builds of 500 views on a Windows x64 workstation
on December 12, 2026. Each view has two one-way bindings and a local control
that exercises WPF's second markup pass. The edit changes one `Tag` value.
The next build runs with no changes.

| Median build time | Stock WPF | Native 0.7.0 | Native 0.8.0 candidate |
| --- | ---: | ---: | ---: |
| Edit one view | 2.29 s | 5.27 s | 5.18 s |
| Build again unchanged | 0.66 s | 0.95 s | 1.01 s |

Each median covers 12 runs after warm-up, alternating project order. We used
SDK 10.0.405 targeting `net8.0-windows`, one MSBuild node and a warm C#
compiler server. Restore was outside the timer. Both Native versions reused
499 views after the edit. The 0.8.0 candidate finished the edit faster than
0.7.0 in only three of the 12 rounds, so the small difference in medians
doesn't establish a consistent speedup.

We also compared detached WPF DataGrids on .NET 8.0.34 with 10,000 source
rows. The table shows medians from seven alternating pairs after three
warm-up pairs. Both grids realized up to 24 rows at the final scroll position.

| DataGrid workload | Stock WPF | Native 0.8.0 candidate |
| --- | ---: | ---: |
| Scroll to 100 positions and check the bound cells | 264.06 ms | 261.01 ms |
| Increment 10,000 values and let the grid settle | 0.70 ms | 0.69 ms |

Scrolling includes layout, virtualization and binding work. The update
test checks the last visible cell after the model changes.
[Reproduce the benchmarks](docs/NativeDevelopment.md#benchmark-wpf-builds).

Based on [LeXtudio WXSG](https://github.com/lextudio/wxsg) and the
[shared XAML compiler](https://github.com/rosapanter98/XamlToCSharpGenerator/tree/typed-xaml-support).
[MIT license](LICENSE).
