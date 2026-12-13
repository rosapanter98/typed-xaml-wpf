# How to use x:DataType in WPF

Stock WPF does not use `x:DataType` to check binding paths. Typed XAML
for WPF accepts it as build shorthand for `tx:Scope.DataType`. Both forms
describe the expected type. Your app still supplies the actual object.

Install with `dotnet add package TypedXaml.Wpf --version 1.2.0` in a C# WPF
project. The examples use the [quickstart](Quickstart.md) window, with
`xmlns:vm="clr-namespace:CheckoutDemo"` and `xmlns:tx="urn:typed-xaml"`.

## From a runtime binding to a typed scope

With an ordinary WPF data context, this panel needs no type declaration.

~~~xml
<StackPanel>
    <TextBlock Text="{Binding EditorTitle}" />
</StackPanel>
~~~

In Visual Studio, start with the attached property. The XAML editor can
resolve it, and the build checks the label against `CheckoutViewModel`.

~~~xml
<StackPanel tx:Scope.DataType="vm:CheckoutViewModel">
    <TextBlock Text="{tx:Bind EditorTitle}" />
</StackPanel>
~~~

The same panel can use the shorter spelling. The stock XAML editor may
underline the shorthand even when the Typed XAML build succeeds.

~~~xml
<StackPanel x:DataType="vm:CheckoutViewModel">
    <TextBlock Text="{tx:Bind EditorTitle}" />
</StackPanel>
~~~

## Which declaration belongs where?

| Declaration | Purpose |
| --- | --- |
| `DataContext` | Supplies the instance WPF reads at runtime. |
| `d:DataContext` | Supplies design-time information to the designer. |
| `DataTemplate.DataType` | Identifies the kind of item a WPF template presents. |
| `tx:Scope.DataType` or `x:DataType` | Tells Typed XAML which type to check in this scope. |

If a build succeeds but the label is blank, check the runtime object
first. In the quickstart, `DataContext = new CheckoutViewModel();` runs
after `InitializeComponent();`. For a list, check the item type inside
the template as well. See the [annotated checkout view](CheckoutView.md).
