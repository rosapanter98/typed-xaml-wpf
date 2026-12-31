# Changelog

## [3.11.0]

### Edit and verify a WPF app

- Reuse the compiler process after an eligible C# edit. Recheck generators
  and all pages against the new model. Build measurements separate WPF's
  temporary compilation from the final one.
- Reuse unchanged compiled pages in eligible C# libraries on the .NET 10
  and 11 SDKs. Set `TypedXamlReuseMarkup` to `false` to opt out. Generated
  paths now stay consistent between edits and clean builds.
- Run `dotnet typed-xaml watch App.csproj --check` to list eligible expression
  locations and reasons for rebuilding without launching the app. Page-only
  updates can reuse the SDK session and skip a second executable build.
- Repeat `verify --scenario` in one command to compare several isolated runs
  from two builds. Use `--capture` to keep profiles, `check.Cause` to inspect a
  control and F12 to navigate from a profile to XAML.
- Distinguish unexercised sites, failed reads, potential skips and actual
  skips. Override `TypedXamlActiveBranches` on a single MSBuild `Page`.
- Keep null checks and casts together when profiling conditional expressions.
  Protect project outputs and NuGet lock files when running `verify` or `watch`.
  Run a normal restore first if a requested lock file is missing or stale.
- Use `-h` or `--help` after a CLI command to see its options without starting
  a build or writing files. When a design-time type is missing a runtime
  scope, `migrate` suggests a declaration using an available XML prefix.

### Write less markup

- Use `tx:Scope.DataType="Auto"` for unambiguous constructor assignments,
  `{Bind #Editor.Text}` for named elements and `tx:Canceled` inside `tx:Await`.
  Existing canceled tasks still use the error branch when no canceled branch is present.
