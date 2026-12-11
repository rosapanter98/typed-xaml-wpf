# Typed XAML and standard WPF

The Native backend prepares selected XAML before the standard WPF markup build.
Choose SourceGen explicitly when you need it to generate `InitializeComponent`
and the C# object graph. The table covers 0.2 and identifies features in the
current development build.

| WPF feature | How Typed XAML uses it |
| --- | --- |
| `d:DataContext` and `Binding` | Keep `d:DataContext` for designer data. Add `tx:Scope.DataType` or `x:DataType` to declare the type for `tx:Bind`. Set the runtime `DataContext` as usual. A bad typed binding reports [TX0215](Diagnostics.md#tx0215). Optional `TypedXamlValidateBindings` checks ordinary `Binding` paths in supported C# scopes and reports warning [TX0210](Diagnostics.md#tx0210). In the development build, opt in with `tx:Scope.PreviewBindings="True"` to preview an existing design model through simple one-way bindings. [Designer setup](NativeDevelopment.md#editor-and-hot-reload-coverage) |
| `DataTemplate.DataType` | WPF still uses the type to select a template. Native can also use a supported literal `DataType` as the binding scope. It can infer inline template and DataGrid row types from supported `ItemsSource` paths. Use `x:DataType` or `tx:RowType` to declare a scope explicitly. |
| `Style.TargetType` and `Setter.Property` | A supported typed expression in a direct setter is checked against the property on the declared target type. WPF still applies styles, triggers, and templates. |
| `StaticResource`, `DynamicResource`, `ComponentResourceKey`, and `x:Static` | Keep WPF's key forms where you need them. Native `tx:Resource` checks a literal string key and value type when the dictionary can be inspected. SourceGen validates supported `ComponentResourceKey` and `x:Static` forms. In the development build, a Native dictionary with `tx:ResourceKeys.Class` generates C# constants for its direct string keys. Use them from C# or ordinary WPF `x:Static`. [Resource key examples](SimpleXaml.md#use-resource-keys-from-c-unreleased) |
| `{x:Type}` | It continues to produce a CLR `Type`. Native can report WPF markup errors. SourceGen reports an invalid inline type reference as [TX0204](Diagnostics.md#tx0204). |
| StackPanel child margins | Native StackPanel spacing expands to ordinary local WPF margins. See the [spacing rules](SimpleXaml.md#add-spacing-between-stackpanel-children) for styles and runtime changes. |

## WPF views and resources

Use `tx:Bind` in selected Native views while keeping the surrounding WPF
resource, view, or binding collection.

- **ListView with a GridView.** An inline stock GridView can infer the row
  type for a stock column's DisplayMemberBinding and inline CellTemplate
  from a proven ItemsSource path on the ListView. Direct display bindings
  support OneWay and OneTime. WPF gives DisplayMemberBinding precedence
  over CellTemplate when both are present.
  [Checkout GridView](../samples/EquipmentCheckout/Verification/CompiledCheckoutGridView.xaml)
- **A brush per consumer.** In a compiled resource dictionary, declare a keyed
  `Freezable` with `x:Shared="False"` and set `x:DataType` to the consuming
  element's data-context type. Bind a writable dependency property with
  `OneWay` or `OneTime` using `tx:Bind`, such as `Color="{tx:Bind Draft.StatusColor}"`.
  Apply the brush with `StaticResource`.
  [Checkout status brush](../samples/EquipmentCheckout/Verification/CompiledDraftStatusResources.xaml)
- **A shared collection view.** Declare `x:DataType` on the keyed
  `CollectionViewSource` using the resource owner's data-context type.
  `Source` and the three live sorting, grouping, and filtering request
  properties support `OneWay` and `OneTime` reads. WPF applies the
  sort and group descriptions.
  [Checkout collection view](../samples/EquipmentCheckout/Verification/CompiledDraftCollectionView.xaml)

To select a standalone resource dictionary explicitly, set
`TypedXamlCompile="true"` on its `Page` item. The generated WPF binding retains
literal `BindingGroupName` and `ConverterCulture` values.

## Editable DataGrid columns

Native supports typed children in WPF binding collections on the primary
binding of text, checkbox, and hyperlink columns, and on a combo box column's
`SelectedItemBinding`, `SelectedValueBinding`, and `TextBinding`. Declare the
row type with `x:DataType` on the column or `tx:RowType` on the grid, or use
[supported ItemsSource inference](SimpleXaml.md#infer-a-row-type-from-itemssource).
Set `SortMemberPath` explicitly when an aggregate column needs to sort.

A stock checkbox column's cell uses nullable Boolean. WPF can reuse the
cell binding for clipboard and automation, which can accept other values
such as text. Native checks `FallbackValue` and `TargetNullValue` against
the cell type when the column declares a separate clipboard binding that
the compiler can verify.

A stock template column's inline `CellTemplate` and `CellEditingTemplate`
use the owning grid's row type when it can be established. Inside a typed
template in a standalone resource dictionary, a supported `ItemsSource` path
also types the direct primary bindings on stock columns.

- A `MultiBinding` or `PriorityBinding` child can set its own `Converter` and
  `ConverterParameter`. WPF resolves `StaticResource` and `x:Static` values.
  A parameter can also be a literal or `x:Null`.
- For an editable `MultiBinding`, set `Mode` and any `LostFocus`, `Explicit`,
  or `Delay` setting on the parent. A child can override its own mode.
- When clipboard paste should write to a specific row property, set
  `ClipboardContentBinding` explicitly. The checkout demo uses a separate
  typed clipboard binding on its supplier `PriorityBinding` column. In the
  WPF 11 demo, paste through the default priority binding throws in WPF
  for both stock and typed columns.

[Checkout supplier and inspection grid](../samples/EquipmentCheckout/Verification/CompiledSupplierGrid.xaml)

## Generic controls

In Native views, WPF accepts `x:TypeArguments` on a generic root with
`x:Class`. On a child element the WPF markup compiler reports `MC6022`.
For a child, declare a concrete subclass in C# and use it in the view. The
named field then has the concrete subclass type.

```csharp
public sealed class PayloadPanel : GenericPanel<Payload> { }
```

```xml
<local:PayloadPanel x:Name="Probe" />
```

[WPF generics rules](https://learn.microsoft.com/en-us/dotnet/desktop/xaml-services/generics)

SourceGen also accepts direct type arguments on a child. In a class-backed
view, the following element generates a `GenericPanel<Payload, Label>` field.
`FindName("Probe")` returns the same control. Declare each prefix on the
element or an ancestor. An unresolved argument produces `TX0101` at the
element in the XAML file and names the argument to correct.

```xml
<local:GenericPanel x:Name="Probe" x:TypeArguments="local:Payload, Label" />
```

[Typed binding and resource examples](SimpleXaml.md) ·
[SDK and toolset checks](NativeDevelopment.md) ·
[SourceGen setup](SourceGen.md)
