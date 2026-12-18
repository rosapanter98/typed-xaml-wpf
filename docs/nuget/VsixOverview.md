# Typed XAML for WPF Quick Actions

Visual Studio editor support for [TypedXaml.Wpf](https://rosapanter98.github.io/typed-xaml-wpf/) — compile-time checked bindings, inline expressions, and compact XAML for WPF.

![Typed XAML for WPF in Visual Studio](https://rosapanter98.github.io/typed-xaml-wpf/vsix-showcase.jpg)

## Features

- **Go to Definition & Rename** between typed XAML bindings (`{tx:Bind ...}`, `{= ...}`) and C# ViewModel members
- **IntelliSense & QuickInfo** for typed `DataType` scopes, inline state setters (`Hover.*`, `Focus.*`, `Pressed.*`, `Disabled.*`, `Checked.*`, `Selected.*`), `<tx:Case Is="...">` enum values, attached properties (`MenuItem.Shortcut`, `WrapPanel.Spacing`, responsive forms), and generated control parts
- **Syntax coloring** with depth-aware nested `{ }` braces and customizable `Typed XAML binding options` (`Debounce`, `Mode`, `When`, etc.)
- **Live diagnostics & Quick Actions** to fix typos, add `tx:Scope.DataType`, insert missing template parts, and convert stock `{Binding}` to `{tx:Bind}`
- **Works alongside the NuGet package:** `dotnet add package TypedXaml.Wpf`

## Links

- [Documentation](https://rosapanter98.github.io/typed-xaml-wpf/)
- [GitHub Repository](https://github.com/rosapanter98/typed-xaml-wpf)
- [NuGet Package](https://www.nuget.org/packages/TypedXaml.Wpf)
