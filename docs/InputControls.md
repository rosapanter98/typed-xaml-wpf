# Input controls

Install `TypedXaml.Wpf.Controls` and declare
`xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"` on the view.

## A single field or a whole object

~~~xml
<ui:Field Bind="Draft.Quantity" />
<ui:Field Bind="Draft.Price" Label="Unit price" Min="0" Max="1000" Precision="2" Unit="NOK" />
<ui:PropertyGrid SelectedObject="{Bind Draft}" />
~~~

`Field.Bind` names a public instance property relative to the current data context. In a typed scope, the compiler checks literal paths and reports `TX0215` for a missing member. In an untyped scope the editor resolves the path at runtime.
Use dot-separated names for nested objects. WPF follows changes to intermediate
objects that raise property notifications. A null owner leaves the field empty.
The editor is available from `Field.Editor` after the path resolves.

~~~csharp
public sealed class Line
{
    [Display(Name = "Item name", Order = 1), Required, MaxLength(60)]
    public string Name { get; set; } = "";

    [Range(1, 99), Display(Description = "Whole units only")]
    public int Quantity { get; set; } = 1;

    public decimal? Price { get; set; }
    public DateTime? RequiredBy { get; set; }
}
~~~

The grid orders fields by `Display.Order`, skips indexers, unsupported types,
`[Browsable(false)]` and `[Display(AutoGenerateField = false)]`, and disables
read-only editors. Place a long grid in a `ScrollViewer`. Use individual fields
for custom layouts. A label override takes priority over `Display.Name` and
the fallback property name. `Display.Description` provides hint text.
Required fields show an asterisk. Data annotations, setter exceptions and
WPF model validation errors appear below the editor. Edits update the source
on property changes. Numeric input commits separately as described below.

| Model property | Editor |
| --- | --- |
| `string` | TextBox with `MaxLength` or `StringLength` |
| `bool`, `bool?` | CheckBox, three states for nullable values |
| Enum | ComboBox with individual enum values |
| `DateTime`, `DateTime?` | DatePicker for the date portion |
| `DateTime` with `[DataType(DataType.DateTime)]` | DateTimePicker for date and time |
| `TimeSpan`, `TimeSpan?` | TimeSpanBox |
| Integral, decimal, float, double, including nullable variants | NumberBox with bounds from `Range` |

`Min` and `Max` override the editor's bounds. Model validation still applies.
Numeric conversion is limited to the decimal range and precision. Use a
dedicated editor for non-finite floating-point values or flag sets.

### Custom editors and groups

~~~xml
<ui:PropertyGrid SelectedObject="{Bind Draft}" Filter="{Bind Search}" ShowCategories="True">
    <ui:Editor For="Price" Label="Unit price" Precision="2" Unit="NOK" Min="0" />
    <ui:Editor For="Name">
        <ui:Editor.Template>
            <DataTemplate>
                <TextBox Text="{Binding Name, UpdateSourceTrigger=PropertyChanged}" />
            </DataTemplate>
        </ui:Editor.Template>
    </ui:Editor>
</ui:PropertyGrid>
~~~

Declare one `Editor` per property you want to customize. In a typed scope, a simple `{Bind Draft}` on `SelectedObject` lets the compiler check `Editor.For` against the properties of the draft. Use one property name, without a path or method call. Ordinary WPF bindings keep runtime resolution. For programmatic overrides, the last entry wins. Automatic editors for boxed value types are read-only because an edit would update only the boxed copy. A template receives the
object that owns the property as its data context. Supply the binding and any
validation rules inside the template. Use `Field.EditorTemplate` to apply the
same template to an individual field. Changing a field label, unit or limit
keeps its editor and the text being typed.

`ShowCategories` groups fields by `Display.GroupName`, then `Category`, with a
fallback of **General**. `Filter` matches a property name, label or visible
category name and keeps the existing editors alive.

## NumberBox

