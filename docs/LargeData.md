# Paged grids and live readings

Use the optional **TypedXaml.Wpf.Controls** package with version 3.10
or later. The core compiler still works without a runtime assembly.

| What the app needs | What to use |
| --- | --- |
| All rows already fit in memory | [Regular grid columns](GridEditing.md) with `Virtualize="True"` to limit WPF containers |
| A large read-only result, with search or sort handled by a provider | `PagedRows<T, TKey>` and `ui:Paging` |
| The newest complete reading from a worker | `LatestSnapshot<T>` |
| Every update, including edits, alarms and commands | Keep the application's normal event handling |

## Page a read-only grid

Construct the view on the grid's dispatcher. Choose a key that uniquely
identifies a record across queries. This example loads pages of 128 records
and keeps up to six pages in its cache.

```csharp
using TypedXaml.Wpf.Controls;

public sealed record Loan(int Id, string Equipment, string Borrower);

public sealed class LoanList : IDisposable
{
    public PagedRows<Loan, int> Loans { get; }

    public LoanList(IGridPageSource<Loan, int> source)
    {
        Loans = new PagedRows<Loan, int>(source, loan => loan.Id,
            pageSize: 128, cachePages: 6);
    }

    public void Dispose() => Loans.Dispose();
}
```

In a view whose data context is that `LoanList`, declare
`xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"`.
The view model keeps the same `Loans` collection, so a one-time binding
to it is sufficient. The collection itself notifies the grid of changes.

```xml
<Grid Rows="Auto,Auto,*">
    <TextBox x:Name="Filter" AutomationProperties.Name="Filter loans" />
    <TextBox x:Name="Find" Row="1" AutomationProperties.Name="Find loan" />
    <DataGrid x:Name="Results" Row="2" ItemsSource="{Bind Loans, Mode=OneTime}"
              IsReadOnly="True" CanUserAddRows="False" SelectionMode="Single"
              Virtualize="True" ui:Paging.Enabled="True"
              ui:Paging.Search="{Binding Text, ElementName=Filter}"
              ui:Paging.Find="{Binding Text, ElementName=Find}">
        <Column Bind="Id" Header="Id" />
        <Column Bind="Equipment" Header="Equipment" />
        <Column Bind="Borrower" Header="Borrower" />
    </DataGrid>
</Grid>
```

Each item is a `PagedRow<Loan>`. Its `Index` is zero-based. Its `Value`
can be null while the page loads. `IsLoading` and `Error` let a template
indicate progress or failure. A delayed response updates the same wrapper
so WPF can keep the row container. The view may retain selected or visible
rows outside the cache. Avoid copying the entire view to a list.

For compact columns on a known `PagedRows` source, `Bind="Equipment"`
and `Bind="Value.Equipment"` both read the loan. `Index`, `IsLoading`,
`Error` and `Value` name properties of the wrapper. Write `Value.Index`
to read a loan property also called `Index`. Keep the `Value.` prefix
on ordinary WPF bindings and inside templates.

### Search, find and sort

- `ui:Paging.Search` changes which rows the provider returns. For a
  200 ms delay, add a notifying `SearchText` property to the view model.
  Use `Text="{Binding SearchText, UpdateSourceTrigger=PropertyChanged, Delay=200}"`
  on the editor and replace the grid's element binding with
  `ui:Paging.Search="{Binding SearchText}"`.
- `ui:Paging.Find` scrolls to a match in the current result. With the
  grid focused, F3 and Shift+F3 move forward and backward without
  changing the selection. `Paging.GetMatchIndex(Results)` returns the
  zero-based match or `-1`.
- Click a column header to request a provider sort. Both forms of the
  equipment column send `Equipment`. The grid restores a single selected
  row by key when it still exists in the new result.
- Use `await Paging.RefreshAsync(Results)` after a data change. Use
  `await model.Loans.LoadAsync(index)` to request a particular row or
  retry a failed page. Check for null and inspect `model.Loans.Error`.