- Report malformed `tx:Await` task bindings as [TX0218](docs/Diagnostics.md#tx0218),
  including empty paths and duplicate binding options.
- Offer completion, navigation and rename support for the new syntax
  and typed suggestion paths with the matching Visual Studio extension.
  F12 now follows `DisplayMemberPath` and `SelectedValuePath` even when
  those attributes appear before the item source.

### Search, save and recover

- Check typed picker paths and selections at compile time. Search across
  nullable nested display properties or supply a cancellable suggestion handler.
  Multi-select search retains selections across queries.
- Track field changes incrementally, route rejected writes to their fields
  and use `FormSaveResult.SavedPendingRefresh` to retry a failed read after
  a successful write. Ignore stale completions after edits or draft replacement.
- Set `ControlText.Source` on a window or subtree to translate built-in
  captions, hints and accessible labels from a resource manager.

### Measurements

Compare [edits in a 200-view WPF project](docs/BindingComparison.md#warm-builds-of-200-views-in-311),
[expression reloads](docs/ExpressionHotReload.md#reproduce-the-check),
[searching 50,000 items](docs/InputControls.md#local-search-cost) and
[editing a 200-field form](docs/Forms.md#review-changed-fields) with 3.10.

## [3.10.0]

### Render repeated content and batch UI updates

- Generate C# for eligible typed data templates and share frozen literal
  brushes and simple path geometries. Existing direct-binding projects get
  this optimization automatically.
- Reuse display-only `tx:Match` branches across switches. Switching away
  from a branch with an editor drops that tree. Reloading the same view
  with its data context intact preserves its active editor.
- Reuse recently formatted numbers and dates in direct columns on modern
  .NET. Opt into `TypedXamlDirectRenderCells` for single-line read-only
  displays with widths independent of their text.
- Group synchronous UI updates with `TypedXaml.Wpf.BindingBatch.Begin(Dispatcher)`
  in projects using `TypedXamlSharedDispatcherQueue`. The migration tool
  preserves calls to this API when ejecting to stock WPF.

### Check the model behind a binding

- Warn when a computed property used by XAML relies on a Toolkit observable
  member that does not announce the change (`TX0247`). Preview the C#
  attribute from the binding in Visual Studio.
- Catch incompatible typed bindings to custom dependency properties with
  known registrations (`TX0248`). Converters and ordinary WPF bindings
  retain their existing behavior.

### Reduce repeated work

- Opt in to `TypedXamlActiveBranches` with direct bindings to skip updates
  from inactive branches in nested expressions, eligible `tx:If` and
  `tx:Load` conditions and trigger rules.
- Reuse verified assembly references in the compiler worker and skip
  generating method bodies in eligible temporary WPF markup assemblies.
  Set `TypedXamlMarkupReferenceAssembly=false` to use the usual temporary assembly.
- Recheck pages with `TX0210`, `TX0246` or `TX0247` while retaining other
  unchanged pages on eligible builds.
- Refresh affected grid summaries after a named property change and include
  pending edits to nested values when the same row also raises a notification.

### Reuse generic controls

- Close generic child controls with `tx:TypeArguments` or infer an item type
  from a typed collection using `Auto`. Check the selection and inline item
  template against the actual types. Report construction errors as `TX0249`.

### Explain and verify a view

- Inspect a live control's value source, command state and recent binding
  activity in a Debug capture. Read it with `dotnet typed-xaml explain`
  and follow a binding back to the XAML in Visual Studio 2026.
- Copy a Watch expression for a named control with **Ctrl+.** and the Debug
  profiler. Follow a Toolkit command to its handler or guard. Inspect the
  last `When` result on generated method commands without running the guard again.
- Run a trusted WPF scenario twice with `dotnet typed-xaml verify`. Compare
  observations, require passing assertions and report the number of direct
  sites that ran.

### Load large grids and live data with Controls

- Page a read-only DataGrid through `PagedRows<T, TKey>`. Write `Bind="Name"`
  for a row member and locate a selection with `LoadByKeyAsync`. Delegate
  sorting, search, F3 and key relocation to the provider. `TX0250` flags compact
  operations that would edit the rows or scan the whole result locally.
- Save a form before switching paged rows. The guard follows the provider
  key if the destination moves to another page during the write.
- Publish immutable readings through `LatestSnapshot<T>` and bind a
  dashboard to `Feed.Current`. A newer pending reading replaces an older
  one before the dispatcher presents it.

## [3.9.0]

### Find and edit rows

- Set `SearchMode="Find"` to reveal a match while keeping the current row,
  surrounding records and totals. Move between matches with F3 and Shift+F3.
- Bind inclusive `FilterMin` and `FilterMax` values on numeric and date
  columns. Set `FilterHeaderDelay` to wait for a pause in typing.
- Use `GridPaste.TryFillDown` or enable Ctrl+D in Controls to propose raw
  values from the top row of a selection in a single application transaction.

### Protect a draft

- Bind typed form validators and save handlers with `{tx:Handler MethodName}`.
  Use `GuardedCommand` to share the same Save, Discard and Keep editing
  decision across buttons, menus and shortcuts.
- Check conditional content for pending text edits with `TX0246`.
- Reduce allocations when switching records by key, editing large forms,
  renaming lookup labels and receiving direct-cell notifications. Compiled
  template triggers can now use the optional shared dispatcher queue.

### Investigate a slow interaction

- Compare two Debug captures with `dotnet typed-xaml profile after.json --compare before.json`.
  Inspect compiled trigger transitions, dispatcher posts, merged updates
  and wait times. Version 1 captures remain readable.
- Open a version 2 capture in Visual Studio 2026 and press F12 on a binding
  to find its source. The extension checks the open editor text before jumping.
- Add `--verify` to `analyze --perf` on a trusted project to check which
  template triggers the compiler can handle. The default scan stays static.

### Build and try an edit

- Run `dotnet typed-xaml watch Loans.csproj` to try a saved expression change
  in a running .NET 10 WPF app. The installed tool watches for subsequent
  saves and reports whether the app applied the change or needs a rebuild.
- Set `TypedXamlBuildProfile=true` to see which pages changed, how many
  were reused and how the compiler ran.
- Reuse the compiler across eligible SDK 10 and 11 builds in the same
  MSBuild process. Generators run again on each request. Unknown generators
  continue to get fresh processes by default.

## [3.8.0]

### Migrate existing views

- **Type this view…** can use an unambiguous constructor assignment or
  a model you select. Confirm the evidence and preview the changes
  before applying them in one Undo step.
- Preserve supported one-way numeric and date formats. Convert a proven
  WPF Boolean visibility converter to `Visible` for a non-nullable Boolean
  and retain the converter on a nullable Boolean.
- Use `analyze --write-baseline` and `--baseline … --fail-on-new-broken`
  to compare binding errors by member and framework across builds.

### Protect edits

- An optional Controls `Form.SaveHandler` can await persistence before
  switching records. Resolve a refreshed destination by `SelectionKeyPath`.
  Enable `ChangeSummary.AllowRevert` to restore one field.
- Use reactive Boolean expressions with `tx:If` and `tx:Load`. Request
  missing enum cases with `Exhaustive="True"` on `tx:Switch` and add the
  missing branches with a Visual Studio Quick Action.

### Work with grids

- Add filter editors to supported headers and combine multiple filter
  changes into one refresh. Update summaries for same-index replacements
  without a full view scan when WPF supplies stable positions.
- Generated Boolean checkboxes center vertically, including in edit mode.
  Standard WPF columns retain their own styles.
- Use the optional Controls `GridPaste.Handler` to validate and commit
  a rectangular set of proposed cells as one application transaction.

### Inspect a running view

- Opt into Debug counters on generated direct binding sites, then run
  `dotnet typed-xaml profile bindings.json` to inspect activity and failures.
- The experimental .NET 10 watch driver can update eligible saved
  `TextBlock.Text` expressions while retaining their original inputs.
  See [supported edits and limits](docs/ExpressionHotReload.md).

### Run Equipment Checkout

- The sample now uses only local SQLite. Its Windows x64 `Standalone`
  profile bundles SQLite and the .NET desktop runtime in one executable.

## [3.7.0]

### Search and total the same grid

- Search a nested string such as `Customer.Name` or the displayed supplier
  name of a key-backed lookup. A column filter on that lookup still tests the
  stored key. Live filtering follows changes to nested objects and the lookup
  directory. Search and filter changes wait for a pending edit to finish.
- Use `<Column Bind="{= Quantity * DailyRate}" Summary="Sum" Format="N2" />`
  to display each charge and total the filtered rows. The total uses the
  unrounded numbers. Cached value summaries update the affected blocks on
  a tail append or removal. Grids with only `Count` summaries track rows
  entering and leaving the view without rescanning it after every edit.
  See [grid editing](docs/GridEditing.md).
- In the [250,000-row Checkout comparison](docs/BindingComparison.md#visible-direct-grids-in-37),
  appending 64 rows with a quantity total took 0.70 ms in 3.7 and 3.10 ms in
  3.6. The optional shared queue reduced worker allocations for a burst of
  direct cell updates by 98.5% with the UI running concurrently.

### Protect drafts and register shortcuts

- With the optional Controls package, use
  [`ui:Form.GuardSelection`](docs/Forms.md#protect-a-draft-when-switching-rows)
  on a read-only, single-select grid with explicit two-way selection.
  `ui:ChangeSummary` links changed field labels to their editors.
- A [command palette](docs/Controls.md#navigation-and-commands) can listen for
  `OpenGesture` and command `Gesture` inside a named `GestureScope`. Existing
  `Shortcut` hints continue to work with host-owned input bindings.

### Localized messages and Visual Studio

- Use [`{Loc LoansDue, Count, NextLoan.Due}`](docs/SimpleXaml.md#format-localized-labels)
  for live values formatted in the element's language. Optional translation
  checks catch mismatched placeholder indices in satellite resources.
- In Visual Studio, choose [Type this view…](docs/Migration.md#type-this-view-in-visual-studio-37)
  on the root `x:Class`. Preview the changes and see why other bindings stay
  in WPF. Confirm the runtime type, then apply the edits in one undo step.
- On multi-target WPF projects, `typed-xaml expand` and `typed-xaml eject`
  now build targets serially to avoid two temporary compilations writing
  the same intermediate assembly.

The [upgrade guide](docs/Upgrade3.md#whats-new-in-37) covers compatibility and
rollback. WPF bindings remain the default. The shared dispatcher queue stays opt-in.

## [3.6.0]

WPF bindings remain the default. The [upgrade guide](docs/Upgrade3.md#whats-new-in-36)
shows how to enable the new checks and measure the direct binding engine.

### DataGrid and templates

- Enable `TypedXamlDirectBindings` to display `Customer.Name` through
  generated accessors. Replacing the customer or changing its name updates
  the cell. A missing customer clears the cell and blocks editing. Recycling
  switches subscriptions even when two customers share a name. Replacing
  the column's binding in code switches display and editing to that binding.
- Read-only expression columns such as
  `<Column Bind="{= Price * Quantity}" Format="N2" />` can evaluate directly
  for display. They also support interpolation and nested properties such as
  `Customer.Discount * Price`. The grid still calls the application's
  `CopyingCellClipboardContent` handlers.
- On modern .NET, repeated numeric notifications can reuse the previous
  display string. Direct cells also avoid boxing named enum values when
  the enum has no flags or aliases.
- Direct `DataTrigger` and `MultiDataTrigger` conditions work in inline styles
  and in `DataTemplate.Triggers` with named targets, supporting both simple
  paths and compiled `{= ...}` / `{Bind = ...}` expressions (including
  comparisons, enum checks, multi-property expressions, and dotted hops such as
  `Customer.Balance > 0`). Generated C# evaluates the conditions. WPF property
  triggers apply the original setters and restore the active value when the
  application clears a local binding. A change to one condition no longer
  rereads unrelated properties. Replacing or sharing an inline style moves its
  trigger listeners with it.
- Use `tx:Match` and `tx:When` for typed branches, including checks for
  unreachable cases. Pass literals, enum members, named arguments and
  nested properties to `{Call ...}`.

In a [250,000-row comparison](docs/BindingComparison.md#direct-cells-and-triggers-in-36),
100 scroll jumps on `Customer.Name` took 142.17 ms with direct cells and
150.48 ms with stock WPF. Updating a two-condition trigger across 19 realized
rows 51 times allocated 76.6 KiB on the UI thread, down from 190.2 KiB.

### Resources and tooling

- `tx:ThemeGroup` checks explicit keys, implicit styles and typed data
  templates across themes (`TX0242`). Preparing one dictionary checks
  its group and still resolves merges from other groups.
- `{Loc Key}` checks the resource class selected by `tx:LocSource` (`TX0243`).
  A designer property such as `Save_Button` can resolve the original
  `Save.Button` resource key when its getter is in the project.
  Set `TypedXamlCheckTranslations` to `true` for warnings about missing
  string keys in existing satellite files (`TX0244`). Runtime fallback is unchanged.
- `dotnet typed-xaml analyze --perf` checks virtualization, resources and
  template binding costs. It resolves scoped item panels and inherited
  styles, checks grid row virtualization and recognizes `PriorityBinding`.
  Add `--fix` to [preview edits](docs/Migration.md#analyze-performance-and-allocations)
  to local virtualization settings and simple paths in typed templates.
  Review the preview before adding `--apply`.
- Visual Studio offers localization completions and typo fixes (`TX0243`).
  A Quick Action can copy a missing theme resource from another dictionary
  in the group (`TX0242`). The editor follows nested column paths and trigger
  conditions and checks the compiler version before offering new syntax.
- The XAML editor can publish highlighting and diagnostics together when
  both are ready. A pending edit can also pick up a workspace notification
  without restarting the delay. Changes to project references and linked
  files refresh the list of projects the editor watches.

## [3.5.0]

This release includes the DataGrid editing work from the 3.4 milestone.
WPF bindings remain the default. The core package adds no runtime DLL.

### DataGrid

- Generated single-line text and dropdown labels are vertically centered
  in tall rows. Native WPF columns and custom editing templates keep their
  own alignment.
- Set `Editable="True"` to get enum dropdowns and date or time editors.
  Edit nested properties such as `Address.City`. WPF creates the editors
  when editing starts.
- Bind `Lookup="{Bind Suppliers}"` to the grid's view model. The compiler
  checks the row property, the lookup key and the display path.
- Combine `Editable="True"` with `Format="N2"` on a numeric column. The
  cell displays and copies the formatted number. Editing starts with the
  underlying value, including digits hidden by the format.
- Copy the displayed label from a bound lookup. Use `ClipboardContentBinding`
  to choose a different clipboard value for a column.
- Declare search, sort order and typed filters on columns. Show a live count,
  sum, average, minimum or maximum in the header for all rows that pass the
  filters, including rows outside the viewport.
- Use `ShowValidation="True"` for error tooltips and UI Automation help text.
  Give `RememberLayout` a unique key to restore column order, widths and
  visibility for each user. See the [DataGrid guide](docs/GridEditing.md).

### Forms and controls

- [Track unsaved changes](docs/Forms.md#track-unsaved-input) in stock WPF
  inputs with `tx:Form.IsDirty`. Reverting all edits clears the flag. Set it
  to `false` after saving to accept the current values, even on a hidden tab.
  Tracking follows added and removed fields and multiple selections. A hidden
  form keeps its saved values when the same draft reconnects.
- In the optional Controls package, collapsing `ExpandableSection` returns
  focus to its header when focus was inside. `PinCodeBox` and `HotkeyBox`
  have clearer screen reader labels. `DateTimePicker` ignores pending input
  from a replaced template.

### Direct bindings

- Eligible direct displays support composite `StringFormat`, interpolated
  strings and more Boolean-to-`Visibility` expressions. Direct interpolation
  follows the target's `Language`. [Check prices and dates](docs/Upgrade3.md#direct-formatting-in-35)
  if your UI thread uses a different culture.
- The experimental `TypedXamlSharedDispatcherQueue` option lets direct bindings
  share dispatcher callbacks across views. Repeated worker notifications for
  one property can skip intermediate reads. The option is off by default.

### CLI and Visual Studio

- Event handler diagnostics now map back to XAML when WPF puts the project's
  root namespace between or after its standard imports.
- Eligible MVVM Toolkit 8.4.2 projects can reuse the compiler when the
  Windows Forms application configuration generator accompanies WPF.
- IntelliSense suggests compatible `Summary` values, sort directions, lookup
  paths and `Format` for editable numeric columns. `tx:Form.IsDirty` completion
  offers writable, non-nullable Boolean properties. Quick Info identifies direct bindings
  and explains when WPF handles a binding.
- `dotnet typed-xaml expand Editor.xaml --json` includes `hotReloadCSharp`
  when the build generates Hot Reload support. `eject` leaves that helper
  out of the WPF project.

## [3.3.0]

This release includes the changes developed for 3.1 and 3.2. WPF bindings
remain the default. See the [upgrade guide](docs/Upgrade3.md) for direct
binding options and rollback instructions.

### Forms and controls

- Save text that is still being typed in a `ColorPicker` or `CollectionEditor`
  inside a Form. An unreadable color now blocks Save.
- Keep unsaved edits, their original values and typed text when `PropertyGrid`
  switches categories or its editor settings change.
- Restore properties that validate against each other, such as Start and End,
  when a Form cancels.
- Show the code a view model accepted when its setter clears or changes the
  text of a `PinCodeBox`. A cleared code no longer raises `Completed`.
- Open the `FilePathBox` dialog for folders written with forward slashes or
  as relative paths.
- Clear a rejected date when Escape is pressed in the `DateTimePicker` time box.
- Reuse selection chips and avoid repeated tooltip and form layout work.

### Direct bindings and validation

- Keep text entered without a model when a view with direct two-way bindings
  is removed and shown again.
- Support direct two-way nullable selection on eligible single-select lists
  and explain why paired bindings fall back to WPF.
- Keep rejected text visible when a live setter raises a change before
  throwing. Avoid a second read on successful single-property edits.
- Filter unrelated worker notifications and reuse callbacks. Release old
  models when rows are recycled. By default each matching notification still
  gets its own dispatcher operation, in order.
- Clear a direct editor's undo history when a worker supplies different text.
  Preserve undo and redo when the model echoes the same value.
- Try `TypedXamlBatchWorkerText` to combine pending worker updates for
  simple one-way direct text displays. This experimental option is off by default.
- Skip equal local `Visibility`, `Width` and `Height` writes on eligible
  one-way direct bindings. Preserve WPF animations, coercion and local precedence.
- Preserve the latest read and pending edit when a getter, fallback, or
  change handler replaces the model during a refresh.
- Reduce allocations when validation messages refresh.
- Support direct one-way named text and length displays in simple page scopes.
  Keep unrelated style setters from changing a list's binding mode.
- Share nested property notifications in groups of up to eight adjacent readers,
  including groups on either side of a two-way editor.
- Reduce direct editor allocations during attachment. Retire listeners when a
  control disconnects before `Loaded`, even during subscription. Preserve the
  new model when getters or event accessors replace the old one.

### CLI and Visual Studio

- Use opt-in TX0241 reports, Quick Info and CLI JSON to see why a binding runs
  directly or uses WPF. Diagnostics keep their source locations when the
  compiler reuses an unchanged page.

## [3.0.0]

WPF bindings remain the default. The core package adds no runtime DLL.
See the [upgrade guide](docs/Upgrade3.md) for package versions, changed
Controls defaults and how to roll back.

### New since 2.x

- Enable `TypedXamlDirectBindings` to generate C# for eligible display bindings. Direct edits are experimental and require a second setting, `TypedXamlDirectTwoWayBindings`.
- Generate observable state, computed notifications, validation and commands with [reactive components](docs/Upgrade3.md#2-reactive-component-authoring). Task commands support cancellation and progress.
- Use [editable compact DataGrid columns](docs/SimpleXaml.md#edit-compact-columns) for text, numbers and Booleans. Nullable numbers and Booleans are supported.
- Run `dotnet typed-xaml ai-rules --stdout` to review project guidance for coding assistants.

### Changes since RC1

- **Validation** — `FocusFirstError` buttons can open inactive tabs and target a named `TypedXaml.Wpf.Controls.Form` directly.

- **Editing** — Enter and Escape reach the form or dialog when `NumberBox`, `TimeSpanBox`, `DateTimePicker`, `ColorPicker` or `CollectionEditor` has no pending edit. Cancelling a modal dialog discards pending debounced direct edits.
- **Stored values** — `NumberBox.IsOutOfRange` flags values outside the limits. Entering the displayed limit saves it. `MaskedTextBox` shows stored values even when they do not fit the mask.
- **Keyboard navigation** — `Form.FocusFirstError` opens the tab containing the editor. Tab skips the frames around `TagInput` and `FilePathBox`.

- **Direct bindings** — If you used the RC1 direct binding setting alone, WPF now handles edits. Lowering a slider's `Maximum` no longer writes the clamped value to the model. Pending debounced edits are saved when a view closes or changes model. `FallbackValue` applies before the first data context, controls show the value the model kept, and failing getters are traced. Expression text uses the element's `Language`. Views that put content inside another XAML control compile again.
- **Direct binding report** — `TX0241` names each binding that WPF handles, with its location and reason.
- **Reactive components** — Computed properties and command guards follow state in base classes, backing fields, helper methods and computed properties with setters. `[Component]` sets the data context only for `Window`, `UserControl` and `Page`. `TX2508` reports declarations with no effect, and `TX2509` reports reads that cannot be tracked. Two classes in one hierarchy that both generate validation report `TX2507`.
- **Commands** — Guard changes from a worker thread reach the button's thread. Windows on different UI threads can share a command on the same model. A timeout or other cancellation that the command did not request is no longer silent. Call the generated `RefreshSaveCommand()` when a guard reads something the generator cannot track.
- **Controls with a new default** — `Rating.Value`, `Pagination.Page`, `FilePathBox.Path`, `Drawer.IsOpen`, `StepBar.StepIndex` and `FileDropZone.SelectedFiles` bind two-way by default. `TimeSpanBox` rejects a number without a colon. See [the upgrade guide](docs/Upgrade3.md#4-control-defaults).
- **Compiler reuse** — Eligible local XAML edits with CommunityToolkit.Mvvm 8.4.2 can [reuse the compiler process](docs/NativeDevelopment.md#optional-compiler-process-reuse). A detailed build log names the generator that prevents automatic reuse.
- **Shortcuts** — Moving a control between windows unregisters its old shortcut. `Ctrl+Enter` and `Ctrl+Return` now count as duplicates.
- **Build inputs** — `AdditionalFiles` can carry their own `Path` metadata.
- **Expressions** — `and`/`or` after `is` follow C# pattern rules, so `Status is null or IsNew` no longer fails or changes meaning. Enum members, casts and type patterns resolve when a property shares its type's name. An unsupported expression reports its location instead of stopping the compiler, and an unterminated quoted option reports `TX0215`.
- **State setters and `<tx:Await>`** — `Hover.*` and other state setters keep the implicit style of standard WPF controls. Base values from property elements or `TemplateBinding` report `TX0226`. Colors return to a changed base value after a transition. `<tx:Error>` also handles cancelled tasks, and a failed task without `<tx:Error>` no longer leaves the loading view visible.
- **Forms and input (`TypedXaml.Wpf.Controls`)** — A `Form` keeps rejected dates, times, durations and numbers on screen and does not save the previous value in their place. Forms on unselected tabs confirm unsaved changes. `Rating` and `Pagination` accept a value before their maximum, and `Pagination` writes the page back when the count shrinks. Holding Backspace no longer deletes tags, and a notification closes after its action. `ContentDialog` follows its owner's local theme and flow direction.
- **Build** — An unrelated build in the same `obj` directory gets three seconds to finish before `TX0315`. The message names differing global properties. Projects with Typed XAML disabled no longer reserve `obj`. Interrupted builds no longer leave staging files behind.
- **Direct binding parity** — A null value gives the target the same result as WPF, numbers follow the target's `Language`, and saving a pending edit can safely replace the model. WPF now handles `Popup.IsOpen`, editable or selected lists whose write order matters, two-way editors that also have a XAML change handler, and models typed as an interface or abstract class.
- **Expressions and calls** — Type names work after `not`, `or` and in `switch` arms. A `char` joined with `+` stays text. `{Call}` accepts single-quoted text of any length, including one character. An option value with a missing quote is reported.
- **More state setter fixes** — `Hover.*` and similar attributes keep the look of buttons and separators in a `ToolBar`, menu or `StatusBar`. Setting a state on an event, a read-only property or `Style` reports `TX0226`, and `Spacing` accepts a child with `Hover.Margin`. `<tx:Await>` reports options it would ignore.
- **Input controls** — An unbound `Rating`, `Pagination`, `NumberBox` or `PinCodeBox` no longer loses what the user entered when its limits change twice. Typing a date keeps the time of day. Pending dates and numbers outside a `Field` also block saving. `Rating`, `PinCodeBox`, `TagInput`, `NumberBox`, `HotkeyBox`, `SplitContainer` and `FileDropZone` have fixes for keyboard use, screen readers and values set from code. `Drawer`, `NotificationHost` and `StateOverlay` return focus where it was.
- **Command line** — `typed-xaml eject` keeps a file's line endings and XML declaration, and handles files that declare a legacy encoding. `typed-xaml doctor` respects `UseWPF=false`, compares the restored version when a project uses a version range and names solution projects that are missing on disk.
- **Encodings** — The build follows the encoding in a XAML file's XML declaration. Text in `windows-1252` files no longer turns into replacement characters.
- **Disabled projects** — Building with `TypedXamlEnabled=false` no longer creates `obj/.../wxsg`, and building it twice with different properties no longer reports `TX0315`.
- **Generated components** — Class or namespace names that are C# keywords, or that differ only in case, no longer stop the generator.
- **Visual Studio** — Squiggles and colors stay in place while you type, and edits in unrelated projects no longer trigger analysis. Setup and database projects in a solution no longer disable diagnostics.

## [3.0.0-rc.1]

- Shared collections and escaped progress reporters no longer keep discarded
  view models alive through event handlers or cancellation callbacks.
- Computed properties follow paths that mix ordinary and null-conditional
  navigation, including `Customer?.Address.Country?.Code`.
- `typed-xaml doctor` respects a project's explicit `UseWPF=false` when
  a parent `Directory.Build.props` enables WPF.
- Track individual rows with `[DependsOn("Lines[].Selected")]`. Opt into
  `Batch = true` to defer computed property and command guard notifications.
- Task commands with `[Command(Progress = true)]` accept `IProgress<double>`
  and expose a bindable `Progress` value for the current execution.
- Reactive state supports partial properties, old/new change hooks, DataAnnotations
  validation and nested notification paths. Use `[DependsOn]` for hidden inputs.
- Editing a scalar with independent validation rules skips unrelated checks
  and reuses its validation context. Cross-field and custom rules still run
  on every state edit. Validation also works in static default instances.
- Cancelling a pending command preserves its token. If a callback throws,
  other operations in the batch still receive cancellation. Nested starts
  keep the latest execution visible. Returning a null task faults that
  invocation and leaves the command available for retry.
- Replacing a tracked collection now reuses its event handler and ignores
  late notifications from the previous collection.
- Task commands expose execution state for `ShowBusy`, accept a trailing cancellation
  token and optionally generate a cancel command. Rebuild dependent projects for
  the [new command property types](docs/Upgrade3.md#validate-a-form-and-cancel-an-async-command).
- When a background update replaces a nested model, pending direct edits no
  longer overwrite the new model before the UI processes its notification.
- Two-way editors on notifying paths inside a `BindingGroup` or `ItemBindingGroup` now
  participate in commit and cancellation. Inline DataGrid templates also
  commit pending text edits with the row. Immediate edits outside declared groups
  remain eligible for direct updates.
- Shared collections no longer keep discarded WPF components alive before
  first mount. Mounted components use direct events. A rejected collection
  replacement keeps notifications working on the original collection.
- Panel components preserve an explicit `DataContext` binding even if its
  first value is null.
- `typed-xaml ai-rules` now recommends `{tx:Resource Key}` and explains the
  3.0 opt-ins. The shorter `{Resource Key}` fails compilation.
- The [Checkout suite](https://github.com/rosapanter98/typed-xaml-wpf/blob/v3.0.0-rc.1/samples/EquipmentCheckout/README.md#stress-the-editor-on-a-private-desktop)
  runs the workflow, extended binding checks, keyboard and popup probes and
  stress tests on private desktops. See [upgrading to 3.0](docs/Upgrade3.md)
  for the default binding mode and rollback steps.

## [3.0.0-preview.2]

- Direct bindings now respect nested data contexts, clear stale values when a model disappears, and refresh sibling editors after writes. Unsupported update triggers, searchable lists, and custom control defaults stay with WPF.
- Direct editors now commit only pending changes on focus loss, restore WPF defaults for missing intermediate objects, and ignore retired notifications after model reuse. Discarded views can be collected even if they never loaded.
- Direct bindings preserve pending edits and `OneTime` values on first load. Nested control events no longer write to parent bindings. Pre-load notifications use a weak reference to reduce allocations.
- Direct two-way bindings observe property changes even when an app handles the routed event. Replacing a list clears stale selected items and values while swapping models preserves the incoming selection.
- Direct two-way `SelectedIndex` follows moved rows and handles collection and model replacement. Paths with notify-data validation use WPF unless explicitly disabled. Editors accept corrections after common setter exceptions.
- Reactive components detach replaced collections, share notifications across inheritance, preserve nullable types, and validate property defaults and command signatures.
- Fixed input, drag and drop, clipping, splitter and transition handling in the optional controls. The AI rules tool now refuses to overwrite an existing file.
- Editable DataGrid columns such as `<Column Bind="Borrower" Editable="True" />` create a native text editor only during editing. Single-line editors skip hidden scrollbars and their drag binding. Boolean columns use a checkbox.
- Equipment Checkout exercises a reactive loan filter and both binding modes. The binding benchmark now runs generated XAML against stock WPF.

## [3.0.0-preview.1]

100% additive prerelease introducing three major pillars with **zero runtime DLLs** (classic MVVM remains unchanged):

- **Direct Zero-Boxing Binding Engine (Opt-In: `<TypedXamlDirectBindings>true</TypedXamlDirectBindings>`):**
  - Strips eligible WPF `Binding` / `MultiBinding` / `IMultiValueConverter` objects and emits direct typed C# `switch (e.PropertyName)` binders for `OneWay`, `OneTime`, multi-hop paths (null-safe with downstream hop cleanup), `{= expr}` inline expressions, `{Visible}`, `{tx:Not}`, inline & resource `DataTemplate` / `HierarchicalDataTemplate`s (`DisconnectedSource` recycling guards), `StringFormat`, typed `FallbackValue` / `TargetNullValue` (`bool`, numerics incl. `NaN`/`Infinity`, enums, `Nullable<T>`), `record struct` `DataType`s, `FrameworkContentElement` (`Run`), and `TwoWay` (`TextBox` + `Debounce` with `LostFocus` flush & caret preservation, `CheckBox`/`ToggleButton`, `Slider`/`ScrollBar`, `Selector` `SelectedItem`/`SelectedIndex`/`SelectedValue` with `ItemsSource`-first ordering & `NewItemPlaceholder` safety, `DatePicker.SelectedDate`, `Expander.IsExpanded`, `Popup.IsOpen`).
  - Automatic fallback to stock WPF bindings for validation rules, custom converters, `RelativeSource`, `ElementName`, `Style` setters/triggers, and `Items.Search`/`SortBy`/`Filter`.
  - Optional `<TypedXamlDirectBindingsReport>true</TypedXamlDirectBindingsReport>` emits informational `TX0241` per-view direct vs fallback coverage (safe under `TreatWarningsAsErrors`).
  - `PresentationSource` detach/re-attach with GC `WeakReference` leak-free verification and stale cross-thread `BeginInvoke` guards.
- **Reactive Component Authoring (`[Component]`, `[Observable]` / `[State]`, `[Prop]`, `[Command]`):**
  - `[Component]` on `partial class : UserControl | Window | Page` auto-implements `INotifyPropertyChanged`, auto-infers root XAML `DataType` (including VSIX IntelliSense member completion), and scopes `UserControl`/`Page` `DataContext` to `Content` so outer parent `[Prop]` bindings stay intact.
  - `[Observable]` (and `[State]` alias) on private fields generates notifying properties and **statically auto-tracks** transitive get-only computed properties (cycle-safe, zero `[NotifyPropertyChangedFor]`).
  - `[Prop]` on `partial` properties generates WPF `DependencyProperty` (supporting `Nullable<T>`, `double.NaN`, integral defaults, and generics) + computed-property notifications.
  - Collection-aware: `[Observable]` / `[State]` / `[Prop]` collections implementing `INotifyCollectionChanged` automatically track item additions/removals, detach on `PresentationSource` close (0 GC leaks), and re-sync on tab re-attach.
  - `[Command(CanExecute = nameof(...))]` on `void`, `Task`, or `Task<T>` methods generates a zero-dependency `ICommand` with automatic `CanExecuteChanged` (for both properties and methods) and async re-entrancy protection.
- **AI-Ready Rules CLI (`dotnet typed-xaml ai-rules`):**
  - Generates compact, token-efficient TypedXaml 2.10 / 3.0 rules via `--format agents|copilot|cursor|llms|stdout` (`--output <path>`).
- **Upgrade Guide:** Added [docs/Upgrade3.md](docs/Upgrade3.md) and documented `TX0241` & `TX2507` in [docs/Diagnostics.md](docs/Diagnostics.md).

## [2.10.2]

- **Inline state setters & `Transition` (`TypedXaml.Wpf`):** Emit local mutable `SolidColorBrush` elements for `ColorAnimation` (avoiding `Style.Seal()` frozen-brush crashes), require finite base values for `Width`/`Height`/`MaxWidth`/`MaxHeight` `DoubleAnimation`, validate `IsPressed`/`IsChecked`/`IsSelected` on the target type, and reject non-`StaticResource`/`x:Null` styles in `Style.BasedOn`.
- **Control flow, bindings & resources (`TypedXaml.Wpf`):** Preserve `xmlns:*` declarations on `<tx:Else>`, `<tx:Case>`, `<tx:Default>`, `<tx:Loading>`, `<tx:Error>`, `<tx:Loaded>`, and `<tx:Empty>`; support quoted `StringFormat='{0:C}'` in `{tx:Bind}`; track `tx:Switch` and `{tx:Async}` in Rename / Find References; pass `document.XmlNamespaces` in migration analysis & quick fixes; fix `TypedXamlGlobalXmlnsPrefixes` with `clr-namespace:...;assembly=...`, global `clr-namespace:;assembly=...`, dotted `x:Static` types, `<local:Array />` disambiguation, and `{tx:Resource}` unescaping.
- **Compiler, MSBuild & CLI (`TypedXaml.Wpf`, `TypedXaml.Wpf.Tool`):** Force UTF-8 pipe encoding in non-worker compiler mode so non-ASCII paths/diagnostics don't corrupt on OEM Windows code pages; handle duplicate `FullPath` linked pages and case-insensitive `.dll`/`.json`/`.exe` cache inputs; fix `dotnet typed-xaml doctor` for `Directory.Build.props` `<UseWPF>` inheritance and CPM `VersionOverride`.
- **Controls & Themes (`TypedXaml.Wpf.Controls`):** Fix `Avatar.Source` not rendering on `ImageBrush` (`{Binding RelativeSource=TemplatedParent}`), `Form` (`AutoGenerate`) leaking rebuilt `PropertyGrid` fields, `WindowAppearance` & `Layout.HideBelow` weak-event cleanup, `Grid.MinColumnWidth`/`StackBelow` & `Image.ImagePhase` handler leaks and NREs, `CommandPalette`/`DataGridBehaviors` binding preservation, `TagInput.RemoveTagCommand` `CanExecute`, and `Pagination`/`Rating` clamp notifications.

## [2.10.0]

- **Inline state setters & CSS-style `Transition` (`TypedXaml.Wpf`):** Added compile-time `Hover.*`, `Focus.*`, `Pressed.*`, `Disabled.*`, `Checked.*`, and `Selected.*` attributes (zero runtime DLLs) plus optional `Transition="150ms"` (`0.2s`, `0:0:0.15`) smooth easing animations (`ColorAnimation` + `DoubleAnimation` with `CubicEase`, automatically emitting mutable `SolidColorBrush` base setters). Expands into native WPF `Style` triggers, promotes matching local base attributes into base `Setter`s, preserves existing `Style="..."` via `BasedOn`, and reports `TX0226` with attribute spans on conflicts or invalid durations.
- **Control flow, `<tx:Await>` & graduation (`TypedXaml.Wpf`):** Added `<tx:Else>` inside `<tx:If>`, `<tx:Switch Value="...">` / `<tx:Case Is="...">` / `<tx:Default>` with compile-time enum member and duplicate-case validation (`TX0218`), `<tx:Empty>` inside `<tx:For>`, and `<tx:Await Task="...">` with `<tx:Loading>`, `<tx:Error>`, and `<tx:Loaded>` (automatically inferring `T` from `Task<T>` as the `DataContext` of `<tx:Loaded>`). Graduated control flow out of experimental with real WPF runtime & GC lifetime verification.
- **New controls & behaviors (`TypedXaml.Wpf.Controls`):** Added `FileDropZone`, `HotkeyBox`, `TransitionContentControl` (`Fade`, `SlideUp`, `SlideLeft`, `Scale`), `PinCodeBox`, `EmptyState`, `SplitContainer`, and `Clip.Radius` (frozen resize-tracking rounded clipping for any `FrameworkElement`), all with Light/Dark theme support, Controls Gallery integration, and GC lifetime verification.
- **Visual Studio Extension & Publishing (`TypedXaml.Wpf.VisualStudio`):** Added depth-aware nested brace coloring, customizable `Typed XAML binding options` classification (`Debounce`, `Mode`, `When`, etc.), IntelliSense & QuickInfo for inline state setters (`Hover.*`, `Focus.*`, etc.), enum member completion for `<tx:Case Is="...">`, Marketplace showcase graphic, and automated OIDC Trusted Publishing (`publish-vsix`) in `publish-nuget.yml`.
- **Architecture, Performance & CI:** Mechanically renamed internal solution, compiler/build/test projects, and namespaces to `TypedXaml.Wpf.*` (`src/TypedXaml.Wpf.slnx`); added O(n) compiler fast-path guards for `WpfNativeInlineStateSetters`, `WpfNativeStackPanelSpacing`, and `WpfNativeFocus`; refreshed the `TypedXaml.Wpf` NuGet README; and slimmed `windows-ci.yml` push triggers.

## [2.9.0]

- **Windows 11 window chrome & stock control theming (`TypedXaml.Wpf.Controls`):** Added opt-in `WindowAppearance.SyncTitleBar` (auto-syncs dark/light DWM title bar with `Theme.EffectiveModeChanged`), `WindowAppearance.Backdrop` (`None | Mica | Acrylic | Tabbed`), `<ui:Theme ApplyToStockControls="True" />`, and keyed styles `Tx.DataGrid`, `Tx.TabControl`, `Tx.TabItem`, `Tx.CheckBox`, `Tx.RadioButton`, `Tx.ScrollBar`, `Tx.H1`, `Tx.H2`, `Tx.MutedText`, and `Tx.Mono`.
- **New controls & behaviors (`TypedXaml.Wpf.Controls`):** Added `Skeleton`, `Drawer`, `TagInput`, `ProgressRing`, `FilePathBox`, `CopyButton`, `SegmentedControl`, `Badge`, `Pagination`, `StepBar`, `Avatar`, `Rating`, `TextHighlight`, and `DataGridBehaviors.ColumnChooser`; modernized `Tx.CheckBox`, `Tx.RadioButton`, and `Tx.ComboBox` for Dark Mode; sealed 8 leaf controls.
- **Interactive Controls Gallery:** Added `Show XAML` copyable snippet drawer, themed window chrome, live `Extras` tab, and `eng/Publish-ControlsGallery.ps1` standalone single-file publisher.
- **Compiler & Hot Reload (`TypedXaml.Wpf`):** Added opt-in `#if DEBUG`-only `<TypedXamlHotReload>true</TypedXamlHotReload>` shims for `{tx:Bind}`, `{tx:Visible}`, and `{tx:Call}` (zero runtime DLLs, stripped in Release); extended `Shortcut` to `MenuItem` (sets `InputGestureText`, registers window shortcut, checks duplicates); added `<WrapPanel Spacing="...">` shorthand; added warm-worker XAML parse caching.
- **CLI analyzer & doctor (`TypedXaml.Wpf.Tool`):** Added `dotnet typed-xaml doctor` (`--json` supported) for project/solution health checks; added `--summary`, `--broken-only`, `--fail-on-broken`, and `--json` flags to `analyze`; code-behind `DataContext` inference; stock WPF OneWay property recognition; `<ContextMenu>` scope boundary fix; and specific `Unverified` diagnostic reasons.
- **Memory-leak & VSIX fixes:** Fixed `Layout.HideBelow`, `CollectionEditor`, `Button.Shortcut`, `StateOverlay`, `Skeleton`, `ProgressRing`, and `CopyButton` cleanup on unload / `Window.Close()` with GC lifetime checks; fixed VSIX icon path and manifest schema order for Visual Studio Marketplace (`rosapanter98.TypedXamlWpf`).

## [2.8.0]

This release includes the forms and controls developed for 2.6 and 2.7. Use matching versions of the core and optional controls packages.

- [Build reusable controls](docs/Components.md) with shorter property declarations, checked template parts, event handlers and visual transitions. Visual Studio can suggest compatible parts and preview a missing part fix.
- [Edit drafts](docs/Forms.md) with validation, save and discard actions, lookup columns and custom cell editors.
- Add [search, navigation, settings and command menus](docs/Controls.md) with opt-in styles. Collapsing a focused pane or settings group restores keyboard focus to its toggle or header. Button menus respect a styled data context.
- [Share typed templates](docs/SimpleXaml.md#share-a-typed-template-across-views) across views and grid cells. Read a view's own model with explicit binding modes.
- [Migrate selected XAML files](docs/Migration.md) with `--file`. Preview the changes before applying them.

## [2.5.0]

This release includes the collection features originally planned for 2.4.

- Search, filter, sort and group [collection views](docs/Collections25.md) independently. Show [selection details](docs/Details25.md), loading states and empty messages.
- Use compact column formats and conditional setters. The Visual Studio extension adds completion and preview support for collection views and compact columns.
- Install [TypedXaml.Wpf.Controls](docs/Controls.md) for model-driven forms, number and date editors, multi-selection, dialogs and notifications. The optional package adds one runtime assembly.
- [Author WPF controls](docs/Components.md) with generated property metadata, read-only state, template parts, event cleanup and routed events. The core package still adds no runtime DLLs.

## [2.3.0]

Build responsive WPF forms with fewer controls and keep your existing styles. This release includes the work originally planned for 2.2.

- Set `MinColumnWidth` and `Spacing` on a Grid to fit fields to its available width. Use `StackBelow` for a fixed breakpoint.
- Add `Label`, `Required` and `ShowValidation` to text boxes, combo boxes and date pickers. `Required` adds the marker and accessibility metadata. Your model supplies the rules.
- Use `LiveEditing` for immediate updates. Link a validation summary to a named form or focus the first invalid field from a button.
- Give a button a `Shortcut` and show it in a tooltip with `ShowShortcut`. TX0237 warns about duplicate gestures in the same view.
- Get Visual Studio completion and hover help for the form properties supported by your package version.

See the [responsive form guide](docs/ResponsiveForms.md) and [500-view measurements](docs/BindingComparison.md#performance-measurements).

## [2.1.0]

This release keeps the 2.0 XAML syntax and package settings. No migration is required from 2.0.

- WPF can skip a temporary C# build when a compact view has an unused implicit `local` namespace. Expression bindings share converter code across views.
- Large projects can verify and parse C# files in parallel. A warm compiler worker can reuse unchanged syntax trees after checking their contents. Generator assemblies stay isolated per request.
- The editor and build use the same WPF parser settings. Completion and reference searches skip code generation.
- Inline item templates resolve row types separately from parent commands. Typed children of `PriorityBinding` and `MultiBinding` use the same rules with or without an explicit `.Bindings` element.

See the [build and memory measurements](https://github.com/rosapanter98/typed-xaml-wpf/blob/v2.3.0/docs/BindingComparison.md#final-21-comparison) for 500 views and Equipment Checkout.

## [2.0.0]

**Breaking change.** Compact XAML is enabled by default. Existing `tx:` markup
and ordinary WPF bindings still work. If a shorthand name conflicts with a
custom control or markup extension, [preview conflicts and choose an opt-out](docs/Upgrade2.md#upgrade-an-existing-project).
Set `<TypedXamlCompact>false</TypedXamlCompact>` to keep the 1.x preset.

### Views and bindings

- [Infer the view class](docs/Upgrade2.md#try-a-compact-view) from a unique matching code-behind class. Bind `SelectedItems` directly on a stock ListBox or DataGrid.
- [Edit compact DataGrid columns](docs/SimpleXaml.md#edit-compact-columns) with `IsReadOnly="False"` for writable string and Boolean properties. Other columns stay read-only by default.
- [Generate dependency properties, attached properties and view templates](docs/Components.md) in the app assembly.
- [Use BindBack](docs/ControlFlow.md#two-way-function-bindings) without repeating `Mode=TwoWay` when neither the view nor the binding specifies a mode.
- Try [experimental deferred and repeated content](docs/ControlFlow.md) with direct `tx:Load`, `tx:If` and `tx:For`.

### Editor and builds

- Preview conflicts with `dotnet typed-xaml analyze App.csproj --compact-preview`. Review [Visual Studio project settings](docs/EditorCompatibility.md) with `Ctrl+.` or preview a CLI change with `dotnet typed-xaml opt-out App.csproj`.
- Complete and repair editable column paths in Visual Studio 2026. Open a Designer preview from a standalone compact Grid.
- [Reuse verified preparation](docs/NativePublication.md#reuse-after-editing-a-view) after identical saves and skip duplicate configuration work in the final C# pass.

## [1.8.0]

- [Opt into compact views](docs/NativeDevelopment.md#compact-project-preset) with `TypedXamlCompact`. Omit common namespace declarations, refer to a unique project model and shorten Grid layout.
- [Define DataGrid columns by member path](docs/SimpleXaml.md#write-a-compact-datagrid) and [virtualize grouped lists](docs/SimpleXaml.md#virtualize-grouped-lists) with native WPF.
- Complete compact column paths in Visual Studio 2026. Use [Quick Actions](docs/Migration.md#shorten-an-existing-view) to shorten equivalent properties and markup extensions.
- [Overlap XAML preparation and generator discovery](https://github.com/rosapanter98/typed-xaml-wpf/blob/v2.3.0/docs/BindingComparison.md#checkout-edits-during-18-development) while preserving generated member validation.

- [Rename a C# property](docs/Migration.md#preview-xaml-references-before-renaming-a-viewmodel-property) across loaded projects and verified XAML paths with a combined preview and one Visual Studio undo.
- Automatically [reuse the compiler](docs/NativeDevelopment.md#optional-compiler-process-reuse) on eligible local XAML edits without peer generators. Verify large sets of additional files in parallel.
- Refresh clean Designer snapshots, preview more control states and complete null-conditional expression paths.
- Use `tx:Items.EmptyText`, `tx:Button.ShowBusy` and `tx:ContextMenu.InheritDataContext` on standard WPF controls.

- Preview compact styles and templates in the Visual Studio Designer through a generated snapshot.
- Complete and inspect shared data template keys, navigate to definitions and correct TX0234 when exactly one compatible replacement exists.
- Complete nested property patterns and reuse editor results while filtering members. Use F12 for definitions and Shift+F12 for XAML references.
- Convert supported WPF text bindings to shorthand in opted-in projects. [Inspect prepared markup and generated C#](docs/Migration.md#inspect-the-wpf-behind-a-view) with `dotnet typed-xaml expand`.

## [1.5.0]

Use one WPF `DataTemplate` for a list and its detail pane. The compiler checks
typed bindings in the template and reports [TX0234](docs/Diagnostics.md#tx0234)
at a named reference when the model types are incompatible. WPF still picks
implicit and dynamic templates at runtime.

- [Share a checkout row across views](docs/SimpleXaml.md#share-a-typed-template-across-views). Use `tx:Scope.DefaultBindMode="OneTime"` once per dictionary for immutable records.
- [Preview binding repairs](docs/Migration.md#preview-and-verify-binding-repairs) and build diagnostics with `dotnet typed-xaml fix App.csproj --json`. Add `--apply` to write the edits and rebuild. The CLI rolls back its changes if verification fails.
- [Search a ComboBox, select text and remember window placement](docs/SimpleXaml.md#search-a-combobox-copy-text-and-restore-a-window) on standard WPF controls.
- [Reuse identical generated files](https://github.com/rosapanter98/typed-xaml-wpf/blob/v2.3.0/docs/BindingComparison.md#reusing-unchanged-generated-files) after rechecking views on C# edits.

Upgrade [TypedXaml.Wpf](https://www.nuget.org/packages/TypedXaml.Wpf/1.5.0) and the optional
[CLI](https://www.nuget.org/packages/TypedXaml.Wpf.Tool/1.5.0) together to use repairs.
Existing bindings need no migration. No new runtime DLLs are required.

## [1.3.0]

- [Preview a property rename](docs/Migration.md#preview-xaml-references-before-renaming-a-viewmodel-property) in Visual Studio 2026 or the CLI. Check ordinary WPF paths alongside typed bindings and report uncertain references separately with `--json`.
- [Bind tree selection and follow a scrolling log](docs/SimpleXaml.md#select-a-tree-item-and-follow-a-log) using standard WPF controls.
- Batch disk writes through the operating system cache for [generated XAML and C#](docs/NativePublication.md#storage-and-authority). The build still validates the files before publishing them.

## [1.2.0]

- [Reveal selections and open the clicked row](docs/SimpleXaml.md#reveal-and-open-rows) with typed commands on ListBox and DataGrid.
- [Add a clear button and automatic tooltips](docs/SimpleXaml.md#clear-a-field-and-reveal-trimmed-text) to stock WPF controls.
- [Submit a TextBox on Enter](docs/SimpleXaml.md#submit-a-search-on-enter) with a guarded method or an existing command.
- [Synchronize selected rows](docs/SimpleXaml.md#share-a-selection-between-a-list-and-a-grid) between a ListBox, a DataGrid and a view-model collection.
- [Omit the prefix on Bind, Call and Visible](docs/SimpleXaml.md#omit-the-prefix-on-bind-call-and-visible)
  with `TypedXamlImplicitExtensions`. This switch works independently of
  `TypedXamlImplicitProperties`. Existing projects keep their current syntax by default.
- Use the Visual Studio extension to complete members in these shorter forms,
  navigate to a property and see its type on hover. The CLI can
  [preview XAML references before a rename](docs/Migration.md#preview-xaml-references-before-renaming-a-viewmodel-property).

Compare the Checkout [short form](samples/EquipmentCheckout/Verification/ImplicitButtonCallProbe.xaml),
[explicit form](samples/EquipmentCheckout/Verification/CompiledButtonCallProbe.xaml)
and [stock WPF](samples/EquipmentCheckout/Verification/StockButtonCallProbe.xaml).
The [search](samples/EquipmentCheckout/Verification/CompiledLoanSearchProbe.xaml)
and [row actions](samples/EquipmentCheckout/Verification/CompiledLoanActionsProbe.xaml)
examples show the new control helpers.

## [1.1.0]

- [Drop the prefix on seven control properties](docs/NativeDevelopment.md#control-properties-without-the-tx-prefix)
  with `TypedXamlImplicitProperties`. The setting defaults to off.
- [Write compact WPF styles and control templates](docs/SimpleXaml.md#write-a-compact-style-or-control-template)
  with `tx:Style`, `tx:Template`, `tx:When` and `tx:Set`. The same project setting lets you omit `tx:` on all four.
- Use List Members in the Visual Studio extension to discover properties,
  Boolean conditions and named template targets. For Visual Studio Designer previews, keep standard WPF style and template markup.

Try the [Checkout editor](samples/EquipmentCheckout/Verification/ImplicitPropertiesProbe.xaml)
and compare the [prefix-free](samples/EquipmentCheckout/Verification/ImplicitCompactTheme.xaml),
[prefixed](samples/EquipmentCheckout/Verification/CompiledCompactTheme.xaml)
and [stock WPF](samples/EquipmentCheckout/Verification/StockCompactTheme.xaml) themes.
[1.1 verification run](https://github.com/rosapanter98/typed-xaml-wpf/actions/runs/49136080698)

## [1.0.0]

Typed XAML 1.0 supports C# WPF projects using the Native compiler. The
[1.x compatibility contract](https://github.com/rosapanter98/typed-xaml-wpf/blob/v2.3.0/docs/WpfCompatibility.md#what-stays-compatible-in-1x)
covers both the Visual Studio syntax and the shorthand. See the
[upgrade guide](docs/Migration.md#upgrading-project-settings) for earlier versions.

- Prefer `tx:DataGrid.RowType` for DataGrid columns. Existing
  `tx:Grid.RowType`, `tx:RowType` and all other shorthand still compile.
- [Compiler settings](docs/Migration.md#upgrading-project-settings) have
  shorter names. Existing names keep their values. Conflicting settings
  report TX0302. C# projects can remove `TypedXamlBackend=Native`.
- [Compiler reuse](docs/NativeDevelopment.md#optional-compiler-process-reuse)
  is available as an experimental opt-in on Windows.
- The Visual Studio 2026 extension shows property types and XML
  summaries. List Members supports expressions, `tx:Format`, `tx:Call`
  methods and arguments, `tx:Label.For` targets and `tx:DataGrid.Columns`.
  Accepting a completion can add a missing `xmlns:tx`. Typed XAML colors
  are configurable in Fonts and Colors.
- Incremental builds restore reused pages in order and validate the input
  manifest without building a second XML tree.
- Native builds skip event mapping work on views without possible event
  hookups and reuse parsed views for optional ordinary binding validation.
- Connect a label to a named input with `tx:Label.For` and combine checked
  paths in a display string with `tx:Format`.
- Set `tx:Form.IsTextReadOnly` on a container for inherited text editing rules.
  Individual text boxes can opt back into editing. This replaces the
  development-only `tx:Form.IsReadOnly` spelling.
- Select ordered read-only columns with `tx:DataGrid.Columns`. The compiler
  checks row properties and generates checkbox columns for Boolean values.
- Set `tx:Grid.RowSpacing` and `tx:Grid.ColumnSpacing` for fixed gaps. The
  compiled WPF grid includes spacer tracks, so code sees physical indices.
- Choose `tx:Scope.DefaultUpdateSourceTrigger` once on the view. Per-field
  overrides still work and stock WPF bindings keep their existing timing.
- Use `tx:TextBox.Placeholder`, `tx:TextBox.SelectAllOnFocus` and
  `tx:Items.EmptyTemplate` for search and empty results.
- `HasError(EditorForm)` includes descendant errors for a named panel,
  border or group box, including fields added at runtime.
- [Watch a named field](docs/SimpleXaml.md#show-a-typed-validation-error) with
  `tx:Visible HasError(QuantityField)` and `tx:Not HasError(QuantityField)`.
  This covers invalid edits that never reach the model. Find References and
  Rename also recognize model properties in `tx:Error` and `HasError`.
- The native compiler reuses the prepared view's class name during event
  checks, saving a second XML parse.
- Compact grids now have [editor-friendly attached properties](docs/SimpleXaml.md#shorten-grid-layout).
  Use `tx:Grid.Rows`, `tx:Grid.Columns` and `tx:Grid.Cell`. The concise build aliases still work.
- Grid layout expansion now preserves authored debug locations for prefixed
  WPF elements when their positions can be kept.
- Pending async `tx:Call` event handlers release the view while they await
  the model. A missing guard operand now prevents an event call.
- Large builds write independent compiler outputs concurrently. Editing an
  event mapping leaves unrelated generated files unchanged.
- **Breaking change** — C# WPF now uses the Native compiler exclusively.
  Selecting `TypedXamlBackend=SourceGen` or enabling
  `TypedXamlAutoMergeClasslessResources`, `TypedXamlAppendPoweredBy` or
  `TypedXamlInferClassFromPath` reports [TX0317](docs/Diagnostics.md#tx0317).
  The CLI no longer accepts `--sourcegen`. Projects that require the old
  backend can stay on 0.9.0.
- With `TypedXamlValidateBindings` enabled, Native checks ordinary binding
  paths even when Roslyn build analyzers are disabled.
- The Visual Studio 2026 tests now cover unsaved parent command typos
  in item templates, including the Error List and editor underline.
- Primary WPF targets are .NET 10 and .NET 11. SDK-style .NET Framework
  4.8.1 apps can use asynchronous `tx:Call` methods returning `Task`
  without adding a dependency on `ValueTask`.

## [0.9.0]

- Native WPF buttons, menu items, hyperlinks and mouse gestures can use
  [`Command="{tx:Call SaveAsync(), When='CanSave'}"`](docs/SimpleXaml.md#call-a-view-model-method-from-a-command).
  The compiler checks the method and guard. WPF uses `CanExecute` to disable
  each command while it runs. Buttons in typed item templates use the current row.

- In a flat list's inline item template, [`Parent.Return(Item)`](docs/SimpleXaml.md#call-the-parent-view-model-from-an-item-template)
  passes the current row to a method on the list's view model. A `When`
  guard can observe properties on both models.

## [0.8.0]

- **Breaking change for Visual Basic.** Use TypedXaml.Wpf 0.7.0 for VB
  projects or [switch to standard WPF](docs/SourceGen.md#visual-basic-projects).
  Unsupported configurations now report [TX0318](docs/Diagnostics.md#tx0318).
- C# SourceGen remains available during migration. Run
  [`dotnet typed-xaml analyze MyApp.sln --sourcegen`](docs/Migration.md#check-sourcegen-dependencies-before-switching-to-native)
  to find affected projects, class inference settings, automatic resource
  merges and generic child controls without editing the solution.
- [Preview the switch to Native](docs/Migration.md#switch-one-project-to-native)
  with `dotnet typed-xaml migrate MyApp.csproj --sourcegen`. For eligible
  projects, `--apply` changes only the backend setting. It checks Debug and
  Release inputs, builds the default configuration, and rolls back a failed edit.
- Native reads a verified XAML snapshot once for peer generators and page
  preparation. It still checks the content hash before sharing the text.
- The package omits unused Mono.Cecil plug-ins for both MSBuild hosts.

## [0.7.0]

- Native builds check large sets of files and parse XAML pages concurrently.
  The compiler still reports diagnostics in project order.
- Unchanged builds do less work to verify generated files and map WPF event
  handlers back to XAML. Edits that preserve a file's size and timestamp
  still invalidate stale output.

## [0.6.0]

- Editing a Native WPF view can reuse the prepared XAML and generated C# for
  unchanged views. Changes to shared resources or generated model members
  trigger fresh checks.
- Native bindings emit less C# for each view in a multi-view project.
- Rename preview follows individual properties through nested paths and
  reactive expressions. It reports the proposed edits without changing files.
- Visual Studio Quick Actions can jump from a typed property in XAML to its
  C# declaration and find its XAML uses from C#. Typed binding completion
  now opens after a dot and narrows as you type.
- SourceGen still runs but reports [TX0317](docs/Diagnostics.md#tx0317).
  See the [migration steps](docs/SourceGen.md#migrating-from-sourcegen-in-06).

## [0.5.0]

- The migration CLI can preview verified references in direct Native WPF
  bindings before you rename a declared ViewModel property.

- With ordinary binding validation enabled, Visual Studio Quick Actions can
  repair a verified typo in a stock WPF binding and preserve its options.

- A guarded async `tx:Call` event now waits for the current invocation on
  that receiver to finish before accepting another event.

- Native `tx:Focus.When` requests keyboard focus once when a checked
  Boolean becomes true and its control is ready in the active window.

- Native `tx:Call` can connect a stock `KeyBinding.Command` to a checked
  view-model method. It supports a Boolean guard and blocks repeat
  execution while an async method is running.

- Native `tx:Match.Cases` selects the first content template whose checked
  condition is true. Supply a default template for the remaining states.

- Native `tx:Trigger` checks a Boolean condition in a style or template and
  applies its setters through an ordinary WPF data trigger.

- Native `tx:TemplateBind` checks bindings against a control template's target
  type. It supports nested paths, converters, two-way edits, and read-only
  expressions.

- Native `tx:Control` binds a child to a checked dependency property on its
  owning `UserControl` while preserving the inherited data context.

- Native `tx:ContentControl.Load` creates an inline template when its Boolean
  binding becomes true and clears it when the condition becomes false.

- Native `tx:Bind` maps a Boolean to `Visible` or `Collapsed` when the
  target is a WPF `Visibility` property.

- Native `tx:Bind` supports a checked format method and reverse `BindBack` method
  on editable properties. Reverse calls follow WPF source-update timing and
  validation.

- Set `tx:Scope.DefaultBindMode` on a Native view to share a binding mode
  across its typed bindings. An explicit binding mode overrides the view.

## [0.3.0] · 2026-12-11

- Native uses up to eight page preparation workers for projects with at least
  256 selected XAML pages and 16 available logical processors.

- A typed expression returning `T?` can bind to a target of type `T`
  when it supplies an explicit `TargetNullValue`.

- Native asks for the inline item template's actual source type when a
  keyed container style in the same XAML file redirects its content.

- `tx:Resource` reports `TX0228` when WPF can use a merged value after
  caching a primary `x:Null`. A resource that is always null still gets a
  strict type check.

- Typed resource checks follow WPF fallback when a null merged entry
  yields to an earlier dictionary's value.

- Default compiled children in direct MultiBinding and PriorityBinding
  collections require a writable source when WPF would write to it.

- Validation notifications refresh the bindings that observe the changed
  errors, including shared templates and multiple bindings on one element.

- Async task completions refresh bindings on the affected element even
  when a template shares the binding across many elements.

- Native projects generate a single copy of each validation and async
  binding helper used by the assembly.

- Shared `tx:Error` and `HasError` bindings keep refreshing on live UI
  dispatchers when another dispatcher shuts down.

- SourceGen resolves inline `x:Type` through the declared XAML namespace even
  when the view contains another CLR type with the same name.

- Compiled bindings report `TX0402` with the authored XAML location when a
  getter throws `FormatException`. WPF continues to apply its normal
  fallback and retry behavior.

- Native checks literal replacements on typed `PriorityBinding` and
  `MultiBinding` children when the collection targets a known WPF dependency
  property directly. The XAML editor validates object-form bindings and
  underlines an invalid replacement value where it was authored.

- Native checks built-in WPF style and control template targets carried in
  a referenced project's compiled resource dictionary.

- A typed inline item template requires an explicit type when an inline
  container style redirects its content or a container style selector can run.

- Native checks replacement values on stock DataGrid checkbox columns
  against the cell's nullable Boolean type when the column supplies a
  separate clipboard binding. When WPF reuses the cell binding for clipboard
  and automation, it can also use replacement values such as text.

- Native catches get-only source paths for more stock WPF properties that
  default to two-way binding, including popup `IsOpen` and window state.
- A typed switch expression with an explicit `FallbackValue` uses it when no
  arm matches. A matched null value still uses the configured `TargetNullValue`.

- Native checks `tx:Resource` values in stock style trigger setters against
  the style target's property type.
- Typed command-parameter checks still run when the command or parameter
  binding enables WPF source or target update notifications.
- Ejection preserves the original bytes of stock WPF pages, including pages
  authored in Windows-1252.

- The Visual Studio extension completes typed binding properties in List
  Members. Pressing Tab replaces the property segment under the caret.
  Tab and Enter keep stock WPF completion available in the same session.
- Native reports a misspelled model property in an expression (`TX0201`) at
  the original token when it can verify the location. A single close match
  among readable properties appears as a spelling suggestion.
- `tx:Error` and `HasError` update sibling fields when reading a validation
  error raises `ErrorsChanged` with a null or empty property name.
- Native discovers typed views that use aliases set in
  `TypedXamlGlobalXmlnsPrefixes`. With `TypedXamlEmitGeneratedFiles=true`,
  it prints the paths of the prepared XAML and generated C#.
- `TypedXamlNativeSkipPeerAssemblies` can exclude source generators from the
  Native compiler pass. MSBuild still runs them for normal C# compilation.
- Visual Basic SourceGen preserves compiled event handlers and WPF
  `StartupUri` when starting the app.

- The Visual Studio Quick Action can fix misspelled row properties in typed
  DataGrid column bindings, clipboard bindings, and hyperlink labels.
- Computed `CommandParameter` values are checked against typed commands. For
  example, passing a Boolean expression to `IRelayCommand<int>` reports `TX0225`.
- Automatic migration keeps stock display bindings when a derived view model
  could hide the bound property. The CLI checks that the installed analyzer
  supports this rule before applying its suggested edits.
- Typed bindings preserve escaped quote characters in `FallbackValue`,
  `TargetNullValue`, `StringFormat`, and `ConverterParameter`.
- Resource checks follow versioned and signed WPF pack URIs when the assembly
  identity matches. For a culture-specific reference, WPF resolves the neutral
  theme at runtime. [Referencing a theme dictionary](docs/SimpleXaml.md#check-a-resource-key-and-value-type)
- Native continues to infer item and row types when `ItemsSource` enables
  WPF source or target update notifications.
- Inline `DataGrid.RowDetailsTemplate` bindings can use the stock grid's inferred
  row type. For hierarchical templates in trees and menus, declare the header
  type. WPF can reuse the template for children with a different type.
- The migration tool's optional `analyze --resources` scan locates explicit string
  keys without a recognized XAML reference across the supplied projects.
- Quick Actions can repair a typed binding typo inside a classless resource dictionary.
- Native checks the parameter of Prism 9's `AsyncDelegateCommand<T>` and
  reports `TX0225` when WPF would pass an incompatible value.
- With automatic page selection, editor diagnostics follow unsaved XAML edits.
  Adding the first typed binding to a stock page can now flag a misspelled path
  before you save it.
- Native checks public constants and enum members passed to typed commands through
  an `x:Static` attribute or property element. An incompatible value reports `TX0225`.
- Typed resource lookups and the optional duplicate-key audit recognize
  public string constants declared in the current project or a verified direct
  project reference, including keys used through `x:Static` in app-local XAML.
- Native defers a typed resource lookup to WPF when a merged dictionary can
  replace the entry in code. Known entries in closer dictionaries still receive
  compile-time type checks. Ignored design markup in a nested dictionary no longer
  hides errors in the resources WPF actually loads.
- Visual Basic SourceGen preserves `x:Shared="false"` in compiled resource
  dictionaries. A reference to `App.Themes` now keeps its assembly name when
  the application itself is named `App`. Normalized pages retain their XML encoding.

- Native row inference follows stock WPF property lookup. If a runtime subtype
  can hide the collection property, declare the row type on the template or grid,
  or use `tx:Bind` to select the declared property.
- `tx:Scope.PreviewBindings="True"` lets simple typed display bindings read a
  design model in the WPF Designer. An explicit `d:Text` still takes precedence.
- Native dictionaries can expose their direct string keys as C# constants with
  `tx:ResourceKeys.Class`. Use them in code-behind or in stock WPF `x:Static` markup.
  Native views can reference these classes through an application-defined XAML namespace.
- A WPF project using Windows-1252 can bind to C# properties such as `Résumé`.
  Generated accessors now tell the C# compiler which encoding to read.
- SourceGen reports an unresolved `x:TypeArguments` type at its XAML element (`TX0101`).
- A Native view can bind to registered dependency properties on an inherited
  `DataContext`, including dotted paths. WPF handles notifications, source
  replacement, and TwoWay writes. [Example](docs/SimpleXaml.md#bind-to-a-dependency-property-on-the-datacontext)
- Literal text and dictionary keys retain WPF's leading-space and escape
  semantics. The migration tool also preserves these literals when a project
  uses an older analyzer.
- The migration tool finds ordinary bindings in partially migrated Native projects.
  It can preview and apply single-binding replacements on pages compiled by Native
  for every owning target, then rebuilds and checks the edited pages.

- Native checks for a writable source when a stock checkable menu item,
  selection container, calendar or date picker display date, or progress bar
  uses a two-way binding by default. Use `Mode=OneWay` to display a get-only value.
- Native checks generic command arguments on stock WPF controls, including
  keyboard and mouse bindings, when a named element or typed ancestor supplies
  a statically known command or parameter.
- Native resolves project-local string constants used as dictionary keys through
  `x:Static`, including overrides in merged dictionaries. Peer source generators
  can consume the classes emitted by `tx:ResourceKeys.Class`.
- Native infers template and grid row types when a direct `tx:Bind` on
  `ItemsSource` reads a typed collection from a named element in the same scope.
  On stock WPF controls, a sealed `DependencyObject` data context can also supply
  the collection through a registered dependency property.
- Native checks the default TwoWay binding on stock `Selector.IsSelected` targets
  and reports malformed `GridLength` replacements on grid columns and rows.
- Native checks `FallbackValue` and `TargetNullValue` literals for WPF brushes,
  colors, and layout types, as well as GUIDs, `TimeSpan`, and fully specified
  `yyyy-MM-dd` dates, including nullable targets. Errors point to the binding
  that supplied the value.

## [0.2.0] · 2026-12-10

- The Native backend automatically detects eligible typed XAML in C# WPF
  projects that reference the package. Use `urn:typed-xaml` in new views,
  `TypedXaml*` settings in project files, and `TX*` diagnostic IDs. Rename the
  old project properties and page metadata when upgrading. `TX0302` points
  out legacy settings during build, and conditional code uses
  `TYPED_XAML_ENABLED`. Compiled views using the old `urn:wxsg` namespace
  report `TX0229`. Declare `Mode=OneWay` where a migrated binding should retain
  its 0.1 direction.
  Shared compiler diagnostics now use the [Typed XAML diagnostic IDs](docs/Diagnostics.md#shared-compiler-diagnostics).
- The build-tool package uses the .NET 8 SDK analyzer baseline and adds no
  app runtime DLL. Native publication can recover after a project or assembly
  rename and after moving or copying a project with its intermediate files.
- Native infers item types for supported templates and DataGrid columns,
  checks command parameters and resource keys and types, and expands compact
  Grid definitions and StackPanel spacing to stock WPF markup.
- Ignorable foreign property elements stay out of `ItemsSource` and
  `ItemTemplate` inference.
- Native preserves WPF resource lookup when a control or view supplies a key
  in its constructor. Inline resource entries keep earlier keys. An explicit
  dictionary replaces them when WPF assigns it.
- Native infers inline item template and stock DataGrid column binding scopes
  inside typed templates in a `ResourceDictionary`. Stock template columns
  pass the owning grid's row type to inline display and edit templates.
- A stock ListView infers the row type for display bindings and inline cell
  templates in its stock GridView, including inside a typed dictionary template.
  Visual Studio offers typo repairs for supported GridView display bindings.
- Native checks direct typed and literal parameters for Prism
  `DelegateCommand<T>` and ReactiveUI `ReactiveCommand<TParam, TResult>`
  alongside CommunityToolkit relay commands. Both the command and parameter
  paths can include indexers.
  Native also checks stock property elements containing `x:Null`, a literal
  `System.String`, or a literal `System.Int32`.
- Format failures during expression conversion to text and null argument
  arrays passed to `string.Format` report `TX0401` and use the configured
  WPF fallback.
- Native respects a dictionary assigned directly to `Resources` in property
  syntax. For custom dictionaries and markup-extension replacements, WPF
  resolves the resource at runtime.
- Native checks string-keyed resources in local and referenced WPF theme
  dictionaries that also contain `ComponentResourceKey` entries.
- Native checks known WPF style target types when `tx:Resource` assigns a
  control style or a base style. It checks known control template targets when
  assigning the stock `Control.Template` property or setting it through a
  direct setter in a stock style.
- Native reports a read-only data-context path at build time for built-in controls with
  known TwoWay defaults, including `Calendar.SelectedDate`, `Expander.IsExpanded`,
  `TreeViewItem.IsSelected`, and `ScrollBar.Value`. Explicit `Mode=OneWay` still
  works with a get-only source.
- The WPF dispatcher no longer retains a `tx:Async` binding converter after
  its view is collected.
- Native replays preparation warnings on cached builds and applies the current
  MSBuild warning policy. Reference assembly content changes invalidate the cache.
- Native checks more ordinary WPF binding paths, including named elements,
  selectors, and explicitly typed ancestor data contexts. It supports shorthand
  for self and templated-parent sources and typed visibility from a WPF ancestor.
  When Native can verify a missing member in an ordinary binding path, TX0210
  points to that member in build output and the editor.
  The design-time schema recognizes both relative-source forms and the
  `DataType` option on ancestor visibility.
- Native accepts `tx:Scope.DataType` as an editor-resolvable source type hint,
  using the same namespace as `tx:Bind`. The ignorable
  `urn:typed-xaml:scope` syntax remains available.
- The design-time schema loads typed children in WPF binding collections and
  preserves style defaults when a setter's target property is still being resolved.
- The editor analyzer checks typed resources against the project's application
  resources, linked XAML dictionaries, and supported compiled project-reference
  dictionaries.
- A stock-only edit reuses the empty Native publication when the forwarded build context stays the same.
- Native shares the generated property descriptor implementation within each consuming assembly.
- The WPF compiler reads assembly namespace prefixes once per Roslyn compilation.
- Native prepares independent pages concurrently and preserves their diagnostic
  order. Projects can exclude peer generators from Native preparation.
- Direct SourceGen preparation reserves the intermediate directory before writing
  selection or WPF cache files. Standalone Native runs share the same lease file
  with MSBuild so Clean cannot remove their active staging.
- Native expressions can read uniquely named controls directly alongside model
  properties and subscribe to changes through ordinary WPF namescope resolution.
- Reactive collection `Count` expressions follow collection notifications and
  ordinary WPF property notifications, including through read-only interfaces.
- Typed expressions observe properties read by nested and dotted patterns in
  `is` expressions and switch arms.
- Typed expressions infer an enum constant in equality comparisons against a
  direct enum or nullable enum property. Existing model members take precedence.
- The migration tool analyzes ordinary bindings, converts verified bindings,
  and can eject supported projects into a package-free WPF build. An optional
  Visual Studio extension offers migration and compiler-backed typo fixes.
  Migration carries design-derived type hints into `tx:Scope.DataType`.
  Ejection retains Blend designer attributes and designer-only controls in class-backed
  views, honoring nested markup compatibility scopes to preserve runtime behavior.
- Visual Studio Error List entries link to the documentation for each Typed
  XAML diagnostic.
- Visual Studio Quick Actions use the editor caret for default line requests
  and compare the owning C# targets even when the IDE adds a XAML editor project.
- Native infers typed bindings from WPF template DataType values written as
  markup extensions or as a stock x:Type or x:TypeExtension object in
  `DataTemplate.DataType`. Row type diagnostics use `tx:Grid.RowType`.
- Native checks the resource visible at the point of a `tx:Resource` reference
  when an ordinary element declares its `Resources` later in the same XAML.
- Native binding collection children preserve literal WPF options such as
  StringFormat and FallbackValue, including XML quotes and escaped braces.
- The Native analyzer reports diagnostics for individual XAML documents when
  Roslyn requests file-scoped analysis. Typo checks reuse the project's resource
  snapshot and the current C# compilation. Live Native diagnostics point to the
  missing member in a compiled binding when its authored span can be verified.
- The Visual Studio extension shows Native diagnostics in the XAML editor and
  Error List as you edit XAML and C#. Target-specific findings identify the
  reporting frameworks, and identical findings share one entry.
- Native Debug BAML preserves the authored element locations when generated
  attributes such as StackPanel margins fit without moving another element.

## [0.1.0] · 2026-12-01

- First stable release of `TypedXaml.Wpf`, with both Native and SourceGen.
- Native preparation invalidates its cache when build configuration content
  changes.
- The Equipment Checkout sample puts stock WPF and Typed XAML editors side by
  side using a shared ViewModel.

## [0.1.0-preview.2] · 2026-11-30

- Added typed `ElementName` and `RelativeSource` sources and indexed paths to
  Native compiled bindings.
- Added a complete one-view installation and binding quickstart.

## [0.1.0-preview.1] · 2026-11-30

- First preview of `TypedXaml.Wpf` with Native compiled bindings, inline C#
  expressions, visibility helpers, and the SourceGen backend.

[2.3.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v2.3.0
[2.1.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v2.1.0
[2.0.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v2.0.0
[1.8.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v1.8.0
[1.5.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v1.5.0
[1.3.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v1.3.0
[1.2.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v1.2.0
[1.1.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v1.1.0
[1.0.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v1.0.0
[0.9.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v0.9.0
[0.8.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v0.8.0
[0.7.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v0.7.0
[0.6.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v0.6.0
[0.5.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v0.5.0
[0.3.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v0.3.0
[0.2.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v0.2.0
[0.1.0]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v0.1.0
[0.1.0-preview.2]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v0.1.0-preview.2
[0.1.0-preview.1]: https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v0.1.0-preview.1
