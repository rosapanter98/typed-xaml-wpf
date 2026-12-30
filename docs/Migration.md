# Analyze an existing WPF project

The optional `TypedXaml.Wpf.Tool` reports ordinary WPF bindings in an
SDK-style C# WPF project or solution. The scanned project can keep its existing
WPF code and package references during the analysis.

~~~powershell
dotnet typed-xaml analyze .\samples\EquipmentCheckout\EquipmentCheckout.csproj
dotnet typed-xaml analyze .\MyApp.sln --broken-only --fail-on-broken
dotnet typed-xaml analyze .\MyApp.sln --summary --json
dotnet typed-xaml analyze .\MyApp.sln --perf
dotnet typed-xaml analyze .\MyApp.sln --perf --json
dotnet typed-xaml analyze .\MyApp.sln --perf --fix
dotnet typed-xaml analyze .\MyApp.sln --perf --fix --apply
dotnet typed-xaml doctor .\MyApp.sln
dotnet typed-xaml doctor .\MyApp.sln --json
~~~

Pass `--summary` for per-project totals without per-binding lines, `--broken-only`
to print only broken bindings, `--fail-on-broken` to return exit code `1` when any
broken binding is found (useful in CI), or `--json` for machine-readable output.
When a view omits `x:DataType` and `d:DataContext`, `analyze` also infers a unique
root `DataContext` type from code-behind assignments, casts, and `DataContextChanged`
handlers (read-only; `migrate` never auto-edits inferred views).

### Fail CI only for new broken bindings (3.8)

Capture the current failures once, review the new file and check it in alongside
the solution. Use the second command on subsequent builds.

~~~powershell
dotnet typed-xaml analyze .\MyApp.sln --write-baseline bindings.json
dotnet typed-xaml analyze .\MyApp.sln --baseline bindings.json --fail-on-new-broken
~~~

The baseline stores relative paths, project and target framework, source type,
binding path, target control type and member, and named ancestors. A path in
a `MultiBinding` or `PriorityBinding` is matched to the destination property.
Moving a line does not change the match. Identical failures on unnamed controls count separately.
Changing a binding path or moving a failure to another named control counts as
a new issue. The ordinary summary counts source locations, while the baseline
counts each target framework separately.

`--baseline` alone reports the comparison. Add `--fail-on-new-broken` to return
exit code 1 for new breaks. `--json` includes `baseline.newBroken`, `existing`,
`resolved` and, unless `--summary` is set, `newFindings`. Invalid baselines,
missing project targets and incomplete scans fail the command. For a project
already using TypedXaml.Wpf, use analyzer 3.8 or later. When changing target
frameworks or accepting resolved issues, generate a fresh file under another
name and review the difference. The tool never overwrites a baseline.

Run from the target repository so the build uses its `global.json`. Pass
`--scratch` with an existing absolute directory to choose where the tool writes
its temporary build and report files.

<a id="check-sourcegen-dependencies-before-switching-to-native"></a>
<a id="switch-one-project-to-native"></a>

