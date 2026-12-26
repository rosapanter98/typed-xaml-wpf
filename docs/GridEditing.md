# Editing WPF DataGrid columns

TypedXaml.Wpf 3.5 includes the grid editing work from the 3.4 milestone.
Keep your WPF grid, row model and validation rules. All the examples here
use the core package.

~~~xml
<DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False" Virtualize="True"
          Search="{Bind Search}" RememberLayout="Checkout.Loans" ShowValidation="True">
    <Column Bind="Equipment" Searchable="True" Sort="Ascending" Width="2*" />
    <Column Bind="Borrower" Searchable="True" Filter="{Bind BorrowerFilter}" Editable="True" />
    <Column Bind="SupplierId" Lookup="{Bind Suppliers}" SelectedValuePath="Id" DisplayMemberPath="Name" />
    <Column Bind="Status" Editable="True" />
    <Column Bind="Due" Format="yyyy-MM-dd" Editable="True" />
    <Column Bind="Address.City" Editable="True" />
    <Column Bind="Quantity" Editable="True" Format="N0" Summary="Sum" />
</DataGrid>
~~~

Here `Loans`, `Search`, `BorrowerFilter` and `Suppliers` belong to the view
model. `Bind` on each column names a **row** property. `Id` and `Name`
belong to the **supplier**. The compiler checks all three scopes. With
shorthand disabled use `tx:Column`, `{tx:Bind ...}`, `tx:Items.Virtualize`,
`tx:Items.Search`, `tx:DataGrid.ShowValidation` and `tx:DataGrid.RememberLayout`.
The column options keep their plain names.

## Choose an editor

Generated single-line text and dropdown labels are vertically centered
by default, including in tall rows. The cell border and selection still
fill the row. A custom `Editor` template controls its own alignment. Use a
native WPF column with `ElementStyle` and `EditingElementStyle` when you
want to style both states yourself.

~~~xml
<Column Bind="DailyRate" Editable="True" Format="N2" />
~~~

For a decimal rate of `25.5789` in an English (US) grid, the cell displays
and copies `25.58`. The editor opens with `25.5789`. Committing without
changes preserves the original precision. The same rule applies to integer
and floating-point columns. Clear a nullable number to store `null`.
Invalid input keeps the editor open and the previous value intact.

An enum such as `Status` shows a label until the cell enters
edit mode. The dropdown lists distinct declared values and includes a blank
choice for nullable enums. For combinations of flags use a custom editor.
A path such as `Address.City` needs a writable leaf and reference-type
receivers. A getter-only `Address` works. A missing address blocks editing
and a parent that disappears during an edit blocks commit. Use change
notifications on receivers that can change externally.

| Row property | Editor |
| --- | --- |
| `DateOnly` | Type `2028-02-29` or press F4 to open the calendar. |
| `DateTime` | Edit the date and clock. A date-only change preserves the time, ticks and `Kind`. |
| `DateTimeOffset` | Edit a timestamp such as `2028-02-29 09:30 +01:00`. Omitting the offset preserves the stored offset, or uses local time for a new value. A date-only edit also preserves the clock and fractional seconds. Supply an offset or `Z` to change the zone. |
| `TimeOnly` | Type a 24-hour time such as `09:30` or `09:30:00.1234567`. |
| `TimeSpan` | Use a duration such as `1.12:00:00` for 36 hours. |

Date and time editors use invariant input. `Format` controls display
and copy. Clearing a nullable field writes null. `ShowValidation="True"`
exposes the first WPF error through the tooltip and UI Automation help text
of generated editors and the default grid row. A custom row style or
editing template controls its own feedback.
[See the calendar and nested editor example](../samples/EquipmentCheckout/Verification/GridEditor34Probe.xaml).

## Bind a lookup list