Keep row virtualization on and give the grid a finite height. Edit a
selected record in a separate form. Local filtering, summaries and editing
can require access to unloaded records. The compiler flags incompatible
compact options with [TX0250](Diagnostics.md#tx0250).
Check custom styles and cell templates yourself. A control inside a
template can still write through its own two-way binding.

### Select a record by key

Combining `SelectedValue` with a nonempty `SelectedValuePath` can make WPF
visit every row when the grid loads or refreshes. This includes
`Mode=OneWayToSource` and `SelectedValue="{x:Null}"`. If you only need to
observe selection, bind `SelectedItem` and read the selected row's `Value`.
To select a record by key, ask the provider for the row on the grid's
dispatcher after the initial query completes.

```csharp
if (await model.Loans.LoadByKeyAsync(id, cancellationToken) is { } row)
{
    Results.SetCurrentValue(DataGrid.SelectedItemProperty, row);
    Results.ScrollIntoView(row);
}
```

The view rechecks the key after loading the page. A missing or moved
record, cancellation, a newer key lookup or a failed request can all
return null. Check `model.Loans.Error` for a provider failure. A successful
key lookup, including a missing key, clears a previous key lookup failure.
Separate page, search or refresh errors remain visible.

For a [guarded form](Forms.md#save-before-switching), use the normal
explicit two-way `SelectedItem` binding to a `PagedRow<Loan>` property.
Keep the same `PagedRows` instance and await `Paging.RefreshAsync(Results)`
in the save handler if the write changes the query results. The guard
uses the provider key to find the requested row even if it moved to
another page. A missing destination or a newer draft stops the switch.

### Implement the provider

The [working SQLite provider](../tests/PagedGridBenchmark/LoanStore.cs)
uses an immutable database and a stable key. The package itself has no
database dependency. Implement these methods for your own storage.

| `IGridPageSource<Loan, int>` method | Provider responsibility |
| --- | --- |
| `ReadAsync(query, offset, count, token)` | Return `GridPage<Loan>` containing the filtered total and exactly the requested range, shortened only at the end. |
| `FindAsync(query, text, startIndex, backwards, token)` | Return the index of a match in the same ordered result. Start at the supplied index, include it and wrap once. Return null if there is no match. |
| `LocateAsync(query, key, token)` | Return the current index of the unique key, or null if absent. |

All three methods return `ValueTask` results. `GridQuery` supplies the
search text, sort member and direction. Allow only recognized sort members,
parameterize query values and add a unique tie-breaker. Decide how case,
accents and wildcards should work in the provider. The example treats
`%` and `_` literally.

Requests and the key selector can run on workers. Keep the selector
thread-safe. Use independent connections or another
concurrency-safe data source, and observe the cancellation token. The view
limits concurrent reads and ignores superseded results. The provider must
keep pages of one query consistent. For changing data, use a stable snapshot
or revision in your data layer and refresh after a change. Discard cached
counts when the underlying data changes. A failed refresh leaves the last
successful result visible.

## Show the latest reading

Create the feed on the UI thread. Publish an immutable object containing
all fields that belong together. A newer publication can replace one
waiting for the dispatcher. The application still owns every event that
must be recorded.

```csharp
using TypedXaml.Wpf.Controls;

public sealed record Reading(string Label, bool Online);

public sealed class Dashboard : IDisposable
{
    public LatestSnapshot<Reading> Feed { get; } = new(new Reading("Waiting", false));

    public void Receive(string label, bool online) =>
        Feed.Publish(new Reading(label, online));

    public void Dispose() => Feed.Dispose();
}
```

In a typed `Dashboard` view, scope a panel to the current reading.

```xml
<StackPanel DataContext="{Bind Feed.Current}">
    <TextBlock Text="{Bind Label}" />
    <TextBlock Text="{= Online ? &quot;Online&quot; : &quot;Offline&quot;}" />
</StackPanel>
```

The compiler infers the reading type on supported panels. A default
display binding to an immutable property reads it once per snapshot.
An explicit `Mode=OneWay` still requires change notifications. If the
view model can replace `Feed` itself, notify when it changes.

`Publish` accepts calls from workers and returns the publication number.
On the owning dispatcher, `Current` and `Revision` identify the delivered
reading. A reentrant publication waits until the current notification
finishes. `GetStatistics()` reports publications, deliveries, replacements,
dispatcher posts and discarded pending values. Stop producers and dispose
the feed when its owner closes. A call after disposal throws
`ObjectDisposedException`.

See the [hidden WPF consumer](../tests/LatestSnapshotSmoke) and the
[performance measurements](BindingComparison.md#large-grids-and-live-readings-in-310) for the workloads.
