# Build and test Typed XAML for WPF

## Tested compatibility

For new C# WPF applications, use .NET SDK 10 or 11 and Visual Studio 2026
or the .NET CLI. Start with the [NuGet quickstart](Quickstart.md).
Equipment Checkout requires the .NET 11 SDK.

Typed XAML 1.0 keeps the .NET 8 SDK analyzer baseline for
compatibility with projects using SDKs 8 and 9. On .NET Framework 4.8.1,
testing covered Native bindings and commands in an SDK-style WPF app
built with SDKs 10.0.405 and 11.0.101. The app ran without any extra DLLs.

Use the [SDK and MSBuild results](#development-build-compatibility-and-settings)
to see which consumer toolsets and target frameworks were exercised. The
[editor and Hot Reload results](#editor-and-hot-reload-coverage) cover XAML
completion, diagnostics, the Designer, and edits to a running view.

Projects pinned to 0.1.0 need the .NET 10.0.4xx or .NET 11 SDK to load its
analyzer, even when the app targets an older framework. The
[0.1.0 guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/v0.1.0/docs/NativeDevelopment.md)
records the original target matrix.

<a id="try-the-02-development-build"></a>

## Try a locally built package

Use a local package feed when testing a change to the compiler.

### Start with one typed view

Set `$feed` to the absolute folder that contains the local TypedXaml.Wpf package and
`$version` to its package version. In a directory using .NET SDK 10 or 11,
create a WPF app and install Typed XAML.

~~~powershell
dotnet new wpf -n NameDemo
Set-Location NameDemo
dotnet add package TypedXaml.Wpf --version $version --source $feed
~~~

Replace `MainWindow.xaml` with:

~~~xml
<Window x:Class="NameDemo.MainWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:local="clr-namespace:NameDemo"
        xmlns:tx="urn:typed-xaml"
        tx:Scope.DataType="local:NameEditor"
        Title="Name demo" Width="320" Height="160">
    <StackPanel Margin="16" tx:StackPanel.Spacing="8">
        <TextBox Text="{tx:Bind Name, UpdateSourceTrigger=PropertyChanged}" />
        <TextBlock Text="{tx:Expression Code='Name.Length is > 0 ? &quot;Ready&quot; : &quot;Enter a name&quot;'}" />
    </StackPanel>
</Window>
~~~

Replace `MainWindow.xaml.cs` with:

~~~csharp
using System.ComponentModel;
using System.Windows;

namespace NameDemo;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new NameEditor();
    }
}

public sealed class NameEditor : INotifyPropertyChanged
{
    private string name = "";

