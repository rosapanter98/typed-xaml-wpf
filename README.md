# Typed XAML for WPF

[![NuGet version](https://img.shields.io/nuget/v/TypedXaml.Wpf)](https://www.nuget.org/packages/TypedXaml.Wpf)
[![Visual Studio Marketplace](https://img.shields.io/visual-studio-marketplace/v/rosapanter98.TypedXamlWpf?label=VS%20Marketplace)](https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf)

**TypedXaml.Wpf** checks bindings at build time and lets you write less XAML.
Keep your WPF controls, styles and ordinary bindings. The package adds no runtime DLLs.

## Try it in a C# WPF app

```powershell
dotnet add package TypedXaml.Wpf
```

```xml
<StackPanel tx:Spacing="8">
    <TextBox Text="{tx:Bind Query, Debounce=250}" />
    <TextBlock Text='{= Count > 0 ? "Active loans" : "No matches"}' />
    <Button Content="Clear" Command="{tx:Call Clear(), When='HasFilter'}" />
</StackPanel>
```

Declare `xmlns:tx="urn:typed-xaml"` and the model type on the view.
The [quickstart](docs/Quickstart.md) includes a complete window and view model.

[Annotated window](docs/CheckoutView.md) · [Syntax by task](docs/README.md) · [Visual Studio and CLI](docs/Migration.md#install-the-cli-and-visual-studio-extension)

## Optional WPF controls

Install [TypedXaml.Wpf.Controls](docs/Controls.md) to get editors, dialogs and navigation with replaceable WPF templates. The controls add one assembly and include the core build tools.

```powershell
dotnet add package TypedXaml.Wpf.Controls
```

With `xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"`, a [field](docs/InputControls.md) can infer the editor and label from your model.

```xml
<ui:Field Bind="Draft.Quantity" Min="1" Max="99" Unit="pcs"/>
```

## Compact XAML in 2.x

Compact syntax is on by default starting with 2.0. Here’s the grid from
[Equipment Checkout](samples/EquipmentCheckout/Verification/CompactSelectionProbe.xaml).
The compiler checks the column names against the row type. Only the checkbox is editable.

```xml
<DataGrid x:Name="Details" Row="1" CanUserAddRows="False"
          ItemsSource="{Bind Rows}" SelectedItems="{Bind Selection}">
    <Column Bind="Equipment" />
    <Column Bind="Returned" IsReadOnly="False" />
</DataGrid>
```

For [responsive forms in 2.3](docs/SimpleXaml.md#build-a-responsive-form), set `MinColumnWidth` on a Grid and `Label` on each input.

Existing `tx:` markup still works. [Check for name conflicts or keep 1.x defaults](docs/Upgrade2.md#upgrade-an-existing-project)
before upgrading. See [generated WPF properties and view templates](docs/Components.md)
and [experimental conditional views](docs/ControlFlow.md).

[More comparisons](https://rosapanter98.github.io/typed-xaml-wpf/) · [Checkout demo](samples/EquipmentCheckout) · [Changelog](CHANGELOG.md) · [MIT license](LICENSE)

Based on [LeXtudio WXSG](https://github.com/lextudio/wxsg) and the
[shared XAML compiler](https://github.com/rosapanter98/XamlToCSharpGenerator/tree/typed-xaml-support).
