# Typed XAML and standard WPF

Native prepares selected XAML before the standard WPF markup build.
Typed XAML has used Native exclusively since 1.0. Before upgrading, review
[compact syntax in 2.0](Upgrade2.md) and [Controls defaults in 3.0](Upgrade3.md#4-control-defaults).
In 3.0 WPF still handles bindings unless you opt into direct bindings.

## What stays compatible within a major version

Projects using the supported C# WPF build hosts can rely on the following
across patch and minor releases. A breaking change to this contract requires
a new major version and migration notes.

| Surface | Commitment |
| --- | --- |
| Package and XAML | `TypedXaml.Wpf`, the `urn:typed-xaml` namespace, and the documented [syntax and binding defaults](SimpleXaml.md). Your XML prefix is your choice. |
| Shorthand | Both columns in the [syntax table](SimpleXaml.md#wpf-before-and-after) compile. Prefer the attached properties and named extensions for Visual Studio. Stock WPF editor support varies by spelling. |
| C# | The class requested by [`tx:ResourceKeys.Class`](SimpleXaml.md#use-resource-keys-from-c) and the public string constants for the same dictionary keys. |
| Diagnostics | The meaning of existing [TX diagnostic IDs](Diagnostics.md). Wording, fixes and source spans can improve. |
| CLI | The documented [commands and options](Migration.md), exit codes and preview-before-apply behavior. Human-readable reports can change. |

## Project settings

Install the package directly in each C# WPF project that uses it. Native is
the only compiler. No backend or language setting is needed.

| Supported MSBuild input | Purpose |
| --- | --- |
| `TypedXamlEnabled` | Set to `false` to opt out of Typed XAML. |
| `TypedXamlDefaultCompile` | Choose `auto` (default), `true` or `false` for page selection. |
| `TypedXamlCompile` | Override selection on a `Page` or `ApplicationDefinition` item. |
| `TypedXamlGlobalXmlnsPrefixes` | Supply shared XAML prefixes. |
| `TypedXamlCompact` | [Use compact views](NativeDevelopment.md#compact-project-preset) with short root model names, shared namespaces and shorthand. Enabled by default in [2.0](Upgrade2.md), off in 1.x. |
| `TypedXamlImplicitExtensions` | New in 1.2. [Omit the prefix on Bind, Call and Visible](SimpleXaml.md#omit-the-prefix-on-bind-call-and-visible). Defaults to the compact preset. |
| `TypedXamlImplicitProperties` | Since 1.1. [Enable prefix-free control properties, styles and templates](NativeDevelopment.md#control-properties-without-the-tx-prefix). Defaults to the compact preset. |
| `TypedXamlValidateBindings`, `TypedXamlValidateResourceKeys` | Enable extra checks for ordinary bindings or resource keys. |
| `TypedXamlDirectBindings` | Enable [direct display bindings](Upgrade3.md#1-opt-in-direct-bindings) for eligible targets. Off by default. |
| `TypedXamlDirectTwoWayBindings` | Also enable experimental direct edits. Requires `TypedXamlDirectBindings`. Off by default. |
| `TypedXamlDirectBindingsReport` | Request [TX0241](Diagnostics.md#tx0241) coverage and fallback reasons with direct bindings enabled. |
| `TypedXamlEmitGeneratedFiles`, `TypedXamlMapDiagnostics` | Inspect generated output or control source mapping. |
| `TypedXamlCompilerTimeoutSeconds`, `TypedXamlMappingTimeoutSeconds` | Set positive timeouts for preparation and generated C# mapping. |
| `TypedXamlSkipGenerators` | Skip selected peer generators during XAML preparation. The regular C# build still runs them. |
| `TypedXamlBuildProfile` | [Show page reuse, worker decisions and preparation times](NativeDevelopment.md#see-why-a-build-regenerated-pages) in the build log. Off by default. |
| `TypedXamlBindingProfiler` | [Measure binding updates](BindingProfiler.md) in an opted-in Debug build. Off by default. |
| `TypedXamlReadyToRun` | Allow the precompiled tool where available. Set to `false` to use the portable compiler. |

See [upgrading project settings](Migration.md#upgrading-project-settings) for
older names. [Compiler process reuse](NativeDevelopment.md#optional-compiler-process-reuse)
is automatic for eligible local Windows edits without peer generators,
supported CommunityToolkit.Mvvm 8.4.2 configurations and, since 3.9,
supported generators in SDK 10 or 11 builds. Forcing reuse with
unrecognized generators remains experimental.

### Implementation details

Avoid referencing generated helper types, even when WPF needs them to be
public for BAML. The editor schema, analyzer and task assemblies, internal
targets, intermediate files and cache formats can change. The core package adds
no runtime DLL. The optional Controls package adds one assembly. The optional VSIX can evolve independently of
the XAML compiler, including completion ordering, colors and preview behavior.

### Build hosts

The [compatibility matrix](NativeDevelopment.md#tested-compatibility) records
tested SDKs, target frameworks and IDE versions. It distinguishes build
support from editor coverage. The 1.x compatibility promise covers the
documented minimum build requirements. Specific IDE builds listed as test
results can change.

## WPF feature coverage

| WPF feature | How Typed XAML uses it |
| --- | --- |
| `d:DataContext` and `Binding` | Keep `d:DataContext` for designer data. Add `tx:Scope.DataType` or `x:DataType` to declare the type for `tx:Bind`. Set the runtime `DataContext` as usual. A bad typed binding reports [TX0215](Diagnostics.md#tx0215). Optional `TypedXamlValidateBindings` checks ordinary `Binding` paths in supported C# scopes and reports warning [TX0210](Diagnostics.md#tx0210). Opt in with `tx:Scope.PreviewBindings="True"` to preview an existing design model through simple one-way bindings. [Designer setup](NativeDevelopment.md#editor-and-hot-reload-coverage) |
| `DataTemplate.DataType` | WPF still uses the type to select a template. Native can also use a supported literal `DataType` as the binding scope. It can infer inline template and DataGrid row types from supported `ItemsSource` paths. Use `tx:Scope.DataType` or `tx:DataGrid.RowType` to declare a scope explicitly. |
| `Style.TargetType` and `Setter.Property` | A supported typed expression in a direct setter is checked against the property on the declared target type. WPF still applies styles, triggers, and templates. |
| `StaticResource`, `DynamicResource`, `ComponentResourceKey`, and `x:Static` | Keep WPF's key forms where you need them. Native `tx:Resource` checks a literal string key and value type when the dictionary can be inspected. A Native dictionary with `tx:ResourceKeys.Class` generates C# constants for its direct string keys. Use them from C# or ordinary WPF `x:Static`. [Resource key examples](SimpleXaml.md#use-resource-keys-from-c) |
| `{x:Type}` | It continues to produce a CLR `Type`. Native can report WPF markup errors. |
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

In a Native view with `x:Class`, use `tx:TypeArguments` on a child control
starting in 3.10. Declare `xmlns:tx="urn:typed-xaml"`. For example, given
a `Picker<T> : ComboBox` with an `IEnumerable<T> Options` property and a
`T Selected` property, the same view can host two different pickers.

```xml
<StackPanel>
    <local:Picker x:Name="Vendor" tx:TypeArguments="local:Supplier"
                  Options="{Bind Suppliers}" Selected="{Bind Supplier}" />
    <local:Picker x:Name="Client" tx:TypeArguments="Auto"
                  ItemsSource="{Bind Customers}" Selected="{Bind Customer}">
        <local:Picker.ItemTemplate>
            <DataTemplate>
                <TextBlock Text="{Bind Name}" />
            </DataTemplate>
        </local:Picker.ItemTemplate>
    </local:Picker>
</StackPanel>
```

If `Customers` is a `List<Customer>`, `Client` is assignable to
`Picker<Customer>`. The compiler checks `Name` on `Customer`. Binding
`Client.Selected` to a `Supplier` instead can produce
[TX0248](Diagnostics.md#tx0248). See the [picker view](../tests/NativeQuickstartSmoke/Toolkit/PickerView.xaml)
and [control implementation](../tests/NativeQuickstartSmoke/Toolkit/PickerView.xaml.cs).

- Use `Auto` for a single type parameter and one typed collection path in
  a known scope. It can come from `ItemsSource` on an `ItemsControl` or a
  collection property such as `Options` whose element type is `T`.
  The selected value and template contents never decide the type.
- Use explicit type names for an untyped source, a converter, or multiple
  parameters, for example `tx:TypeArguments="local:Customer, local:Order"`.
  The names must resolve to public, closed types that meet the constraints.
- If a peer source generator creates the collection property, a build can
  resolve `Auto` while the C# editor still lacks the named field. Specify
  the type explicitly to make it available before that generator runs.
- The control must be a public, top-level, non-abstract `FrameworkElement`
  class that allows inheritance and has a public or protected parameterless
  constructor. The compiler generates a concrete subclass for WPF. Pages
  in the same assembly share that subclass for the same closed type.
- Use the closed base type in your own C# and an explicit style with a
  compatible `TargetType`. An implicit style keyed to the base type alone
  will not match a generated subclass by exact type.

Keep using WPF's `x:TypeArguments` on generic roots with `x:Class`.
On children the WPF markup compiler reports `MC6022` for that directive.
For an explicit type name you control, or to support older versions,
declare a concrete subclass in C# and use it in the view.

```csharp
public sealed class PayloadPanel : GenericPanel<Payload> { }
```

```xml
<local:PayloadPanel x:Name="Probe" />
```

[WPF generics rules](https://learn.microsoft.com/en-us/dotnet/desktop/xaml-services/generics)

[Typed binding and resource examples](SimpleXaml.md) ·
[SDK and toolset checks](NativeDevelopment.md)