A bound list follows the grid's data context, including
replacement of an observable choices collection. Notify changes to choice
keys and labels so the grid can refresh both the cell and its copied text.
Omit `SelectedValuePath`
to store the whole supplier. A missing choice displays an empty cell and
keeps the stored key. A bound lookup uses a text label outside edit mode.
Key-backed columns sort by key. Whole objects with `DisplayMemberPath`
sort by that path. For example, put `Sort="Ascending"` on a supplier
column with `DisplayMemberPath="Name"` to order the grid by supplier name.
Grid-level `SortBy` reads the row property itself, so use a comparable key there.
A bound lookup with no comparable key or display path disables header sorting.
Copying cells (`Ctrl+C`) from a bound `Lookup` or `Format` column copies the displayed
label or formatted text instead of raw keys or unformatted values unless you
set `ClipboardContentBinding` explicitly.
[See both forms](../samples/EquipmentCheckout/Verification/GridLookup34.xaml).

## Search and sort

Bind `ItemsSource` to a typed collection. Set
`Searchable="True"` on direct string columns to match any of them. Each
`Filter` adds a separate required match on its column. String columns use
case-insensitive trimmed substring matching, key-backed string lookups use
exact matching, and enum, Boolean, or scalar columns (including key-backed
lookups) match exact values when the filter is non-null (`null` shows all
rows). Use `LiveFiltering="True"` for changes to notifying rows. The grid
applies pending search and filter changes after commit or cancellation. Other
controls keep their view of the collection.
Use either column `Searchable` or grid `SearchMembers`. Set `Sort` to
`Ascending` or `Descending` on one or more columns, in priority order,
or declare `SortBy` on the grid.
[See the search boxes and two filters](../samples/EquipmentCheckout/Verification/GridQuery34.xaml).

## Summarize the filtered rows

```xml
<DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
    <Column Bind="Returned" Filter="{Bind ReturnedFilter}" />
    <Column Bind="Quantity" Editable="True" Summary="Sum" Format="0 'units'" />
</DataGrid>
```

A nullable Boolean `ReturnedFilter` selects returned loans, outstanding loans
or both. The header shows the total quantity for all rows that pass the filter,
including rows outside the viewport. The total follows committed edits,
collection changes and `INotifyPropertyChanged` notifications along the bound
path. Use `LiveFiltering` if changes should also move rows into or out of the view.

`Count` counts rows and ignores the column format. `Sum` and `Avg` (or
`Average`) require numbers. `Min` and `Max` require comparable values.
These four operations skip null values and use the column's display format.
With no values, the sum is zero and the average and extrema are blank.
A summary supplies its own header template, so omit `HeaderTemplate`.
[See the Checkout example](../samples/EquipmentCheckout/Verification/Grid35Probe.xaml).

## Remember the layout

Give each grid a unique, stable literal key. On unload or
window close, the generated helper saves column order, width and visibility to a small
per-user file under `%LOCALAPPDATA%\TypedXaml\<app>`. It stores column
identifiers and layout values only. Restoration matches unique
`SortMemberPath` values or binding paths, so translated headers are safe.
Columns without a unique path are skipped. Bound widths and visibility
stay in control, and a bound display index prevents reordering.
Change the key to start a fresh layout.
[See the saved layout example](../samples/EquipmentCheckout/Verification/GridLayout34Probe.xaml).

## Zero-allocation direct cells

In 3.6, enabling `<TypedXamlDirectBindings>true</TypedXamlDirectBindings>`
automatically compiles eligible compact `<Column Bind="..." />` definitions on
class-backed Native views into a generated `DataGridTextColumn` subclass with
no per-cell WPF `BindingExpression`.

- **Eligible columns:** Single-hop `Bind` properties on the row type that are
  `string`, `bool` (when not rendered as a checkbox column), enums without a
  custom `TypeConverter`, numeric types, or `Format`-formatted numeric and
  temporal (`DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`) types—provided
  the column does not use a `Lookup`, custom `Editor`, or automatic column
  editor (`Editable="True"` on dates/times, enums, or formatted numbers).
- **Runtime behavior:** Realized cells observe `INotifyPropertyChanged` weakly,
  detach on unload, coalesce background-thread notifications onto the
  dispatcher, honor `ElementStyle` and column font/foreground settings, and
  reformat culture-sensitive values when the cell's `Language` changes.
- **Fallback:** Columns that use `Lookup`, `Editor`, nested paths, checkboxes,
  or automatic editors keep their standard compiled column path automatically.
