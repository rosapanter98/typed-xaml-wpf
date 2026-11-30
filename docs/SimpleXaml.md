# WPF before and after

The [quickstart](../README.md#quickstart) has the install command, project
settings, and a complete MVVM Toolkit window. The examples here use
`xmlns:tx="urn:wxsg"` and a declared `x:DataType` wherever a typed scope is needed.

## Check the same binding at build time

Keep the same view model and change the binding markup.

| Stock WPF | Typed XAML |
| --- | --- |
| `<TextBlock Text="{Binding EditorTitle}" />` | `<TextBlock Text="{tx:Bind EditorTitle}" />` |

On the view, `x:DataType="vm:CheckoutViewModel"` declares the type. Set
`DataContext` as usual. A typo in the declared path shows up in the build.
You can also opt in to path checks for ordinary `Binding` with
`<WpfXsgValidateBindings>true</WpfXsgValidateBindings>`.

`tx:Bind` defaults to `OneWay`. For an editable control, specify `Mode=TwoWay`
or use `Mode=Default` on supported Native targets to follow the WPF property's
default. Set `UpdateSourceTrigger` when the view model should update as you type.

```xml
<TextBox Text="{tx:Bind EditorTitle, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
<Button Content="Clear" Command="{tx:Bind ClearCommand}" />
```

The command in the README comes from MVVM Toolkit's `[RelayCommand]`.

## Skip simple converter resources

Stock WPF can map a Boolean to visibility with a converter resource.

```xml
<UserControl.Resources>
    <BooleanToVisibilityConverter x:Key="BoolToVisibility" />
</UserControl.Resources>
<TextBlock Text="No items"
           Visibility="{Binding IsEmpty, Converter={StaticResource BoolToVisibility}}" />
```

Use `tx:Visible` to get the same visible-or-collapsed behavior.

```xml
<TextBlock Text="No items" Visibility="{tx:Visible IsEmpty}" />
```

For a reusable conversion or `ConvertBack` logic, use your existing WPF
converter. Formatting can still use `StringFormat`.

```xml
<TextBlock Text="{tx:Bind EditorTitle, Converter={StaticResource TitleConverter}}" />
<TextBlock Text="{tx:Bind ItemCount, StringFormat='{}{0:D2}'}" />
```

## Put small display expressions in XAML

Stock WPF can use `<TextBlock Text="{Binding ItemStatus}" />` to bind to a calculated property.
With MVVM Toolkit, `[NotifyPropertyChangedFor(nameof(ItemStatus))]` can keep
that property current when `ItemCount` changes. The calculated property could be `ItemCount is > 0 ? "Items ready" : "No items"`. For a label used in just one
view, you can put the rule there instead.

```xml
<TextBlock Text='{tx:Expression ItemCount is > 0 ? "Items ready" : "No items"}' />
```

A single-quoted XML attribute leaves C# string literals readable. Simple
patterns such as `ItemCount is > 0` and `Child is { }` work on values the
compiler can observe. Property patterns that read members, positional and
list patterns, and patterns that introduce variables report `WXSG0201`.
Keep a named view-model property when the rule is shared or reads better there.

You can also use the shorter expression spelling on a selected page.

```xml
<TextBlock Text='{= ItemCount is > 0 ? "Items ready" : "No items"}' />
```

## Share namespace declarations

A stock WPF view usually repeats its standard headers and app prefixes.

```xml
<UserControl x:Class="CheckoutDemo.CompactView"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <TextBlock Text="{Binding EditorTitle}" />
</UserControl>
```

Selected Native pages can omit the standard WPF and `x` declarations. To
share the model namespace and the `tx` prefix, add these attributes once
in the consuming assembly.

```csharp
using System.Windows.Markup;

[assembly: XmlnsDefinition("http://schemas.microsoft.com/winfx/2006/xaml/presentation",
    "CheckoutDemo")]
[assembly: XmlnsPrefix("urn:wxsg", "tx")]
```

Then the selected view can be written like this.

```xml
<UserControl x:Class="CheckoutDemo.CompactView" x:DataType="CheckoutViewModel">
    <TextBlock Text="{tx:Bind EditorTitle}" />
</UserControl>
```

`XmlnsDefinition` and `XmlnsPrefix` are WPF attributes. Typed XAML uses the
mappings when it prepares the selected view. Explicit declarations work
as well.

## Type templates, styles, and grid columns

Keep an ordinary WPF template and declare the type of the item it displays.

```xml
<DataTemplate x:DataType="vm:CheckoutRow">
    <TextBlock Text="{tx:Bind ItemName}" />
</DataTemplate>
```

A row declaration lets supported DataGrid columns share the same type.
Keep the grid and its columns, and check the paths against the row model.

```xml
<DataGrid ItemsSource="{Binding Items}" AutoGenerateColumns="False" tx:RowType="vm:CheckoutRow">
    <DataGrid.Columns>
        <DataGridTextColumn Header="Item" Binding="{tx:Bind ItemName}" />
        <DataGridTextColumn Header="Quantity" Binding="{tx:Bind Quantity}" />
    </DataGrid.Columns>
</DataGrid>
```

For a typed style, declare its data type and ordinary WPF `TargetType`.
A small expression can be the condition of a normal WPF trigger.

```xml
<Style x:Key="ReadyStyle" TargetType="Border" x:DataType="vm:CheckoutViewModel">
    <Style.Triggers>
        <DataTrigger Binding="{tx:Expression ItemCount > 0}" Value="True">
            <Setter Property="BorderThickness" Value="2" />
        </DataTrigger>
    </Style.Triggers>
</Style>
```

Opt a standalone resource dictionary in with its own `WpfXsgCompile` item.
The [package smoke sample](../tests/NativePackageSmoke) has larger examples
with templates, dictionary styles, and triggers.

## Bind to a named element or ancestor

In a selected Native view, direct bindings can use `ElementName`,
`RelativeSource Self`, or `RelativeSource FindAncestor`. The compiler
checks the property path against the selected source type. WPF resolves
the source at runtime and observes its properties.

```xml
<StackPanel Tag="Checkout details">
    <TextBox x:Name="Editor" />
    <TextBlock Text="{tx:Bind Text, ElementName=Editor}" />
    <TextBlock Text="{tx:Bind Tag, RelativeSource={RelativeSource FindAncestor, AncestorType={x:Type StackPanel}}}" />
</StackPanel>
```

Use ordinary `Binding` for `TemplatedParent`, `PreviousData`, style setters,
and named sources across independent namescopes. If a nested control
creates its own namescope at runtime, WPF can resolve an internal name
before the page's name.

## Bind to an indexed item

In a direct Native binding, use one nonnegative integer or one double-quoted
string literal per pair of brackets. The compiler checks the chosen indexer,
the rest of the path, and the setter for `Mode=TwoWay`.

```xml
<TextBox Text="{tx:Bind Rows[0].Query, Mode=TwoWay}" />
<TextBlock Text='{tx:Bind Bins["overflow"].Query, FallbackValue=unavailable}' />
```

Arrays and concrete CLR types with a public indexer are supported. Use a
collection that raises `PropertyChanged("Item[]")`, such as
`ObservableCollection<T>`, to refresh the binding when entries change. Ordinary
dictionaries and arrays can refresh when the containing property is replaced.

The binding group and validation name for an indexed leaf follows its typed
key syntax, such as `[0]` or `["overflow"]`. Use ordinary `Binding` when a
group with `SharesProposedValues` needs to commit an indexed edit after the
editor detaches. WPF rebuilds that binding from the key name.

When several editors share a collection in one group, an `Item[]` notification
during commit can refresh another editor before its pending value is written.
This also occurs with ordinary WPF `Binding`.

Use ordinary `Binding` for WPF-specific path forms and indexed DataGrid column
bindings. Key expressions and from-end or range syntax are outside this slice.

## Mix typed and ordinary bindings

Use the same WPF containers for combining values or trying alternate sources.
Supported children can use `tx:Bind` alongside ordinary bindings.

```xml
<TextBlock>
    <TextBlock.Text>
        <MultiBinding StringFormat="{}{0} ({1})">
            <tx:Bind Path="EditorTitle" />
            <Binding Path="ItemCount" />
        </MultiBinding>
    </TextBlock.Text>
</TextBlock>
```

```xml
<TextBlock>
    <TextBlock.Text>
        <PriorityBinding>
            <tx:Bind Path="Child.Name" />
            <Binding Path="EditorTitle" />
        </PriorityBinding>
    </TextBlock.Text>
</TextBlock>
```

On supported scopes, expressions can also read a named element alongside
the view model. This lets a small condition replace a compound trigger.
Here, `ItemCount` comes from the view model and `Element.IsEnabled` comes
from the control named `Editor`.

```xml
<TextBlock Text="No editable items"
           Visibility="{tx:Visible 'ItemCount is 0 &amp;&amp; !Element.IsEnabled', ElementName=Editor, FallbackValue=Collapsed}" />
```

## When a binding fails

- Check that the file is opted in with `WpfXsgCompile="true"`.
- Check that `x:DataType` matches the view or template's actual `DataContext`.
- Rebuild after changing a compiled path through XAML Hot Reload. The live
  preview can use an ordinary binding until the next build.
