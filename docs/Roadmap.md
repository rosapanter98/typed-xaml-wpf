# Typed XAML for WPF roadmap

## 1.2 in development — shorter bindings, Enter and multi-selection

The 1.2 development build adds an [opt-in for three markup extensions](SimpleXaml.md#omit-the-prefix-on-bind-call-and-visible).
The published 1.1 package still needs the prefix.

| Area | Scope |
| --- | --- |
| Compiler | `{Bind}`, `{Call}` and `{Visible}` reuse the explicit syntax, including arguments, guards, scope and diagnostics. |
| Compatibility | Leave ordinary WPF `{Binding}`, custom extensions, quoted values and `{}` literals alone. Keep the 1.1 property switch independent. |
| Build | Discover a page from a bare extension alone. Change the switch and fix typos without cleaning. |
| Tooling | Complete members and calls, navigate to a property, show hover text and preview a rename using the original XAML positions. |
| Checkout | Compare the [short form](../samples/EquipmentCheckout/Verification/ImplicitButtonCallProbe.xaml), [explicit form](../samples/EquipmentCheckout/Verification/CompiledButtonCallProbe.xaml) and [stock WPF](../samples/EquipmentCheckout/Verification/StockButtonCallProbe.xaml) using the same draft changes and button actions. |

The [Checkout search](../samples/EquipmentCheckout/Verification/CompiledLoanSearchProbe.xaml)
also exercises two control helpers in the 1.2 build.

- [Submit on Enter](SimpleXaml.md#submit-a-search-on-enter) commits the pending edit
  before checking validation and the command guard.
- [Share selected rows](SimpleXaml.md#share-a-selection-between-a-list-and-a-grid)
  between a ListBox and a full-row DataGrid. Compare resets, sorting, recycling
  and draft changes with [stock WPF](../samples/EquipmentCheckout/Verification/StockLoanSearchProbe.xaml).

## Typed XAML 1.1

The [syntax index](README.md) covers current features. See the
[changelog](../CHANGELOG.md) for earlier releases.

- [Enable seven prefix-free control properties](NativeDevelopment.md#control-properties-without-the-tx-prefix)
  or try them in the [Checkout editor](../samples/EquipmentCheckout/Verification/ImplicitPropertiesProbe.xaml).
- [Write compact styles and templates](SimpleXaml.md#write-a-compact-style-or-control-template).
  Compare [prefix-free](../samples/EquipmentCheckout/Verification/ImplicitCompactTheme.xaml),
  [prefixed](../samples/EquipmentCheckout/Verification/CompiledCompactTheme.xaml)
  and [stock WPF](../samples/EquipmentCheckout/Verification/StockCompactTheme.xaml)
  versions of the same Checkout theme.
- Visual Studio 2026 completion covers setter names, conditions and named
  template targets. Designer preview for compact syntax remains open.
  Use standard WPF styles and templates when a live preview is essential.

## Control backlog

Evaluate each row independently as real examples justify it.

| Area | Proposed API | What still needs solving |
| --- | --- | --- |
| Text entry | `tx:TextBox.ClearButton` | Clear an editable field without losing its binding, focus or accessible name. |
| Selection | `tx:TreeView.SelectedItem` | Follow selection both ways and define how to reveal nodes under collapsed ancestors. |
| Navigation | `tx:ListBox.ScrollToSelection` | Reveal a programmatic selection in a virtualized list. |
| Row actions | `tx:DataGrid.RowDoubleClick`, `tx:ListBox.DoubleClick` | Pass the clicked item to a method. Ignore headers, empty space and active editors. |
| Scrolling | `tx:ScrollViewer.AutoScroll` | Follow appended content only while the reader is at the end. |
| Text display | `tx:TextBlock.AutoToolTip` | Show a tooltip only for trimmed text. Preserve explicit tooltips. |

## Ideas to evaluate separately

- **Control helpers.** Evaluate `tx:TextBlock.Selectable`, `tx:ComboBox.Searchable`
  and `tx:Window.RememberPlacement`. For filtering, avoid modifying a shared
  collection view. For placement, handle DPI changes and missing monitors.
- **List rendering.** Measure fast scrolling with costly thumbnails before
  considering phased template rendering (`tx:Phase`). Check recycled rows
  for stale content and compare with [deferred loading](SimpleXaml.md#load-a-view-section-when-it-is-needed).
- **Optional theme.** Explore `tx:Theme` and `tx:Button.Variant` for system,
  light and dark modes, accent colors, spacing, typography, rounded corners
  and validation states.
  Respect high contrast, keyboard focus and application overrides. Installing
  the package alone must leave the application's appearance unchanged.

## Check the existing solution first

| Available today | Open question |
| --- | --- |
| [Placeholders and empty templates](SimpleXaml.md#show-a-placeholder-and-an-empty-list) | Would `tx:Items.EmptyText` simplify enough plain labels to justify another spelling? |
| [Guarded async commands](SimpleXaml.md#call-a-view-model-method-from-a-command) and [task status](SimpleXaml.md#show-an-async-result-and-command-state) | Would `tx:Button.IsBusy` add a useful visual indicator? Async command calls already prevent repeat execution on that control. |
| [Context menu binding](SimpleXaml.md#bind-to-the-current-control-or-its-template-owner) with `{tx:Self PlacementTarget.DataContext}` | Check reopening on recycled rows before adding `tx:ContextMenu.InheritDataContext`. |

## Verification for new work

- Preserve the [1.x compatibility contract](WpfCompatibility.md#what-stays-compatible-in-1x).
  Prefer native controls and build-time expansion. Keep one app package,
  no additional runtime DLLs and no unused helpers.
- Compare the shortest existing solution with the proposal in Checkout or
  a focused WPF sample. Check editor diagnostics, keyboard use, accessibility,
  templates and control lifetime where relevant.
- [Measure build costs](NativeDevelopment.md#benchmark-wpf-builds) against
  stock WPF and the previous package, including a project that uses none of
  the new features. Check clean, single-view and unchanged builds. Measure
  startup or scrolling for runtime changes. Keep [compiler process reuse](NativeDevelopment.md#optional-compiler-process-reuse)
  experimental and off by default.

[Release procedure](NativeDevelopment.md#release-a-version) ·
[1.1 release](https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v1.1.0) ·
[1.1 verification run](https://github.com/rosapanter98/typed-xaml-wpf/actions/runs/49136080698)
