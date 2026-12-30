# Typed XAML for WPF

**Compile-time checked bindings, inline C# expressions, and cleaner XAML for WPF — with zero runtime DLLs.**

Keep your WPF controls, styles, and ordinary `{Binding}` expressions. **TypedXaml.Wpf** compiles typed bindings, inline expressions, and compact layout shorthand straight into native WPF BAML and C# at build time — catching typos as build errors (`TX0215`) instead of silent blank text at runtime.

~~~xml
<Grid Rows="Auto,*" Columns="*,Auto" RowSpacing="10" ColumnSpacing="8">
    <TextBox Text="{Bind Query, Debounce=250}" Placeholder="Search..." />
    <Button Column="1" Content="Clear" Command="{Call Clear(), When='HasFilter'}" Shortcut="Escape" />
    <TextBlock Row="1" Grid.ColumnSpan="2"
               Text='{= Count > 0 ? $"{Count} active loans" : "No matches"}' />
</Grid>
~~~

## Companion Packages & Tooling

| Package / Tool | Purpose |
| --- | --- |
| **[TypedXaml.Wpf.Controls](https://www.nuget.org/packages/TypedXaml.Wpf.Controls)** | Optional 35+ modern WPF controls, Light/Dark/High-Contrast themes (`ApplyToStockControls="True"`), and Windows 11 `Mica`/`Acrylic` + dark title bar. |
| **[TypedXaml.Wpf.Tool](https://www.nuget.org/packages/TypedXaml.Wpf.Tool)** | CLI (`dotnet typed-xaml doctor`, `analyze --broken-only --fail-on-broken`, `migrate`, `fix`, `expand`, `eject`). |
| **[Visual Studio Extension](https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf)** | Go to Definition, Rename across C# & XAML, member completion, live diagnostics, and Quick Actions for VS 2022 (`17.8+`) & VS 2026. |

## Start with one typed view

Create a C# WPF project on Windows using .NET SDK 10 or 11.

~~~powershell
dotnet new wpf -n NameDemo
Set-Location NameDemo
~~~

Run the .NET CLI install command shown on this NuGet package page. Keep the
exact version shown there. On SDK 8 or 9, use
`dotnet add package TypedXaml.Wpf --version <version>` with that same version.

Native is enabled by default. Replace `MainWindow.xaml` with the following.

~~~xml
<Window x:Class="NameDemo.MainWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:local="clr-namespace:NameDemo"
        xmlns:tx="urn:typed-xaml"
        tx:Scope.DataType="local:NameEditor"
        Title="Name demo" Width="320" Height="160">
    <StackPanel Margin="16" tx:StackPanel.Spacing="8">
        <TextBox Text="{tx:Bind Name, UpdateSourceTrigger=PropertyChanged}" />
        <TextBlock Text="{tx:Expression Code='Name.Length is > 0 ? &quot;Ready&quot; : &quot;Enter a name&quot;'}" />
    </StackPanel>
</Window>
~~~

Replace `MainWindow.xaml.cs` with:

~~~csharp
using System.ComponentModel;
using System.Windows;

namespace NameDemo;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new NameEditor();
    }
}

public sealed class NameEditor : INotifyPropertyChanged
{
    private string name = "";

