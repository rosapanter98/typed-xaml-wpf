# Typed XAML for WPF

[![NuGet version](https://img.shields.io/nuget/v/TypedXaml.Wpf)](https://www.nuget.org/packages/TypedXaml.Wpf)

**TypedXaml.Wpf** lets you write less XAML and catch WPF binding errors at build time.

```xml
<StackPanel tx:Spacing="8">
    <TextBox Text="{tx:Bind Query, Debounce=250}" />
    <TextBlock Text='{= Count > 0 ? "Active loans" : "No matches"}' />
    <Button Content="Clear" Command="{tx:Call Clear(), When='HasFilter'}" />
</StackPanel>
```

Use it one view at a time in a C# WPF app. Keep your existing controls,
styles and bindings. No extra runtime DLLs.

```powershell
dotnet add package TypedXaml.Wpf
```

[Quickstart](docs/Quickstart.md) · [One annotated view](docs/CheckoutView.md) · [Syntax index](docs/README.md)

## WPF shortcuts

| Stock WPF | Typed XAML |
| --- | --- |
| `Grid.Row="1" Grid.Column="2"` | `tx:Grid.Cell="1,2"` |
| Boolean visibility converter | `Visibility="{tx:Visible IsEmpty}"` |
| `UpdateSourceTrigger=PropertyChanged, Delay=250` | `Debounce=250` |

The opening example uses [shorthand](docs/SimpleXaml.md#wpf-before-and-after).
The quickstart shows the forms Visual Studio recognizes. You can
[use `{Bind}`, `{Call}` and `{Visible}`](docs/SimpleXaml.md#omit-the-prefix-on-bind-call-and-visible),
[drop `tx:` on control properties](docs/NativeDevelopment.md#control-properties-without-the-tx-prefix)
and [write compact styles and templates](docs/SimpleXaml.md#write-a-compact-style-or-control-template).

New in 1.8 — [shorten a view](docs/NativeDevelopment.md#compact-project-preset),
[define DataGrid columns by property path](docs/SimpleXaml.md#write-a-compact-datagrid)
and [rename properties across C# and XAML](docs/Migration.md#preview-xaml-references-before-renaming-a-viewmodel-property).

[More comparisons](https://rosapanter98.github.io/typed-xaml-wpf/) · [Checkout demo](samples/EquipmentCheckout) · [Changelog](CHANGELOG.md) · [MIT license](LICENSE)

Based on [LeXtudio WXSG](https://github.com/lextudio/wxsg) and the
[shared XAML compiler](https://github.com/rosapanter98/XamlToCSharpGenerator/tree/typed-xaml-support).