    public string Name
    {
        get => name;
        set
        {
            if (name == value) return;
            name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
~~~

Run `dotnet run --no-restore`. As you type, WPF writes back to `Name`
using the default `TextBox.Text` binding mode, and the expression updates
the label. Changing `tx:Bind Name` to `tx:Bind Naem` reports `TX0215` at
the misspelled member. The [checkout sample](../samples/EquipmentCheckout)
shows the same pattern with CommunityToolkit.Mvvm.

Native also accepts `{= ...}` at build time. The stock Visual Studio XAML editor
accepts the quoted `tx:Expression` spelling used above.

### Upgrade from 0.1

When upgrading a 0.1 project, rename its `WpfXsg*` settings to `TypedXaml*`,
including `WpfXsgCompile` on `Page` and `ApplicationDefinition` items. Use
`TYPED_XAML_ENABLED` for conditional code. The old project or item setting
names report [TX0302](Diagnostics.md#tx0302).
Use `TypedXamlEnabled` to control whether the package runs.
For project-wide namespace aliases, set `TypedXamlGlobalXmlnsPrefixes` to
entries such as `local=clr-namespace:MyApp`. Separate multiple entries with
semicolons. Native auto-discovery also checks for active use of a project alias
that maps to Typed XAML, such as a scope attribute or a direct binding markup
extension in an unprefixed or presentation-qualified property. Local XML
namespace declarations take precedence. Use `TypedXamlCompile="true"` to opt in
when the only use is inside a custom attached property or an
`mc:ProcessContent` wrapper. Add an XAML namespace declaration when the stock
XAML editor needs to resolve the alias on its own.

Change `xmlns` declarations and assembly `XmlnsPrefix` mappings from
`urn:wxsg` to `urn:typed-xaml`. You can keep the prefix already used in the view.
[TX0229](Diagnostics.md#tx0229) identifies old declarations in compiled views.
In 0.1, omitting `Mode` meant `OneWay`. In 0.2, supported Native targets use
WPF's binding defaults. Add `Mode=OneWay` where you want to retain the previous
direction, especially on editable controls.

~~~xml
<TextBox xmlns:tx="urn:typed-xaml" Text="{tx:Bind Name, Mode=OneWay}" />
~~~

Most diagnostic IDs keep their numeric suffixes under the `TX` prefix. See
the [diagnostic reference](Diagnostics.md).

The package-only smoke test reuses a verified archive and runs against one
pinned SDK at a time. It checks compiled and stock views, live updates,
a resource dictionary, removal of the last discovery signal, and explicit opt-out.

<a name="development-build-compatibility-and-settings"></a>

### Compatibility and build settings

Pre-release Native builds passed the following checks on Windows x64.

| App target | What ran |
| --- | --- |
| .NET 10 and 11 | The NuGet quickstart and the repository's MVVM Toolkit example built from fresh WPF templates. Both ran again after correcting a deliberate binding typo without a clean build. |
| .NET 10 | The [in-place upgrade test](../eng/Test-NativeUpgrade.ps1) ran the same 12 WPF checks with 1.5.0 from NuGet.org and a local 1.8.0 build, keeping `bin` and `obj`. |
| .NET 11 | The 1.5.0 Equipment Checkout app passed 214 workflow assertions before and after the package upgrade. All 96 XAML files and four captured images matched across versions. |
| .NET Framework 4.8.1 | Visual Studio 2026 desktop MSBuild resolved the packaged .NET Framework editor schema. The SDK-style WPF app ran a two-way binding and guarded async command without shipping the editor assembly. |

[The quickstart check](../eng/Test-NativeQuickstart.ps1) reads the example from
the verified package. Add `-Toolkit` to check the [MVVM Toolkit quickstart](Quickstart.md) instead.
Pass `-SdkVersion` to test a specific .NET 10 or 11 SDK.

To test an upgrade from 3.8.0 and a rollback without cleaning, first
[verify the local package](../eng/Test-Native.ps1). Use a fresh
output directory. The first restore needs access to NuGet.org.

~~~powershell
./eng/Test-NativeUpgrade.ps1 -VerificationRoot $verified -Baseline 3.8.0 -OutputRoot (Join-Path $run 'upgrade')
~~~

To compare two locally verified builds, point `-BaselineVerificationRoot`
at the earlier `Test-Native.ps1` output. The check verifies both archive
hashes and uses the local feeds for the upgrade and rollback.

~~~powershell
./eng/Test-NativeUpgrade.ps1 -VerificationRoot $verified -Baseline 3.5.0 -BaselineVerificationRoot $verified35 -OutputRoot (Join-Path $run 'upgrade-local')
~~~

Earlier tests with 0.8.0 development packages covered these scenarios.

| SDK | What ran |
| --- | --- |
| 8.0.100 | C# quickstart, two-way editing and typo diagnostics. The [Visual Basic migration check](SourceGen.md#visual-basic-projects) verified the error and the stock WPF opt-out. |
| 9.0.321 and 11.0.101 | Automatic page selection, editor schema isolation and switching back to ordinary WPF. |
| 10.0.405 | A seven-project Native consumer loaded all 500 views before and after a single XAML edit. |
| 11.0.101 | Equipment Checkout with SQLite and its extended binding checks, with no added runtime DLLs. |

A separate three-project Checkout test used a shared control library with
CommunityToolkit.Mvvm and a stock WPF theme. Breaking a resource reference
and renaming a generated observable property produced errors at the XAML
use sites. The corrected views loaded without cleaning the build outputs.

The [editor and Hot Reload matrix](#editor-and-hot-reload-coverage) lists
interactive tests separately with their original tool and package versions.

Native mapping of diagnostics from generated WPF C# to authored XAML runs with
.NET MSBuild. The desktop MSBuild host skips that optional mapping. The separate
Native compiler uses a .NET 8 or later runtime.

The package ships a single managed, architecture-neutral compiler payload.
The package gate checks every compiler DLL and records the compressed archive size.
Windows CI and the release workflow pass the same verified archive to a
Windows ARM64 package-only job. The job verifies the archive hash, uses an
ARM64 .NET 10 host for Native preparation, and runs a detached ARM64
WPF app with zero additional runtime DLLs.
[GitHub-hosted Windows ARM64 runners](https://docs.github.com/en/actions/reference/runners/github-hosted-runners)

### Compact project preset

[2.0](Upgrade2.md) enables compact syntax by default. In 1.8, turn it on in the WPF project.

~~~xml
<PropertyGroup>
  <TypedXamlCompact>true</TypedXamlCompact>
</PropertyGroup>
~~~

This view uses the standard WPF and XAML namespaces without repeating the
headers. Set `DataContext` in the app as usual. Here `CheckoutModel` is an
observable class in the same project.

~~~xml
<Window x:Class="Checkout.Views.Editor" DataType="CheckoutModel">
    <Grid Rows="Auto,*" Columns="Auto,*" RowSpacing="8">
        <TextBlock Text="Borrower" />
        <TextBox Column="1" Text="{Bind Borrower}" />
        <Button Row="1" Column="1" Content="Save" Command="{Call SaveAsync()}" />
    </Grid>
</Window>
~~~

- On a class-backed WPF `Window`, `UserControl` or `Page` root, a short
  `DataType` must identify one top-level project type. For duplicate names
  or referenced models, use `DataType="Checkout.Models.CheckoutModel"` or
  declare a prefix and use `DataType="vm:CheckoutModel"`. WPF keeps its
  own `DataTemplate.DataType` semantics.
- Compact mode supplies `tx` for `urn:typed-xaml` unless an assembly, project
  or local XML declaration already assigns the prefix. The stock Visual
  Studio XAML editor can still require explicit declarations.
- The preset enables `TypedXamlImplicitProperties` and
  `TypedXamlImplicitExtensions` by default. Explicit `false` on either
  setting disables that family of aliases. The root type declaration
  and namespace shortcuts are part of the preset itself.
- Set `TypedXamlCompact` to `false` to keep the 1.x defaults. For individual
  stock pages, set `TypedXamlCompile="false"` and keep standard WPF syntax.

### Control properties without the tx prefix

In 2.0 the compact preset enables shorthand automatically. On 1.1 through
1.8, use this setting to enable just the property shortcuts.

~~~xml
<PropertyGroup>
  <TypedXamlImplicitProperties>true</TypedXamlImplicitProperties>
</PropertyGroup>
~~~

In a class-backed view, the following works without a local `xmlns:tx`
declaration. The compiler discovers the page even if `Spacing` is its only
Typed XAML property.

~~~xml
<StackPanel Spacing="8">
    <Label Content="_Search" For="SearchBox" />
    <TextBox x:Name="SearchBox" Placeholder="Search equipment"
             SelectAllOnFocus="True" />
</StackPanel>
~~~

| Where | Properties |
| --- | --- |
| WPF `StackPanel` | `Spacing` |
| WPF `ListBox`, `ListView`, `DataGrid` | [`Virtualize` in 1.8](SimpleXaml.md#virtualize-grouped-lists) |
| WPF `Grid` | `RowSpacing`, `ColumnSpacing`, `Rows` and `Columns` (1.8) |
| Direct child of a WPF `Grid`, including inside `Grid.Children` | `Cell`, for example `Cell="1,0"`, or literal `Row` and `Column` indices (1.8) |
| WPF `Label` | `For` names a control in the same view and namescope |
| WPF `Button` | [`ShowBusy` in 1.8](SimpleXaml.md#call-a-view-model-method-from-a-command) |
| WPF `ContextMenu` | [`InheritDataContext` in 1.8](SimpleXaml.md#keep-a-context-menu-bound-to-its-current-row) |
| WPF `ItemsControl`, `ListBox`, `ListView`, `TreeView`, `DataGrid` | [`EmptyText` in 1.8](SimpleXaml.md#show-a-placeholder-and-an-empty-list) |
| WPF `TextBox` | `Placeholder`, `SelectAllOnFocus`, [`Submit` in 1.2](SimpleXaml.md#submit-a-search-on-enter), [`ClearButton` in 1.2](SimpleXaml.md#clear-a-field-and-reveal-trimmed-text) |
| WPF `TextBlock` | [`AutoToolTip` in 1.2](SimpleXaml.md#clear-a-field-and-reveal-trimmed-text), [`Selectable` in 1.5](SimpleXaml.md#search-a-combobox-copy-text-and-restore-a-window) |
| WPF `ComboBox` | [`Searchable` in 1.5](SimpleXaml.md#search-a-combobox-copy-text-and-restore-a-window) |
| WPF `Window` | [`RememberPlacement` in 1.5](SimpleXaml.md#search-a-combobox-copy-text-and-restore-a-window) |
| WPF `ScrollViewer` | [`AutoScroll` in 1.3](SimpleXaml.md#select-a-tree-item-and-follow-a-log) |
| WPF `ListBox` | [`ScrollToSelection` and `DoubleClick` in 1.2](SimpleXaml.md#reveal-and-open-rows) |
| WPF `DataGrid` | [`RowDoubleClick` in 1.2](SimpleXaml.md#reveal-and-open-rows) |

The same switch enables [compact styles and templates](SimpleXaml.md#write-a-compact-style-or-control-template)
without a prefix on `Style`, `When`, `Template` and `Set`. A dictionary with just
`<Style TargetType="Button" Padding="8" />` is discovered automatically.

Existing WPF and custom properties take precedence. Keep `tx:DataGrid.Columns`
explicit because WPF already owns `Columns`. The [prefixed forms](SimpleXaml.md#native-xaml-syntax)
still work. Use one spelling per property on an element.

The property switch alone leaves `{tx:Bind Query}` unchanged. Version 1.2
adds a [separate opt-in for `{Bind}`, `{Call}` and `{Visible}`](SimpleXaml.md#omit-the-prefix-on-bind-call-and-visible).

Use the matching Visual Studio extension and invoke **List Members** after
typing part of a property name, or inside `For=""` for named controls.
The stock XAML editor may flag bare names. Use the attached form such as
`tx:StackPanel.Spacing` for designer compatibility.

The Visual Studio 2026 Designer (18.12) loaded a test view with a bare
`Style` and `Template` but left the control at its default padding and showed
a blank preview. In the same view, ordinary WPF setters and triggers applied
the expected padding and named border background, and the preview reflected
design model updates. Use standard WPF styles and templates for preview.
The [Checkout theme tests](../samples/EquipmentCheckout/README.md) cover the
compiled behavior separately.

### See why a build regenerated pages

In 3.9, run `dotnet build -p:TypedXamlBuildProfile=true` to add one line
at minimal verbosity for each successful Native preparation. The setting
is off by default. You can switch it on for an existing incremental build
without changing the preparation cache, worker identity or generated files.

```text
Typed XAML build | cache miss (XAML changed SelectedView.xaml) | 2 pages, 1 reused, 1 regenerated | worker started (first request) | 2821 ms (inputs 47, cache 9, compiler 2720, other 45)
```

In this build of the package smoke test, an edit invalidated the publication.
The compiler started a new worker and reused the other prepared page.
A cache hit skips the compiler completely. The count covers pages selected
for preparation. With `TypedXamlValidateResourceKeys=true`, the compiler can
still validate ordinary resource dictionaries when the count is zero.

- For a page edit, the message lists up to three edited XAML file names.
  A binding context change or previous warnings can force unchanged pages
  through validation again. With 3.10, warnings `TX0210`, `TX0246` and
  `TX0247` require rechecking the affected pages only. Regenerated pages
  can produce identical output.
- `shared inputs changed` groups C# sources, references, generator inputs,
  configuration and page membership or metadata. These share one fingerprint.
  `no valid publication` covers a first build and damaged or missing outputs.
- A worker identity change can come from the project, compiler, generator
  scope or environment. The profile omits paths, environment values and
  XAML contents. The worker policy and retirement limits are described below.

All times are elapsed milliseconds inside the preparation task. Inputs
include scanning and hashing. Cache time includes validating the previous
publication. Compiler time includes process startup when needed. Other time
includes creating the request and publishing outputs. The timings exclude
the subsequent WPF and C# compilation steps.

### Optional compiler process reuse

Leave `TypedXamlReuseCompilerProcess` unset for automatic reuse on local
Windows builds. The first preparation runs in a fresh process. The next XAML
edit can start a worker, and later edits in the same MSBuild node can reuse
it. The previous successful build must have seen one of these configurations.

- No peer generator candidates, including projects already configured to skip
  all peer generators.
- A .NET 10 or 11 SDK build using only the packaged Typed XAML generators
  or supported .NET 8–11 generators for JSON, regular expressions, COM,
  JavaScript and library interop, logging, options validation or Windows Forms
  application configuration. Bindings can use generated properties.
- CommunityToolkit.Mvvm 8.4.2 with only the packaged Typed XAML generators
  and supported .NET 8–11 SDK generators alongside it.

The compiler checks the actual C# generators it discovers. Analyzer-only
packages such as EF Core analyzers do not disqualify the project.
Other Toolkit versions or an unrecognized generator use a fresh process.
Keep generators enabled when bindings use generated properties or commands.
Each request loads generators again and runs them against the current inputs.
For SDK and Toolkit workers, the shared input hash covers analyzer binaries and DLLs
in their dependency search directories, even if a replacement keeps its
length and timestamp. If a generator changes between fingerprinting and
discovery, rebuild after the file finishes updating. The compiler rejects the
stale request with `TX0306`. A C# edit or a change to the SDK, target framework,
references, analyzer configuration or Hot Reload setting forces fresh preparation.
CI builds with `ContinuousIntegrationBuild=true`
or `CI=true` skip automatic reuse.

Set `TypedXamlReuseCompilerProcess` to `false` to force fresh processes.
Setting it to `true` explicitly opts into experimental reuse even with
unrecognized generators. Use this only if your generators tolerate process reuse.

```xml
<PropertyGroup>
  <TypedXamlReuseCompilerProcess>true</TypedXamlReuseCompilerProcess>
</PropertyGroup>
```

Automatic SDK, Toolkit, peer-free and explicit workers use separate
processes. Run `eng/Test-NativeToolkitReuse.ps1 -VerificationRoot $verified -OutputRoot $fresh`
with a local `Test-Native.ps1` result and a new output directory to verify
worker identity, generated members, diagnostics and fallback behavior.
Add `-SdkOnly -SdkMajor 10` or `-SdkOnly -SdkMajor 11` to check a view that
binds to an SDK-generated JSON contract. The fixture also changes analyzer
configuration and toggles Hot Reload while leaving the XAML untouched.
Add `-IncludeWindowsForms` to test the SDK's Windows Forms application
configuration generator in a WPF project. The script changes
`ApplicationVisualStyles` and checks that a reused worker produces the
same binding context and application assembly as a fresh build.
Pass `-MSBuildPath <path-to-MSBuild.exe>` to run under Visual Studio's desktop
build host. Add `-Stress` to check identical output for 34 consecutive edits,
including worker retirement after request 32 and a new worker's first warm edit.

Each request reads a new input snapshot, creates a compilation, runs any
configured peer generators and validates the candidate before publication. For projects with 128 or more
distinct additional files, Native verifies their snapshots in parallel and
delivers the results and any read failures in manifest order. For projects with
128 or more distinct C# source files, Native also reads, checks and parses
those sources in parallel on multicore machines. The compilation still sees
the first spelling of each path in project order.
Unchanged builds keep the existing publication cache. C# mapping is separate.

The task keeps one private worker per loaded task assembly in the node.
Look for `Native compiler worker pid=… reused=true` at normal verbosity to
check whether your host actually reuses it. Separate CLI invocations can
run in different nodes. Concurrent work uses a fresh process when the slot
is busy. A changed project directory, launch identity, compiler dependency
stamp or environment retires the previous worker on the next request.

The worker can reuse authored C# syntax trees from its previous request
(up to 4,096 files and 4,194,304 characters). It reopens and verifies
each source and checks its path, parse options, encoding and checksum
algorithm before reuse. Generated trees and compilations are rebuilt.

In 3.10 the worker can also keep single-module assembly references from
the previous request, up to 1,024 entries and 32 MiB of file content. It
checks the position, path, aliases, reference properties and the hash of
the complete file before reusing a reference. Replacing a DLL with one of
the same size and timestamp still invalidates it. Other references go
through Roslyn's file loader.

For eligible unsigned C# projects targeting modern .NET on Core MSBuild,
the SDK's temporary WPF markup project compiles metadata only. The
temporary assembly declares a friend so the compiler keeps internal
members needed by BAML. The parent compiles normally, with no additional
friend. Set `TypedXamlMarkupReferenceAssembly` to `false` if custom tooling
needs temporary method bodies. Desktop MSBuild, .NET Framework and
explicitly signed projects keep their usual markup pipeline.

The worker holds memory until its node exits, 60 seconds of inactivity or
32 requests. A failed, cancelled or timed-out request retires the worker
without replay. Peer analyzers load into collectible contexts per request,
but background threads and native process state can outlive a generator.
Keep the default for generators that require full process isolation.
Other platforms use the one-shot path.

### Timeouts

Both Native compiler timeouts are positive whole seconds. Set
`TypedXamlCompilerTimeoutSeconds` to change the preparation timeout from 300 seconds.
Preparation that times out fails the build with TX0306 and preserves the last
published output. Set `TypedXamlMappingTimeoutSeconds` to change the optional
generated C# mapping timeout from 30 seconds. Mapping failures report TX0311
as a warning and use stock WPF diagnostic locations for the affected files.

Native uses WPF's BAML and signing pipeline. Installing TypedXaml.Wpf
in a C# WPF project enables Native. It prepares class-backed pages,
applications and WPF resource dictionaries when the saved XAML declares
the Typed XAML namespace
or uses `x:DataType`. Existing stock WPF markup stays in the normal WPF build.

```xml
xmlns:tx="urn:typed-xaml"
```

Set `TypedXamlCompile="true"` or `TypedXamlCompile="false"` on a `Page`
or `ApplicationDefinition` item to override discovery. `TypedXamlEnabled`
controls whether Typed XAML runs in the project. Remove `TypedXamlBackend`.
Selecting SourceGen or enabling SourceGen-only options causes
[TX0317](Diagnostics.md#tx0317). See [upgrading project settings](Migration.md#upgrading-project-settings).

## Editor and Hot Reload coverage

TypedXaml.Wpf supplies the `urn:typed-xaml` markup-extension schema
for direct C# WPF consumers in non-compiling design-time builds. The package
selects the schema for the project's target framework, including
`net8.0-windows` and .NET Framework 4.8. Its XML documentation accompanies the
assembly. Normal builds and publishes use the existing compiler-generated
factories and carry no design-time assembly.

In a stock WPF schema preview, `tx:Bind`, `tx:Expression`, `tx:Visible`, `tx:Not`,
`tx:Resource`, `tx:Error`, and `tx:Async` return placeholder values. The schema
exposes the markup types, constructors, and named arguments, including `Debounce`. `tx:Self` and `tx:TemplatedParent` use
stock WPF binding behavior in the preview. Typed children in `MultiBinding`
and `PriorityBinding` use inert WPF bindings. When a style setter's property
is still being resolved, an inert binding lets WPF use the property's
default without reading the ViewModel. For ancestor visibility, the
schema accepts `AncestorType` and `DataType` on `tx:Visible`. Use WPF
design-time attributes such as `d:Text` for preview values. Use `tx:DataGrid.RowType`
on a DataGrid. The stock schema also recognizes the older `tx:Grid.RowType`. The ownerless `tx:RowType` and
`x:DataType` need editor-specific support.

For a Native view that uses the stock WPF schema, declare its source type
with the same `tx` namespace used by `tx:Bind`.

~~~xml
xmlns:tx="urn:typed-xaml"
tx:Scope.DataType="vm:CheckoutViewModel"
~~~

Typed XAML reads the hint and removes it before WPF compiles the view.
WPF can resolve the attached property in the editor. Set the runtime
`DataContext` and any `d:DataContext` preview data as usual.

With automatic page selection and the optional Visual Studio extension, you can
add the first typed binding to a stock page and see path errors before saving.
On Visual Studio 2026 18.12 with development package `0.2.1-alpha.135`, the
editor underlined `Nmae` in `{tx:Bind Nmae}` before the file was saved. One
undo restored the stock binding and cleared the error.

The development extension also recognizes a linked WPF page when another
analyzer includes the same file as an `AdditionalFile`. On Visual Studio
18.12, the editor could repair the unsaved typo or convert a stock binding
on that page. Each action could be undone in one step.

To let eligible typed bindings display an existing design model, set
`tx:Scope.PreviewBindings="True"` on the root of a Native view. Use a design
model whose getters are safe to evaluate in the Designer.

~~~xml
tx:Scope.PreviewBindings="True"
d:DataContext="{d:DesignInstance Type=vm:CheckoutPreview, IsDesignTimeCreatable=True}"
~~~

The Designer reads simple ambient paths such as `{tx:Bind Customer.Name}`
through a one-way WPF binding on string dependency properties. This preview
uses the existing context and works with `Mode=Default` or `Mode=OneWay`.
Use `d:Text` or other WPF design attributes for explicit overrides and
for previews involving converters or expressions.

The ignorable annotation remains available for existing views.

~~~xml
xmlns:scope="urn:typed-xaml:scope"
xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
mc:Ignorable="scope"
scope:DataType="vm:CheckoutViewModel"
~~~

Add `scope` to the existing `mc:Ignorable` list if the view already uses one.
Use one type declaration per object. WPF skips the annotation and Native
uses it to check binding paths. Native also uses this
annotation to discover the view. With NuGet 0.2.0, include
`xmlns:tx="urn:typed-xaml"` or explicitly select the page in the project.

With the Visual Studio extension installed, place the caret in a partially
typed path in a Native view and press Ctrl+. For example, `{tx:Bind Equip}`
offers **Complete binding property with 'EquipmentName'** when the compiler
can prove a single matching property. The Quick Action uses the existing type
scope, so it needs no separate `d:DataContext`. Use WPF design data to display
sample values in the Designer.

| Scenario | Current evidence |
| --- | --- |
| Native 0.10 on Visual Studio 2026 | On 18.12.12412.261 with SDK 10.0.405, an unsaved `Parent.Retun(Item)` in a row template produced TX0233. Correcting the call cleared the underline and Error List entry. Completion, navigation, ordinary binding Quick Actions and all four Designer previews passed. |
| Editor schema resolution | Package consumers passed the stock WPF reader and reference isolation checks with SDKs 8.0.100, 9.0.321, 10.0.405, and 11.0.101. Desktop MSBuild 18.12 resolved the Native schema through the Visual Studio design-time collection targets for .NET 8. |
| Visual Studio XAML completion | Visual Studio 2026 18.12 with `0.2.1-alpha.144` and SDK `8.0.428` offered `tx:Bind`, `tx:Expression`, `tx:Visible`, `Debounce`, and `AncestorType` through List Members. Stock `Binding` and `Mode` also appeared. With the matching Quick Actions extension, pressing Tab inside a quoted binding path completed `Sto` to `StockName` and preserved the surrounding XAML. |
| Authored scope in the Visual Studio XAML editor | Visual Studio 2026 18.12 accepted `tx:Scope.DataType` with `d:DataContext`, `d:Text`, and owner-qualified spacing in 0.2.0-alpha.58. The optional VSIX reported an unsaved typed-binding typo and cleared it after repair. A separate `x:DataType` control still produced stock `XDG0032`. |
| Validation and async previews | The `0.2.0-alpha.55` package passed stock WPF reader checks for `tx:Error`, `HasError`, `tx:Async` result and status, and `Debounce`. Standalone desktop MSBuild 17.8.43 with SDK 8.0.100 and Roslyn 4.8 passed the .NET 8 Native build with zero added app runtime DLLs. |
| Binding collections and style setters | The `0.2.0-alpha.31` schema passed stock WPF reader checks on .NET 8 and desktop .NET Framework. The checks covered typed children of `MultiBinding` and `PriorityBinding`, an opacity setter, and a custom numeric property named `Value`. |
| Relative-source and ancestor schema | The `0.2.0-alpha.24` package passed stock WPF reader checks with SDK 8.0.428 and .NET Framework 4.8. The .NET 8 consumer also checked the compiled ancestor binding and confirmed that the design-time assembly stayed out of normal app outputs. |
| Native design-time selection | The package smoke exercises MSBuild design-time targets with stock and selected pages. The Native analyzer test rechecks unchanged XAML after a C# member rename and reports `TX0215` at the original attribute. |
| Visual Studio 2026 XAML diagnostic publication | In 18.12, the optional VSIX displayed Native errors and warnings from package 0.2.0-alpha.56 in the XAML editor and Error List. Repairing an unsaved XAML typo or closing the view cleared the entry. With development package `0.2.1-alpha.134`, renaming a ViewModel property in an unsaved C# buffer placed `TX0215` on its unchanged XAML binding. One C# undo cleared the underline and Error List entry without a rebuild. The alpha.82 live check verified the diagnostic help URLs for `TX0210` and `TX0215` on the matching Error List rows. |
| Native binding diagnostic locations | In 0.2.0-alpha.60, Visual Studio 2026 underlined the missing member in an unsaved typed binding and the Error List pointed to its start. The probe covered a typo with a suggested repair, a missing member with no suggestion, and a C# rename with unchanged XAML. The .NET 8.0.100 compiler replay also checked the member column. |
| Ordinary WPF binding warnings | Visual Studio 2026 18.12 with `0.2.0-alpha.82` underlined exactly the missing member of an unsaved stock `Binding` with `TypedXamlValidateBindings` enabled. The Error List highlighted the same line and column, and fresh analysis after repair cleared the warning without saving the XAML file. |
| Live diagnostics across frameworks | Visual Studio 2026 loaded both `net8.0-windows` and `net10.0-windows` contexts for the same view. An unsaved C# rename in the .NET 10 branch produced one diagnostic with that target label. A typo shared by both targets produced one unlabelled diagnostic. Each repair cleared the Error List entry and editor underline. |
| Ordinary binding Quick Actions | Visual Studio 2026 18.12 with SDK 8.0.428 and package 0.4.0-rc.1 repaired a stock `{Binding}` path through the live Quick Actions provider. The edit kept `Mode` and `StringFormat`, and one undo restored the typo. |
| Command parameter diagnostics in the Visual Studio XAML editor | With `0.2.1-alpha.113` and SDK 8.0.100, Visual Studio 2026 18.12 flagged two unsaved arguments to a command expecting `Visibility`. It underlined `HorizontalAlignment.Right` in `x:Static` and only `Button` in `{x:Type TypeName=Button}`. In each case, replacing the argument with `{x:Static Visibility.Visible}` cleared the `TX0225` Error List entry and underline. |
| Resource key diagnostics in the Visual Studio XAML editor | In Visual Studio 2026 18.12, the development extension underlined `Accent` in an unsaved `{tx:Resource Key='Accent'}` when a `Color` was used for `Border.Background`. The Error List pointed to the key. Changing it to the brush key cleared the underline and the Error List entry before saving. |
| Project resources in design-time diagnostics | The alpha.74 package gate replays the captured SDK C# compiler arguments. Changing only a linked dictionary produced an authored `TX0227` diagnostic on an incompatible `Template` setter. Restoring the dictionary cleared the diagnostic. The same gate checks missing keys, value types, and renamed MVVM Toolkit properties. |
| Referenced theme resources in live diagnostics | When the design-time build resolves a built WPF project reference, the editor uses its compiled dictionary catalog. Rebuild the reference to pick up its XAML edits. The multi-project gate replays the actual SDK compiler arguments and checks known, missing, and incompatible theme keys at their authored XAML locations. |
| Visual Studio 2026 XAML Designer 18.12 | With `0.2.1-alpha.127` and SDK `8.0.428`, the Designer loaded all four views. Stock and typed views showed the expected text and model in the design host. The view without design data had a null model, and the legacy view produced the two expected diagnostics. All four off-screen captures were fully transparent, including the stock control, so this run verified the loaded views only. Earlier alpha.82 and alpha.86 runs with SDK 8.0.100 also verified the rendered previews. |
| Visual Studio 2026 Quick Actions | The extension built with `0.2.0-alpha.82` offered typo repairs in the root view, an inferred GridView display binding, and an inferred GridView cell template. Each action cleared its `TX0215` row and underline. One undo restored the unsaved typo. The migration action converted an ordinary `Binding` to `tx:Bind` with `Mode=OneWay`, and one undo restored the original binding. The fixture stayed unchanged on disk. Earlier alpha.59 testing also qualified adding `tx:Scope.DataType` alongside authored design data. With `0.2.1-alpha.100` and SDK `8.0.428`, the private live editor converted two editable `TextBox.Text` bindings. It kept the default mode implicit and preserved explicit `TwoWay` with `UpdateSourceTrigger=PropertyChanged`. One undo restored each original binding and the file on disk stayed unchanged. |
| Expression spelling in Visual Studio 2026 | With alpha.82 and SDK 8.0.428, both `{= ...}` and the fully quoted `tx:Expression` example built. In the stock editor, each shorthand use raised parser diagnostics. The named examples had zero editor tags and Error List rows. On VS 18.12 with SDK 10.0.405 and 0.3.1-rc.2, the [quickstart](#start-with-one-typed-view) spelling with XML quote entities cleared its diagnostic and all editor tags after an unsaved repair. The older backslash spelling could leave a stock editor tag, including on an equivalent local WPF markup extension. |
| Visual Studio 2022 17.8 editor and Designer | With SDK 8.0.100 and package 0.2.0-alpha.86, live diagnostics passed. The Designer loaded the stock view, the typed view with design data, and the view without design data. A separate run of the legacy view reported the two expected diagnostics. An exploratory run offered stock `Binding` and `Mode` after a comma, typed `Debounce`, and `tx:Expression`. It also offered `tx:Bind` and `tx:Visible` with the full token present. The full completion suite remains unverified because several partial inputs returned no candidates. The stock preview failed its pixel check. |
| JetBrains XAML inspections | [InspectCode 2026.3.1](https://www.jetbrains.com/help/rider/InspectCode.html) inspected four stock and Typed XAML fixture pages from package 0.3.1-rc.3 with .NET SDK 10.0.405 in a headless Windows Sandbox. The four pages, including the XML-quoted expression, had zero XAML errors or warnings. The negative control reported the unknown stock markup extension. |
| Rider XAML editor and WPF preview | Interactive qualification is pending. The stock and typed views are available in the [Rider fixture](#check-the-xaml-editor-in-rider). |
| Debug BAML source locations | On SDK 11.0.101, WPF reported the authored file URI and line for controls in stock and typed views. The typed fixture includes compact Grid definitions, StackPanel spacing and an inferred DataGrid sort path. |
| Compact Grid editor schema | Visual Studio 2026 18.12 accepted `tx:Grid.Rows`, `tx:Grid.Columns` and `tx:Grid.Cell`, flagged a misspelled `Cell` and cleared the error after an unsaved repair. On SDK 11.0.101 the stock WPF reader resolved all three. The built app applied the layout. The 1.8 VSIX [snapshot](SimpleXaml.md#write-a-compact-style-or-control-template) expanded two rows, two columns and a child placement from an unsaved view. The attached properties alone store layout metadata in the raw Designer. |
| XAML Hot Reload for layout | In Visual Studio 2026 18.12 with a .NET 8 app and package 0.2.0-alpha.54, unsaved text and margin edits applied in stock and selected views. The same process stayed attached and the typed binding kept its compiled accessor. |
| XAML Hot Reload inside a spaced StackPanel | With the 0.2.0-alpha.55 package, an unsaved child text edit applied under `tx:StackPanel.Spacing`. The child kept its compiled margin and authored source location. Visual Studio reported invalid XAML during the same edit with `tx:Spacing`. Rebuild to change the spacing value. |
| XAML Hot Reload for bindings and expressions | In the 0.2.0-alpha.54 Visual Studio session, an unsaved change to a stock `Binding` path updated the live view. By default, compiled `tx:Bind` and `tx:Expression` edits require a rebuild. Setting `<TypedXamlHotReload>true</TypedXamlHotReload>` emits a `#if DEBUG`-only `BindExtension` shim (zero extra runtime DLLs) so XAML Hot Reload can resolve live `{tx:Bind ...}` property-path edits into standard WPF bindings while keeping compiled accessors on startup and emitting nothing in `Release`. |
| XAML Hot Reload inside local and merged ControlTemplates | Visual Studio 2026 18.12 applied unsaved ordinary DataTrigger setter edits in stock and 0.2.0-alpha.57 Native views, including a Native view in an owned Window. Both trigger branches preserved their expected behavior. |
| XAML Hot Reload under compiled ControlTemplate triggers | Setter edits under a DataTrigger with a compiled condition required a rebuild for 0.2.0-alpha.57. The rebuilt local and merged templates applied the edits and preserved the same typed condition and path. |
| C# Hot Reload through `dotnet watch` | The [detached WPF probe](../eng/Test-NativeCSharpHotReload.ps1) passed on SDKs 8.0.100 and 8.0.428. The alpha.82 archive passed on 8.0.100 with the same process and app DLL throughout the edit. The probe adds a getter to the ViewModel, raises `PropertyChanged` for the existing bound property, and verifies that stock and compiled bindings and a typed expression all update in the same running view. |
| C# Hot Reload through Visual Studio | Visual Studio 2026 18.12 applied an unsaved ViewModel edit with the Hot Reload command in the same .NET 8 app. The edit added a getter and updated a value used by an expression. After existing property-change notifications, stock and compiled bindings and the typed expression all updated in the running views. |
| Saved compiled expressions through `dotnet watch` | The [3.8 experiment](ExpressionHotReload.md) applies supported `TextBlock.Text` expression edits on .NET 10. It preserves the view and binding instances. Use the command-line driver and rebuild for changed dependencies. |

On VS 2026 18.12 with SDK 8.0.100 and `0.2.1-alpha.113`, the Designer loaded
all four views with their expected text and models. In a disconnected Windows
session, all four captures were fully transparent, including stock WPF. The
typed view without design data also reported a missing `System.Object` on its
first run. Two isolated retries had no scoped errors.

The Visual Studio template probe checked authored source URIs and lines at
startup. WPF reported a generic pack URI for the replacement template visuals
created by Hot Reload.

The local `0.3.0-rc.1` archive passed live diagnostics, List Members, typed
property completion with Tab, and all four Designer cases in Visual Studio
2026 18.12.12412.261 with SDK 8.0.428. Stock and typed previews loaded with
their expected design data. The Designer also captured the view without a
design model and reported the expected diagnostics for the legacy markup.

In Visual Studio 2026 18.12, the `0.3.0-rc.3` editor probe reported `TX0227`
at the resource key inside an unsaved style trigger.
Correcting the key cleared both the underline and Error List entry.
The archive also passed Native automatic discovery and single-file publish
on x64 with SDK 8.0.100. The bundled WPF app ran its binding and resource
checks, and the ordinary build contained zero added runtime DLLs.

The `0.3.0-rc.10` archive passed the signed Native quickstart on standalone
desktop MSBuild 17.8.43 with SDK 8.0.100 and Roslyn 4.8. The MVVM Toolkit
fixture used the source generator in Native preparation and both WPF C#
passes. The running view wrote back to a generated property, updated a typed
expression, and executed a generated command. Both builds shipped zero
Typed XAML runtime DLLs.

The `0.3.0-validation-isolation.1` archive passed the packaged async and
validation lifetime tests on the same standalone toolset, including shared
bindings and dispatcher shutdown. The app output contained only its own DLL.

The `0.3.0-rc.9` package and matching extension passed live diagnostics,
stock and typed List Members, and typed property completion with Tab in
Visual Studio 2026 18.12.12412.261 with SDK 8.0.428. In the unsaved binding
objects, the underline covered the full invalid replacement value, and
restoring the buffer cleared both Error List entries. An early stock Designer
run timed out after reporting `CLIPBRD_E_CANT_OPEN`. A later private run with
those same artifacts passed all four Designer previews and verified the
expected Quick Action edits and one-step undo.

The matching `0.3.0-rc.10` package and extension passed diagnostics, both
completion checks, and all four hash-verified Designer previews on the
same Visual Studio 2026 and SDK versions.

## Skip peer generators in Native preparation

Native runs the project's source generators before checking typed XAML so
bindings can refer to generated properties. A peer
generator can also read the constants from a dictionary with `tx:ResourceKeys.Class`.
If that dictionary uses a prefix supplied by a peer, Native resolves the prefix
and reruns the generators with the resulting key declarations. If a generator
makes its namespace conditional on the very key it enables, declare the
namespace explicitly on the dictionary.

Native reads assembly settings before and after generation. A generator
can supply `AssemblyMetadata` or `XmlnsPrefix` attributes, including a
prefix used by another view. The analyzer options cache uses exact file paths and expires
with the request. The [peer test](../eng/Test-NativeReactiveUiPeer.ps1)
exercises authored and generated prefixes together.

To measure generator time, use the Native compiler's `--timings` report.
Compare `GeneratorDriverMilliseconds` with total preparation time.
The `run-peer-generators` phase also includes reading configuration after
generation and checking for namespace changes. See the
[Checkout measurements](BindingComparison.md#configuration-discovery-and-source-generators).

If some generator output is
irrelevant to your XAML and to the generators that produce its types, list
the corresponding assembly filenames to skip during Native preparation.

```xml
<PropertyGroup>
  <TypedXamlSkipGenerators>GeneratorA.dll,GeneratorB.dll</TypedXamlSkipGenerators>
</PropertyGroup>
```

The names include the extension and match case-insensitively. The normal C#
compiler still receives those generators.

Use `<TypedXamlSkipGenerators>*</TypedXamlSkipGenerators>`
to skip all peer generators during Native preparation.
Use this when typed XAML does not depend on generated members, types,
namespace mappings, or configuration from this project's generators. For
example, an ordinary `{Binding RemoveCommand}` can still use a generated
command at runtime. A `{tx:Bind RemoveCommand}` needs the declaration while
Native checks the markup.

When upgrading a local WXSG build that used `WpfXsgNativeSkipPeerAssemblies`,
rename the property and change semicolon separators to commas.

## Where compiler changes belong

| Change | Entry point | Invariant |
| --- | --- | --- |
| Namespace defaults or type inference | [WpfFrameworkProfile.CreateNativeParser](../src/TypedXaml.Wpf.Core/Framework/WpfFrameworkProfile.cs) | Use the current Roslyn compilation. Run document observers after the WPF enrichers. |
| Binding scope and editor queries | [WpfNativeBindingCompiler](../src/TypedXaml.Wpf.Core/Native/WpfNativeBindingCompiler.cs) | Keep view state on the visitor and child scope on the recursive call. Diagnostics and previews still need full preparation. |
| Inline templates | `ResolveItemTemplate` in the binding visitor | Carry the inferred row type into the direct template and keep parent commands scoped to the owning list. |
| Binding collections | `BindingCollectionScope` in the binding visitor | Pass a deferred target only to immediate children. Explicit `.Bindings` and inline children follow the same rule. |
| Page scheduling | [NativePageBatch](../src/TypedXaml.Wpf.Compiler/NativePageBatch.cs) | Consume results and failures in manifest order. Complete all event checks before writing outputs. |

The shared [XAML compiler fork](https://github.com/rosapanter98/XamlToCSharpGenerator/tree/typed-xaml-support)
supplies parser metadata and framework hooks for configuration and diagnostics.
At `a257e90` the package builds five shared projects from the fork
(`Core`, `Compiler`, `ExpressionSemantics`, `Framework.Abstractions` and
`MiniLanguageParsing`). An isolated build with those projects, shared
build files, compatibility source and analyzer rules reproduced the
generated files for Checkout and the 500-view fixture. Keep the submodule
so upstream fixes can still be merged.

Each binding validation pass starts from the authored XAML. Control flow
can rewrite the XML during discovery. Keep the serial fallback independent
of those edits. See the [parser reuse experiment](BindingComparison.md#reusing-parsed-xaml-during-validation).

Keep WPF rules in this repository. Before replacing the pin, verify that the
replacement preserves source positions, literal and markup distinctions,
property access metadata and the WPF configuration and diagnostic hooks.
Microsoft supplies Roslyn and the WPF runtime.

## Build a local package

On Windows, use the .NET 10.0.4xx SDK and PowerShell.

```powershell
git clone --recurse-submodules https://github.com/rosapanter98/typed-xaml-wpf.git
Set-Location typed-xaml-wpf
dotnet pack src/TypedXaml.Wpf.Generator/TypedXaml.Wpf.Generator.csproj -c Release -o artifacts/local-packages
```

To install your local build, add the full path to `artifacts/local-packages`
as a package source in NuGet.Config or in Visual Studio.

## Enable a WPF view

The [quickstart](Quickstart.md) puts the package install, Native
settings, and runnable example in one place. To try it in an existing
C# WPF project, use the typed markup in one view. Native discovers it
automatically.

## Run regression tests

From the repository root, run the package and WPF smoke tests:

```powershell
$run = Join-Path ([IO.Path]::GetTempPath()) ('wxsg-native-' + [guid]::NewGuid())
& .\eng\Test-Native.ps1 -OutputRoot $run
```

The script builds a local package, runs the Native tests, and builds and
exercises a WPF consumer that references only the package. It writes the
feed, test results, and logs under the run directory.

To test [shared data templates](SimpleXaml.md#share-a-typed-template-across-views)
with that package, use a separate output directory for each check.

~~~powershell
./eng/Test-NativeResourceTemplates.ps1 -VerificationRoot $run -OutputRoot "$run-templates" -IncludeSharedTemplates
./eng/Test-EquipmentCheckoutPackage.ps1 -VerificationRoot $run -OutputRoot "$run-checkout"
~~~

The first check edits a copy of the dictionary, its C# model and an unrelated
view. It compares incremental and clean builds. The second uses the .NET 11
Checkout app to check rendered rows, selection, recycling and view lifetime.

Windows CI and NuGet verification build WPF consumers with SDKs 10 and 11.
The .NET 10 single-file checks run on Windows x64 and ARM64. They launch
each app from a separate directory and exercise typed bindings, inferred
rows and embedded WPF resources.

The [auto-discovery smoke](../eng/Test-NativeAutoDiscovery.ps1) accepts
`-IncludeSingleFile` with an installed SDK. It selects the runtime identifier
from the active `dotnet` executable and checks the published executable and
running process against that architecture. The resulting `result.json`
records the package SHA-256, SDK version, and the single-file runtime
identifier when that check runs.

To see the files the compiler produced for your views, build with
`-p:TypedXamlEmitGeneratedFiles=true`. The Native build prints the path of each
authored page beside its prepared XAML and lists the generated C# files.

For changes to the compiler or test harness, see the
[generated file protocol](NativePublication.md).

## Verify diagnostics in the live Visual Studio editor

Use the output directories from `Test-Native.ps1` and
`Test-VisualStudioQuickFix.ps1` for the same package version. Select an installed
IDE with the .NET desktop workload and use a fresh absolute output directory.

~~~powershell
& ./eng/Test-VisualStudioLive.ps1 -PackageVerificationRoot $packageRun `
    -VsixVerificationRoot $vsixRun -VisualStudio 2026 -OutputRoot $liveRun
~~~

Visual Studio 2026 uses the .NET 10 fixture by default. To select an exact
installed SDK, pass `-FixtureSdkVersion 10.0.405`. The optional
`-VisualStudio 2022` test targets .NET 8. The receipt records the SDKs
selected by the CLI and desktop MSBuild. The probe restores the WPF
fixture from the verified package, opens it on a separate desktop with a
temporary Visual Studio profile, and introduces an unsaved binding typo. It
checks the Error List entry and the underline on the misspelled member, then
repairs the buffer and checks that both disappear. The receipt records the IDE
version and the hashes of the package, VSIX, and loaded extension assembly.

Add `-IncludeCompletion` to check the XAML completion lists in Visual Studio
2026. The probe invokes List Members on the private fixture and verifies
stock and Typed XAML candidates. It restores the buffer and caret after
each check and records the candidates in the editor log.

Add `-IncludeBindingReports` to enable direct bindings and TX0241 in the
private fixture. This includes member completion. Quick Info must identify
the direct property and explain why an unsaved two-way editor uses WPF.
`BindingReportsPassed` checks the installed provider's text and source spans.
The editor log records broker delivery and popup visibility separately.
Combine with `-IncludeCompact` to check the shorthand spelling too.

Run `-MeasureEditorOnly` separately to time Quick Info on an open XAML page
and unsaved edits through to the matching squiggle and Error List entry.
`result.json` stores each sample in `EditorTimings` in microseconds. Exclude
index 0 for each operation as warmup. Diagnostic timings include the 250 ms
edit delay. Compare repeated runs on the same machine and SDK because Visual
Studio startup and indexing can affect both measurements. To isolate symbol
resolution, set `TYPED_XAML_MEASURE_LOOKUPS=1` when running
`eng/Test-VisualStudioQuickFix.ps1`. Its `editor-probe.log` records the sample
index, hover ticks, definition ticks and stopwatch frequency for a page with
100 bindings. Each `References` row records the sample index, elapsed ticks and
frequency for a fresh scan of 200 property references in that page. The probe
excludes project acquisition and discards four warmups. Each `Completion` row
records the session, prefix length, elapsed ticks, frequency and AppDomain-wide
allocated bytes. The completion probe
omits one warmup session. Compare the first request separately from later
keystrokes in each session. These figures exclude popup rendering.

Add `-IncludeMemberCompletion` to verify the type, XML summary and exact span
returned by the installed Quick Info provider on a live editor buffer. The
probe supplies a fixed trigger, then records the Visual Studio broker and
popup results separately because the private desktop can cancel a session.

The same switch checks that Tab commits suggestions in `tx:Bind`, `tx:Call`
(method and argument), `tx:Label.For` and `tx:DataGrid.Columns`. The 1.2
fixture also checks `Submit`, row action arguments, `ClearButton`, `Spacing`, style setters and named template targets
with and without the `tx:` prefix. It verifies that a missing `xmlns:tx` declaration and the selected member undo together.
It checks the typed identifier color tag and verifies that ordinary WPF
bindings have no Typed XAML color tags. The hosted IDE workflow runs both
completion checks.

Add `-IncludeCompact` to run the member checks with `TypedXamlCompact` enabled.
The probe replaces the open buffer with a view that omits namespace declarations.
It checks the error span on a misspelled binding, Quick Info and Tab completion
inside a column. On Visual Studio 2026 the extension provided the expected type,
summary and text span. The Quick Info broker returned content intermittently
on the private desktop. The popup itself was not visible.

Combine `-IncludeCompact` with `-IncludeNavigation` to invoke the Designer
Quick Action through the editor's suggested actions service. The test checks
that the Designer opens the snapshot, the style and Grid expand into stock
WPF markup, and the unsaved buffer and file on disk stay intact. It does
not simulate a physical keyboard shortcut.

Add `-IncludeNavigation` to check the extension's Quick Actions in both directions.
The probe shifts two references in the unsaved XAML buffer, opens the C# property
declaration, then selects the expression from the XAML reference list. It checks
both files on disk and restores the XAML buffer.

For 3.7 and later, `-IncludeTypeViewPreview` checks the **Type this view**
preview on the live editor buffer and verifies that neither the buffer nor
the file changes. `-IncludeNavigation` also exercises Cancel, confirms the
conversion, checks the converted and retained bindings and restores the
original buffer with one Undo. Both checks use the disposable fixture.

On Visual Studio 2026 with the 3.8 compiler and extension, add
`-IncludeEditor38`. This enables navigation and tests the runtime model
picker and the **Add missing enum cases** action for `TX0245`. The receipt
records `ModelPickerPassed` and `EnumCasesPassed` separately. Both edits
must undo in one step and leave the original files on disk untouched.

On Visual Studio 2026 with the 3.9 compiler and extension, `-IncludeNavigation`
also opens a version 2 binding capture. The observer checks that a stale
editor buffer prevents navigation, then verifies the exact XAML location in
the matching buffer. The receipt records `ProfileNavigationPassed`.
With 3.10, the same check opens a control explanation and checks Quick
Info, stale-source protection and F12 on the binding. This result is
recorded separately as `ControlNavigationPassed`. The observer also checks
the Watch preview for a named control and records `ControlWatchPassed`.

Add `-IncludeOrdinaryBindingQuickAction` to check the stock binding typo repair.
The probe uses the editor's Quick Actions service, applies the VSIX action,
and verifies that only the misspelled path member changed. It checks diagnostics
after reanalysis and undoes the edit once to restore the original typo.

Add `-IncludeDesigner` to check real WPF views in the Designer in separate
private profiles. The four cases cover stock design data, the typed preview
with a changing design model, the typed preview with a null context, and a
legacy `x:DataType` view with an explicit `d:Text` override. The receipt records
each owned design host, the loaded text and model, and the scoped Error List.
The harness captures the loaded Designer view off-screen. For the text cases
it checks for dark text pixels within the drawing bounds and an opaque,
near-white background outside them. The blank view must be near-white
throughout. The receipt records the PNG hash when the capture passes and
the reason when a preview is unavailable. The qualification requires the
expected design data, diagnostics, and a hash-verified preview for all four
cases. The receipt separates the loaded-view observations from the previews
so a capture failure still leaves usable diagnostics.

To run the editor and Designer checks manually, select **Windows CI** and
choose `both` for `live-editor`. Visual Studio 2022 and 2026 test the same
package and VSIX on separate runners. Each live check can start as soon
as both archives pass verification. The migration check runs independently.
Each job uploads its results and captures. Choose `2026` to test just that version. The default, `skip`,
leaves the IDE closed.

For earlier IDEs, choose `2022` for the installed Visual Studio 2022
with a .NET 8 WPF fixture, or `2022-17.8` to install Visual Studio 2022
Professional LTSC 17.8.23 and SDK 8.0.100 on a disposable Windows runner.
[Fixed Microsoft installers](https://learn.microsoft.com/en-us/visualstudio/releases/2022/release-history#fixed-version-bootstrappers)

To verify the minimum IDE locally, install SDK 8.0.100 and run the live probe
with `-VisualStudio 2022 -RequireVisualStudioFloor -IncludeCompletion -IncludeDesigner`.
The floor switch selects only Visual Studio 17.8 and pins the fixture and
probe tools to SDK 8.0.100. For the stock completion control, it requests
`Mode` after the comma in `{Binding StockName, }`. The typed completion
checks use the same inputs across IDE versions. The receipt records the selected installation
and the version of the executable loaded by the private IDE process.

The retained 17.8 Designer run loaded the stock WPF view and reported its
expected design text. Its capture contained no pixels that matched the white
background or dark glyph checks. The same stock fixture passed the pixel check
on a separate private desktop with .NET 8.0.0, including with software
rendering. Capturing that control at zero opacity reproduced the old failure
counts. A current failure receipt also reports pixel alpha counts and visual
state to help diagnose the live host. A verified 17.8 Designer preview is
still pending. For a pixel check, use a connected Windows desktop and
verify that the stock WPF control renders first. A successful window capture can
still return an entirely black image.

The Visual Studio 2026 job also tests navigation and the ordinary binding
Quick Action. The NuGet workflow builds the VSIX and runs headless editor
checks independently. Check the live IDE results in **Windows CI**.

## Verify JetBrains XAML inspections

Run [Test-JetBrainsXaml.ps1](../eng/Test-JetBrainsXaml.ps1) on a disposable
Windows runner with SDK 10.0.405 and its .NET 8 targeting packs. The script
builds the existing WPF fixture offline from the exact verified package.
It requires InspectCode to visit all four valid XAML pages and report the
deliberate unknown markup extension in the stock error fixture. It saves
both SARIF reports and a receipt with the package hash and tool version.
The tool can write to the runner's Windows profile during inspection.

~~~powershell
dotnet tool install JetBrains.ReSharper.GlobalTools --version 2026.3.1 --tool-path $tools
./eng/Test-JetBrainsXaml.ps1 -VerificationRoot $verified -OutputRoot $inspectionRun -InspectCodePath (Join-Path $tools 'jb.exe') -SdkVersion 10.0.405
~~~

### Check the XAML editor in Rider

Prepare the same stock and typed views for a Windows machine with Rider. Choose
an installed SDK version and a new output folder. The command builds the
fixture and prints the solution path.

~~~powershell
$solution = ./eng/Test-JetBrainsXaml.ps1 -PrepareOnly -VerificationRoot $verified -OutputRoot $riderRun -SdkVersion 8.0.428
~~~

Open that solution in Rider. If you move it to another machine, copy the
`fixture` and `feed` folders together and install the SDK pinned in
`fixture/global.json`. The solution restores the verified package from its local feed.

- In `Live.xaml`, compare completion after the comma in `{Binding StockName, }` and `{tx:Bind Name, }`. Look for `Mode` in both lists and `Debounce` in the typed list.
- Open `Designer/Stock.xaml` and `Designer/WithData.xaml` in WPF XAML Preview. Compare their display of the design model. Open `Designer/WithoutData.xaml` to check that the typed view also loads with an empty label. [Rider XAML Preview settings](https://www.jetbrains.com/help/rider/Settings_Tools_XAML_Preview.html)

## Verify multi-project resources

Run [Test-NativeSolutionResources.ps1](../eng/Test-NativeSolutionResources.ps1)
using the local package verified by Test-Native. It builds two direct package
consumers, verifies the stock projects stay isolated, and loads the same
transitive theme resource through WPF and Typed XAML. The typed app and feature
library target .NET 10. The stock controls and themes target .NET 8. The
detached runtime checks the loaded assembly targets in Debug and Release.
The feature library
grants the app friend access with `InternalsVisibleTo`. The app compares stock
and compiled bindings through an internal feature model. The two views share
a CLR namespace across separate assemblies and each gets its own generated
binding helper. The fixture treats CS0436 type conflicts as errors.
The editor replay keeps the app assembly
identity and checks authored diagnostics for a missing key and incompatible
resource types. One app-local dictionary uses a public string constant from
the feature library as its key. The runtime checks its `Thickness` value and
the editor replay rejects assigning it to `Border.CornerRadius`. Replaying the
saved compiler inputs separately defers this key to WPF. Only the live MSBuild
request carries the matching runtime assembly evidence.
When an imported file derives `AssemblyName` from `MSBuildProjectName`, let the
assignment run only in the parent project. WPF's temporary project already
receives the evaluated parent name. An unguarded import can overwrite it with the
random temporary project name, which can break stock WPF markup pass 2. Native
reports the different names as TX0306 before compiling the temporary assembly.

~~~xml
<AssemblyName Condition="'$(_TargetAssemblyProjectName)' == ''">Prefix.$(MSBuildProjectName)</AssemblyName>
~~~

~~~powershell
./eng/Test-NativeSolutionResources.ps1 -VerificationRoot $verified -OutputRoot $solutionCheck
~~~

## Verify signing with desktop MSBuild

Run [Test-NativeDesktopBuild.ps1](../eng/Test-NativeDesktopBuild.ps1)
to build the one-view quickstart with the verified package and desktop MSBuild.
It creates a disposable strong-name key, verifies the signature and embedded
BAML, and runs the view's two-way edit and model update. The check requires zero
added runtime DLLs and zero tooling runtime assets. The release workflow
uses the SDK that built the package. The 0.10 candidate passed with
Visual Studio 2026 desktop MSBuild 18.12.3 and SDK 10.0.405.

~~~powershell
./eng/Test-NativeDesktopBuild.ps1 -VerificationRoot $verified -OutputRoot $nativeCheck -MSBuildPath $msbuild -SdkVersion 10.0.405 -StrongNameTool $sn
~~~

Add `-IncludeToolkitPeer` to exercise a signed view with CommunityToolkit.Mvvm
8.4.2. The gate checks the generator in the Native preparation and both WPF
C# passes. The detached view writes back to a generated property, updates a
typed expression, and invokes a generated command. The app output contains
the app and its explicit Toolkit runtime dependency.

When you explicitly select Roslyn 4.8, the test also selects the
Roslyn 4.8 analyzer API so the SDK chooses Toolkit's compatible Roslyn 4.3
asset. Alpha.82 passed this check on desktop MSBuild 17.8.43 and 18.12.3 with
SDK 8.0.100 and Csc 4.8.

### When a C# edit rebuilds typed XAML

If your views use a model library through a normal `ProjectReference`, the
WPF project sees the library's reference assembly. A method-body edit in
the library can change what the running app does while letting Native reuse
the prepared XAML. Keep a model's source generator in the project that
declares the model so its generated public properties appear in that
reference assembly.

A body edit inside the WPF project can affect its bindings. In a test with
SDK 8.0.100, a generator read a method's string literal to choose the name
of a public property. Changing the literal removed `OldLabel`, and Native
reported `TX0215` on the XAML that still used it. The WPF project's own
reference assembly still described the previous build at that point.

With the same generator in a referenced model project, changing an unrelated
method produced a new model DLL and the running view saw the new value.
Native skipped preparation. Changing the literal that named the generated
property updated the model's reference assembly and produced the same XAML
error.

## Benchmark WPF builds

Run [Measure-WpfBuild.ps1](../eng/Measure-WpfBuild.ps1) against an archive
verified by the Native package tests. Use a fresh scratch folder. The script
records clean builds, single-view XAML edits, no-op builds, and an unrelated C#
method-body edit for stock WPF and Typed XAML. Its default sizes are 10, 100, and 500 views. Restore is outside
the timed interval. The script checks the restored archive against the verified
package hash before measuring. After the timed builds, it verifies that the edited
view contains the new value and that the no-op build reused that publication.
For the C# edit, it checks that each app assembly changed and records whether
Native reused its XAML publication. The output includes raw timings, medians,
and the SDK and package used for the run.

To vary the C# workload independently of view count, add
`-ViewCounts 500 -ExtraSourceFiles 2500`. This adds 2,500 model files to each
project before restore. The default adds none. Compare the same file count,
SDK and view count across packages.

To isolate the effect of compiler reuse, run the same script with a verified
worker-enabled package and a fresh output directory.

```powershell
./eng/Measure-WpfBuild.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run "reuse") -CompilerReuse -ViewCounts 10,500 -Repetitions 5 -SdkVersion 10.0.405
```

Use `-AutomaticCompilerReuse` in place of `-CompilerReuse` to compare the
default setting against explicit `false` in a fixture with peer generators
disabled. For the 3.9 SDK case, use `-AutomaticSdkCompilerReuse` instead.
Each view reads `Contract.Loan.Type.FullName` through a member supplied by
the SDK's JSON generator. Both runs keep generators enabled. Run automatic
reuse comparisons outside CI.

### Edit one of 200 views

To compare an ordinary edit against stock WPF, use two equivalent projects
in one MSBuild host. Run this once per package with a fresh output directory.

~~~powershell
./eng/Measure-WpfBuild.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'stock') -ViewCounts 200 -AutomaticCompilerReuse -SharedCSharp -AgainstStock -Repetitions 8
~~~

The stock project has no Typed XAML package. The other project uses the
default compiler reuse policy. The script checks both edited values, worker
identity and repeatable assembly hashes within each project. Each block
of four pairs balances which project builds first for both edited values.
Use a multiple of four repetitions.

On Windows x64 with SDK 10.0.405, each project had 200 views with two
one-way bindings per view. Each edit changed a literal `Tag` on one view.
Both projects exercised the WPF local-type pass and requested shared C#
compilation. The fixture needs no peer-generated members. We ran 3.9,
an earlier 3.10 build and the final 3.10 build, then reversed the order.
Each run discarded two warm-up pairs and measured eight pairs. The table
shows medians for each phase and the separately timed whole build.

| Project | Edits | Typed XAML preparation | WPF markup | C# compilation | Whole build |
| --- | ---: | ---: | ---: | ---: | ---: |
| Stock WPF | 48 | — | 344 ms | 262 ms | 808 ms |
| 3.9 | 16 | 215 ms | 461 ms | 436 ms | 1,370 ms |
| 3.10 before the build changes | 16 | 163 ms | 452 ms | 437 ms | 1,284 ms |
| 3.10 | 16 | 156 ms | 406 ms | 377 ms | 1,184 ms |

The final build took 13.5% less time than 3.9. It still needed about
376 ms more than stock WPF. Preparing XAML accounts for some of that gap.
WPF also processes the rewritten markup and C# compiles the generated
binding code. These timings describe a warm edit in a retained MSBuild
host. Visual Studio's desktop MSBuild uses a different temporary assembly
path.

### Command-line builds of 200 views

Running `Measure-WpfBuild.ps1` with `-ViewCounts 200 -Repetitions 2`
starts a new `dotnet build` process with build servers disabled for each
measurement. We ran each package twice in opposite orders, for four
samples per typed project and eight stock samples per case. The medians
exclude restore and the separate clean command.

| Operation | Stock WPF | 3.9 | 3.10 |
| --- | ---: | ---: | ---: |
| Build after clean | 3,612 ms | 6,140 ms | 5,902 ms |
| Edit one XAML view | 3,609 ms | 5,661 ms | 5,443 ms |
| Edit an unrelated C# method | 3,565 ms | 5,770 ms | 5,550 ms |
| No change immediately after the XAML edit | 585 ms | 736 ms | 788 ms |

The no-change difference did not repeat. In a separate run on the
same projects after the C# edit, we rotated all six build orders four
times. Across 24 unchanged builds per configuration, the medians were
1,040 ms for stock WPF, 1,350 ms for 3.9 and 1,296 ms for 3.10.
Assembly and publication timestamps stayed unchanged. Logs before
and after the run confirmed that MSBuild skipped C# compilation.
The stock baseline also shifted substantially between runs, so these
results do not establish a consistent change in no-op performance.

### Edit with an outstanding warning

Add `-WithPageWarning` to a compiler reuse run with at least three
views to keep `TX0246` in the first view while editing another one.
Use the same flags on 3.9 and 3.10. Compare both the number of regenerated
pages and end-to-end build time. `-CheckBindingReports` also moves the
warning page and verifies all `TX0241` source spans after reuse.

For example, this run keeps one pending-edit warning in `View0001.xaml`
and changes `View0100.xaml` on every build.

~~~powershell
./eng/Measure-WpfBuild.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'warning') -ViewCounts 200 -AutomaticCompilerReuse -SharedCSharp -WithPageWarning -Repetitions 4
~~~

On Windows x64 with SDK 10.0.405, two runs of each local package in
opposite orders gave these medians. Each run excluded the first pair,
then alternated fresh and reused compiler processes for four pairs.
The script checked the page counts, one warning at the original page
and consistent output assemblies for each edited value.

| Compiler process | 3.9 preparation | 3.10 preparation | 3.9 whole build | 3.10 whole build |
| --- | ---: | ---: | ---: | ---: |
| Fresh | 1,093 ms | 849 ms | 2,174 ms | 1,855 ms |
| Reused | 353 ms | 170 ms | 1,467 ms | 1,166 ms |

Version 3.9 regenerated all 200 pages. Version 3.10 retained 198 and
regenerated the edited page and the page with the warning. With a reused
compiler, the median preparation time fell by 52% and the whole build
took 20.5% less time. Both run orders showed the improvement. WPF markup
compilation and C# compilation still account for most of the elapsed time.

Each mode uses one MSBuild host and submits separate incremental WPF builds
with shared C# compilation disabled by default. Add `-SharedCSharp` to
request Roslyn's compiler server for both legs. This does not change the
Typed XAML worker setting. A request can fall back to standalone compilation.
Use the same setting for both packages in a comparison.

The benchmark primes the project and excludes the first pair. Each pair
alternates the order of fresh and reused processes. It checks worker identity
and compares assembly hashes for both versions of the edited page. The report
separates Native preparation, WPF markup tasks, C# compiler tasks and elapsed
build time. The C# figure includes generators and temporary WPF compilations.
Task totals can overlap and exclude time outside those tasks. Elapsed time
excludes starting the MSBuild host. Use up to 31 measured pairs to stay
within a single worker lifetime.

In a local .NET SDK 10.0.405 run with 200 typed WPF views, five measured
pairs of single-view edits in one MSBuild node produced identical assemblies
for each page version. With peer generators disabled in both cases, median
Native preparation fell from 894 ms with explicit `false` to 145 ms with
automatic reuse. Median build time went from 4.06 s to 3.47 s. These numbers
do not apply to separate CLI invocations or builds that run peer generators.

With the SDK JSON generator enabled, a local 3.9.0 package produced the
following medians for a single changed page in 200 views. Run the command
below for each SDK with a separate output directory.

```powershell
./eng/Measure-WpfBuild.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run "sdk10") -AutomaticSdkCompilerReuse -SharedCSharp -ViewCounts 200 -Repetitions 6 -SdkVersion 10.0.405
```

| SDK | Fresh preparation | Automatic preparation | Fresh build | Automatic build |
| --- | ---: | ---: | ---: | ---: |
| 10.0.405 | 1,275 ms | 493 ms | 2.48 s | 1.74 s |
| 11.0.101 | 1,146 ms | 531 ms | 2.34 s | 1.80 s |

Both sides used the same 3.9 compiler and requested shared C# compilation.
The fresh side set `TypedXamlReuseCompilerProcess=false`. Automatic reuse
reduced preparation time in all six pairs per SDK. Total build time fell
in six pairs on SDK 10 and five on SDK 11. In the remaining SDK 11 pair,
the C# tasks took 2.68 s with reuse and 0.56 s with fresh preparation.
These results cover edits in one MSBuild process.

In a separate SDK 10.0.405 comparison, both packages used their default
reuse settings. The same 200 views referenced the generated JSON context.
We alternated the published 3.8.0 package and local 3.9.0 package over
six pairs of MSBuild hosts, requested shared C# compilation and took the
median of each host's medians.

| Build in an existing host | 3.8 preparation | 3.9 preparation | 3.8 elapsed | 3.9 elapsed |
| --- | ---: | ---: | ---: | ---: |
| Edit one XAML page | 1,356 ms | 578 ms | 2.74 s | 2.11 s |
| No changes | 33 ms | 41 ms | 318 ms | 320 ms |

Each editing host alternated two versions of one page, warming up twice
before four timed builds. All six pairs favored 3.9 for edits. Separate
hosts ran four warmups and 16 unchanged builds each. No unchanged build
ran C# compilation or rewrote the assembly or XAML publication. Preparation
now checks generator and dependency contents even when file sizes and
timestamps match. The unchanged-build test did not time hashing separately.

In the 1.8 compiler, XAML parsing and root type resolution
can overlap generator discovery on multicore systems. All generators still
receive the augmented compilation. Discovery loads generators in the same
order, and no new process reuse is enabled for projects with generators.

In 12 alternating pairs on the same .NET 11 Checkout input snapshot with
MVVM Toolkit 8.4.2 and SDK generators enabled, 50 of 51 pages were reused.
Median time for context preparation and discovery fell from 143 to 102 ms.
Median compiler process time went from 1,397 to 1,357 ms. Prepared markup,
generated C# and output manifests matched after normalizing staging paths.
These are fresh compiler processes, excluding WPF markup compilation and
the two C# builds. To check generated property invalidation, run the
desktop build test with `-IncludeToolkitPeer`. It renames the backing field,
checks for stale bindings and expressions, then rebuilds the corrected view
and exercises writeback and a command.

In a separate fresh-process comparison against the pre-1.7 compiler, normal
SDK generators stayed enabled and 199 of 200 views were reused. Median
managed preparation was essentially flat at 1.10 s in eight alternating pairs.
Adding 500 verified 24 KiB additional files to that fixture reduced median
input read time from 142 to 110 ms with parallel verification. Total managed
preparation for the larger fixture went from 1.62 s to 1.54 s.

The [performance comparison](BindingComparison.md#performance-measurements) reports three alternating
runs with build servers disabled. Both benchmarks use the selected SDK's
target framework. To measure warm edits separately, reuse the restored
fixtures, enable build servers and keep the same artifact paths and build
configuration. Change one page's `Tag`, build, then build again without
changing any source. Discard the warm-up round and alternate project order.

Run [Measure-WpfBindings.ps1](../eng/Measure-WpfBindings.ps1) with the same
kind of verified package receipt and a fresh output folder. The default
mode builds two BAML views with the same recycling DataGrid and 10,000-row
model. The fixture verifies the stock path and compiled accessor,
then runs three warm-up pairs followed by the requested measured pairs.
The first grid alternates throughout, and the receipt records the warm-up
count and every measured sample. The scrolling workload
drives WPF's virtualizing panel through 100 offsets and checks each target's
bound value. The update workload increments every row, drains layout and
binding work, and verifies the final visible value. The detached grids preserve
keyboard focus and the output records every sample.

Use `-ConditionalExpressions` to measure direct expressions with
inactive, active and changing conditions. Repeat in fresh directories
with `-ActiveBranches` on 3.10 and `-StockMultiBinding` for the WPF
comparison. The four text targets cover a conditional, AND, OR and a
nested conditional. Each run verifies displayed values, the binding
engine and source reads before reporting timings. WPF caches the other
inputs when one child binding changes. Use multiples of 12 repetitions
for balanced ordering. Check the always-active case for the cost of
tracking a guard.

For a grid with eight editable sums, add `-Summaries -RowCount 250000 -Repetitions 6`
instead. The fixture updates one quantity or 64 scattered quantities
and drains the dispatcher per batch. It checks all eight visible totals
and counts reads of the seven other columns.

For the large-data checks, run the matching optional Controls package
against the same core archive. Each output folder must be new.

~~~powershell
$controls = Join-Path $run 'controls'
./eng/Test-Controls.ps1 -VerificationRoot $verified -OutputRoot $controls
./eng/Measure-PagedGrid.ps1 -VerificationRoot $verified -ControlsRoot $controls -OutputRoot (Join-Path $run 'paging') -RowCount 1000000 -Repetitions 6 -Jumps 24
dotnet "$controls/snapshots/bin/LatestSnapshotSmoke/release/LatestSnapshotSmoke.dll" --measure
~~~

The grid benchmark creates its own SQLite file. It checks a one-page
cache first, then compares an eagerly loaded list to a six-page cache
in alternating processes. Both grids virtualize their UI. Repeat with
`-WpfBindings` in a fresh folder to isolate paging from direct cells.
The snapshot run verifies paired values and a trigger, then measures
dispatcher delivery under paced and bursty input. Run timings away from
builds and interactive workloads. See [performance measurements](BindingComparison.md).

After `Test-WpfMigrationTool.ps1`, run the installed command against a
small app with a scenario that must pass and three that must fail.
The check also reads a disabled button's capture with `dotnet typed-xaml explain`.
Pass the migration script's output directory as `$toolRoot`.

~~~powershell
./eng/Test-BindingVerify.ps1 -VerificationRoot $verified -ToolRoot $toolRoot -OutputRoot (Join-Path $run 'verify')
~~~

For the [2.4 comparison](BindingComparison.md#collections-in-24), add
`-Collections -RowCount 100000 -Repetitions 3` to `Measure-WpfBindings.ps1`.
Repeat at 10,000 rows with a fresh output folder for each package and size.
The extra search workload uses a manual WPF view on older packages.
For the 2.4 review, use nine repetitions. Each search sample includes
`Milliseconds` for three changes through layout and a separate
`PredicateMilliseconds` for one replay of the initial filter over all
rows. The replay runs outside the end-to-end timer. Compare each
package with its own stock result to spot changes in machine load.
The 2.4 thumbnail workload uses hidden, non-activating WPF hosts so that
recycling, loading and unloading run normally. For the build comparison
add `-ViewCounts 500 -Repetitions 3 -AutomaticCompilerReuse` to
`Measure-WpfBuild.ps1`.

Run from the repository root in PowerShell 7 on Windows. These commands
use SDK 10.0.405 and the .NET 10 Desktop Runtime for the benchmarks.
Some package verification fixtures also need the .NET 8 Desktop Runtime.
Verification creates the archive and receipt used for both benchmarks.

~~~powershell
git submodule update --init --recursive
$run = Join-Path ([IO.Path]::GetTempPath()) ("typed-xaml-benchmark-" + [Guid]::NewGuid().ToString("N"))
$verified = Join-Path $run "verified"
./eng/Test-Native.ps1 -OutputRoot $verified
./eng/Measure-WpfBuild.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run "build") -SdkVersion 10.0.405
./eng/Measure-WpfBindings.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run "runtime") -SdkVersion 10.0.405
~~~

For a local edit, Native can reuse [unchanged pages](NativePublication.md#reuse-after-editing-a-view).
Peer generators still run so a change to another view's generated members
invalidates the relevant compilation context. WPF still owns markup and
C# compilation. The temporary assembly task includes the first C# pass,
so adding the task times together would count that pass twice.
The temporary compilation skips the Typed XAML analyzer bundle and
keeps peer generators such as MVVM Toolkit. The final compilation still
loads the bundle for project diagnostics.

An unused same-assembly XML namespace can trigger a temporary assembly.
Native drops an unused implicit `local` declaration after lowering compact
views. Authored declarations stay in place. Event mapping must prove the
handler against the imports that survive in WPF's generated C#. Run
`eng/Test-NativeCSharpLines.ps1` when changing those imports.

Expression bindings share one generated converter implementation per
project. Each binding still owns its evaluator and converter instance.
Incremental builds include the helper while any page needs it, including
pages reused from the previous build.

When `TypedXamlValidateBindings` is enabled, ordinary binding checks reuse the
authored view parsed during binding preparation, after peer generators run.
This lets compact views resolve a generated model by its short name. Event source
mapping skips the Roslyn proof for pages with no potential hookup. Root and
named controls with possible handler names still receive diagnostics, even
when the handler is missing.

Native uses up to four workers for batches of at least 128 independent
files. This includes writing candidate files, installing immutable objects
and reading WPF-generated C# files. The publishing thread retains manifest
order and commits only after validation.

Native uses up to eight workers for page preparation and event mapping
when the batch contains at least 256 pages and the process sees at least
16 logical processors. In 1.3, the same limit applies to file batches such
as input hashing and output verification. Smaller batches retain the previous
limits. [Incremental build measurements](BindingComparison.md#incremental-builds-after-tuning-file-processing)

In a 500-view replay with one edited page, the 0.8.0
candidate shared verified XAML inputs and reduced read operations from
3,347 on 0.7.0 to 2,347. Both versions reused 499 pages and produced identical
outputs for the changed view. That count covers one compiler process,
excluding MSBuild and WPF.

[Historical benchmark notes](https://github.com/rosapanter98/typed-xaml-wpf/blob/v0.7.0/docs/NativeDevelopment.md#benchmark-wpf-builds)
cover earlier compiler versions and experiments.

### Measure direct cells and triggers

To repeat the [3.6 comparison](BindingComparison.md#direct-cells-and-triggers-in-36),
use a local package verified with [Test-Native.ps1](../eng/Test-Native.ps1).
Here `$run` is a fresh output directory and `$verified` contains the receipt.

~~~powershell
./eng/Measure-WpfBindings.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'direct-templates') -DirectTemplates -RowCount 250000 -Repetitions 12
~~~

The [3.10 comparison](BindingComparison.md#templates-and-read-only-grids-in-310)
used eight pairs per workload. With `$verified` pointing to a verified
3.10 package, run both commands below in a fresh directory to compare
the standard direct cells with the optional renderer. The
`-DirectRenderCells` switch includes `-DirectTemplates`. Each run also
measures stock WPF.

~~~powershell
./eng/Measure-WpfBindings.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'direct') -DirectTemplates -RowCount 250000 -Repetitions 8
./eng/Measure-WpfBindings.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'render') -DirectRenderCells -RowCount 250000 -Repetitions 8
~~~

This mode builds separate stock and direct BAML views. Each pair exercises
one column in a detached, recycling DataGrid. Before timing, the fixture
checks the binding or trigger type and the output at every scroll position.
The dotted workload uses 31 distinct initial names. `TwoLabels` repeats that
column with two alternating names while keeping every row and customer
distinct. Before warm-up, the fixture changes and restores one customer
at a time and checks every visible cell. This catches a listener attached
to the wrong customer even when the names match.
The trigger workloads mix matching and nonmatching conditions.
All measurements include layout and dispatcher processing.

- **Scrolling** visits 100 positions across the entire collection.
- **Updating** notifies every realized row at the last position 51 times.
  A dotted update changes the leaf property. `Status` alternates enum values.
  `Amount` changes a decimal formatted with `N2`. The odd number of sweeps
  exposes stale cells when the fixture checks the final values.
- **Repeated notifications** use the same decimal column in `SameAmount`.
  Scrolling still visits distinct prices. During updates the price stays
  constant, so the fixture checks the getter count for each visible row.
- **Distinct values** use `UniqueAmount` to change every visible price to a
  new number each sweep. `Date` alternates dates formatted as `yyyy-MM-dd`.
- **Cards** exercise recycling a two-label template. The result records
  whether the compiler generated a visual tree. This measures warm recycling.
- **Drawing** in `DrawAmount` includes clearing and rendering a WPF bitmap
  in each update. The fixture checks that price pixels changed. This includes
  software rasterization and excludes display composition and monitor latency.

Each workload discards seven warm-up pairs. An even number of measured
pairs balances which implementation goes first. Use a multiple of four
to balance order against the initial values as well. Each block starts
with stock first, then direct first twice, then stock first again.
`result.json` includes the package hash, runtime, per-run timings,
current-thread managed allocations and medians. `NotificationAllocatedBytes`
counts the subset of `UpdateAllocatedBytes` spent in setters and synchronous
notifications before each layout and dispatcher pass. `MaximumRealizedRows` is
the largest final viewport across pairs. Compare runs on a quiet
machine. These measurements exclude window composition, input and editing.

### Measure peer source generators

The WPF peer smoke binds to properties and commands generated by ReactiveUI
and CommunityToolkit.Mvvm in the same view. It forces WPF's temporary
assembly pass and checks that Native preparation runs once in the owning
project. The detached view verifies live updates and command invocation.

With `0.2.0-alpha.82`, a diagnostic-only fixture analyzer emitted one
warning on the same authored identifier in each C# pass. The Native replay
included the analyzer in its inputs and emitted zero copies of that warning.
The analyzer assembly stayed out of the WPF app output.

~~~powershell
./eng/Test-NativeReactiveUiPeer.ps1 -VerificationRoot $verified -OutputRoot $peerRun -CompareCompilerTimings
./eng/Test-NativePrismCommand.ps1 -VerificationRoot $verified -OutputRoot $prismRun -CompareCompilerTimings
~~~

The optional timing reports pair matching generator types from a Native replay
with the actual temporary and final C# compile reports. Use a separate output
directory for each run. The ReactiveUI fixture also includes the custom
configuration generator in its timing report. The Prism fixture measures the
generator package that provides its `[DelegateCommand]` member.

The Native replay preserves the active publication and sums generator execution
time if preparation reruns the driver. C# totals include Typed XAML's own
generator and use the inputs for each compile pass. The timings below used
Roslyn 5.12 in the Native host and Roslyn 5.9 in Csc.

These medians are in milliseconds across three runs on SDK 10.0.405 with
TypedXaml.Wpf 0.2.0-alpha.72, ReactiveUI 26.0.1, ReactiveUI.SourceGenerators
4.2.0, and MVVM Toolkit 8.4.2. Each build ran Native preparation once in the
owning project and compiled one WPF temporary project. The detached view
passed in all three runs.

| Generator | Native replay | Temporary C# compile | Final C# compile |
| --- | ---: | ---: | ---: |
| ReactiveUI `BindingGenerator` | 83.3 | 73 | 73 |
| ReactiveUI `ReactiveGenerator` | 3.0 | 4 | 4 |
| ReactiveUI `ReactiveCommandGenerator` | 7.3 | 9 | 9 |
| MVVM Toolkit `ObservablePropertyGenerator` | 73.9 | 50 | 49 |
| MVVM Toolkit `RelayCommandGenerator` | 13.9 | 8 | 8 |

The full Native generator driver took a median of 559 ms in the replay.
The managed peer phase took 566 ms, including driver setup and diagnostic
handling. These measurements cover the generator phases in this fixture.

A separate run with TypedXaml.Wpf 0.2.1-alpha.126 and SDK 10.0.405 measured
two more generators. These are single observations, in milliseconds.

| Generator | Native replay | Temporary C# pass | Final C# pass |
| --- | ---: | ---: | ---: |
| Prism `DelegateCommandGenerator` | 74.4 | 55 | 46 |
| Fixture generator reading analyzer configuration | 9.4 | 6 | 5 |

## Run the real-app release gate

Run [Test-NativeDodbmsPilot.ps1](../eng/Test-NativeDodbmsPilot.ps1) from a
machine with access to the DODBMS repository before qualifying a release.
Use the package verification directory and a fresh scratch directory.

~~~powershell
./eng/Test-NativeDodbmsPilot.ps1 -DodbmsRepository $dodbms -VerificationRoot $verified -OutputRoot $pilot
~~~

The script exports the tracked Docking Sandbox and its project references at
the source revision. It builds the app with stock WPF and with the verified
package. Both runtime probes check the edited window title, a Toolkit command,
an application-merged resource, and a binding in an inferred inline item
template. Each probe uses its own layout file and checks that the window stays
hidden and inactive. The Native run checks the app output and `.deps.json` for
Typed XAML tooling. The no-op Native build retains the publication created by
the edit.

### 1.8 development result

On SDK 10.0.405 the local 1.8.0 package passed the five-project Docking
Sandbox pilot at revision `8e4e5ce77`. The hidden window loaded the merged
brush and the inferred item template. The generated Toolkit command changed
the docking workspace and restored it. Editing the window title produced new
output. The unchanged build retained it. No Typed XAML tooling DLLs or
tooling runtime dependencies reached the app.

| Pilot run, seconds | Clean build | One XAML edit | No changes |
| --- | ---: | ---: | ---: |
| Stock WPF, first run | 12.13 | 4.06 | 1.30 |
| Typed XAML 1.8, first run | 20.49 | 6.75 | 1.55 |
| Stock WPF, second run | 18.96 | 6.66 | 2.13 |
| Typed XAML 1.8, second run | 21.29 | 9.77 | 2.37 |

Stock WPF ran first and finished faster in both runs. The IDE tests overlapped
the first typed build and finished before the second run. Times varied with
machine load. The [rotating comparison](BindingComparison.md#upgrading-from-150-to-18)
provides repeated measurements on a separate 500-view project.

### Earlier pilots

The pilot passed with `0.2.0-alpha.82` on SDK `10.0.405` at DODBMS revision
`26db5e167`. The table shows elapsed seconds from one build per step, with stock
WPF run first. Restore and MSBuild Clean run outside the timed steps.

| DODBMS Docking Sandbox | Clean | One XAML edit | No-op |
| --- | ---: | ---: | ---: |
| Stock WPF | 14.17 | 4.74 | 2.05 |
| Typed XAML | 14.26 | 6.49 | 1.43 |

The same pilot passed with `0.2.0-alpha.86`. Its window stores two injected
dependencies in private fields before calling `InitializeComponent()`. Native
verified the brush in the application's merged dictionary at build time. The
running app loaded the brush and shipped zero Typed XAML runtime assemblies.

An earlier traced title edit ran Native preparation once in the Sandbox
project. WPF ran the temporary project compilation and the final C#
compilation with CommunityToolkit.Mvvm available to both. The temporary
project ran zero Native preparations in that build.

A separate pilot on SDK 10.0.405 built 17 projects containing 118 XAML files
with `0.2.1-alpha.134`. Two projects opted in with one typed view each. Two
detached app heads loaded the shared control, observed changes to a dependency
property on its inherited data context, and wrote an edit back to the source.
The typed head also invoked a Toolkit-generated command. The stock head and a
shared library received the transitive NuGet reference and produced no Native
output. Both heads shipped zero Typed XAML runtime assemblies.

| Two-head pilot | Clean | Shared XAML edit | No-op |
| --- | ---: | ---: | ---: |
| Stock WPF | 41.47 s | 42.17 s | 1.76 s |
| Typed XAML | 50.96 s | 40.76 s | 1.97 s |

Each cell is one observation under uncontrolled machine load. The no-op kept
the previous Native output in both opted-in projects.

## Build and publish the documentation site

Browse the [before-and-after gallery](https://rosapanter98.github.io/typed-xaml-wpf/) for the published examples.

Windows CI builds the gallery’s stock WPF and Typed XAML snippets with the
.NET 8 SDK. It checks the copyable line counts, the displayed `TX0215`
diagnostic, and a successful build after correcting the typo. It loads the
stock and typed views offscreen and compares layout, expression updates,
DataGrid cells, resource identity, and visibility.

~~~powershell
./eng/Test-ExamplesGallery.ps1 -VerificationRoot $verified -OutputRoot $galleryCheck
~~~

To preview the gallery and the consumer guides, use Node.js 24 from the repository
root. Choose an output directory that does not exist yet.

```powershell
npm ci --prefix docs/site --ignore-scripts
node docs/site/build.mjs . artifacts/docs-site
```

Open the generated `artifacts/docs-site/index.html`. The build renders the
existing Markdown and checks local page links and section references.
Edit [the syntax index](README.md) once to update both `syntax.html` and
`llms.txt`. The latter uses absolute links to the source files on GitHub.
The build also lists all guide pages and the gallery in `sitemap.xml`.

In **Settings → Pages**, set **Source** to **GitHub Actions**. After Pages is
enabled, changes to the documentation on `main` deploy automatically. You can
also run **Documentation site** from `main` in the Actions tab. A successful
deployment reports the URL in the `github-pages` environment.
[GitHub Pages workflow guide](https://docs.github.com/en/pages/getting-started-with-github-pages/using-custom-workflows-with-github-pages)

## Release a version

Keep development on short-lived branches and merge tested changes to `main`.
The package version is set in `Directory.Build.props`. Tag the exact release
commit with that version, for example `v0.1.0`.

Run `pwsh ./eng/Get-TypedXamlReleaseSources.ps1` to check that the package and
shared compiler checkouts are clean and the shared compiler matches the pin
in the package commit. The publish workflow uses the same preflight before
building the candidate and verifying its symbols.

The shared compiler fork carries the WPF changes under `typed-xaml-support`.
Use the `CompilerRevision` returned by the preflight for the release record.
The 3.6.0 checkout pins `f1583fc`, which adds support for global
CLR namespace assembly references and normalizes conditional property element URIs.

Set up [NuGet Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing)
for the personal NuGet account that will own the packages.

| Policy field | Value |
| --- | --- |
| Repository owner | `rosapanter98` |
| Repository | `typed-xaml-wpf` |
| Workflow file | `publish-nuget.yml` |
| Environment | Leave empty |
| Package patterns | `TypedXaml.Wpf`, `TypedXaml.Wpf.Controls` and `TypedXaml.Wpf.Tool`, one per line |
| Scope | Push new packages and package versions |

Set the GitHub Actions repository variable `NUGET_USER` to that account's
NuGet.org profile name. The workflow exchanges its GitHub identity for a
short-lived publishing key.

The [controls package](Controls.md) is published with each release. Add the exact package ID `TypedXaml.Wpf.Controls` on its own line in the publisher policy, or pass `include-controls=false` to leave it out. With publishing disabled this option only verifies and uploads the archive to the run. Verification checks the controls dependency and runs the gallery on a private desktop. Equipment Checkout then restores both verified archives and exercises the optional forms workspace. The default build must still contain zero Typed XAML runtime assemblies. To run the same check locally, pass the output of `Test-Controls.ps1` as `-ControlsRoot` to `Test-EquipmentCheckoutPackage.ps1`. Each publish job checks the downloaded archive hash before signing in.

The library, CLI and controls have separate publish jobs. If one fails, choose **Re-run failed jobs** on the same run. A job succeeds without pushing if nuget.org already serves the same files, and fails if the published files differ.

For a hosted dry run, set `$candidateBranch` to a pushed branch or tag.
Run both workflows on the same commit. The publication workflow checks
its own nine jobs. Confirm the separate live editor run before tagging.

```powershell
gh workflow run publish-nuget.yml --repo rosapanter98/typed-xaml-wpf --ref $candidateBranch -f publish=false -f publish-vsix=false -f include-controls=true
gh workflow run windows-ci.yml --repo rosapanter98/typed-xaml-wpf --ref $candidateBranch -f full-matrix=true -f live-editor=both
```

Before tagging 3.10, check that the dry run and Windows CI both passed on
the exact release commit. Confirm both Visual Studio 2022 and 2026 passed
the migration preview. The 2026 job also checks Cancel, Apply and one Undo,
the model picker, the **Add missing enum cases** action, the Watch
preview and navigation from both kinds of diagnostic capture to their
XAML source.
The dry run builds the selected commit and its pinned compiler with Git line
endings and produces the package and symbols for review.

For 3.10.0, rehearse the stable version on the integrated commit with
`publish=false`, `publish-vsix=false` and `include-controls=true`. Once the
core package passes verification, migration, VSIX, samples, installed
consumers, desktop checks, compatibility, reproduction and ARM64 can run in
parallel. Publication requires success from all nine jobs, including the core build.
The compatibility job checks the exact package hash,
upgrades a .NET 10 WPF app from 1.5.0, 2.10.2, 3.0.0, 3.3.0, 3.5.0, 3.6.0, 3.7.0, 3.8.0 and 3.9.0 and rolls back
each time without clearing `bin` or `obj`. It also checks 34 consecutive
Toolkit edits across compiler retirement. These checks block publication.
A publishing run checks all selected NuGet IDs for conflicting contents
before uploading the first package. Each job rechecks its own package on retry.

The release gate matches portable PDBs to the packaged WPF generator, binding
engine, shared compiler,
Native compiler host, MSBuild tasks, and design-time schema. It verifies that
Source Link points to the two recorded commits and checks a representative
authored source checksum per DLL against its Git blob. It also verifies
normalized debug paths and byte equality for the DLLs shared by the analyzer
and Native compiler.

The package build maps generated files to a stable virtual path and uses the
release commit timestamp for both archives. A separate Windows job packs the
same pinned sources at a different checkout path with the exact producer SDK
and timestamp. Both rebuilt SHA-256 hashes must match the original package and
symbols before publishing.

The release workflow builds real .NET 10 and 11 WPF consumers on their matching SDKs.
It also checks desktop MSBuild signing and a detached SDK-style .NET Framework 4.8.1
view with a typed binding and guarded async command. Some legacy fixtures still use
SDK 8.0.100 to check older build and editor behavior.
The ARM64 job uploads its package hash, SDK, and single-file runtime result in
the `typed-xaml-arm64-<attempt>` artifact.

The release workflow also installs the matching migration tool, builds and runs
a migrated WPF project against the verified archive, and runs the same project
again after ejection on the .NET 10 SDK. It checks that the ejected app builds
without the package and starts with the expected binding behavior. A separate
job builds the Quick Actions VSIX, checks its manifest version against the
verified package and runs the headless workspace and design-time MSBuild checks.
Download the tool from `typed-xaml-wpf-tooling-<attempt>` and the development
extension from `typed-xaml-wpf-vsix-<attempt>`. See [migration and ejection](Migration.md).

Use a tag matching `Directory.Build.props` on `main` for stable versions.
Prerelease tags may also point to a commit on `v3`. Set `$releaseTag` to
the matching tag. For a stable release with all three packages and the
Marketplace extension, use the command below. For a prerelease, set
`publish-vsix=false` to keep the extension on the GitHub prerelease.

```powershell
gh workflow run publish-nuget.yml --repo rosapanter98/typed-xaml-wpf --ref $releaseTag -f publish=true -f include-controls=true -f publish-vsix=true
```

To retry a stable release after fixing its test or publishing scripts, keep
the tag in place. Run from `main` with the full 40-character tagged commit
in `retry-tag-commit`. That commit must be an ancestor of the workflow commit.
Run symbol recovery separately. The [retry check](../.github/workflows/publish-nuget.yml)
allows changes only in these paths.

- `.github/workflows/**` and `docs/site/**`
- `eng/Assert-TypedXamlReleaseTag.ps1` and `eng/Publish-TypedXaml*.ps1`
- `eng/Test-NativeAtomicPublication.ps1`, `eng/Test-NativeUpgrade.ps1`,
  `eng/Test-NativeToolkitReuse.ps1` and `eng/Test-VisualStudioLive.ps1`
- `tests/ControlsSmoke/StateChecks.cs`
- `tests/VisualStudioLiveSmoke/Host/Program.cs`,
  `tests/VisualStudioLiveSmoke/Host/DesignerScenario.cs` and
  `tests/VisualStudioLiveSmoke/Observer/DiagnosticsObserver.cs`

The workflow builds and reproduces the original tagged source. The consumer
job runs the upgrade and Toolkit reuse scripts from the workflow commit
against the verified package from the tag, checking its hash first. All
release checks still apply. A separate Windows CI run tests its selected
ref and cannot publish packages.

Before publishing, the workflow checks that the public tag still points to
the verified commit. It publishes the library, CLI tool, and library symbols
to NuGet.org. The GitHub release receives the verified library archives and
`TypedXaml.Wpf.VisualStudio.vsix`.

Use **Re-run failed jobs** or `gh run rerun <run-id> --failed` if a later job fails.
The verified artifacts must still be available. NuGet jobs request fresh
publishing keys when they rerun.

Create a draft GitHub release for the tag to supply your own release notes.
The workflow preserves an existing release's notes and draft state. If no
release exists, it uses the matching `## [version]` changelog entry when
available and otherwise asks GitHub to generate notes. Clone release tags with
`--recurse-submodules` to fetch the pinned compiler.
