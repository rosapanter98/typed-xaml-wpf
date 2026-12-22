# Responsive forms and shortcuts

Build adaptive WPF forms with inline labels, validation messages, error navigation, and button shortcuts — keeping your existing WPF controls and styles with no extra runtime DLLs.

## Adaptive columns (`MinColumnWidth`)

Set `MinColumnWidth` and `Spacing` on a `Grid` to automatically fit as many equal columns as the available width allows. Below `532` units (`260 + 12 + 260`), the form stacks into a single column automatically.

```xml
<StackPanel>
    <Grid x:Name="Editor" MinColumnWidth="260" Spacing="12"
          LiveEditing="True" LabelPosition="Left">
        <ComboBox Label="_Equipment" Required="True" ItemsSource="{Bind Equipment}" />
        <DatePicker Label="_Return date" SelectedDate="{Bind ReturnDate}" />
        <TextBox Label="_Quantity" ShowValidation="True"
                 Text="{Bind Quantity, ValidatesOnExceptions=True}" />
    </Grid>
    <ItemsControl ValidationSummary="Editor" />
    <Button Content="Review first error" FocusFirstError="Editor" />
</StackPanel>
```

## Fixed breakpoint (`StackBelow`) and button shortcuts

Use `Columns` + `StackBelow` when you want custom column proportions that collapse to one column below a fixed width. Add `Shortcut` and `ShowShortcut` to bind a keyboard gesture directly on a button and display it in its tooltip.

```xml
<StackPanel>
    <Grid x:Name="Editor" Columns="2*,*" Spacing="12" StackBelow="440" LiveEditing="True">
        <TextBox Label="_Equipment" Text="{Bind Equipment}" />
        <TextBox Label="_Quantity" ShowValidation="True"
                 Text="{Bind Quantity, ValidatesOnExceptions=True}" />
    </Grid>
    <Button Content="Save" Command="{Bind SaveCommand}" Shortcut="Ctrl+S" ShowShortcut="True"
            IsEnabled="{tx:Not HasError(Editor)}" />
</StackPanel>
```

Duplicate shortcuts in the same view produce build warning [TX0237](Diagnostics.md#tx0237).

## Attribute reference

| Compact (2.x default) | Explicit (`xmlns:tx="urn:typed-xaml"`) | Effect |
| --- | --- | --- |
| `MinColumnWidth="260"` | `tx:Grid.MinColumnWidth="260"` | Fit equal columns to the available width, including gaps. |
| `StackBelow="440"` | `tx:Grid.StackBelow="440"` | Switch declared columns to a single column below this width. |
| `Spacing="12"` | `tx:Grid.Spacing="12"` | Insert a uniform gap between rows and columns. |
| `AutoRows="Auto"` | `tx:Grid.AutoRows="Auto"` | Auto-place children left to right, creating `Auto` rows as needed. |
| `LabelPosition="Left"` | `tx:Grid.LabelPosition="Left"` | Share a caption column across directly labeled children (default is `Top`). |
| `LiveEditing="True"` | `tx:Grid.LiveEditing="True"` | Default typed edits in the Grid to `UpdateSourceTrigger=PropertyChanged`. |
| `Label="_Quantity"` | `tx:TextBox.Label="_Quantity"` | Generate a WPF `Label` targeting the input (`TextBox`, `ComboBox`, `DatePicker`). |
| `Required="True"` | `tx:TextBox.Required="True"` | Add a visible required marker and `AutomationProperties.IsRequiredForForm`. |
| `ShowValidation="True"` | `tx:TextBox.ShowValidation="True"` | Show the first WPF validation error below the field while invalid. |
| `ValidationSummary="Editor"` | `tx:Form.ValidationSummary="Editor"` | Populate an `ItemsControl` with clickable error entries that focus each invalid field. |
| `FocusFirstError="Editor"` | `tx:Button.FocusFirstError="Editor"` | Focus the first available invalid input, opening its tab if needed. A named Controls Form uses its own field validation. |
| `Shortcut="Ctrl+S"` | `tx:Button.Shortcut="Ctrl+S"` | Invoke the enabled, visible button's command from a keyboard gesture. |
| `ShowShortcut="True"` | `tx:Button.ShowShortcut="True"` | Display the shortcut gesture as the button's tooltip. |

For full edge-case rules and explicit-mode details, see [Build a responsive form](SimpleXaml.md#build-a-responsive-form).
