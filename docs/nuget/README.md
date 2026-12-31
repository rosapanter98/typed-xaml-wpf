# Typed XAML for WPF

Check a WPF binding path at build time while keeping your controls, styles
and existing `{Binding}` expressions. The compiler generates code in your
C# application and adds no runtime DLLs.

[Try the quickstart](https://rosapanter98.github.io/typed-xaml-wpf/getting-started.html) · [Upgrade to 3.11](https://rosapanter98.github.io/typed-xaml-wpf/upgrade-3.html) · [Find a diagnostic](https://rosapanter98.github.io/typed-xaml-wpf/diagnostics.html)

## Start with one typed view

On Windows, create a C# WPF project.

~~~powershell
dotnet new wpf -n NameDemo
Set-Location NameDemo
~~~

Run the package installation command shown on this NuGet page inside
`NameDemo`. For an existing project, see [migrating a view](https://rosapanter98.github.io/typed-xaml-wpf/migration.html).

Replace `MainWindow.xaml`. The compiler checks the paths against
`NameEditor`. WPF gets the instance from `DataContext`.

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

Run `dotnet run`. The label changes from **Enter a name** to **Ready**
as you type. To check the diagnostic, close the window and change
`tx:Bind Name` to `tx:Bind Naem` in the text box. Run `dotnet build`.
[TX0215](https://rosapanter98.github.io/typed-xaml-wpf/diagnostics.html#tx0215) points to the misspelling
in the XAML. Restore `Name` and build again.

## What's new in 3.11.0

- Use [`tx:Scope.DataType="Auto"`](https://rosapanter98.github.io/typed-xaml-wpf/x-datatype-wpf.html#infer-the-root-type-from-a-constructor)
  when every view constructor directly assigns the same notifying model type. Refer to a named control
  with `{Bind #Editor.Text}` and handle canceled tasks with `tx:Canceled`.
- Check [typed suggestion paths](https://rosapanter98.github.io/typed-xaml-wpf/inputs.html#typed-suggestions) and
  [retry a refresh after saving](https://rosapanter98.github.io/typed-xaml-wpf/editing-forms.html#retry-a-read-after-a-committed-write)
  with the optional Controls package.
- Reuse the compiler on eligible C# edits. See
  [measured build times and limitations](https://rosapanter98.github.io/typed-xaml-wpf/comparison.html#warm-builds-of-200-views-in-311).

## Where to go next

| Goal | Package or guide |
| --- | --- |
| Use compact layout or edit a grid | [XAML reference](https://rosapanter98.github.io/typed-xaml-wpf/xaml.html) · [Grid editing](https://rosapanter98.github.io/typed-xaml-wpf/grid-editing.html) |
| Add themed controls and forms | [TypedXaml.Wpf.Controls](https://www.nuget.org/packages/TypedXaml.Wpf.Controls) adds a runtime assembly. |
| Audit bindings or preview a migration | [TypedXaml.Wpf.Tool](https://www.nuget.org/packages/TypedXaml.Wpf.Tool) |
| Complete, navigate or rename XAML bindings | [Visual Studio extension](https://marketplace.visualstudio.com/items?itemName=rosapanter98.TypedXamlWpf) |

[WPF compatibility](https://rosapanter98.github.io/typed-xaml-wpf/compatibility.html) · [Upgrading from 1.x](https://rosapanter98.github.io/typed-xaml-wpf/upgrade-2.html) · [Legacy SourceGen and Visual Basic versions](https://rosapanter98.github.io/typed-xaml-wpf/sourcegen.html) · [Changelog](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/CHANGELOG.md)
