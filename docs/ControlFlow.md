# Conditional and repeated content

These control-flow forms require a class-backed WPF view. Use the
`urn:typed-xaml` namespace for `tx`. The examples keep explicit prefixes so
they also work when compact syntax is off.

## Create a subtree only when needed

```xml
<tx:If When="{tx:Bind HasSelection}">
    <Border Padding="8">
        <TextBlock Text="{tx:Bind Name}" />
    </Border>
    <tx:Else>
        <TextBlock Text="Select an item to inspect." Opacity="0.6" />
    </tx:Else>
</tx:If>
```

`<tx:Else>` is optional. When omitted, the host collapses and destroys its
template while the condition is false. When `<tx:Else>` is present, the host
stays visible and swaps cleanly between the two typed `ControlTemplate`s.

Bind one public Boolean property on a notifying model, or combine conditions
with a Boolean expression in 3.8. The expression must return `bool`. Handle
`bool?` explicitly, for example with `IsReady == true`.

```xml
<tx:If When="{= HasSelection &amp;&amp; !IsBusy}">
    <Button Content="Edit" Command="{tx:Call Edit()}" />
</tx:If>
```

Both conditions stay live even if the view defaults to one-time bindings.
The child inherits the view's data context. Use a panel to group several
children.

When the expression shares the view's data context, optional
[active branch tracking](Upgrade3.md#skip-updates-from-inactive-branches)
can skip changes to `IsBusy` while `HasSelection` is false. It works on
eligible `tx:If` and `tx:Load` conditions. WPF still creates and removes
the child.

You can put `tx:Load` directly on the visual instead.

```xml
<Border Grid.Row="1" tx:Load="{= HasSelection &amp;&amp; !IsBusy}">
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

### Keep pending text when a branch closes

By default, a two-way `TextBox.Text` binding updates its source when the
editor loses focus. If the condition changes while someone is typing,
the template can disappear before that update. In 3.9,
[TX0246](Diagnostics.md#tx0246) points to the affected text binding.

If the model accepts partial input, update it as the user types.

```xml
<tx:If When="{tx:Bind HasSelection}">
    <TextBox Text="{tx:Bind Notes, UpdateSourceTrigger=PropertyChanged}" />
</tx:If>
```

For text that needs validation as a whole, such as an unfinished amount,
commit the edit before changing the condition or use `Visibility` to keep
the editor and its text. With `UpdateSourceTrigger=Explicit`, the app owns
the commit. The compiler leaves the binding's update timing unchanged.

## Repeat a visual for each item

```xml
<tx:If When="{tx:Bind ShowLoans}">
    <tx:For Each="{tx:Bind Loans}">
        <TextBlock Text="{tx:Bind Borrower}" />
        <tx:Empty>
            <TextBlock Text="No active loans." Opacity="0.6" />
        </tx:Empty>
    </tx:For>
</tx:If>
```

`<tx:Empty>` is optional and binds to the outer model when the collection has no items.

## Switch on an enum, string, or value

```xml
<tx:Switch Value="{tx:Bind Status}">
    <tx:Case Is="Loading">
        <TextBlock Text="Loading..." />
    </tx:Case>
    <tx:Case Is="Error">
        <TextBlock Text="{tx:Bind ErrorMessage}" />
    </tx:Case>
    <tx:Default>
        <TextBlock Text="{tx:Bind Summary}" />
    </tx:Default>
</tx:Switch>
```

When `Value` binds to an enum, every `<tx:Case Is="...">` is validated against the enum's members at compile time (`TX0218`). `<tx:Default>` is optional; without it, unmatched values collapse the host.

### Check for missing enum cases (3.8)

Set `Exhaustive="True"` on individual switches where a new enum value needs
its own UI. For example, if `Status` can be `Loading`, `Ready` or `Error`,
this view reports [TX0245](Diagnostics.md#tx0245) for `Error`.

```xml
<tx:Switch Value="{tx:Bind Status}" Exhaustive="True">
    <tx:Case Is="Loading"><TextBlock Text="Loading..." /></tx:Case>
    <tx:Case Is="Ready"><TextBlock Text="{tx:Bind Summary}" /></tx:Case>
    <tx:Default><TextBlock Text="Unknown state" /></tx:Default>
</tx:Switch>
```

The warning checks each distinct named enum value. An alias covers the same
value as its original name. In an exhaustive switch, declaring both as
separate branches produces `TX0218`. A nullable enum uses its underlying values.
`Default` can still handle null and unknown numbers, and the check still
requires an explicit case for every named value. Flags, object and string
properties, converters and formatted selectors skip the coverage check.

With the matching Visual Studio extension, put the caret in the opening
`tx:Switch` tag and choose **Ctrl+. → Add missing enum cases**. You can start
from `<tx:Switch Value="{tx:Bind Status}" Exhaustive="True" />`.
Review the preview and replace each generated `<Border />` with your UI.
**Each new case displays an empty branch until you fill it**, even for a
value that previously displayed the fallback. One Undo removes the generated
cases. Switches without the opt-in keep their existing behavior.

## Match on a runtime type

Use `<tx:Match>` to switch views based on the runtime CLR type of a bound
property—for example, a polymorphic navigation `Page` or discriminated
view-model hierarchy.

```xml
<tx:Match Value="{tx:Bind CurrentPage}">
    <tx:When Type="vm:HomePageViewModel">
        <TextBlock Text="{tx:Bind WelcomeMessage}" />
    </tx:When>
    <tx:When Type="vm:OrderDetailViewModel">
        <TextBlock Text="{tx:Bind OrderNumber}" />
    </tx:When>
    <tx:Default>
        <TextBlock Text="{tx:Bind EmptyMessage}" Opacity="0.6" />
    </tx:Default>
</tx:Match>
```

Each `<tx:When Type="...">` branch matches with C# `is` checks in declaration
order and requires exactly one visual child:

- **Automatic type narrowing:** Inside each `<tx:When Type="...">` branch, the
  compiler sets the branch's `DataContext` type to `Type`, so every `{tx:Bind}`
  or `{Bind}` inside it is compile-time checked against the matched type.
- **Optional `<tx:Default>`:** Accepts one visual child and no attributes, and
  inherits the **outer** `DataContext` type. When omitted, `null` or unmatched
  values clear the host's content.
- **Compile-time checks (`TX0218`):** Each `Type` must be a closed, non-static,
  non-ref-struct type (match `T`, not `Nullable<T>`). The compiler reports
  branch types that can never match the static type of `Value` (when no
  converter is used), duplicate `<tx:When>` types, and unreachable branches
  shadowed by an earlier broader base class or interface.
- **In-place updates:** When `Value` changes to a new instance that hits the
  same branch, the existing visual is reused and its `DataContext` is updated
  in place without re-instantiating the template.

In 3.10, a match host can also keep one inactive display tree per eligible
branch. A simple panel with bound text can be reused when you switch back.
An editor, custom control or styled tree takes the regular WPF path.
Switching to a different branch discards an editor. Unloading and reloading
the active view with the same data context keeps it.

Bind draft text to the record if it needs to follow a particular record.
Switching between two records of the same type can keep the active control,
and removing a parent can clear an inherited data context.

`<tx:Match>` requires an inline child of a class-backed WPF view and compiles
to a stock `ContentControl` with keyed `DataTemplate` resources (zero runtime
DLLs). Use `<tx:Switch>` when matching enum or scalar values, and
[`tx:Match.Cases`](SimpleXaml.md#show-a-different-template-for-each-state) when
matching Boolean conditions on the same model.

## Await a `Task<T>` directly in XAML

```xml
<tx:Await Task="{tx:Bind LoadOrderTask}">
    <tx:Loading>
        <TextBlock Text="Loading order..." Opacity="0.6" />
    </tx:Loading>
    <tx:Error>
        <Button Content="Retry" Command="{tx:Call Reload()}" />
    </tx:Error>
    <tx:Loaded>
        <TextBlock Text="{tx:Bind CustomerName}" />
    </tx:Loaded>
</tx:Await>
```

`<tx:Await>` observes any `Task<T>` property using the compiled `{tx:Async}` helper (zero runtime DLLs). `<tx:Loading>` and `<tx:Error>` are optional and bind to the outer model; `<tx:Loaded>` automatically infers its `DataContext` type as **`T`** so every binding inside it is compile-time checked against the awaited result.

`<tx:Error>` appears if the task faults or is cancelled. Without it, the host collapses in both cases.

`Loans` belongs to the outer model. `Borrower` belongs to each loan.
The compiler uses the same item type inference as a WPF `ItemsControl`
with an inline `DataTemplate`. WPF observes inserts and removals from
`ObservableCollection<T>`. Use notifying rows for live edits. A simple
`ItemsControl` does not provide selection or automatic virtualization.
Use a [virtualized list](SimpleXaml.md#virtualize-grouped-lists) for a large
collection.

## Check bindings in Visual Studio

In the 2.8 Quick Actions extension, use **List Members** inside a
binding, hover over a property, or press **F12** to open its C# declaration.
The condition on `tx:If` or `tx:Load` offers Boolean properties.
`Each` uses the outer model. Bindings inside `tx:For` use the inferred row.

```xml
<tx:For Each="{tx:Bind Loans}">
    <Border tx:Load="{tx:Bind HasThumbnail}">
        <Image Source="{Binding Thumbnail}" tx:Image.Phase="1" />
    </Border>
</tx:For>
```

Here `HasThumbnail` and `Thumbnail` belong to the loan. For the experimental
[deferred image](SimpleXaml.md#defer-thumbnail-bindings), invoke **List Members**
explicitly on the direct WPF path. The extension needs a known model type
and a valid phase directive. It leaves ordinary image completion to WPF.

The headless editor tests check these lookups and diagnostics. The Designer
schema describes the controls but does not reproduce creation, recycling or
dispatcher timing. Rebuild and run the view after changing these directives.
See [editor coverage](EditorCompatibility.md#editor-verification).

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
