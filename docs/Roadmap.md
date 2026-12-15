# Typed XAML for WPF roadmap

1.8 combines the work since 1.5.0. See [what still has limits](#what-still-has-limits-in-18)
before adopting the new syntax. The [syntax index](README.md) lists examples
and the [release procedure](NativeDevelopment.md#release-a-version) covers publication.

## 1.8 — Compact views and large lists

Existing projects keep their defaults.

- Enable [compact syntax](NativeDevelopment.md#compact-project-preset) with one project setting. Omit common XML declarations, name a unique project model directly and use `Rows`, `Columns`, `Row` and `Column` for layout.
- Declare [read-only DataGrid columns](SimpleXaml.md#write-a-compact-datagrid) by path. A Boolean property produces a checkbox and a nested path supplies the sort member.
- Use [column completion](Migration.md#navigate-between-xaml-and-c) in Visual Studio 2026. [Shorten existing markup](Migration.md#shorten-an-existing-view) with a Quick Action that checks equivalent compiler output.
- [Virtualize grouped lists](SimpleXaml.md#virtualize-grouped-lists) with native WPF settings. The [Checkout comparison](../samples/EquipmentCheckout/Verification/CheckoutInventorySmoke.cs) verifies recycled data, a grouped list and pixel parity for the grid.
- Overlap XAML preparation with generator discovery. Check generated member changes with MVVM Toolkit and [compare incremental builds](BindingComparison.md#checkout-edits-during-18-development).

## 1.7 — Refactoring, build speed and WPF feedback (included in 1.8)

- [Rename a public C# property](Migration.md#preview-xaml-references-before-renaming-a-viewmodel-property) across loaded projects. Preview the declaration, C# references and verified XAML bindings together. One Undo restores the open buffers.
- [Reuse the compiler](NativeDevelopment.md#optional-compiler-process-reuse) for eligible local XAML edits and verify large sets of additional files in parallel. Preserve method-body invalidation and generator isolation.
- Refresh an unchanged [Designer snapshot](SimpleXaml.md#write-a-compact-style-or-control-template) and inspect checked, selected and read-only states. Complete property chains such as `Owner?.Name?.Length` in expressions.
- [Label an empty list](SimpleXaml.md#show-a-placeholder-and-an-empty-list), [show progress on async buttons](SimpleXaml.md#call-a-view-model-method-from-a-command) and [bind a context menu to the current row](SimpleXaml.md#keep-a-context-menu-bound-to-its-current-row). Try all three in the [Checkout verification view](../samples/EquipmentCheckout/Verification/CompiledLoanFeedbackProbe.xaml).

## 1.6 — Visual Studio 2026 and generated output (included in 1.8)

- [Preview compact styles and templates](SimpleXaml.md#write-a-compact-style-or-control-template) with a Designer snapshot. The raw source stays editable.
- [Find compatible shared templates](Migration.md#navigate-between-xaml-and-c), inspect their model types and navigate to their definitions. Offer a TX0234 fix only for a unique compatible key.
- Reuse completion candidates while typing. Support nested property patterns, shorthand highlighting and XAML navigation commands.
- [Convert eligible text bindings](Migration.md#convert-verified-bindings) using the project's shorthand settings.
- [Inspect generated WPF and C#](Migration.md#inspect-the-wpf-behind-a-view) for a saved view with `dotnet typed-xaml expand`.

The [editor and build measurements](BindingComparison.md#performance-measurements)
cover completion, worker reuse and Checkout edits.

## 1.5 — Reusable typed components

Version 1.5 includes the work originally planned for 1.4.

### Share a typed checkout row across two views

[Declare one template](SimpleXaml.md#share-a-typed-template-across-views)
for equipment, borrower, status and quantity. The
[Checkout example](../samples/EquipmentCheckout/README.md#reuse-the-checkout-row)
uses the same WPF resource in a list and a detail pane. The dictionary sets
`tx:Scope.DefaultBindMode="OneTime"` once for these immutable records.
No new component type or runtime library is needed.

The build checks typed members at the template and reports
[TX0234](Diagnostics.md#tx0234) at incompatible named uses when it can
prove both types. WPF still chooses implicit and dynamic templates.
The [Checkout test](../samples/EquipmentCheckout/Verification/CheckoutRowSmoke.cs)
compares the result with the dashboard and exercises selection, recycling,
model replacement and collection after close. The
[shared dictionary fixture](../tests/NativeSharedTemplateSmoke)
checks incremental edits against clean output. See [build times for 40 consumers](BindingComparison.md#editing-a-shared-template-in-15).

### Other changes in 1.5

| Area | What to try |
| --- | --- |
| [Build diagnostics and fixes](Migration.md#preview-and-verify-binding-repairs) | Run `dotnet typed-xaml fix App.csproj --json` to inspect build findings and proposed binding edits. Add `--apply` to rebuild and verify the changes. |
| [Incremental builds](BindingComparison.md#reusing-unchanged-generated-files) | After a C# change, check each binding again and reuse generated files with identical bytes. |
| [Everyday controls](SimpleXaml.md#search-a-combobox-copy-text-and-restore-a-window) | Filter a ComboBox independently, select text on a receipt and reopen a window on an available display. |

## [1.3 — Release highlights](../CHANGELOG.md)

| Area | What changed |
| --- | --- |
| [Build speed](BindingComparison.md#build-times) | Clean builds of 500 views took 25% less time than 1.2 at the median. The [follow-up measurement](BindingComparison.md#incremental-builds-after-tuning-file-processing) showed faster checks on unchanged builds and mixed edit times. |
| [Property rename previews](Migration.md#preview-xaml-references-before-renaming-a-viewmodel-property) | The CLI and Visual Studio 2026 separate verified XAML edits from uncertain bindings. The CLI also emits versioned JSON. |
| [Tree selection and log following](SimpleXaml.md#select-a-tree-item-and-follow-a-log) | `tx:TreeView.SelectedItem` synchronizes a loaded tree with the model. `tx:ScrollViewer.AutoScroll` follows appended entries until the reader scrolls up. |

In Equipment Checkout, previewing `CheckoutDraft.Borrower` → `BorrowerName`
proposes one change in the [typed editor](../samples/EquipmentCheckout/Views/CompiledEditor.xaml).
The [stock editor](../samples/EquipmentCheckout/Views/StockEditor.xaml) needs
manual review because the binding source is unknown. The
[dashboard](../samples/EquipmentCheckout/Views/Dashboard.xaml) declares the
row type, so its unrelated property stays untouched. The
[tree and history probe](../samples/EquipmentCheckout/Verification/CheckoutTreeNavigationSmoke.cs)
compares selection after removal with stock WPF and checks pause and resume.

## Earlier milestones and changes of direction

The [changelog](../CHANGELOG.md) records releases. This table maps the original
phases to the features and checks that replaced them.

| Original goal | Outcome through 1.8 |
| --- | --- |
| Harden the original compiler (phase 0) | [Build isolation and recovery](NativePublication.md), [timeouts](NativeDevelopment.md#timeouts), [signing](NativeDevelopment.md#verify-signing-with-desktop-msbuild) and source and symbol checks are part of the Native build and release process. |
| Make adoption easier (phase 1) | The package uses `TypedXaml*` settings, `urn:typed-xaml` and `TX` diagnostics. The public package targets C# on stock WPF. The [old SourceGen and Visual Basic paths](SourceGen.md) were retired. Generated helpers ship inside the app. |
| Improve the editor and migration (phase 2) | The [CLI and Visual Studio extension](Migration.md#install-the-cli-and-visual-studio-extension) cover diagnostics, suggested fixes, conversion and [ejection](Migration.md#eject-a-native-project). The CLI can also [flag keys without a scanned XAML reference](Migration.md#inventory-resource-references). Code or runtime lookups can still use them. |
| Reduce binding and layout boilerplate (phase 3) | The [XAML reference](SimpleXaml.md) covers inferred row types, typed resources, patterns, `Call`, `BindBack`, validation, control templates, `Trigger`, `Match` and deferred loading. The build checks supported paths and [uses WPF binding infrastructure](NativePublication.md#read-a-generated-binding) at runtime. |
| Qualify a real app (phase 4) | [Equipment Checkout](../samples/EquipmentCheckout/README.md) runs with SQLite by default. [Lifetime checks](NativePublication.md#binding-lifetime-and-threads), [multi-project tests](NativeDevelopment.md#run-the-real-app-release-gate) and [benchmarks](BindingComparison.md#build-times) cover different failure modes. |
| 1.1 and 1.2 | [Compact styles](SimpleXaml.md#write-a-compact-style-or-control-template), optional short properties and binding extensions, [Enter to submit](SimpleXaml.md#submit-a-search-on-enter), clear buttons, trimmed-text tooltips, [multi-selection](SimpleXaml.md#share-a-selection-between-a-list-and-a-grid) and [row actions](SimpleXaml.md#reveal-and-open-rows) shipped. |

## What still has limits in 1.8

- **Build speed.** The [500-view comparison](BindingComparison.md#upgrading-from-150-to-18)
  measured 7.41 seconds for a one-view edit and 0.85 seconds with no changes
  at the median. The earlier targets were under 5.5 and 1.2 seconds respectively.
  Automatic worker reuse is limited to eligible local builds without peer
  generator candidates. Keep generators enabled when the app needs their output.
- **Design data and Hot Reload.** A typed scope gives the editor a model type.
  Use `d:DataContext` for sample values. Edits to compiled bindings and
  expressions can still require a rebuild. See the [editor matrix](NativeDevelopment.md#editor-and-hot-reload-coverage).
- **Designer.** The [style and template preview](SimpleXaml.md#write-a-compact-style-or-control-template)
  expands compact Grid layout. A Grid by itself does not offer this action.
  The raw Designer can still require explicit namespace declarations.
- **IDE coverage.** Visual Studio 2026 is the primary editor. The Quick Info
  provider returned the expected type, but hover delivery varied across runs.
  Visible popups, keyboard shortcuts and [interactive Rider preview](NativeDevelopment.md#check-the-xaml-editor-in-rider)
  still need hands-on confirmation.

## 1.x — Longer-term improvements

Profile both C# compilation passes in projects with active generators.
Preserve the [method-body invalidation check](NativeDevelopment.md#when-a-c-edit-rebuilds-typed-xaml).

Keep the [1.x compatibility contract](WpfCompatibility.md#what-stays-compatible-in-1x).
Prefer native WPF controls and build-time expansion. Keep one app package,
no extra runtime DLLs and no unused helpers. Compare each change with stock
WPF in Checkout or a focused sample. Check keyboard use, accessibility,
templates, control lifetime and [build costs](NativeDevelopment.md#benchmark-wpf-builds)
for projects with and without the feature.

## 2.0 — What would justify a major release?

The 1.8 preset makes compact syntax optional. Changing the defaults for
existing projects would need a major release, evidence that it helps real
apps, and a migration preview that detects name collisions.

**Design sketch only.** The 1.8 compiler still requires a class declaration
and an explicit Typed XAML prefix for synchronized multi-selection.

~~~xml
<Window DataType="CheckoutViewModel" Title="Equipment checkout"
        RememberPlacement="True">
    <Grid Rows="Auto,*,Auto" RowSpacing="12" Margin="20">
        <TextBox Text="{Bind Search}" Placeholder="Search equipment"
                 ClearButton="True" Submit="{Call SearchAsync()}" />
        <DataGrid Row="1" ItemsSource="{Bind Equipment}"
                  SelectedItems="{Bind Selection}"
                  RowDoubleClick="{Call Edit(Item)}" EmptyText="No equipment found">
            <Column Header="Equipment" Bind="Name" />
            <Column Header="Borrower" Bind="Borrower.Name" />
        </DataGrid>
        <StackPanel Row="2" Orientation="Horizontal" Spacing="8">
            <Button Content="Save" Command="{Call SaveAsync()}" />
            <Button Content="Cancel" Command="{Call Cancel()}" />
        </StackPanel>
    </Grid>
</Window>
~~~

Before changing defaults, show how `SelectedItems` coexists with WPF's own
property, how custom markup extensions keep their meaning, and how to opt
out. Keep explicit `tx:` syntax available. Verify the same view in the
Designer, the compiler and the running app. Improvements that preserve the
contract can ship in 1.x.

## Research — Prototypes and open questions

- **Rendering large lists.** Measure scrolling with costly thumbnails before
  considering phased rendering (`tx:Phase`). Check recycled rows for stale
  content and compare with [deferred loading](SimpleXaml.md#load-a-view-section-when-it-is-needed).
- **Optional theme.** Explore `tx:Theme` and `tx:Button.Variant` for system,
  light and dark modes, accent colors, spacing, typography, rounded corners
  and validation states. Respect high contrast, keyboard focus and application
  overrides. Installing the package alone must leave appearance unchanged.
- **Binding performance.** Measure the cost of WPF property lookup and notifications
  before considering a fully reflection-free binding path. Keep the existing
  [lifetime and threading guarantees](NativePublication.md#binding-lifetime-and-threads).
- **Developer tools.** Evaluate Hot Reload for changes to compiled expressions,
  a Rider plugin and Visual Studio Marketplace distribution. The current
  [VSIX comes from GitHub Releases](Migration.md#install-the-cli-and-visual-studio-extension).
- **Component authoring.** Explore generating dependency properties and view
  registrations, checking template parts and simplifying transitions. Keep
  optional controls, dialogs and project templates separate from the build package.
- **Longer-term experiments.** Single-file components, declarative control flow,
  signals and design tokens are ideas without a release target.
