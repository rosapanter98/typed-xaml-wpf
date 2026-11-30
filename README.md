# Typed XAML for WPF

Use typed bindings in WPF XAML. WXSG checks C# property paths at build time
and lets WPF load the view as usual.

| Stock WPF | Typed XAML |
| --- | --- |
| `Text="{Binding EditorTitle}"` | `Text="{tx:Bind EditorTitle}"` |

Declare the view model type on the view and set its `DataContext` as usual.

## Get TypedXaml.Wpf

`TypedXaml.Wpf` is the package for this project. The first NuGet preview is in
preparation. [Build and install the source preview](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/NativeDevelopment.md#try-the-native-preview)
to try it today.

If your project references LeXtudio's `XamlToCSharpGenerator.Generator.WPF`
package, replace that reference when you adopt `TypedXaml.Wpf`.

## Use a typed binding

In a page with the Native backend enabled, save this as `CheckoutView.xaml`:

```xml
<UserControl x:Class="CheckoutDemo.CheckoutView"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:vm="clr-namespace:CheckoutDemo"
             xmlns:tx="urn:wxsg"
             x:DataType="vm:CheckoutViewModel">
    <TextBlock Text="{tx:Bind EditorTitle}" />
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

[More XAML examples](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/SimpleXaml.md) ·
[Contributor guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/NativeDevelopment.md) ·
[SourceGen compatibility](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/SourceGen.md)

Based on [LeXtudio WXSG](https://github.com/lextudio/wxsg) and the
[shared XAML compiler](https://github.com/rosapanter98/XamlToCSharpGenerator/tree/wxsg-support).
[MIT license](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/LICENSE).
