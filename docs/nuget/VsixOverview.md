# Typed XAML for WPF Quick Actions

Visual Studio editor support for [TypedXaml.Wpf](https://rosapanter98.github.io/typed-xaml-wpf/) — compile-time checked bindings, inline expressions, and compact XAML for WPF.

![Typed XAML for WPF in Visual Studio](https://rosapanter98.github.io/typed-xaml-wpf/vsix-showcase.jpg)

## What's new in 3.6.0

Use IntelliSense to find localization keys from `tx:LocSource`, or use a
Quick Action to correct a misspelled key reported by `TX0243`. On a
`ResourceDictionary` with `tx:ThemeGroup`, press `Ctrl+.` to see whether
Visual Studio can copy a missing resource (`TX0242`) from a peer dictionary.
The loaded target frameworks must agree on the edit.
Quick Info and Go to Definition follow the individual
members of a dotted column path and the properties in `MultiDataTrigger`
conditions. The editor checks the project's compiler version before offering
3.6 features.

## What's new in 3.5.0

IntelliSense uses the bound row type to suggest column options. For a writable
decimal amount, you can combine `Editable` and `Format` and choose `Sum` from
the `Summary` suggestions.

~~~xml
<Column Bind="Amount" Editable="True" Format="N2" Summary="Sum" />
~~~

The grid displays and copies the formatted amount. The editor opens with the
underlying value. IntelliSense also suggests sort directions, lookup paths and
writable, non-nullable `bool` properties for `tx:Form.IsDirty`. Quick Info
identifies direct bindings and explains when WPF handles a binding.

## Features

- **Go to Definition & Rename** between typed XAML bindings (`{tx:Bind ...}`, `{= ...}`) and C# ViewModel members
- **IntelliSense & QuickInfo** for typed `DataType` scopes, inline state setters (`Hover.*`, `Focus.*`, `Pressed.*`, `Disabled.*`, `Checked.*`, `Selected.*`), `<tx:Case Is="...">` enum values, attached properties (`MenuItem.Shortcut`, `WrapPanel.Spacing`, responsive forms), and generated control parts
- **Syntax coloring** with depth-aware nested `{ }` braces and customizable `Typed XAML binding options` (`Debounce`, `Mode`, `When`, etc.)
- **Live diagnostics & Quick Actions** to fix typos, add `tx:Scope.DataType`, insert missing template parts or `tx:ThemeGroup` resources (`TX0242`), and convert stock `{Binding}` to `{tx:Bind}`
- **Use the NuGet package** with `dotnet add package TypedXaml.Wpf`

## Links

- [Documentation](https://rosapanter98.github.io/typed-xaml-wpf/)
- [GitHub Repository](https://github.com/rosapanter98/typed-xaml-wpf)
- [NuGet Package](https://www.nuget.org/packages/TypedXaml.Wpf)
