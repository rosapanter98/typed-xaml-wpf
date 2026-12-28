# Collection views and column formats in 2.5

For per-column search, nested filters, lookup labels and calculated totals
in 3.7, see [grid editing](GridEditing.md#search-and-sort).

Use a stock WPF `ListBox`, `ListView` or `DataGrid` with a typed `ItemsSource` in a class-backed view. Each query gets a private view, so two controls can show the same rows in different orders.

~~~xml
<DataGrid ItemsSource="{Bind Employees}" IsReadOnly="True"
          SortBy="Department, Name desc" LiveSorting="True"
          GroupBy="Region, Department" LiveGrouping="True"
          Filter="Active" Search="{Bind Query}" SearchMembers="Name, Department"
          LiveFiltering="True">
    <Column Bind="Name" />
    <Column Bind="HourlyRate" AutoHeader="True" Format="N2" />
    <Column Bind="StartDate" Header="Started" Format="yyyy-MM-dd" />
</DataGrid>
~~~

With compact syntax disabled, use `ItemsSource="{tx:Bind Employees}"`, `tx:Items.SortBy`, `tx:Items.GroupBy`, `tx:Items.LiveSorting` and the same `tx:Items.` prefix for the other query options. Write `<tx:Column Bind="HourlyRate" Format="N2" />` and declare `xmlns:tx="urn:typed-xaml"`.

## Order and grouping

`SortBy` reads keys from left to right. Employees in the same department appear in descending name order. Each key defaults to ascending and can end in `asc` or `desc`. Clicking a sortable grid header still changes the WPF sort order.

`GroupBy` creates outer region groups and department subgroups. Use WPF `GroupStyle` to customize headers. Both lists require public readable row properties. A property can appear in both lists but only once in each. The compiler rejects empty keys, dotted paths and sort directions in a group list.

## When rows change

Collection notifications handle additions and removals. To update a row's position or visibility after a property changes, implement `INotifyPropertyChanged` on the row and enable the corresponding option. Each accepts a literal `True` or `False` and defaults to off.

| Option | Requires | Effect |
| --- | --- | --- |
| `LiveSorting` | `SortBy` | Reorders rows when a sort key changes. |
| `LiveGrouping` | `GroupBy` | Moves rows when a group key changes. |
| `LiveFiltering` | `Filter` or `Search` with `SearchMembers` | Checks the Boolean filter and searched properties again. Hidden rows can reappear. |

WPF applies changes on the dispatcher. A change to the view model's search term still updates the query without live filtering. During a grid edit, a new term waits for commit or cancellation.

Use an `ObservableCollection<T>` for a WPF list view with live shaping. If a view lacks support for one live option, it keeps the ordinary query for that operation. The compiler rejects known view, view factory and binding list sources. A shared view or binding list hidden behind a general collection type passes through unchanged at runtime.

## Formatting cells

`Format` takes a .NET format specifier for a read-only text column. WPF formats the value using the binding culture and retains the original property for sorting. For example, `N2` displays `1234.5` as `1,234.50` with US English formatting. Dotted paths work for these columns.

Omit braces and composite placeholders. The compiler rejects empty formats, markup extensions, checkbox columns and editable columns with `Format`. The value type determines which format specifiers work at runtime. Use a native WPF column for a converter or a composite format. Version 2.8 adds [lookup lists and editing templates](Forms.md#edit-grid-cells).
