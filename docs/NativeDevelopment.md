# Build and test Typed XAML for WPF

To add the published package to an app, start with the [NuGet quickstart](Quickstart.md).
To try a compiler change, [build a local package](#try-a-locally-built-package).
For a slow or stale build, check [what changed](#see-why-a-build-regenerated-pages)
before cleaning the project.

Maintainers can [verify the package](#run-regression-tests),
[benchmark edits](#benchmark-wpf-builds) or [rehearse a release](#release-a-version).

## Tested compatibility

Use Windows and PowerShell 7 for the repository scripts. The repository's
`global.json` selects a stable .NET 10 SDK. CI uses 10.0.4xx. Consumer
tests select their own SDKs and require the corresponding Windows Desktop
runtimes. Check the tools available in your shell with `dotnet --list-sdks`
and `dotnet --list-runtimes`.

| What you want to test | Toolchain and scope |
| --- | --- |
| New C# WPF project | The package [quickstart test](../eng/Test-NativeQuickstart.ps1) supports .NET 10 and 11 SDKs. Equipment Checkout requires .NET 11. |
| .NET Framework | The SDK-style 4.8.1 fixture checks typed bindings and a guarded async command with desktop MSBuild. The Native compiler itself needs a .NET 8 or newer runtime. |
| Earlier SDKs | Selected .NET 8 and 9 fixtures cover compatibility. They do not run the complete current test suite. |
| Windows ARM64 | CI passes the same verified managed package to an ARM64 host for .NET 10 preparation and a detached single-file smoke test. |
| Editor and Designer | [Live checks](#verify-diagnostics-in-the-live-visual-studio-editor) exercise Visual Studio 2026 and 2022 separately. The optional VSIX is independent of the compiler package. |

<a id="try-the-02-development-build"></a>

## Try a locally built package

Run these commands at the repository root in PowerShell 7 on Windows.
They initialize the pinned compiler submodule and pack the library into a
new local feed. A unique preview version avoids picking up an older copy
from the NuGet cache. Use [full verification](#run-regression-tests)
before running consumer checks.

~~~powershell
git submodule update --init --recursive
$run = Join-Path ([IO.Path]::GetTempPath()) ("typed-xaml-" + [guid]::NewGuid().ToString('N'))
$pack = Join-Path $run 'pack-only'
[xml]$props = Get-Content -Raw ./Directory.Build.props
$version = "$($props.Project.PropertyGroup.WxsgReleaseVersion)-local.$([DateTime]::UtcNow.Ticks)"
./eng/Test-Native.ps1 -PackOnly -PackageVersion $version -OutputRoot $pack
$feed = Join-Path $pack 'feed'
~~~

If you already have a local package, set `$feed` to its absolute directory
and `$version` to the version in its `.nuspec`. For a verified build, use
the directory and version in [the verification result](#run-regression-tests).

### Start with one typed view

In a new directory outside the repository, use a .NET 10 or 11 SDK.
This keeps the app independent of the repository's build settings.

~~~powershell
$demo = Join-Path ([IO.Path]::GetTempPath()) ("typed-xaml-demo-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $demo | Out-Null
Set-Location $demo
dotnet new wpf -n NameDemo
Set-Location NameDemo
dotnet add package TypedXaml.Wpf --version $version --source $feed
~~~

If you are testing an archive with a version you installed before, run
`dotnet restore --source $feed --packages (Join-Path $demo 'packages') --force`
in this new app. This uses an isolated package folder without clearing the
machine's NuGet cache.

Copy the two replacement files from [Start with one typed view](Quickstart.md#start-with-one-typed-view).
Skip its project creation and package install commands. Run `dotnet run --no-restore`.
Typing a name should change the label to **Ready**. To check diagnostic
locations, change `tx:Bind Name` to `tx:Bind Naem` and rebuild. Expect
`TX0215` on the misspelled member, then undo the typo and build again.

Return to the repository root before running the other scripts in this guide.

### Upgrade from 0.1

Change `WpfXsg*` settings and item metadata to `TypedXaml*`, including
`TypedXamlCompile`. Use `TYPED_XAML_ENABLED` for conditional code.
[TX0302](Diagnostics.md#tx0302) identifies the old settings. Replace
`urn:wxsg` with `urn:typed-xaml` in views and assembly `XmlnsPrefix` mappings
to resolve [TX0229](Diagnostics.md#tx0229). You can keep your XML prefix.

Since 0.2, omitting `Mode` follows the WPF target property's default. Keep
`Mode=OneWay` explicit on editable targets to preserve 0.1 behavior.

~~~xml
<TextBox xmlns:tx="urn:typed-xaml" Text="{tx:Bind Name, Mode=OneWay}" />
~~~

<a name="development-build-compatibility-and-settings"></a>

### Compatibility and build settings

Installing `TypedXaml.Wpf` directly in a C# WPF project enables Native
preparation. WPF still builds BAML and signs the assembly. Start with one
view and keep the original WPF syntax in the rest.

| Setting | Default and purpose |
| --- | --- |
| `TypedXamlEnabled` | Enabled for a direct WPF package reference. Set to `false` to use ordinary WPF throughout the project. First remove typed syntax or convert it to WPF. |
| `TypedXamlDefaultCompile` | `auto` discovers typed views, application markup and supported dictionaries from the saved XAML. |
| `TypedXamlCompile` | Set the item metadata to `true` or `false` to override discovery for a particular `Page` or `ApplicationDefinition`. |
| `TypedXamlGlobalXmlnsPrefixes` | Map aliases such as `local=clr-namespace:MyApp`. Separate entries with semicolons. Local declarations take precedence. |
| `TypedXamlCompact` | Enabled by default. Each shorthand setting can override the preset independently. |
| `TypedXamlValidateBindings`, `TypedXamlValidateResourceKeys`, `TypedXamlCheckTranslations` | Optional checks, off by default. See [WPF compatibility](WpfCompatibility.md). |

A declaration of `xmlns:tx="urn:typed-xaml"` or use of `x:DataType` can
select a page. Use an explicit override if the only typed markup occurs
inside a custom attached property or an `mc:ProcessContent` wrapper.
For SDK items already included by default, use `Update` to avoid adding
a second copy.

~~~xml
<ItemGroup>
  <Page Update="Views\Editor.xaml" TypedXamlCompile="true" />
  <Page Update="Views\Legacy.xaml" TypedXamlCompile="false" />
</ItemGroup>
~~~

Keep stock syntax in files you exclude. Remove `TypedXamlBackend` and old
SourceGen-only options if [TX0317](Diagnostics.md#tx0317) appears.
See [upgrading project settings](Migration.md#upgrading-project-settings).

### Compact project preset

Compact syntax is enabled by default. A class-backed view can use the WPF
and XAML namespaces without repeating the headers. Here `CheckoutModel`
is an observable class in the same project. Set `DataContext` as usual.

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
- Set `TypedXamlCompact=false` to switch off the preset. Existing explicit
  choices for `TypedXamlImplicitProperties` and `TypedXamlImplicitExtensions`
  still win.

### Control properties without the tx prefix

The compact preset supplies `TypedXamlImplicitProperties=true`. To enable
only the property shortcuts, use these project settings.

~~~xml
<PropertyGroup>
  <TypedXamlCompact>false</TypedXamlCompact>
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
| WPF `ListBox`, `ListView`, `DataGrid` | [`Virtualize`](SimpleXaml.md#virtualize-grouped-lists) |
| WPF `Grid` | `RowSpacing`, `ColumnSpacing`, `Rows` and `Columns` |
| Direct child of a WPF `Grid`, including inside `Grid.Children` | `Cell`, for example `Cell="1,0"`, or literal `Row` and `Column` indices |
| WPF `Label` | `For` names a control in the same view and namescope |
| WPF `Button` | [`ShowBusy`](SimpleXaml.md#call-a-view-model-method-from-a-command) |
| WPF `ContextMenu` | [`InheritDataContext`](SimpleXaml.md#keep-a-context-menu-bound-to-its-current-row) |
| WPF `ItemsControl`, `ListBox`, `ListView`, `TreeView`, `DataGrid` | [`EmptyText`](SimpleXaml.md#show-a-placeholder-and-an-empty-list) |
| WPF `TextBox` | `Placeholder`, `SelectAllOnFocus`, [`Submit`](SimpleXaml.md#submit-a-search-on-enter), [`ClearButton`](SimpleXaml.md#clear-a-field-and-reveal-trimmed-text) |
| WPF `TextBlock` | [`AutoToolTip`](SimpleXaml.md#clear-a-field-and-reveal-trimmed-text), [`Selectable`](SimpleXaml.md#search-a-combobox-copy-text-and-restore-a-window) |
| WPF `ComboBox` | [`Searchable`](SimpleXaml.md#search-a-combobox-copy-text-and-restore-a-window) |
| WPF `Window` | [`RememberPlacement`](SimpleXaml.md#search-a-combobox-copy-text-and-restore-a-window) |
| WPF `ScrollViewer` | [`AutoScroll`](SimpleXaml.md#select-a-tree-item-and-follow-a-log) |
| WPF `ListBox` | [`ScrollToSelection` and `DoubleClick`](SimpleXaml.md#reveal-and-open-rows) |
| WPF `DataGrid` | [`RowDoubleClick`](SimpleXaml.md#reveal-and-open-rows) |

The same switch enables [compact styles and templates](SimpleXaml.md#write-a-compact-style-or-control-template)
without a prefix on `Style`, `When`, `Template` and `Set`. A dictionary with just
`<Style TargetType="Button" Padding="8" />` is discovered automatically.

Existing WPF and custom properties take precedence. Keep `tx:DataGrid.Columns`
explicit because WPF already owns `Columns`. The [prefixed forms](SimpleXaml.md#native-xaml-syntax)
still work. Use one spelling per property on an element.

The extension setting separately controls [`{Bind}`, `{Call}` and `{Visible}`](SimpleXaml.md#omit-the-prefix-on-bind-call-and-visible).
In the stock Designer, use owner-qualified properties such as
`tx:StackPanel.Spacing` and standard WPF styles and templates. The raw
Designer can load a compact style without applying its setters. The
[Checkout theme tests](../samples/EquipmentCheckout/README.md) exercise
compiled behavior.

### See why a build regenerated pages

Run `dotnet build -p:TypedXamlBuildProfile=true` in the WPF project.
Each successful preparation adds one line at minimal verbosity. The switch
leaves the preparation cache, worker identity and generated files unchanged.
For example, a two-page smoke test reported this edit.

```text
Typed XAML build | cache miss (XAML changed SelectedView.xaml) | 2 pages, 1 reused, 1 regenerated | worker started (first request) | 2821 ms (inputs 47, cache 9, compiler 2720, other 45)
```

Read the line from left to right.

| Field | How to interpret it |
| --- | --- |
| Cache | A hit skips the compiler. `no valid publication` covers first builds and missing or damaged outputs. A page edit lists up to three file names. |
| Reason | From 3.11 the profile separates `C# sources`, `C# file list`, `references`, `generator inputs`, `configuration` and `XAML context`. Context includes membership and metadata. Older records can report only `shared inputs changed`. |
| Pages | Counts selected pages. A regenerated page can produce identical bytes. A resource-key audit can still run with zero selected pages. Warnings `TX0210`, `TX0246` and `TX0247` require rechecking the affected pages. Other warnings can force a full pass. |
| Worker | This describes the compiler process. A warm process can still validate every page. Project, compiler, generator scope or environment changes can retire a worker. |
| Timings | Preparation only, in elapsed milliseconds. Inputs include hashing. Cache includes validation. Compiler includes startup. Other includes writing the request and publishing outputs. WPF markup and both C# compilations run separately. |

To investigate a missing edit, build with `-p:TypedXamlEmitGeneratedFiles=true`.
Match the authored file to its [prepared XAML and binding code](NativePublication.md#inspect-the-output-of-a-normal-build).
If the output is correct, check the WPF markup and C# passes in a
`dotnet build -v:diag` log. The profile line omits full paths and
environment values. Review a full diagnostic log before sharing it.

### Optional compiler process reuse

Leave `TypedXamlReuseCompilerProcess` unset for automatic reuse on local
Windows builds. The first preparation runs in a fresh process. An edit to a
XAML page or, from 3.11, an existing C# source file can start a worker.
Later edits in the same MSBuild node can reuse it. The previous successful
build must have seen one of these configurations.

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
stale request with `TX0306`.

Editing an existing C# source reruns generators and rechecks all selected
pages, even for a method-body edit. A worker can retain verified references
and unchanged syntax trees. Adding or removing a C# file, editing a source
also used as an additional file or changing SDK, target framework,
references, analyzer configuration or Hot Reload settings requires a
fresh compiler under the automatic policy. `CI=true` or
`ContinuousIntegrationBuild=true` disables
automatic reuse.

- Set `TypedXamlReuseCompilerProcess=false` to force a fresh compiler on
  every preparation that misses the cache.
- Leave the setting unset for automatic reuse. Explicit `true` opts into
  experimental reuse with unrecognized generators. Use this only when
  those generators tolerate persistent process state.
- At normal verbosity, look for `Native compiler worker pid=… reused=true`.
  Each loaded task assembly keeps one private worker per node. A busy
  worker sends concurrent work to a fresh process. Separate CLI requests
  can use different nodes.

The worker retires after 32 requests, 60 seconds of inactivity or node
exit. Failure, cancellation or timeout also retires it without replay.
Peer analyzers reload for each request. Background threads and native
state can outlive a generator, so explicitly disable reuse when isolation
is important. Other platforms use a fresh compiler.

The worker can retain up to 4,096 authored syntax trees totaling
4,194,304 characters and up to 1,024 single-module references totaling
32 MiB. Each request verifies the input bytes and checks parse options,
encoding, paths and reference properties. Generated trees and compilations
are rebuilt.

For eligible unsigned C# projects targeting modern .NET on Core MSBuild,
the SDK's temporary WPF markup project compiles metadata only. The
temporary assembly declares a friend so the compiler keeps internal
members needed by BAML. The parent compiles normally, with no additional
friend. Set `TypedXamlMarkupReferenceAssembly` to `false` if custom tooling
needs temporary method bodies. Desktop MSBuild, .NET Framework and
explicitly signed projects keep their usual markup pipeline.
The compiler reserves `__TYPEDXAML_WPF_MARKUP_PASS2` for the temporary
assembly. Remove it from application defines and compiler response files
if the build reports `TX0304`.

### Reuse compiled markup in a retained MSBuild host

Starting with 3.11, local builds on the .NET 10 and 11 SDKs can reuse
compiled WPF pages across requests in one MSBuild node. A method-body
edit still compiles the temporary assembly. If its bytes and the other
references match, WPF can keep the compiled pages. For a small XAML edit,
WPF compiles the changed pages in both passes. A change to the local
assembly's metadata forces a full markup pass, including untouched pages
that may refer to a renamed property.

The optimization applies to C# WPF libraries with 16 to 2,048 typed
class-backed pages, all requiring local types. Up to a quarter of the
pages can change at once. It requires the diagnostic adapter, an intact
internal type helper and unchanged page identities. Projects
with application markup, content files, localization outputs or mapped
event handlers use the usual WPF path. Visual Studio, CI, design-time
builds and separate command-line processes do not share this state.

Look for `Typed XAML WPF markup` in a diagnostic log to see how many
pages were reused. Disabling `TypedXamlMapDiagnostics` or
`TypedXamlMarkupReferenceAssembly` also disables this optimization.
To isolate just the markup step, set
`<TypedXamlReuseMarkup>false</TypedXamlReuseMarkup>`. This keeps the
compiler process reuse policy unchanged.
The node holds at most four inventories and verifies the generated files
before reusing them. WPF owns its on-disk state and handles no-op requests.

### Timeouts

| Setting | Default | What happens on timeout |
| --- | ---: | --- |
| `TypedXamlCompilerTimeoutSeconds` | 300 | Native preparation fails with `TX0306` and preserves the previous publication. |
| `TypedXamlMappingTimeoutSeconds` | 30 | Optional generated C# line mapping reports `TX0311` and falls back to WPF locations for the affected files. |

The generated C# mapping step runs on .NET MSBuild. Desktop MSBuild skips
it. Both settings take positive whole seconds. A change to files during
mapping or failure to install a verified edit can still fail the build.
For `TX0306`, read the message before raising the timeout. It can also
identify an input that changed while the compiler was reading it.

## Editor and Hot Reload coverage

The package supplies the `urn:typed-xaml` schema to the stock WPF editor
in design-time builds. The app uses generated code and carries no editor
assembly. The optional VSIX adds diagnostics, completion and Quick Actions.
See [Visual Studio completion, navigation and project settings](EditorCompatibility.md).

For a Native view that uses the stock WPF schema, declare its source type
with the same `tx` namespace used by `tx:Bind`.

~~~xml
xmlns:tx="urn:typed-xaml"
tx:Scope.DataType="vm:CheckoutViewModel"
~~~

Typed XAML reads the hint and removes it before WPF compiles the view.
WPF can resolve the attached property in the editor. Set the runtime
`DataContext` and any `d:DataContext` preview data as usual.

Use `d:Text` or other design properties for placeholders. The schema uses
inert bindings for typed children of `MultiBinding` and `PriorityBinding`,
and the stock WPF mechanisms for `tx:Self` and `tx:TemplatedParent`. For
grid row types, prefer `tx:DataGrid.RowType`. Short forms such as
`x:DataType` and `tx:RowType` can require editor support.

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

Existing views can still use the ignorable scope namespace. Add `scope`
to any existing `mc:Ignorable` list. Declare the type only once per object.

~~~xml
xmlns:scope="urn:typed-xaml:scope"
xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
mc:Ignorable="scope"
scope:DataType="vm:CheckoutViewModel"
~~~

With the Visual Studio extension installed, place the caret in a partially
typed path in a Native view and press Ctrl+. For example, `{tx:Bind Equip}`
offers **Complete binding property with 'EquipmentName'** when the compiler
can prove a single matching property. The Quick Action uses the existing type
scope, so it needs no separate `d:DataContext`. Use WPF design data to display
sample values in the Designer.

### Which edits apply to a running view?

| Edit | What to try |
| --- | --- |
| Plain text, margins, ordinary WPF setters or a stock `Binding` path | Try Visual Studio XAML Hot Reload. Earlier Visual Studio 2026 checks applied these edits in the same .NET 8 app. |
| A supported `tx:Bind` path | Set `<TypedXamlHotReload>true</TypedXamlHotReload>` and rebuild in Debug. The shim lets live path edits use WPF binding while a fresh launch still uses compiled accessors. |
| A saved compiled expression | Follow [compiled expression Hot Reload](ExpressionHotReload.md) with matching packages and a supported .NET 10 project. A dependency change requires a rebuild. |
| C# getter body | Try C# Hot Reload and raise the usual property change notification. The [detached C# probe](../eng/Test-NativeCSharpHotReload.ps1) checks both stock and compiled bindings. |
| A compiled trigger condition, generated template or spacing directive | Rebuild and restart. A live edit to child text can succeed even when changing the generated layout itself requires recompilation. |

The [earlier editor matrix](https://github.com/rosapanter98/typed-xaml-wpf/blob/v3.10.0/docs/NativeDevelopment.md#editor-and-hot-reload-coverage)
records the exact IDE and package versions used for the original checks.
The [live editor procedure](#verify-diagnostics-in-the-live-visual-studio-editor)
covers current candidates.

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

Use the Native compiler's `--timings` report to measure generator work.
`GeneratorDriverMilliseconds` measures the driver. The `run-peer-generators`
phase includes rereading configuration and checking for namespace changes.
See [comparing both C# passes](#measure-peer-source-generators).

To skip a generator during preparation, first check that neither your XAML
nor another generator depends on its output. List assembly file names
including the extension, separated by commas. Matching ignores case.

```xml
<PropertyGroup>
  <TypedXamlSkipGenerators>GeneratorA.dll,GeneratorB.dll</TypedXamlSkipGenerators>
</PropertyGroup>
```

Normal C# compilation still receives those generators. Set
`<TypedXamlSkipGenerators>*</TypedXamlSkipGenerators>` only if Native
needs no generated members, types, namespace mappings or configuration.
An ordinary `{Binding RemoveCommand}` can resolve a generated command
at runtime. `{tx:Bind RemoveCommand}` needs the declaration during preparation.

## Where compiler changes belong

| Change | Entry point | Invariant |
| --- | --- | --- |
| Namespace defaults or type inference | [WpfFrameworkProfile.CreateNativeParser](../src/TypedXaml.Wpf.Core/Framework/WpfFrameworkProfile.cs) | Use the current Roslyn compilation. Run document observers after the WPF enrichers. |
| Binding scope and editor queries | [WpfNativeBindingCompiler](../src/TypedXaml.Wpf.Core/Native/WpfNativeBindingCompiler.cs) | Keep view state on the visitor and child scope on the recursive call. Diagnostics and previews still need full preparation. |
| Inline templates | `ResolveItemTemplate` in the binding visitor | Carry the inferred row type into the direct template and keep parent commands scoped to the owning list. |
| Binding collections | `BindingCollectionScope` in the binding visitor | Pass a deferred target only to immediate children. Explicit `.Bindings` and inline children follow the same rule. |
| Page scheduling | [NativePageBatch](../src/TypedXaml.Wpf.Compiler/NativePageBatch.cs) | Consume results and failures in manifest order. Complete all event checks before writing outputs. |

The [shared compiler fork](https://github.com/rosapanter98/XamlToCSharpGenerator/tree/typed-xaml-support)
supplies parser metadata, configuration and diagnostic hooks. Keep WPF
rules here. When updating the submodule, verify authored positions,
literal versus markup distinctions, property access metadata and the
WPF hooks. Each validation pass must start from the authored XAML because
control flow can rewrite the discovery tree. The serial fallback needs
its own clean input. See the [parser reuse experiment](https://github.com/rosapanter98/typed-xaml-wpf/blob/v2.3.0/docs/BindingComparison.md#reusing-parsed-xaml-during-validation).

## Build a local package

Start from a checkout with its compiler submodule. If you are cloning
the repository for the first time, run these commands.

~~~powershell
git clone --recurse-submodules https://github.com/rosapanter98/typed-xaml-wpf.git
Set-Location typed-xaml-wpf
~~~

Use [the preview recipe](#try-a-locally-built-package) for a quick manual
test. For a package with an archive hash and consumer test results,
use the [regression script](#run-regression-tests) below. A direct
`dotnet pack src/TypedXaml.Wpf.Generator/TypedXaml.Wpf.Generator.csproj -c Release -o artifacts/local-packages`
also builds the library. The downstream checks can require a full
verification result from `Test-Native.ps1`.

## Enable a WPF view

To try the local build in an existing C# WPF app, add the package from
[the local feed](#start-with-one-typed-view) in that project and use typed
markup in one view. Check [page selection](#compatibility-and-build-settings)
if the build skips it.

## Run regression tests

Run these commands from the repository root on Windows in PowerShell 7.
Use a fresh, absolute output path for each script. Keep the verified package,
its `result.json` and the original directory layout together. Use separate
sibling directories for any consumer checks.

~~~powershell
git submodule update --init --recursive
$run = Join-Path ([IO.Path]::GetTempPath()) ("typed-xaml-checks-" + [guid]::NewGuid().ToString('N'))
$verified = Join-Path $run 'verified'
./eng/Test-Native.ps1 -OutputRoot $verified
$receipt = Get-Content -Raw (Join-Path $verified 'result.json') | ConvertFrom-Json
$feed = Split-Path -Parent $receipt.PackagePath
$version = $receipt.PackageVersion
~~~

[Test-Native.ps1](../eng/Test-Native.ps1) builds and verifies the archive,
runs Native tests and exercises a WPF consumer that references only the
package. `-PackOnly` skips the tests. To verify an existing local archive
instead, pass `-ExistingPackage <absolute-path-to-nupkg>` with a new
`-OutputRoot`. Later examples use `$run`, `$verified` and `$receipt` from
the full verification.

For a focused change to the MSBuild tasks, Windows CI also runs
`dotnet run --project tests/TypedXaml.Wpf.Build.Tests/TypedXaml.Wpf.Build.Tests.csproj`.
For installed package changes, choose the relevant checks below.

~~~powershell
./eng/Test-NativeQuickstart.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'quickstart')
./eng/Test-NativeResourceTemplates.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'templates') -IncludeSharedTemplates
./eng/Test-EquipmentCheckoutPackage.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'checkout')
./eng/Test-NativeUpgrade.ps1 -VerificationRoot $verified -Baseline 3.10.0 -OutputRoot (Join-Path $run 'upgrade')
~~~

- Quickstart reads the verified package's README. Add `-SdkVersion` with
  an installed .NET 10 or 11 SDK and `-Toolkit` for the [Toolkit example](Quickstart.md).
- The [shared template test](SimpleXaml.md#share-a-typed-template-across-views)
  edits the dictionary, model and an unrelated view, then compares
  incremental and clean builds. Checkout covers rendered rows, selection,
  recycling and view lifetime. Supply `-ControlsRoot` with the output of
  `Test-Controls.ps1` to exercise the optional controls as well.
- The [upgrade test](../eng/Test-NativeUpgrade.ps1) installs the baseline
  from NuGet.org, updates and rolls back without clearing `bin` or `obj`.
  To use a local baseline, pass `-BaselineVerificationRoot` with the
  earlier verification directory and set `-Baseline` to its exact version.
- The [discovery smoke](../eng/Test-NativeAutoDiscovery.ps1) accepts
  `-IncludeSingleFile`. Its receipt records package hash, SDK version and
  runtime identifier. The published executable must match the active
  `dotnet` host architecture.
- For interruption, same-timestamp edits and cleanup, see the
  [publication checks](NativePublication.md#verification-and-limits).

### Check compiler worker reuse

Use a fresh output folder for each configuration. These examples cover
Toolkit with the Windows Forms generator and the SDK's JSON generator.

~~~powershell
./eng/Test-NativeToolkitReuse.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'toolkit') -Stress -IncludeWindowsForms
./eng/Test-NativeToolkitReuse.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'sdk10') -SdkOnly -SdkMajor 10
~~~

The stress case checks 34 edits across worker retirement at request 32.
The Windows Forms case changes `ApplicationVisualStyles` and compares
generated bindings and assemblies. Use `-SdkMajor 11` with `-SdkOnly`
to exercise that SDK. `-MSBuildPath` selects a desktop MSBuild installation.

## Verify diagnostics in the live Visual Studio editor

Use a full Visual Studio installation with the .NET desktop workload.
Build the VSIX for the same package version, then run the live check
with a fresh directory. It opens a private fixture on a separate desktop
with a temporary profile. These commands choose Visual Studio 2026.

~~~powershell
$vsixRun = Join-Path $run 'vsix'
$liveControls = Join-Path $run 'live-controls'
./eng/Test-VisualStudioQuickFix.ps1 -OutputRoot $vsixRun -PackageVersion $receipt.PackageVersion
./eng/Test-Controls.ps1 -VerificationRoot $verified -OutputRoot $liveControls
./eng/Test-VisualStudioLive.ps1 -PackageVerificationRoot $verified `
    -VsixVerificationRoot $vsixRun -VisualStudio 2026 -OutputRoot (Join-Path $run 'live-2026') `
    -IncludeCompletion -IncludeMemberCompletion -IncludeNavigation -IncludeTypeViewPreview `
    -IncludeEditor38 -IncludeOrdinaryBindingQuickAction -IncludeDesigner `
    -ControlsVerificationRoot $liveControls
~~~

The basic probe makes an unsaved binding typo, checks the underline and
Error List, repairs the buffer and checks both clear. The result records
the IDE, SDKs and hashes of the package, extension and loaded assembly.

| Option | Additional evidence |
| --- | --- |
| `-IncludeCompletion` and `-IncludeMemberCompletion` | List Members, typed identifiers, Tab completion and undo. The member check records Quick Info content and span separately from broker delivery and popup visibility. |
| `-IncludeCompact` and `-IncludeBindingReports` | Shorthand views and direct-binding reports including `TX0241`. Both imply member completion. Combine compact mode with navigation for the Designer snapshot action. |
| `-IncludeNavigation` | Cross-file navigation, stale capture protection, control explanation, Watch preview, and applying and undoing a conversion. |
| `-IncludeTypeViewPreview` | **Type this view** preview preserves both the buffer and disk. |
| `-IncludeEditor38` | Visual Studio 2026 model picker and adding missing enum cases for `TX0245`. Enables navigation. |
| `-ControlsVerificationRoot` | With matching 3.11 or later packages and VSIX on Visual Studio 2026, commit five completions with Tab and follow their definitions. Covers `Auto`, a named element and its property, a suggestion handler and a display path. Enables member completion and navigation. |
| `-IncludeOrdinaryBindingQuickAction` | Repair a stock binding typo and undo once. |
| `-IncludeDesigner` | Stock design data, typed design data, null context and legacy `x:DataType`. Check all four preview hashes as well as loaded models and diagnostics. |

If a capture is blank, check the stock control and pixel alpha first.
A loaded model alone does not verify its rendering. A private desktop may
cancel popup sessions, so inspect the provider result separately.

For the hosted equivalent, set `live-editor` in **Windows CI** to `both`,
`2026` or `2022`. The default `skip` leaves the IDE closed. The publish
workflow runs the VSIX checks headlessly. Check the separate live job for
rendering evidence.

Visual Studio 2026 defaults to a .NET 10 fixture. Set `-FixtureSdkVersion`
to select an exact installed SDK. Visual Studio 2022 uses .NET 8. Omit
the 2026-only `-IncludeEditor38` and `-ControlsVerificationRoot` options.
You can skip building Controls in that case. For the minimum-version check,
use `-VisualStudio 2022 -RequireVisualStudioFloor -IncludeCompletion -IncludeDesigner`
with Visual Studio 17.8 and SDK 8.0.100, or select `2022-17.8` on a
disposable hosted runner.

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

## Verify JetBrains XAML inspections

Run [Test-JetBrainsXaml.ps1](../eng/Test-JetBrainsXaml.ps1) on a disposable
Windows runner with SDK 10.0.405 and its .NET 8 targeting packs. The script
builds the existing WPF fixture offline from the exact verified package.
It requires InspectCode to visit all four valid XAML pages and report the
deliberate unknown markup extension in the stock error fixture. It saves
both SARIF reports and a receipt with the package hash and tool version.
The tool can write to the runner's Windows profile during inspection.

~~~powershell
$tools = Join-Path $run 'jetbrains-tools'
$inspectionRun = Join-Path $run 'inspect'
dotnet tool install JetBrains.ReSharper.GlobalTools --version 2026.3.1 --tool-path $tools
./eng/Test-JetBrainsXaml.ps1 -VerificationRoot $verified -OutputRoot $inspectionRun -InspectCodePath (Join-Path $tools 'jb.exe') -SdkVersion 10.0.405
~~~

### Check the XAML editor in Rider

Prepare the same stock and typed views for a Windows machine with Rider. Choose
an installed SDK version and a new output folder. The command builds the
fixture and prints the solution path.

~~~powershell
$riderRun = Join-Path $run 'rider'
$solution = ./eng/Test-JetBrainsXaml.ps1 -PrepareOnly -VerificationRoot $verified -OutputRoot $riderRun -SdkVersion 8.0.428
~~~

Open that solution in Rider. If you move it to another machine, copy the
`fixture` and `feed` folders together and install the SDK pinned in
`fixture/global.json`. The solution restores the verified package from its local feed.

- In `Live.xaml`, compare completion after the comma in `{Binding StockName, }` and `{tx:Bind Name, }`. Look for `Mode` in both lists and `Debounce` in the typed list.
- Open `Designer/Stock.xaml` and `Designer/WithData.xaml` in WPF XAML Preview. Compare their display of the design model. Open `Designer/WithoutData.xaml` to check that the typed view also loads with an empty label. [Rider XAML Preview settings](https://www.jetbrains.com/help/rider/Settings_Tools_XAML_Preview.html)

## Verify multi-project resources

The [multi-project check](../eng/Test-NativeSolutionResources.ps1) builds
two .NET 10 package consumers and stock .NET 8 controls and themes. It checks
transitive resources, internal types shared through `InternalsVisibleTo`,
and generated helper isolation in Debug and Release. It also replays
editor diagnostics for missing keys and incompatible types. Rebuild a
referenced theme before expecting the editor to see the changed catalog.

~~~powershell
./eng/Test-NativeSolutionResources.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'solutions')
~~~

When an imported file derives `AssemblyName` from `MSBuildProjectName`, let the
assignment run only in the parent project. WPF's temporary project already
receives the evaluated parent name. An unguarded import can overwrite it with the
random temporary project name, which can break stock WPF markup pass 2. Native
reports the different names as TX0306 before compiling the temporary assembly.

~~~xml
<AssemblyName Condition="'$(_TargetAssemblyProjectName)' == ''">Prefix.$(MSBuildProjectName)</AssemblyName>
~~~

## Verify signing with desktop MSBuild

Set `$msbuild` and `$sn` to the absolute paths of desktop `MSBuild.exe`
and the strong-name tool `sn.exe`. Use an installed SDK that the chosen
host supports. The [desktop check](../eng/Test-NativeDesktopBuild.ps1)
creates a disposable key, verifies signing and embedded BAML, exercises
two-way editing, and checks that no tooling assets ship in the app.

~~~powershell
./eng/Test-NativeDesktopBuild.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'signed') `
    -MSBuildPath $msbuild -SdkVersion 10.0.405 -StrongNameTool $sn -IncludeToolkitPeer
~~~

`-IncludeToolkitPeer` adds a signed Toolkit 8.4.2 view. It checks the
generator in preparation and both C# passes. The running app updates a
generated property, evaluates a typed expression and invokes a generated command.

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

Use the [verified package](#run-regression-tests) on a quiet machine.
[Measure-WpfBuild.ps1](../eng/Measure-WpfBuild.ps1) checks the restored
archive hash, verifies the edited output and records the SDK, raw samples
and medians under each new output directory. Keep the SDK, view count and
C# workload constant across versions. Run automatic reuse comparisons
outside CI. The examples use SDK 10.0.405.

| Question | Mode |
| --- | --- |
| How does a warm edit compare with a stock project? | [Same-node pairs](#edit-one-of-200-views) with `-AgainstStock`. |
| How long does an independent `dotnet build` take? | [Separate processes](#command-line-builds-of-200-views) without reuse flags. |
| How much does the compiler process itself cost? | Compare fresh and reused compilers in the same project. Omit `-AgainstStock`. |
| Will a warning or a generator invalidate the rest of my views? | [Warning and SDK fixtures](#edit-with-an-outstanding-warning). |

### Edit one of 200 views

Use two equivalent projects in one MSBuild host. Run both commands for
each verified package in separate directories. The first changes a literal
on one view. The second changes a method body in `Unrelated.cs` while
keeping every view unchanged.

~~~powershell
$warm = @{
    VerificationRoot = $verified
    ViewCounts = 200
    SdkVersion = '10.0.405'
    AutomaticCompilerReuse = $true
    SharedCSharp = $true
    AgainstStock = $true
    Repetitions = 8
}
./eng/Measure-WpfBuild.ps1 @warm -OutputRoot (Join-Path $run 'warm-xaml')
./eng/Measure-WpfBuild.ps1 @warm -OutputRoot (Join-Path $run 'warm-csharp') -EditCSharp
~~~

The stock project has no Typed XAML package. The other project uses the
default compiler reuse policy. The script checks both edited values, worker
identity and repeatable assembly hashes within each project. Each block
of four pairs balances which project builds first for both edited values.
Use a multiple of four repetitions. The results split C# compilation time
between the WPF temporary assembly (`TemporaryCscMedianMs`) and the final
assembly (`FinalCscMedianMs`). These are parts of the C# total.

Each measured build also records `ReusedMarkupPages`. After warm-up,
the [markup reuse](#reuse-compiled-markup-in-a-retained-msbuild-host)
path can keep 199 of the 200 compiled pages for the literal edit and
all 200 for a method-body edit. Zero means the host saw no reuse marker.
Check this count separately from the compiler worker ID. The worker can
stay alive even when a metadata change requires WPF to rebuild every page.

`-AgainstStock` excludes two warm-up pairs. Use 4 to 28 measured pairs
in multiples of four. `-SharedCSharp` requests Roslyn's server for both
projects, independently of the Typed XAML worker. On 3.10 automatic C#
edits start fresh compiler processes. On 3.11 the fixture verifies worker
reuse and checks every selected page after the C# edit.

The [3.11 paired results](BindingComparison.md#warm-builds-of-200-views-in-311)
show medians of 965 ms for XAML and 914 ms for C# in this retained host.
Stock WPF took 809 ms and 780 ms respectively. Both 3.11 workloads also
had samples above a second.

### Command-line builds of 200 views

~~~powershell
./eng/Measure-WpfBuild.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'fresh') `
    -SdkVersion 10.0.405 -ViewCounts 200 -Repetitions 2
~~~

Each measurement starts a new `dotnet build` with build servers disabled.
Times exclude restore and the separate clean command. The script checks
the new value in the edited page, publication reuse on the no-op and the
changed assembly after the C# edit.

#### 3.11 with a fresh process for every build

We ran the command once per package on the same machine and SDK as the
[warm comparison](BindingComparison.md#warm-builds-of-200-views-in-311).
Each row covers two samples per typed project and four stock samples.
The small sample shows the cost of starting fresh. It cannot establish
a speed difference between 3.10 and 3.11.

| Operation | Stock WPF | 3.10 | 3.11 |
| --- | ---: | ---: | ---: |
| Build after clean | 3,815 ms | 6,270 ms | 6,291 ms |
| Edit one XAML view | 3,669 ms | 5,574 ms | 5,510 ms |
| Edit an unrelated C# method | 3,620 ms | 5,697 ms | 5,673 ms |
| No change immediately after the XAML edit | 607 ms | 772 ms | 813 ms |

The default sizes are 10, 100 and 500 views. To vary C# work independently
add `-ViewCounts 500 -ExtraSourceFiles 2500`. The [3.10 benchmark archive](https://github.com/rosapanter98/typed-xaml-wpf/blob/v3.10.0/docs/NativeDevelopment.md#benchmark-wpf-builds)
retains prior comparisons, including detailed task timings and the 3.9
and 3.10 warning results.

### Edit with an outstanding warning

Use `-WithPageWarning` with at least three views and version 3.9 or
newer. The fixture keeps `TX0246` in `View0001.xaml` and edits
another view. In 3.10, 198 of 200 prepared pages could be retained.
Add `-CheckBindingReports` to move the warning page and check `TX0241`
source spans. Omit `-EditCSharp` and `-AgainstStock` for these checks.

~~~powershell
./eng/Measure-WpfBuild.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'warning') -ViewCounts 200 -AutomaticCompilerReuse -SharedCSharp -WithPageWarning -Repetitions 4
~~~

Each comparison below alternates fresh and reused processes in a single
host and excludes a warm-up pair. Use up to 31 pairs. `-CompilerReuse`
forces reuse in one leg. `-AutomaticCompilerReuse` uses the default with
peer generators disabled. `-AutomaticSdkCompilerReuse` keeps generators
enabled and binds through the SDK's JSON generator.

~~~powershell
./eng/Measure-WpfBuild.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'reuse') `
    -CompilerReuse -ViewCounts 10,500 -Repetitions 5 -SdkVersion 10.0.405
./eng/Measure-WpfBuild.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'sdk-build') `
    -AutomaticSdkCompilerReuse -SharedCSharp -ViewCounts 200 -Repetitions 6 -SdkVersion 10.0.405
~~~

Use elapsed build time for the total. WPF temporary assembly generation
includes its C# pass, so adding task times can double-count that work.
An unused same-assembly XML namespace can trigger a temporary assembly.
Native drops an unused implicit `local` declaration after lowering compact
views. Authored declarations stay in place. Run `eng/Test-NativeCSharpLines.ps1`
when changing the imports that survive in generated C#.

### Measure binding and collection updates

[Measure-WpfBindings.ps1](../eng/Measure-WpfBindings.ps1) uses detached
stock and typed BAML views. The default fixture alternates recycling grids
over 10,000 rows, discards three warm-up pairs and checks the visible
values after scrolling, updates, layout and dispatcher processing.

~~~powershell
./eng/Measure-WpfBindings.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'runtime') -SdkVersion 10.0.405
~~~

Choose one workload per output directory.

- `-ConditionalExpressions` measures inactive, active and changing
  conditions. Run once with defaults, then separately with `-ActiveBranches`
  or `-StockMultiBinding`. Omit `-RowCount`. Multiples of 12 repetitions
  balance the order. Check the always-active case for the cost of tracking a guard.
- `-Summaries -RowCount 250000 -Repetitions 6` measures eight editable
  sums after one or 64 scattered changes and counts reads of other columns.
- `-Collections -RowCount 100000 -Repetitions 3` reproduces the
  [collection comparison](BindingComparison.md#collections-in-24).
  Repeat at 10,000 rows with a new output path. Search elapsed time
  includes layout. `PredicateMilliseconds` measures the predicate separately.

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

### Measure direct cells and triggers

The [3.10 comparison](BindingComparison.md#templates-and-read-only-grids-in-310)
used eight pairs per workload. The optional `-DirectRenderCells` switch
includes `-DirectTemplates`. Each run measures stock WPF too. Use 12 pairs
with `-DirectTemplates` for the [earlier 3.6 comparison](BindingComparison.md#direct-cells-and-triggers-in-36).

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

~~~powershell
./eng/Test-NativeReactiveUiPeer.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'reactive') -CompareCompilerTimings
./eng/Test-NativePrismCommand.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'prism') -CompareCompilerTimings
~~~

The optional timing reports pair matching generator types from a Native replay
with the actual temporary and final C# compile reports. Use a separate output
directory for each run. The ReactiveUI fixture also includes the custom
configuration generator in its timing report. The Prism fixture measures the
generator package that provides its `[DelegateCommand]` member.

The Native replay preserves the active publication and sums generator execution
time if preparation reruns the driver. C# totals include Typed XAML's own generator and use
the inputs of each pass. See the [earlier generator timings](https://github.com/rosapanter98/typed-xaml-wpf/blob/v3.10.0/docs/NativeDevelopment.md#measure-peer-source-generators)
for version-specific measurements.

### Check installed verification commands

Run the migration tool test with the same verified library. Then check
a passing scenario and three expected failures. The second script also
reads a disabled button's capture with `dotnet typed-xaml explain`.

~~~powershell
$toolRoot = Join-Path $run 'migration'
./eng/Test-WpfMigrationTool.ps1 -OutputRoot $toolRoot -ConsumerSdk 10.0.405 `
    -LibraryPackage $receipt.PackagePath -PackageVersion $receipt.PackageVersion
./eng/Test-BindingVerify.ps1 -VerificationRoot $verified -ToolRoot $toolRoot -OutputRoot (Join-Path $run 'verify')
~~~

## Run the real-app release gate

[Test-NativeDodbmsPilot.ps1](../eng/Test-NativeDodbmsPilot.ps1) requires
a separate DODBMS checkout. This local check runs outside the hosted
workflows. Set `$dodbms` to the checkout root and keep the output outside
that tree. The script uses tracked files at `HEAD`.

~~~powershell
./eng/Test-NativeDodbmsPilot.ps1 -DodbmsRepository $dodbms -VerificationRoot $verified -OutputRoot (Join-Path $run 'pilot')
~~~

The script exports the tracked Docking Sandbox and its project references at
the source revision. It builds the app with stock WPF and with the verified
package. Both runtime probes check the edited window title, a Toolkit command,
an application-merged resource, and a binding in an inferred inline item
template. Each probe uses its own layout file and checks that the window stays
hidden and inactive. The Native run checks the app output and `.deps.json` for
Typed XAML tooling. The no-op Native build retains the publication created by
the edit.

The [earlier pilot results](https://github.com/rosapanter98/typed-xaml-wpf/blob/v3.10.0/docs/NativeDevelopment.md#run-the-real-app-release-gate)
name the package versions, source revisions and measurement limits.

## Build and publish the documentation site

Browse the [before-and-after gallery](https://rosapanter98.github.io/typed-xaml-wpf/) for the published examples.

Windows CI builds the gallery’s stock WPF and Typed XAML snippets with the
.NET 8 SDK. It checks the copyable line counts, the displayed `TX0215`
diagnostic, and a successful build after correcting the typo. It loads the
stock and typed views offscreen and compares layout, expression updates,
DataGrid cells, resource identity, and visibility.

~~~powershell
./eng/Test-ExamplesGallery.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run 'gallery')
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

## Release a version

The version comes from `WxsgReleaseVersion` in `Directory.Build.props`.
Prepare the matching changelog entry and commit the intended source
and compiler pin before verification. From a clean checkout, run
`pwsh ./eng/Get-TypedXamlReleaseSources.ps1`. It checks both repositories
and reports `CompilerRevision` for the release record.

### Rehearse without publishing

Set `$candidateBranch` to the pushed branch or tag. Both commands below
start verification. Confirm that both workflows tested the exact same
commit. Moving a branch between dispatches can select different commits.

```powershell
gh workflow run publish-nuget.yml --repo rosapanter98/typed-xaml-wpf --ref $candidateBranch -f publish=false -f publish-vsix=false -f include-controls=true
gh workflow run windows-ci.yml --repo rosapanter98/typed-xaml-wpf --ref $candidateBranch -f full-matrix=true -f live-editor=both
```

- **Windows CI** checks the full matrix and both live IDEs. Confirm
  Visual Studio 2022 and 2026 passed the migration preview. The 2026
  job also checks applying and undoing changes, the model picker, missing
  enum cases, Watch preview and navigation. With 3.11 or later it checks
  Tab completion and F12 for inferred models, named elements and typed
  suggestions against the verified Controls package.
- **Publish TypedXaml.Wpf** verifies the core archive, then runs migration,
  VSIX, samples, installed consumers, desktop checks, consumer compatibility,
  reproduction and ARM64. Publishing requires all nine verification jobs.
  Review the separate live editor run before tagging.
- The compatibility job tests in-place upgrades and rollbacks without
  clearing `bin` or `obj`, including 3.10.0 for a 3.11.0 candidate. It
  also checks 34 Toolkit edits across worker retirement with Windows Forms.
- The symbol checks match portable PDBs, both Source Link revisions,
  representative source checksums, normalized paths and shared DLLs. A
  separate Windows runner reproduces the package and symbols from a
  different checkout with the same SDK and commit timestamp. The two
  SHA-256 hashes must match their originals.
- The migration job builds and runs an app before and after ejection.
  The VSIX job checks version alignment and runs headless editor checks.
  Inspect the `typed-xaml-wpf-tooling-<attempt>` and `typed-xaml-wpf-vsix-<attempt>`
  artifacts for the CLI and extension.

### Publish a verified tag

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

Use the exact verified commit on `main` and a tag matching the package
version, such as `v3.11.0`. A prerelease tag may also point to a commit
on `v3`. The workflow checks the public tag before publishing.

Set `$releaseTag` to that tag. This dispatch publishes the library, CLI,
[controls](Controls.md), library symbols, GitHub release assets and the
Marketplace extension. For a prerelease use `publish-vsix=false`. The
VSIX remains on the GitHub prerelease. Set `include-controls=false` only
when deliberately excluding the controls package.

```powershell
gh workflow run publish-nuget.yml --repo rosapanter98/typed-xaml-wpf --ref $releaseTag -f publish=true -f include-controls=true -f publish-vsix=true
```

For custom notes create a draft GitHub release for the tag first. The
workflow preserves the notes and draft state. For a new release it uses
the matching `## [version]` entry in the changelog if available and falls
back to generated notes.

### Recover a partial publication

- **Retry failed jobs** in the original run while its artifacts are
  available. Each NuGet job checks the verified hash and requests a new
  publishing key. Matching published content can be skipped. Conflicting
  content stops publication.
- For a **harness fix**, keep the stable tag in place and run from `main` with
  the full 40-character tagged commit in `retry-tag-commit`. The tag
  must be an ancestor of the workflow commit and only the paths listed
  in the [retry preflight](../.github/workflows/publish-nuget.yml) may
  have changed. The workflow rebuilds the tagged source with all checks.
- To **recover symbols** from `main` with publishing disabled, supply the
  successful original release run ID in `recover-symbols-run`. Keep
  `retry-tag-commit` empty.
- To **recover Marketplace publication** from `main`, leave `publish=false`, enable
  `publish-vsix` and set `recover-vsix` to `vX.Y.Z@sha256:<VSIX digest>`.
  Use the digest of the verified extension attached to the GitHub release.
