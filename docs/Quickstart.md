# Quickstart

Build a WPF window that checks a binding at compile time. Type into a text
box to change a label, then introduce a typo to see exactly where the build
fails. Use Windows and the .NET 10 or 11 SDK for this walkthrough.
The [build host minimum](WpfCompatibility.md#build-hosts) is the .NET 8 SDK.

[Use an existing project](#use-typed-xaml-in-an-existing-app) · [Use the MVVM Toolkit](#use-the-mvvm-toolkit)

<a id="create-a-project"></a>

## Create a project and install the package

Run these commands in a terminal. The core package adds no runtime DLLs.

~~~powershell
dotnet new wpf -n NameDemo
Set-Location NameDemo
dotnet add package TypedXaml.Wpf
~~~

## Start with one typed view

Replace `MainWindow.xaml`. The `tx:Scope.DataType` attribute tells the
compiler which type owns `Name`. WPF still gets the instance from
`DataContext`.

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

Replace `MainWindow.xaml.cs` with the window and its view model.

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

## Check the result

1. Run `dotnet run`. The label starts at **Enter a name**. Type a letter
   and it changes to **Ready**. Delete the letter to reset it.
2. Close the window. Change `tx:Bind Name` to `tx:Bind Naem` in the
   text box and run `dotnet build`.
3. The build reports [TX0215](Diagnostics.md#tx0215) in `MainWindow.xaml`.
   Restore `Name` and rebuild.

The text box writes to the model on each keystroke because it uses
`UpdateSourceTrigger=PropertyChanged`. The model raises `PropertyChanged`
so the label can update. If your label stays blank, check the runtime
`DataContext` first.

## Use Typed XAML in an existing app

Run `dotnet add package TypedXaml.Wpf` in the C# WPF project directory.
Keep your existing window class and `DataContext`.

1. Add `xmlns:tx="urn:typed-xaml"` and the namespace for your model,
   for example `xmlns:vm="clr-namespace:MyApp.ViewModels"`.
2. Add `tx:Scope.DataType="vm:OrderViewModel"` to the window or a panel.
   Use your model's type name. With 3.11, you can also
   [infer the type from the window constructor](DataType.md#infer-the-root-type-from-a-constructor).
3. Change one `{Binding OrderNumber}` to `{tx:Bind OrderNumber}`.
   Keep any mode, update trigger and validation settings you already use.
   Run `dotnet build`. Other bindings can stay as they are.

The [migration guide](Migration.md) shows how to preview conversions and
find broken paths. See [WPF compatibility](WpfCompatibility.md) for supported projects.

## Use the MVVM Toolkit

This optional example uses `[ObservableProperty]` to generate notifications.
Start in a **new directory** so the project sits outside `NameDemo`.

~~~powershell
dotnet new wpf -n CheckoutDemo
Set-Location CheckoutDemo
dotnet add package TypedXaml.Wpf
dotnet add package CommunityToolkit.Mvvm --version 8.4.2
~~~

Replace `MainWindow.xaml` in `CheckoutDemo`.

```xml
<Window x:Class="CheckoutDemo.MainWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:vm="clr-namespace:CheckoutDemo"
        xmlns:tx="urn:typed-xaml"
        tx:Scope.DataType="vm:CheckoutViewModel"
        Title="Typed XAML quickstart" Width="340" Height="180">
    <StackPanel Margin="16" tx:StackPanel.Spacing="8">
        <TextBox Text="{tx:Bind EditorTitle, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
        <TextBlock Text='{= ItemCount > 0 ? "Items ready" : "No items"}' />
        <Button Content="Clear" Command="{tx:Call Clear(), When='ItemCount > 0'}" />
    </StackPanel>
</Window>
```

Replace `MainWindow.xaml.cs` with this code.

```csharp
using CommunityToolkit.Mvvm.ComponentModel;
using System.Windows;

namespace CheckoutDemo;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new CheckoutViewModel();
    }
}

public sealed partial class CheckoutViewModel : ObservableObject
{
    [ObservableProperty]
    private string editorTitle = "New checkout";

    [ObservableProperty]
    private int itemCount = 3;

    public void Clear() => ItemCount = 0;
}
```

Run `dotnet run`. Choose **Clear**. The item count drops to zero, the
label changes to **No items**, and the button disables. The command's
`When` condition and the label both read the generated `ItemCount` property.

## Try the checkout demo

For a working search box and row commands, use the
[annotated checkout window](CheckoutView.md) in `CheckoutDemo`.

For the full sample, install the .NET 11 SDK. From the repository root,
switch to the sample directory so `dotnet` picks up its SDK settings.

~~~powershell
Set-Location samples/EquipmentCheckout
dotnet run
~~~

The [SQLite sample](../samples/EquipmentCheckout) has a
[stock WPF editor](../samples/EquipmentCheckout/Views/StockEditor.xaml) and a
[typed editor](../samples/EquipmentCheckout/Views/CompiledEditor.xaml) for the same data.

## Optional tools

The [CLI and Visual Studio extension](Migration.md#install-the-cli-and-visual-studio-extension)
add binding audits, completion and navigation between XAML and C#.

## For coding agents

Share the [syntax index](README.md) or
[llms.txt](https://rosapanter98.github.io/typed-xaml-wpf/llms.txt).
Ask the assistant to check the model type, preserve validation and update
timing, and build the project after converting one view.
