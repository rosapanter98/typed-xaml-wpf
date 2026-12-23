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

## What's new in 3.3

- See why each binding uses generated code or WPF in Visual Studio Quick Info, CLI JSON and opt-in `TX0241` reports.
- Bind a nullable selection directly, preserve rejected edits and avoid stale updates when rows are recycled.
- Try `TypedXamlBatchWorkerText` for fast-changing one-way text displays. It can skip intermediate reads. See the [delivery options](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Upgrade3.md#batch-worker-text-updates-in-32-experimental).

## Binding and component options

- WPF still handles bindings by default. Enable `TypedXamlDirectBindings` for eligible display bindings. Experimental direct edits also require `TypedXamlDirectTwoWayBindings`.
- Generate observable state, computed property notifications and commands with `[State]` and `[Command]`. Use `[Component]` for a view that owns its state.
- Set `Editable="True"` on compact DataGrid columns for text, numbers and Boolean values, including nullable numbers and Booleans.

## Upgrading & Compatibility

- **Upgrading from 2.x or a 3.0 prerelease** — review [new Controls defaults, binding settings and rollback](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Upgrade3.md) before updating.

- **Upgrading from 1.x:** Version 2.0 enables compact XAML by default (existing `tx:` markup still works). Set `<TypedXamlCompact>false</TypedXamlCompact>` to keep 1.x defaults, or see the [upgrade guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Upgrade2.md).
- **Native compiler only:** If your project requires SourceGen, stay on [0.9.0](https://www.nuget.org/packages/TypedXaml.Wpf/0.9.0). Visual Basic projects should stay on [0.7.0](https://www.nuget.org/packages/TypedXaml.Wpf/0.7.0).

[Before-and-after gallery](https://rosapanter98.github.io/typed-xaml-wpf/) · [Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf) · [XAML syntax guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/SimpleXaml.md) ·
[Controls library](https://www.nuget.org/packages/TypedXaml.Wpf.Controls) · [CLI tool](https://www.nuget.org/packages/TypedXaml.Wpf.Tool) ·
[Equipment Checkout demo](https://github.com/rosapanter98/typed-xaml-wpf/tree/main/samples/EquipmentCheckout) ·
[Migration and ejection](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Migration.md) ·
[Changelog](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/CHANGELOG.md)
