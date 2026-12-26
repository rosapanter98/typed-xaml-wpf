# Edit a draft in WPF

Use the core package to [track changes in stock WPF inputs](#track-unsaved-input) or [edit grid cells](#edit-grid-cells). For a draft with built-in validation, Save and Cancel, use the optional [Controls](Controls.md) form.

## Track unsaved input

In 3.5, bind `tx:Form.IsDirty` to a writable, non-nullable `bool` property
on a notifying view model. The binding is two-way even in a one-way scope.
Declare `xmlns:tx="urn:typed-xaml"` in the view.

```xml
<StackPanel tx:Form.IsDirty="{Bind IsDirty}">
    <TextBox Text="{Bind Borrower, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
    <CheckBox Content="Returned" IsChecked="{Bind Returned, Mode=TwoWay}" />
</StackPanel>
```

The tracker compares input values with the values captured on load. Editing
marks the form dirty immediately, even when a text binding writes on focus loss.
Returning every input to its original value clears the flag. After a successful
save, set `IsDirty = false` and raise `PropertyChanged` to accept the current
values. This also works while the tab is unloaded. If a hidden tab briefly
loses its data context and reconnects to the same unsaved draft, the original
baseline still applies. Binding a different draft starts a new baseline.
Your code still owns validation, persistence and undo.

Use a panel, border, group box, scroll viewer, user control or window as the
container. The tracker compares text, passwords, toggles, selections, dates
and range inputs. It captures new inputs when they join the form and stops
counting removed inputs. A multi-select list compares the full selection
regardless of selection order. Nested trackers own their inputs. Grid rows,
tree items and template parts are excluded.

## Save or discard edits

```xml
<ui:Form x:Name="LoanForm" Edit="{Bind Draft}" SaveCommand="{Bind SaveCommand}"
         ConfirmDiscard="True" EnterMovesNext="True">
    <ui:Section Header="Loan details">
        <ui:Field Bind="Borrower"/>
        <ui:Field Bind="Quantity" Min="1" Max="99" Unit="pcs"/>
    </ui:Section>
    <ui:ValidationSummary/>
    <ui:FormActions/>
</ui:Form>
```

Declare `xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"` on the view. The form binds to the view model. Its children see the draft. With `Edit="{Bind Draft}"` the compiler checks field paths against the declared draft type. Use `Mode=OneTime` for a fixed draft on a non-notifying source. An ordinary WPF `{Binding}` supplies no compile-time draft type.

For a quick editor, replace the section and its fields with `AutoGenerate="True"` on the form. This uses [PropertyGrid](InputControls.md) and its supported properties. For custom buttons, bind to the form's `SubmitCommand` and `DiscardCommand` by element name.

- **Save** or **Ctrl+S** commits text that is still being typed, checks errors, awaits the validator and invokes the enabled save command. `TrySaveAsync()` returns whether it dispatched the command. After persistence succeeds, replace `Edit` or call `AcceptChanges()`. Keep editing disabled while writing.
- `FocusFirstError()` and the validation summary open the tab that holds the editor. For a form named `Editor`, use `<Button Content="Review errors" FocusFirstError="Editor" />` to call the same method from XAML.
- **Cancel** or **Escape** requests discard. `TryDiscard()` returns false if the user declines. `Cancel()` restores the tracked field values directly. A child editor can consume Escape first.
- **Enter** advances from a single-line text box when `EnterMovesNext` is enabled. Multiline editors keep their normal behavior.

`IsDirty` tracks editable Field values and pending input. Snapshots are shallow. Use a separate draft for nested object replacement, mutable collections or edits outside those fields. Use `INotifyPropertyChanged` for changes made in code.

Removing a Field from the form also stops tracking it. Its earlier edits no longer count toward `IsDirty`, and `Cancel()` does not restore them. Hide a Field with `Visibility` to keep it tracked. Fields in a `PropertyGrid` stay tracked when it switches categories.

`ConfirmDiscard` guards the owner window's close and the form's discard action. It does not intercept arbitrary view-model assignments. Before changing selection, call `TryDiscard()` and restore the selected row on refusal. [Checkout](../samples/EquipmentCheckout/Views/LoanWorkspace.xaml.cs) uses a one-way selection binding for that reason. Supply `DiscardPrompt` for a custom decision or a headless host.

## Validate before saving

Assign a validator that returns a collection of `FormError` values. The optional member name matches a field path. Selecting that message moves focus to the editor.

```csharp
LoanForm.Validator = async (value, token) =>
{
    var draft = (CheckoutDraft)value;
    if (await IsBlockedAsync(draft.Borrower, token))
        return new[] { new FormError("Choose another borrower.", nameof(draft.Borrower)) };
    return Array.Empty<FormError>();
};
```

Editing or replacing a draft supersedes the pending check. The form exposes `IsValidating`, `Errors` and `HasErrors`. It includes editor errors and reported `INotifyDataErrorInfo` errors. The summary reads errors from each Field editor. The summary also checks WPF validation errors in the visual tree of a custom Field editor template. Set `NotifyOnValidationError=True` on nested bindings for live summary updates and `UpdateSourceTrigger=PropertyChanged` to validate as you type. Templates own the timing of writes. Report errors in separate popup windows through the draft or validator. Use the awaited validator for checks that must finish before a save. Only the application knows when background model checks finish.

[Checkout](../samples/EquipmentCheckout/CheckoutViewModel.cs) checks for a changed loan before saving. A second writer can still race that check. Enforce concurrency at the database when lost updates matter.

## Confirm a command

```xml
<ui:ConfirmButton Content="New checkout" Command="{Bind NewCheckoutCommand}"
                  ConfirmWhen="{Binding IsDirty, ElementName=LoanForm}"
                  Title="Discard changes?" Message="Start a new checkout?"
                  ConfirmText="Discard"/>
```

Confirmation defaults to on and requires a visible owner window. Cancelling or changing the button’s data context while the dialog is open suppresses both Click and command execution. Calling the command directly bypasses this button.

## Edit grid cells

```xml
<DataGrid ItemsSource="{Bind Loans}" CanUserAddRows="False">
    <Column Bind="SupplierId" Lookup="{StaticResource Suppliers}"
            DisplayMemberPath="Name" SelectedValuePath="Id"/>
    <Column Bind="Quantity" Editor="{StaticResource QuantityEditor}"/>
</DataGrid>
```

Both options here use a static resource and default to editable. Bind a writable row property. Omit `SelectedValuePath` to store the selected object. A read-only lookup can display the same key elsewhere.

In 3.5 you can [bind the lookup list](GridEditing.md#bind-a-lookup-list) with `Lookup="{Bind Suppliers}"` from the grid's view model. The compiler also checks paths on resource lists when it can infer the item type.

`Editor` supplies a DataTemplate whose data context is the entire row. Bind its editor to the property you want to write. The column's `Bind` supplies the display text. Use `IEditableObject` to roll back live updates on row cancellation. See the [complete example](../samples/EquipmentCheckout/Verification/LoanColumns26.xaml).

Use one of `Lookup`, `Editor` or `Format` per column. These compile to WPF columns without an additional runtime assembly.
