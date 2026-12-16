# Navigation, dialogs and notifications

Use the optional [controls package](Controls.md) and declare `xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"` on the view.

## Show status without interrupting input

```xml
<StackPanel>
    <ui:StatusBadge Text="On loan" Severity="Warning" HorizontalAlignment="Left"/>
    <ui:InfoBar Message="{Binding SaveError}" Severity="Error" IsOpen="{Binding HasSaveError}"/>
    <ui:NotificationHost x:Name="Receipts"/>
</StackPanel>
```

Use a badge for a label, an info bar for a dismissible state and a notification host for a sequence of messages. Severity can be `Information`, `Success`, `Warning` or `Error`. The default accessible name includes severity and text. Info bars and notifications announce changes as polite live regions. Closing an info bar writes back through a two-way `IsOpen` binding, so bind it to a writable property. The bubbling `Dismissed` event fires when `IsOpen` changes from true to false. Read `Message` in the handler before the host advances to the next notification.

```csharp
Receipts.Show("Return recorded.", Severity.Success);
Receipts.Show("Check the missing charger.", Severity.Warning, TimeSpan.Zero);
```

Call `Show` on the UI thread. Messages stay in order. The default timeout is five seconds. Moving the pointer over the host or focusing it pauses dismissal. The full timeout restarts when both leave. Use `TimeSpan.Zero` to keep a message visible until dismissed. `Dismiss()` advances to the next message. `Clear()` and unloading the host discard the queue.

In the 2.7 preview, add an action to a queued message. The action uses WPF command routing and `CanExecute`. It stays available until dismissal. The next message gets its own action or hides the button.

~~~csharp
Receipts.ShowAction("Loan removed", "Undo", UndoCommand, loanId, duration: TimeSpan.Zero);
~~~

For a persistent `InfoBar`, set `ActionText`, `ActionCommand` and optionally `ActionParameter`.

## Confirm with an owned window

```csharp
var confirm = new ContentDialog
{
    Title = "Return laser level?",
    Body = "It will be available for checkout again.",
    PrimaryText = "Return"
};
if (await confirm.ShowAsync(this, cancellationToken))
    ReturnEquipment();
```

Call from a visible WPF window on its dispatcher. The dialog must be outside the visual tree. `Body` accepts text or a WPF element. The modal inherits the owner's data context and uses any `Theme` declared directly in the owner's resources or its merged dictionaries.

The primary button returns `true`. Cancel, Escape and closing the title bar return `false`. These choices raise `Completed` once. Canceling the token closes the modal, cancels the task and skips `Completed`. Handle `OperationCanceledException` when the caller needs to distinguish cancellation from dismissal.

`ShowAsync` queues a native WPF modal window. Use `await` to keep the dispatcher available. For synchronous UI code use `ShowDialog(this)`. The same instance can be reused after the call completes.

## Navigate and offer alternate actions

```xml
<ui:NavigationView ItemsSource="{Binding Pages}" SelectedItem="{Binding CurrentPage}"
                   PaneWidth="160" NavigationItemTemplate="{StaticResource PageLabel}"/>
```

The navigation list handles arrow keys and writes selection back by default. Define a WPF data template for each page type or set `PageTemplate` to use one template for all pages.

```xml
<ui:SplitButton Text="Save" Command="{Binding SaveCommand}">
    <ui:SplitButton.Menu>
        <ContextMenu>
            <MenuItem Header="Save a copy" Command="{Binding DuplicateCommand}"/>
        </ContextMenu>
    </ui:SplitButton.Menu>
</ui:SplitButton>
```

Alt+Down or F4 opens the menu even when the primary command cannot execute. The menu follows the button's data context unless it has its own local value.

## Replace a template

Set the WPF `Template` property. Keep these parts for built-in actions.

| Control | Template contract |
| --- | --- |
| `ContentDialog` | `Button` elements named `PART_Confirm` and `PART_Cancel` receive default and cancel behavior while hosted. |
| `InfoBar` and `NotificationHost` | A `ButtonBase` named `PART_Dismiss` closes the message. |
| `SplitButton` | A `ButtonBase` named `PART_More` opens the menu. Bind the primary button's `Command` and `CommandParameter` to the templated parent. |
| `NavigationView` | Bind the list's `SelectedItem` two-way to the templated parent. The default `PART_Rail` list needs no code-behind. |
| `StatusBadge` | Bind to `Text` and `Severity`. No named parts are required. |
