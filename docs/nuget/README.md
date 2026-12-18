# Typed XAML for WPF

Add compile-time checked bindings, inline C# expressions, and shorter XAML to
a WPF app. The Native backend uses WPF to compile and load the views and adds
no app runtime DLLs.

**Upgrading from 1.x?** Version 2.0 enables compact XAML by default.
Existing `tx:` markup still works. To keep the previous defaults, set
`<TypedXamlCompact>false</TypedXamlCompact>` in a project property group.
The [upgrade guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Upgrade2.md)
covers name conflicts and narrower settings.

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

## What's new in 2.9

- Opt-in `#if DEBUG`-only Hot Reload shims (`<TypedXamlHotReload>true</TypedXamlHotReload>`) for `{tx:Bind}`, `{tx:Visible}`, and `{tx:Call}` with zero runtime DLLs.
- `Shortcut` on `MenuItem` (sets `InputGestureText` and registers the live window gesture) and `<WrapPanel Spacing="8">`.
- Optional [TypedXaml.Wpf.Controls](https://www.nuget.org/packages/TypedXaml.Wpf.Controls) adds Windows 11 `WindowAppearance` (`SyncTitleBar` + `Mica`/`Acrylic`), `<ui:Theme ApplyToStockControls="True" />` with full Dark Mode stock controls, and 14 new controls (`Skeleton`, `ProgressRing`, `Drawer`, `TagInput`, `FilePathBox`, `CopyButton`, `SegmentedControl`, `Badge`, `Pagination`, `StepBar`, `Avatar`, `Rating`, `TextHighlight`, `DataGridBehaviors.ColumnChooser`).
- Install the companion [Visual Studio Extension](https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf) for Go to Definition, Rename, completion, and Quick Actions in VS 2022 (`17.8+`) & VS 2026.

## Compatibility

This package uses the Native compiler exclusively. If your project requires
SourceGen, stay on [0.9.0](https://www.nuget.org/packages/TypedXaml.Wpf/0.9.0).
Visual Basic projects that need Typed XAML should stay on
[0.7.0](https://www.nuget.org/packages/TypedXaml.Wpf/0.7.0).

[Before-and-after gallery](https://rosapanter98.github.io/typed-xaml-wpf/) · [Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf) · [XAML syntax guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/SimpleXaml.md) ·
[Controls library](https://www.nuget.org/packages/TypedXaml.Wpf.Controls) · [CLI tool](https://www.nuget.org/packages/TypedXaml.Wpf.Tool) ·
[Equipment Checkout demo](https://github.com/rosapanter98/typed-xaml-wpf/tree/main/samples/EquipmentCheckout) ·
[Migration and ejection](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Migration.md) ·
[Changelog](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/CHANGELOG.md)
