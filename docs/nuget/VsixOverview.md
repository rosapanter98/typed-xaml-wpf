# Typed XAML for WPF Quick Actions

Visual Studio editor support for [TypedXaml.Wpf](https://rosapanter98.github.io/typed-xaml-wpf/) — compile-time checked bindings, inline expressions, and compact XAML for WPF.

![Typed XAML for WPF in Visual Studio](https://rosapanter98.github.io/typed-xaml-wpf/vsix-showcase.jpg)

## What's new in 3.10.0

With a 3.10 compiler, select the computed property in a typed binding
that reports [TX0247](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Diagnostics.md#tx0247).
Preview the missing `NotifyPropertyChangedFor` attribute in the Toolkit
view model. The action requires an unambiguous, editable declaration.
Complete and navigate generic control types in `tx:TypeArguments`.
With the matching Controls package, IntelliSense follows `PagedRows`
through compact columns such as `Bind="Name"` and `LatestSnapshot` through `Current`.
In Visual Studio 2026, enable the Debug binding profiler and press **Ctrl+.**
on a named page control to copy its Watch expression. Paste it while paused
on the UI thread in the view. For Toolkit commands, follow links to the
handler and its `CanExecute` guard when both can be resolved.
Open a [control capture](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/BindingProfiler.md#explain-a-control)
in Visual Studio 2026 to inspect a cause with Quick Info and jump to a
binding in matching XAML with F12.

## What's new in 3.9.0

With a compatible compiler, IntelliSense offers grid search modes, filter
limits and text header delay. With Controls, it can help you choose a
validation or save method for the declared draft type.
In Visual Studio 2026, open a [binding capture](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/BindingProfiler.md)
from 3.9 and press F12 on a binding to select its XAML source. If the
current editor text differs from the capture, rebuild and capture again.

## What's new in 3.8.0

With the 3.8 compiler, **Type this view…** can show the constructor
assignment that establishes the model. If the evidence is inconclusive,
select a type to preview the conversions. Review the proposed scope and
confirm the runtime type before applying a single undoable edit.

Use `Exhaustive="True"` on an enum `tx:Switch` to warn about missing values
and preview new cases. IntelliSense also understands filter headers and
reactive Boolean conditions on `tx:If` and `tx:Load`.

## What's new in 3.7.0

With the 3.7 compiler, put the caret on the root `x:Class`, press `Ctrl+.`
and choose **Type this view…**. Review the proposed data type, each edit and
the reasons for leaving bindings in WPF. Confirm the runtime type to apply
the changes to the open buffer. One Undo restores the previous text.

IntelliSense understands nested grid filters, lookup label search, numeric
expression summaries and the typed paths in formatted `{Loc}` messages.
Linked projects must agree on the capabilities used by an edit.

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
