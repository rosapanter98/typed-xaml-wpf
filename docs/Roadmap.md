# Typed XAML for WPF roadmap

[Version 1.0.0](https://github.com/rosapanter98/typed-xaml-wpf/releases/tag/v1.0.0)
ships the C# Native compiler and the documented
[1.x compatibility contract](WpfCompatibility.md#what-stays-compatible-in-1x).
It supports both the Visual Studio forms and [shorthand](SimpleXaml.md#wpf-before-and-after).
The control and styling ideas below can ship independently after 1.0.

## 1.0 release checks

The API review is complete. The [changelog](../CHANGELOG.md) lists changes
since 0.9.0. The [release run](https://github.com/rosapanter98/typed-xaml-wpf/actions/runs/49111556913)
verified the tagged source, including the pinned shared compiler.

- [x] Review the source changes, including new files and removed backends.
  Check the compiler pin and run the [source preflight](../eng/Get-TypedXamlReleaseSources.ps1)
  on a clean commit.
- [x] Align the package, tool, VSIX, installation examples and release notes
  on 1.0.0. Explain the C# Native requirement and the
  [options for existing SourceGen and Visual Basic projects](SourceGen.md).
- [x] Test a fresh install and an upgrade from 0.9.0 without cleaning.
  Exercise the documented SDKs, Equipment Checkout, incremental builds,
  migration and ejection. Confirm ordinary WPF still works and no Typed XAML
  runtime DLL reaches the app.
- [x] Verify the exact package and VSIX in Visual Studio 2026. Check that
  completion, navigation, diagnostics and Quick Actions work together.
- [x] Follow the [release procedure](NativeDevelopment.md#release-a-version).
  Verify source and symbol provenance, reproducible archives and Windows
  ARM64 with the [release workflow](../.github/workflows/publish-nuget.yml).
  Publish only from the matching tag on `main`.

Keep [compiler process reuse](NativeDevelopment.md#optional-compiler-process-reuse)
experimental and off by default. Continue measuring startup and incremental
builds independently of new feature work.

## After 1.0 — proposals

**All examples below are design sketches.** Names, behavior and order may
change. Use the [XAML reference](SimpleXaml.md) for supported syntax.

### First priority — shorter styles and templates

Start with the button and list row in the
[Checkout theme](../samples/EquipmentCheckout/Views/Theme.xaml). Common
states should take one line each. A template should still let a state
change several properties on a named child.

~~~xml
<tx:Style TargetType="Button" Background="SteelBlue" Foreground="White" Padding="12,6">
    <tx:When IsMouseOver="True" Background="RoyalBlue" />
    <tx:When IsPressed="True" Background="DarkBlue" />
    <tx:When IsEnabled="False" Opacity="0.5" />
</tx:Style>
~~~

~~~xml
<tx:Style TargetType="ListBoxItem">
    <tx:Template>
        <Border x:Name="RowChrome" Padding="{TemplateBinding Padding}">
            <ContentPresenter />
        </Border>
        <tx:When IsSelected="True">
            <tx:Set Target="RowChrome" Background="{StaticResource SelectedBrush}"
                    BorderBrush="{StaticResource AccentBrush}" />
        </tx:When>
    </tx:Template>
</tx:Style>
~~~

Expand these forms into WPF styles, setters, templates and triggers at build
time. Check property types and template names at the original XAML location.
Keep template triggers inside the template's namescope. Preserve resource
lookup, setter precedence, keyboard focus and access keys. Compare the result
with the original WPF template when several states apply at once.

Investigate Visual Studio schema support before choosing the syntax. If
arbitrary properties on `tx:Style` cannot get useful completion, try explicit
setters first. Keep [typed conditions](SimpleXaml.md#apply-setters-with-a-typed-trigger)
and [template bindings](SimpleXaml.md#bind-to-a-typed-template-owner) usable.

### Control behaviors

Start with text entry and selection. Treat each row as an independent
proposal. The last column describes what a working implementation must handle.

| Priority | Proposed spelling | Expected behavior |
| --- | --- | --- |
| First | `tx:TextBox.Submit="{tx:Call SearchAsync()}"` | Submit the current edit once on Enter. Respect multiline input, IME composition and validation. |
| First | `tx:TextBox.ClearButton="True"` | Clear an editable field without losing its binding, focus or accessible name. |
| First | `tx:ListBox.SelectedItems="{tx:Bind Selected}"` | Synchronize multiple selections both ways, including collection resets. |
| First | `tx:DataGrid.SelectedItems="{tx:Bind Selected}"` | Synchronize selected rows through sorting and recycling. Keep cell selection distinct. |
| First | `tx:TreeView.SelectedItem="{tx:Bind Selection}"` | Follow selection both ways. Define how to reveal a node under collapsed ancestors. |
| Next | `tx:ListBox.ScrollToSelection="True"` | Reveal a programmatic selection in a virtualized list. |
| Next | `tx:DataGrid.RowDoubleClick="{tx:Call Edit(item)}"` | Pass the clicked row. Ignore headers, empty space and active cell editors. |
| Next | `tx:ScrollViewer.AutoScroll="End"` | Follow appended content while at the end. Let users scroll back to read. |
| Next | `tx:TextBlock.AutoToolTip="True"` | Show the full text only when trimmed. Preserve an explicit tooltip. |
| Next | `tx:ContextMenu.InheritDataContext="True"` | Follow the current placement target on reopen, including recycled rows. |
| Explore | `tx:TextBlock.Selectable="True"` | Support keyboard selection and copying while retaining text layout and accessibility. |
| Explore | `tx:ComboBox.Searchable="True"` | Filter choices without modifying a collection view shared by other controls. |
| Explore | `tx:Button.IsBusy="{tx:Bind Saving}"` | Expose progress and prevent duplicate invocation while respecting command state. |
| Explore | `tx:Window.RememberPlacement="True"` | Define storage and window identity, then restore on a visible monitor at the current DPI. |

Use [Checkout lookup](../samples/EquipmentCheckout/Views/CheckoutLookup.xaml)
to compare Enter submission with an ordinary WPF `KeyBinding` and the current
`KeyDown` handler. Share the search method and guard with the button.
For lists, evaluate `tx:ListBox.DoubleClick` with the same item semantics as
the grid. Compare `tx:Items.EmptyText` with the existing
[`tx:Items.EmptyTemplate`](SimpleXaml.md#show-a-placeholder-and-an-empty-list).

Consider shorter aliases such as `tx:Placeholder`, `tx:ClearButton`,
`tx:Busy`, `tx:ScrollToSelection`, `tx:DoubleClick` and `tx:EmptyText` only
where the target and meaning are unambiguous. Keep the existing shorthand.

### Explore an optional theme

~~~xml
<Application.Resources>
    <tx:Theme Mode="System" Accent="#6366F1" />
</Application.Resources>
~~~

~~~xml
<Button Content="Save checkout" tx:Button.Variant="Primary" />
<Button Content="Delete" tx:Button.Variant="Danger" />
~~~

Explore system, light and dark modes, accent colors, consistent spacing,
typography, rounded corners, validation visuals and visible keyboard focus.
Respect high contrast, DPI changes and application overrides. Installing
the package alone must leave the application's appearance unchanged.

## How additions earn a place

- Keep one application package, `TypedXaml.Wpf`. Prefer native WPF controls
  and build-time expansion. Generate small helpers only where behavior needs
  them. Keep unused resources and helpers out of the app and add no runtime DLL.
- Compare each proposal with the shortest existing WPF or Typed XAML solution.
  Demonstrate a real reduction in markup or code-behind in Checkout or a
  focused WPF sample. Keep ordinary WPF as an escape hatch.
- Check keyboard use, automation, custom templates and unload/reload behavior.
  Exercise item recycling and event cleanup where relevant. Verify diagnostics
  and editor completion on the public syntax.
- [Measure](NativeDevelopment.md#benchmark-wpf-builds) clean builds, one-view
  edits and unchanged builds against the previous package and stock WPF.
  Include a project that uses none of the new features. Measure startup and
  scrolling for additions that execute at runtime.
