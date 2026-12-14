# Typed XAML for WPF roadmap

The next priority is Visual Studio 2026 support for compact XAML.
The versions below describe a proposed order. For supported syntax, see
the [syntax index](README.md). For released features, see the [changelog](../CHANGELOG.md).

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

For further speed work, profile the two C# compilation passes separately. Preserve
the [method-body invalidation check](NativeDevelopment.md#when-a-c-edit-rebuilds-typed-xaml)
and keep [compiler process reuse](NativeDevelopment.md#optional-compiler-process-reuse)
experimental and off by default.

## 1.x — Longer-term improvements

| Proposed milestone | Focus | What success looks like |
| --- | --- | --- |
| 1.6 | Visual Studio 2026 | Preview compact styles and templates in the Designer. Check that completion, hover, navigation and diagnostics agree with the build. |
| Later 1.x | Cross-project refactoring | Rename a property in a referenced view-model project and update verified C# and XAML references together, with one preview and one undo. |

Keep the [1.x compatibility contract](WpfCompatibility.md#what-stays-compatible-in-1x).
Prefer native WPF controls and build-time expansion. Keep one app package,
no extra runtime DLLs and no unused helpers. Compare each change with stock
WPF in Checkout or a focused sample. Check keyboard use, accessibility,
templates, control lifetime and [build costs](NativeDevelopment.md#benchmark-wpf-builds)
for projects with and without the feature.

## 2.0 — What would justify a major release?

Explore a project preset that enables compact syntax and resolves common
namespaces automatically. Try it as an opt-in during 1.x. A change to
existing projects' defaults would need a major release, evidence that it
helps real apps, and a migration preview that detects name collisions.

**Design sketch only.** This window combines proposed defaults and control
helpers. The full example does not compile with 1.3.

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

### Check the existing solution first

| Available today | Open question |
| --- | --- |
| [Placeholders and empty templates](SimpleXaml.md#show-a-placeholder-and-an-empty-list) | Would `tx:Items.EmptyText` simplify enough plain labels to justify another spelling? |
| [Guarded async commands](SimpleXaml.md#call-a-view-model-method-from-a-command) and [task status](SimpleXaml.md#show-an-async-result-and-command-state) | Would `tx:Button.IsBusy` add a useful visual indicator? Async command calls already prevent repeat execution on that control. |
| [Context menu binding](SimpleXaml.md#bind-to-the-current-control-or-its-template-owner) with `{tx:Self PlacementTarget.DataContext}` | Check reopening on recycled rows before adding `tx:ContextMenu.InheritDataContext`. |

[Release procedure](NativeDevelopment.md#release-a-version)
