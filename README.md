<div align="center">

<img src="docs/site/favicon.png" width="72" height="72" alt="TypedXaml.Wpf">

# Typed XAML for WPF

Check binding paths at build time. Keep your WPF controls, styles and ordinary `{Binding}` expressions.

[![NuGet](https://img.shields.io/nuget/v/TypedXaml.Wpf?label=TypedXaml.Wpf)](https://www.nuget.org/packages/TypedXaml.Wpf)
[![Controls](https://img.shields.io/nuget/v/TypedXaml.Wpf.Controls?label=Controls)](https://www.nuget.org/packages/TypedXaml.Wpf.Controls)
[![Visual Studio Marketplace](https://img.shields.io/visual-studio-marketplace/v/rosapanter98.TypedXamlWpf?label=VS%20Marketplace)](https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf)
[![Docs](https://img.shields.io/badge/docs-github.io-0ea5e9)](https://rosapanter98.github.io/typed-xaml-wpf/)
[![License: MIT](https://img.shields.io/badge/license-MIT-green)](LICENSE)

</div>

## Try one binding

In a C# WPF project on Windows, run the following command.

~~~powershell
dotnet add package TypedXaml.Wpf
~~~

Suppose your window's `DataContext` is a `NameEditor` that implements
`INotifyPropertyChanged`. In the window, replace the default grid with
this editor. Substitute your model's namespace for `NameDemo`.

~~~xml
<StackPanel xmlns:tx="urn:typed-xaml" xmlns:local="clr-namespace:NameDemo"
            tx:Scope.DataType="local:NameEditor" Spacing="8">
    <TextBox Text="{Bind Name, UpdateSourceTrigger=PropertyChanged}" />
    <TextBlock Text="{Binding Name}" />
</StackPanel>
~~~

Both controls read the same model. Type in the box and the preview follows
when `Name` raises `PropertyChanged`. Change the first binding to
`{Bind Naem}` and the build reports [TX0215](docs/Diagnostics.md#tx0215)
in the XAML. The core package generates C# and WPF markup in your
application and adds no runtime DLLs.

- [Build the complete example](docs/Quickstart.md) with one package, or [use the MVVM Toolkit](docs/Quickstart.md#use-the-mvvm-toolkit).
- With 3.11, [infer the root type](docs/DataType.md) with `tx:Scope.DataType="Auto"` on the window when every constructor directly assigns the same notifying model type.
- [Preview a migration](docs/Migration.md) before installing the package in an existing project.
- [Upgrade to 3.11](docs/Upgrade3.md) or [read the release notes](CHANGELOG.md#3110).

## Find an example

| I want to… | Start here |
| --- | --- |
| Write less XAML | [Compact layout](docs/SimplerXaml.md) · [Inline expressions](docs/InlineConverters.md) · [Conditional content](docs/ControlFlow.md) |
| Build a form | [Responsive layout](docs/ResponsiveForms.md) · [Validate and save a draft](docs/Forms.md) · [Typed suggestions](docs/InputControls.md#typed-suggestions) |
| Display or edit records | [Annotated checkout window](docs/CheckoutView.md) · [Grid columns](docs/GridEditing.md) · [Large data sets](docs/LargeData.md) |
| Investigate a problem | [Diagnostics](docs/Diagnostics.md) · [Binding profiler](docs/BindingProfiler.md) · [Expression Hot Reload](docs/ExpressionHotReload.md) |
| Evaluate the package | [WPF compatibility](docs/WpfCompatibility.md) · [Binding libraries and benchmarks](docs/BindingComparison.md) · [Build from source](docs/NativeDevelopment.md) |

[Browse all syntax](docs/README.md) · [Search the documentation](https://rosapanter98.github.io/typed-xaml-wpf/)

## Edit and filter a grid

In a typed view, the compiler checks column paths against the row type
and lookup paths against the supplier type.

```xml
<DataGrid ItemsSource="{Bind Loans}" Search="{Bind Search}" CanUserAddRows="False"
          RememberLayout="Checkout.Loans" ShowValidation="True" Virtualize="True">
    <Column Bind="Equipment" Searchable="True" Sort="Ascending" />
    <Column Bind="Status" Editable="True" Filter="{Bind StatusFilter}" />
    <Column Bind="Due" Editable="True" Format="yyyy-MM-dd" />
    <Column Bind="Quantity" Editable="True" Format="N0" Summary="Sum" />
    <Column Bind="SupplierId" Lookup="{Bind Suppliers}"
            DisplayMemberPath="Name" SelectedValuePath="Id" />
</DataGrid>
```

An enum `Status` gets a dropdown. A nullable `StatusFilter` shows all statuses when it is null. With US English formatting, a quantity of `1200` displays and copies as `1,200`. The editor opens with `1200`. See the [DataGrid guide](docs/GridEditing.md) for nested edits, saved layouts and clipboard overrides.

## Optional packages and tools

| Install | Use it for |
| --- | --- |
| `dotnet add package TypedXaml.Wpf.Controls` | [Themed controls](docs/Controls.md), form editors and dialogs. Adds one runtime assembly. |
| `dotnet tool install -g TypedXaml.Wpf.Tool` | [Audit, migrate and inspect XAML](docs/Migration.md). You can audit a stock WPF project before installing the compiler. |
| [Visual Studio extension](https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf) | Completion, rename, navigation and Quick Actions in Visual Studio 2022 and 2026. |

[MIT license](LICENSE) · Based on [LeXtudio WXSG](https://github.com/lextudio/wxsg) and the [shared XAML compiler](https://github.com/rosapanter98/XamlToCSharpGenerator/tree/typed-xaml-support).
