# Editing WPF DataGrid columns

Keep your WPF grid, row model and validation rules. All the examples here
use the core package. In 3.6, [direct display cells](#direct-display-cells)
also follow nested properties such as `Address.City`.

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

## Combine rapid wheel input

Add `CoalesceWheel="True"` to an existing virtualized WPF grid in a class-backed
view. With shorthand disabled use `tx:DataGrid.CoalesceWheel="True"`.

~~~xml
<DataGrid ItemsSource="{Bind Loans}" Virtualize="True" CoalesceWheel="True">
    <Column Bind="Equipment" />
    <Column Bind="Quantity" Editable="True" />
</DataGrid>
~~~

The first complete row movement runs immediately. During a burst the generated
handler accumulates the wheel distance and requests a new position roughly every
16 ms. Partial notches add up using the Windows wheel setting. This can change
how far a high-resolution wheel moves the grid. Clicking or pressing a key
cancels any remaining delayed movement so it cannot move the target afterwards.

The option is off by default. It handles unmodified wheel input over the stock
virtualized row presenter in item scrolling mode. Nested scroll viewers, grouped
grids, custom row panels and pixel scrolling keep their WPF handling. Existing
columns, templates, selection and editors stay in place. Leave this off if the
grid already handles wheel gestures or needs every intermediate scroll event.

## Choose an editor

Generated single-line text and dropdown labels are vertically centered
by default, including in tall rows. In 3.8 generated Boolean checkboxes
also stay centered during display and editing. The cell border and selection still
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

## Paste cells

With the optional Controls package, a [grid paste handler](GridPaste.md)
receives typed proposals for the whole rectangle in the current view order.
The application checks cross-row rules and owns the transaction. An editor
that already has focus keeps its ordinary paste behavior.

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

The operations in this section use a local collection. If loading every
row is too expensive, [page through a provider](LargeData.md#page-a-read-only-grid)
with the optional Controls package.

Bind `ItemsSource` to a typed collection. In 3.7, a single search box can
match a nested customer name or a supplier label, even when a loan stores
only the supplier ID. [See the working example](../samples/EquipmentCheckout/Verification/Grid37Probe.xaml).

~~~xml
<DataGrid ItemsSource="{Bind Loans}" Search="{Bind Search}" LiveFiltering="True">
    <Column Bind="Customer.Name" Searchable="True" />
    <Column Bind="Customer.Address.City" Filter="{Bind CityFilter}" />
    <Column Bind="SupplierId" Lookup="{Bind Suppliers}" SelectedValuePath="Id"
            DisplayMemberPath="Name" Searchable="True" Filter="{Bind SupplierFilter}" />
</DataGrid>
~~~

Search matches any searchable string column. Each `Filter` adds a required
match. Text matching ignores case and trims the search term. A missing
customer or address cannot match an active condition on that path.
Use `LiveFiltering="True"` and raise `PropertyChanged` on the row and nested
objects so changes can bring hidden rows back into view.

For a key-backed lookup, search requires a bound list and a string
`DisplayMemberPath`. It follows changes to the list and its notifying
labels. The column's `Filter` and sort still use the stored key. String keys
match exactly, including case. Enum, Boolean and other scalar filters also
match exactly. Clear a filter with `null`. An empty or whitespace-only
string also clears the filter, including a filter on a string key.

The grid applies pending search and filter changes after commit or
cancellation. Other controls keep their view of the collection.
Use either column `Searchable` or grid `SearchMembers`. Set `Sort` to
`Ascending` or `Descending` on one or more columns, in priority order,
or declare `SortBy` on the grid.

For 3.5 and 3.6, use direct row properties for column filters and direct
string properties for search. [See the search box and two text filters](../samples/EquipmentCheckout/Verification/GridQuery34.xaml).

## Find a row without hiding the others

In 3.9, set `SearchMode="Find"` on a `DataGrid` to keep neighboring rows
visible while you search. Omitting `SearchMode` or setting it to `Filter`
keeps the usual behavior of hiding rows that do not match.

~~~xml
<Grid Rows="Auto,*">
    <TextBox Text="{Bind Search, UpdateSourceTrigger=PropertyChanged}" />
    <DataGrid Row="1" ItemsSource="{Bind Loans}" Search="{Bind Search}" SearchMode="Find">
        <Column Bind="Equipment" Searchable="True" />
        <Column Bind="Customer.Name" Searchable="True" />
        <Column Bind="SupplierId" Lookup="{Bind Suppliers}" SelectedValuePath="Id"
                DisplayMemberPath="Name" Searchable="True" />
    </DataGrid>
</Grid>
~~~

Typing scrolls the first match into view and outlines its row. A custom
control template needs an `AdornerLayer` to show the outline. With focus
in the grid, press `F3` for the next matching row or `Shift+F3` for the
previous one. Navigation wraps in either direction and leaves focus and
selection unchanged. Finish or cancel a row edit before navigating.
Clear the search to remove the outline.

Keep the default `DataGridRowsPresenter` when using column virtualization.
If a custom virtualizing panel replaces it and row headers take up space,
WPF can leave cells blank or fail during layout. Find then announces the
match and outlines it when the row loads, without scrolling the grid.
For a plain `VirtualizingStackPanel` with row headers, omit the `Virtualize`
shorthand and use `EnableRowVirtualization="True"` together with
`EnableColumnVirtualization="False"`.

Both modes require `Search` and either `Searchable` columns or a list of
direct string properties in `SearchMembers`. Find follows the current sort
order and searches only rows that pass the other filters. In Find mode,
`LiveFiltering="True"` needs a separate row or column filter, and
`DeferFilterRefresh="True"` needs a column filter or a filter header.
[See the example with quantity limits](../samples/EquipmentCheckout/Verification/Grid39Probe.xaml).

## Filter from the column headers

In 3.8, set `FilterHeaders="True"` to add a text box to string columns
and a dropdown to enum and Boolean columns, including nullable and nested
properties. The title still sorts the column. A summary shares that title
row and reflects the filtered rows.

~~~xml
<DataGrid ItemsSource="{Bind Loans}" FilterHeaders="True" LiveFiltering="True">
    <Column Bind="Customer.Name" Header="Customer" Summary="Count" />
    <Column Bind="Status" />
    <Column Bind="Returned" />
    <Column Bind="Customer.Address.City" FilterHeader="False" />
    <Column Bind="SupplierId" Lookup="{Bind Suppliers}" SelectedValuePath="Id"
            DisplayMemberPath="Name" Filter="{Bind SupplierFilter}" />
</DataGrid>
~~~

To show just one filter, omit the grid option and set `FilterHeader="True"`
on the column. Automatic headers skip lookups, calculations, other data types
and columns with a bound `Filter`. Use a bound `Filter` when the view model
should own or save the filter value. All active conditions share the grid's
private view and work alongside `Search`.

Press **Esc** inside a filter or select **×** to clear it. To clear all
header filters in this grid, press **Ctrl+Shift+Delete** inside a filter
or right-click **×** and choose **Clear all header filters**. Search text
and bound filters stay in place. Header values survive scrolling and
header recreation. `RememberLayout` does not save them.

With filter headers, the grid combines changes to search and filters in
the same dispatcher turn into one refresh. Set `DeferFilterRefresh="False"`
to apply changes immediately, or `DeferFilterRefresh="True"` to batch a
grid that only uses search and bound column filters. A pending edit still
delays the refresh until commit or cancellation.

In 3.9, set `FilterHeaderDelay="120"` on the grid to wait 120 ms after
typing stops in a generated text header. The default is zero. **Enter**
applies the text immediately. Clearing it cancels any pending update.
Dropdowns and view-model filters still respond immediately using the
last applied text. Use [Debounce](SimpleXaml.md#debounce-a-text-edit)
on your own search box if you also want to delay that binding.

Use this option when each letter refreshes a large view. Fewer refreshes
leave the dispatcher available for typing, at the cost of a wait after
the last letter. [Replay the typing measurement](../samples/EquipmentCheckout/README.md#measure-header-typing).

If the source turns out to be an existing collection view or an
`IBindingList` at runtime, the grid leaves it alone and disables the header
editors. With headers or deferred refresh enabled, a recoverable error
reading a row's filter value excludes that row from the current results.

On mutable or observable lists the grid keeps a filter even when every
header is clear, so adding or replacing an item with `null` cannot expose
a null row. With only header filters, a fixed read-only list without change
notifications can avoid WPF's filtered copy after a check for null items.
That check can still scan the list.

## Filter a range of numbers or dates

In 3.9, use `FilterMin` and `FilterMax` to show loans with a minimum
quantity or a due date between two dates. Both endpoints are inclusive.

~~~xml
<DataGrid ItemsSource="{Bind Loans}" DeferFilterRefresh="True">
    <Column Bind="Quantity" FilterMin="{Bind MinimumUnits}" />
    <Column Bind="Due" FilterMin="{Bind FromDate}" FilterMax="{Bind ThroughDate}"
            Format="yyyy-MM-dd" />
</DataGrid>
~~~

For an `int` quantity and a `DateOnly?` due date, use `int?` for
`MinimumUnits` and `DateOnly?` for the two dates on the view model.
The compiler checks that each bound has the same underlying type as the
row property. The grid compares the original values before formatting.

Omit a bound or set it to `null` to leave that end open. A row with a
missing value or parent, such as a missing `Customer` in `Customer.Limit`,
matches only when both ends are open. A minimum above the maximum matches
no rows. Use a range on a numeric or `DateOnly` property without a
`Lookup`, `Filter` or `FilterHeader="True"` on that column.

Range changes share the grid's private view with other filters. Set
`DeferFilterRefresh="True"` to apply two changes in one dispatcher turn.
Use `LiveFiltering="True"` to follow changes to notifying row properties.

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

If all summary columns use `Count`, the grid updates the count from rows
that enter or leave the view. Editing a value without changing membership
does no counting work. Each occurrence of a matching row counts, even if
two entries refer to the same object. Null rows and the new-item placeholder
are excluded. A view reset, such as applying a new filter, rebuilds the count.

In 3.10 a named change to one of several summarized values can update
only the affected columns in that block of rows. For example, changing
`Quantity` can leave an independent `UnitPrice` total alone. Calculations
that use both still need to run. Raise a notification for each affected
property, including calculated values. An empty property name asks the
grid to refresh all values for that row.

A summary supplies its own header template, so omit `HeaderTemplate`.
If you move a column in code to another grid with the same row type,
its summary follows the destination view. In a grid that did not declare
summaries, tracking starts when the column header loads.
[See the Checkout example](../samples/EquipmentCheckout/Verification/Grid35Probe.xaml).

In 3.7 a read-only column can summarize a calculation directly. These headers
show the total charge and the average fee for the filtered rows. Both work
with WPF and direct display bindings.

```xml
<Column Header="Charge" Bind="{= Quantity * UnitPrice}" Format="N2" Summary="Sum" />
<Column Header="Mean fee" Bind="{= Quantity * Extra?.Fee}" Format="N2" Summary="Avg" />
```

`Sum`, `Avg`, `Min` and `Max` work on numeric expressions over row properties.
They aggregate the original numbers before applying `Format`. A missing
`Extra`, a null fee or a failed decimal division leaves the row out of that
calculation. To include a missing fee as zero, use
`{= Quantity * (Extra?.Fee ?? 0m)}`. Keep nullable values in the expression
or use `??` before converting to a non-nullable type. Reading `Nullable.Value`
or casting a nullable number directly to a non-nullable type produces `TX0218`.
Raise `PropertyChanged` on the row when replacing `Extra` and on the nested
object when changing `Fee`.

`Count` counts matching rows even when the expression produces no value.
For expressions that depend on a named control, a WPF-only change event or
a converter, expose a numeric row property instead. The compiler reports
`TX0218` when it cannot track a requested calculation.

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

## Direct display cells

For a Native view with `x:Class`, set
`<TypedXamlDirectBindings>true</TypedXamlDirectBindings>` in the project.
In 3.6 the compiler can read both simple and dotted paths directly into
a cell's `TextBlock`. The grid keeps its WPF editor, clipboard and sort path.

~~~xml
<DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
    <Column Bind="Equipment" />
    <Column Bind="Customer.Name" Editable="True" />
    <Column Bind="Customer.Address.City" />
    <Column Bind="DailyRate" Format="N2" />
    <Column Header="Total" Bind="{= DailyRate * Quantity}" Format="N2" SortMemberPath="DailyRate" />
    <Column Header="Contact" Bind="{= $'{Customer.FirstName} {Customer.LastName}'}" />
</DataGrid>
~~~

Expression columns (`Bind="{= ...}"`, `{Bind = ...}`, or `{tx:Bind = ...}`)
are read-only. Combining one with `Editable="True"` reports `TX0215`.
Set `Header` and `SortMemberPath` explicitly when needed.

Eligible direct cells evaluate arithmetic, interpolated strings, conditionals
and nested paths such as `Customer.Discount * DailyRate` for display. They
follow changes to the referenced properties, detach from replaced objects
and clear the cell when an intermediate object is missing. On this route,
`Format` and interpolation use the grid's `Language` for display and default
clipboard text. You can supply a custom `ClipboardContentBinding` or handle
`CopyingCellClipboardContent` to change the copied value.

For live updates, implement `INotifyPropertyChanged` on the loan, customer
and address. Raise `PropertyChanged` for `City` when it changes, for `Address`
when the customer moves, and for `Customer` when the loan changes hands.
A UI-thread change to `City` reuses the current customer and address. For a
worker-thread change the cell checks the whole path on the UI thread.
The cell stops listening to the replaced objects. A missing customer leaves
both nested cells blank and prevents editing the name until a customer is
assigned. Read-only columns on a plain record keep their `OneTime` behavior.

Direct text display supports strings, numbers and enums without a custom
`TypeConverter`. Use `Format` for direct display of `DateTime`,
`DateTimeOffset`, `DateOnly` and `TimeOnly`. A change to the grid's
`Language` refreshes culture-sensitive values. The generated
`DataGridTextColumn` honors `ElementStyle` and column font and foreground
settings. Clearing those overrides restores the inherited values.

If you replace a generated column's `Binding` in code, WPF takes over its
display as well as its editor. Before the first display you can also change
the original binding's path or format. Setting `Binding.Source` to `null`
means an explicitly empty source. Set it to `DependencyProperty.UnsetValue`
to use the row again. After first use the binding is sealed. Assign a new
`Binding` to change it then.

Checkboxes, lookups, custom editors and automatic editors for enums, dates,
times and formatted numbers keep their standard column implementation.
WPF also handles paths that need native change events or dependency
properties, and cells whose final property owner implements
`INotifyDataErrorInfo`.

A direct display avoids a WPF `BindingExpression` on the cell's text.
Realizing cells, tracking nested objects and formatting values can still
allocate memory. The cell uses weak listeners, disconnects them on recycling
or unload, and batches worker notifications on the UI dispatcher.
When successive rows show the same text, recycling still switches the
listeners to the new row. On modern .NET, a cell can reuse its last
formatted number when the exact value and read-only culture match.
This preserves decimal scale and the sign of floating-point zero.

In 3.10, direct columns can also reuse short strings for repeating numbers
and dates. The cache is bounded. A continuous stream of distinct prices
still needs new strings. The grid's `Language` controls the displayed text.

For single-line read-only grids, try the optional renderer in a Native project.

~~~xml
<PropertyGroup>
  <TypedXamlDirectBindings>true</TypedXamlDirectBindings>
  <TypedXamlDirectRenderCells>true</TypedXamlDirectRenderCells>
</PropertyGroup>
~~~

Eligible fixed, star and `SizeToHeader` columns draw their text directly. They expose
the full text through UI Automation and can show an ellipsis in a narrow
column. Code that walks the visual tree should not assume that these cells
contain a `TextBlock`. Leave the option off for multiline content.
`Auto`, `SizeToCells`, editable and custom-styled columns keep the standard text display path.
See the [3.10 results](BindingComparison.md#templates-and-read-only-grids-in-310)
and measure with your own font, data and update rate before enabling this option.

Set `TypedXamlDirectBindingsReport` to `true` to see which columns qualified
in the [TX0241 report](Diagnostics.md#tx0241). See the
[scroll and update measurements](BindingComparison.md#direct-cells-and-triggers-in-36)
for simple and dotted paths.
