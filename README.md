# Typed XAML for WPF

Add typed bindings, C# expressions, and visibility helpers to WPF XAML.
Typed XAML checks property paths and expression types at build time. WPF
still loads your views, styles, and resources.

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
    <StackPanel>
        <TextBox Text="{tx:Bind EditorTitle, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
        <TextBlock Text='{tx:Expression ItemCount is > 0 ? "Items ready" : "No items"}' />
        <Button Content="Clear" Command="{tx:Bind ClearCommand}" />
    </StackPanel>
</UserControl>
```

This example uses [CommunityToolkit.Mvvm](https://www.nuget.org/packages/CommunityToolkit.Mvvm). Add the package and save this as `CheckoutView.xaml.cs`:

```csharp
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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

public sealed partial class CheckoutViewModel : ObservableObject
{
    [ObservableProperty]
    private string editorTitle = "New checkout";

    [ObservableProperty]
    private int itemCount = 1;

    [RelayCommand]
    private void Clear() => ItemCount = 0;
}
```

Build the project. The toolkit generates the observable properties and
`ClearCommand`. Typed XAML checks the generated members during the build,
and the relational pattern updates the message when `ItemCount` changes.

[More XAML examples](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/SimpleXaml.md) ·
[Contributor guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/NativeDevelopment.md) ·
[SourceGen compatibility](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/SourceGen.md)

Based on [LeXtudio WXSG](https://github.com/lextudio/wxsg) and the
[shared XAML compiler](https://github.com/rosapanter98/XamlToCSharpGenerator/tree/wxsg-support).
[MIT license](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/LICENSE).
