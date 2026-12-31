# Analyze an existing WPF project

Start with the CLI alone. It can inspect a stock SDK-style C# WPF project
or solution on Windows before you install the compiler package.
**For your first conversion, the order matters.**

| Starting point | First step |
| --- | --- |
| Stock WPF throughout the project or solution | [Preview one view](#convert-verified-bindings) before adding `TypedXaml.Wpf`. The CLI can add a namespace and type declaration to a suitable page. |
| The scan includes a Typed XAML project | [Declare the page's runtime type](#when-the-package-is-already-installed) before migrating. The CLI only changes bindings on pages prepared by every owner. |
| You want to type one binding by hand | Follow the [existing app quickstart](Quickstart.md#use-typed-xaml-in-an-existing-app). The CLI is optional. |
| You already use Typed XAML | [Upgrade the packages](Upgrade3.md), [repair a typo](#preview-and-verify-binding-repairs) or [check a property rename](#preview-xaml-references-before-renaming-a-viewmodel-property). |

## Install the CLI and Visual Studio extension

In the target repository, use an existing local tool manifest or create
one with `dotnet new tool-manifest`. Pin the tool to the same version as
the compiler package you intend to use.

~~~powershell
dotnet tool install TypedXaml.Wpf.Tool --local --version 3.11.0
dotnet typed-xaml doctor .\MyApp.csproj
~~~

If the manifest already lists the tool, use `dotnet tool update` in place
of `dotnet tool install`. After cloning, run `dotnet tool restore`.
For a machine-wide install, replace `--local` with `--global`.
For a version still in testing, [supply its local package source](#install-the-tool-from-a-workflow-build).

`doctor` checks project settings and package versions. A clean report
doesn't establish that bindings resolve. Use `analyze` for that.

Visual Studio users can install [Typed XAML for WPF Quick Actions](https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf)
or open `TypedXaml.Wpf.VisualStudio.vsix` from the matching
[GitHub release](https://github.com/rosapanter98/typed-xaml-wpf/releases).
The [extension](EditorCompatibility.md) is optional for CLI use.

## Scan without editing

Run from the repository so the SDK picks up its `global.json`. Replace
`MyApp.csproj` and `Views\Orders.xaml` below with your paths. A solution
can be `.sln` or `.slnx`.

~~~powershell
dotnet typed-xaml analyze .\MyApp.csproj
dotnet typed-xaml analyze .\MyApp.sln --summary --json
dotnet typed-xaml analyze .\MyApp.sln --broken-only --fail-on-broken
~~~

**Use trusted projects.** Analysis and conversion run SDK builds that can
restore packages, invoke generators and run custom targets. Temporary
artifacts use a scratch folder. For a different location, pass `--scratch`
with an existing directory whose path contains no comma or semicolon.
Projects with custom output settings can still write to their configured
locations. The [static performance scan](#analyze-performance-and-allocations)
works without a build.

## Migration diagnostics

| ID | Status | How to use it |
| --- | --- | --- |
| TX0700 | Scan completed | Check the projects, frameworks and XAML file counts. |
| TX0701 | Valid | The supported path and accessors resolve. Keep the binding. |
| TX0702 | Broken | Check the source type, member name and accessors. |
| TX0703 | Convertible | Review the proposed edit and runtime source. File ownership can still prevent conversion. |
| TX0704 | Unverified | Check dynamic sources, custom options and runtime property resolution manually. |
| TX0705 | Scan incomplete | Repair the missing input or configuration error and rescan before using the totals. |

The scan sees compiled symbols, including properties and commands from
other source generators. It reads `DataTemplate.DataType` and hints such as
`d:DataContext="{d:DesignInstance Type=local:OrderEditor}"`. It can infer
a unique root model from assignments, casts or `DataContextChanged` handlers.
A type inferred only from code-behind helps analysis. It never authorizes
an automatic migration.

An inherited model can make an edit unsafe. For example, a derived type
might add a setter to a get-only base property used by `TextBox.Text`.
The scanner can mark that binding `Unverified`.

A project-controlled C# error log or custom Microsoft Common Targets import
can conflict with the scan. Check all projects in the evaluated graph.

## Convert verified bindings

Start with a clean working tree or save a copy of the files. Preview a
single page.

~~~powershell
dotnet typed-xaml migrate .\MyApp.csproj --file Views\Orders.xaml
~~~

The preview shows the location, replacement and any declarations it needs.
Check that the proposed model matches the actual runtime `DataContext`.
For example, a stock page with a designer hint for a sealed, notifying
`OrderEditor` and a public writable string `Name` might contain both of these.

~~~xml
<TextBlock Text="{Binding Name}" />
<TextBox Text="{Binding Name, UpdateSourceTrigger=PropertyChanged}" />
~~~

On the first pass the tool can convert the display and add
`xmlns:tx="urn:typed-xaml"` and `tx:Scope.DataType="local:OrderEditor"`.
It keeps the editor on WPF until the runtime scope is in the source.

If the preview is right, repeat the same selection with `--apply`. **For
a stock project**, install the compiler package after the edit and build.
The CLI leaves the package references alone.

~~~powershell
dotnet typed-xaml migrate .\MyApp.csproj --file Views\Orders.xaml --apply
dotnet add .\MyApp.csproj package TypedXaml.Wpf --version 3.11.0
dotnet build .\MyApp.csproj
~~~

Open the view, edit a value, move focus and check the source. Then preview
again. The newly declared scope can make the editor eligible on this pass.

Repeat `--file` to select several views. Paths are absolute or relative to
the project or solution directory. Omitting `--file` selects every eligible
file. A missing selected file or one outside that directory fails the command
before writing. The tool still scans the graph for shared owners.

### When the package is already installed

**`Convertible` with zero edits** can mean the path is valid to convert but
the page is still stock WPF. In a scan containing Native projects, the CLI
requires the page to participate in Native compilation in every consuming
project and framework. It also requires the scope and namespace declarations
to be in place already.

On the root of `Views\Orders.xaml`, declare the type alongside the designer
hint. Keep the WPF and designer attributes. This example uses `tx` for
`urn:typed-xaml` and `local` for the model. Reuse your existing prefixes.
The CLI suggests a declaration using a prefix available on that page.

~~~xml
<UserControl x:Class="MyApp.Orders"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:local="clr-namespace:MyApp"
             xmlns:tx="urn:typed-xaml"
             tx:Scope.DataType="local:OrderEditor"
             xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
             xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
             mc:Ignorable="d"
             d:DataContext="{d:DesignInstance Type=local:OrderEditor}">
    <StackPanel>
        <TextBlock Text="{Binding Name}" />
        <TextBox Text="{Binding Name, UpdateSourceTrigger=PropertyChanged}" />
    </StackPanel>
</UserControl>
~~~

This declares the model for the compiler. Continue setting or inheriting
the runtime `DataContext`. If the project restricts
[page selection](WpfCompatibility.md#project-settings), include this page.
Build, preview with the same `--file` and add `--apply` only after review.
Skip the package installation step for projects that already reference it.

Applied Native migrations rebuild, verify that the same targets still
compile each edited page and roll back a failed verification. If owners
disagree, a framework is missing or an older analyzer cannot establish the
runtime property, review the file manually. Check consumers outside the
selected solution and other build configurations separately.

### Which bindings qualify?

One-way candidates need a direct property path, default or one-way mode,
a notifying model and a public getter with a stable identity at runtime.
A sealed model is the simplest case. Some non-public models also qualify
when the compiler can rule out subclasses, including in friend assemblies.
An extensible public type can hide even a nonvirtual member.

| Stock target | Source and restrictions |
| --- | --- |
| `TextBlock.Text` | A string, or a non-nullable numeric value or `DateTime` with a supported literal `StringFormat`. |
| `Visibility` | A `bool` or `bool?` with an in-scope stock `BooleanToVisibilityConverter` and no parameter. |
| `Command` on a button or menu item | `ICommand` or a reference type implementing it. An explicit `CommandParameter` requires a property declared as `ICommand`. |
| `ItemsSource` on `ItemsControl`, `ListBox`, `ListView`, `ComboBox`, `DataGrid`, `TreeView` or `TabControl` | A non-string reference assignable to `IEnumerable`. Collections inside data templates stay manual. |
| `IsEnabled` on a stock framework element | `bool`. |
| Editable `TextBox.Text` | An authored runtime scope and a sealed notifying model with public string getter and setter. Hidden members and `init` setters stay manual. |

- `Text="{Binding Name}"` can become `Text="{tx:Bind Name, Mode=OneWay}"`.
  [Short names](SimpleXaml.md#omit-the-prefix-on-bind-call-and-visible)
  are used when enabled and unambiguous. Explicit typed bindings stay as written.
- The tool preserves a supported format such as `StringFormat=N2` or
  `StringFormat='Total {0:N2}'`. Alignment and repeated placeholders stay on WPF.
- A proven Boolean converter can become `{tx:Visible Ready}`. A nullable
  Boolean keeps its converter on a one-way typed binding so both `false`
  and `null` still collapse the control.
- A text editor keeps its update trigger. With no trigger, `TextBox.Text`
  normally updates on lost focus. Under `LiveEditing="True"` the tool can
  add `UpdateSourceTrigger=Default` to preserve that behavior.
- Explicit sources, custom converters, unsupported options and literal text
  such as `" {Binding Name}"` with a leading space stay unchanged.

### Fail CI only for new broken bindings (3.8)

Capture existing failures once. Review and commit the new file alongside
the solution. Run the second command in CI.

~~~powershell
dotnet typed-xaml analyze .\MyApp.sln --write-baseline bindings.json
dotnet typed-xaml analyze .\MyApp.sln --baseline bindings.json --fail-on-new-broken
~~~

The baseline matches relative paths, project, framework, source type, path,
destination control and member, and named ancestors. A child of `MultiBinding`
or `PriorityBinding` uses the destination property. Line movement is harmless.
Changing the path or moving to another named control counts as new.
Duplicate unnamed controls count separately. Baselines count each framework
separately even when the ordinary summary counts a source location once.

`--baseline` alone reports the comparison. With `--json`, inspect
`baseline.newBroken`, `existing`, `resolved` and, unless `--summary` is set,
`newFindings`. Invalid files, missing targets and incomplete scans fail.
Use analyzer 3.8 or later in typed projects. To update the baseline, write
a different file and review the diff. The CLI never overwrites a baseline.

## CLI exit codes

| Code | Meaning |
| --- | --- |
| `0` | Success. An ordinary analysis can report broken bindings and still succeed. |
| `1` | Operational or verification failure, a `doctor` issue or a requested failure threshold was met. |
| `2` | Invalid arguments or an unsupported host for a project command. |
| `130` | Cancellation. |

`migrate`, `fix`, `opt-out` and `eject` preview until you add `--apply`.
A `fix` preview of a broken build returns `1` even when it proposes a repair.

## Preview and verify binding repairs

Use `fix` on one project to correct spelling without changing the binding
kind. A typo such as `{tx:Bind Draft.Borower}` can produce
[TX0215](Diagnostics.md#tx0215) and a suggestion for `Borrower`.

~~~powershell
$report = dotnet typed-xaml fix .\MyApp.csproj --json | ConvertFrom-Json
$report.build.diagnostics | Select-Object diagnosticId, severity, file, line, column, message
$report.edits | Select-Object file, line, column, oldText, newText
~~~

A matching CLI and library can also repair ordinary `{Binding}` paths with
a proven type when `TypedXamlValidateBindings` is enabled
([TX0210](Diagnostics.md#tx0210)). Stock projects and older packages can
report diagnostics without offering edits.

The tool preserves binding options. It withholds ambiguous suggestions,
prefix-only guesses, external pages, cross-target disagreements and edits
when `TypedXamlSkipGenerators` hides model information. It checks ownership
in the project graph and enclosing solutions. Review external consumers.

To accept a fresh plan, run `dotnet typed-xaml fix .\MyApp.csproj --apply --json`.
The CLI checks source snapshots, applies the changes together, rebuilds the
original frameworks and checks the repaired locations. On failure it rolls
back. If a concurrent edit prevents rollback it preserves the newer file
and identifies the backup. A successful repair returns 0 even if the first
build failed.

**JSON schema 1.** SDK output goes to stderr. Check `failure` first.

| Field | Meaning |
| --- | --- |
| `schemaVersion`, `project` | Format version and absolute project path. |
| `build` | Initial `succeeded` and `diagnostics`, or null if the scan could not run. Includes MSBuild failures. Missing coordinates are zero. |
| `edits` | Proposed changes with frameworks, diagnostic ID, old and new text and a source hash. Lines and columns start at 1. `start` is a zero-based UTF-16 offset. |
| `verification`, `applied` | Second build or null, and whether the edit was written and verified. |
| `failure` | Operational or verification error, otherwise null. |

With [TX0241](Diagnostics.md#tx0241) enabled, diagnostics include
`severity: "info"` entries per framework with a view summary, `engine`
(`Direct` or `WPF`), `reasonCode` and optional `suggestion`. Attribute
value coordinates are one-based UTF-16 spans inside the quotes with an
exclusive end. Suggestions never create edits.

## Inspect the WPF behind a view

~~~powershell
dotnet typed-xaml expand .\Views\Orders.xaml
dotnet typed-xaml expand .\Views\Orders.xaml --project .\MyApp.csproj --json
~~~

`expand` builds the saved page in scratch space and prints its prepared WPF
markup and generated C#. It picks the nearest enclosing folder with one C#
project. Specify `--project` for linked files or multiple projects. The page
must be prepared on every target. Resolve build errors first.

Plain output mixes XML and C# for inspection. JSON schema 1 has `project`,
`file` and a `targets` entry per framework with `framework`, `xaml`,
`generatedCSharp` and `sharedCSharp`. Absent helpers are null. To remove the
package, use [eject](#eject-a-native-project).

## Preview XAML references before renaming a ViewModel property

While the old name still builds, run the preview in the Native project
that declares the property.

~~~powershell
dotnet typed-xaml analyze .\MyApp.csproj --rename-preview MyApp.OrderEditor.Name DisplayName
~~~

The CLI previews XAML changes only. It can follow typed paths, expressions
and ordinary bindings with stable CLR receivers. Another model's `Name`
and string literals stay untouched. Designer-only scopes, explicit sources,
possible property hiding or target disagreements can require manual review.
Check indexers, dynamic lookups and external consumers separately.

In Visual Studio 2026, open **Ctrl+. → Preview XAML rename** on the C#
property. Enter the new name and choose **Preview**. The extension can
follow references from a shared model to loaded Native WPF consumers.
Load every affected project and framework. **Needs review**, conflicts or
inherited contracts block automatic edits. Reopen the preview after editing.
**Apply rename** updates unsaved C# and XAML buffers together. One Undo
restores them. Save and rebuild after review.

### Read a rename preview from a script

~~~powershell
$preview = dotnet typed-xaml analyze .\MyApp.csproj --rename-preview MyApp.OrderEditor.Name DisplayName --json | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or $preview.schemaVersion -ne 1) { throw 'Rename preview unavailable' }
$preview.edits | Select-Object file, line, column, oldText, newText
$preview.unresolved | Select-Object file, line, column, diagnosticId, reason
~~~

Schema 1 includes `project`, `property`, `newName`, `edits` and `unresolved`.
Each entry includes the absolute file, frameworks, one-based line and column,
zero-based UTF-16 `start` and `length`, and `isStock`. Unresolved entries
have null `newText` and a reason. For rename and repair previews, compare
`sourceHash` with uppercase SHA-256 of the UTF-8 text without BOM, preserving
line endings. Check the span still contains `oldText` or discard the preview.

## Inventory resource references

~~~powershell
dotnet typed-xaml analyze .\MyApp.csproj --resources
~~~

This lists explicit string keys with no observed XAML reference across
scanned projects and frameworks. It recognizes `StaticResource`,
`DynamicResource`, nested markup and `tx:Resource`. Unresolved references
or incomplete coverage suppress the candidates. A typed project needs
an analyzer supporting resource inventory. Check code, runtime lookups,
themes and external consumers before removing a key.

## Analyze performance and allocations

Plain `--perf` scans source without building. It accepts a project, solution,
directory or XAML file. Without a target it picks the only `.csproj` in
the current directory. Otherwise it looks for a single `.sln` or `.slnx`.
Pass the intended path explicitly when using `--apply`. For measurements, capture a
[Debug binding profile](BindingProfiler.md).

~~~powershell
dotnet typed-xaml analyze .\Views\Orders.xaml --perf
dotnet typed-xaml analyze .\MyApp.sln --perf --fix --json
~~~

| Rule | Severity | What to review |
| --- | --- | --- |
| PERF001 | High | Disabled virtualization, non-virtualizing panels or plain `ItemsControl` with an item source. Check scrolling and panel choice. |
| PERF002 | High | Template `DataTrigger` or `MultiDataTrigger`. [Verify direct conditions](#verify-which-template-triggers-compile-directly) before replacing them. |
| PERF003 | Medium | Dynamic resources in templates. Keep dynamic lookup when themes can change. |
| PERF004 | Medium | Template `MultiBinding`, `PriorityBinding` or converters. Use expressions only when they preserve semantics. |
| PERF005 | Info | Ordinary bindings in templates. Consider a checked display binding. |

PERF001 considers local values and unconditional style setters, including
inherited setters. Local values win. For `ItemsPanel` references it checks
the nearest visible dictionary in the file. Static lookups respect declaration
order. Dynamic lookups can see a control's later resources. Local entries
win over merges and later merges win over earlier ones. An external
dictionary can leave a panel unclassified.

`--fix` previews local virtualization changes for `ListBox`, `ListView` and
`DataGrid` and simple display paths in explicitly typed templates in files
already using Typed XAML. It skips shared styles, custom panels, editors,
data-context changes, converters and explicit sources. Add `--apply` to
write the reviewed edits. The CLI preserves encoding, BOM and line endings.
Rebuild and exercise the views. A static scan cannot verify property types
or change notifications.

JSON schema 1 has `mode: "perf"`, `input`, `summary`, `files` and `findings`.
Totals include `projectsScanned`, `xamlFilesScanned`, `filesWithFindings`,
`totalFindings`, `bySeverity` and `byRule`. Findings identify the rule,
severity, project, file, line, column, message and suggestion. `--fix` adds
`fixes` with `ruleId`, `filePath`, line, column, `before`, `after` and `applied`.
A scan can return 0 with file read or parse warnings. With such warnings
`--fix --apply` returns 1 before writing.

### Verify which template triggers compile directly

~~~powershell
dotnet typed-xaml analyze .\MyApp.csproj --perf --verify
dotnet typed-xaml analyze .\MyApp.sln --perf --verify --json
~~~

`--verify` requires a trusted Windows project or solution and runs builds.
It asks for compiler decisions without enabling direct bindings. A PERF002
finding becomes `Info` only when every condition compiled directly for
every framework and configuration, including Debug, Release and declared
configurations. The tool checks exact locations and source hashes.
Failed builds, disabled direct bindings, additional target platforms,
WPF conditions or missing, stale or ambiguous evidence keep the finding
`High` with a reason. The JSON shape stays the same. Use `--fix` in a
separate static scan.

## Convert a binding from Visual Studio

In a project using the compiler, put the caret inside an ordinary
`{Binding}` attribute. Press **Ctrl+.** and select **Convert to `{tx:Bind}`**
or **Convert to `{Bind}`**. The action works on the open buffer, including
unsaved text. It can add a runtime type declaration based on a designer
hint. Confirm that type matches the view at runtime.

For a typo such as `Customer.Naem`, **Ctrl+.** can replace just the member
when every owning target agrees on `Customer.Name`. With
`TypedXamlValidateBindings` enabled, supported ordinary paths can keep their
WPF syntax and options. A verified repair requires sealed source types
along the path. Read-only members can be suggested for explicit `OneWay`
or `OneTime` bindings. The editor can also offer a fix in a typed dictionary
template or on a grid's row binding.

<a id="type-this-view-in-visual-studio-37"></a>

### Type this view in Visual Studio

On a class-backed page with at least one eligible binding, put the caret
on the root's `x:Class` and use **Ctrl+. → Type this view…**. Review the
runtime type, new namespace declarations and bindings left on WPF.
**Apply to view** includes unsaved text. One Undo restores the view.

The preview respects an existing root type. It can propose a scope from a
resolvable `d:DesignInstance`. For a confirmed model it can convert a
display and editor together while leaving an `ElementName` binding alone.
It keeps designer data and the runtime `DataContext` assignment intact.

Nested scopes, templates, custom converters and uncertain runtime paths
need separate review. Inline or implicit styles, local `StaticResource`
styles, `BasedOn` and triggers can redirect the data context. An inline
context menu can follow `tx:ContextMenu.InheritDataContext="True"` unless
markup redirects the placement target. Check external styles and code
that change either source. Missing targets, conflicting plans or a changed
buffer prevent the edit.

<a id="choose-a-runtime-model-38"></a>

#### Choose a runtime model

When the page has no declared type or designer data, the editor can show
constructor evidence, including its file and line.

~~~csharp
public Orders(OrderEditor model)
{
    InitializeComponent();
    DataContext = model;
}
~~~

A direct assignment from a parameter or `new OrderEditor()` can suggest the
type when all constructors agree. A cast, conditional assignment or conflicting
hint needs an explicit choice. Filter the accessible models or enter a
qualified type such as `MyApp.OrderEditor` and choose **Preview changes**.
The picker looks for concrete, non-generic top-level classes implementing
`INotifyPropertyChanged`. All owners and frameworks must agree.
For compiler-side inference see [root type from a constructor](DataType.md#infer-the-root-type-from-a-constructor).

### Preview compact syntax conflicts

~~~powershell
dotnet typed-xaml analyze .\MyApp.csproj --compact-preview
dotnet typed-xaml opt-out .\MyApp.csproj --properties
~~~

The first command builds a project or solution and reports possible
conflicts per framework without editing. The second previews a project
setting. See [compact opt-outs](Upgrade2.md#upgrade-an-existing-project)
for the other choices.

Keep qualified names when a custom control owns `DataType` or `Row`,
a short type is ambiguous, or an in-scope extension could hide `Bind`,
`Call` or `Visible`. Keep `tx:Column` when `Column` resolves elsewhere.
Short `SelectedItems` needs a direct typed binding on the stock `ListBox`
or `DataGrid`. The preview cannot prove every edit safe.

### Shorten an existing view

Use **Ctrl+. → Use compact spelling 'Bind'** on `tx:Bind`, or the
corresponding action on a property. The editor compares prepared markup
and generated C# across loaded targets. A successful edit keeps other
attributes, formatting and namespace declarations. Each is one Undo step.

| Explicit | Compact | Setting |
| --- | --- | --- |
| `{tx:Bind Draft.Name}` | `{Bind Draft.Name}` | `TypedXamlImplicitExtensions` |
| `{tx:Call SaveAsync()}` | `{Call SaveAsync()}` | `TypedXamlImplicitExtensions` |
| `{tx:Visible CanEdit}` | `{Visible CanEdit}` | `TypedXamlImplicitExtensions` |
| `tx:StackPanel.Spacing="8"` | `Spacing="8"` | `TypedXamlImplicitProperties` |
| `Grid.Row="1"` on a direct grid child | `Row="1"` | `TypedXamlImplicitProperties` |

### Navigate between XAML and C#

- On a property in `{tx:Bind Owner.Name}` or a supported expression, choose
  **Ctrl+. → Go to Definition**. In C#, use **Find References in XAML** to
  pick a location. Reopen Quick Actions if the document changes.
- In XAML, **F12** opens a verified declaration and **Shift+F12** lists
  reads in **Output → Typed XAML references** when Visual Studio routes
  the shortcut to the extension. C# keeps its own shortcuts.
- Navigation uses loaded owners and target frameworks. It covers supported
  instance properties in the same project. Ordinary WPF bindings, string
  literals and metadata-only declarations are outside this search.
- In `StaticResource` or `tx:Resource` use **F12** for the key declaration.
  On [TX0234](Diagnostics.md#tx0234), **Ctrl+.** can replace just the key
  when there is one compatible choice. Save shared dictionaries first.

### Complete a typed property path

Use **Edit → IntelliSense → List Members** (usually **Ctrl+Space**) on
`Owner.` in `{tx:Bind Owner.Name}`. Press **Tab** to replace just the
member. A dot requests members and further typing filters the list.
It uses the current buffer and the properties shared by loaded targets.
`tx:Scope.DataType` or `x:DataType` is enough for the source type.

### Typed XAML editor tools

| Context | What to try |
| --- | --- |
| Expressions | Request members after `Owner.` or `Owner?.` in `tx:Expression`, `tx:Format`, `tx:Visible` or `tx:Not`. Simple property patterns also support completion. |
| Commands and names | Request compatible methods and arguments in `tx:Call` or same-scope elements in `tx:Label.For`. |
| Resources | Request styles and data templates compatible with the receiving control and item type. |
| Columns | Complete `Column.Bind` and `tx:DataGrid.Columns` against the known row type. |
| Quick Info | Hover a member for its type, declaring type and XML summary. With direct bindings and reporting enabled, hover a path or option for its TX0241 decision. |
| Diagnostics | The Error List groups matching findings from loaded targets and identifies partial coverage. Check the full build when targets are still loading. |

Completion can add `xmlns:tx="urn:typed-xaml"` in the same Undo step
when the canonical prefix is missing. Existing local and project mappings
take precedence. Use **Ctrl+.** for the declaration alone. For coloring,
open **Tools → Options → Environment → Fonts and Colors → Text Editor**
and look for **Typed XAML**.

<a id="check-sourcegen-dependencies-before-switching-to-native"></a>
<a id="switch-one-project-to-native"></a>

## Upgrading project settings

For current projects see the [3.x checklist](Upgrade3.md) and
[compact syntax defaults](Upgrade2.md). C# projects coming from 0.x can
remove `TypedXamlBackend` and `TypedXamlTargetLanguage`. `Native` remains
accepted. Selecting SourceGen now produces [TX0317](Diagnostics.md#tx0317).
For projects still on that backend, follow the
[0.9.0 migration steps](https://github.com/rosapanter98/typed-xaml-wpf/blob/v0.9.0/docs/Migration.md)
before switching. See also [earlier releases](SourceGen.md).

| Previous name | Current name |
| --- | --- |
| `TypedXamlNativeTimeoutSeconds` | `TypedXamlCompilerTimeoutSeconds` |
| `TypedXamlNativeMappingTimeoutSeconds` | `TypedXamlMappingTimeoutSeconds` |
| `TypedXamlNativeReuseCompilerProcess` | `TypedXamlReuseCompilerProcess` |
| `TypedXamlNativeSkipPeerAssemblies` | `TypedXamlSkipGenerators` |
| `TypedXamlNativeReadyToRun` | `TypedXamlReadyToRun` |

The old names still work. Rename the setting in the project or shared props
and keep its value. Different values under both names produce
[TX0302](Diagnostics.md#tx0302). Keep only the current name.

For grid rows, use `tx:DataGrid.RowType` once or
[infer from `ItemsSource`](SimpleXaml.md#infer-a-row-type-from-itemssource).
The aliases `tx:Grid.RowType` and `tx:RowType` still work. Replace the
development-only `tx:Form.IsReadOnly` with `tx:Form.IsTextReadOnly`. That
option affects text editors only.

## Eject a Native project

Use `eject` to remove the core package from one SDK-style C# project.
Save the original files in version control first.

~~~powershell
dotnet typed-xaml eject .\MyApp.csproj
~~~

Review the proposed files. Enable optional views you intend to keep before
running the export. They must participate in the build. For example, set
`$env:CheckoutIncludeVerification = 'true'` to include the Checkout sample's
verification views.

- Ejection requires an unconditional direct `TypedXaml.Wpf` package reference
  and matching exports across frameworks in the default build configuration.
- It checks shared pages in referenced projects and enclosing solutions up to
  the Git root for default, Debug and Release configurations on the default
  platform. Check outside consumers and custom configurations separately.
  An external linked page needs manual migration. Split shared pages if
  owners need different output.
- Eligible simple paths become literal `{Binding}` with resolved options.
  Implicit paths require sealed, notifying CLR receivers. For an immutable
  snapshot use `Mode=OneTime` explicitly to avoid [TX0215](Diagnostics.md#tx0215).
- Expressions and paths requiring typed semantics keep app-local C# adapters
  next to the exported XAML. Explicit `Compile` lists get entries for
  active adapters. Keep optional C# and XAML inputs under matching conditions.
- A project using `BindingBatch` gets `TypedXaml.Ejected.BindingBatch.cs`
  so `Begin` calls remain valid. WPF then delivers notifications normally.
  The export preserves supported designer hints and follows the prepared
  runtime behavior of ignored designer elements.

Run `dotnet typed-xaml eject .\MyApp.csproj --apply` to write the views,
remove the reference and rebuild from fresh artifacts. A failed build or
a remaining resolved compiler dependency triggers rollback. Rebuild with
your custom switches and exercise the changed views. Removing the compiler
doesn't replace controls or libraries used directly by the application.

## Development builds

### Install the tool from a workflow build

Extract `typed-xaml-wpf-tooling-<attempt>` from a successful release
verification run. Supply the directory containing the tool package and the
version on that package to the local installation command.

~~~powershell
dotnet tool install TypedXaml.Wpf.Tool --local --version $version --add-source $artifactDirectory
~~~

## Try the development tool from source

From a Windows clone with the SDK selected by `global.json`, publish once.
Switch to the app's repository before scanning to use its SDK settings.

~~~powershell
git submodule update --init --recursive
$tool = Join-Path $env:TEMP 'typed-xaml-migration-tool'
dotnet publish ./src/TypedXaml.Wpf.Tool/TypedXaml.Wpf.Tool.csproj -c Release -o $tool
Set-Location C:\src\MyApp
dotnet "$tool/TypedXaml.Wpf.Tool.dll" analyze .\MyApp.csproj
~~~

### Run the tool's own regression suite

From the repository root, supply a fresh absolute output path to the
[migration smoke test](../eng/Test-WpfMigrationTool.ps1).

~~~powershell
pwsh ./eng/Test-WpfMigrationTool.ps1 -OutputRoot $run
~~~

Add `-LibraryPackage $archive` to build and run the converted app and
repeat the check after ejection. Use `-LegacyLibraryPackage $legacyArchive`
for older analyzer behavior and `-ConsumerSdk` with `-ConsumerDotNetRoot`
for a separate consumer SDK installation.
