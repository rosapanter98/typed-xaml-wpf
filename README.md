# WXSG

Use typed bindings in WPF XAML. WXSG checks C# property paths at build time
and lets WPF load the view as usual.

| Stock WPF | WXSG |
| --- | --- |
| `Text="{Binding EditorTitle}"` | `Text="{wx:Bind EditorTitle}"` |

Declare the view model type on the view and set its `DataContext` as usual.

## Get WXSG

This fork is currently a source preview. The
[`XamlToCSharpGenerator.Generator.WPF` package on NuGet](https://www.nuget.org/packages/XamlToCSharpGenerator.Generator.WPF)
is LeXtudio's upstream release. To try the Native backend shown below,
[build and install the preview](https://github.com/rosapanter98/wxsg/blob/main/docs/NativeDevelopment.md#try-the-native-preview).

## Use a typed binding

In a page with the Native backend enabled, save this as `CheckoutView.xaml`:

```xml
<UserControl x:Class="CheckoutDemo.CheckoutView"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:vm="clr-namespace:CheckoutDemo"
             xmlns:wx="urn:wxsg"
             x:DataType="vm:CheckoutViewModel">
    <TextBlock Text="{wx:Bind EditorTitle}" />
</UserControl>
```

Save this as `CheckoutView.xaml.cs`:

```csharp
using System.ComponentModel;
using System.Windows.Controls;

namespace CheckoutDemo;

public partial class CheckoutView : UserControl
{
    public CheckoutView()
    {
        InitializeComponent();
        DataContext = new CheckoutViewModel();
    }
}

public sealed class CheckoutViewModel : INotifyPropertyChanged
{
    private string editorTitle = "New checkout";

    public string EditorTitle
    {
        get => editorTitle;
        set
        {
            if (editorTitle == value)
                return;

            editorTitle = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EditorTitle)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
```

Build the project. If you mistype `EditorTitle` in XAML, the build reports the
bad binding path. The view model implements `INotifyPropertyChanged` so WPF can update the text
when the property changes.

[More XAML examples](https://github.com/rosapanter98/wxsg/blob/main/docs/SimpleXaml.md) ·
[Contributor guide](https://github.com/rosapanter98/wxsg/blob/main/docs/NativeDevelopment.md) ·
[SourceGen compatibility](https://github.com/rosapanter98/wxsg/blob/main/docs/SourceGen.md)

Based on [LeXtudio WXSG](https://github.com/lextudio/wxsg) and the
[shared XAML compiler](https://github.com/rosapanter98/XamlToCSharpGenerator/tree/wxsg-support).
[MIT license](https://github.com/rosapanter98/wxsg/blob/main/LICENSE).