~~~xml
<ui:NumberBox Value="{Bind Draft.Price, Mode=TwoWay}"
              Min="0" Max="1000" Increment="0.25" Precision="2" Unit="NOK" />
~~~

`Value` is a nullable decimal. The box displays the current culture's number
format outside editing and exposes the stored number on focus. Enter or
leaving the editor commits the value and clamps it to the configured range.
Empty input commits null. Escape or malformed input restores the previous
value. Up and Down step by a positive `Increment`. Set `IsInteger="True"` for
whole-number input. A bound value outside the limits stays in the model until the
user enters a number. The editor shows the nearest limit with a warning, and
`IsOutOfRange` is true. Fractional steps round up to the next whole step.

`Precision` sets the number of decimal places (0–28) and rounds the value,
with ties rounded away from zero. `Format` controls the unfocused display
and takes precedence over the precision for formatting. `Unit` displays a
suffix outside the editable text. Use `Min` and `Max` for literal bounds
or bind `Minimum` and `Maximum` to update limits at runtime. Changing
either limit immediately constrains the control's value.

## AutoCompleteBox

~~~xml
<ui:AutoCompleteBox ItemsSource="{Bind Cities}" DisplayMemberPath="Name"
                    Text="{Bind Query, Mode=TwoWay}"
                    SelectedItem="{Bind City, Mode=TwoWay}" />
~~~

The local search matches substrings without case sensitivity. Display paths
can contain dot-separated property names. Changes to an observable source
refresh the current query automatically. A selection updates the text.
Editing the text clears the selection. Down opens suggestions. Move with
Up or Down, choose with Enter, and close with Escape.

For remote data, set `SuggestAsync` instead of `ItemsSource`. The callback
returns `Task<System.Collections.IEnumerable>` and owns the search filter.

~~~csharp
cityBox.Delay = 250;
cityBox.SuggestAsync = async (query, token) =>
    await directory.FindCitiesAsync(query, token);
cityBox.SuggestionFailed += (_, error) => ShowError(error.Message);
~~~

The delay defaults to 200 milliseconds. A new search, dismissal or unload
cancels the previous request and discards stale results even if a provider
ignores cancellation. `Suggestions` contains the current results.

## MultiSelectComboBox

~~~xml
<ui:MultiSelectComboBox ItemsSource="{Bind Teams}" DisplayMemberPath="Name"
                        SelectedItems="{Bind AssignedTeams, Mode=OneWay}" />
~~~

Supply a mutable `IList` such as an `ObservableCollection<T>`. Selection edits
the supplied collection in place. Collection change notifications keep
the chips and list in sync with external edits. Filtering the available items
keeps hidden selections in the model and restores their selection when
the filter clears. To permanently remove a selection, remove it from
`SelectedItems` or click its chip. Null, fixed-size and
read-only selections disable editing. Each chip is a remove button.
Use Down on the arrow button to open the list, Space to toggle a choice,
and Enter or Escape to close it. Both selection controls expose
`IsDropDownOpen` for programmatic access.

## Replace the visual layout

All five controls support a WPF `ControlTemplate`. Use these part names to
retain the built-in editor and keyboard behavior.

| Control | Template contract |
| --- | --- |
| NumberBox | TextBox `PART_Input`, RepeatButtons `PART_Increase` and `PART_Decrease` |
| AutoCompleteBox | TextBox `PART_Input`, ListBox `PART_Results`, bind the popup to `IsDropDownOpen` two-way |
| MultiSelectComboBox | ToggleButton `PART_Arrow`, Panel `PART_Chips`, ListBox `PART_Options`, Popup `PART_DropDown`. Bind the popup and toggle to `IsDropDownOpen` two-way |
| Field | Present `Editor`, `Caption`, `HelpText` and `ErrorMessage` from the templated parent |
| PropertyGrid | Bind an ItemsControl to `Rows` on the templated parent |
