# Conditional and repeated content

These experimental 2.0 forms require a class-backed WPF view. Use the
`urn:typed-xaml` namespace for `tx`. The examples keep explicit prefixes so
they also work when compact syntax is off.

## Create a subtree only when needed

```xml
<tx:If When="{tx:Bind HasSelection}">
    <Border Padding="8">
        <TextBlock Text="{tx:Bind Name}" />
    </Border>
</tx:If>
```

Use one public Boolean property on a notifying model. The condition stays
live even if the view defaults to one-time bindings. The child inherits
the view's data context. Use a panel to group several children.

You can put `tx:Load` directly on the visual instead.

```xml
<Border Grid.Row="1" tx:Load="{tx:Bind HasSelection}">
    <TextBlock Text="{tx:Bind Name}" />
</Border>
```

Both forms compile to a WPF `ContentControl` and a triggered
`ControlTemplate`. The host remains in the parent panel. When the condition
is false, WPF collapses the host and removes the template. The next true
condition creates new visuals. Store edits in the model if they should
survive. Use `Visibility` when local control state needs to survive
hiding. Restore keyboard focus separately.

- The template has its own name scope. The view cannot use fields for
  named children inside it. Keep references local to the template.
- Direct `tx:Load` moves standard Grid, DockPanel, Canvas and Panel placement
  attributes to the host. Put layout constraints on `tx:If` explicitly
  when the parent measures the host. Avoid these forms where a parent
  requires a particular child type.
- For an existing `ContentControl`, use
  [the explicit deferred template](SimpleXaml.md#load-a-view-section-when-it-is-needed).
  Its `tx:ContentControl.Load` directive still requires an inline template.

## Repeat a visual for each item

```xml
<tx:If When="{tx:Bind ShowLoans}">
    <tx:For Each="{tx:Bind Loans}">
        <TextBlock Text="{tx:Bind Borrower}" />
    </tx:For>
</tx:If>
```

`Loans` belongs to the outer model. `Borrower` belongs to each loan.
The compiler uses the same item type inference as a WPF `ItemsControl`
with an inline `DataTemplate`. WPF observes inserts and removals from
`ObservableCollection<T>`. Use notifying rows for live edits. A simple
`ItemsControl` does not provide selection or automatic virtualization.
Use a [virtualized list](SimpleXaml.md#virtualize-grouped-lists) for a large
collection.

## Two-way function bindings

```xml
<TextBox Text="{tx:Bind FormatKm(DistanceMeters), BindBack=ParseKm,
               UpdateSourceTrigger=PropertyChanged, ValidatesOnExceptions=True}" />
```

`BindBack` requests `TwoWay` when neither the binding nor the view specifies
a mode. An explicit `Mode` or `tx:Scope.DefaultBindMode` wins. For example,
on a one-time view add `Mode=TwoWay` to this binding. Existing
[method and validation rules](SimpleXaml.md#write-an-edited-value-back-through-a-method)
still apply.
