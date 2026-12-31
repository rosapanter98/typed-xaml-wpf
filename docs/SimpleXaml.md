# WPF before and after

Start with the [NuGet quickstart](Quickstart.md) to install the package
and build your first typed view. For a specific task, jump to
[model bindings](#check-the-same-binding-at-build-time),
[named controls](#bind-to-a-named-element-or-ancestor),
[layout](#shorten-grid-layout), [lists](#search-and-group-a-collection),
[commands](#call-a-view-model-method-from-a-command),
[validation](#show-a-typed-validation-error) or
[async results](#show-an-async-result-and-command-state).

Declare `xmlns:tx="urn:typed-xaml"` on the view. Use the left column for
Visual Studio's WPF schema. The compiler also accepts the shorter forms.

| Use in Visual Studio | Native build shorthand |
| --- | --- |
| `tx:Scope.DataType="vm:CheckoutViewModel"` | `x:DataType="vm:CheckoutViewModel"` |
| `tx:StackPanel.Spacing="8"` | `tx:Spacing="8"` |
| `tx:Grid.Rows="Auto,*"` | `RowDefinitions="Auto,*"` |
| `tx:Grid.Columns="200,*"` | `ColumnDefinitions="200,*"` |
| `tx:Grid.Cell="1,0"` | `tx:Grid="1,0"` |
| `tx:DataGrid.RowType="vm:CheckoutRow"` | `tx:RowType="vm:CheckoutRow"` |
| `tx:ContentControl.Load="{tx:Bind ShowDetails}"` | `tx:Load="{tx:Bind ShowDetails}"` on a `ContentControl` |
| `tx:Focus.When="{tx:Bind IsEditing}"` | `tx:FocusWhen="{tx:Bind IsEditing}"` |
| `{tx:Expression Code="ItemCount > 0"}` | `{= ItemCount > 0}` |

The stock XAML editor may flag shorthand even when the build succeeds.
The `tx` declaration enables automatic discovery. If the only signal is a bare
`{= ...}` expression, explicitly select that page in your project.

```xml
<ItemGroup>
  <Page Update="Views\Editor.xaml" TypedXamlCompile="true" />
</ItemGroup>
```

With [implicit properties](NativeDevelopment.md#control-properties-without-the-tx-prefix)
you can also write `Spacing="8"` and `Rows="Auto,*"` on the matching controls.

## Omit the prefix on Bind, Call and Visible

The default preset accepts `Bind`, `Call`, `Visible`, `Handler` and `Loc`
without `tx:`. Use the same arguments as the prefixed forms.

~~~xml
<StackPanel>
    <CheckBox Content="Allow returns" IsChecked="{Bind CanEdit, Mode=TwoWay}" />
    <TextBlock Text="Select a loan to return." Visibility="{Visible CanEdit}" />
    <Button Content="Save checkout" Command="{Call SaveAsync(), When='CanSave'}" />
</StackPanel>
~~~

[Open the complete Checkout view](../samples/EquipmentCheckout/Verification/ImplicitButtonCallProbe.xaml)
to see the data type and a call to the parent model from an item template.

- To disable this shorthand, set `<TypedXamlImplicitExtensions>false</TypedXamlImplicitExtensions>`
  in the project. This setting is independent of
  [`TypedXamlImplicitProperties`](NativeDevelopment.md#control-properties-without-the-tx-prefix).
- Use a direct attribute value in the default WPF presentation namespace.
  The compiler can select the page without a local `xmlns:tx` declaration.
- WPF `{Binding}`, qualified names such as `{local:Bind}`, and existing custom
  markup extensions keep their meaning. If an extension of the same name is
  already mapped, use the explicit `tx:` prefix to select Typed XAML.
- Write `Text="{}{Bind Title}"` for literal text. Nested arguments do not
  enable another level of shorthand.
- Use the prefixed forms if you need stock Visual Studio schema support.
  The editor can suggest members independently of Designer preview.

## Check the same binding at build time

Use the [MVVM Toolkit example](Quickstart.md#use-the-mvvm-toolkit) to compare
the same property in WPF and Typed XAML.

| Stock WPF | Typed XAML |
| --- | --- |
| `<TextBlock Text="{Binding EditorTitle}" />` | `<TextBlock Text="{tx:Bind EditorTitle}" />` |

Declare `tx:Scope.DataType="vm:CheckoutViewModel"` on the view or use
[`tx:Scope.DataType="Auto"`](DataType.md#infer-the-root-type-from-a-constructor)
if the constructor sets the model. Set `DataContext` as usual. Misspelling
`EditorTitle` in `{tx:Bind}` now produces [TX0215](Diagnostics.md#tx0215).
For ordinary `{Binding}`, enable [path checks](Diagnostics.md#tx0210) with
`<TypedXamlValidateBindings>true</TypedXamlValidateBindings>`.

Supported Native bindings follow [WPF binding defaults](#follow-wpf-binding-defaults).
Specify the mode to choose a direction explicitly. Set `UpdateSourceTrigger`
for updates as you type.

```xml
<TextBox Text="{tx:Bind EditorTitle, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
<Button Content="Clear" Command="{tx:Call Clear(), When='ItemCount > 0'}" />
```

`tx:Call` invokes the model's `Clear()` method. The button stays disabled
while `ItemCount` is zero.

### Read a view's own model

If a page sets `DataContext = this` and exposes a fixed model through
`public PickerViewModel ViewModel { get; }`, declare the **page** as the scope.

```xml
<Page x:Class="Demo.PickerPage" tx:Scope.DataType="local:PickerPage">
    <StackPanel>
        <Button Content="Open" Command="{tx:Bind ViewModel.OpenFileCommand, Mode=OneTime}" />
        <TextBlock Text="{tx:Bind ViewModel.OpenedFilePath, Mode=OneWay}" />
    </StackPanel>
</Page>
```

The compiler checks both names and leaves property lookup and change
notifications to WPF. Use an explicit `OneWay` or `OneTime` on this two-part path.
The view must derive directly from a stock WPF element and declare its own
nonvirtual, get-only auto-property returning a notifying model. For a replaceable
model or two-way edits, bind directly to the model as the data context or use
WPF `Binding`. The annotation doesn't set the data context.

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
<TextBlock Text="{tx:Expression Code='ItemCount is > 0 ? &quot;Items ready&quot; : &quot;No items&quot;'}" />
```

Use single quotes around `Code` and write C# double quotes as `&quot;`
inside a double-quoted XML attribute. In Visual Studio 2026 18.12, this
spelling avoids a stock XAML underline that can persist after a valid edit
to a backslash-quoted expression. Keep a named view-model property when the
label is reused or the expression is easier to read in C#.

Simple patterns such as `ItemCount is > 0` and `Child is { }` work on values
the compiler can observe. Native also observes readable members in
[property patterns](#match-properties-in-an-expression). Native compiles the
shorter spelling below. The stock editor flags `{= ...}` as a markup syntax error.

```xml
<TextBlock Text='{= ItemCount is > 0 ? "Items ready" : "No items"}' />
```

After `is`, lowercase `and` and `or` combine patterns when a pattern follows, as in C#. `Status is null or 'Open'`
tests two patterns, and `Status is null or IsNew` tests a pattern or a Boolean property. Elsewhere they mean `&&`
and `||`. A single quoted character is a `char`, as in C#. Use `&quot;x&quot;` for a one-character string. In text joined
with `+`, a character stays text, so `(Ready ? 'a' : 'b') + Age` gives `a5`. A `{Call}` argument such as `'x'` also
matches a string parameter.

## Format localized labels

Use [`{Loc ItemsSummary, Count, Total}`](#localize-strings-with-txlocsource-and-txloc)
to follow the element's `Language`. For a culture or format string supplied
by your view model, use `string.Format`. Declare the resource class's XAML
namespace and use `prefix:Type.Property` in the format argument.

```xml
<TextBlock xmlns:res="clr-namespace:CheckoutDemo.Properties"
           Text='{tx:Expression Code="string.Format(DisplayCulture, res:Strings.ItemsSummary, Count, Total)"}' />
```

For a generated `.resx` class, set its culture and notify the binding from
the view model's language-switch command.

```csharp
public CultureInfo DisplayCulture => Strings.Culture ?? CultureInfo.CurrentUICulture;

public void ChangeLanguage(CultureInfo culture)
{
    Strings.Culture = culture;
    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayCulture)));
}
```

The notification makes the expression read the translated format again.
The explicit `DisplayCulture` argument also controls the number and date
formatting. Changes to `Count` or `Total` refresh the label independently.
With the shorter `string.Format(res:Strings.ItemsSummary, Count, Total)`,
changing the thread culture takes effect on the next binding update.

The culture depends on who formats the value. `{= Price}` returns a number, and WPF converts it with the element's
`Language`, which is US English unless the app sets it. On the WPF expression path, C# formats
`{= $"{Price}"}` with the thread's current culture. Eligible [direct interpolations](Upgrade3.md#direct-formatting-in-35) follow the target's
`Language` and refresh when it changes. Pass an explicit culture to `string.Format`
when both paths must use the same culture.

A malformed format string or a null array passed as the explicit `params` argument uses
the binding fallback and reports [TX0401](Diagnostics.md#tx0401) when tracing
is enabled. A valid argument array can contain null elements.

### Localize strings with tx:LocSource and tx:Loc

For direct string lookups backed by a generated `.resx` class (or any accessible,
non-generic class exposing a `public static ResourceManager` property), declare
`tx:LocSource` on the view root and reference keys with `{tx:Loc Key}` (or
`{Loc Key}` when compact implicit extensions are enabled):

```xml
<Window x:Class="MyApp.MainWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:res="clr-namespace:MyApp.Properties"
        xmlns:tx="urn:typed-xaml"
        tx:LocSource="res:Strings">
    <StackPanel>
        <TextBlock Text="{Loc WelcomeTitle}" />
        <Button Content="{tx:Loc Key=SaveButton}" />
    </StackPanel>
</Window>
```

- **Build-time key checks (`TX0243`):** Every literal key is checked against the
  `public static string` properties of the `tx:LocSource` class. Misspelled keys
  fail the build and include a spelling suggestion when a single close match
  exists.
- **Designer keys.** Use the generated property name in XAML. For example,
  `{Loc Save_Button}` can refer to a resource named `Save.Button`. When the
  compiler can read a direct `ResourceManager.GetString` call on that
  class's resource manager, it uses the constant key from the getter.
  A constant string fallback is fine. Computed keys, multiple lookups and
  properties available only in a compiled assembly use the property name.
- **Live language changes.** Native generates a one-way binding that reads
  `ResourceManager.GetString(key, culture)`. Changing `Language` on a window
  or subtree refreshes the labels that inherit that language.
- **Placement.** Declare `tx:LocSource` once as a non-conditional attribute on
  the root element. Use the lookup directly on a property attribute. Nested
  markup extensions and `<tx:Loc>` object elements are unsupported.
  See [localization diagnostics](Diagnostics.md#tx0243).

Pass property paths after the key to format live values. For example,
use `{0} loans due by {1:d}` in `Strings.resx` and `Bis {1:d} fällig – {0} Ausleihen`
in `Strings.de.resx`. With the root declaration above and a typed data
context such as `x:DataType="local:LoansViewModel"`, either spelling works.

```xml
<TextBlock Text="{Loc LoansDue, Count, NextLoan.Due}" />
<TextBlock Text="{tx:Loc LoansDue, Count, NextLoan.Due}" />
```

The compiler checks each path against the current binding scope. Each path
is one-way, even when the view defaults to two-way binding. Notifications for
`Count`, `NextLoan`, `NextLoan.Due` or the element's `Language` refresh the
text. Dates and numbers use the same culture as the resource lookup.
If a path is unavailable or formatting throws `FormatException`, the label
shows the key.

To put braces around a formatted value, use `{{{0:F1}}}`. With a value
of `5.1` and German as the element language, both .NET and .NET Framework
display `{5,1}`. Keep the escaped braces outside the format specifier.

Use a positional key and comma-separated paths for formatted labels.
`{Loc Key=SaveButton}` and `{Loc SaveButton}` still return the string verbatim,
including any braces.

### Check satellite translations at build time

Enable this optional check in the WPF project file to find missing
translations before shipping. It defaults to `false`.

```xml
<PropertyGroup>
  <TypedXamlCheckTranslations>true</TypedXamlCheckTranslations>
</PropertyGroup>
```

Suppose `Strings.resx` defines `SaveButton`. The build checks for that exact
key in each existing satellite, such as `Strings.de.resx` and
`Strings.nb-NO.resx`. If the Norwegian file omits it, [TX0244](Diagnostics.md#tx0244)
points to that file. Add the translation inside its `<root>` element.

```xml
<data name="SaveButton" xml:space="preserve">
  <value>Lagre</value>
</data>
```

The check covers all neutral string keys in paired `.resx` files, including
keys unused in XAML. MSBuild's `EmbeddedResource` items determine which files
participate. The check pairs compiled resource names, including linked files.
It prefers an exact match and accepts a case-insensitive match when the name
is unambiguous. String keys remain case-sensitive.

For `ResXFileRef` entries, the check reads the declared resource type in
the XML. A linked `System.String`
counts as a translation without the checker opening the linked file.
Extra keys are allowed. The check ignores non-string resources and designer
metadata. An empty string satisfies the key presence check.

The same option checks that keys used with arguments still exist as
strings in the matching neutral `.resx`, then checks their formats.
For `{Loc LoansDue, Count, NextLoan.Due}`, the neutral string and each existing
translation must include both `{0}` and `{1}`. Translators can reorder or repeat
placeholders, add alignment or format specifiers, and write literal braces as
`{{` and `}}`. Missing, out-of-range or malformed placeholders produce
[TX0244](Diagnostics.md#tx0244). The check also runs on a neutral format
without satellites.

The compiler identifies local resources from generated resource classes or
a read-only property that constructs a `ResourceManager` directly. It skips
format validation for opaque managers, external assemblies, linked `ResXFileRef`
values and keys used only as plain labels. A value's type determines which
format specifiers it accepts at runtime.

Normal `ResourceManager` culture fallback still applies at runtime.
To require complete translations in CI, run

```powershell
dotnet build CheckoutDemo.csproj -p:TypedXamlCheckTranslations=true -warnaserror:TX0244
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

Share prefixes in the WPF project file. MSBuild
can then discover a typed page before compiling its C# code.

~~~xml
<PropertyGroup>
  <TypedXamlGlobalXmlnsPrefixes>tx=urn:typed-xaml;vm=clr-namespace:CheckoutDemo</TypedXamlGlobalXmlnsPrefixes>
</PropertyGroup>
~~~

A selected Native page can omit the standard WPF and `x` declarations.

~~~xml
<UserControl x:Class="CheckoutDemo.CompactView" tx:Scope.DataType="vm:CheckoutViewModel">
    <TextBlock Text="{tx:Bind EditorTitle}" />
</UserControl>
~~~

Assembly attributes also work for pages already selected for compilation.
Alternatively, declare a shared model namespace once in C#.

~~~csharp
using System.Windows.Markup;

[assembly: XmlnsDefinition("http://schemas.microsoft.com/winfx/2006/xaml/presentation",
    "CheckoutDemo")]
[assembly: XmlnsPrefix("urn:typed-xaml", "tx")]
~~~

Keep a discovery signal on the page. Here `x:DataType` selects the page
and the compiler uses the assembly mappings to resolve the model and `tx`.
For `tx:Scope.DataType`, declare `xmlns:tx="urn:typed-xaml"` on the page
or use the project setting above. Assembly attributes become available
after page discovery.

~~~xml
<UserControl x:Class="CheckoutDemo.CompactView" x:DataType="CheckoutViewModel">
    <TextBlock Text="{tx:Bind EditorTitle}" />
</UserControl>
~~~

The stock XAML editor can still need explicit namespace declarations for its own completion and preview.

## Type templates, styles, and grid columns

Keep an ordinary WPF template and declare the type of the item it displays.

```xml
<DataTemplate tx:Scope.DataType="vm:CheckoutRow">
    <TextBlock Text="{tx:Bind ItemName}" />
</DataTemplate>
```

A row declaration lets supported DataGrid columns share the same type.
Keep the grid and its columns, and check the paths against the row model.

```xml
<DataGrid ItemsSource="{Binding Items}" AutoGenerateColumns="False" tx:DataGrid.RowType="vm:CheckoutRow">
    <DataGrid.Columns>
        <DataGridTextColumn Header="Item" Binding="{tx:Bind ItemName}" />
        <DataGridTextColumn Header="Quantity" Binding="{tx:Bind Quantity}" />
    </DataGrid.Columns>
</DataGrid>
```

For a typed style, declare its data type and ordinary WPF `TargetType`.
A small expression can be the condition of a normal WPF trigger.

```xml
<Style x:Key="ReadyStyle" TargetType="Border" tx:Scope.DataType="vm:CheckoutViewModel">
    <Style.Triggers>
        <DataTrigger Binding='{tx:Expression Code="ItemCount > 0"}' Value="True">
            <Setter Property="BorderThickness" Value="2" />
        </DataTrigger>
    </Style.Triggers>
</Style>
```

Opt a standalone resource dictionary in with its own `TypedXamlCompile` item.
The [package smoke sample](../tests/NativePackageSmoke) has larger examples
with templates, dictionary styles, and triggers.

## Bind to a dependency property on the DataContext

A Native view can bind directly to dependency properties
on its inherited `DataContext`. For example, if a file picker supplies itself as
the editor's data context and registers `SelectedFile` as a dependency property, the editor can use this binding.

~~~xml
<TextBox tx:Scope.DataType="local:FilePicker"
         Text="{tx:Bind SelectedFile, UpdateSourceTrigger=PropertyChanged}" />
~~~

WPF observes `SelectedFile` and writes edits back through the dependency property.
`tx:Scope.DataType` tells the compiler which type to check. The view still supplies the
data context at runtime. Dotted paths such as `Selection.SelectedFile` also work
when each member is a registered dependency property. Use ordinary `{Binding}`
for a runtime-only path that the compiler cannot verify.

## Bind to a named element or ancestor

Use `#Name.Property` to read another control in the same namescope.
The compiler checks the path against that control's type. This also works
without a typed `DataContext`. Use `RelativeSource` for the target itself
or a WPF ancestor.

```xml
<StackPanel Tag="Checkout details">
    <TextBox x:Name="Editor" />
    <TextBlock Text="{tx:Bind #Editor.Text}" />
    <TextBlock Text="{tx:Bind Tag, RelativeSource={RelativeSource FindAncestor, AncestorType={x:Type StackPanel}}}" />
</StackPanel>
```

The first binding is equivalent to `{tx:Bind Text, ElementName=Editor}`.
With implicit extensions enabled, `{Bind #Editor.Text}` works too. You can
follow a longer path such as `{tx:Bind #Editor.Text.Length}` or use
`{tx:Bind #Editor.Text, Mode=TwoWay}` on an editable target.

Use one unconditional `x:Name` or runtime `Name` in the page namescope.
The compiler applies the same checks as `ElementName`, including when the
named source appears later in the page. Omit other source options.
When you bind to a child of a `UserControl`, put the binding on an element
inside its content, as in the example above. A binding on the `UserControl`
itself can look in the host's namescope and fail to find that child.

In the Visual Studio extension, type `#` to list names and `.` to list properties.
Go to Definition on the name opens its XAML declaration. Source properties
participate in Go to Definition and typed rename previews.

With [direct bindings](Upgrade3.md#1-opt-in-direct-bindings) enabled on a
typed page, the first display above can read `Text` or `Text.Length` directly.
Use sibling WPF `TextBox` and `TextBlock` controls in a panel, with only
standard panels between them and the page root. This applies to simple
one-way display bindings without formatting, fallback or validation options.
A named editor with a XAML `TextChanged` handler keeps WPF lookup to preserve
the order of updates. TX0241 reports `[change-handler]` for that case.
Templates, two-way named edits and relative sources also keep WPF lookup.

The generated code checks the registered names on initialization, load,
view model changes and routed text changes. Registering a replacement alone
does not raise a change event. Use ordinary `Binding` if the editor moves
outside the page or a text handler needs to read the display during the edit.

Use `tx:TemplateBind` for a checked templated-parent path. Use ordinary
`Binding` for `PreviousData`, style setters,
and named sources across independent namescopes. If a nested control
creates its own namescope at runtime, WPF can resolve an internal name
before the page's name.

## Bind to an indexed item

In a `{tx:Bind}` path, use one nonnegative integer or one double-quoted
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

## Debounce a text edit

```xml
<TextBox Text="{tx:Bind SearchQuery, Mode=TwoWay, Debounce=250}" />
```

Native compiles `Debounce` to WPF's `UpdateSourceTrigger=PropertyChanged` and
`Delay` in milliseconds. After typing pauses, WPF sends the latest text to the
view model. With `Mode=Default`, the target property still decides whether the
binding writes back. Use a nonnegative integer. An explicit
`UpdateSourceTrigger=PropertyChanged` is allowed. For another update trigger,
use the ordinary binding options. Set `Delay` on the parent `MultiBinding`
when its combined value needs a delay.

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

Object-form `tx:Bind` children also accept literal `BindingGroupName`,
`ConverterCulture`, `FallbackValue`, `StringFormat`, and `TargetNullValue`
attributes. Use the WPF `{}` escape for a literal value that starts with a
brace, for example `StringFormat="{}{0:D3}"`. When a `PriorityBinding` or
`MultiBinding` is assigned directly to a known dependency property, Native
checks its typed children's `FallbackValue` and `TargetNullValue` against
that property. WPF still controls how each collection uses the child's options.

See [editable DataGrid columns](WpfCompatibility.md#editable-datagrid-columns) for sorting, converters, and clipboard bindings.

On supported scopes, expressions can also read a named element alongside
the view model. This lets a small condition replace a compound trigger.
Here, `ItemCount` comes from the view model and `Element.IsEnabled` comes
from the control named `Editor`.

```xml
<TextBlock Text="No editable items"
           Visibility="{tx:Visible 'ItemCount is 0 &amp;&amp; !Element.IsEnabled', ElementName=Editor, FallbackValue=Collapsed}" />
```

## When a binding fails

- If no typed paths are checked, confirm the page declares `xmlns:tx="urn:typed-xaml"`
  or select it explicitly with `TypedXamlCompile="true"`. Remove any conflicting
  `TypedXamlCompile="false"` override.
- For a [build error](Diagnostics.md#tx0215), check the member on the
  declared model, template item or named control.
- For a blank label at runtime, check that `DataContext` holds the expected
  instance. [Runtime binding traces](Diagnostics.md#runtime-binding-traces)
  can help identify the failing path.
- Rebuild after editing a typed binding path or inline expression. Ordinary
  layout edits can apply through XAML Hot Reload. See the
  [editor and Hot Reload matrix](NativeDevelopment.md#editor-and-hot-reload-coverage).

<a id="use-the-development-build"></a>

## Native XAML syntax

Install [TypedXaml.Wpf](Quickstart.md) and declare `xmlns:tx="urn:typed-xaml"` in the view.
The following features use Native preparation.

### Shorten Grid layout

~~~xml
<Grid tx:Grid.Rows="Auto,*" tx:Grid.Columns="200,*"
      tx:Grid.RowSpacing="8" tx:Grid.ColumnSpacing="12">
    <TextBlock tx:Grid.Cell="0,0" Text="Equipment" />
    <TextBox tx:Grid.Cell="0,1" />
    <Border tx:Grid.Cell="1,0,1,2" />
</Grid>
~~~

Visual Studio 2026 recognizes these attached properties.
Build to apply the layout. Native expands the attributes into
standard WPF row and column definitions and child placement properties.

Use `Auto`, pixel lengths or star lengths for rows and columns. On a direct
Grid child, `tx:Grid.Cell` takes `row,column` or `row,column,rowSpan,columnSpan`.
Indices start at zero and spans must be positive. You can mix compact and
stock syntax, as long as each property is set once. The shorter
`RowDefinitions`, `ColumnDefinitions` and `tx:Grid` aliases still work at build time.

Grids accept a fixed, nonnegative gap on either axis.
Use a number in WPF units or a length such as `8px` or `6pt`. The compiler
inserts a fixed definition between adjacent rows or columns. It keeps the
outer edges and child margins intact. Spans include the gaps they cross.
This also works with ordinary WPF definition elements.

Use literal child positions on the spaced axis. For example, authored
`Grid.Row="1"` becomes row 2 at runtime because row 1 is the spacer.
Code, styles, triggers and `Grid.GetRow` see these physical indices.
For dynamic placement, style-set positions or a `GridSplitter` resizing
that axis, use explicit WPF definitions instead. See [TX0218](Diagnostics.md#tx0218).

### Build a responsive form

Set a minimum column width to let the Grid fit as many
equal columns as the space allows. This [Checkout example](../samples/EquipmentCheckout/Verification/CheckoutProductivityProbe.xaml)
uses two columns at 532 units (260 + 12 + 260) and one below that width.

~~~xml
<StackPanel>
    <Grid x:Name="Editor" MinColumnWidth="260" Spacing="12"
          LiveEditing="True" LabelPosition="Left">
        <ComboBox Label="_Equipment" Required="True" ItemsSource="{Bind Equipment}" />
        <DatePicker Label="_Return date" SelectedDate="{Bind ReturnDate}" />
        <TextBox Label="_Quantity" ShowValidation="True"
                 Text="{Bind Quantity, ValidatesOnExceptions=True}" />
    </Grid>
    <ItemsControl ValidationSummary="Editor" />
    <Button Content="Review first error" FocusFirstError="Editor" />
</StackPanel>
~~~

Use `MinColumnWidth` with a fixed set of children in declaration order. The
Grid owns its tracks and cell positions. Omit explicit dimensions for the
tracks, spans, splitters and `StackBelow`. If only one column fits, it can
shrink below the minimum. To specify proportions instead, this
compact form uses a two-column Grid until
its own width falls below 440 device-independent pixels. Try the
[Checkout verification view](../samples/EquipmentCheckout/Verification/CheckoutFormProbe.xaml).

~~~xml
<StackPanel>
    <Grid x:Name="Editor" Columns="2*,*" Spacing="12" StackBelow="440" LiveEditing="True">
        <TextBox Label="_Equipment" Text="{Bind Equipment}" />
        <TextBox Label="_Quantity" ShowValidation="True"
                 Text="{Bind Quantity, ValidatesOnExceptions=True}" />
    </Grid>
    <Button Content="Save" Command="{Bind SaveCommand}" Shortcut="Ctrl+S" ShowShortcut="True"
            IsEnabled="{tx:Not HasError(Editor)}" />
</StackPanel>
~~~

In a view with explicit namespaces, use these attached properties with
`xmlns:tx="urn:typed-xaml"` and write `{tx:Bind ...}` for typed bindings.

| Compact | Explicit | Effect |
| --- | --- | --- |
| `Columns="2*,*"` | `tx:Grid.Columns="2*,*"` | Give the first column twice the available width of the second. |
| `AutoRows="Auto"` | `tx:Grid.AutoRows="Auto"` | Fill each row from left to right, creating Auto rows as needed. One column is the default. |
| `Spacing="12"` | `tx:Grid.Spacing="12"` | Insert a 12-unit gap between tracks on both axes. Use separate row and column spacing for different gaps. |
| `StackBelow="440"` | `tx:Grid.StackBelow="440"` | Enable automatic placement and switch to one column below this width. Requires at least two declared columns. |
| `Label="_Quantity"` | `tx:TextBox.Label="_Quantity"` | Create a WPF Label targeting the original TextBox. A literal or a WPF resource supplies the content. |
| `ShowValidation="True"` | `tx:TextBox.ShowValidation="True"` | Display the first WPF validation error while the field is invalid. |
| `Shortcut="Ctrl+S"` | `tx:Button.Shortcut="Ctrl+S"` | Invoke the enabled, visible button's command with its current parameter and routed target. |
| `MinColumnWidth="260"` | `tx:Grid.MinColumnWidth="260"` | Fit columns to available width, including gaps. |
| `LabelPosition="Left"` | `tx:Grid.LabelPosition="Left"` | Share a caption width across directly labeled children. The default is `Top`. |
| `Required="True"` | `tx:TextBox.Required="True"` | Add a visible asterisk and set `AutomationProperties.IsRequiredForForm` unless explicitly set. Requires a label. |
| `LiveEditing="True"` | `tx:Grid.LiveEditing="True"` | Default typed edits to `PropertyChanged` within the Grid. Use `tx:Scope.LiveEditing` at the view root. |
| `ValidationSummary="Editor"` | `tx:Form.ValidationSummary="Editor"` | Populate an empty ItemsControl with a button for each field in error. |
| `FocusFirstError="Editor"` | `tx:Button.FocusFirstError="Editor"` | On click, bring the first available invalid input into view and request focus. |
| `ShowShortcut="True"` | `tx:Button.ShowShortcut="True"` | Use the gesture as a tooltip. Omit a local ToolTip. |

Use a class-backed view. Both an explicit `x:Class` and an inferred view class work.
For `Label`, `Required` and `ShowValidation`, match the qualified owner to
the input, for example `tx:DatePicker.Label` or `tx:ComboBox.ShowValidation`.
The model supplies validation rules. `Required` alone allows empty input.

Use an explicit `UpdateSourceTrigger` on individual bindings to override
`LiveEditing`. A nested Grid with `LiveEditing="False"` restores the WPF
default. Choose one root default, either `LiveEditing` or
`tx:Scope.DefaultUpdateSourceTrigger`.

Name a Panel, Border or GroupBox in the same namescope. The button checks
visible errors first, then looks inside collapsed expanders and inactive tabs
with explicit content. It opens nested containers to focus the invalid
input and skips hidden or disabled fields. It does not create editors from data templates on other tabs.

The button can also target a named [Controls Form](Forms.md) directly.
In that case it calls the form's `FocusFirstError()` method, which uses the
form's field errors and pending editor input.

The summary owns its items and displays the first message
per invalid field in visual order. Tab goes directly to error links and skips
the empty list by default. Selecting an entry requests focus on
that field. Keep the summary outside the input area and omit item templates
and `ItemsSource`. Use `HasError(Editor)` to guard Save independently.

Use a fixed set of direct children for automatic placement. Omit explicit
rows, cell positions, spans and splitters. During resizing the same controls
keep their bindings and input. The original track definitions return at the
threshold. Give the Grid a constrained width so it can cross the threshold.

A label or validation message wraps the field in a vertical StackPanel.
Left labels use a Grid with a separate caption column.
Its literal margin and Grid placement move to the panel. A bound margin stays
on the input so its binding keeps the original context. The name still identifies
the original input. Account for the extra parents when using ancestor bindings.
Use a binding that reports validation errors. The message follows the
binding's update trigger and does not add validation rules.

Set a literal key gesture such as `Ctrl+S` or `F5` on a button with an explicit
`Command`. Choose a unique gesture within the window. Handled keys and key
repeats are ignored. This executes the command directly and does not raise
`Click`. The shortcut detaches on unload. A shortcut does not move keyboard
focus. Use `UpdateSourceTrigger=PropertyChanged` on fields the command needs
to read immediately, and notify when a bound command parameter changes.
Use a non-modifier key as the final key in a gesture.

[TX0237](Diagnostics.md#tx0237) warns when two buttons in one view share a
gesture. Static placement, labels, inline messages and shortcut tooltips
expand to WPF markup. Responsive sizing, shortcuts and error navigation add
behavior code only to the views that use them. No additional runtime
assembly is required.

### Add spacing between StackPanel children

~~~xml
<StackPanel Orientation="Horizontal" tx:StackPanel.Spacing="8">
    <TextBlock Text="Equipment" />
    <TextBox Width="160" />
    <Button Content="Search" />
</StackPanel>
~~~

<details>
<summary>Equivalent stock WPF</summary>

~~~xml
<StackPanel Orientation="Horizontal">
    <TextBlock Text="Equipment" />
    <TextBox Width="160" Margin="8,0,0,0" />
    <Button Content="Search" Margin="8,0,0,0" />
</StackPanel>
~~~

</details>

Native adds a local WPF margin before each participating child after the first.
Horizontal panels add to the left margin and vertical panels add to the top.
Use a finite, nonnegative length. A number without a unit is in device-independent
units, and WPF's px, in, cm, and pt suffixes are also accepted.
An authored numeric margin keeps its other sides, and a child declared with
`Visibility="Collapsed"` takes no space. A zero gap leaves existing margins alone.

The rewrite uses the authored child list and literal orientation, with vertical
as the default. Set `Orientation` explicitly when a style changes it.
The generated local margins take precedence over style margins. Use an explicit
numeric margin if the gap should add to an existing margin. Use ordinary WPF
margins for positions that depend on a binding or resource. Children added by
code and visibility changed at runtime follow normal WPF layout with those fixed
margins. Use ordinary WPF margins if markup compatibility wrappers decide which
children participate.

Use `tx:StackPanel.Spacing` when you want Visual Studio XAML Hot Reload for
ordinary child layout edits inside the panel. The stock schema recognizes
that spelling. Rebuild to apply a change to the spacing value itself.

### Connect a label to its input

Use a literal name on a WPF `Label`. A misspelled
name fails the build, even when the input appears later in the view.

~~~xml
<Label Content="_Equipment" tx:Label.For="EquipmentField" />
<TextBox x:Name="EquipmentField" Text="{tx:Bind Draft.Equipment}" />
~~~

This produces `Target="{Binding ElementName=EquipmentField}"`. WPF handles
the access key. The target must be a UI element in the same class-backed
view and namescope. Use WPF's `Target` directly inside a template.

### Make form text read-only

Set a shared editing policy on a container.
The user can still select and copy text. A local value wins.

~~~xml
<StackPanel tx:Form.IsTextReadOnly="{tx:Not CanEdit}">
    <TextBox Text="{tx:Bind Draft.Equipment}" />
    <TextBox Text="{tx:Bind Notes}" IsReadOnly="False" />
</StackPanel>
~~~

Use `True`, `False` or a typed Boolean such as a notifying `CanEdit`
property. This uses the inherited WPF `TextBoxBase.IsReadOnly` property
for text boxes and rich text boxes. Checkboxes, DataGrid editing and
commands have separate policies. Set their own `IsEnabled`, `IsReadOnly`
or `CanExecute` as appropriate.

### Show a placeholder and an empty list

Give a search field a hint and a list its own
empty state. Keep a visible label or accessible name for the input.

~~~xml
<Grid tx:Grid.Rows="Auto,*" tx:Grid.RowSpacing="8">
    <Grid.Resources>
        <DataTemplate x:Key="Empty">
            <TextBlock Text="No equipment found" />
        </DataTemplate>
    </Grid.Resources>
    <TextBox AutomationProperties.Name="Search equipment"
             tx:TextBox.Placeholder="Search by name or asset number"
             tx:TextBox.SelectAllOnFocus="True"
             Text="{tx:Bind Query, UpdateSourceTrigger=PropertyChanged}" />
    <ListBox Grid.Row="1" MinHeight="80" ItemsSource="{tx:Bind Results}"
             tx:Items.EmptyTemplate="{StaticResource Empty}" />
</Grid>
~~~

The placeholder appears while `Text` is empty. It never enters the text
binding. `SelectAllOnFocus` selects the current text when keyboard focus
enters the field. Each option works independently.

`EmptyTemplate` follows `ItemsControl.HasItems` and receives the control's
data context. Reference a `DataTemplate` with `StaticResource` or
`DynamicResource`. The existing list, selection and item template stay in place.

For a single message, replace `tx:Items.EmptyTemplate`
with `tx:Items.EmptyText`. Supply literal text or a string resource
(`StaticResource` or `DynamicResource`). Choose one empty state per control.

~~~xml
<ListBox ItemsSource="{tx:Bind Results}" MinHeight="80"
         tx:Items.EmptyText="No equipment found" />
~~~

With `TypedXamlImplicitProperties`, write `EmptyText="No equipment found"`
on `ItemsControl`, `ListBox`, `ListView`, `TreeView` or `DataGrid`.

The hint and empty state are display-only WPF adorners. Use a class-backed
view with an `AdornerLayer` (the default Window template provides one).
In a custom host, wrap the content in an `AdornerDecorator`. Allow space
for an empty list with a star row or `MinHeight`. For an interactive empty
state, put the buttons in the view itself.

### Search and group a collection

Use two controls over the same typed collection in a
class-backed view. In [Equipment Checkout](../samples/EquipmentCheckout/Views/LoanBrowser.xaml),
searching the grid leaves the list of returns alone.

~~~xml
<Grid Rows="Auto,*" Columns="3*,2*" Spacing="12">
    <TextBox Text="{Bind Search, UpdateSourceTrigger=PropertyChanged}"
             Placeholder="Search equipment or borrower" ClearButton="True" />
    <DataGrid Row="1" ItemsSource="{Bind Records}" IsReadOnly="True"
              Search="{Bind Search}" SearchMembers="Equipment, Borrower"
              SortBy="Equipment" Loading="{Bind IsLoading}"
              LoadingText="Loading checkouts…" EmptyText="No matching checkouts">
        <Column Bind="Equipment" Width="2*" />
        <Column Bind="Borrower" Width="*" />
        <Column Bind="QuantityLabel" AutoHeader="True" />
    </DataGrid>
    <ListBox Row="1" Column="1" ItemsSource="{Bind Records}"
             Filter="Returned" SortBy="Equipment" GroupBy="Borrower"
             DisplayMemberPath="Equipment" EmptyText="No returns" />
</Grid>
~~~

Declare a typed scope for the model that owns `Records`, `Search` and
`IsLoading`. Notify when the search string or loading flag changes.
Each WPF `ListBox`, `ListView` or `DataGrid` with a query gets its own
`CollectionViewSource`. Bind `ItemsSource` with `{tx:Bind Records}` or its
compact equivalent to a typed collection such as `ObservableCollection<Checkout>`.

| Explicit form | Effect |
| --- | --- |
| `tx:Items.Search="{tx:Bind Search}"` and `tx:Items.SearchMembers="Equipment, Borrower"` | Trim the query and look for a substring in any listed string property, ignoring case in the current culture. A blank query matches all rows. |
| `tx:Items.Filter="Returned"` | Include rows where the Boolean property is true. Search further narrows those rows. |
| `tx:Items.SortBy="Equipment, Quantity desc"` | Order by one or more keys. Each defaults to ascending. |
| `tx:Items.GroupBy="Borrower, Status"` | Group from outermost to innermost. Use WPF `GroupStyle` for headers. |
| `tx:Items.Loading="{tx:Bind IsLoading}"` | Show “Loading…” in the adorner layer, ahead of the empty state. `tx:Items.LoadingText` accepts a message or string resource. |
| `<tx:Column Bind="ItemURLPath" AutoHeader="True" />` | Display “Item URL Path”. Omit `AutoHeader` to keep “ItemURLPath”, or supply a custom `Header` instead. |

The compiler checks direct readable row properties. Collection changes
follow WPF notifications. A search during a grid edit waits for commit
or cancellation. Changing a row property alone does not guarantee live
filtering or regrouping. Opt into [live filtering, sorting and grouping](Collections25.md) on supported lists. See [selection details and conditional setters](Details25.md) to show the current row.
Use a WPF view directly for binding lists or a custom predicate. The compiler
rejects query options on known views, view factories and binding lists.
If a general collection type hides one of these sources at runtime,
WPF receives it unchanged and the query options are skipped. This keeps
a shared view's filters and sort order intact.

WPF can move selection to the first remaining row when a search hides
the current one. Set
`IsSynchronizedWithCurrentItem="False"` to disable currency synchronization.

Loading also works without a query. It keeps existing rows and selection,
allows input and leaves fetching data to the app. Use an `AdornerDecorator`
if your host does not already supply an adorner layer.

### Defer thumbnail bindings

In a class-backed view, a recycled row can defer its image until the dispatcher
runs at background priority. This experimental option is useful when a
thumbnail property is expensive to read during rapid scrolling.

~~~xml
<Image Width="32" Height="32" Source="{Binding Thumbnail}" tx:Image.Phase="1" />
~~~

The compact spelling is `Phase="1"`. Use a single direct stock WPF binding
path without options. The old image clears on reuse and pending work is
cancelled on unload. The getter still runs on the UI thread. Keep I/O and
heavy decoding off that thread. See the [scroll measurements](BindingComparison.md#collections-in-24).

### Submit a search on Enter

In a class-backed view, bind `tx:TextBox.Submit` to
a method or an `ICommand` property. The command receives a null parameter.
With `{tx:Bind SearchCommand}`, a command that requires a non-nullable value
such as `IRelayCommand<int>` produces `TX0225`. Use a parameterless command
or pass the value explicitly with `{tx:Call Search(Quantity)}`.

~~~xml
<TextBox Text="{tx:Bind Equipment, Mode=TwoWay, UpdateSourceTrigger=LostFocus}"
         tx:TextBox.Submit="{tx:Call Search(), When='CanSearch'}" />
~~~

Plain Enter pushes the pending edit before checking the guard. A rejected
update, a validation error or a disabled command prevents the search.
The field consumes that Enter so the default button cannot also submit.
Held-key repeats are ignored. Modified keys, already handled input, IME
composition and multiline fields with `AcceptsReturn="True"` keep their usual
behavior. Avoid a competing Enter key binding on the same field.

With both [shorthand switches](NativeDevelopment.md#control-properties-without-the-tx-prefix)
enabled, write `Submit="{Call Search(), When='CanSearch'}"`. A WPF
`{Binding SearchCommand}` also works. Use a normal `KeyBinding` when you
already update on every keystroke and just need a keyboard shortcut.

### Share a selection between a list and a grid

Keep the selected rows in a mutable, notifying
collection on your view model. Both controls can share one instance.

~~~csharp
public ObservableCollection<Loan> SelectedLoans { get; } = new();
~~~

~~~xml
<StackPanel>
    <ListBox SelectionMode="Multiple" ItemsSource="{tx:Bind Results}"
             tx:ListBox.SelectedItems="{tx:Bind SelectedLoans}" />
    <DataGrid SelectionMode="Extended" SelectionUnit="FullRow"
              ItemsSource="{tx:Bind Results}"
              tx:DataGrid.SelectedItems="{tx:Bind SelectedLoans}" />
</StackPanel>
~~~

- Add or remove rows in `SelectedLoans` to update the controls. Selecting
  rows updates that collection in place. A setter and `Mode=TwoWay` are
  optional. Raise `PropertyChanged` if you replace the collection.
- Use a separate collection of the actual rows on the UI thread. Keep
  `ListBox` in `Multiple` or `Extended` mode and `DataGrid` in `Extended`
  mode with `FullRow`. Switching into single or cell selection at runtime
  is unsupported.
- With implicit properties enabled, use
  `SelectedItems="{Bind SelectedLoans}"` on a stock ListBox or DataGrid.
  Use the attached form on derived controls or with ordinary WPF bindings.
- Use a direct `tx:Bind` path for compile-time checks. If the selected
  collection cannot hold the rows from `ItemsSource` or `tx:DataGrid.RowType`,
  the compiler reports `TX0218`. With ordinary `{Binding}`, WPF resolves
  the path at runtime. Fixed-size, read-only or
  non-notifying collections cannot synchronize.

Compare the [typed search](../samples/EquipmentCheckout/Verification/CompiledLoanSearchProbe.xaml)
with [stock WPF](../samples/EquipmentCheckout/Verification/StockLoanSearchProbe.xaml)
and the [selection transfers and keyboard checks](../samples/EquipmentCheckout/Verification/CheckoutLoanSearchSmoke.cs).

### Select a tree item and follow a log

```xml
<TreeView ItemsSource="{tx:Bind Locations}"
          tx:TreeView.SelectedItem="{tx:Bind CurrentLocation}" />

<ScrollViewer Height="140" tx:ScrollViewer.AutoScroll="True">
    <ItemsControl ItemsSource="{tx:Bind History}" />
</ScrollViewer>
```

Use these attached properties in a class-backed view.
With `TypedXamlImplicitProperties`, you can write `AutoScroll="True"`.
Keep the full `tx:TreeView.SelectedItem` name because WPF's own
`TreeView.SelectedItem` stays read-only. The attached property defaults to
two-way binding and accepts a direct `tx:Bind` path or a WPF `Binding`.
A scoped `DefaultBindMode` also applies to the typed path.
`OneWayToSource` is unsupported. Use a writable, nullable property that can
hold every selectable node. Assign a node
already in the tree to reveal it, or `null` to deselect. Removing the selected
node lets WPF choose the replacement and reports that selection to the model.

The helper looks for visible nodes first. It can temporarily expand branches
to locate a descendant, restoring branches outside the selected path. Use it
with loaded, nonvirtualized data and a normal `HierarchicalDataTemplate`.
It does not fetch missing nodes or wait for lazy loading.

`AutoScroll` follows vertical growth while the reader is at the end. Scroll up
to pause and back to the bottom to resume. Give the viewer a finite height so
its content can overflow. See the [Checkout example](../samples/EquipmentCheckout/Verification/CompiledTreeNavigationProbe.xaml).

### Search a ComboBox, copy text and restore a window

In a class-backed view, let a user search by
part of an equipment name and copy the selected item's serial number.

~~~xml
<Window x:Class="Checkout.Receipt"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:tx="urn:typed-xaml"
        tx:Window.RememberPlacement="True">
    <StackPanel Margin="16">
        <ComboBox x:Name="Picker" ItemsSource="{Binding Equipment}"
                  DisplayMemberPath="Name" tx:ComboBox.Searchable="True" />
        <TextBlock Text="{Binding SelectedItem.Serial, ElementName=Picker}"
                   tx:TextBlock.Selectable="True" />
    </StackPanel>
</Window>
~~~

With [implicit properties](NativeDevelopment.md#control-properties-without-the-tx-prefix)
enabled, use `Searchable`, `Selectable` and `RememberPlacement` on the same controls.

- **Search.** Use an editable WPF template with `PART_EditableTextBox`. Typing
  filters the visible items locally by case-insensitive substring. The label
  comes from `TextSearch.TextPath`, then `DisplayMemberPath` (simple or dotted
  properties), otherwise `ToString()`. A sibling control retains its own list.
  Clearing the query, choosing a match or closing the dropdown restores the
  source. As with WPF filtering, a selection can clear when it disappears.
  Use an in-memory list with a direct, OneWay or OneTime source. The helper
  skips writable, multi and priority source bindings. Leave `IsEditable` and
  `IsTextSearchEnabled` unset or supply true and false respectively.
- **Selection.** Drag over plain text or focus it and press Ctrl+A, then
  Ctrl+C. Shift with Left, Right, Home or End extends the selection. Escape,
  leaving the control or a new text value clears it. Use a standard WPF
  adorner layer for highlighting. The text stays bound to the model.
- **Window placement.** After a successful close, the next instance of
  the same window class restores its normal bounds and maximized state.
  Minimized windows reopen normally. Positions are constrained to a connected
  monitor's work area. Exact placement across displays with different scaling
  is best effort. Bound size, position and state properties keep their bindings.
  Settings live under `%LOCALAPPDATA%\TypedXaml\<entry assembly>` by default.
  To choose a folder, set `AppContext.SetData("TypedXaml.WindowPlacementDirectory", absolutePath)`
  before opening the window. Missing or invalid settings keep the XAML defaults.

See Checkout's [search comparison](../samples/EquipmentCheckout/Verification/CompiledSearchProbe.xaml)
and [receipt](../samples/EquipmentCheckout/Verification/CompiledReceiptProbe.xaml).

### Clear a field and reveal trimmed text

In a class-backed view, let the user clear a query
and read a description that does not fit.

~~~xml
<StackPanel>
    <TextBox Text="{tx:Bind Equipment, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"
             tx:TextBox.ClearButton="True" />
    <TextBlock Text="{tx:Bind Description}" TextTrimming="CharacterEllipsis"
               tx:TextBlock.AutoToolTip="True" />
</StackPanel>
~~~

- The clear button appears on a nonempty, editable field. It keeps the
  existing text binding and its update policy. It has the accessible name
  **Clear text** and stays out of the tab order. Keep a label for the field.
- As with placeholders, the button needs an `AdornerLayer`. The helper reserves
  20 device-independent pixels on the template's `PART_ContentHost`. Custom
  templates that bind, animate or coerce its margin should leave room themselves.
- Use `AutoToolTip` with plain, single-line text, `NoWrap` and ellipsis trimming.
  The helper measures the text against the available width. Explicit tooltips,
  including styles and bindings that return null, take priority.

### Reveal and open rows

A double-click passes the item under the pointer to
the view model. `Item` can differ from `SelectedItem`, especially in a list
where several rows are selected.

~~~xml
<ListBox ItemsSource="{tx:Bind Results}" SelectionMode="Extended"
         tx:ListBox.ScrollToSelection="True"
         tx:ListBox.DoubleClick="{tx:Call Open(Item)}" />

<DataGrid ItemsSource="{tx:Bind Results}"
          tx:DataGrid.RowDoubleClick="{tx:Call Edit(Item.Title), When='Item.CanEdit'}" />
~~~

- The compiler infers the item type from `ItemsSource`. For a dynamic grid,
  declare `tx:DataGrid.RowType`. The method belongs to the view model. The
  guard runs on the clicked item and leaves the rest of the control enabled.
- For an existing command, use `tx:ListBox.DoubleClick="{tx:Bind OpenCommand}"`
  or a normal `{Binding OpenCommand}`. The clicked item is the command parameter.
  Headers, empty space, secondary clicks and editing rows are ignored.
  Keep a keyboard-accessible route such as an Open button.
- `ScrollToSelection` asks WPF to bring the latest selection into view, including
  a virtualized item. With multiple selections, adding a row reveals that row
  and removing a row leaves the viewport alone.

Compare the [stock Checkout controls](../samples/EquipmentCheckout/Verification/StockLoanActionsProbe.xaml)
with [the typed view](../samples/EquipmentCheckout/Verification/CompiledLoanActionsProbe.xaml).
With [both shorthand switches](NativeDevelopment.md#control-properties-without-the-tx-prefix)
enabled, the list can be written as follows.

~~~xml
<ListBox ItemsSource="{Bind Results}" ScrollToSelection="True"
         DoubleClick="{Call Open(Item)}" />
~~~

### Load a view section when it is needed

Inside a class-backed Native view, use a stock `ContentControl` with its own
inline template. Bind its load guard to one Boolean property on the view model.

~~~xml
<ContentControl Grid.Row="1" tx:ContentControl.Load="{tx:Bind ShowDetails}">
    <ContentControl.Template>
        <ControlTemplate TargetType="ContentControl"
                         tx:Scope.DataType="vm:CheckoutViewModel">
            <TextBlock Text="{tx:Bind Details}" />
        </ControlTemplate>
    </ContentControl.Template>
</ContentControl>
~~~

The host stays in its original layout slot. When the flag becomes true,
WPF applies the template using the host's current data context. When it
becomes false, WPF collapses the host and removes the template content.
Turning the flag on again creates a fresh subtree. Keep state that should
survive this in the view model.

The host owns the inline template, visibility, and style. This includes
implicit styles that would otherwise apply to the host. Names declared in
the template belong to its template namescope. On this `ContentControl`,
`tx:Load` is shorthand for `tx:ContentControl.Load`. Both accept
[Boolean expressions](ControlFlow.md#create-a-subtree-only-when-needed)
such as `{= HasSelection &amp;&amp; !IsBusy}`.

### Bind a Boolean without a converter

You can use an ordinary typed Boolean binding on a
`Visibility` property. `true` shows the element and `false` collapses it.

~~~xml
<Border Visibility="{tx:Bind HasSelection}" />
~~~

Use `tx:Visible` when you need a condition or want `Hidden` to reserve layout space.

~~~xml
<Button Content="Save" IsEnabled="{tx:Not IsBusy}" />
<TextBlock Text="Waiting" Visibility="{tx:Visible IsBusy, Hidden=True}" />
~~~

Use `Hidden=True` to keep the element's layout space when the expression is false.
Without it, a false expression collapses the element.

To read a Boolean on an ancestor's DataContext, declare that ancestor type
and its model type on the binding. The compiler checks the property path
against the ancestor's model, and WPF resolves the ancestor at runtime.

```xml
<Border Visibility="{tx:Visible CanEdit, AncestorType=ListBox, DataType=vm:CheckoutViewModel}" />
```

Use this form in class-backed Native views. `DataType` is the model type
for this visibility binding and is recognized by the WPF schema preview.
Native also accepts the older `x:DataType` spelling inside this extension.

### Format a label or choose a brush

Use `tx:Format` for labels with multiple values.
Supply one quoted pattern, positionally or with `Pattern=`. The compiler
checks the property paths and the label follows their changes.

~~~xml
<TextBlock Text="{tx:Format 'Showing {VisibleCount} of {TotalCount} items'}" />
<TextBlock Text="{tx:Format '{Draft.Equipment} (quantity {Draft.Quantity:D2})'}" />
~~~

Use `{{` and `}}` for literal braces. Add `FallbackValue` if a path may be
unavailable. For translated patterns, see [localized labels](#format-localized-labels).

Use a C# interpolated string inside `tx:Expression`. An expression
can also choose a brush from an enum in the view's C# namespace.

~~~xml
<TextBlock Text="{tx:Expression Code='$&quot;Showing {VisibleCount} of {TotalCount} items&quot;'}" />
<Border Background='{tx:Expression Code="Status switch { LoanStatus.Overdue => Brushes.IndianRed, _ => Brushes.Transparent }"}' />
~~~

If no switch arm matches, the binding uses its explicit `FallbackValue` and
reports `TX0401` in WPF's binding trace. A matching arm that returns null still
uses the configured `TargetNullValue`.

### Use named controls in an expression

~~~xml
<StackPanel>
    <TextBox x:Name="SearchBox" />
    <Button Content="Search" IsEnabled='{tx:Expression Code="SearchBox.Text.Length > 0 &amp;&amp; !IsBusy"}' />
</StackPanel>
~~~

Use a typed, class-backed Native view with `tx:Scope.DataType`. Each control name
must resolve to one unconditional object in the view's WPF namescope.
Expressions can watch several controls and model properties together.
A model member with the same name takes precedence. Use the explicit
`ElementName` option and `Element` operand to select the control in that case.

### Match properties in an expression

~~~xml
<TextBlock Text="{tx:Expression Code='Item is { IsOverdue: true, DaysLate: > 7 } ? &quot;Follow up&quot; : &quot;&quot;'}" />
<Border Visibility="{tx:Visible 'Item is { Schedule.DaysLate: > 7 }'}" />
~~~

The expression follows changes to each matched property through normal WPF
notifications. Nested and dotted patterns also follow replacement of their
receivers. Property patterns work in `is` expressions and switch arms. A
matched property must be readable on the declared receiver type. Positional
patterns, list patterns, and variable captures report `TX0201`.

### React to changes in a collection count

~~~xml
<TextBlock Text="{tx:Expression Code='Items?.Count > 0 ? &quot;Items ready&quot; : &quot;No items&quot;'}" />
~~~

A collection's `Count` participates in expression updates from both
`PropertyChanged` and `CollectionChanged`. This also works when the model
declares a read-only collection interface and supplies a notifying instance.
A collection replacement moves the observer to the new instance.

### Compare an enum by member name

~~~xml
<TextBlock Text="{tx:Expression Code='Status == Overdue ? &quot;Overdue&quot; : &quot;On time&quot;'}" />
<Border Visibility="{tx:Visible 'Status == Overdue'}" />
~~~

For `==` and `!=`, a direct enum or nullable enum property supplies the
enum type for a bare member on the other side. If the model declares a
member with that name, use the qualified enum name to select the constant.
With a nullable property, `null == Overdue` evaluates to false.

### Use the template's item type

~~~xml
<DataTemplate DataType="{x:Type vm:CheckoutRow}">
    <TextBlock Text="{tx:Bind Equipment}" />
</DataTemplate>
~~~

Typed XAML reads the item type from WPF's `DataType` declaration. WPF still
uses that declaration to select the template by type. An explicit `tx:Scope.DataType`
takes precedence when both declarations are present.

### Share a typed template across views

Use one `DataTemplate` to display a checkout
in a list and again in the details pane. The two views share the layout
and type declaration. Each rendered copy gets its own data context.

For example, save this as `CheckoutRow.xaml`. The checkout records here
are immutable, so the dictionary declares `OneTime` once for all four fields.

~~~xml
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:tx="urn:typed-xaml"
                    xmlns:data="clr-namespace:EquipmentCheckout.Data"
                    tx:Scope.DefaultBindMode="OneTime">
    <DataTemplate x:Key="CheckoutRow" DataType="{x:Type data:Checkout}">
        <Grid tx:Grid.Columns="*,Auto">
            <StackPanel>
                <TextBlock Text="{tx:Bind Equipment}" FontWeight="SemiBold" />
                <TextBlock Text="{tx:Bind Borrower}" />
            </StackPanel>
            <StackPanel Grid.Column="1">
                <TextBlock Text="{tx:Bind Status}" />
                <TextBlock Text="{tx:Bind QuantityLabel}" />
            </StackPanel>
        </Grid>
    </DataTemplate>
</ResourceDictionary>
~~~

Bring the dictionary into scope in each view, or merge it once in application
resources. When a view already has resources, add it to `MergedDictionaries`.

~~~xml
<UserControl.Resources>
    <ResourceDictionary Source="CheckoutRow.xaml" />
</UserControl.Resources>
~~~

Use the same key in two typed views. WPF reads the template once per
dictionary instance and creates separate visual trees for each use.

~~~xml
<!-- CheckoutListView.xaml -->
<ListBox ItemsSource="{tx:Bind Checkouts}" ItemTemplate="{StaticResource CheckoutRow}" />

<!-- CheckoutDetailView.xaml -->
<ContentControl Content="{tx:Bind Selection}" ContentTemplate="{StaticResource CheckoutRow}" />
~~~

The compiler checks the field names in the dictionary. It also reports
[TX0234](Diagnostics.md#tx0234) on a named template reference when it can
prove that the supplied model and template type are incompatible. Use a
literal key with `StaticResource` or `tx:Resource` for this check.

Reuse the same template in a bound header or a grid column.
Here both `Selection` and each row in `Checkouts` must be compatible with
`CheckoutRow`. The compiler can also check `CellEditingTemplate` and a
`GridViewColumn.CellTemplate` when it knows the item type.

~~~xml
<GroupBox Header="{tx:Bind Selection}" HeaderTemplate="{StaticResource CheckoutRow}">
    <DataGrid ItemsSource="{tx:Bind Checkouts}" AutoGenerateColumns="False">
        <DataGrid.Columns>
            <DataGridTemplateColumn Header="Loan" CellTemplate="{StaticResource CheckoutRow}" />
        </DataGrid.Columns>
    </DataGrid>
</GroupBox>
~~~

**One layout for every checkout?** Omit `x:Key` on the template and both
template references. WPF selects the implicit template by runtime type.
With [short bindings](#omit-the-prefix-on-bind-call-and-visible) enabled,
the consumers reduce to these two lines.

~~~xml
<ListBox ItemsSource="{Bind Checkouts}" />
<ContentControl Content="{Bind Selection}" />
~~~

The compiler still checks the template body. WPF chooses the template at
runtime, so there is no explicit consumer reference to validate. A new
selection or recycled row refreshes `OneTime` reads when the data context
changes. For editable rows, use a notifying model and `OneWay` on the fields
that should stay live. A binding's own `Mode` takes precedence.

Use a style for shared property values on an existing control. Use a
`UserControl` when the component needs its own properties, events or
code-behind. This row only displays a model, so the template needs no C# class.
[See the runnable Checkout comparison](../samples/EquipmentCheckout/README.md#reuse-the-checkout-row).

### Generate properties and defer content

See [dependency properties, attached properties and view registration](Components.md)
and [deferred content, If, For and inferred BindBack mode](ControlFlow.md).

### Write a compact DataGrid

The [compact preset](NativeDevelopment.md#compact-project-preset) lets you use
a short project model name and omit WPF namespace declarations. This
[Checkout view](../samples/EquipmentCheckout/Verification/CompactInventoryProbe.xaml)
uses typed, read-only columns.

~~~xml
<UserControl x:Class="EquipmentCheckout.Verification.CompactInventoryProbe"
             DataType="InventoryModel">
    <DataGrid ItemsSource="{Bind Rows}" Virtualize="True">
        <Column Header="Equipment" Bind="Label" Width="2*" />
        <Column Header="Borrower" Bind="Borrower.Name" Width="2*" />
        <Column Bind="Returned" Width="*" />
    </DataGrid>
</UserControl>
~~~

The compiler checks each path against the row type, emits a native text or
checkbox column and sets its sort path. A missing header defaults to the
last member name. Set `Width`, `MinWidth` or `MaxWidth` on individual columns.
Omit `AutoGenerateColumns` or set it to `False`. For custom templates or
a mix of native and compact columns, put all columns inside `DataGrid.Columns`.
Use `tx:Column` without enabling shorthand. For display, a plain record uses
`OneTime`. On a notifying row, use notifying receivers throughout a nested path.

### Edit compact columns

In v3, set `Editable="True"` on each column users can change. Plain columns
stay read-only. This [Checkout grid](../samples/EquipmentCheckout/Verification/GridStressLight.xaml)
uses both `Column` (compact syntax) and `tx:Column` (explicit syntax).

~~~xml
<DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
    <Column Bind="Equipment" />
    <Column Bind="Borrower" Editable="True" />
    <tx:Column Bind="Quantity" Editable="True" />
    <Column Bind="Returned" Editable="True" />
</DataGrid>
~~~

For strings and numbers, WPF displays a `TextBlock` and creates a `TextBox`
only while editing. A `bool` uses a native checkbox and a `bool?` uses a
three-state checkbox. Supported numbers include integer types from 8 to 64
bits, `float`, `double`, `decimal` and their nullable forms.

Bind a row property with a public getter and a public, non-init setter.
A nested path can reach the property through reference types.
The compiler checks the property and lets WPF choose the binding direction
for text cells. The display reads the value and the editor can write it back.
Single-line editors keep the native `TextBox` and its scrolling support but
skip building hidden scrollbars. Text edits use WPF's normal commit behavior. Conversion failures and setter
exceptions surface as validation errors. Use a custom editing template for
per-keystroke updates. The grid's own `IsReadOnly="True"` still prevents editing.

`IsReadOnly="False"` is equivalent to `Editable="True"`. Pick one literal
flag. `Format` works on read-only text and editable numbers, dates and times.
For example, `<Column Bind="Rate" Editable="True" Format="N2" />`
displays and copies two decimal places and opens the editor at full precision.
Generated single-line text is vertically centered by default.

If you type `Bind="Borower"`, press `Ctrl+.` in Visual Studio to preview
`Borrower`. The same [verified repairs](Migration.md#preview-and-verify-binding-repairs)
work with `tx:Column` and `Column`. An editable column needs a writable
property of a supported type before the repair is offered.

Compact columns also support [lookup lists and custom editing templates](Forms.md#edit-grid-cells).
For a custom converter, use a WPF column inside `DataGrid.Columns`.
The [grid editing guide](GridEditing.md) shows how the compiler infers
enum and date editors, checks nested writes and lookup choices, filters rows,
summarizes the filtered rows, displays validation errors and remembers column layouts.

#### Reduce weak-event allocations on .NET 11

A grid edit ends with WPF cleanup work on the UI thread. If allocation traces
show `WeakEventTable.Purge` dominating, try this in the **application** project
and rerun your editing and memory tests.

~~~xml
<ItemGroup Condition="'$(TargetFramework)' == 'net11.0-windows'">
    <RuntimeHostConfigurationOption Include="Switch.MS.Internal.EnableWeakEventMemoryImprovements"
                                    Value="true" />
</ItemGroup>
~~~

This is a process-wide WPF setting. It applies to native and typed views alike.
Typed XAML leaves it to the application. The [Checkout benchmark](../samples/EquipmentCheckout/README.md#replay-a-live-virtualized-datagrid)
uses it on .NET 11, which [fixes a failure during weak-event cleanup](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/whats-new/net110).
Remove the item and rebuild to restore the runtime default.

### Virtualize grouped lists

Use `tx:Items.Virtualize="True"` on a standard WPF
`ListBox`, `ListView` or `DataGrid`, or `Virtualize="True"` with implicit properties.
This enables WPF container recycling, logical scrolling and virtualization
when grouping. The grid also virtualizes rows and columns. The compiler
emits native properties without adding event handlers or runtime code.

~~~xml
<ListView ItemsSource="{tx:Bind Equipment}" tx:Items.Virtualize="True" />
~~~

Give the control a bounded viewport. An outer scroll viewer or an
unconstrained stack can make every row visible to layout. Setting the
shortcut to `False` leaves WPF defaults in place. Virtualization limits
UI containers. The full collection still lives in memory.

For a read-only grid with fixed-height rows, you can combine the shortcut
with WPF's cache setting. The [Checkout loan browser](../samples/EquipmentCheckout/Views/LoanBrowser.xaml)
uses this combination to avoid preparing extra rows outside the viewport.

~~~xml
<DataGrid ItemsSource="{tx:Bind Checkouts}" IsReadOnly="True" RowHeight="40"
          tx:Items.Virtualize="True" VirtualizingPanel.CacheLength="0" />
~~~

A smaller cache can mean more work when scrolling back to a recent row.
Measure with your own templates before changing it. Use native WPF settings
alone if you need a custom items panel or want to override the recycling
and scrolling settings above.

### Infer a row type from ItemsSource

A class-backed view can select just the columns it
needs. The order in the list is the display order.

~~~xml
<DataGrid ItemsSource="{tx:Bind Checkouts}" IsReadOnly="True"
          tx:DataGrid.Columns="Equipment,Borrower,Quantity,Returned" />
~~~

Use distinct, direct property names. The compiler infers the row type or
uses `tx:DataGrid.RowType`. It disables automatic generation and emits read-only
WPF columns with the property names as headers and sort paths. Boolean
properties get checkboxes, including three states for `bool?`. Other values
get text columns. Bindings observe `INotifyPropertyChanged` rows and use
`OneTime` for plain records. Use explicit columns for editable cells, custom
headers or nested paths. The read-only columns restrict cell edits. Set
`IsReadOnly="True"` on the grid as well to prevent WPF row deletion.

~~~xml
<DataGrid ItemsSource="{tx:Bind Rows}" AutoGenerateColumns="False">
    <DataGrid.Columns>
        <DataGridTextColumn Header="Name" Binding="{tx:Bind Equipment}" />
    </DataGrid.Columns>
</DataGrid>
~~~

A direct DataContext path to a collection with one `IEnumerable<T>` item type
lets Native infer column and inline `ItemTemplate` binding scopes. Native
requires each reference-type receiver in an ordinary `{Binding}` path to be
sealed, including the declared DataContext. WPF looks up stock binding members
on the runtime object, where a derived type can hide a property with a different
collection. Use `{tx:Bind}` when the declared path is the intended source, or
declare the row type if every runtime collection supplies that type.

If an item container style replaces `Content` or `Header`, give the inline
template the type it actually receives. For example, set
`tx:Scope.DataType="local:DetailRow"` when the container displays the item's
`Detail` property. Native asks for an explicit type when it can see an
inline style or a static style resource in the same XAML file redirect the
content, or when a container style selector can run.

For a tree or menu's inline `HierarchicalDataTemplate`, declare the type of
the header with `tx:Scope.DataType` or WPF `DataType="{x:Type ...}"`. WPF can reuse
the header template for descendants, and a container style can replace
`Header` even when children have a separate template. Use a shared interface
if every header implements it, or give each template its own row type.

A sealed `DependencyObject` can expose its rows through
a registered dependency property. For example, if `Picker.Rows` is registered as
`ObservableCollection<CheckoutRow>`, `ItemsSource="{tx:Bind Rows}"` supplies
`CheckoutRow` to an inline template or grid column. A nested path such as
`Child.Rows` works when each receiver is sealed and each property has a known
registration. Declare the row type explicitly for an unsealed receiver because
a derived instance can register a different collection under the same name.
For a custom items control that transforms its rows, declare their actual type
with `tx:Scope.DataType` on the template or `tx:DataGrid.RowType` on the grid.

A collection can also be the DataContext. If the
declared type is a sealed `CheckoutGroup : ObservableCollection<CheckoutRow>`,
`<ListBox ItemsSource="{Binding}">` gives its inline item template the
`CheckoutRow` type. The template can use `{tx:Bind Equipment}` directly.
This form supports sealed subclasses of `ObservableCollection<T>` and `List<T>`
with their inherited item access. If a collection subclass reimplements the
nongeneric enumerator, list indexer, or `ICollection.CopyTo`, declare the
displayed row type explicitly. Collection change events should describe those rows.

For collections implementing `IListSource`, WPF gets the displayed items from
`GetList()`. A sealed typed `DataTable` that inherits
the framework list implementation supplies `DataRowView` items. Use ordinary
`{Binding ColumnName}` in its row template so WPF can resolve data columns.
For custom list sources or view factories, declare the row type explicitly
when the template needs a checked binding.

A compiled DataContext path can also
infer rows through a literal indexer. For example, if each group's `Rows`
property is an `ObservableCollection<CheckoutRow>`, then
`ItemsSource="{tx:Bind Groups[0].Rows}"` gives an inline template or grid
column the `CheckoutRow` type. For an indexed stock `{Binding}`, or a
converter that can supply another collection, declare the row type explicitly.

In typed `ResourceDictionary` templates, the same inference covers direct primary
bindings on stock text, checkbox, hyperlink, and combo box columns.
Only stock WPF property elements provide `ItemsSource` or `ItemTemplate`
evidence. Ignorable wrappers in a different XML namespace stay in the markup.

A typed `ElementName` source can also
provide the row type. For example, name the owning `UserControl` with
`x:Name="Root"`, seal its code-behind class, and expose a public
`IReadOnlyList<EquipmentItem> Equipment` property on its code-behind. Native
can then check `DisplayName` against `EquipmentItem` without a type annotation
on the template or a change to the parent view model.

~~~xml
<ComboBox ItemsSource="{tx:Bind Equipment, ElementName=Root}">
    <ComboBox.ItemTemplate>
        <DataTemplate>
            <TextBlock Text="{tx:Bind DisplayName}" />
        </DataTemplate>
    </ComboBox.ItemTemplate>
</ComboBox>
~~~

The element name must resolve in the binding's WPF namescope. Inline objects
have their authored type. A named page root needs a sealed code-behind class
for inference because WPF can load its XAML into a derived instance that
hides the collection property. A subclass can also hide a property later in
a path such as `Catalog.Rows`. If all possible rows share a type, declare it on the
template, for example `<DataTemplate tx:Scope.DataType="local:EquipmentItem">`.
For unrelated row types, use WPF templates selected by `DataType` or an
ordinary binding. The same choices apply when a converter or fallback can
supply different items.

A direct `ItemsSource="{tx:Bind Rows, RelativeSource={RelativeSource Self}}"`
can infer the row type in a class-backed page when the collection path has a
stable type and the control is an inline object or a sealed `x:Class` root.

Inline `CellTemplate` and `CellEditingTemplate` on a stock `DataGridTemplateColumn`
pick up the owning grid's row type. Explicit `tx:DataGrid.RowType`, `tx:Scope.DataType`,
and WPF `DataType` declarations take precedence in their respective scopes.
Use a `DataType` attribute when WPF needs to generate an implicit dictionary
key. An inline `ContentTemplate` can also declare its WPF type in a
`DataTemplate.DataType` property element with
`<x:Type TypeName="vm:CheckoutRow" />`.

An inline `DataGrid.RowDetailsTemplate` on a stock
`DataGrid` gets the same row type. For example, when `Rows` contains
`CheckoutRow` objects, the details can bind directly to `Equipment`. If the items can be
`DataGridRow` containers themselves, or the grid is a custom class-backed
root, declare the details item type explicitly.

~~~xml
<DataGrid ItemsSource="{tx:Bind Rows}">
    <DataGrid.RowDetailsTemplate>
        <DataTemplate>
            <TextBlock Text="{tx:Bind Equipment}" />
        </DataTemplate>
    </DataGrid.RowDetailsTemplate>
</DataGrid>
~~~

A stock ListView also passes the row type to the display binding and inline
cell template of a stock GridViewColumn under its inline GridView.

~~~xml
<ListView ItemsSource="{tx:Bind Rows}">
    <ListView.View>
        <GridView>
            <GridViewColumn Header="Name" DisplayMemberBinding="{tx:Bind Equipment}" />
        </GridView>
    </ListView.View>
</ListView>
~~~

### Check a resource key and value type

~~~xml
<Border Background="{tx:Resource AccentBrush}" />
~~~

Native checks the literal key against the XAML resources it can inspect and
checks the resource's type against the target property. Editor
diagnostics underline the authored key, including XML escapes within its name.
In a stock `Style.Triggers` setter, Native uses the style's `TargetType` to
check the property. For instance, a `Color` resource used for a button
background reports `TX0227` where the setter requires a `Brush`.
For a known WPF style
applied to a control, it also checks `Style.TargetType`. For `Style.BasedOn`,
the base style's target must accept the derived style's target when both types
are known. On the stock `Control.Template` property, a known `ControlTemplate`
target must accept the control receiving it. A template targeting `Control`,
for example, can be applied to a `Button`. A template with no target type
can also be applied. The check covers a direct `Template` setter in a stock
style with a known control target. The style and template must be applicable
to some common control type. A base style can supply a template for a derived
control, and WPF can let a later setter replace an earlier template.

~~~xml
<Style TargetType="Button" x:Key="CheckoutButtonStyle">
    <Setter Property="Template" Value="{tx:Resource CheckoutButtonTemplate}" />
</Style>
~~~

~~~xml
<Button Template="{tx:Resource CheckoutButtonTemplate}" />
~~~

Application resources,
local merged dictionaries and ordinary project-reference pack dictionaries
can participate in lookup. For stock WPF project references, Native reads the
compiled BAML in the resolved reference assembly. Native checks
layout values such as `Thickness`, `CornerRadius`, and `GridLength` from a shared
theme. For example, a `Thickness` can supply `Border.Padding`. Using that key for
`Border.CornerRadius` produces `TX0227` at the assignment. Native also checks
`Style.TargetType` and `ControlTemplate.TargetType` when WPF stores the target as
a direct reference to a built-in type in the referenced BAML. Custom target
types and targets supplied by markup extensions or property elements resolve
at run time when their BAML does not provide that direct reference.

Local and referenced theme
dictionaries can mix literal string keys with WPF `ComponentResourceKey`
entries. Native checks the string key independently. Use WPF's
`StaticResource` or `DynamicResource` for the component keys. Localized or ambiguous
references, package dictionaries, and other cases with unavailable evidence
defer to WPF. When a view reads a loaded dictionary, its primary entries
take precedence over its merges. When there is no primary entry, the last
matching merge wins. A theme override keyed by
`{x:Static SystemColors.HighlightBrushKey}` can coexist with an `Accent`
string key. A control using `Background="{tx:Resource Accent}"` still gets a
build error if the visible `Accent` is a `Color` instead of a `Brush`.

Native also checks a dictionary that sets
`Source="Base.xaml"` and adds entries to `MergedDictionaries`. A key declared
directly in `Base.xaml` wins. If the key comes from one of its merges, a
later merge on the outer dictionary can override it. Each relative URI is
resolved from the file that declares it.
Dictionary paths and assembly names can contain URI-escaped spaces. For example,
`Source="/Checkout%20Themes;v2.3.4.0;component/Themes/Palette.xaml"` loads a
dictionary from the `Checkout Themes` assembly. Native
checks this lookup when the version and any public key token match the assembly
known at build time. If the identity differs, Native reports `TX0228` and
leaves assembly resolution to WPF. A `fr-FR` project reference, for example,
cannot establish the type of a resource in the neutral assembly WPF requests
for `/ThemeLibrary;component/Palette.xaml`.

A merged dictionary loaded with `Source` can
replace its entries in code. For example, its XAML might declare a `Color`
and its constructor replace it with a `Brush`. When Native cannot establish
the final entry, `{tx:Resource}` reports `TX0228` and lets WPF load the value.
A nearer dictionary with a known entry still gets its key and type checked.

When a resource inside an inline merged dictionary needs a key during
loading, it can see its own earlier entries and earlier sibling dictionaries.
The containing dictionary's inline primary entries are still being loaded.
A primary entry already loaded through its `Source` is available.
Deferred template content can resolve the same key later, after more
resources become available. If a reference inside a template reaches the
containing dictionary through an inline merge, Native reports `TX0228`
and leaves that lookup to WPF. Resources verified in a closer scope are
still checked at build time.

A local dictionary can also use
`x:Key="{x:Static local:ThemeKeys.Accent}"` where `local` maps to the project's
CLR namespace and `Accent` is a public string constant. A lookup such as
`Background="{tx:Resource Accent}"` checks the winning entry's type when the
constant's value is `"Accent"`. A key class can also live in a project your
app references directly. For example, a shared library named `Checkout.Themes`
can declare `public const string EditorPadding = "EditorPadding"` on
`Checkout.Themes.Keys`. The app can use that key in its layout.

~~~xml
<Border xmlns:keys="clr-namespace:Checkout.Themes;assembly=Checkout.Themes"
        xmlns:tx="urn:typed-xaml">
    <Border.Resources>
        <Thickness x:Key="{x:Static keys:Keys.EditorPadding}">2,4,6,8</Thickness>
    </Border.Resources>
    <Border Padding="{tx:Resource EditorPadding}" />
</Border>
~~~

Native checks that the compiler reference and the assembly
supplied to the app agree on the constant. Using this thickness for
`Border.CornerRadius` reports `TX0227`. When that agreement cannot be
established, or the key comes from a static getter, WPF resolves it at runtime.
[WPF dictionary precedence](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/systems/xaml-resources-merged-dictionaries#merged-dictionary-behavior)

When a custom dictionary or an object-form markup extension supplies the
`Resources` property, Native reports `TX0228` and lets WPF resolve the
lookup at load time through `StaticResource`.
A view can also put a brush in its own `Resources` before calling
`InitializeComponent()`. Adding other keys inside `<UserControl.Resources>`
keeps that brush. Assigning an explicit `<ResourceDictionary>` replaces the
dictionary at that point in the XAML. When a constructor can supply the
requested key, Native reports `TX0228` and leaves the choice to WPF.

An application can also supply or replace a resource before a view loads.
If the application has constructor, startup, or activation code and an
application-level key is missing or has an incompatible type in XAML, Native reports `TX0228`.
A compatible authored key and a verified key in a closer scope retain their
usual checks.
[Resource diagnostics](Diagnostics.md#tx0227)

<a name="use-resource-keys-from-c-unreleased"></a>

### Use resource keys from C#

Give a Native dictionary a class name to expose its direct string keys as C# constants.

```xml
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:tx="urn:typed-xaml"
                    tx:ResourceKeys.Class="Checkout.ThemeKeys">
    <SolidColorBrush x:Key="Accent" Color="SteelBlue" />
</ResourceDictionary>
```

Code-behind can now use `FindResource(ThemeKeys.Accent)`. Stock WPF XAML can use
`Foreground="{StaticResource {x:Static local:ThemeKeys.Accent}}"` with
`xmlns:local="clr-namespace:Checkout"`. If your app maps a shared XAML namespace
to `Checkout` with `XmlnsDefinition`, its prefix works in Native views too.
Renaming `Accent` in the dictionary makes references to the old constant fail at build time.
Keys such as `AccentBrush` keep their spelling. A keyword such as `class` is
available as `ThemeKeys.@class`. For punctuation or name collisions, IntelliSense
lists an encoded field name whose value is the original WPF key.
Implicit style keys, markup extension keys and entries in merged dictionaries
belong to their respective WPF scopes and do not produce constants here.

### Check for overlapping resource keys

Set this project property to enable the Native build audit.

~~~xml
<PropertyGroup>
    <TypedXamlValidateResourceKeys>true</TypedXamlValidateResourceKeys>
</PropertyGroup>
~~~

`TX0231` points out string keys declared in different dictionaries in
the same merge. The warning gives both locations so you can check whether the
override was intentional. WPF still gives priority to the primary dictionary
and then the last matching merge. `TX0232` reports duplicate string keys in a
single dictionary. Both checks recognize a key
such as `x:Key="{x:Static local:ThemeKeys.Accent}"` when `Accent` is a public
string constant on a public type in the project.

The audit follows stock dictionaries and literal `Source` paths available to
the build, including supported project-reference pack dictionaries. Each
`Resources` scope is checked independently. WPF resolves runtime dictionaries
and keys supplied by static getters or custom markup extensions. [Resource diagnostics](Diagnostics.md#tx0231)

### Verify theme dictionary parity with tx:ThemeGroup

Add `tx:ThemeGroup` to two or more `ResourceDictionary` files that represent
alternate themes (such as Light, Dark, and High-Contrast) to verify key and type
parity at build time:

```xml
<!-- Themes/Light.xaml -->
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:tx="urn:typed-xaml"
                    tx:ThemeGroup="AppTheme">
    <SolidColorBrush x:Key="SurfaceBrush" Color="#FFFFFF" />
    <LinearGradientBrush x:Key="HeaderBrush" StartPoint="0,0" EndPoint="1,0">
        <GradientStop Color="#F3F3F3" Offset="0" />
        <GradientStop Color="#E8E8E8" Offset="1" />
    </LinearGradientBrush>
    <Style TargetType="Button">
        <Setter Property="Background" Value="{StaticResource SurfaceBrush}" />
    </Style>
    <DataTemplate DataType="item">
        <TextBlock Text="{Binding XPath=@name}" />
    </DataTemplate>
</ResourceDictionary>

<!-- Themes/Dark.xaml -->
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:tx="urn:typed-xaml"
                    tx:ThemeGroup="AppTheme">
    <SolidColorBrush x:Key="SurfaceBrush" Color="#1E1E1E" />
    <SolidColorBrush x:Key="HeaderBrush" Color="#252526" />
    <Style TargetType="{x:Type Button}">
        <Setter Property="Background" Value="{StaticResource SurfaceBrush}" />
    </Style>
    <DataTemplate DataType="item">
        <TextBlock Text="{Binding XPath=@name}" />
    </DataTemplate>
</ResourceDictionary>
```

The compiler compares resource keys across dictionaries with the same
`tx:ThemeGroup`. It follows literal `Source` links and checks the effective
entry for each key. A dictionary's own entries take priority over its
`MergedDictionaries`. Among merged dictionaries, the last match wins.

Both styles above use the key `{x:Type Button}`. WPF infers a type key from
`Style.TargetType`. A string key such as
`x:Key="Button"` is distinct. The two data templates use the XML element
name `item`. For CLR objects, write `DataType="{x:Type local:Item}"`.
`DataTemplate` and `HierarchicalDataTemplate` wrap this value in a
`DataTemplateKey`, so a style and a data template can target the same type
independently. `x:DataType` only describes the binding scope.

An explicit `x:Key` takes precedence. The compiler checks literal strings,
`x:Static`, `{x:Type ...}`, and `{DataTemplateKey ...}` keys.
An inherited static member and its declaration identify the same key.
Enum aliases with the same underlying value in the same enum also match.
Different boxed numeric types, such as `int` and `uint`, remain distinct.
Missing keys or incompatible value types report build error
[`TX0242`](Diagnostics.md#tx0242). Compatible WPF resource families—such as
`SolidColorBrush` and `LinearGradientBrush` under `Brush`—are accepted, while
mismatches such as a `SolidColorBrush` paired with a `Color` or `Thickness` fail
the build. The `tx:ThemeGroup` attribute is stripped from the prepared XAML.

### Write an edited value back through a method

Use `BindBack` to format a value for an editor and turn the edit back into
a value for the view model.

~~~xml
<TextBox Text="{tx:Bind FormatKm(DistanceMeters), BindBack=ParseKm, Mode=TwoWay,
                         ValidatesOnExceptions=True}" />
~~~

~~~csharp
public string FormatKm(decimal meters) => (meters / 1000m).ToString("0.##");

public decimal ParseKm(string text) => decimal.Parse(text) * 1000m;
~~~

The forward method takes one directly named, readable property. Raise
`PropertyChanged` for that property when its value changes. The reverse
method receives the edited value and can return the new property value or
return `void` and update the model itself. The compiler checks both calls
and the setter for a returned value.

This works on writable dependency properties in typed, class-backed Native
views. [`BindBack`](ControlFlow.md#two-way-function-bindings) implies
`TwoWay` if neither the view nor the binding sets a mode. Set `Mode=TwoWay`
to override a view default. WPF sends edits to the source according to
`UpdateSourceTrigger`, and `ValidatesOnExceptions=True` turns thrown parse
errors into WPF validation errors. The reverse method runs at the source
update stage. A binding that needs custom converter options can use WPF's
`IValueConverter`.

### Call a view-model method from a WPF event

`tx:Call` connects a WPF event on a class-backed Native
view to an instance method on its declared view model. Declare the model with
`tx:Scope.DataType` and supply the `DataContext` as usual.

~~~xml
<TextBox KeyDown="{tx:Call SearchOnEnterAsync(sender, args)}" />
<Button Content="Search checkouts"
        Click="{tx:Call SearchAsync(), When='HasEquipment &amp;&amp; !IsBusy'}" />
~~~

The compiler resolves the method and checks its arguments. Bare member names
refer to the view model. The optional `sender` and `args` operands have the
control and event argument types. In this example, the first method accepts
`TextBox sender` and `KeyEventArgs args`. Methods can return `void`, `Task`, or
`ValueTask`. WPF invokes the generated handler and the handler awaits async
methods on the UI dispatcher.

`When` takes a Boolean expression over the view model. It supplies the
element's `IsEnabled` binding and is checked again before the call, including
for an event raised from code. If a guard such as `Selection.IsReady` loses
its selection before the click, the handler skips the call. Exceptions from
the method itself still follow WPF event handling. Put the guard on one event per element and
use that guard as the element's enabled rule. A guarded `Task` or
`ValueTask` call admits one invocation at a time for that receiver and
event. The generated handler releases its UI references before waiting for
the result. A method that stores `sender` or `args` can still retain the view.
For a reusable command with shared execution state, keep using
WPF's `Command` binding.

The [Equipment Checkout lookup view](../samples/EquipmentCheckout/Views/CheckoutLookup.xaml)
uses both events. To try it, run from the repository root.

~~~powershell
Set-Location samples/EquipmentCheckout
dotnet run -p:CheckoutIncludeCall=true -- --call-demo
~~~

For a local build, pass `-p:CheckoutPackageVersion` and `-p:CheckoutLocalFeed`
with the package version and feed folder.

### Call a view-model method from a command

A button can call a public method on the
current view model without a separate command property. In a class-backed
Native view, declare the model with `tx:Scope.DataType` as usual.

~~~xml
<Button Content="Save" Command="{tx:Call SaveAsync(), When='CanSave'}" />
~~~

The compiler checks the arguments and accepts methods returning `void`,
`Task` or `ValueTask`. The optional Boolean `When` supplies `ICommand.CanExecute`.
Raise `PropertyChanged` for guard inputs so WPF can update the control.
WPF still honors an independent `IsEnabled` rule. The command reads arguments
at execution and prevents a second invocation on that control until an async
call finishes.

Add `tx:Button.ShowBusy="True"` on a WPF `Button` to
show an indeterminate progress bar along its bottom edge during an async call.
The button keeps its content, template and command. With
`TypedXamlImplicitProperties`, write `ShowBusy="True"`.

~~~xml
<Button Content="Save" Command="{tx:Call SaveAsync(), When='CanSave'}"
        tx:Button.ShowBusy="True" />
<Button Content="Refresh" Command="{Binding RefreshCommand}"
        tx:Button.ShowBusy="True" />
~~~

Use a `tx:Call` command or a command with a public Boolean `IsRunning`
property that raises `PropertyChanged`, such as a [generated Task command](Upgrade3.md#validate-a-form-and-cancel-an-async-command) or MVVM Toolkit's
`AsyncRelayCommand`. A `Click` handler alone has no command state to observe.
The indicator uses the window's adorner layer. In a custom host, add an
`AdornerDecorator` around the view.

`{tx:Call ...}` also works on controls inheriting `ButtonBase.Command`, on
`MenuItem` and on `Hyperlink`. In an inline item template, Native can infer the source
type from [the collection](#infer-a-row-type-from-itemssource).

~~~xml
<ItemsControl ItemsSource="{tx:Bind Lines}">
    <ItemsControl.ItemTemplate>
        <DataTemplate>
            <Button Content="Remove" Command="{tx:Call Remove(), When='CanRemove'}" />
        </DataTemplate>
    </ItemsControl.ItemTemplate>
</ItemsControl>
~~~

Here each line exposes `Remove()` and `CanRemove`. Each button has its own
command. A recycled button uses its current line. For one busy state shared
by several controls or shortcuts, bind them to the same view-model command
with `Command="{tx:Bind SaveCommand}"`.

Pass typed arguments directly in the call—including view-model or row properties,
string/Boolean/numeric/`null` literals, named arguments, `params` arguments, and
enum members matching the parameter type—and omit `CommandParameter` and
`CommandTarget`.

~~~xml
<Button Content="Delete" Command="{Call Delete(SelectedOrder)}" />
<Button Content="Export CSV" Command="{Call Export('csv', true)}" />
<Button Content="Archive" Command="{Call Archive(SelectedOrder.Customer.Id, includeHistory: false)}" />
<Button Content="Format" Command="{Call SetFormat(ExportFormat.Csv)}" />
~~~

- **Enum arguments:** Short enum names (such as `ExportFormat.Csv` or nested
  `Outer.Mode.Fast`) resolve against the candidate method's enum or nullable
  enum parameter type without extra XAML namespace mappings. If multiple
  overloads accept different enums with the same simple name, qualify the enum
  type name.
- **Null-safe member chains:** Multi-hop property arguments such as
  `SelectedOrder.Customer.Id` hoist intermediate reference-type receivers and
  return safely without invoking the method when an intermediate receiver is
  `null` (releasing hoisted locals before awaiting async methods).
- Use an [event](#call-a-view-model-method-from-a-wpf-event) when you need
  `sender` or `args`.

### Call the parent view model from an item template

`Parent` is the view model on the list
that owns the inline `ItemTemplate`. `Item` is the row that contains the button.
For example, the checkout view model can expose `Return(CheckoutLoan loan)`
while each loan holds its own `CanReturn` flag.

~~~xml
<ItemsControl ItemsSource="{tx:Bind Loans}">
    <ItemsControl.ItemTemplate>
        <DataTemplate>
            <Button Content="Return"
                    Command="{tx:Call Parent.Return(Item), When='Parent.CanEdit &amp;&amp; Item.CanReturn'}" />
        </DataTemplate>
    </ItemsControl.ItemTemplate>
</ItemsControl>
~~~

<details>
<summary>Equivalent stock WPF button with a command on the parent</summary>

~~~xml
<Button Content="Return"
        Command="{Binding DataContext.ReturnCommand, RelativeSource={RelativeSource AncestorType={x:Type ItemsControl}}}"
        CommandParameter="{Binding}" />
~~~

The parent supplies `ReturnCommand` and refreshes its `CanExecute` state
when the parent or a loan changes.
[Compare both implementations in EquipmentCheckout](../samples/EquipmentCheckout/Verification/CheckoutButtonCallSmoke.cs).

</details>

- Declare the parent type with `tx:Scope.DataType` on the view or list.
  Native infers the row from a supported `ItemsSource`. You can also set
  `tx:Scope.DataType` on the `DataTemplate`.
- Pass a row property with `Parent.Open(Item.Id)`. The compiler checks the
  method, arguments and optional Boolean guard. Changes to notifying
  properties on either model refresh the button.
- `Parent` and `Item` have these meanings only inside a parent command.
  `{tx:Call Remove()}` still calls the row's method. Nested lists use the
  inner list's view model. An async call keeps just its button busy.
- Use a direct inline `DataTemplate` on a flat list such as `ItemsControl`,
  `ListBox` or `ListView`, and keep the row's data context on the button.
  For shared resource templates, trees, menus or an unrelated data context,
  use an explicit WPF binding. An unsupported parent call reports
  [TX0233](Diagnostics.md#tx0233).

### Call a view-model method from a keyboard shortcut

For an existing command, use WPF's own input bindings. The
[Checkout editor](../samples/EquipmentCheckout/Views/CompiledEditor.xaml)
shares `CancelCommand` between its Cancel button and Escape.

~~~xml
<UserControl.InputBindings>
    <KeyBinding Key="Escape" Command="{tx:Bind CancelCommand}" />
</UserControl.InputBindings>
~~~

To call a method in a class-backed Native view, declare a `KeyBinding` in the
element's `InputBindings` collection. The method receives values read
from the current typed data context when the gesture runs.

~~~xml
<Window.InputBindings>
    <KeyBinding Gesture="Ctrl+S"
                Command="{tx:Call SaveAsync(SelectedCheckout), When='CanSave'}" />
</Window.InputBindings>
~~~

`When` supplies the command's `CanExecute` check. A running async call
disables its shortcut until the call finishes. WPF still owns gesture
matching and input routing. Use the view-model arguments in the call;
the shortcut has no event `sender` or `args`, `CommandParameter`, or
`CommandTarget`.

A stock `MouseBinding` in the same collection
also accepts a typed command. Put the input binding directly on its owner
outside templates and resources.

~~~xml
<Border.InputBindings>
    <MouseBinding MouseAction="LeftDoubleClick" Command="{tx:Call Open(SelectedOrder)}" />
</Border.InputBindings>
~~~

### Focus a control when editing starts

~~~xml
<TextBox Text="{tx:Bind SearchQuery}"
         tx:Focus.When="{tx:Bind IsEditing}" />
~~~

Use a readable Boolean property on the notifying data context of a
class-backed Native view. An initially true value or a change to true
requests keyboard focus once. The request waits until the control is
loaded, visible, enabled, and focusable in its active WPF window.

Set the property to false to cancel a pending request. After WPF attempts
focus, set it to false and back to true to request again. Raise
`PropertyChanged` when the Boolean changes. `tx:Focus.When` is the
editor-facing spelling, and `tx:FocusWhen` is a Native build alias.

### Check a command parameter

~~~xml
<Button Content="Remove" Command="{tx:Bind RemoveCommand}"
        CommandParameter="{tx:Bind SelectedRow}" />
~~~

Native compares a direct typed parameter binding or a literal with the command's
argument type. It supports CommunityToolkit generic relay interfaces, Prism's
`DelegateCommand<T>`, and ReactiveUI's `ReactiveCommand<TParam, TResult>`.
Native also checks Prism 9's `AsyncDelegateCommand<T>`.
The command and argument paths can both include indexers, such as
`Drafts[0].RemoveCommand` and `RecentSelections[0]`. ReactiveUI uses
`default(TParam)` for an explicit null argument.

The command and its parameter can
come from different sources. For example, the button below gets its command
from a named checkout panel and passes the selected checkout from its own
data context.

~~~xml
<Button Content="Return checkout"
        Command="{tx:Bind ViewModel.ReturnCheckoutCommand, ElementName=CommandSourceHost}"
        CommandParameter="{tx:Bind CheckoutSelection}" />
~~~

If the command expects a checkout and the parameter supplies its integer ID,
Native reports `TX0225` on `CommandParameter`. The same check applies to a
typed ancestor when the compiler can establish which members WPF will read.
This also covers stock `KeyBinding` and `MouseBinding`.
The [checkout shortcut example](../samples/EquipmentCheckout/Verification/CompiledCommandProbe.xaml)
gets its F8 command from a named control and passes the current selection.
Native also checks inline expression parameters. The sample's
F6 shortcut passes an integer checkout ID. If `OpenCheckoutCommand` expects a
checkout object, the build reports `TX0225` on the parameter.

~~~xml
<KeyBinding Key="F6" Command="{tx:Bind OpenCheckoutCommand}"
            CommandParameter='{tx:Expression Code="Selection?.CheckoutId ?? 0"}' />
~~~

The check assumes stock WPF property metadata. A custom button or input
binding can coerce its parameter before the command receives it, so Native
leaves that check to WPF. This also applies to a button declared with
`x:Class`. For a stock control whose metadata your app replaces at startup,
use an ordinary WPF command binding if the override changes the expected type.
Converters, fallback values, and paths whose member depends on the runtime
type also go through WPF.

Native also checks stock `CommandParameter` property elements containing
`x:Null` or a literal `System.String`, `System.Int32` or `System.Boolean`.
With `sys` mapped to `clr-namespace:System;assembly=mscorlib`,
`<sys:Int32>42</sys:Int32>` passes an integer and
`<sys:Boolean>False</sys:Boolean>` passes a Boolean. WPF accepts
`True` and `False` case-insensitively with surrounding whitespace.
Bare attributes such as `CommandParameter="True"` pass a string.

Native checks stock `x:Static` values that name public constants
and enum members. For example, a `const string` passed to an integer command
reports `TX0225`. Both `CommandParameter="{x:Static local:CheckoutState.Returned}"`
and `<x:Static Member="local:CheckoutState.Returned" />` in a `CommandParameter`
property element pass a boxed `CheckoutState` value. A WPF enum can use the
default presentation namespace, as in `{x:Static Visibility.Hidden}`. A resolved `x:Type`
attribute passes `System.Type`, so `CommandParameter="{x:Type Button}"`
works with a command that accepts `System.Type`. Native leaves unresolved
type names to WPF.
[Command parameter diagnostic](Diagnostics.md#tx0225)

### Show a typed validation error

Watch a named WPF control for validation errors. If someone enters
`oops` in a numeric field, the model can still hold the last valid number.
The field already knows the edit failed.

~~~xml
<StackPanel>
    <TextBox x:Name="QuantityField"
             Text="{tx:Bind Draft.Quantity, UpdateSourceTrigger=PropertyChanged, ValidatesOnExceptions=True}" />
    <TextBlock Text="Enter a quantity from 1 to 99."
               Visibility="{tx:Visible HasError(QuantityField)}" />
    <Button Content="Save" Command="{tx:Bind SaveCommand}"
            IsEnabled="{tx:Not HasError(QuantityField)}" />
</StackPanel>
~~~

`HasError(QuantityField)` reads WPF's `Validation.HasError` in the same
namescope. It observes conversion failures and any validation rules you
already have. In [Checkout](../samples/EquipmentCheckout/Verification/CompiledValidationProbe.xaml)
the quantity setter enforces the range. This example needs no error
converter, style trigger or `INotifyDataErrorInfo` implementation.

A valid field still leaves the button disabled when `SaveCommand.CanExecute`
returns false. The check applies to this button only. Keep any rules needed
by keyboard shortcuts or other callers in the command.

#### Guard an entire editor

Point the same expression at a named panel,
`Border` or `GroupBox` to include its own errors and its descendants' errors.
The fields themselves can be unnamed.

~~~xml
<StackPanel>
    <Grid x:Name="EditorForm" tx:Grid.Rows="Auto,Auto" tx:Grid.RowSpacing="8">
        <TextBox Text="{tx:Bind Draft.Equipment, UpdateSourceTrigger=PropertyChanged}" />
        <TextBox Grid.Row="1" Text="{tx:Bind Draft.Quantity, UpdateSourceTrigger=PropertyChanged, ValidatesOnExceptions=True}" />
    </Grid>
    <Button Content="Save" Command="{tx:Bind SaveCommand}"
            IsEnabled="{tx:Not HasError(EditorForm)}" />
</StackPanel>
~~~

Choose the smallest container covering the editable fields. The generated
observer follows WPF property inheritance and watches each participating
`FrameworkElement`, including controls added or removed later. A separate
popup or an unrealized virtual row may lie outside that tree. Validate the
full data set in the model when saving. Other named controls report only
their own WPF errors.

#### Read model errors

For **model errors**, bind to the property on the view model.

~~~xml
<TextBlock Text="{tx:Error Email}"
           Visibility="{tx:Visible HasError(Email)}" />
~~~

The type declared with `tx:Scope.DataType` must implement `INotifyDataErrorInfo` and declare the
named readable property. `tx:Error` shows the first non-null error for that
property as text. `HasError(Email)` shows the element while that property has
an error. Add `Hidden=True` to keep the element's layout space when the
property has no errors. Raise `ErrorsChanged(nameof(Email))` after changing
that field's errors. A null or empty property name refreshes validation for
all fields. This also works when `GetErrors` for one
field updates another field and raises the notification. Changing the view's
data context switches both bindings to the new model.

You can also use `IsEnabled="{tx:Not HasError(Email)}"` for a
model property. If both a property and a control are named `Email`, the
model wins. Use `{tx:Not HasError(Element), ElementName=Email}` or
`{tx:Visible HasError(Element), ElementName=Email}` to select the control.
`tx:Error` always reads the model.

### Show an async result and command state

Use `tx:Async` to show a value or status. Use [`tx:Await`](ControlFlow.md#await-a-taskt-directly-in-xaml)
when loading, success, failure and cancellation need different visuals.

~~~xml
<TextBlock Text="{tx:Async LookupTask, FallbackValue=Loading, TargetNullValue=No result}" />
<ProgressBar IsIndeterminate="{tx:Bind SearchCommand.IsRunning}" />
<TextBlock Text="{tx:Async SearchCommand.ExecutionTask, Status=True}" />
~~~

`tx:Async` checks a readable property path to a `Task<T>` and displays its
result once the task succeeds. The binding observes task replacement and
completion. It uses `FallbackValue` while a task is pending, canceled, or
faulted, and `TargetNullValue` for a successful null result.

With `Status=True`, the binding yields the task's `TaskStatus` and refreshes
at completion. This also works for a non-generic task, such as a
CommunityToolkit async relay command's `ExecutionTask`. Bind `IsRunning`
directly when a control needs a Boolean state.

### Handle missing and null values

Use `FallbackValue` when a binding cannot produce a value. Use
`TargetNullValue` when the binding produces a legitimate null.

~~~xml
<TextBlock Text="{tx:Bind Order.Customer.Name, FallbackValue=Unavailable, TargetNullValue=Unnamed}" />
<TextBlock Text='{tx:Expression Code="Order?.Customer?.Name", FallbackValue=Unavailable, TargetNullValue=Unnamed}' />
~~~

`tx:Bind` follows WPF's dotted path. A missing intermediate receiver uses
the fallback, and a null leaf uses the null replacement. Use `?.` or
`??` in `tx:Expression` for C# null handling. In the second example a
missing receiver produces null, so the binding shows `Unnamed`. WPF applies
an explicit expression `StringFormat` before it considers `TargetNullValue`.

When an expression returns `T?` and the target property takes `T`,
an explicit `TargetNullValue` handles the null case. For example, a
`bool?` property can drive `IsEnabled`.

~~~xml
<Border IsEnabled='{tx:Expression Code="IsReady", TargetNullValue=False}' />
~~~

The compiler checks literal replacements when it can prove the target
dependency-property type and the conversion uses a known primitive, a
`Guid`, a `TimeSpan`, or an enum without a custom converter.
For example, `FallbackValue=00:02:09` supplies 129 seconds to a `TimeSpan`
target. An invalid interval reports an error at the binding. On `DateTime` and nullable
`DateTime` targets it checks fully specified dates written as `yyyy-MM-dd`.
For example, `2028-02-29` is valid and `2026-02-29` produces a diagnostic.
Other date spellings pass through to WPF, including yearless dates whose
validity can change between build and use. WPF converts values at runtime and handles custom
converters, dynamic targets, and dependency-property validation rules.

A literal `Thickness` replacement takes one, two, or four
components. A `CornerRadius` takes one or four. Separate components with whitespace
or commas and quote a list containing commas, for example `FallbackValue='1in,2px'`.
Each corner radius must be a number. Thickness also accepts `Auto` and the length
units `px`, `in`, `cm`, and `pt`, ignoring case. WPF applies the target property's rules.
For example, `Margin` accepts a negative thickness and `Padding` rejects it.

On a `GridLength` target such as `ColumnDefinition.Width`, `FallbackValue=2*`
supplies two star units. A typo such as `FallbackValue=2**` produces a build
error. The same check applies to `TargetNullValue`.

The compiler also checks `Brush` and `Color` replacements. For example,
`FallbackValue=CornflowerBlue` works on `Border.Background`, while a misspelling
such as `CornflowerBlu` produces a build error. Hex and `sc#` colors are checked
too. WPF resolves ICC profiles for `ContextColor` values at runtime.

Runtime traces identify the authored XAML attribute when a generated CLR
getter or expression evaluator fails. Stock WPF paths use WPF's own binding
diagnostics. [Runtime binding traces](Diagnostics.md#runtime-binding-traces)

### Write a compact style or control template

Declare `xmlns:tx="urn:typed-xaml"` and put
these entries in a WPF resource dictionary. No project switch is needed.
A style without a key applies to its target type. Ordinary WPF setters,
including setters with object values, can follow the attribute setters.

~~~xml
<tx:Style TargetType="Button" Background="SteelBlue" Foreground="White" Padding="12,6">
    <tx:When IsMouseOver="True" Background="RoyalBlue" />
    <tx:When IsPressed="True" Background="DarkBlue" />
    <tx:When IsEnabled="False" Opacity="0.5" />
</tx:Style>
~~~

**Designer preview.** With the Visual Studio extension installed, place
the caret on the opening line of a compact style, template or `Grid`.
Press `Ctrl+.` and choose **Preview compact styles, templates and grids in Designer**.
This opens a WPF snapshot with expanded row and column definitions,
child placements and compact DataGrid columns. Preview a Grid
with `MinColumnWidth` as a single column or a `StackBelow` grid at its
declared widths. The snapshot shows structure and sample data. Run the
view to exercise resize behavior, queries and loading messages.

For a resource dictionary the action creates sample controls for supported targets. Compare checked and disabled buttons,
selected list and combo box items, or a read-only text box side by side
with their default states.

The snapshot lives under the project's intermediate output directory.
It is excluded from the app. Edit the original and invoke the action
again to refresh a clean, reloadable preview in place. The action leaves
unsaved changes and edits on disk alone. Move a modified snapshot out
of the way before retrying. The command requires a single owner and
matching framework results. It skips pages that need generated
C# for the preview. The original Designer surface can still appear blank.
For the exact build output, [expand the saved page](Migration.md#inspect-the-wpf-behind-a-view).

With [`TypedXamlImplicitProperties` enabled](NativeDevelopment.md#control-properties-without-the-tx-prefix),
the same dictionary can omit the prefix on `Style`, `When`, `Template` and `Set`.
For example, this style needs no Typed XAML namespace declaration.

~~~xml
<Style TargetType="Button" Background="SteelBlue" Foreground="White" Padding="12,6">
    <When IsMouseOver="True" Background="RoyalBlue" />
    <When IsPressed="True" Background="DarkBlue" />
    <When IsEnabled="False" Opacity="0.5" />
</Style>
~~~

In the WPF presentation namespace, a setter attribute such as `Padding` or a
direct `When` child selects compact syntax. A style with just `TargetType`,
`BasedOn`, ordinary setters and `Style.Triggers` keeps its stock WPF behavior.
`When` goes directly inside a compact style or template. `Set` goes inside a
template's `When`. You can mix the prefixed and bare forms. Markup extensions
such as `{tx:Resource RowTemplate}` still require their prefix.

Each `tx:When` tests one Boolean dependency property on the target control.
Use `True` or `False`. The other attributes set non-Boolean properties.
Attribute order has no effect. Child triggers keep their order, so when
two active triggers set the same property the later one wins. Use a WPF
`Trigger` for a non-Boolean condition or a Boolean setter on the control.
Use [a typed data trigger](#apply-setters-with-a-typed-trigger) for view-model conditions.

Use `tx:Set` to change several properties on one named child. Its
`TargetName` must resolve inside this template. Each row gets its own
`RowChrome`. WPF still applies local values, bindings and resources.

~~~xml
<tx:Template x:Key="RowTemplate" TargetType="ListBoxItem">
    <Border x:Name="RowChrome" Background="White" BorderBrush="Gray"
            BorderThickness="1" Padding="{TemplateBinding Padding}">
        <ContentPresenter />
    </Border>
    <tx:When IsSelected="True">
        <tx:Set TargetName="RowChrome" Background="LightBlue" BorderBrush="SteelBlue" />
    </tx:When>
    <tx:When IsEnabled="False">
        <tx:Set TargetName="RowChrome" Background="Silver" />
    </tx:When>
</tx:Template>
<tx:Style TargetType="ListBoxItem" Template="{tx:Resource RowTemplate}" Padding="8" />
~~~

These compile to WPF `Style`, `ControlTemplate`, `Trigger` and `Setter` elements.
Use explicit WPF markup for multi-triggers, actions and attached property setters.
The development Visual Studio extension offers **List Members** on the compact
attributes and target names. The stock designer may flag the new elements.
Compare the same Checkout theme in [ordinary WPF](../samples/EquipmentCheckout/Verification/StockCompactTheme.xaml),
[compact XAML](../samples/EquipmentCheckout/Verification/CompiledCompactTheme.xaml)
and [prefix-free XAML](../samples/EquipmentCheckout/Verification/ImplicitCompactTheme.xaml).

### Apply setters with a typed trigger

Use `tx:Trigger` to put a checked Boolean condition directly above the
setters it controls. Give the style its own `tx:Scope.DataType`, even when
the style is inline on a typed page.

~~~xml
<Style TargetType="Border" tx:Scope.DataType="vm:CheckoutViewModel">
    <Style.Triggers>
        <tx:Trigger When="HasSelection &amp;&amp; !IsBusy">
            <Setter Property="BorderThickness" Value="2" />
            <Setter Property="BorderBrush" Value="{tx:Resource AccentBrush}" />
        </tx:Trigger>
    </Style.Triggers>
</Style>
~~~

The condition reads the style or template's typed data context. Native
lowers it to a WPF data trigger that matches `True`, so WPF controls
setter precedence and restores the underlying values when the condition clears.
Declare `AccentBrush` in a resource dictionary in scope.

Use the same form in `DataTemplate.Triggers` and `ControlTemplate.Triggers`.
The Native build also accepts `When="{= HasSelection &amp;&amp; !IsBusy}"`
as shorthand. The plain `When` attribute works with the stock editor schema.
When `TypedXamlDirectBindings` is enabled, the compiler can
[evaluate path and `{= ...}` expression conditions in `DataTrigger` and `MultiDataTrigger`](Upgrade3.md#direct-datagrid-cells-and-datatriggers-in-36)—including
dotted hops such as `{= Customer.Balance > 0}`—in an inline `Style.Triggers` or
directly in `DataTemplate.Triggers` with named targets. WPF still applies the
setters.

~~~xml
<DataTemplate DataType="{x:Type vm:InvoiceRow}">
    <TextBlock x:Name="AmountText" Text="{Bind Amount, StringFormat=N2}">
        <TextBlock.Style>
            <Style TargetType="TextBlock">
                <Style.Triggers>
                    <DataTrigger Binding="{= Amount > 100}" Value="True">
                        <Setter Property="Foreground" Value="Red" />
                    </DataTrigger>
                </Style.Triggers>
            </Style>
        </TextBlock.Style>
    </TextBlock>
    <DataTemplate.Triggers>
        <MultiDataTrigger>
            <MultiDataTrigger.Conditions>
                <Condition Binding="{Bind IsOverdue}" Value="True" />
                <Condition Binding="{= Customer.Balance > 0}" Value="True" />
            </MultiDataTrigger.Conditions>
            <Setter TargetName="AmountText" Property="FontWeight" Value="Bold" />
        </MultiDataTrigger>
    </DataTemplate.Triggers>
</DataTemplate>
~~~

### Show a different template for each state

Use `tx:Match.Cases` on a stock `ContentControl` when several states need
different views of the same data context. (To switch on a value's **runtime CLR
type** with automatic per-branch type narrowing, use
[`<tx:Match Value="...">` with `<tx:When Type="...">`](ControlFlow.md#match-on-a-runtime-type).)

~~~xml
<ContentControl tx:Scope.DataType="vm:CheckoutViewModel">
    <tx:Match.Cases>
        <tx:Case When="IsLoading" Template="{tx:Resource LoadingTemplate}" />
        <tx:Case When="HasError">
            <DataTemplate DataType="{x:Type vm:CheckoutViewModel}">
                <TextBlock Text="{tx:Bind ErrorMessage}" />
            </DataTemplate>
        </tx:Case>
        <tx:Default Template="{tx:Resource CheckoutTemplate}" />
    </tx:Match.Cases>
</ContentControl>
~~~

The build checks each Boolean condition and verifies template resources it
can resolve. The first true case wins, and WPF reevaluates the selection
when an observed property changes. The selected template receives the
current data context as its content. Put the optional `tx:Default` after
the cases. The control shows an empty template when no case matches and
there is no default.

The match supplies the control's style, content, and template selection.
Put layout settings such as `Margin` on the control. Declare referenced
templates in its resources or another dictionary in scope. The stock XAML
editor recognizes the case collection. Branch selection runs in the app.

### Bind to the current control or its template owner

~~~xml
<ContextMenu DataContext="{tx:Self PlacementTarget.DataContext}" />
<Button Command="{tx:TemplatedParent DataContext.SaveCommand}" />
~~~

Native expands these forms to ordinary WPF bindings with `RelativeSource
Self` or `RelativeSource TemplatedParent`. Use the second form inside a
control template. The shorthand accepts regular binding options such as
`Mode`, converters, and fallback values. Each form supplies its own source.

### Keep a context menu bound to its current row

In a row template, bind menu items to the row under
the pointer. A WPF popup has its own visual tree. The following menu tracks
both changes to its placement target and replacement of that target's data
context when WPF recycles a row.

~~~xml
<Border>
    <Border.ContextMenu>
        <ContextMenu tx:ContextMenu.InheritDataContext="True">
            <MenuItem Header="Return" Command="{Binding ReturnCommand}" />
        </ContextMenu>
    </Border.ContextMenu>
    <TextBlock Text="{Binding Equipment}" />
</Border>
~~~

This expands to a one-way WPF binding on `DataContext` using
`RelativeSource Self` and `PlacementTarget.DataContext`. Leave off the option
if you set `DataContext` yourself. With `TypedXamlImplicitProperties`,
write `InheritDataContext="True"`.

### Bind a child to its owning UserControl

Use `tx:Control` when a child reads a dependency property exposed by the
`UserControl` that declares the child.

~~~xml
<UserControl x:Class="CheckoutDemo.Views.CheckoutCard"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:tx="urn:typed-xaml">
    <StackPanel>
        <TextBox Text="{tx:Control Caption, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
        <TextBlock Text="{Binding Status}" />
    </StackPanel>
</UserControl>
~~~

The compiler checks the `Caption` dependency property on `CheckoutCard`.
WPF reads and updates that particular control instance, even when cards of
the same class are nested. The ordinary `Status` binding still reads the
inherited data context. The owning control needs only its `x:Class` to
identify the source.

Use `tx:Control` on a child dependency property in the view's own
namescope. WPF's target metadata supplies the default binding direction
unless the view sets `tx:Scope.DefaultBindMode`. Set `Mode=OneWay` when
displaying a read-only owner property in an editable child control.

Inside a control template, use `tx:TemplateBind` to check a property on
the control that the template is applied to.

### Bind to a typed template owner

Declare the `ControlTemplate.TargetType` so the compiler can resolve the
source properties on the control. In this example, `Details` has a typed
`Description` property.

~~~xml
<ControlTemplate TargetType="{x:Type local:InvoiceEditor}">
    <StackPanel>
        <TextBox Text="{tx:TemplateBind Caption, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
        <TextBlock Text="{tx:TemplateBind Details.Description}" />
        <TextBlock Text="{tx:TemplateBind Code='IsReadOnly ? &quot;Locked&quot; : Caption'}" />
    </StackPanel>
</ControlTemplate>
~~~

Path bindings accept WPF converters and source update options. WPF uses its
templated-parent source, and ordinary bindings still read the inherited data
context. The `Code` form reads from the same owner and updates the target
one way. The compiler checks these bindings in inline templates and
control templates declared in resource dictionaries.

### Check ordinary bindings that read from another control

With `TypedXamlValidateBindings` enabled, Native can check the first member
in simple named-element and self paths when it knows the source control.
For a binding to an ancestor's model, declare that model on the binding.

~~~xml
<TextBlock Text="{Binding DataContext.Title,
                          RelativeSource={RelativeSource AncestorType=Window},
                          x:DataType=vm:ShellViewModel}" />
~~~

Native consumes the type hint and leaves the WPF binding in place. The same
hint can be set as an `x:DataType` attribute on a `Binding` object.

The optional checks also cover read-only models on stock default TwoWay
targets and selector paths like `DisplayMemberPath` when the item type is
known. See [binding advisories](Diagnostics.md#tx0219).

### Set a default binding mode for a view

Set `tx:Scope.DefaultBindMode` on the root of a class-backed Native view when
most of its typed bindings use the same mode. A separate
[resource dictionary](#share-a-typed-template-across-views) can set its own
default. The setting stays in that XAML file.

~~~xml
<UserControl x:Class="CheckoutDemo.CheckoutSummary"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:tx="urn:typed-xaml"
             xmlns:vm="clr-namespace:CheckoutDemo.ViewModels"
             tx:Scope.DataType="vm:CheckoutSummaryViewModel"
             tx:Scope.DefaultBindMode="OneTime">
    <StackPanel>
        <TextBlock Text="{tx:Bind EquipmentName}" />
        <TextBlock Text="{tx:Bind Status, Mode=OneWay}" />
    </StackPanel>
</UserControl>
~~~

The equipment name is read once per data context. The status still observes
changes. Use `OneTime`, `OneWay`, or `TwoWay` on the view, and set `Mode` on an
individual binding to override it. An explicit `Mode=Default` asks WPF to
use the target property's metadata on targets that support it. Stock
`{Binding}` keeps its own mode.

### Set live editing once per view

The root of a class-backed view can choose when
direct editable typed bindings update the source. For example, update
equipment and borrower as the user types, and wait for focus to leave the
quantity field.

~~~xml
<UserControl x:Class="CheckoutDemo.Editor"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:tx="urn:typed-xaml"
             xmlns:vm="clr-namespace:CheckoutDemo.ViewModels"
             tx:Scope.DataType="vm:CheckoutViewModel"
             tx:Scope.DefaultUpdateSourceTrigger="PropertyChanged">
    <StackPanel tx:StackPanel.Spacing="8">
        <TextBox Text="{tx:Bind Draft.Equipment}" />
        <TextBox Text="{tx:Bind Draft.Borrower}" />
        <TextBox Text="{tx:Bind Draft.Quantity, UpdateSourceTrigger=LostFocus}" />
    </StackPanel>
</UserControl>
~~~

Choose `PropertyChanged`, `LostFocus`, `Explicit` or `Default`. An explicit
binding option wins, including `UpdateSourceTrigger=Default` to restore the
target's WPF metadata. `Debounce` implies `PropertyChanged`. The view default
leaves stock `{Binding}`, read-only modes, column editors and children of
aggregate bindings alone. Without the option, WPF keeps its usual timing.

### Follow WPF binding defaults

Without a view-level default, an omitted `Mode` on a supported Native
binding uses `Mode=Default`. WPF chooses the effective direction from the
target property's metadata. For example, a `TextBox.Text` binding can write to the source and a
`TextBlock.Text` binding reads from it.

~~~xml
<TextBox Text="{tx:Bind Equipment, UpdateSourceTrigger=PropertyChanged}" />
<TextBlock Text="{tx:Bind Equipment}" />
~~~

For a built-in target with a known TwoWay default, a read-only data-context path reports
[TX0215](Diagnostics.md#tx0215) at build time. Set `Mode=OneWay` when the control
should display a get-only property. This check also
covers a checkable menu item. For example, `IsChecked="{tx:Bind ShowDetails}"`
on a stock `MenuItem` needs a writable `ShowDetails` property so clicking the
item can update the model. On a stock `Border`, the attached `Selector.IsSelected`
property also writes back by default. For a selection indicator that only displays
state, write `Selector.IsSelected="{tx:Bind HasSelection, Mode=OneWay}"`.

Read-only targets such as trigger conditions default to one-way binding.
See the [upgrade notes](NativeDevelopment.md#upgrade-from-01) to preserve
binding direction in older views.
