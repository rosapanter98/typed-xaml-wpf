# Typed XAML and standard WPF

Typed XAML prepares selected pages before the WPF markup compiler runs.
You can mix `{Binding}` and `{tx:Bind}` on the same page. The default
binding engine is WPF. The core package compiles its helpers into your app.
The optional `TypedXaml.Wpf.Controls` package adds a runtime assembly.

| If you need to… | Use |
| --- | --- |
| Check one model property at build time | [Add a typed scope to an existing view](Quickstart.md#use-typed-xaml-in-an-existing-app) and change one binding. |
| Assess an app before installing a package | [Analyze ordinary WPF bindings](Migration.md). |
| Keep a legacy view completely on WPF | Set `TypedXamlCompile="false"` on its `Page` item and use standard WPF markup there. |
| Inspect a property with `GetBindingExpression` or call `UpdateSource` manually | Keep an ordinary WPF binding on that property, especially if [direct bindings](Upgrade3.md#1-opt-in-direct-bindings) are enabled. |
| Check a package upgrade | Review [compact syntax defaults](Upgrade2.md) and the [3.x upgrade checklist](Upgrade3.md). |

<a id="what-stays-compatible-in-1x"></a>

## What stays compatible within a major version

A breaking change to these documented contracts requires a new major
release and migration notes.

| Surface | Contract |
| --- | --- |
| Package and XAML | `TypedXaml.Wpf`, `urn:typed-xaml`, [syntax and binding defaults](SimpleXaml.md). Choose any XML prefix. |
| Shorthand | Both [explicit and compact forms](SimpleXaml.md#wpf-before-and-after) compile with the appropriate settings. Editor support can vary by spelling. |
| C# | The class requested by [`tx:ResourceKeys.Class`](SimpleXaml.md#use-resource-keys-from-c) and the public string constants for the same dictionary keys. |
| Diagnostics | The meaning of existing [TX IDs](Diagnostics.md). Wording, fixes and source locations can improve. |
| CLI | Documented [commands, options, exit codes and previews](Migration.md). Parse `--json` output when available. Human-readable reports can change. |

### Build hosts

Use an SDK-style C# WPF project on Windows with `<UseWPF>true</UseWPF>`.
The minimum analyzer baseline is the .NET 8 SDK. Check the
[tested hosts and target frameworks](NativeDevelopment.md#tested-compatibility)
for .NET Framework, desktop MSBuild and SDK coverage. The build and the
[optional Visual Studio extension](EditorCompatibility.md) have separate
requirements. A tested IDE build is a snapshot of editor coverage.

## Project settings

Reference the compiler package directly in each WPF project that needs it.
Native is the only backend. Omit backend and language settings. See
[older setting names](Migration.md#upgrading-project-settings) when upgrading.

To try exactly one page in an existing project, put the following in its
`.csproj`. Use `Update` for a page already included by the SDK.

~~~xml
<PropertyGroup>
  <TypedXamlDefaultCompile>false</TypedXamlDefaultCompile>
</PropertyGroup>
<ItemGroup>
  <Page Update="Views\Orders.xaml" TypedXamlCompile="true" />
</ItemGroup>
~~~

Other pages must still compile as ordinary WPF. Remove this project-wide
restriction when you want automatic page selection again.

| Input | Behavior |
| --- | --- |
| `TypedXamlEnabled` | Set to `false` to disable preparation across the project. Remove Typed XAML syntax first or [eject](Migration.md#eject-a-native-project). |
| `TypedXamlDefaultCompile`, `TypedXamlCompile` | Default selection is `auto`. Use `true` or `false` project-wide, or override a `Page` or `ApplicationDefinition` item. |
| `TypedXamlGlobalXmlnsPrefixes` | Supply shared namespace prefixes. |
| `TypedXamlCompact` | [Compact views](NativeDevelopment.md#compact-project-preset) are enabled by default since 2.0. |
| `TypedXamlImplicitProperties`, `TypedXamlImplicitExtensions` | Follow the compact preset unless explicitly set. Control short property and extension names separately. |
| `TypedXamlValidateBindings`, `TypedXamlValidateResourceKeys`, `TypedXamlCheckTranslations` | Optional checks for ordinary bindings, resource keys and satellite translations. All default to `false`. |
| `TypedXamlDirectBindings`, `TypedXamlDirectBindingsReport` | Opt into direct display updates. Add the report for [TX0241](Diagnostics.md#tx0241) decisions. |
| `TypedXamlDirectTwoWayBindings`, `TypedXamlDirectRenderCells` | Separate opt-ins for eligible direct edits and [read-only cells](GridEditing.md#direct-display-cells). Both require direct bindings. |
| `TypedXamlActiveBranches` | With direct bindings, [skip inactive inputs](Upgrade3.md#skip-updates-from-inactive-branches) for the project or individual pages. Off by default. |
| `TypedXamlBatchWorkerText`, `TypedXamlSharedDispatcherQueue` | Optional [worker notification coalescing](Upgrade3.md#coalesce-worker-updates-across-views-in-35-experimental) with direct bindings. Review ordering before enabling either option. |
| `TypedXamlBindingProfiler`, `TypedXamlBuildProfile` | Measure [runtime binding activity](BindingProfiler.md) in Debug or [build work](NativeDevelopment.md#see-why-a-build-regenerated-pages) in the MSBuild log. |
| `TypedXamlEmitGeneratedFiles`, `TypedXamlMapDiagnostics` | Inspect generated output or control source mapping. |
| `TypedXamlCompilerTimeoutSeconds`, `TypedXamlMappingTimeoutSeconds` | Positive timeouts for preparation and C# mapping. Defaults are 300 and 30 seconds. |
| `TypedXamlSkipGenerators` | [Skip selected generators during preparation](NativeDevelopment.md#skip-peer-generators-in-native-preparation). The regular C# build still runs them. |
| `TypedXamlReadyToRun` | Set to `false` to use the portable compiler even when the precompiled tool is available. |
| `TypedXamlReuseCompilerProcess` | Eligible local builds can [reuse the compiler](NativeDevelopment.md#optional-compiler-process-reuse). Set to `false` to request a fresh process. Forcing reuse with unrecognized generators is experimental. |
| `TypedXamlReuseMarkup` | Set to `false` to disable [compiled page reuse in eligible library builds](NativeDevelopment.md#reuse-compiled-markup-in-a-retained-msbuild-host). |
| `TypedXamlMarkupReferenceAssembly` | Set to `false` if custom tooling inspects method bodies in WPF's temporary assembly. The final build always compiles the implementations. |

### Implementation details

Avoid depending on generated helper types, even when WPF needs them to be
public for BAML. Internal targets, task assemblies, editor schema, intermediate
files and caches can change. The symbol `__TYPEDXAML_WPF_MARKUP_PASS2`
belongs to WPF's temporary compilation. Remove it from project defines
and compiler response files.

## WPF feature coverage

| Feature | What to keep in mind |
| --- | --- |
| Designer and runtime data | Keep `d:DataContext` for design data. Declare [`tx:Scope.DataType` or `x:DataType`](DataType.md) for typed checks. Supply the runtime `DataContext` as usual. `tx:Scope.PreviewBindings="True"` can [preview simple one-way reads](NativeDevelopment.md#editor-and-hot-reload-coverage). |
| Binding errors | A bad typed path can produce [TX0215](Diagnostics.md#tx0215). Enabling `TypedXamlValidateBindings` adds [TX0210](Diagnostics.md#tx0210) warnings for ordinary paths in supported scopes. |
| Data templates | WPF uses `DataTemplate.DataType` for template selection. A supported literal type can also supply the binding scope. Inline templates and grid rows can [infer a type from `ItemsSource`](SimpleXaml.md#infer-a-row-type-from-itemssource). |
| Styles and setters | WPF applies styles, triggers and templates. A supported typed expression on a direct setter is checked against the property on `Style.TargetType`. |
| Resources | Keep `StaticResource`, `DynamicResource`, `ComponentResourceKey`, `x:Static` and `x:Type`. `tx:Resource` checks inspectable string keys and value types. Use [generated key constants](SimpleXaml.md#use-resource-keys-from-c) from C# or `x:Static`. |
| StackPanel spacing | Shorthand expands to [local WPF margins](SimpleXaml.md#add-spacing-between-stackpanel-children). Check child styles and runtime margin changes. |

## WPF views and resources

- **ListView with a GridView.** An inline stock `GridView` can infer the
  row type for `DisplayMemberBinding` and an inline `CellTemplate` from a
  proven `ListView.ItemsSource` path. Display bindings support `OneWay`
  and `OneTime`. WPF gives `DisplayMemberBinding` precedence when both are
  present. [Checkout GridView](../samples/EquipmentCheckout/Verification/CompiledCheckoutGridView.xaml)
- **A brush per consumer.** Declare a keyed `Freezable` with
  `x:Shared="False"` in a compiled dictionary. Set `x:DataType` to the
  consumer's model and bind a writable dependency property, for example
  `Color="{tx:Bind Draft.StatusColor}"`. Apply it with `StaticResource`.
  [Checkout brush](../samples/EquipmentCheckout/Verification/CompiledDraftStatusResources.xaml)
- **A shared collection view.** Give a keyed `CollectionViewSource` the
  resource owner's model type using `x:DataType`. Its `Source` and live
  sorting, grouping and filtering request properties support `OneWay` and
  `OneTime`. WPF applies sort and group descriptions.
  [Checkout collection view](../samples/EquipmentCheckout/Verification/CompiledDraftCollectionView.xaml)

Select a standalone dictionary explicitly with `TypedXamlCompile="true"`
on its `Page`. Generated bindings retain literal `BindingGroupName` and
`ConverterCulture` values.

## Editable DataGrid columns

Stock WPF columns can keep their `MultiBinding` and `PriorityBinding`
collections. Typed children work on text, checkbox and hyperlink primary
bindings and on a combo column's `SelectedItemBinding`,
`SelectedValueBinding` and `TextBinding`. Declare `x:DataType` on the
column or `tx:DataGrid.RowType` on the grid, or use
[`ItemsSource` inference](SimpleXaml.md#infer-a-row-type-from-itemssource).

- Set `SortMemberPath` for aggregate sorting. Inline `CellTemplate` and
  `CellEditingTemplate` use the known row type. A typed template in a
  standalone dictionary can also infer row types for stock columns.
- Children may have their own `Converter` and `ConverterParameter`.
  WPF resolves `StaticResource` and `x:Static`. Parameters also accept
  literals and `x:Null`.
- For editable `MultiBinding`, set `Mode`, the update trigger and `Delay`
  on the parent. A child can override its own mode.
- Set `ClipboardContentBinding` explicitly when paste must write to a
  particular row property. On WPF 11 the demo's default priority binding
  throws during paste with either stock or typed columns.
- A checkbox cell uses `bool?`. Clipboard and automation can accept other
  types. With a verifiable separate clipboard binding, the compiler checks
  `FallbackValue` and `TargetNullValue` against the cell type.

See the [supplier grid](../samples/EquipmentCheckout/Verification/CompiledSupplierGrid.xaml)
for stock columns or [Grid editing](GridEditing.md) for compact columns.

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
