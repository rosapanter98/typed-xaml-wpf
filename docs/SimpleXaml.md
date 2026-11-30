# Native XAML examples

Use the [source preview guide](NativeDevelopment.md#try-the-native-preview) to
install the package and opt in a page. The [README](../README.md#use-a-typed-binding)
shows the view and view model. Everything below uses a selected Native page
with a declared `x:DataType` and `xmlns:tx="urn:wxsg"`.

## Common bindings

```xml
<TextBlock Text="{tx:Bind EditorTitle}" />
<TextBox Text="{tx:Bind SearchText, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
<Button Command="{tx:Bind SaveCommand}" Content="Save" />
<TextBlock Text="No items" Visibility="{tx:Visible IsEmpty}" />
```

Use `tx:Expression` for short view-only logic. A single-quoted XML attribute
lets the expression use normal C# string literals.

```xml
<TextBlock Text='{tx:Expression IsBusy ? "Loading…" : "Ready"}' />
```

Expressions can use simple patterns on values the compiler can observe.
For example, `ItemCount is > 0` is a relational pattern and `Child is { }`
checks whether a value exists. Property patterns that read members,
positional and list patterns, and patterns that introduce variables
report `WXSG0201`.

Keep ordinary `Binding` for dynamic paths and sources. To ask Typed XAML to check
ordinary bindings on selected typed pages, set
`<WpfXsgValidateBindings>true</WpfXsgValidateBindings>`.

## Templates and dictionaries

Declare `x:DataType` on the template for the item it displays.

```xml
<DataTemplate x:DataType="vm:CheckoutRow">
    <TextBlock Text="{tx:Bind ItemName}" />
</DataTemplate>
```

Opt a standalone resource dictionary in with its own `WpfXsgCompile` item.
A typed style also needs a static `TargetType`. For a larger working example
with styles, resources, and bindings, see
[`tests/NativePackageSmoke`](../tests/NativePackageSmoke).

## When a binding fails

- Check that the file is opted in with `WpfXsgCompile="true"`.
- Check that the declared `x:DataType` matches the view or template's actual
  `DataContext`.
- Rebuild after changing compiled binding paths in XAML Hot Reload. The live
  preview can use an ordinary binding until the next build.
