<div align="center">

<img src="docs/site/favicon.png" width="72" height="72" alt="TypedXaml.Wpf">

# Typed XAML for WPF

**Compile-time checked bindings, inline expressions, and cleaner XAML for WPF — with zero runtime DLLs.**

[![NuGet](https://img.shields.io/nuget/v/TypedXaml.Wpf?label=TypedXaml.Wpf)](https://www.nuget.org/packages/TypedXaml.Wpf)
[![Controls](https://img.shields.io/nuget/v/TypedXaml.Wpf.Controls?label=Controls)](https://www.nuget.org/packages/TypedXaml.Wpf.Controls)
[![Visual Studio Marketplace](https://img.shields.io/visual-studio-marketplace/v/rosapanter98.TypedXamlWpf?label=VS%20Marketplace)](https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf)
[![Docs](https://img.shields.io/badge/docs-github.io-0ea5e9)](https://rosapanter98.github.io/typed-xaml-wpf/)
[![License: MIT](https://img.shields.io/badge/license-MIT-green)](LICENSE)

</div>

---

Keep your WPF controls, styles, and ordinary `{Binding}` expressions. **TypedXaml.Wpf** compiles typed bindings, inline C# expressions, and compact layout shorthand straight into native WPF BAML and C# at build time — catching typos as compiler errors (`TX0215`) instead of silent blank text at runtime.

## Before & After

**Stock WPF** — 26 lines, reflection bindings, runtime-only errors, separate converters and `InputBindings`:

```xml
<Grid>
    <Grid.RowDefinitions>
        <RowDefinition Height="Auto" />
        <RowDefinition Height="*" />
    </Grid.RowDefinitions>
    <Grid.ColumnDefinitions>
        <ColumnDefinition Width="*" />
        <ColumnDefinition Width="Auto" />
    </Grid.ColumnDefinitions>

    <TextBox Grid.Row="0" Grid.Column="0" Margin="0,0,8,10"
             Text="{Binding Query, UpdateSourceTrigger=PropertyChanged, Delay=250}" />
    <Button Grid.Row="0" Grid.Column="1" Margin="0,0,0,10"
            Content="Clear" Command="{Binding ClearCommand}" />
    <TextBlock Grid.Row="1" Grid.ColumnSpan="2"
               Text="{Binding Count, Converter={StaticResource CountToStatusConverter}}" />
</Grid>
```

**Typed XAML** — 6 lines, compile-time checked, zero converters, zero runtime DLLs:

```xml
<Grid Rows="Auto,*" Columns="*,Auto" RowSpacing="10" ColumnSpacing="8">
    <TextBox Text="{Bind Query, Debounce=250}" Placeholder="Search..." />
    <Button Column="1" Content="Clear" Command="{Call Clear(), When='HasFilter'}" Shortcut="Escape" />
    <TextBlock Row="1" Grid.ColumnSpan="2"
               Text='{= Count > 0 ? $"{Count} active loans" : "No matches"}' />
</Grid>
```

Misspell `Query` as `Querry` and the build fails immediately with `TX0215` — pointing at the exact XAML line and suggesting the fix in Visual Studio.

---

## Install in 10 Seconds

```powershell
dotnet add package TypedXaml.Wpf
```

Add `DataType="local:MyViewModel"` on a `Window` or `UserControl` — no extra `xmlns` required in compact mode (explicit `tx:` prefix still works everywhere). See the [Quickstart](docs/Quickstart.md) or [Annotated Checkout Window](docs/CheckoutView.md).

**[New in 3.10.0](CHANGELOG.md#3100)** · [Upgrade guide](docs/Upgrade3.md) · [Controls defaults and rollback](docs/Upgrade3.md#4-control-defaults)

In 3.10, [check computed values that can go stale](docs/Diagnostics.md#tx0247)
and [catch incompatible picker selections](docs/Diagnostics.md#tx0248)
when you build. Visual Studio can suggest the missing Toolkit notification
from the XAML that reads the property. Views with frequently changing data
can [skip updates from inactive branches](docs/Upgrade3.md#skip-updates-from-inactive-branches).
Use [generic controls](docs/WpfCompatibility.md#generic-controls),
[inspect a disabled button in Watch](docs/BindingProfiler.md#explain-a-control) and
[verify a WPF interaction](docs/BindingProfiler.md#verify-a-wpf-interaction).
The optional Controls package can [page a grid and display live readings](docs/LargeData.md).

Direct bindings can [build display templates in C#](docs/Upgrade3.md#compiled-display-templates)
and reuse formatted numbers and dates. You can opt into
[direct drawing for read-only cells](docs/GridEditing.md#direct-display-cells)
and [batch repeated UI updates](docs/Upgrade3.md#batch-synchronous-ui-changes).
See the [measurements with and without drawing](docs/BindingComparison.md#templates-and-read-only-grids-in-310).

In 3.9, [find a loan without losing the current selection](docs/GridEditing.md#find-a-row-without-hiding-the-others),
[filter dates or numbers by range](docs/GridEditing.md#filter-a-range-of-numbers-or-dates)
and [fill a block of cells down](docs/GridPaste.md). Use
[typed save handlers](docs/Forms.md#bind-typed-validation-and-save-handlers)
and protect a draft from any command that leaves the record.
Use the [binding profiler](docs/BindingProfiler.md#compare-the-same-interaction)
to compare trigger activity and dispatcher delays across two runs.
Run [`dotnet typed-xaml watch`](docs/ExpressionHotReload.md) to try a saved
expression change in a running .NET 10 WPF app.
[See the performance measurements](docs/BindingComparison.md#grids-and-forms-in-39).

In 3.8, [filter a grid from its headers](docs/GridEditing.md#filter-from-the-column-headers),
[paste a block of cells](docs/GridPaste.md) or [save a draft before changing rows](docs/Forms.md#save-before-switching).
For existing views, [preview conversions](docs/Migration.md#type-this-view-in-visual-studio-37),
[flag newly broken bindings in CI](docs/Migration.md#fail-ci-only-for-new-broken-bindings-38)
and [profile runtime updates](docs/BindingProfiler.md). The
[compiled expression Hot Reload experiment](docs/ExpressionHotReload.md) works with a limited set of saved edits.

Use the core package to [edit grid rows and summarize filtered results](docs/GridEditing.md) or [track unsaved changes in stock WPF inputs](docs/Forms.md#track-unsaved-input). WPF still handles bindings by default. [Direct bindings](docs/Upgrade3.md#1-opt-in-direct-bindings) and [reactive components](docs/Upgrade3.md#2-reactive-component-authoring) are opt-in.

## Ecosystem

| Package / Tool | Install | What it adds |
| --- | --- | --- |
| **TypedXaml.Wpf** | `dotnet add package TypedXaml.Wpf` | Compile-time bindings, `{= ...}` expressions, `{Call ...}`, inline state setters (`Hover.*`/`Focus.*`), `<tx:If>`/`<tx:Else>`, `<tx:Switch>`, `<tx:For>`/`<tx:Empty>`, compact Grid/StackPanel/DataGrid, `[DependencyProperty]` / `[TemplatedControl]` generators. **Zero runtime DLLs.** |
| **TypedXaml.Wpf.Controls** | `dotnet add package TypedXaml.Wpf.Controls` | Optional library of 40+ themed WPF controls (editors, forms, dialogs, navigation, `FileDropZone`, `HotkeyBox`, `PinCodeBox`, `TransitionContentControl`, `EmptyState`, `SplitContainer`, `Clip.Radius`, `ProgressRing`, `Skeleton`, `Drawer`, `TagInput`, `WindowAppearance` Mica/Acrylic + dark title bar). Adds 1 assembly. |
| **TypedXaml.Wpf.Tool** | `dotnet tool install -g TypedXaml.Wpf.Tool` | Audit existing WPF apps (`dotnet typed-xaml analyze --broken-only --fail-on-broken`), preview migrations, inspect expanded XAML/C#, or eject cleanly. |
| **Visual Studio Extension** | [Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf) | Go to Definition, Rename across C# & XAML, member completion, live diagnostics, and Quick Actions for VS 2022 (`17.8+`) & VS 2026. |

---

## Highlights

### Inline State Setters & Typed Control Flow
Style interactive states without 20-line `Style.Triggers` blocks, and switch or repeat views with compile-time checked branches:

```xml
<Button Content="Save"
        Background="#2563EB"
        Hover.Opacity="0.9"
        Pressed.Opacity="0.75"
        Transition="150ms"
        Command="{Call SaveAsync()}" />

<tx:Await Task="{Bind LoadOrderTask}">
    <tx:Loading><ui:Skeleton Width="240" Height="48" /></tx:Loading>
    <tx:Error><ui:EmptyState Title="Load failed" ActionText="Retry" ActionCommand="{Call Reload()}" /></tx:Error>
    <tx:Loaded><TextBlock Text="{Bind CustomerName}" /></tx:Loaded>
</tx:Await>

<tx:Switch Value="{Bind Status}">
    <tx:Case Is="Loading"><ui:ProgressRing IsActive="True" /></tx:Case>
    <tx:Case Is="Error"><ui:EmptyState Title="Load failed" ActionText="Retry" ActionCommand="{Call Reload()}" /></tx:Case>
    <tx:Default>
        <tx:For Each="{Bind Loans}">
            <TextBlock Text="{Bind Borrower}" />
            <tx:Empty><ui:EmptyState Title="No active loans" /></tx:Empty>
        </tx:For>
    </tx:Default>
</tx:Switch>
```

### Edit and filter a `DataGrid`

Search equipment, edit a loan and see the total quantity for the matching rows. The compiler checks column paths against the row type and lookup paths against the supplier type.

```xml
<DataGrid ItemsSource="{Bind Loans}" Search="{Bind Search}" CanUserAddRows="False"
          RememberLayout="Checkout.Loans" ShowValidation="True" Virtualize="True">
    <Column Bind="Equipment" Searchable="True" Sort="Ascending" />
    <Column Bind="Status" Editable="True" Filter="{Bind StatusFilter}" />
    <Column Bind="Due" Editable="True" Format="yyyy-MM-dd" />
    <Column Bind="Quantity" Editable="True" Format="N0" Summary="Sum" />
    <Column Bind="SupplierId" Lookup="{Bind Suppliers}"
            DisplayMemberPath="Name" SelectedValuePath="Id" />
</DataGrid>
```

An enum `Status` gets a dropdown. A nullable `StatusFilter` shows all statuses when it is null. With US English formatting, a quantity of `1200` displays and copies as `1,200`. The editor opens with `1200`. See the [DataGrid guide](docs/GridEditing.md) for nested edits, saved layouts and clipboard overrides.

### Optional Modern Controls & Windows 11 Chrome
Add [TypedXaml.Wpf.Controls](docs/Controls.md) for light/dark/system/high-contrast theming, compact density, native dark title bars, and Windows 11 `Mica` / `Acrylic` backdrops:

```xml
<Window xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"
        ui:WindowAppearance.SyncTitleBar="True"
        ui:WindowAppearance.Backdrop="Mica">
    <Window.Resources>
        <ui:Theme Mode="System" />
    </Window.Resources>

    <StackPanel Margin="20" Spacing="12">
        <ui:Field Bind="Draft.Quantity" Min="1" Max="99" Unit="pcs" />
        <ui:TagInput Tags="{Bind Tags}" Placeholder="Add tag..." />
        <ui:FilePathBox Path="{Bind ExportPath}" Mode="SaveFile" />
    </StackPanel>
</Window>
```

### Audit Any Existing WPF App Without Changing a Line
Run the CLI against an existing WPF solution (even one that doesn't use TypedXaml yet) to catch dead `{Binding}` paths in CI:

```powershell
dotnet typed-xaml analyze .\MyApp.sln --broken-only --fail-on-broken
dotnet typed-xaml analyze .\MyApp.sln --summary --json
```

---

## Documentation

- **[Interactive Examples & Docs Site](https://rosapanter98.github.io/typed-xaml-wpf/)** — side-by-side comparisons and guides
- **[Quickstart](docs/Quickstart.md)** · **[Syntax Index](docs/README.md)** · **[Annotated Window](docs/CheckoutView.md)**
- **[Controls Library](docs/Controls.md)** · **[Responsive Forms](docs/ResponsiveForms.md)** · **[Component Authoring](docs/Components.md)**
- **[Migration & CLI](docs/Migration.md)** · **[Diagnostics](docs/Diagnostics.md)** · **[Upgrade to 3.8](docs/Upgrade3.md)** · **[Upgrade from 1.x](docs/Upgrade2.md)** · **[Changelog](CHANGELOG.md)**

---

MIT License · Based on [LeXtudio WXSG](https://github.com/lextudio/wxsg) and the [shared XAML compiler](https://github.com/rosapanter98/XamlToCSharpGenerator/tree/typed-xaml-support).
