# Input controls

Install [`TypedXaml.Wpf.Controls`](Controls.md) and declare
`xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"`
on the view. The [typed suggestion examples](#typed-suggestions) also use
`xmlns:tx="urn:typed-xaml"`. Use [`AutoCompleteBox`](#autocompletebox) for
one selection or [`MultiSelectComboBox`](#multiselectcombobox) for several.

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
For example, `Draft` can hold a `Line`. Its attributes come from
`System.ComponentModel.DataAnnotations`.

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
| Enum or nullable enum | ComboBox with individual values and a blank choice for nullable values |
| `DateTime`, `DateTime?` | DatePicker for the date portion |
| `DateTime` or `DateTime?` with `[DataType(DataType.DateTime)]` | DateTimePicker for date and time |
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

Declare one `Editor` per property you want to customize. In a typed scope,
`SelectedObject="{Bind Draft}"` lets the compiler check `Editor.For` against
the draft's properties. Use one property name, without a path or method
call. Ordinary WPF bindings keep runtime resolution. For programmatic
overrides, the last entry wins. Automatic editors for boxed value types
are read-only because an edit would update only the boxed copy.

A template receives the property owner as its data context. Supply the binding and any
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

`Value` is a nullable decimal and binds two-way by default. The unfocused
box displays the current culture's number format. Focusing the editor shows
the stored number. Enter or leaving the editor commits the value and clamps
it to the configured range. Empty input commits null. Escape restores the
previous value.

Outside a form, malformed input also restores the previous value. Inside
[`ui:Form`](Forms.md#save-or-discard-edits), invalid text stays visible and
blocks Save until the user corrects or discards it.

Up and Down step by a positive `Increment` (default `1`). Set
`IsInteger="True"` for whole numbers. In integer mode, fractional steps
round up to the next whole step. A bound value outside the limits stays in
the model until the user enters a number. The editor shows the nearest
limit with a warning, and `IsOutOfRange` is true.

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
Editing the text clears the selection. Empty or whitespace-only text clears
the results. Down opens suggestions, including when the text is empty.
Move with Up or Down, choose with Enter, and close with Escape.

## MultiSelectComboBox

~~~xml
<ui:MultiSelectComboBox ItemsSource="{Bind Teams}" DisplayMemberPath="Name"
                        IsSearchable="True"
                        SelectedItems="{Bind AssignedTeams, Mode=OneWay}" />
~~~

Bind `SelectedItems` one-way to a mutable `IList` such as an initialized
`ObservableCollection<T>`. A getter-only property works because the control
edits the collection in place. Collection change notifications keep
the chips and list in sync with external edits. Filtering the available items
keeps hidden selections in the model and restores their selection when
the filter clears. To permanently remove a selection, remove it from
`SelectedItems` or click its chip. Null, fixed-size and read-only selections
disable editing.
Use Down on the arrow button to open the list, Space to toggle a choice,
and Enter or Escape to close it. Both selection controls expose
`IsDropDownOpen` for programmatic access.

Set `IsSearchable="True"` to filter local choices as you type. Down moves
from search into the list. Up on the first choice returns to search.
`SearchText` keeps the query across openings and binds two-way by default.
Local search is off by default.

## Typed suggestions

In 3.11 both controls infer the item type from a direct `ItemsSource="{Bind …}"`
or a typed suggestion method. The compiler checks simple and dotted
`DisplayMemberPath` values and compatible `{Bind}` selections. An incompatible
selection reports `TX0248`. For example,
`DisplayMemberPath="Company.Name"` reads the name directly during search and
uses an empty string when `Company` is null. Ordinary WPF `{Binding}`, dynamic
items and paths changed at runtime retain runtime lookup.

For remote data, supply `SuggestAsync` in place of `ItemsSource`. It enables
search automatically on `MultiSelectComboBox`. The provider determines what
matches and returns results in display order.

~~~xml
<ui:AutoCompleteBox SuggestAsync="{tx:Handler FindBorrowersAsync}"
                    DisplayMemberPath="Name" Delay="250"
                    SelectedItem="{Bind Borrower, Mode=TwoWay}" />
<ui:MultiSelectComboBox SuggestAsync="{tx:Handler FindBorrowersAsync}"
                        DisplayMemberPath="Name"
                        SelectedItems="{Bind AssignedBorrowers, Mode=OneWay}" />
~~~

Declare an accessible instance method on the typed view model. It takes a
string and a cancellation token. The task can return an array, typed list
or `IEnumerable<T>`. Use stable item equality across searches so that a
previously selected borrower is recognized when it reappears.

~~~csharp
public Task<IReadOnlyList<Borrower>> FindBorrowersAsync(
    string query, CancellationToken token) => directory.SearchAsync(query, token);
~~~

The delay applies only to asynchronous requests and defaults to 200 ms.
Opening `MultiSelectComboBox` starts the delay even with an empty query.
Decide what the provider should return for that case.
`AutoCompleteBox` waits for nonblank text or the Down key.

In code-behind, assign the delegate directly. The following example uses
an `AutoCompleteBox` named `cityBox`.

~~~csharp
cityBox.SuggestAsync = async (query, token) =>
    await directory.FindCitiesAsync(query, token);
cityBox.SuggestionFailed += (_, error) => ShowError(error.Message);
~~~

Typing a new query, dismissing the popup or unloading the control cancels
pending work. Late results and errors are discarded even if the provider
ignores cancellation. `Suggestions` holds the current search results.
`SearchState` is `Idle`, `Loading`, `Ready`,
`Empty` or `Failed`. The default popup announces loading, no matches and
errors through a polite live region. `SuggestionFailed` exposes the exception
without showing its details to the user.

### Local search cost

On Windows x64 with .NET 10.0.16, an `AutoCompleteBox` filtered 50,000
items using a typed one-time source. Each row below covers 144 queries per
version across four processes, alternating the package and path order.
The benchmark checks the number, identity and order of the matches.

| Display path | 3.10 median | 3.11 median | 3.11 p95 | Median bytes per query, 3.10 → 3.11 |
| --- | ---: | ---: | ---: | ---: |
| `Name` | 12.06 ms | 1.02 ms | 1.26 ms | 5,200,384 → 304 |
| `Company.Name` | 22.17 ms | 1.02 ms | 1.30 ms | 12,800,384 → 304 |

These measurements cover setting `Text` and reading `Suggestions` on the
UI thread. The controls were unhosted. Popup creation, rendering and remote
requests are outside the timings. The six queries returned zero, one or
1,000 results. Larger result sets allocate more space for matches.

To repeat the [benchmark](../tests/SuggestionSearchBenchmark/Program.cs),
build once per package version in a fresh output directory. For local
packages, set `RestoreSources` to the folder containing both packages.

~~~powershell
$version = '3.11.0'
$out = "E:\TestSpace\typed-xaml-wpf\suggestions-$version"
dotnet build tests/SuggestionSearchBenchmark/SuggestionSearchBenchmark.csproj -c Release --artifacts-path $out "-p:BenchmarkPackageVersion=$version"
$app = Join-Path $out 'bin/SuggestionSearchBenchmark/release/SuggestionSearchBenchmark.dll'
dotnet $app
dotnet $app --reverse
~~~

## Replace the visual layout

All five controls support a WPF `ControlTemplate`. Use these part names to
retain the built-in editor and keyboard behavior.

| Control | Template contract |
| --- | --- |
| NumberBox | TextBox `PART_Input`, RepeatButtons `PART_Increase` and `PART_Decrease` |
| AutoCompleteBox | TextBox `PART_Input`, ListBox `PART_Results`, Popup `PART_DropDown`, optional TextBlock `PART_Status`. Bind the popup to `IsDropDownOpen` two-way |
| MultiSelectComboBox | ToggleButton `PART_Arrow`, Panel `PART_Chips`, ListBox `PART_Options`, Popup `PART_DropDown`. Bind the popup and toggle to `IsDropDownOpen` two-way. For search, bind TextBox `PART_Search` to `SearchText` with `UpdateSourceTrigger=PropertyChanged` and include TextBlock `PART_Status` |
| Field | Present `Editor`, `Caption`, `HelpText` and `ErrorMessage` from the templated parent |
| PropertyGrid | Bind an ItemsControl to `Rows` on the templated parent |
