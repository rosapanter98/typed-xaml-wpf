# How to use x:DataType in WPF

Use `tx:Scope.DataType` to tell the compiler which model a binding reads.
WPF still gets the instance from `DataContext`. Typed XAML also accepts
`x:DataType` as shorthand, though the stock WPF editor may underline it.

Install with `dotnet add package TypedXaml.Wpf` in a C# WPF project.
These snippets build on the [MVVM Toolkit example](Quickstart.md#use-the-mvvm-toolkit). They use
`xmlns:vm="clr-namespace:CheckoutDemo"` and `xmlns:tx="urn:typed-xaml"`.

## From a runtime binding to a typed scope

To check `{Binding EditorTitle}` at build time, declare a type on the panel
and use `{tx:Bind EditorTitle}`. The attached property works with Visual
Studio's WPF schema.

~~~xml
<StackPanel tx:Scope.DataType="vm:CheckoutViewModel">
    <TextBlock Text="{tx:Bind EditorTitle}" />
</StackPanel>
~~~

You can replace the declaration with `x:DataType="vm:CheckoutViewModel"`.
Use one spelling per element. Put it on a common parent to cover several
controls, then declare a new type wherever the data context changes.
If you want to keep `{Binding}`, you can [enable path warnings](Diagnostics.md#tx0210).

## Infer the root type from a constructor

If the view constructor already assigns the model, you can use
`tx:Scope.DataType="Auto"` on the view root. Keep the existing constructor
and replace the explicit type on the window.

~~~csharp
public MainWindow()
{
    InitializeComponent();
    DataContext = new CheckoutViewModel();
}
~~~

~~~xml
<Window x:Class="CheckoutDemo.MainWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:tx="urn:typed-xaml"
        tx:Scope.DataType="Auto">
    <TextBlock Text="{tx:Bind EditorTitle}" />
</Window>
~~~

### When `Auto` works

For constructor injection, `DataContext = model;` also works when `model`
is a parameter of the concrete model type. A `model ?? throw …` null guard is
allowed. Every constructor must assign the same type once, unconditionally.
A sealed, top-level, non-generic class implementing `INotifyPropertyChanged`
meets the model requirements.

Use an explicit type for a nested scope, an inherited data context or a model
chosen at runtime. If you get [TX0200](Diagnostics.md#tx0200), check for a
second assignment, a root `DataContext` in XAML or a constructor that skips
initialization. You can keep `d:DataContext` for designer sample data.

## Which declaration belongs where?

| Declaration | Purpose |
| --- | --- |
| `DataContext` | Supplies the instance WPF reads at runtime. |
| `d:DataContext` | Supplies design-time information to the designer. |
| `DataTemplate.DataType` | Identifies the kind of item a WPF template presents. |
| `tx:Scope.DataType` or `x:DataType` | Tells Typed XAML which type to check in this scope. |

If a build succeeds but the label is blank, check the runtime object
first. In this example, `DataContext = new CheckoutViewModel();` runs
after `InitializeComponent();`. For a list, check the item type inside
the template as well. See the [annotated checkout view](CheckoutView.md).
