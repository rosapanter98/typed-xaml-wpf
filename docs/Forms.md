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

- **Save** or **Ctrl+S** commits text that is still being typed, checks errors and awaits the validator. With `SaveCommand` alone, `TrySaveAsync()` returns whether it dispatched the command. Keep editing disabled while writing. After persistence succeeds, replace `Edit` or call `AcceptChanges()`. Use [an awaited save](#save-before-switching) when the form needs to know whether the write succeeded.
- `FocusFirstError()` and the validation summary open the tab that holds the editor. For a form named `Editor`, use `<Button Content="Review errors" FocusFirstError="Editor" />` to call the same method from XAML.
- **Cancel** or **Escape** requests discard. `TryDiscard()` returns false if the user declines. `Cancel()` restores the tracked field values directly. A child editor can consume Escape first.
- **Enter** advances from a single-line text box when `EnterMovesNext` is enabled. Multiline editors keep their normal behavior.

`IsDirty` tracks editable Field values and pending input. Snapshots are shallow. Use a separate draft for nested object replacement, mutable collections or edits outside those fields. Use `INotifyPropertyChanged` for changes made in code.

Removing a Field from the form also stops tracking it. Its earlier edits no longer count toward `IsDirty`, and `Cancel()` does not restore them. Hide a Field with `Visibility` to keep it tracked. Fields in a `PropertyGrid` stay tracked when it switches categories.

`ConfirmDiscard` guards the owner window's close and the form's discard action. Supply `DiscardPrompt` for a custom decision or a headless host.

## Protect a draft when switching rows

Use `ui:Form.GuardSelection` when a read-only grid selects a record for a separate editor. The view model creates the next draft when its `Selection` setter runs.

```xml
<Grid Rows="*,Auto">
    <DataGrid ItemsSource="{Bind Checkouts}" IsReadOnly="True"
              SelectionMode="Single" IsSynchronizedWithCurrentItem="False"
              SelectedItem="{Bind Selection, Mode=TwoWay, UpdateSourceTrigger=Explicit}"
              ui:Form.GuardSelection="{Binding ElementName=LoanForm}"/>
    <ui:Form x:Name="LoanForm" Row="1" Edit="{Bind Draft}" ConfirmDiscard="True"
             SaveCommand="{Bind SaveCommand}">
        <ui:Field Bind="Borrower"/>
        <ui:Field Bind="Quantity"/>
        <ui:ChangeSummary/>
        <ui:FormActions/>
    </ui:Form>
</Grid>
```

Keep the explicit two-way `SelectedItem` binding. Both `{Bind}` and ordinary
`{Binding}` work with these settings. Even with direct bindings enabled, WPF
keeps the pending selection until the guard allows the source update. An
immediate two-way binding can replace the draft before a prompt can run.
Use single, full-row selection and disable current-item synchronization.
The compiler reports `TX0218` for incompatible literal settings. If you
supply them through a style or a dynamic binding, use the same settings.

With a clean draft the selection changes immediately. With edits, **Keep editing** restores the selected row and preserves pending text, including invalid input. **Discard** reverts the draft and publishes the new selection once. An edited draft stays in place if `ConfirmDiscard` is off. A form with only `SaveCommand` keeps these two choices. Disable it during a write to prevent another selection from interrupting it.

If a row can become unavailable, use a proposed-value `ValidationRule` on
`SelectedItem`. The guard checks those rules before the prompt and again
after confirmation. A newer edit or a different selection during the prompt
cancels the original request.

Keep the selection setter and converter simple. If the setter throws or
`ConvertBack` returns `Binding.DoNothing` after you confirm **Discard**, the
grid restores the source selection. It cannot recover the discarded edits.

Changes initiated by the view model still belong to the application. Check `TryDiscard()` before replacing the draft or removing the selected record. [Checkout](../samples/EquipmentCheckout/Views/LoanWorkspace.xaml) disables search while editing so filtering cannot hide the active row. For an editable or multi-select grid, keep your own selection handler and restore the selection on refusal.

### Save before switching

In 3.8, assign `SaveHandler` to offer **Save**, **Discard** and **Keep editing**. The same handler runs for **Ctrl+S**, the form's Save button and `TrySaveAsync()`. If you also set `SaveCommand`, the form checks its `CanExecute` and calls only the handler. This keeps the application's existing enablement rules without writing twice.

```csharp
LoanForm.SaveHandler = async (value, token) =>
{
    var draft = (CheckoutDraft)value;
    if (!await repository.TrySaveAsync(draft, token))
        return FormSaveResult.Failed("Someone else changed this loan. Reload it and try again.");

    return FormSaveResult.Saved();
};
```

Return `Saved()` only after persistence succeeds. The form accepts the current values as its new baseline. Validation failure, a failed write, an exception or a superseded edit prevents the pending switch. A failure message appears in the validation summary. While `IsSaving` is true the form disables its editors and ignores further selection requests. Honor the cancellation token when the form unloads or the caller cancels.

If the save reloads the rows, add `ui:Form.SelectionKeyPath="Id"` to the guarded grid. Use a readable property path with a stable, unique string or value-type key. Without a key, the destination must still be the same row object. A missing or ambiguous destination after a successful save leaves the refreshed selection in place. If the write also replaces `Edit`, return `FormSaveResult.Saved(newDraft)` with that exact clean draft. See [Checkout's save handler](../samples/EquipmentCheckout/CheckoutViewModel.cs).

For a custom decision, set `LoanForm.SelectionPrompt` to a function that returns `FormSelectionChoice.Save`, `Discard` or `KeepEditing`. An existing `DiscardPrompt` keeps the original two choices unless you supply `SelectionPrompt` too. Closing the window and the Cancel button still use the discard prompt.

### Review changed fields

`ui:ChangeSummary` lists the labels of changed fields, including editors with pending input. A repeated field appears once. If you entered invalid text in one of its editors, the link takes you to that editor. A blank label stays blank on the form. The link and validation message use the field name. Activate a link with the keyboard or mouse to return to its editor, including one in another tab. The summary hides when the form is clean. It displays no old or new field values.

Inside a form the summary finds its owner automatically. To put it in a footer, set `Target` explicitly.

```xml
<ui:ChangeSummary Target="{Binding ElementName=LoanForm}" Header="Unsaved changes"
                  AllowRevert="True"/>
```

In 3.8, `AllowRevert="True"` adds a **Revert** button beside each link. It restores just that property's last accepted value and clears pending input in all editors for the same property, including rejected text. Other edits stay in place. An editor outside a tracked Field can only discard pending input. If the model rejects the old value, the form reports a field error.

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