The CLI works with stock WPF bindings and Native projects. For commands
specific to the retired SourceGen backend, see the
[0.9.0 CLI reference](https://github.com/rosapanter98/typed-xaml-wpf/blob/v0.9.0/docs/Migration.md).

## Upgrading project settings

For 3.0, see the [upgrade and rollback steps](Upgrade3.md#upgrade-and-rollback).
No project switch is needed to keep using WPF bindings. If you use Controls,
check [binding defaults and duration input](Upgrade3.md#4-control-defaults).
The [`ai-rules` command](Upgrade3.md#3-ai-assistant-rules-cli) can print
guidance for the repository with `dotnet typed-xaml ai-rules --stdout`.

[2.0 enables compact syntax by default](Upgrade2.md). Set `TypedXamlCompact`
to `false` before upgrading to keep 1.x defaults. Preview a change with
`dotnet typed-xaml opt-out MyApp.csproj` or [Visual Studio](EditorCompatibility.md).

Upgrading from 1.0 to 1.1 requires no project changes. To write `Spacing="8"`
or `<Style TargetType="Button" Padding="8" />` without a prefix, enable
[`TypedXamlImplicitProperties`](NativeDevelopment.md#control-properties-without-the-tx-prefix).

When upgrading from 0.x, remove `TypedXamlBackend` and
`TypedXamlTargetLanguage` from C# projects. An existing
`TypedXamlBackend=Native` still works. Selecting SourceGen reports
[TX0317](Diagnostics.md#tx0317). Projects still using it can stay on 0.9.0.

| Previous setting | Preferred setting |
| --- | --- |
| `TypedXamlNativeTimeoutSeconds` | `TypedXamlCompilerTimeoutSeconds` |
| `TypedXamlNativeMappingTimeoutSeconds` | `TypedXamlMappingTimeoutSeconds` |
| `TypedXamlNativeReuseCompilerProcess` | `TypedXamlReuseCompilerProcess` |
| `TypedXamlNativeSkipPeerAssemblies` | `TypedXamlSkipGenerators` |
| `TypedXamlNativeReadyToRun` | `TypedXamlReadyToRun` |

The previous spellings still work. Replace the name in the project or shared
props file and keep its value. If both names supply different values, the
build reports [TX0302](Diagnostics.md#tx0302). Remove the old setting.
[Process reuse](NativeDevelopment.md#optional-compiler-process-reuse) is
automatic for eligible local builds. Forcing reuse with unrecognized
generators remains experimental.

For DataGrid rows, prefer `tx:DataGrid.RowType`. Existing `tx:Grid.RowType`
and shorthand `tx:RowType` still compile. Specify the type only once, or
[let the compiler infer it](SimpleXaml.md#infer-a-row-type-from-itemssource).
If you tried the development-only `tx:Form.IsReadOnly`, rename it to
`tx:Form.IsTextReadOnly`. This setting controls text editing and leaves
checkboxes, DataGrid editing and commands alone.

## CLI exit codes

`analyze` produces a report. `migrate` and `eject` preview their changes
until you pass `--apply`. A successful analysis returns 0, including a report
with findings. Operational failures return 1, invalid arguments return 2,
and cancellation returns 130.

## Inspect the WPF behind a view

Run this from a trusted Native project.

~~~powershell
dotnet typed-xaml expand .\Views\CompiledEditor.xaml
dotnet typed-xaml expand .\Views\CompiledEditor.xaml --project .\EquipmentCheckout.csproj --json
~~~

`expand` builds the project in scratch space and prints the prepared WPF
markup and generated C# for the saved page. It uses the normal build, so
you can inspect the bindings and shared helpers that the application
actually compiles. Project build code runs. The command leaves the source
alone and rejects `--apply`. To change where it builds, supply an existing
directory with `--scratch`.

The nearest enclosing folder with a single C# project is the default.
Pass `--project` for a linked file or a folder with multiple projects.
The view must participate in Native preparation for every target. Resolve
build errors first. For JSON, read `schemaVersion` (1), `project`, `file`
and one entry per framework under `targets`. Each entry has `framework`,
`xaml`, `generatedCSharp` and `sharedCSharp`. Absent helpers are null.
The plain output mixes XML and C# for inspection. To remove the package
from a project, use [eject](#eject-a-native-project).

## Preview and verify binding repairs

Run `fix` on a single C# WPF project. Preview is the
default. For example, a typo in `{tx:Bind Draft.Borower}` can produce a
`TX0215` error and a proposed replacement of `Borower` with `Borrower`.

~~~powershell
dotnet typed-xaml fix .\MyApp.csproj
$report = dotnet typed-xaml fix .\MyApp.csproj --json | ConvertFrom-Json
$report.build.diagnostics | Select-Object diagnosticId, severity, file, line, column, message
$report.edits | Select-Object file, line, column, oldText, newText
dotnet typed-xaml fix .\MyApp.csproj --apply --json
~~~

Use matching CLI and library versions for repairs. The CLI builds in a fresh scratch
directory and captures MSBuild warnings and errors, including build failures
before the C# compiler runs. Only run it on trusted projects. A stock WPF
project or older package can report diagnostics without offering edits.

Repairs use the Visual Studio spelling checks on Native pages. They cover
`{tx:Bind}` and, with `TypedXamlValidateBindings` enabled, ordinary
`{Binding}` paths with a proven source type (`TX0210`). The CLI preserves
binding options and skips suggestions based only on a prefix, ambiguous
names, external pages and edits that differ between target frameworks.
If `TypedXamlSkipGenerators` skips a generator, the build still reports
diagnostics but the CLI withholds edits because a generated member may be
missing from the compiler’s view of the model. The CLI checks for other
owners in the project graph and enclosing solutions. Check for consumers
outside those solutions before applying changes.

`--apply` calculates a fresh plan, checks each source snapshot, writes the
changes together and rebuilds. Verification checks the updated source in
the original target frameworks and checks the repaired locations for the
diagnostics. If verification fails, the tool rolls back. If another writer
changes a file before rollback, the tool preserves that change and reports
where to recover the backup.

**JSON schema version 1.** Standard output contains one JSON object. SDK
output goes to standard error. Check `failure` before using the report.

| Field | Meaning |
| --- | --- |
| `schemaVersion`, `project` | Format version and absolute project path. |
| `build` | Initial `succeeded` and `diagnostics`, or null if the scan could not run. Each event has severity, diagnostic ID, message, project, file and start/end coordinates. Missing coordinates are zero. |
| `edits` | Verified candidates with target frameworks, original and replacement text, diagnostic ID and source hash (SHA-256 of UTF-8 text without BOM). Lines and columns start at 1. `start` is a zero-based UTF-16 offset. |
| `applied` | True only when edits were written and verification passed. |
| `verification` | The second build in the same format as `build`, or null when unavailable. |
| `failure` | Operational or verification error, otherwise null. |

When the project enables the [TX0241 report](Diagnostics.md#tx0241),
`build.diagnostics` and `verification.diagnostics` also include
`severity: "info"` entries per target `framework`. Each view summary
is followed by binding decisions with `engine` (`Direct` or `WPF`),
`reasonCode` and an optional `suggestion`. Filter by `reasonCode` to
compare builds without parsing messages. For authored attribute values,
`line`, `column`, `endLine` and `endColumn` use one-based UTF-16
coordinates, starting after the opening quote and ending just before
the closing quote. The end is exclusive. Suggestions never create edits.

`fix` returns 1 when the final build failed, including a preview of a
broken project. The JSON report is still available. A successful repair
returns 0 even if the initial build failed.

## Migration diagnostics

The command line groups findings by status. Roslyn error logs also include
the diagnostic ID, which identifies the same finding in build tools.

| ID | Status | What to do |
| --- | --- | --- |
| TX0700 | Scan completed | Read the per-project and per-framework totals to see which XAML files the compiler examined. |
| TX0701 | Valid | The compiler verified the supported path and accessors. You can keep the binding. |
| TX0702 | Broken | Check the named member or accessor against the view's source type. Correct the path or its declared scope. |
| TX0703 | Convertible | Review the runtime source, then run `migrate` to preview the proposed edit. |
| TX0704 | Unverified | Check the path, binding options, and runtime source manually. The migration tool leaves it in place. |
| TX0705 | Scan incomplete | Follow the accompanying message, fix the missing input or configuration error, and rerun the scan before using its totals. |

For example, a stock `TextBox.Text` binding writes back by default. If a derived
view model can supply a setter for a get-only base property, the tool
reports `Unverified` and leaves the binding in place.

The report uses the project's compiled symbols, including properties and
commands generated by peer source generators. It reads authored scopes such
as `d:DataContext="{d:DesignInstance Type=vm:OrderViewModel}"` and
`DataTemplate.DataType`. A design instance describes the design-time type.
Check that it matches the runtime source before using a conversion candidate.
The same authored location can be compiled for several frameworks. A
candidate must agree across the frameworks that report that location.

Runs use the regular .NET SDK build, so project build tasks and NuGet restore
can run. The tool stages SDK build artifacts in its scratch directory and
leaves the authored XAML and project files alone. Projects with custom build
output settings can write to their configured locations. The tool needs the C#
compiler's error-log slot and an MSBuild import for the scan. A
project-controlled C# error log or a custom Microsoft Common Targets import
in the evaluated graph is a conflict.

`analyze` also scans projects that already use the Native package. It reports
ordinary bindings at their original XAML locations. Run `migrate` to preview which of those bindings
the tool can convert in place.

## Preview XAML references before renaming a ViewModel property

Run the preview while the old name still builds. In Visual Studio 2026,
put the caret on a public instance property in C# and open Quick Actions
(`Ctrl+.`). Choose **Preview XAML rename**, enter the new name and click
**Preview**. This leaves the files untouched.

The Visual Studio extension follows project references from a shared
model to loaded Native WPF consumers. For example, renaming `Draft.Borrower`
in a class library can update C# reads and bindings in two WPF apps in one
operation. Review all files, then choose **Apply rename**. The edits remain
unsaved. Use **Undo** once to restore all affected editor buffers, including
any changes you had before the rename.

Load every affected project and target framework first. Reopen the preview
after editing. Conflicts, inherited contracts and references marked **Needs
review** block automatic application. Check dynamic paths, strings and
projects outside the loaded solution separately. Rebuild after applying.

The CLI only previews XAML edits. For the CLI, use matching
package and tool versions and run this from the Native project declaring the
property.

~~~powershell
dotnet typed-xaml analyze .\OrdersApp.csproj --rename-preview OrdersApp.OrderEditor.Name DisplayName
~~~

The command leaves your files unchanged. Review its XAML edits before you
rename the property in C#. The same property can occur in several forms.

| Before | Proposed edit |
| --- | --- |
| `{tx:Bind Name}` | `{tx:Bind DisplayName}` |
| `{tx:Bind Order.Name}` | `{tx:Bind Order.DisplayName}` |
| `{= Order.Name + ' details'}` | `{= Order.DisplayName + ' details'}` |
| `{Binding Order.Name}` | `{Binding Order.DisplayName}` if every receiver has a stable CLR property |
| `<Binding Path="Order.Name" />` | `<Binding Path="Order.DisplayName" />` under the same rule |

A different model's verified `Name` and string literals stay untouched.
Ordinary paths with only a designer hint, an explicit or unknown source, or a
receiver that could hide the property appear under manual review. Every
target framework that builds the file must agree on the edit. Check indexers,
dynamic lookups and other binding forms separately.

### Read a rename preview from a script

~~~powershell
$preview = dotnet typed-xaml analyze .\OrdersApp.csproj --rename-preview OrdersApp.OrderEditor.Name DisplayName --json | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or $preview.schemaVersion -ne 1) { throw 'Rename preview unavailable' }
$preview.edits | Select-Object file, line, column, oldText, newText
$preview.unresolved | Select-Object file, line, column, diagnosticId, reason
~~~

Version 1 writes one JSON object to stdout and routes build messages to stderr.
It includes `project`, `property`, `newName`, `edits` and `unresolved`. Each
entry identifies the absolute file, frameworks, one-based line and column,
zero-based UTF-16 `start` and `length`, and whether it is an ordinary WPF
binding (`isStock`). Unresolved entries have a null `newText` and a reason.

Before using an edit, compare `sourceHash` with the uppercase SHA-256 hex
digest of the document text encoded as UTF-8 without a BOM, preserving line
endings. Check that the span still contains `oldText`. If either check fails,
discard the preview and run it again.

## Inventory resource references

The CLI can report explicit string resource keys that have no
observed reference in the scanned XAML.

~~~powershell
dotnet typed-xaml analyze .\samples\EquipmentCheckout\EquipmentCheckout.csproj --resources
~~~

The inventory combines references from the scanned projects and target
frameworks. It recognizes stock `StaticResource` and `DynamicResource` lookups,
including nested markup, and Typed XAML's `tx:Resource`. It lists each candidate at its authored file, line, and column.
Unresolved resource references or incomplete project coverage suppress the
candidate list. A Native project also needs an installed analyzer that
supports this scan. The tool reports missing inventory support for that project.

Treat these locations as review leads. Code, external consumers, themes, or
runtime lookups can still use a resource listed here.

## Analyze performance and allocations

For an app that is already running, [capture runtime binding counters](BindingProfiler.md)
in a Debug build and use `dotnet typed-xaml profile bindings.json`. The
static review below works from the XAML source alone.

Run `--perf` to statically scan XAML files for common WPF scrolling,
virtualization, and `DataTemplate` allocation pitfalls without running a full
MSBuild build:

~~~powershell
dotnet typed-xaml analyze .\MyApp.sln --perf
dotnet typed-xaml analyze .\MyApp.csproj --perf --json
dotnet typed-xaml analyze .\Views\Orders.xaml --perf
dotnet typed-xaml analyze .\MyApp.sln --perf --fix
dotnet typed-xaml analyze .\MyApp.sln --perf --fix --apply
dotnet typed-xaml analyze .\MyApp.sln --perf --fix --json
~~~

The target can be a `.csproj`, `.sln`, `.slnx`, a single `.xaml` file, or a
directory. If you omit the target, the tool checks the current directory for a
single `.csproj`, `.slnx`, or `.sln`.

| Rule | Severity | What it flags | Suggested fix |
| --- | --- | --- | --- |
| `PERF001` | `High` | Disabled virtualization, including `DataGrid.EnableRowVirtualization="False"`, a non-virtualizing items panel or a plain `ItemsControl` with an item source. | Restore content scrolling and row virtualization. Use `Virtualize="True"` on `ListBox`, `ListView` or `DataGrid`. For a plain `ItemsControl`, supply a virtualizing panel or switch to `ListBox`. |
| `PERF002` | `High` | `<DataTrigger>` or `<MultiDataTrigger>` inside a `<DataTemplate>` or `<HierarchicalDataTemplate>`. | Replace with a compiled inline `{= ...}` expression, direct `{Bind ...}`, or enable `TypedXamlDirectBindings` for eligible literal-setter `DataTrigger`s. |
| `PERF003` | `Medium` | `{DynamicResource ...}` or `<DynamicResource>` inside a `<DataTemplate>`. | Use `{StaticResource ...}` or `{tx:Resource ...}`, or hoist dynamic theme lookups outside the template. |
| `PERF004` | `Medium` | `MultiBinding`, `PriorityBinding` (element or markup extension), or `Converter=` (`IValueConverter`) inside a `<DataTemplate>`. | Use a compiled inline `{= ...}` expression or interpolation when it preserves the binding semantics. |
| `PERF005` | `Info` | Uncompiled reflection `{Binding}` or `<Binding>` inside a `<DataTemplate>`. | Replace with compiled `{Bind ...}` on the Typed XAML direct binding engine. |

`PERF001` checks local values and unconditional style setters, including
inherited setters. A local value takes precedence. Disabling column
virtualization alone leaves row virtualization enabled.

For `ItemsPanel` resource references, `PERF001` checks the nearest visible
dictionary in the current XAML file. Static references use dictionaries declared
before the reference. Dynamic references can see the control's own resources
even when declared later. Local entries override merged dictionaries, and later
merges override earlier ones. If an external dictionary could supply the panel,
the analyzer leaves that reference unclassified.

Pass `--fix` to preview edits for `PERF001` and `PERF005`. Review the changes
before adding `--apply` to write them. The analyzer reports more cases than
it can fix automatically.

- **`PERF001`** can change a local virtualization setting from `False` to
  `True` on a `ListBox`, `ListView` or `DataGrid`. For example, it can restore
  `EnableRowVirtualization="True"` on a grid. It leaves plain `ItemsControl`,
  custom panels and shared styles for manual review. Check that the new
  scrolling behavior fits your UI.
- **`PERF005`** can replace a simple path such as `{Binding Customer.Name}`
  with a typed binding in an explicitly typed `DataTemplate` or
  `HierarchicalDataTemplate`. It looks for existing Typed XAML usage
  and handles selected display properties such as `TextBlock.Text`,
  `Image.Source` and `ListBox.ItemsSource`. It skips editors, changes of
  data context, explicit sources and converters. Use this conversion in
  projects that compile Typed XAML.

Applying fixes preserves the file encoding, byte order mark and line
endings. Build the project and exercise the changed views afterward. The
static scan cannot verify property types or change notifications.

Pass `--json` for machine-readable output (`schemaVersion: 1`, `mode: "perf"`),
containing `input`, `summary` (`projectsScanned`, `xamlFilesScanned`,
`filesWithFindings`, `totalFindings`, `bySeverity`, `byRule`), per-file
`files` summaries, and `findings` (`ruleId`, `severity`, `project`, `file`,
`line`, `column`, `message`, `suggestion`). When `--fix` is passed, the JSON
object also includes a `fixes` array (`ruleId`, `filePath`, `line`, `column`,
`before`, `after`, `applied`). Omitting `--fix` preserves the original JSON
shape without `fixes`. A scan can finish with exit code `0` and report
warnings for files it could not read or parse. If there are such warnings,
`--fix --apply` exits with code `1` before writing changes. Invalid arguments
return `2`.

### Verify which template triggers compile directly

Use `--perf --verify` on Windows with a **trusted project or solution**.
It evaluates MSBuild projects and can run restore and custom build targets.
Plain `--perf` stays a source-only scan.

~~~powershell
dotnet typed-xaml analyze .\MyApp.csproj --perf --verify
dotnet typed-xaml analyze .\MyApp.sln --perf --verify --json --scratch E:\TestSpace
~~~

For eligible `PERF002` findings the tool requests compiler decisions without
enabling direct bindings. It groups builds by project and configuration,
including Debug, Release and declared project and solution configurations.
A trigger becomes
`Info` only when every condition compiled directly in every target framework
and configuration. The report checks exact binding locations and the source
hash. This verifies the binding path. Measure scrolling in your app to check
the effect on frame time.

If a build fails, a configuration disables direct bindings, a condition uses
WPF or evidence is missing, stale or ambiguous, the finding stays `High` with
a reason. Projects and solutions with additional target platforms also stay
`High`. Loose files and directories need a project or solution for proof.
The JSON schema stays the same. `--scratch` selects an existing directory for
temporary build artifacts. Use `--fix` and `--apply` in a separate scan.

## Install the CLI and Visual Studio extension

Install the latest stable CLI from NuGet.org with
`dotnet tool install --global TypedXaml.Wpf.Tool`.
Use `--version` to match an older package. For an unreleased version, use the workflow build below.

For Visual Studio 2022 (`17.8+`) and Visual Studio 2026, install
**Typed XAML for WPF Quick Actions** from the
[Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf),
or download and open `TypedXaml.Wpf.VisualStudio.vsix` from the matching
[GitHub release](https://github.com/rosapanter98/typed-xaml-wpf/releases).

### Install the tool from a workflow build

Download and extract the matching `typed-xaml-wpf-tooling-<attempt>` artifact from a
successful release verification run. Use the version from the downloaded
`TypedXaml.Wpf.Tool` package and set `$artifactDirectory` to the extracted directory.

~~~powershell
dotnet tool install --global TypedXaml.Wpf.Tool --version $version --add-source $artifactDirectory
dotnet typed-xaml analyze .\samples\EquipmentCheckout\EquipmentCheckout.csproj
~~~

## Try the development tool from source

On Windows, install the .NET 10 SDK selected by the clone's `global.json`.
From the repository root, fetch the compiler submodule and publish the tool once. Then switch to the WPF
application's repository so its SDK settings apply to the scan.

~~~powershell
git submodule update --init --recursive
$tool = Join-Path $env:TEMP 'typed-xaml-migration-tool'
dotnet publish ./src/TypedXaml.Wpf.Tool/TypedXaml.Wpf.Tool.csproj -c Release -o $tool
Set-Location C:\src\MyWpfApp
dotnet "$tool/TypedXaml.Wpf.Tool.dll" analyze ./MyWpfApp.sln
~~~

Replace the example application path and solution name with yours. A
`.csproj` also works. Use `migrate` in place of `analyze` to preview the
proposed edits.

### Run the tool's own regression suite

On Windows, run the [tool smoke test](../eng/Test-WpfMigrationTool.ps1) from the
repository root with a fresh absolute output directory. It packs and installs
the version locally and scans a stock WPF project and solution.

~~~powershell
pwsh ./eng/Test-WpfMigrationTool.ps1 -OutputRoot $run
~~~

Pass `-LibraryPackage $archive` to build and run the migrated app and repeat
the check after ejection. When the consumer SDK lives in a separate .NET
installation, pass `-ConsumerSdk 10.0.405 -ConsumerDotNetRoot $dotnet10`. The
script builds the tool with the repository SDK and uses the selected SDK for
the consumer checks. To also verify that the tool leaves unproven edits from
an older Native analyzer unchanged, pass an archive such as
`0.2.1-alpha.145` that proposed the polymorphic display conversion without
proving which property WPF reads. A newer release can already recognize
that this binding should stay on WPF.

~~~powershell
pwsh ./eng/Test-WpfMigrationTool.ps1 -OutputRoot $run -LibraryPackage $archive -LegacyLibraryPackage $legacyArchive
~~~

## Convert verified bindings

The CLI and Visual Studio conversion action
respect [short bindings](SimpleXaml.md#omit-the-prefix-on-bind-call-and-visible).
With `TypedXamlImplicitExtensions` enabled, an eligible
`Text="{Binding Name}"` becomes `Text="{Bind Name, Mode=OneWay}"`.
The conversion retains the explicit prefix when a local namespace or
custom markup extension would change the meaning. It leaves your project
settings alone. Existing explicit bindings stay as written.

~~~powershell
dotnet typed-xaml migrate .\samples\EquipmentCheckout\EquipmentCheckout.csproj
dotnet typed-xaml migrate .\MyApp.csproj --file Views\Orders.xaml
dotnet typed-xaml migrate .\MyApp.csproj --file Views\Orders.xaml --apply
~~~

The preview groups edits by file and shows each binding's line, column and
replacement, plus any namespace or type declarations to add. Repeat `--file`
to select multiple views. Paths are absolute or relative to the project or
solution directory. The tool still scans the entire project graph for shared
owners. If any selected file is outside that directory or missing from the scan,
the command fails before writing. Repeat the same selection with `--apply`.
Omitting `--file` selects all eligible files.

The tool can rewrite these one-way displays on stock WPF elements. Only a
direct property path with default or one-way mode is eligible. Explicit
sources and options beyond the cases below stay manual.

| Target | Required source property |
| --- | --- |
| `TextBlock.Text` | `string` |
| `TextBlock.Text` with `StringFormat` | A non-nullable built-in numeric type or `DateTime` with a supported literal format |
| `Visibility` with a stock `BooleanToVisibilityConverter` | `bool` or `bool?` on a stock framework element |
| `Command` on buttons and menu items | `ICommand` or a reference type implementing it. With an explicit `CommandParameter`, only a property declared as `ICommand` is eligible. |
| `ItemsSource` on ItemsControl, ListBox, ListView, ComboBox, DataGrid, TreeView or TabControl | A non-string reference assignable to `IEnumerable`. Collections in data templates stay manual. |
| `IsEnabled` on stock framework elements | `bool` |

For example, `<Button Command="{Binding Save}" IsEnabled="{Binding Ready}" />`
can become `<Button Command="{tx:Bind Save, Mode=OneWay}" IsEnabled="{tx:Bind Ready, Mode=OneWay}" />`.

A formatted display such as `Text="{Binding Amount, StringFormat=N2}"` becomes
`Text="{tx:Bind Amount, Mode=OneWay, StringFormat=N2}"`. The tool keeps the
original quotes, XML escapes and text around a single placeholder, as in
`StringFormat='Total {0:N2}'` or `StringFormat='{}{0:yyyy-MM-dd}'`.
Repeated placeholders, alignment and unverified formats stay in WPF.

If `Show` resolves to a local WPF `BooleanToVisibilityConverter`, a binding
such as `Visibility="{Binding Ready, Converter={StaticResource Show}}"`
can become `Visibility="{tx:Visible Ready}"` for a `bool` property. For a
`bool?` property, the tool keeps `Converter={StaticResource Show}` on a
one-way `tx:Bind` so that both `null` and `false` collapse the element.
The tool checks the resource in scope. Custom converters, unresolved keys
and bindings with converter parameters stay manual.

The model must notify property changes and declare a public getter with
unambiguous runtime identity. One-way conversions can use a non-sealed model
in the scanned assembly when outside code cannot derive from it, the assembly
has no friend assemblies and the compilation contains no subclasses.
An internal class without subclasses is one example. An extensible public
model can have a derived class that hides even a nonvirtual getter.

Review the runtime `DataContext` when the tool proposes carrying a design
hint into `tx:Scope.DataType`. Text such as
`" {Binding Path=Name, Mode=OneWay}"` has a leading space before the brace.
WPF displays it literally. The tool leaves it unchanged.

The tool can also convert an editable stock `TextBox`.
The view needs an authored runtime binding scope, such as
`tx:Scope.DataType="local:EditorModel"`. The model must be sealed, notify
property changes, and declare a string property with a public getter and setter.
Properties with an `init` setter or a name that hides a base member stay manual.
For example, a field that updates its model as you type keeps its update trigger.

~~~xml
<!-- Before -->
<TextBox Text="{Binding Name, UpdateSourceTrigger=PropertyChanged}" />
<!-- After -->
<TextBox Text="{tx:Bind Name, UpdateSourceTrigger=PropertyChanged}" />
~~~

With no trigger in the original binding, WPF still writes back when the
field loses focus. Inside a grid or view with `LiveEditing="True"`, the
conversion adds `UpdateSourceTrigger=Default` to preserve that behavior.
Batch migration and the Visual Studio Quick Action use the same conversion rules.

The tool skips files when the projects or target frameworks that include them
disagree on the edits or were excluded from the build. The check uses projects
and frameworks evaluated from the requested entry point with the SDK's default
build configuration.

For a stock WPF project, apply the edits, then reference `TypedXaml.Wpf` and
follow the [setup guide](Quickstart.md).

In a solution already using Native, the tool converts bindings in
pages that Native compiles in every project and target framework that includes
the file. The view must already declare the binding scope and namespace. For
example, `Text="{Binding Name}"` can become `Text="{tx:Bind Name, Mode=OneWay}"`
with one edit. Stock pages, opted-out pages, and files that need new scope or
namespace declarations are skipped. A project with an older Native analyzer
that cannot verify the runtime property shows its conversion suggestions as
`Unverified`. Update that package to preview or apply those conversions.
After applying, the tool rebuilds, checks
that the same targets still compile each edited page, and rolls back on failure.

The tool edits XAML files under the project or solution directory.

## Convert a binding from Visual Studio

The optional Typed XAML for WPF Quick Actions VSIX targets Visual Studio 17.8+
on x64 and ARM64. In a C# project using the Native package, place the caret
inside a supported ordinary `{Binding}` attribute and open Quick Actions
(`Ctrl+.`). Choose **Convert to `{tx:Bind}`**, or **Convert to `{Bind}`**
when shorthand applies. When the action takes the type from
`d:DesignInstance`, its label indicates that it also adds a runtime data type
contract with `tx:Scope.DataType`. Confirm that it matches the view's runtime `DataContext`.

The action works on the open XAML text, including unsaved changes. It checks
all loaded projects that own the file and waits for all declared target
frameworks to agree on the edit. XAML pages explicitly disabled for Typed XAML
keep their existing build behavior. The entire edit is one undo step.

The same Quick Actions menu can fix a misspelled property in a compiled
binding. For example, use **Replace binding property with 'Name'** on
`{tx:Bind Customer.Naem}` when `Customer.Name` resolves in every owning target.
The action changes just the misspelled identifier. With
`TypedXamlValidateBindings` enabled, the extension also offers the
same repair for an ordinary binding with a declared source type. For example,
it can change `{Binding Customer.Naem, Mode=OneWay}` to
`{Binding Customer.Name, Mode=OneWay}` and keep the stock binding and all its
options. A stock page with a typed template can use the action before Native
selection. The action requires sealed source types along the path. A read-only
property can be suggested when the binding explicitly uses `OneWay` or
`OneTime`. Use the diagnostic to review paths without a verified repair.
The extension also offers this repair in typed data templates in
classless resource dictionaries. Place the caret on the underlined member in
the dictionary itself. In a `DataGridTextColumn`, the action checks the row
that supplies the cell. For example, if the grid's rows expose `Equipment`,
it can correct `Binding="{tx:Bind Equipemnt, Mode=OneWay}"` to `Equipment`
and preserve the binding mode.

### Type this view in Visual Studio (3.7)

In a Native project with the 3.7 or newer package and extension, place the caret on
`x:Class` in the root tag and choose **Ctrl+. → Type this view…**. Review
the proposed edits, how many bindings will change and why others stay in
WPF. The preview flags possible errors in the confirmed scope and leaves
those paths untouched. Confirm the named runtime `DataContext` type before choosing **Apply
to view**. The edit includes unsaved text. One Undo restores the whole view.

For example, consider a view with a designer instance of `local:Order`.
Its sealed view model implements `INotifyPropertyChanged` and exposes a
writable string property called `Name`.

~~~xml
<UserControl x:Class="Shop.Orders"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:local="clr-namespace:Shop"
             xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
             xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
             mc:Ignorable="d"
             d:DataContext="{d:DesignInstance Type=local:Order}">
    <StackPanel>
        <TextBox x:Name="Filter" />
        <TextBlock Text="{Binding Name}" />
        <TextBox Text="{Binding Name, UpdateSourceTrigger=PropertyChanged}" />
        <TextBlock Text="{Binding Text, ElementName=Filter}" />
    </StackPanel>
</UserControl>
~~~

The action proposes `tx:Scope.DataType="local:Order"` once and imports
`xmlns:tx="urn:typed-xaml"` if needed. With explicit syntax, the first two
bindings become `{tx:Bind Name, Mode=OneWay}` and
`{tx:Bind Name, UpdateSourceTrigger=PropertyChanged}`. The third still
reads from `Filter`. The action leaves designer data and the runtime
`DataContext` assignment alone. Existing root type declarations take
precedence. Nested scopes, templates, custom converters and bindings that depend on
runtime property resolution stay unchanged. For example, confirming a view
model with a `Name` property leaves `{Binding Name}` inside a `tx:For` row
or a `DetailOf` panel alone.

The preview also keeps ordinary bindings when a local style can change the
control's `DataContext`. It checks inline styles, implicit styles, local
`StaticResource` references, `BasedOn` chains and trigger setters. Check the
runtime model yourself if an external dictionary or application code changes it.

A context menu has its own data context. The action can follow
`tx:ContextMenu.InheritDataContext="True"` on an inline menu. It leaves
bindings for review if the markup redirects the placement target. If a
shared style or application code changes that target at runtime, check
the menu's actual model before accepting the preview.

The action requires a class-backed page and at least one eligible
conversion. In 3.7, the root must declare a type or have a resolvable
`d:DesignInstance`. The extension checks the proposed view with each loaded owner
and declared target framework. A missing target, conflicting plan or
changed document prevents the edit. The [CLI migration rules](#convert-verified-bindings)
and the single-binding action still work independently.

#### Choose a runtime model (3.8)

With the 3.8 package and extension you can type a view without designer data.
For example, a constructor can receive the model from dependency injection.

~~~csharp
public Orders(Order model)
{
    InitializeComponent();
    DataContext = model ?? throw new ArgumentNullException(nameof(model));
}
~~~

The preview shows the assignment, file and line. A direct assignment from a
constructor parameter or `new Order()` can suggest a type when every constructor
agrees. A cast, a conditional assignment or conflicting designer data requires
an explicit choice.

If the model is uncertain or assigned elsewhere, filter the list of accessible
models and select one, or enter a fully qualified type name such as
`Shop.Models.Order` for a referenced assembly. Choose **Preview changes**.
The picker looks for concrete, non-generic, top-level classes implementing
`INotifyPropertyChanged`. Every project and target framework must resolve the
same model and agree on the edits. Review any new namespace imports and
`tx:Scope.DataType`, then confirm the runtime model. You can cancel either
dialog without changing the view.

### Preview compact syntax conflicts

Run the matching CLI and library on a trusted project or solution.
[2.0](Upgrade2.md) enables the compact preset by default. To preview a project
setting, run `dotnet typed-xaml opt-out OrdersApp.csproj`. Add `--properties`
or `--extensions` to disable only one family. Add `--apply` to edit and
verify the project. See also [Visual Studio project actions](EditorCompatibility.md).

~~~powershell
dotnet typed-xaml analyze .\OrdersApp.csproj --compact-preview
~~~

This builds in a scratch directory and lists potential conflicts per target
framework. The command accepts mixed stock and Native pages. It leaves
source files unchanged and rejects `--apply`.

- Keep a qualified root model name when several project types have that
  name or a short name could resolve to another type. Keep `tx:Scope.DataType`
  when the view declares its own `DataType` member.
- Keep the Typed XAML prefix when a custom markup extension could take
  precedence over `Bind`, `Call` or `Visible`.
- Keep `tx:DataGrid.SelectedItems` and `tx:ListBox.SelectedItems` explicit
  unless using a direct typed binding on the exact stock control in 2.0.
- Keep `Grid.Row` on a control that declares its own `Row` property. The
  preview checks the same property names and parent controls as the compiler.
- Keep `tx:Column` when the default namespace maps `Column` to a different
  control.

The preview flags conflicts in the current project. It does not rewrite
the view or prove every possible edit. Use the editor's equivalence check
for individual changes.

### Shorten an existing view

The [compact preset](NativeDevelopment.md#compact-project-preset) is enabled by default
in 2.0. On 1.8, enable it or select individual options. Put the caret on the qualified
name, press `Ctrl+.` and choose **Use compact spelling 'Bind'** or the
corresponding property name. Each edit is one Undo step.

| Before | After | Project option |
| --- | --- | --- |
| `Text="{tx:Bind Draft.Name, Mode=OneWay}"` | `Text="{Bind Draft.Name, Mode=OneWay}"` | `TypedXamlImplicitExtensions` |
| `Command="{tx:Call SaveAsync()}"` | `Command="{Call SaveAsync()}"` | `TypedXamlImplicitExtensions` |
| `Visibility="{tx:Visible CanEdit}"` | `Visibility="{Visible CanEdit}"` | `TypedXamlImplicitExtensions` |
| `tx:StackPanel.Spacing="8"` | `Spacing="8"` | `TypedXamlImplicitProperties` |
| `Grid.Row="1"` on a direct grid child | `Row="1"` | `TypedXamlImplicitProperties` |

Use the caret on `tx:Bind` to shorten the extension or on `Name` to navigate
to the property. The extension checks the prepared WPF markup and generated
C# before offering a shortcut. It leaves namespace declarations, formatting
and other attributes alone. If the compiler cannot verify the same output
for every loaded target, keep the original spelling.

### Navigate between XAML and C#

Open Quick Actions (`Ctrl+.`) on a property to navigate
between XAML and C#.

- In `{tx:Bind Owner.Name}` or `{= Owner.Name + ' ready'}`, choose **Go to
  Definition** on `Owner` or `Name` to select that property's C# declaration.
  The loaded owners and declared target frameworks must agree on the destination.
- On the C# property, expand **Find References in XAML** to choose a file,
  line and column. Invoking the action directly opens the first match.
  The search uses current open buffers and the loaded project's XAML items.
  Reopen Quick Actions if either document changes before you navigate.

These actions cover compiler-resolved instance properties declared in the same
project, including supported typed paths and reactive expressions. They skip
ordinary WPF bindings, string literals and metadata-only declarations.

The extension also handles two commands in the XAML editor
when Visual Studio routes them to the extension. On a verified property,
`F12` opens its C# declaration. `Shift+F12` lists verified XAML reads in
**Output → Typed XAML references**. The C# editor keeps its own commands.
Use `Ctrl+.` if another handler gets the shortcut first.

Use `Ctrl+Space` in a literal `StaticResource` or `tx:Resource` value for
compatible, in-scope resources. For a known model, `ItemTemplate`,
`ContentTemplate`, `HeaderTemplate`, `CellTemplate` and `CellEditingTemplate`
offer compatible data templates. Hover for the template model and source,
and use `F12` for the key declaration. On
[TX0234](Diagnostics.md#tx0234), `Ctrl+.` replaces just the key when the
compiler can identify a single compatible choice. Ambiguous or dynamic
lookups are left alone. Save shared dictionaries so the project snapshot
used by the editor includes your changes.

### Complete a typed property path

Use **Edit → IntelliSense → List Members** (typically
`Ctrl+Space`) with the caret at a property in a `tx:Bind` attribute. For example,
if the declared view model exposes `StockCount` and `StockName`, `{tx:Bind Sto}`
offers both. Select a property and press `Tab` to replace just that member.
The same command works on a dotted path such as `{tx:Bind Path='Owner.Sto', Mode=OneWay}`.
It uses `tx:Scope.DataType` or `x:DataType` without requiring `d:DataContext`.

List Members uses the current buffer and shows properties shared by the loaded
owning projects and target frameworks. Typing the dot in `{tx:Bind Owner.}`
also requests members and typing the next letters narrows the list.
It supports simple property paths on the ambient model. Visual Studio's XAML
completion supplies markup extension names and options such as `Debounce`.
Use `Ctrl+.` for a diagnostic repair.

### Typed XAML editor tools

The extension also offers property names inside `tx:Expression`,
`tx:Format`, `tx:Visible` and `tx:Not`. In this example, put the caret after
`Owner.` and press `Ctrl+Space` to see the owner's properties.

~~~xml
<TextBlock Text="{tx:Format 'Checked out to {Owner.Name}'}" />
~~~

In these examples, press `Ctrl+Space` where `¦` marks the caret.

| While editing | Suggestions |
| --- | --- |
| `Text='{tx:Expression Owner is { Address.Ci¦: "London" }}'` | Observable properties of Address in a supported property pattern. |
| `Text="{tx:Expression 'Owner?.Na¦ ?? Name'}"` | Properties such as `Name` on a possibly null owner. |
| `Style="{StaticResource Save¦}"` | Compatible style keys visible to the control. |
| `CellTemplate="{StaticResource Qty¦}"` | Templates compatible with the known grid row. |
| `ItemTemplate="{StaticResource Check¦}"` | In-scope data templates compatible with the supplied item. |
| `Click="{tx:Call Sa¦}"` | Callable methods such as `SaveAsync` on the current view model. |
| `Click="{tx:Call SearchOnEnterAsync(sender, ¦)}"` | Compatible arguments, including `args` when the event type matches. |
| `Command="{tx:Call Parent.Re¦()}"` | Parent methods in a supported inline item template. |
| `tx:Label.For="Ed¦"` | Named UI elements in the same page scope, including a later `Editor`. |
| `<Column Bind="Draft.Na¦" />` | Properties of the row's `Draft` object. The extension also supports `tx:Column` and explicit `DataGrid.Columns` groups. With v3, `Editable="True"` or `IsReadOnly="False"` filters standard column suggestions to writable string, numeric and Boolean properties. |
| `tx:DataGrid.Columns="LabelText, La¦"` | Readable properties such as `LabelCode` on the inferred or declared row type. A column already listed is omitted. |

Hover a bound source property in a path, expression or column list for its
C# type, declaring type and XML `<summary>` when available. Quick Info waits
for the owning projects and frameworks to agree. The build still checks
the complete invocation, including overload selection.

With both `TypedXamlDirectBindings` and `TypedXamlDirectBindingsReport` set
to `true`, hover a typed binding path or option to see the compiler's
`TX0241` reason and any suggested change. For example, hovering `Mode` in
`Text="{tx:Bind Name, Mode=TwoWay}"` on a `TextBox` shows
`[two-way-disabled]` when direct editing is off. The editor uses the current
unsaved view and project settings. Hover a computed property or generated
command to see which state changes refresh its value or `CanExecute`.
These details come from the notification graph generated in the model
project when reporting is enabled there.

Accepting a suggestion replaces the current token. If the view uses the
canonical `tx:` prefix without declaring it, the completion can add
`xmlns:tx="urn:typed-xaml"` on the root in the same undo step. To add just
the declaration, use `Ctrl+.` on the typed attribute. A project-wide prefix
or an existing local mapping takes precedence. Other CLR namespaces still
need an explicit mapping.

Under **Tools → Options → Environment → Fonts and Colors**, select **Text
Editor** and look for **Typed XAML**. Customize keywords, identifiers,
strings, numbers and three levels of paired braces independently. They
inherit the editor theme until you override them. Coloring follows the
namespace, including aliases. Ordinary WPF bindings, C# files and Viasfora
settings are unchanged. Other extensions can affect the displayed result.
The extension also colors property patterns and supported
shorthand expressions. Pattern completion follows simple named properties
in `is` and `switch` expressions. The extension also follows
null-conditional property reads such as `Owner?.Name?.Length` in expressions.
Method calls and indexers are outside that completion scope. Keep using
ordinary property paths in `tx:Bind`.

For open XAML files, the VSIX shows diagnostics from loaded C# targets that
own the file and have the current editor text. Matching findings share one
Error List entry. When a finding applies to a subset of targets or some
declared targets are still loading, the message identifies the targets that
reported it.

In Visual Studio 2026 18.12 the isolated IDE test converted three unsaved
bindings to shorthand, restored each with one undo, committed a property
pattern with Tab and invoked both navigation commands through the editor
broker. Physical shortcut mappings and visible Quick Info popups still
need an interactive check.

Use the `TypedXaml.Wpf.VisualStudio.vsix` asset for the same release as your NuGet package.
Visual Studio displays a four-part numeric extension version derived from the
package version. It orders alpha, beta, preview, release candidate, and stable
builds in that sequence for the same major, minor, and patch.

To build and verify a local VSIX with desktop MSBuild, use a fresh output
directory.

~~~powershell
pwsh ./eng/Test-VisualStudioQuickFix.ps1 -OutputRoot $run
~~~

The verification checks the VSIX manifest, the editor queries and edits in a
headless Roslyn workspace, and the Native design-time metadata. Check popup
rendering, undo behavior for completion imports and color overrides in the IDE.

## Eject a Native project

Use the tooling preview to take a C# WPF project off the Native package.

~~~powershell
dotnet typed-xaml eject .\EquipmentCheckout.csproj
dotnet typed-xaml eject .\EquipmentCheckout.csproj --apply
~~~

The preview lists the files that would change. Applying writes the prepared
stock WPF views and their app-local C# bindings and converters, removes the
direct `TypedXaml.Wpf` package reference, and rebuilds from fresh SDK artifacts.
If the build fails or the package still appears in the project's resolved
dependencies, the tool restores the source files.

Starting in 3.10, a project that includes the shared queue's `BindingBatch`
API also gets `TypedXaml.Ejected.BindingBatch.cs`. This small local source
keeps existing `Begin` calls valid. Stock WPF processes notifications
normally within the scope.

For an immutable model without change notifications, make the snapshot
explicit before ejecting, for example `Text="{tx:Bind Info, Mode=OneTime}"`.
An implicit direct read can compile while the stock export requires a
notifying source and reports `TX0215`.

Eligible direct property paths eject as literal `{Binding}` with the mode and
options resolved by the compiler. For example, a Native `TextBox` with
`Text="{tx:Bind Name, UpdateSourceTrigger=Explicit}"` ejects as
`Text="{Binding Path=Name, Mode=Default, UpdateSourceTrigger=Explicit}"`.
An explicit `Mode=OneWay` is carried into the resulting stock binding.

Literal implicit paths require sealed, notifying CLR receivers. Other receivers
keep typed property access, including when a derived type hides a property or a
runtime type descriptor supplies a different value.
Expressions and bindings that depend on compiler-specific path or option
semantics use app-local `Binding` or `MultiBinding` subclasses and converters.
Each generated C# adapter sits beside the XAML file that uses it. For a folder
of optional views, use the same condition to include its XAML and C# files.
The tool checks the project's default, Debug and Release configurations and
preserves existing Compile items and their metadata. Projects that explicitly
list their C# files get Compile entries for the adapters their active views need.

Eject with optional views enabled if you intend to keep them. For example, set
`$env:CheckoutIncludeVerification = 'true'` before ejecting Equipment Checkout
to include its verification views. After ejection, build the project with any
custom switches you use. The tool can only export views included in its build.
The prepared views follow Native lowering. Current Native packages carry Blend
design-time attributes and designer-only elements into the ejected XAML.
The export follows Native runtime behavior when a markup compatibility
directive would otherwise promote children of an ignored designer element.
The tool also restores supported root design hints when ejecting older packages.
Keep the authored sources in version control to recover the original markup.

Ejection supports one SDK-style C# project with an unconditional package
reference and matching Native exports from each target framework in the SDK's
default build configuration. Before rewriting a page, ejection checks whether
another project includes the same physical file. It checks project references
and sibling projects in enclosing solutions up to the Git root. For each project,
it evaluates the default, Debug and Release configurations on the default platform.
A shared-page diagnostic names the page and its other owner. Give each project
its own copy if the two views need to change independently.

Solutions outside the project's parent directories are outside this check.
Review any external consumers of linked XAML before applying. Linked pages
outside the project directory still require manual migration.
