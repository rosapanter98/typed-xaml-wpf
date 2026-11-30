# Typed XAML for WPF

Add typed bindings, C# expressions, and visibility helpers to WPF XAML.
Typed XAML checks property paths and expression types at build time. With
the Native backend, WPF compiles and loads your views, styles, and resources.

## Try the checkout demo

Both editors run the same equipment loan workflow with a shared ViewModel and MySQL database.

[Build and run the demo](https://github.com/rosapanter98/typed-xaml-wpf/tree/main/samples/EquipmentCheckout) ·
[Stock WPF XAML](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/samples/EquipmentCheckout/Views/StockEditor.xaml) ·
[Typed XAML](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/samples/EquipmentCheckout/Views/CompiledEditor.xaml)

## What changes in your XAML

| In a stock WPF view | With Typed XAML |
| --- | --- |
| `Text="{Binding EditorTitle}"` | `Text="{tx:Bind EditorTitle}"` checks the property at build time. |
| A converter resource for Boolean visibility | `Visibility="{tx:Visible IsEmpty}"` |
| A converter or a calculated view-model property for a display label | `{tx:Expression ...}` handles small C# expressions and supported patterns. |
| Standard XAML namespace headers on each view | Selected pages can omit the standard headers. Assembly mappings can share app namespaces too. |
| Untyped bindings in templates, styles, and grid columns | Declare a type for the scope. `tx:RowType` can cover several DataGrid columns. |

You can start with one page and keep your WPF bindings, converters, and
`MultiBinding` or `PriorityBinding` where they fit. See the
[WPF before-and-after examples](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/SimpleXaml.md).

## Get TypedXaml.Wpf

Add the preview to a C# WPF project on Windows:

```powershell
dotnet add package TypedXaml.Wpf --version 0.1.0-preview.1
```

Use the .NET 10.0.4xx or .NET 11 SDK. You can target `net8.0-windows` with
the newer SDK. The package defaults to SourceGen. This quickstart uses Native
so WPF still compiles the view. [Enable Native for one view](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/NativeDevelopment.md#enable-a-wpf-view) ·
[Tested compatibility](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/NativeDevelopment.md#tested-compatibility) ·
[Build from source](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/NativeDevelopment.md#build-a-local-package)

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