    public string Name
    {
        get => name;
        set
        {
            if (name == value) return;
            name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
~~~

Run `dotnet run`. Typing updates the view model and the label. Misspelling
`Name` as `Naem` in the typed binding produces build error `TX0215`.

Native also accepts `{= ...}` at build time. The stock Visual Studio XAML editor
accepts the quoted `tx:Expression` spelling used above.

## What's new in 3.10.0

The compiler warns about [missing Toolkit notifications](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Diagnostics.md#tx0247)
and checks the value types of typed bindings against custom dependency
property registrations. A supplier bound to a customer selection can now
fail at the XAML line instead of opening with a blank picker.
Try [active branch tracking](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Upgrade3.md#skip-updates-from-inactive-branches)
when a nested condition often ignores a changing value. During a rebuild
the compiler can reuse verified references and WPF can compile only the
metadata it needs from a temporary assembly.
Use [generic child controls](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/WpfCompatibility.md#generic-controls)
with `tx:TypeArguments="local:Supplier"` or infer the type from a collection
with `tx:TypeArguments="Auto"`.
The [CLI](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/BindingProfiler.md)
explains control captures and compares WPF interactions. Inspect a named
control in Watch with **Ctrl+.** in Visual Studio 2026 and the Debug profiler.
Optional Controls support [paged data and live readings](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/LargeData.md).
Use `Bind="Name"` on a compact paged column and `LoadByKeyAsync` to locate a row.

With direct bindings, eligible [display templates](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Upgrade3.md#compiled-display-templates)
use generated C# and share frozen brushes. Direct columns reuse repeated
numbers and dates. For single-line read-only grids you can opt into
[direct drawing](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/GridEditing.md#direct-display-cells).
Projects with the shared dispatcher queue can group repeated writes with
[`BindingBatch.Begin(Dispatcher)`](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Upgrade3.md#batch-synchronous-ui-changes).

## What's new in 3.9.0

- [Compare two Debug captures](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/BindingProfiler.md)
  to see which bindings changed, how often compiled triggers switched state
  and how long updates waited for the dispatcher.
- [Find a record without filtering the grid](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/GridEditing.md#find-a-row-without-hiding-the-others), bind number or date limits and delay text header refreshes while typing.
- Use [typed form handlers and guarded commands](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Forms.md) or [fill a selection down](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/GridPaste.md) with the optional Controls package.
- [Watch saved expressions](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/ExpressionHotReload.md)
  with the CLI on .NET 10. Add `-p:TypedXamlBuildProfile=true` to a build
  to see how many pages the compiler reused and why it ran.
- See [measurements for switching records, renaming lookup labels and editing large forms](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/BindingComparison.md#grids-and-forms-in-39).

## What's new in 3.8.0

- [Filter grid headers](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/GridEditing.md#filter-from-the-column-headers) and update summaries when individual rows change.
- [Save a draft before switching rows](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Forms.md#save-before-switching) and [paste a block of cells](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/GridPaste.md) with the optional Controls package.
- Use [Boolean expressions and enum coverage](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/ControlFlow.md) with conditional content.
- [Compare migration reports in CI](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Migration.md) and [measure binding updates](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/BindingProfiler.md) in a Debug build.

## What's new in 3.7.0

- [Filter and total a grid](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/GridEditing.md). Search `Customer.Name` or the label of a bound lookup. Total a calculated column with `<Column Bind="{= Quantity * DailyRate}" Format="N2" Summary="Sum" />`.
- [Protect an unsaved draft](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Forms.md#protect-a-draft-when-switching-rows) with the optional Controls package. Link changed fields to their editors and keep palette shortcuts scoped to the active workspace.
- [Format a translated message](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/SimpleXaml.md#format-localized-labels) with `{Loc LoansDue, Count, NextLoan.Due}`. Values follow the current language and the bound properties.
- [Type this view…](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Migration.md#type-this-view-in-visual-studio-37) in Visual Studio previews which bindings can change together. Confirm the view model and undo the entire edit in one step.

## What's new in 3.6.0

- **[Direct cells and triggers](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Upgrade3.md#direct-datagrid-cells-and-datatriggers-in-36)** support nested paths, read-only expressions such as `<Column Bind="{= Price * Quantity}" Format="N2" />`, inline style triggers and named targets in `DataTemplate.Triggers`. Enable `TypedXamlDirectBindings` to try the generated accessors. WPF handles setter precedence.
- **[Type matching](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/ControlFlow.md#match-on-a-runtime-type)** uses `<tx:Match Value="{Bind Page}">` with typed `tx:When` branches and an optional `tx:Default`.
- **[Theme checks](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/SimpleXaml.md#verify-theme-dictionary-parity-with-txthemegroup)** compare explicit keys, implicit styles and typed data templates in dictionaries sharing a `tx:ThemeGroup` (`TX0242`).
- **[Localization](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/SimpleXaml.md#localize-strings-with-txlocsource-and-txloc)** validates `{Loc SaveButton}` against `tx:LocSource` (`TX0243`). Enable `TypedXamlCheckTranslations` to warn when an existing satellite is missing a neutral string key (`TX0244`).
- **Parameterized calls** accept literals, enum members, named arguments and nested properties in commands, events and shortcuts. For example, use `{Call Export('csv', true)}`.
- **[Performance analysis](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Migration.md#analyze-performance-and-allocations)** flags potential costs in XAML before a build. Run `dotnet typed-xaml analyze MyApp.sln --perf --json`. Add `--fix` to preview suggested edits.

## What's new in 3.5.0

Use compact columns to edit enums, dates, times and nested properties in a stock WPF `DataGrid`. The compiler checks lookup paths against the items in the bound list.

~~~xml
<DataGrid ItemsSource="{Bind Orders}" CanUserAddRows="False" ShowValidation="True">
    <Column Bind="Status" Editable="True" Filter="{Bind StatusFilter}" />
    <Column Bind="Amount" Editable="True" Format="N2" Summary="Sum" />
    <Column Bind="SupplierId" Lookup="{Bind Suppliers}"
            DisplayMemberPath="Name" SelectedValuePath="Id" />
</DataGrid>
~~~

With US English formatting, an amount of `12.3456` displays and copies as `12.35`. The editor opens with `12.3456`. The header sums the unrounded amounts for all matching orders. See the [grid guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/GridEditing.md) for column search, sorting and saved layouts.

- [Track unsaved changes](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Forms.md#track-unsaved-input) on stock WPF inputs with `tx:Form.IsDirty="{Bind IsDirty}"`. Bind to a writable, non-nullable `bool` property and set it to `false` after saving.
- Visual Studio suggests compatible column summaries, lookup paths and the `Format` attribute on editable numeric columns. It also suggests matching properties for `tx:Form.IsDirty`.
- [Direct interpolation](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Upgrade3.md#direct-formatting-in-35) follows the target's `Language`. The experimental `TypedXamlSharedDispatcherQueue` option can combine worker updates across views and skip intermediate reads. It is off by default.

## Binding and component options

- WPF still handles bindings by default. Enable `TypedXamlDirectBindings` for eligible display bindings. Experimental direct edits also require `TypedXamlDirectTwoWayBindings`.
- Generate observable state, computed property notifications and commands with `[State]` and `[Command]`. Use `[Component]` for a view that owns its state.

## Upgrading & Compatibility

- **Upgrading from 2.x or a 3.0 prerelease** — review [new Controls defaults, binding settings and rollback](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Upgrade3.md) before updating.

- **Upgrading from 1.x:** Version 2.0 enables compact XAML by default (existing `tx:` markup still works). Set `<TypedXamlCompact>false</TypedXamlCompact>` to keep 1.x defaults, or see the [upgrade guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Upgrade2.md).
- **Native compiler only:** If your project requires SourceGen, stay on [0.9.0](https://www.nuget.org/packages/TypedXaml.Wpf/0.9.0). Visual Basic projects should stay on [0.7.0](https://www.nuget.org/packages/TypedXaml.Wpf/0.7.0).

[Before-and-after gallery](https://rosapanter98.github.io/typed-xaml-wpf/) · [Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf) · [XAML syntax guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/SimpleXaml.md) ·
[Controls library](https://www.nuget.org/packages/TypedXaml.Wpf.Controls) · [CLI tool](https://www.nuget.org/packages/TypedXaml.Wpf.Tool) ·
[Equipment Checkout demo](https://github.com/rosapanter98/typed-xaml-wpf/tree/main/samples/EquipmentCheckout) ·
[Migration and ejection](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Migration.md) ·
[Changelog](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/CHANGELOG.md)
