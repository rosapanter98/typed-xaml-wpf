# Typed XAML for WPF roadmap

[1.0.0 is released](https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v1.0.0).
Use the [syntax index](README.md) for what works today and the
[changelog](../CHANGELOG.md) for shipped changes.

## 1.1 candidates

These are proposals. The spellings and release scope are still open.

### Shorter styles and templates

Start with the button and list row in the
[Checkout theme](../samples/EquipmentCheckout/Views/Theme.xaml).
Build on [typed triggers](SimpleXaml.md#apply-setters-with-a-typed-trigger),
[template selection](SimpleXaml.md#show-a-different-template-for-each-state)
and [template bindings](SimpleXaml.md#bind-to-a-typed-template-owner). Express
a simple state in one line and let a state update several properties on a
named template child.

~~~xml
<tx:Style TargetType="Button" Background="SteelBlue" Foreground="White" Padding="12,6">
    <tx:When IsMouseOver="True" Background="RoyalBlue" />
    <tx:When IsPressed="True" Background="DarkBlue" />
    <tx:When IsEnabled="False" Opacity="0.5" />
</tx:Style>
~~~

- Prototype `tx:Style` and `tx:When` with Visual Studio 2026 completion.
  Try explicit setters if arbitrary property names cannot be checked in the editor.
- For `tx:Template`, try a `tx:Set` targeting `RowChrome` that changes both
  background and border on selection. Validate names in the template's own
  namescope and report errors at the authored XAML.
- Expand to WPF styles, setters and triggers. Compare hover, focus, pressed,
  disabled and selected states in combination. Preserve resource lookup,
  setter precedence, keyboard focus and access keys.

### Control properties without the tx prefix

[Shared namespaces](SimpleXaml.md#share-namespace-declarations) already let a
view omit `xmlns:tx`. The next step is to let a stock WPF `StackPanel` use
`Spacing` in place of [the existing `tx:Spacing` shorthand](SimpleXaml.md#add-spacing-between-stackpanel-children).

~~~xml
<StackPanel Spacing="8">
    <Label Content="_Search" For="SearchBox" />
    <TextBox x:Name="SearchBox" Placeholder="Search equipment"
             SelectAllOnFocus="True" Text="{tx:Bind Query, Debounce=250}" />
</StackPanel>
~~~

- Try a project opt-in named `TypedXamlImplicitProperties`. Discover pages
  where `Spacing` is the only signal. Leave other projects unchanged.
- Resolve the control type first. Give WPF and third-party properties precedence,
  reuse the current rewrite and flag duplicate spellings at the attribute.
  Keep `tx:DataGrid.Columns` explicit because WPF already owns `Columns`.
- Compare the [checkout window](CheckoutView.md) with and without prefixes.
  Check completion, diagnostics and designer preview in Visual Studio 2026.
  If the prototype works, extend it to `RowSpacing`, `ColumnSpacing`, `Cell`
  on direct Grid children, and the label and text box properties above.

## Control backlog

Each row is independent. Start with text entry and selection. The remaining
rows can follow as real examples justify them.

| Area | Proposed API | What still needs solving |
| --- | --- | --- |
| Text entry | `tx:TextBox.Submit` | Submit the current edit once on Enter. Compare with the [existing key handler](../samples/EquipmentCheckout/Views/CheckoutLookup.xaml) and a key binding. Respect multiline input, IME composition and validation. |
| Text entry | `tx:TextBox.ClearButton` | Clear an editable field without losing its binding, focus or accessible name. |
| Selection | `tx:ListBox.SelectedItems`, `tx:DataGrid.SelectedItems` | Synchronize multiple selections both ways through resets, sorting and recycling. Keep grid row and cell selection distinct. |
| Selection | `tx:TreeView.SelectedItem` | Follow selection both ways and define how to reveal nodes under collapsed ancestors. |
| Navigation | `tx:ListBox.ScrollToSelection` | Reveal a programmatic selection in a virtualized list. |
| Row actions | `tx:DataGrid.RowDoubleClick`, `tx:ListBox.DoubleClick` | Pass the clicked item to a method. Ignore headers, empty space and active editors. |
| Scrolling | `tx:ScrollViewer.AutoScroll` | Follow appended content only while the reader is at the end. |
| Text display | `tx:TextBlock.AutoToolTip` | Show a tooltip only for trimmed text. Preserve explicit tooltips. |

## Ideas to evaluate separately

- **Markup extensions.** Investigate `{Bind Query}`, `{Call Clear()}` and
  `{Visible IsBusy}` separately from bare attributes. Preserve WPF `{Binding}`,
  custom extensions and every existing `tx:` form.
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
[1.0 verification run](https://github.com/rosapanter98/typed-xaml-wpf/actions/runs/49111556913)
