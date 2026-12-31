# Conditional and repeated content

Use these directives inside a view with `x:Class` and
`xmlns:tx="urn:typed-xaml"`. Give each branch one visual child. A panel
can group several controls.

| What changes? | Use |
| --- | --- |
| A Boolean condition | [`tx:If` or `tx:Load`](#create-a-subtree-only-when-needed) |
| The items in a collection | [`tx:For`](#repeat-a-visual-for-each-item) |
| An enum or scalar value | [`tx:Switch`](#switch-on-an-enum-string-or-value) |
| The CLR type of an object | [`tx:Match`](#match-on-a-runtime-type) |
| A task's status or result | [`tx:Await`](#await-a-taskt-directly-in-xaml) |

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

When the condition is false, the host shows `tx:Else` if present and
collapses otherwise. Bind a public Boolean property on a notifying model
or use an expression that returns `bool`. For `bool?`, write `IsReady == true`.

```xml
<tx:If When="{= HasSelection &amp;&amp; !IsBusy}">
    <Button Content="Edit" Command="{tx:Call Edit()}" />
</tx:If>
```

The condition stays live even if the view defaults to one-time bindings.
The child inherits the view's data context.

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

Both forms use a WPF `ContentControl` that stays in the parent panel.
Changing the condition removes the old template's visuals. Store edits in
the model or use `Visibility` to keep the controls alive. Restore keyboard
focus separately.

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
the template can disappear before that update.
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

`Loans` belongs to the outer model. `Borrower` belongs to each loan.
The optional `tx:Empty` branch uses the outer model when the collection
has no items.

WPF observes inserts and removals from `ObservableCollection<T>`. Use
notifying rows for live edits. The generated `ItemsControl` provides no
selection or automatic virtualization. For a large collection, use a
[virtualized list](SimpleXaml.md#virtualize-grouped-lists).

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

For an enum, use a member name in `Is`. An unknown name produces
[TX0218](Diagnostics.md#tx0218). An unmatched value shows `tx:Default` if
present and collapses the host otherwise.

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

Use `tx:Match` when `CurrentPage` can hold several view-model types.
Declare `vm` as the namespace containing those types.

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

The first matching `tx:When` wins. Bindings in that branch use the matched
type, so `OrderNumber` must belong to `OrderDetailViewModel`. A null or
unmatched value shows `tx:Default` with the outer model, or clears the
host if there is no default.

Put derived types before their base class or interface. [TX0218](Diagnostics.md#tx0218)
reports duplicate, unreachable and incompatible cases. Use a closed type
that C# can test with `is`. For nullable values, match the underlying type.

Switching records within one branch reuses the visual and updates its
`DataContext`. Switching branches can preserve one simple display tree per
branch, but discards editors. Bind draft text to the record so it survives
either change. To choose a template using Boolean conditions on one model,
use [`tx:Match.Cases`](SimpleXaml.md#show-a-different-template-for-each-state).

## Await a `Task<T>` directly in XAML

```xml
<tx:Await Task="{tx:Bind LoadOrderTask}">
    <tx:Loading>
        <TextBlock Text="Loading order..." Opacity="0.6" />
    </tx:Loading>
    <tx:Error>
        <Button Content="Retry" Command="{tx:Call Reload()}" />
    </tx:Error>
    <tx:Canceled>
        <TextBlock Text="Order loading canceled." />
    </tx:Canceled>
    <tx:Loaded>
        <TextBlock Text="{tx:Bind CustomerName}" />
    </tx:Loaded>
</tx:Await>
```

Expose a stored `Task<T>` property. You can also write `Task="LoadOrderTask"`.
The generated status and result bindings can each read the property, so
start the operation in your model and return the same task from the getter.
Raise `PropertyChanged` when replacing the task. The view follows the new
task and ignores the previous task's completion.

| Task state | Branch | Binding source |
| --- | --- | --- |
| Pending | `tx:Loading` | Outer model |
| Succeeded | `tx:Loaded` (required) | Result of type `T` |
| Faulted | `tx:Error` | Outer model |
| Canceled | `tx:Canceled`, falling back to `tx:Error` | Outer model |

If no branch applies, the host collapses. The app owns cancellation and
exception handling. For a single label or status value, use
[`tx:Async`](SimpleXaml.md#show-an-async-result-and-command-state).

## Check bindings in Visual Studio

With the Quick Actions extension, use **List Members** inside a
binding, hover over a property, or press **F12** to open its C# declaration.
The condition on `tx:If` or `tx:Load` offers Boolean properties.
`Each` and `tx:Empty` use the outer model. The item visual in `tx:For` uses
the inferred row type.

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

Run the view to check creation, recycling and dispatcher timing. These
behaviors are outside the [Designer preview](EditorCompatibility.md#editor-verification).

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
