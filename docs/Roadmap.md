# Typed XAML for WPF roadmap

The next priorities are faster builds and safer edits across C# and XAML.
The versions below describe a proposed order. For supported syntax, see
the [syntax index](README.md). For released features, see the [changelog](../CHANGELOG.md).

## 1.3 — Next implementation targets

### Speed up the edit and build loop

Start with the [500-view benchmark](BindingComparison.md#build-times).
Measure stock WPF, 1.2 and the candidate on the same SDK and machine.
Alternate the build order and compare medians over at least five runs for
a clean build, one XAML edit, an unrelated C# edit and an unchanged build.

Profile the slowest step before changing the cache. Compare generated output
and diagnostics with a clean build. A [method-body edit](NativeDevelopment.md#when-a-c-edit-rebuilds-typed-xaml)
can change a generated property. If the property disappears, the incremental
build must still report `TX0215` at the binding. Keep [compiler process reuse](NativeDevelopment.md#optional-compiler-process-reuse)
experimental and off by default.

### Preview a property rename across C# and XAML

Extend the [CLI rename preview](Migration.md#preview-xaml-references-before-renaming-a-viewmodel-property)
to ordinary WPF bindings whose source type the compiler can prove. Show
unresolved references separately. Give Visual Studio 2026 and coding agents
the same proposed edits through a Quick Action and a versioned JSON report.

Test by renaming `CheckoutDraft.Borrower` to `BorrowerName` in
[Equipment Checkout](../samples/EquipmentCheckout/CheckoutViewModel.cs).

| Reference | Expected preview |
| --- | --- |
| [Typed editor](../samples/EquipmentCheckout/Views/CompiledEditor.xaml) | Change `Draft.Borrower` to `Draft.BorrowerName`. |
| [Stock editor](../samples/EquipmentCheckout/Views/StockEditor.xaml) | Offer the edit only if the source type is known. Otherwise flag it for review. |
| [Dashboard row](../samples/EquipmentCheckout/Views/Dashboard.xaml) | Leave the other model's `Borrower` property alone. |
| Labels, element names and strings | Keep `_Borrower`, `BorrowerField` and literal text unchanged. |

Include the file, source span, diagnostic ID where applicable, suggested
replacement and reason for any skipped edit. Require agreement across target
frameworks and reject stale edits if the document changes after preview.

### Reduce code-behind for selection and scrolling

| Proposed API | First scenario to prove |
| --- | --- |
| `tx:TreeView.SelectedItem` | Synchronize selection both ways in the [Checkout tree](../samples/EquipmentCheckout/Verification/CheckoutTreeSmoke.cs). Define how to reveal a selected child under collapsed ancestors and what happens when the item is removed. |
| `tx:ScrollViewer.AutoScroll` | Follow appended log entries while the reader is at the end. Pause when they scroll up and resume when they return to the end. |

## 1.x — Longer-term improvements

| Proposed milestone | Focus | What success looks like |
| --- | --- | --- |
| 1.4 | Diagnostics and automated fixes | Extend the JSON report to build findings. Let an agent preview and apply verified fixes, then rebuild and check the reported locations. |
| 1.5 | Reusable components | Prototype sharing a typed form or item template across two views. Compare the result with existing WPF resources, styles and templates. |
| 1.6 | Visual Studio 2026 | Preview compact styles and templates in the Designer. Check that completion, hover, navigation and diagnostics agree with the build. |
| Later 1.x | Cross-project refactoring | Rename a property in a referenced view-model project and update verified C# and XAML references together, with one preview and one undo. |

Consider these smaller helpers when a real view demonstrates the benefit.

- `tx:ComboBox.Searchable` should filter one control without changing a shared collection view.
- `tx:TextBlock.Selectable` should support keyboard selection and copying while preserving accessibility.
- `tx:Window.RememberPlacement` should restore a usable window across DPI changes and missing monitors.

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
helpers. The full example does not compile with 1.2.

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
