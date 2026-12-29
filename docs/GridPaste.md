# Paste or fill a block of cells in a WPF DataGrid

Install [TypedXaml.Wpf.Controls](Controls.md) 3.8 or later and bind
`ui:GridPaste.Handler` to a `GridPasteHandler` delegate. Select the first
destination cell and press **Ctrl+V**. An active text editor or filter
box keeps its normal paste behavior.

~~~xml
<Grid xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"
      xmlns:tx="urn:typed-xaml" xmlns:local="clr-namespace:EquipmentCheckout.Verification"
      Rows="*,Auto">
    <DataGrid x:Name="Allocations" tx:RowType="local:AllocationDraft"
              ItemsSource="{Binding Current.Rows}"
              ui:GridPaste.Handler="{Binding Paste, Mode=OneTime}"
              CanUserAddRows="False">
        <Column Bind="Requested" Editable="True" />
        <Column Bind="Available" Editable="True" />
    </DataGrid>
    <TextBlock Row="1"
               Text="{Binding ElementName=Allocations, Path=(ui:GridPaste.Error).Description}" />
</Grid>
~~~

The grid checks the rectangle and converts every field before calling the
handler once. **The application owns the transaction.** Validate the whole
proposal, including your normal business rules, and publish one replacement
or use a database transaction. Return an error before changing anything if
the proposal fails. The control never invokes row setters, runs editor
validation rules or tries to undo application writes.

## Fill down from the top row (3.9)

Add `ui:GridPaste.FillDown="True"` to enable **Ctrl+D**. This shortcut
requires a handler and defaults to off. Use cell selection to fill individual
columns or keep WPF's whole-row selection to fill every visible column.

~~~xml
<DataGrid x:Name="Allocations" tx:RowType="local:AllocationDraft"
          ItemsSource="{Binding Current.Rows}"
          ui:GridPaste.Handler="{Binding Paste, Mode=OneTime}"
          ui:GridPaste.FillDown="True" SelectionUnit="Cell"
          SelectionMode="Extended" CanUserAddRows="False">
    <Column Bind="Requested" Editable="True" />
    <Column Bind="Available" Editable="True" />
</DataGrid>
~~~

Select one rectangle at least two rows tall. The first row in sorted,
filtered view order supplies the values, even if you selected it last.
The handler receives one proposal for the remaining rows in view and
visible column order. A three-row, two-column selection proposes four
changes. Hidden columns are skipped. Rejection leaves the selection and
current cell in place.

Fill reads each source property once. Keep getters free of side effects.
If a getter silently changes another property, the proposal can still
contain the earlier value. A decimal displayed as `25.58`
can fill as `25.5789`. Dates keep their time, enums keep their type and a
lookup using `SelectedValuePath` copies the bound key. The handler is
responsible for checking whether a key is valid for each destination.
No text conversion or clipboard access occurs. Call
`GridPaste.TryFillDown(grid)` for a button or application command. It
requires the same handler and works with the shortcut disabled.

Both source and destination columns need a direct, writable scalar
property of the same type. Active edits, gaps, duplicate target members,
changed rows or columns, and repeated references to a selected item in
the view reject the operation before the handler runs. To detect repeated
items, fill scans the current view once, including rows outside the
viewport. It does not scroll or create cell editors.

## Validate the proposed rows together

In the [Checkout allocation example](../samples/EquipmentCheckout/Verification/CheckoutAllocationPaste.cs),
both quantities can change in the same paste. Check the requested quantity
against the **proposed** availability. For example, the second row of
`8\t10\n9\t7` exceeds the available stock. The application rejects the
entire paste. Correcting the last quantity to `12` publishes both rows and
their totals once.

~~~csharp
public GridPasteHandler Paste => Apply;

private GridPasteError? Apply(IReadOnlyList<GridPasteCell> cells)
{
    var next = (AllocationDraft[])Current.Rows.Clone();
    var positions = new Dictionary<object, int>(next.Length, ReferenceEqualityComparer.Instance);
    for (var index = 0; index < next.Length; index++)
        if (!positions.TryAdd(next[index], index))
            return new GridPasteError("An allocation appears twice.");

    foreach (var row in cells.GroupBy(cell => cell.Item, ReferenceEqualityComparer.Instance))
    {
        if (!positions.TryGetValue(row.Key, out var index))
            return new GridPasteError(row.First(), "This allocation has changed.");

        var item = next[index];
        var requested = row.FirstOrDefault(c => c.Member == nameof(item.Requested));
        var available = row.FirstOrDefault(c => c.Member == nameof(item.Available));
        var quantity = (int?)requested?.Value ?? item.Requested;
        var capacity = (int?)available?.Value ?? item.Available;
        if (quantity < 0 || quantity > capacity)
            return new GridPasteError(requested ?? row.First(), "Check the requested quantity.");

        next[index] = new AllocationDraft { Requested = quantity, Available = capacity };
    }
    Current = new Sheet(next);
    return null;
}
~~~

This example uses two integer properties, reference identity for each
allocation and a notifying `Current` property. The proposal is read-only.
Its `Item` references point to the actual rows. Stage changes separately
and complete the handler synchronously.

## Text paste mapping and errors

- Paste starts at `CurrentCell` and follows the sorted, filtered view and
  visible column order, including rows outside the viewport. Each proposed
  cell exposes `Item`, `Member`, the converted `Value`, and zero-based
  `RowIndex` and `DisplayIndex`. Hidden columns can leave gaps in display indices.
- Fields are tab-separated. Quote fields containing tabs, line breaks or
  quotes and double an embedded quote. A final line break is optional.
- Use editable [compact columns](GridEditing.md) or WPF text and checkbox
  columns bound to a single writable property. Strings keep their text.
  Numeric fields use the binding's converter culture or the grid's
  `Language`. Boolean fields accept `true`, `false`, `1` and `0`.
  An empty field clears a nullable value. Use a three-state checkbox for
  nullable Boolean values. Paste rejects misplaced group separators, decimal
  values that would round, non-finite floating-point values and nonzero
  numbers that would underflow to zero.
- Use the row's inherited data context. A displayed text or checkbox cell
  bound to another object or an explicit null is rejected. Before layout or
  outside the viewport, WPF exposes the same `Binding.Source` for an implicit
  row and `Source={x:Null}`. Paste assumes the row in that case. Mark columns
  that intentionally bind to null as read-only.
- Text paste rejects lookups, enums and dates. Both operations reject
  read-only cells, templates, custom converters and nested property
  paths. The grid rejects malformed or
  uneven rows, duplicate destinations, changed targets, active row edits
  and rectangles that extend beyond existing rows or visible columns.
- `GridPaste.GetError(grid)` reports the first failure. Its `Description`
  includes one-based locations when available. The grid announces errors
  to UI Automation listeners and clears the error after a successful paste.

To use the same checks without the clipboard, call
`GridPaste.TryPaste(grid, "8\t10\n9\t12")`. It returns `true` only when the
handler accepts the proposal. Set the handler to `null` to remove the paste command.

Return a `GridPasteError` for expected failures. Unexpected application
exceptions from the handler propagate to the caller of `TryPaste` or
`TryFillDown`. The routed commands report a failure and ask the user to
check the values before retrying,
since a handler may already have written data.
