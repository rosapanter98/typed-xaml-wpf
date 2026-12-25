# Editing WPF DataGrid columns

These additions are in development for **3.4**. The core package supplies
them. You can keep your existing WPF grid, row model and validation rules.

~~~xml
<DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False" Virtualize="True"
          Search="{Bind Search}" RememberLayout="Checkout.Loans" ShowValidation="True">
    <Column Bind="Equipment" Searchable="True" Sort="Ascending" Width="2*" />
    <Column Bind="Borrower" Searchable="True" Filter="{Bind BorrowerFilter}" Editable="True" />
    <Column Bind="SupplierId" Lookup="{Bind Suppliers}" SelectedValuePath="Id" DisplayMemberPath="Name" />
    <Column Bind="Status" Editable="True" />
    <Column Bind="Due" Format="yyyy-MM-dd" Editable="True" />
    <Column Bind="Address.City" Editable="True" />
    <Column Bind="Quantity" Editable="True" />
</DataGrid>
~~~

Here `Loans`, `Search`, `BorrowerFilter` and `Suppliers` belong to the view
model. `Bind` on each column names a **row** property. `Id` and `Name`
belong to the **supplier**. The compiler checks all three scopes. With
shorthand disabled use `tx:Column`, `{tx:Bind ...}`, `tx:Items.Virtualize`,
`tx:Items.Search`, `tx:DataGrid.ShowValidation` and `tx:DataGrid.RememberLayout`.
The column options keep their plain names.

## Choose an editor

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
| `DateTimeOffset` | Edit a timestamp such as `2028-02-29 09:30 +01:00`. A date-only change preserves an existing offset. |
| `TimeOnly` | Type a 24-hour time such as `09:30` or `09:30:00.1234567`. |
| `TimeSpan` | Use a duration such as `1.12:00:00` for 36 hours. |

Date and time editors use invariant input. `Format` affects the display
only. Clearing a nullable field writes null. `ShowValidation="True"`
exposes the first WPF error through the tooltip and UI Automation help text
of generated editors and the default grid row. A custom row style or
editing template controls its own feedback.
[See the calendar and nested editor example](../samples/EquipmentCheckout/Verification/GridEditor34Probe.xaml).

## Bind a lookup list

A bound list follows the grid's data context, including
replacement of an observable choices collection. Omit `SelectedValuePath`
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
`Filter` adds a separate required match on its column: string columns use
case-insensitive trimmed substring matching, key-backed string lookups use
exact matching, and enum, Boolean, or scalar columns (including key-backed
lookups) match exact values when the filter is non-null (`null` shows all
rows). Use `LiveFiltering="True"` for changes to notifying rows. The grid
applies pending search and filter changes after commit or cancellation. Other
controls keep their view of the collection.
Use either column `Searchable` or grid `SearchMembers`. Set `Sort` to
`Ascending` or `Descending` on one or more columns, in priority order,
or declare `SortBy` on the grid. Add `Summary="Count"`, `"Sum"`, `"Avg"`,
`"Min"`, or `"Max"` on a column to display a live aggregate in its header
that updates automatically as rows are filtered, added, removed, or edited
and formats with the column's `Format`.
[See the search boxes and two filters](../samples/EquipmentCheckout/Verification/GridQuery34.xaml).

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
