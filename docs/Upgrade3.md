# Upgrading to TypedXaml.Wpf 3.10

WPF bindings remain the default. Keep your view models, `DataType` declarations
and ordinary `{Binding}` expressions. The core package adds no runtime DLL.
The optional Controls package adds one assembly.

| Starting point | What to check |
| --- | --- |
| 1.x | Review [compact syntax and how to opt out](Upgrade2.md) before upgrading. |
| 2.x | Review [six new two-way defaults and duration input](#4-control-defaults) if you use Controls. |
| 3.0 preview | Rebuild libraries that expose [generated task commands](#validate-a-form-and-cancel-an-async-command) and their callers. Also check the RC1 changes below. |
| 3.0 RC1 | Review [direct edits](#1-opt-in-direct-bindings), [component data contexts](#2-reactive-component-authoring) and [Controls](#4-control-defaults). |
| 3.0.0 through 3.3.0 | Check grid alignment, formatted edits and [direct interpolation culture](#direct-formatting-in-35). |
| 3.5.0 | Review the new [3.6 capabilities](#whats-new-in-36) and optional direct-binding coverage below. |
| 3.6.0 | Check [the new grid, Controls, localization and editor features](#whats-new-in-37). |
| 3.7.0 | Review [new defaults and opt-in features](#whats-new-in-38), especially generated Boolean columns and migration previews. |
| 3.8.0 | Check [grid search, form handlers and profiling](#whats-new-in-39). |
| 3.9.0 | Check [dependent notifications and binding types](#whats-new-in-310). For direct bindings, review [rendering and repeated updates](#rendering-and-repeated-updates). |

Update the packages together. Worker text batching and the shared
dispatcher queue remain opt-in.

## Install 3.10.0

Update the package references your WPF project already uses. If you use a local
build, add its package folder to your NuGet sources first.

```powershell
dotnet add package TypedXaml.Wpf --version 3.10.0
# Only if the app uses the optional controls
dotnet add package TypedXaml.Wpf.Controls --version 3.10.0
```

## What's new in 3.10

Rebuild with your existing settings first. [TX0247](Diagnostics.md#tx0247)
warns when a computed value in the view can go stale after a Toolkit property
changes. [TX0248](Diagnostics.md#tx0248) rejects incompatible values bound to
custom dependency properties when the compiler can prove the mismatch.
Check the selection and item types before adding a converter. For conversions
registered dynamically at startup, use an explicit `Converter` or leave that
property on ordinary `{Binding}`.

Edits in a project with `TX0210`, `TX0246` or `TX0247` can now reuse
[unaffected prepared pages](NativePublication.md). The build rechecks the
page with the warning. The compiler worker can reuse verified metadata
references. On eligible SDK builds WPF also uses a reference assembly for
its temporary markup pass. If a custom build inspects the temporary method
bodies, set `TypedXamlMarkupReferenceAssembly` to `false`. The final application
assembly still contains its implementation. Grids with multiple
[summaries](GridEditing.md#summarize-the-filtered-rows) can also skip
columns unrelated to an edit.

For [generic child controls](WpfCompatibility.md#generic-controls), use
`tx:TypeArguments="local:Supplier"` or infer a type with
`tx:TypeArguments="Auto"` and a typed collection. Existing handwritten
subclasses and WPF's `x:TypeArguments` on generic roots keep working.

Use the Debug profiler to [explain a disabled button](BindingProfiler.md#explain-a-control).
In Visual Studio 2026 press **Ctrl+.** on the control's name to copy a Watch
expression. You can also navigate to a Toolkit command's guard or handler.
Before switching on direct bindings across an app,
[compare one interaction](BindingProfiler.md#verify-a-wpf-interaction)
in both modes with the new `verify` command.

Two optional Controls APIs change how data reaches a view.
[PagedRows](LargeData.md#page-a-read-only-grid) fetches a window of rows
from a provider. A compact column can use `Bind="Name"` for a row property
or `Bind="Value.Name"` to make the wrapper explicit. Locate a selection by
key with `LoadByKeyAsync`. [LatestSnapshot](LargeData.md#show-the-latest-reading)
delivers the newest complete reading to the UI. Existing lists and
property notifications keep their current behavior.

### Rendering and repeated updates

The [direct binding option](#1-opt-in-direct-bindings) enables compiled
display templates and formatted value reuse. The [read-only cell renderer](GridEditing.md#direct-display-cells)
and shared dispatcher queue each require a separate opt-in. The
[3.10 measurements](BindingComparison.md#templates-and-read-only-grids-in-310)
show where those options helped and when to leave them off.

The [match host](ControlFlow.md#match-on-a-runtime-type) can reuse simple
display branches. Switching branches discards the old editor. Reloading
the same view with its data context intact preserves the active editor.

### Compiled display templates

For a typed `DataTemplate` with simple text bindings, the compiler can
emit C# that constructs the visual tree. For example, this card shares its
literal background brush and reuses its padding and corner radius.

~~~xml
<DataTemplate DataType="{x:Type local:Loan}">
    <Border Background="#FFF1F5F9" Padding="6,3" CornerRadius="3">
        <StackPanel>
            <TextBlock Text="{tx:Bind Equipment}" FontWeight="Bold" />
            <TextBlock Text="{tx:Bind Supplier}" />
        </StackPanel>
    </Border>
</DataTemplate>
~~~

The generated host supports a small set of WPF panels, borders, text and
simple line icons. Literal brushes and eligible path geometries are frozen.
Culture-sensitive labels use a `TextBlock` subclass that follows the regular
implicit `TextBlock` style through a dynamic resource. WPF reports a local
style value on those labels. A direct `OneTime` string keeps its snapshot
across language changes until the data context changes.
Template triggers, named elements and unsupported markup keep the existing
template path. Use the `TX0241` report to find `compiled-template` decisions.

### Batch synchronous UI changes

Enable the [shared queue](#coalesce-worker-updates-across-views-in-35-experimental)
and direct bindings in the project that owns the view.

~~~xml
<PropertyGroup>
  <TypedXamlDirectBindings>true</TypedXamlDirectBindings>
  <TypedXamlSharedDispatcherQueue>true</TypedXamlSharedDispatcherQueue>
</PropertyGroup>
~~~

~~~csharp
using (TypedXaml.Wpf.BindingBatch.Begin(Dispatcher))
{
    foreach (var quote in incomingQuotes)
        model.Price = quote.Price;
}
~~~

The source still raises every notification. Eligible displays read the latest
value when the outermost scope closes. Many writes to the same price can
therefore cost one read per listener. Changes to different records still
require separate reads. Direct two-way bindings, lists feeding two-way
selectors and data triggers keep their synchronous UI behavior.

Use the owning UI dispatcher. Close the scope before awaiting, opening a
dialog or pumping dispatcher work. If a getter fails, disposal can throw.
The scope lives in the consuming assembly. The stock verification build
and a project converted with `eject` keep the calls and omit coalescing.

### Skip updates from inactive branches

If a frequently changing property only matters some of the time, try this
pair of settings and measure a representative interaction.

```xml
<PropertyGroup>
  <TypedXamlDirectBindings>true</TypedXamlDirectBindings>
  <TypedXamlActiveBranches>true</TypedXamlActiveBranches>
</PropertyGroup>
```

```xml
<TextBlock Text="{= IsLive ? LiveLabel : SavedLabel}" />
```

While `IsLive` is false, a notification for `LiveLabel` alone can skip the
read. Switching `IsLive` back to true reads the latest value. The guard and
properties used on both sides stay active. The same rule applies to the
Boolean `&&` and `||` operators. Escape `&&` as `&amp;&amp;` in XML.
Nested decisions can also skip an inactive value.

```xml
<TextBlock Text="{= IsLive ? (HasPrice ? PriceLabel : PendingLabel) : SavedLabel}" />
<tx:If When="{= IsLive &amp;&amp; HasPrice}">
    <Button Content="Refresh" />
</tx:If>
```

When the view shows the saved value, changes to `HasPrice` alone do no
work in either expression. While live and waiting for a price, changes
to `PriceLabel` can still be skipped. A notification for an intermediate
computed property can wake the expression when it affects the current
value. Keep the normal notifications for other consumers of that property.

This applies to eligible direct expressions. Direct `MultiDataTrigger`
conditions on simple properties can also skip work when every use of a
property depends on the same earlier test. Eligible `tx:If` and `tx:Load`
conditions use the view's data context. A template, a redirected data
context or an unresolved style can keep a condition on WPF. If application
styles or code change an ancestor's `DataContext` at runtime, keep the
optimization off for that view. The compiler can only inspect the scopes
it can see at build time. Ordinary WPF bindings, nested trigger paths and
expression Hot Reload retain their existing behavior.
Use side-effect-free getters and raise notifications for each computed
property that changes. Resolve [TX0247](Diagnostics.md#tx0247) before timing the change.

Tracking a condition adds work when every update matters. Leave
`TypedXamlActiveBranches` off (the default) for those views, or remove
that setting to keep direct bindings without the optimization.

## What's new in 3.9

Existing grids still filter the view on search. Text headers still apply changes
on the next dispatcher turn by default. To reduce repeated refreshes, opt into
[`FilterHeaderDelay`](GridEditing.md#filter-from-the-column-headers).
Use [`SearchMode="Find"`](GridEditing.md#find-a-row-without-hiding-the-others)
to reveal a matching row while keeping the current selection and totals.
[`FilterMin` and `FilterMax`](GridEditing.md#filter-a-range-of-numbers-or-dates)
let you bind inclusive numeric or date limits without parsing formatted text.
The optional Controls package can [fill a selection down](GridPaste.md)
from the first row with the existing application transaction handler.

For [guarded selection](Forms.md#protect-a-draft-when-switching-rows),
the compiler can generate comparisons for common scalar keys. The form
still checks the destination before and after saving.
To remove delegate casts from a form, use [typed handlers](Forms.md#bind-typed-validation-and-save-handlers)
on the view model. [Share a draft guard](Forms.md#share-one-draft-guard-across-commands)
when a button and a shortcut both navigate away from a record.

The Debug [binding profiler](BindingProfiler.md) now captures compiled
trigger transitions and dispatcher waits. To compare runs, use
`dotnet typed-xaml profile after.json --compare before.json`.
Recapture both runs with version 3.9 for per-binding deltas. The CLI can
still read older reports. In Visual Studio 2026, use F12 on an entry in
the original version 2 JSON to open the matching XAML.

Use `dotnet build -p:TypedXamlBuildProfile=true` to see how many pages the
compiler reused and why it ran. A local build with supported SDK generators
can reuse the compiler in the same MSBuild process. To keep a fresh process
for each compilation, set `TypedXamlReuseCompilerProcess` to `false`.

For a trusted .NET 10 WPF app, [watch saved expression edits](ExpressionHotReload.md)
with `dotnet typed-xaml watch Loans.csproj`. This experiment supports a small
set of one-way expressions. Rebuild for a change to the binding inputs.

## What's new in 3.8

Existing views can keep their markup. Generated Boolean checkboxes now
center in tall rows, including while editing. Explicit WPF column styles
remain in control. Replacing a row in place can update summaries without
enumerating the whole view.

- **Migration.** Update the CLI and extension with the compiler. Review
  [constructor evidence or choose the model](Migration.md#choose-a-runtime-model-38).
  Automatic conversion now covers more formatting and Boolean visibility
  cases. Preview changes before applying them. To adopt a check in CI
  with known failures, [record a baseline](Migration.md#fail-ci-only-for-new-broken-bindings-38).
- **Forms.** Keep the current discard prompt or supply a
  [save handler](Forms.md#protect-a-draft-when-switching-rows). Use a stable
  selection key when saving replaces the rows. Enable individual field
  reverts with `ChangeSummary.AllowRevert`.
- **Conditional content.** Use [Boolean expressions](ControlFlow.md) in
  `tx:If` and `tx:Load`. On an enum `tx:Switch`, set `Exhaustive="True"`
  to find named values without cases.
- **Grids.** Enable [filter headers](GridEditing.md#filter-from-the-column-headers)
  or defer changes to bound filters. For [rectangular paste](GridPaste.md),
  supply a single handler in the optional Controls package. The application
  decides when all proposed changes are valid and commits them together.
- **Diagnostics.** [Profile measured binding sites](BindingProfiler.md)
  in a Debug build. The [expression Hot Reload experiment](ExpressionHotReload.md)
  uses saved XAML and the repository watch driver. It has a narrower
  scope than general WPF Hot Reload.

To return to 3.7, remove the new grid and form options, revert expression
guards to Boolean properties, remove `Exhaustive`, and stop any expression
watch session. Remove profiler calls and update CI commands before reverting
your package, tool and extension versions. Rebuild and verify your views.

## What's new in 3.7

Existing views need no new project switches. Build them first. Then try
one change at a time using the [Checkout grid](../samples/EquipmentCheckout/Verification/Grid37Probe.xaml).

- Search [nested paths and lookup labels](GridEditing.md#search-and-sort).
  A key-backed lookup still filters by the stored key. Test a missing customer,
  a renamed supplier and a pending edit. Numeric expression summaries use
  unrounded values, including rows outside the viewport.
- For a read-only grid with one selected row, [guard a draft](Forms.md#protect-a-draft-when-switching-rows)
  with an explicit two-way selection binding and link changed fields to their
  editors. [Scope palette gestures](Controls.md#navigation-and-commands) to
  an ancestor. Remove duplicate host input bindings for those gestures.
- Pass typed arguments to [localized labels](SimpleXaml.md#format-localized-labels).
  When translation checking is enabled, keep the same placeholder indices
  across cultures. Translators can reorder them.
- Pair the 3.7 VSIX with the 3.7 compiler for
  [Type this view…](Migration.md#type-this-view-in-visual-studio-37).
  The preview describes changes to the current buffer. Check the runtime
  type and the bindings kept in WPF before applying it.

To roll back a version-only upgrade, restore the previous package references
and rebuild. Before returning to 3.6, undo any 3.7-only syntax. In particular,
remove the guard and restore your original selection update trigger together,
restore host keyboard bindings and move calculated summaries to row properties.
Keep any supported migration edits you have verified against the old compiler.

## What's new in 3.6

- **[Direct DataGrid cells](GridEditing.md#direct-display-cells)** follow eligible paths such as `Name`, `Customer.Name`, and read-only inline expressions such as `<Column Bind="{= Price * Quantity}" Format="N2" />` or `{= $'{First} {Last}'}`. The display cell tracks changes across operands and dotted hops.
- **[Compiled trigger conditions](#direct-datagrid-cells-and-datatriggers-in-36)** support path and `{= ...}` expression conditions in `DataTrigger` and `MultiDataTrigger` in inline styles and on named children of a data template, including dotted hops.
- **[`tx:Match`](ControlFlow.md#match-on-a-runtime-type)** selects a branch by CLR type. Each `tx:When` narrows the data context. The compiler checks whether the branch can run.
- **[Theme parity](SimpleXaml.md#verify-theme-dictionary-parity-with-txthemegroup)** compares explicit keys, implicit control styles and implicit data templates across dictionaries in the same `tx:ThemeGroup` (`TX0242`).
- **[Localization](SimpleXaml.md#localize-strings-with-txlocsource-and-txloc)** checks `{Loc SaveButton}` against `tx:LocSource` (`TX0243`). Keep using the C# designer property name even when the underlying key contains spaces or punctuation. Enable `TypedXamlCheckTranslations` to warn about missing strings in existing satellite files (`TX0244`).
- **Parameterized calls** can pass literals, enum members, named arguments and nested properties, for example `{Call Export('csv', true)}`.
- **[Performance analysis](Migration.md#analyze-performance-and-allocations)** checks virtualization, template bindings and resources. Run `dotnet typed-xaml analyze MyApp.sln --perf --json`, or preview suggested `PERF001` and `PERF005` edits with `--perf --fix`. Review the preview before adding `--apply`. Measure the effect in your own application.

Visual Studio offers completions for the new syntax, suggests corrections for
localization keys (`TX0243`), inserts missing theme resources from a peer
dictionary (`TX0242`), and navigates typed properties in grid paths and trigger
conditions. Editor support follows the capabilities of the referenced compiler.

### Check an existing grid

Generated single-line column text is now vertically centered in display
and edit mode. Check tall rows for any padding you added to compensate for
the old alignment. Native WPF columns and custom editing templates keep
their own alignment.

Use `<Column Bind="Rate" Editable="True" Format="N2" />` to show two
decimal places while editing the original number. Copying a formatted
cell or a bound lookup gives the displayed text. If a spreadsheet or
importer expects a raw number or a key, supply an explicit
`ClipboardContentBinding="{Binding Rate}"` or `"{Binding SupplierId}"` on
the corresponding column.

Try [filters and summaries](GridEditing.md#summarize-the-filtered-rows)
and [tracking unsaved changes](Forms.md#track-unsaved-input) after the
version-only upgrade works. Before rolling back to 3.3.0, revert any
XAML that uses the new options.

---

## 1. Opt-in direct bindings

If you enabled direct bindings in RC1, WPF now handles edits unless you
also enable `TypedXamlDirectTwoWayBindings`. To try display bindings and
see which properties use WPF, add this to your `.csproj`.

```xml
<PropertyGroup>
  <TypedXamlDirectBindings>true</TypedXamlDirectBindings>
  <!-- Experimental. Send edits to the model through generated setters. -->
  <TypedXamlDirectTwoWayBindings>false</TypedXamlDirectTwoWayBindings>
  <!-- Optional: emit TX0241 coverage per view and a reason for each binding -->
  <TypedXamlDirectBindingsReport>true</TypedXamlDirectBindingsReport>
</PropertyGroup>
```

`TypedXamlDirectBindings` alone covers display bindings (`OneWay` and `OneTime`).
WPF keeps handling edits. Set `TypedXamlDirectTwoWayBindings` to `true` to include
the two-way controls listed below. It is experimental, and has no effect
without `TypedXamlDirectBindings`.

### Upgrade and rollback

Start by changing only the package version. Match the Controls version if you
use it. Keep direct bindings off and exercise an existing edit, validation
error, save and cancel. Then enable direct bindings and the report above,
rebuild and compare the same actions. Check the output for `TX0241`.

A direct target keeps no persistent WPF binding expression for that property. Keep ordinary
`{Binding}` on properties where application or control code calls
`GetBindingExpression`, `UpdateSource` or `UpdateTarget`. WPF owns two-way
edits on notifying paths inside a declared `BindingGroup` or `ItemBindingGroup`
so that commit and cancel act on the same pending values. In inline DataGrid
cell and row detail templates, pending text edits also use WPF so a row can
commit before focus moves. Explicit `UpdateSourceTrigger=PropertyChanged`
without a delay remains eligible for direct updates outside declared groups.
Use ordinary WPF bindings for groups introduced only at runtime, editors
defined in shared templates outside the group or writes to non-notifying models.

To return to the default path, remove `TypedXamlDirectBindings` or set it to
`false` and rebuild. To roll back a version-only upgrade, restore your previous
package references and rebuild. Revert any use of 3.0-only component attributes
or syntax before returning to 2.x. For example, replace `Editable="True"` on
string and non-nullable Boolean columns with `IsReadOnly="False"`. Use WPF
columns for [numeric and nullable edits](SimpleXaml.md#edit-compact-columns)
when rolling back. Restore the previous CLI version if you updated it.

### Eligible bindings

- `OneWay` and `OneTime` `{Bind Path}` (single-hop and multi-hop `Order.Customer.Name`, null-safe)
- `{= CSharpExpr}` inline expressions, `{Visible Flag}`, `{tx:Not Flag}` use generated C# when supported
- With `TypedXamlDirectTwoWayBindings`, `TwoWay` on:
  - `TextBox.Text` (`LostFocus`, `PropertyChanged`, and `Debounce=200`)
  - `CheckBox` / `ToggleButton.IsChecked`
  - `Slider` / `ScrollBar.Value`
  - `ListBox` / `ComboBox` / `Selector` (`SelectedItem`, `SelectedIndex`, `SelectedValue`)
  - `DatePicker.SelectedDate`
  - `Expander.IsExpanded`
- Inline `DataTemplate`s (`__TxDirectTemplate_*` with `BindingOperations.DisconnectedSource` recycling guards)
- `StringFormat`, `FallbackValue`, and `TargetNullValue` (strings, booleans, numerics, enums)
- Automatic `PresentationSource` detach and reattach. Clearing the data context restores the dependency property default or applies `FallbackValue`. Reattaching to the same model preserves `OneTime` snapshots and pending single-property `LostFocus` edits when the underlying text has not changed.

An edit that waits for `Debounce` is written to its own model if the view closes or its data context changes first.

In 3.3, a direct two-way `TextBox` uses a temporary WPF `OneTime` binding
when incoming text changes and undo is enabled. Its source is the string
already read by the generated code. This clears the previous edit history
without changing `IsUndoEnabled` or `UndoLimit`. A synchronous `TextChanged`
handler can see the temporary binding. Generated code removes it before
returning unless the handler replaced it. Custom subclasses keep their own setter.

A model echo of the same text preserves Undo and Redo. Like WPF, reusing an
editor across two rows with **identical text** can also retain history.
Use [editors created on demand](SimpleXaml.md#edit-compact-columns) when
each row needs a fresh edit session.

By default, each matching worker notification on a direct listener queues
a separate callback at `DispatcherPriority.Normal`. A callback reads the
current value when it runs. Two changes can therefore cause two reads of
the same value. When a row is rebound, its old listener releases the model
and view even if the dispatcher still has a callback queued for it.

### Batch worker text updates in 3.2 (experimental)

For dashboards where only the latest value matters, opt in per project.
Leave this off if every read or its order relative to other dispatcher
callbacks matters.

```xml
<PropertyGroup>
  <TypedXamlDirectBindings>true</TypedXamlDirectBindings>
  <TypedXamlBatchWorkerText>true</TypedXamlBatchWorkerText>
</PropertyGroup>
```

```xml
<TextBlock Text="{tx:Bind Borrower, Mode=OneWay}" />
```

While one refresh is queued, further worker notifications for the same
property share that refresh. The UI thread reads the current value when the
callback runs. This can skip intermediate getter calls even across unrelated
dispatcher callbacks. It does not change what other model subscribers receive.

Only direct listeners observing a single property for one-way
`TextBlock.Text` displays qualify. Nested paths, expressions, editors and
mixed listeners keep ordinary delivery. UI-thread notifications still run
immediately. Wildcards and custom event arguments get their own deliveries.
Remove `TypedXamlBatchWorkerText` or set it to `false` and rebuild to restore
one callback per matching event.

### Direct formatting in 3.5

In 3.5, a direct display can handle composite `StringFormat`,
interpolated strings and more Boolean-to-`Visibility` expressions. Run with
`TypedXamlDirectBindingsReport` to check which expressions qualify.

Check prices and dates if the UI thread's culture differs from the view's
`Language`. A direct interpolation such as `{= $"{Price:N2}"}` follows the
target's `Language`, including changes at runtime. A C# interpolation on the
WPF expression path uses the thread culture. Pass an explicit culture to
`string.Format` when the choice must be independent of the binding engine.
Unformatted text bindings to `DateOnly`, `TimeOnly` and `DateTimeOffset`
use WPF's converters to preserve their handling of midnight and minimum values.

### Coalesce worker updates across views in 3.5 (experimental)

For grids and item templates with high-frequency worker notifications across
many realized rows, opt in per project to coalesce `Dispatcher.BeginInvoke`
calls and per-listener property bursts on a shared per-dispatcher queue.
Leave this off if every intermediate worker read or its order relative to
other dispatcher callbacks matters.

```xml
<PropertyGroup>
  <TypedXamlDirectBindings>true</TypedXamlDirectBindings>
  <TypedXamlSharedDispatcherQueue>true</TypedXamlSharedDispatcherQueue>
</PropertyGroup>
```

While a drain is queued on a dispatcher, worker notifications across views
and templates share that drain and coalesce repeated updates per property
on each listener. For view and template listeners, custom
`PropertyChangedEventArgs` subclasses keep their own deliveries.
UI-thread notifications still run synchronously outside an explicit
[batch scope](#batch-synchronous-ui-changes).
For a coalesced property the first pending notification supplies the logical
execution context, and the getter reads the current value on the dispatcher.
The dispatcher keeps its own culture and synchronization context. A producer
that suppresses execution context flow uses the dispatcher's context.
The shared queue takes precedence over `TypedXamlBatchWorkerText`. Turn off
both options and rebuild to restore one dispatcher callback per matching
event on those listeners.

Direct grid cells already combine repeated worker updates into one pending
read per cell. In 3.7 the shared queue also lets different cells share a
dispatcher callback. Recycled cells discard stale work. The option remains
off by default.

Starting in 3.9, compiled data triggers can also share the dispatcher
callback when this option is on. Recheck applications that rely on
interleaving worker changes with other dispatched work.

### Direct DataGrid cells and DataTriggers in 3.6

Enable `<TypedXamlDirectBindings>true</TypedXamlDirectBindings>` in a project
with class-backed native views. The setting remains opt-in. Use
`TypedXamlDirectBindingsReport` to see the route for each binding (`TX0241`).

A compact `<Column Bind="Customer.Name" />` can update its display through
generated property accessors. The cell follows `INotifyPropertyChanged` at
each notifying level, drops old subscriptions on replacement and shows an
empty value for a missing customer. Read-only expression columns such as
`<Column Header="Total" Bind="{= Price * Quantity}" Format="N2" />` and
`<Column Header="Name" Bind="{= $'{First} {Last}'}" />` (including dotted hops
such as `Customer.Discount * Price`) also compile directly into the cell's
`TextBlock`, update live on UI and worker threads, and copy formatted text
using the grid's `Language`. Editing and the clipboard on path columns keep
their WPF bindings. If your app replaces a path column's `Binding` in code,
WPF also handles display for that column. See
[eligibility and fallback](GridEditing.md#direct-display-cells).

In a typed `DataTemplate` or `HierarchicalDataTemplate`, generated C# can
evaluate a `DataTrigger` or a `MultiDataTrigger` with two or more conditions,
using simple paths, `{= ...}` (or `{Bind = ...}`) expressions, or a mix of both.
An ordinary WPF property trigger applies the setters, so clearing a local
value or binding restores the active trigger immediately.
Put the trigger in an inline `Style.Triggers` on the child, or use
`DataTemplate.Triggers` with a named target in the template. Amounts over
100 turn the label crimson. An overdue loan also gets a bold label if it
hasn't been archived and the customer has a positive balance.

```xml
<DataTemplate DataType="{x:Type local:Loan}">
    <TextBlock x:Name="Label" Text="{Bind Title}">
        <TextBlock.Style>
            <Style TargetType="TextBlock">
                <Style.Triggers>
                    <DataTrigger Binding="{= Amount > 100}" Value="True">
                        <Setter Property="Foreground" Value="Crimson" />
                    </DataTrigger>
                </Style.Triggers>
            </Style>
        </TextBlock.Style>
    </TextBlock>
    <DataTemplate.Triggers>
        <MultiDataTrigger>
            <MultiDataTrigger.Conditions>
                <Condition Binding="{Bind IsOverdue}" Value="True" />
                <Condition Binding="{= !IsArchived &amp;&amp; Customer.Balance > 0}" Value="True" />
            </MultiDataTrigger.Conditions>
            <Setter TargetName="Label" Property="FontWeight" Value="Bold" />
        </MultiDataTrigger>
    </DataTemplate.Triggers>
</DataTemplate>
```

Each condition reads a simple row property (`{Bind Name}` or `{tx:Bind Name}`)
or an eligible compiled expression (`{= Amount > 100}`, `{= Status != RowState.Closed}`,
`{= Customer?.Address?.Zip == '10001'}`, or `{Bind = ...}`) and compares it to
a literal. Supported comparison types include `bool`, `string`, `int`, `long`,
enums and nullable forms of the value types. Dotted hops track
`INotifyPropertyChanged` along each intermediate object and detach replaced
owners cleanly. Setters can assign literal values to `Foreground`,
`Background`, `Opacity`, `Visibility`, `FontWeight`, `FontStyle`,
`TextDecorations` and `IsEnabled`. Later matching setters win. A named
template setter can override a literal on its target. An inline style trigger
that competes with a local value stays on WPF, as do bindings on the affected
property, actions, dynamic resources, and expressions that need collection
`.Count` signals or `string.Format`. A misspelled typed path or invalid
expression still produces a compile error (`TX0215` / `TX0201`).

Raise `PropertyChanged` for each condition whose value changed. If `IsOverdue`
is computed from `Due`, changing the date should also notify `IsOverdue`.
A direct trigger reuses the last value of any condition that did not notify.
When WPF disconnects a recycled item, the trigger drops queued updates
from the previous row and evaluates the new row on reconnection.
If you replace a child's inline style, its trigger stops listening.
Reusing that style on another child makes it follow that child's
`DataContext`. Named template triggers continue to follow the template item.
See the [direct cell and trigger measurements](BindingComparison.md#direct-cells-and-triggers-in-36).

### Select by nullable value in 3.2

With both direct binding options enabled, the compiler can handle a
single-select `ListBox` or non-editable `ComboBox` and its selection together.
For example, `LoanNumbers` can contain `int` values and `LoanNumber` can be
`int?`. Clearing the selection writes `null`.

```xml
<ListBox ItemsSource="{tx:Bind LoanNumbers}"
         SelectedItem="{tx:Bind LoanNumber, Mode=TwoWay}" />
<ComboBox ItemsSource="{tx:Bind Suppliers}" DisplayMemberPath="Name"
          SelectedValuePath="Id" SelectedValue="{tx:Bind SupplierId, Mode=TwoWay}" />
```

For `SelectedValue`, use a stable, read-only or init-only key on a sealed,
non-notifying item. The key must match the underlying type of the nullable
property. Use one property for the key and one for the selection. The compiler
keeps ambiguous pairs on WPF. TX0241 on `ItemsSource` includes the reason the
selection fell back when available.

Direct edits read back the value accepted by the setter. If a setter silently
rejects or normalizes a key, the direct selector restores the accepted selection.
WPF can leave the clicked row selected. Use ordinary `{Binding}` for both
properties if the application depends on that behavior or changes selection
mode through external styles or code.

### When WPF handles the binding

Check [TX0241](Diagnostics.md#tx0241) for each binding decision. WPF handles
`Popup.IsOpen`, an `ItemsSource` whose selection or editable text is bound
by WPF, two-way edits with a XAML handler such as `TextChanged`, and
two-way paths through interfaces or abstract classes.

Unnamed content inside a control that XAML defines, such as
`<local:Card><TextBlock .../></local:Card>`, sits outside the view's name
scope. Give the element an `x:Name` only if that control has no XAML of
its own. WPF also handles nested data contexts that need their own
binding source, implicit binding modes on custom controls, searchable
ComboBox item sources, `Delay`, explicit source updates and default
update triggers on derived controls. For a direct text editor with a
pause before writing, use `Debounce=200`.

Eligible direct displays can format nullable values and a single
placeholder such as `StringFormat='Total {0:N2}'`. For a bare number,
use `StringFormat=N2`. The text refreshes when the inherited `Language`
changes. WPF handles leading braces, repeated placeholders, alignment,
custom converters and object-valued display paths. This preserves type
converters, `Binding.DoNothing` and `DependencyProperty.UnsetValue`. A
property with its own `NameChanged` event or a registered dependency
property can use WPF notifications within a checked path.

Direct two-way `SelectedIndex` follows moves, insertions and removals in the selector's item view. Bind both `ItemsSource` and `SelectedIndex` with `{Bind}` to use this path. If either needs WPF, both stay together so switching models preserves the incoming selection.

When the declared owner or value of the final property implements `INotifyDataErrorInfo`, WPF handles the binding and updates validation errors. For a setter that throws on invalid input, use `ValidatesOnExceptions=True` to display errors. Direct writes trace rejected edits and allow the next edit. A failed getter uses `FallbackValue` or the target property default. Cancellation and critical runtime exceptions propagate.

Direct paths can read C# nullable members such as `Amount.Value` and `Amount.HasValue`. WPF path lookup sees a boxed value instead. Bind to `Amount` itself when sharing a path with stock WPF.

For a display-only copy that should never show validation errors, you can explicitly disable notify-data validation on that binding. The editor still displays errors, and the preview can update directly.

```xml
<TextBox Text="{tx:Bind Draft.Name, Mode=TwoWay}" />
<TextBlock Text="{tx:Bind Draft.Name, ValidatesOnNotifyDataErrors=False}" />
```

The build decides from the XAML and declared types. Keep direct bindings off, or use `{Binding}` for the property, in these cases:

- The model is declared as a class without `INotifyDataErrorInfo`, but a subclass used at runtime adds it. The editor does not show those errors.
- Code sets the `DataContext` of a child element. A direct binding keeps using the view's model.
- Code removes part of the view and keeps using it. A direct binding belongs to the view, not to the removed element.
- A style in another file binds the selection of a list whose `ItemsSource` is direct.
- A subclass registers its own change handler in its constructor and expects the model to be updated first.

Closing a view normally saves a pending debounced edit. Cancelling a modal dialog with Escape, Cancel or the close button discards the edit. Set `DialogResult = true` to accept the dialog. WPF discards pending debounced edits on close.

Bindings using `ValidationRules`, `ValidatesOnDataErrors`, `ValidatesOnNotifyDataErrors=True`, `ValidatesOnExceptions`, custom `Converter`, `RelativeSource`, `Style` setters/triggers, or `Items.Search`/`SortBy`/`Filter` automatically fall back to stock WPF bindings with zero changes to your XAML.

In 3.1 a [named sibling text display](SimpleXaml.md#bind-to-a-named-element-or-ancestor)
can use direct updates. WPF handles other `ElementName` paths.

---

## 2. Reactive component authoring

Add these two files to a .NET 10 WPF project with TypedXaml.Wpf 3.8.0. Bind a list of names from the parent to `Source`. The component owns the query and reset command.

**`QuickFilterBar.xaml`**
```xml
<UserControl x:Class="MyApp.QuickFilterBar">
  <Grid Columns="*,Auto,Auto" Spacing="8">
    <TextBox Text="{Bind Query, Mode=TwoWay, Debounce=200}" Placeholder="Filter..." />
    <TextBlock Column="1" Text="{Bind Summary}" VerticalAlignment="Center" />
    <Button Column="2" Content="Reset" Command="{Bind ResetCommand}" />
  </Grid>
</UserControl>
```

**`QuickFilterBar.xaml.cs`**
```csharp
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Controls;
using TypedXaml.Wpf;

namespace MyApp;

[Component]
public partial class QuickFilterBar : UserControl
{
    public QuickFilterBar() => InitializeComponent();

    [Prop] public partial ObservableCollection<string>? Source { get; set; }
    [Observable] private string query = ""; // [State] is also supported as an alias

    public bool HasFilter => Query.Length > 0;
    public int MatchCount => Source?.Count(name => name.Contains(Query, System.StringComparison.OrdinalIgnoreCase)) ?? 0;
    public string Summary => HasFilter ? $"{MatchCount} of {Source?.Count ?? 0}" : $"{Source?.Count ?? 0} total";

    // ResetCommand follows HasFilter as the query changes.
    [Command(CanExecute = nameof(HasFilter))]
    public void Reset() => Query = "";
}
```

- **`[Component]`** lets the compiler infer the root `DataType` from the view class.
- **`[Observable]` and `[State]`** are interchangeable aliases on private fields and partial properties.
- WPF components observe tracked collections weakly before first mount.
  Mounted components use direct events. Removing a component from its presentation
  source detaches it until reattachment. The generator emits a shared helper
  only for projects with WPF components that track collection changes.
- **`[Command]`** generates an `ICommand` with up to one caller-supplied parameter. Task commands can also receive progress and cancellation arguments. Changes to tracked dependencies raise `CanExecuteChanged`.
- **Data context** — A `[Component]` window sets its own `DataContext`. A `UserControl` or `Page` sets it on its root content element so the parent can still bind `Source`. A local value or binding on that target takes precedence.

If you used `[Component]` on another control in RC1, set the data context
of its inner content yourself. Do the same if you override `OnInitialized`
or a base class seals it. See [TX2508](Diagnostics.md#tx2508).

If a test project sees a library's internals through `InternalsVisibleTo` and
both projects generate component attributes, you may see `CS0436`. Check
that both named types are generated copies of the same attribute before
suppressing the warning locally.

### Validate a form and cancel an async command

The [Checkout return form](../samples/EquipmentCheckout/Verification/ReactiveReturnProbe.xaml.cs)
uses a reactive view model and an existing Toolkit `CheckoutDraft` in the same
view. For a smaller version, put this model in your WPF project.

```csharp
using System.ComponentModel.DataAnnotations;
using System.Threading;
using System.Threading.Tasks;
using TypedXaml.Wpf;

public sealed partial class ReturnRequest
{
    [State, Required, EmailAddress]
    public partial string? Email { get; set; }

    public bool CanSend => !HasErrors;

    [Command(CanExecute = nameof(CanSend), Cancelable = true)]
    private Task SendAsync(CancellationToken token) =>
        Task.Delay(1500, token); // Replace with the receipt service.
}
```

Set the view's DataContext to a `ReturnRequest` instance and declare its type
with `tx:Scope.DataType`. These controls use the standard `urn:typed-xaml` prefix.

```xml
<StackPanel>
    <TextBox Text="{tx:Bind Email, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
    <Button Content="Send" Command="{tx:Bind SendCommand}" tx:Button.ShowBusy="True" />
    <Button Content="Cancel" Command="{tx:Bind SendCancelCommand}" />
</StackPanel>
```

**State and validation.** Partial properties require C# 13 or newer. A private
field such as `[State, Required] private string? email;` also works. Implement
`partial void OnEmailChanged(string? oldValue, string? newValue)` for both
values. The single-value hook and the corresponding `Changing` hooks remain
available. DataAnnotations opt the model into `INotifyDataErrorInfo`. The
first error query checks initial values. An existing `INotifyDataErrorInfo`
implementation retains control. Use one validation owner per class hierarchy.
A non-nullable partial property such as `public partial string Name { get; set; }`
still starts as `null`. Assign it in the constructor, or use a field with an initializer.

**Editing a form.** Independent rules such as `[Required]`, `[EmailAddress]`
and numeric `[Range]` can run just for the edited scalar value. This applies
to generated field wrappers and partial properties on sealed models. The
generator reuses a validation context per eligible member. Cross-field rules
such as `[Compare(nameof(Email))]`, custom validators and members with
`[Display]` on the public property still run on every state edit with fresh
contexts. An unchanged message list raises no new `ErrorsChanged` event.

Write through the generated properties to update WPF. Call
`ValidateAllProperties()` to check the entire form again, for example after
changing the UI culture or loading backing fields directly. A validation
pass alone does not raise property notifications for direct field writes.

**Dependencies.** A getter such as `public string Title => Draft.Borrower;`
tracks a notifying borrower property and follows replacement of the draft.
The same applies to command guards. Start with a state property or `[Prop]`
and use public properties on observable intermediate objects. State in a base
class counts if the derived class can override the base's `OnPropertyChanged`.
Generated base classes allow it. The generator follows calls to instance methods
of the same class. Other hidden dependencies can be declared on the getter's property or guard
method with `[DependsOn(nameof(Email))]` or `[DependsOn("Draft.Borrower")]`.
`TX2509` points out plain fields and automatic properties that cannot be tracked.
For anything else, call the generated `RefreshSaveCommand()` to check the guard
of `SaveCommand` again. Each `CanExecuteChanged` listener captures its own
synchronization context or WPF dispatcher when subscribing. A worker thread
can change the guard and each button receives the update on its own UI thread.
A listener without either context runs on the thread raising the event.

Use declared properties when a different generator supplies the nested
model. Collection membership changes and edits to individual items are
separate events. A LINQ query over a collection does not subscribe to every item.
When a listener replaces a collection during an event, a pending notification
from the old collection is ignored. Shared collections can outlive the view
model observing them. Custom collection wrappers should raise
`CollectionChanged` with the wrapper itself as sender.

**Item changes and batches.** Declare the row property that affects your
summary. Use `Batch = true` if the user can change many rows at once.

```csharp
[State(Batch = true)]
private ObservableCollection<Line> lines = new();

[DependsOn("Lines[].Selected")]
public int SelectedCount => Lines.Count(line => line.Selected);

public void SelectAll()
{
    using (DeferLinesNotifications())
        foreach (var line in Lines) line.Selected = true;
}
```

`Lines[].Selected` watches one readable property on each notifying row.
You can also put it on a command guard method. The generator follows rows
added, removed or replaced in the collection. Duplicate references share
one listener. Without the item path, only membership changes trigger the
collection dependency.

`Batch` works independently on a notifying collection declared with `[State]`,
`[Observable]` or `[Prop]` and used by a computed property or command guard.
The outermost scope refreshes each affected dependent and command once.
You can still read current values inside the scope. Individual row events
and the collection's own events continue immediately, including those seen
by WPF controls. Replacing the collection refreshes immediately and clears
pending changes from the old collection.

**Async commands.** A trailing `CancellationToken` is supplied by the generated
command. A payload can precede it. `Cancelable = true` also generates a cancel
command. `IsRunning` stays true until all active operations finish. When
`AllowConcurrentExecutions = true`, cancellation requests stop all currently
cancellable executions and `ExecutionTask` represents the latest execution.
The operation must observe its token. If a cancellation callback throws,
`Cancel()` still signals the other operations in its snapshot before reporting
the callback failures as an `AggregateException`.

Direct callers can await `SendCommand.ExecuteAsync()` and catch exceptions.
A cancelled execution preserves the token from the underlying task. An
invalid null task faults that execution and allows retry. For button execution,
faults normally propagate to the UI context. So does a cancellation that the
command did not request, such as an HTTP timeout. Catch it in the method if it
is expected. With
`FlowExceptionsToTaskScheduler = true`, observe faults through `ExecutionTask`.

**Upgrading task commands from preview.2.** Rebuild consumers of libraries
that export generated task commands. Their properties now return an
owner-specific command type implementing `ICommand`. If your class previously
satisfied an interface such as `ISave` through the generated property,
forward that interface member explicitly.

```csharp
ICommand ISave.SaveCommand => SaveCommand;
```

A trailing `CancellationToken` now comes from the command, even when
`Cancelable` is omitted. If you previously supplied the token through
`CommandParameter`, that value no longer controls cancellation. Call
`SaveCommand.Cancel()` or pass your own request object containing the
token. Remove the injected token from any `CanExecute` guard. A guard
may take the request object or no parameters.

**Command progress.** Opt in on a task command and bind to its `Progress`.
Report values in the same units as the progress bar.

```csharp
[Command(Progress = true, Cancelable = true)]
private async Task UploadAsync(IProgress<double> progress, CancellationToken token)
{
    var files = Files.ToArray();
    for (int i = 0; i < files.Length; i++)
    {
        await UploadFileAsync(files[i], token);
        progress.Report(100d * (i + 1) / files.Length);
    }
}
```

```xml
<ProgressBar Maximum="100" Value="{tx:Bind UploadCommand.Progress}" />
```

An optional command parameter comes first, followed by `IProgress<double>`
and an optional cancellation token. Start on the UI thread so worker reports
can use its synchronization context. Queued updates may coalesce. The last
delivered value stays visible until the next run resets it to zero. Reports
after cancellation or completion are ignored. Use a single execution per
progress command. With `Progress` omitted, an existing `IProgress<double>`
argument remains an ordinary command parameter.

### Prevent double submissions

Return `Task` from asynchronous commands. The generated command disables itself while the task is pending, unless you set `AllowConcurrentExecutions = true`.

```csharp
[Command]
private async Task SaveAsync() => await repository.SaveAsync();
```

This generates `SaveCommand`. The compiler still accepts `async void` for compatibility. With that signature the command cannot observe completion, so a second click can start another save while the first is pending. Change the return type to `Task` to enable the guard.

---

## 3. AI Assistant Rules CLI

Install the CLI separately. A local tool manifest pins its version for
the repository.

```powershell
dotnet new tool-manifest  # Skip if the repository already has one
dotnet tool install TypedXaml.Wpf.Tool --local --version 3.10.0
```

If the manifest already lists the tool, use `dotnet tool update` in place of
`dotnet tool install`. After cloning a repository with a tool manifest, run
`dotnet tool restore`.

Run `dotnet typed-xaml ai-rules --stdout` to review the rules. File output creates a new file. If you already maintain instructions, use `--output new-rules.md` and merge the sections you want.

```powershell
dotnet typed-xaml ai-rules --format copilot   # .github/copilot-instructions.md
dotnet typed-xaml ai-rules --format agents    # AGENTS.md
dotnet typed-xaml ai-rules --format cursor    # .cursor/rules/typed-xaml.mdc
dotnet typed-xaml ai-rules --format llms      # llms.txt
dotnet typed-xaml ai-rules --stdout           # print to terminal
```

---

## 4. Control defaults

These apply to `TypedXaml.Wpf.Controls` even with direct bindings off.

| Property | 2.x | 3.0 |
|---|---|---|
| `Rating.Value`, `Pagination.Page`, `FilePathBox.Path`, `Drawer.IsOpen`, `StepBar.StepIndex`, `FileDropZone.SelectedFiles` | Binds one-way unless you set `Mode` | Binds two-way by default |
| `TimeSpanBox` text without a colon | `90` means 90 days | Rejected as invalid input |

Bindings that already set `Mode=TwoWay` do not change. Add `Mode=OneWay` if the
source property has no public setter, because WPF rejects a two-way binding to it.
Also add it if the model should ignore what the user does in the control.

Enter `01:30:00` for 90 minutes or `90.00:00:00` for 90 days. Clearing a
nullable [duration editor](Specialized.md#date-duration-and-identifiers) sets it to null.
