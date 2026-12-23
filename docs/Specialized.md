# Specialized WPF editors

Install the optional `TypedXaml.Wpf.Controls` package and import
`xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"`.
These examples use the compact syntax in a typed view.

## Date, duration and identifiers

```xml
<ui:DateTimePicker Value="{Bind DueAt, Mode=TwoWay}" AutomationProperties.Name="Due at"/>
<ui:TimeSpanBox Value="{Bind TravelTime, Mode=TwoWay}" Step="00:15:00" AutomationProperties.Name="Travel time"/>
<ui:MaskedTextBox Mask="000-000" Text="{Bind Serial, Mode=TwoWay}" AutomationProperties.Name="Serial"/>
```

- Bind `DateTimePicker.Value` to a nullable `DateTime`. The calendar uses WPF's date picker. Changing the date retains the time and the existing `DateTime.Kind`. Clearing it sets the value to null. Select a date before entering a 24-hour time such as `17:30` or `17:30:25.5`. There is no timezone conversion.
- Bind `TimeSpanBox.Value` to a nullable `TimeSpan`. Input uses the invariant .NET constant format, for example `1.02:30:00` for 26 hours and 30 minutes. A number without a colon is rejected, because .NET would read `90` as 90 days. Clear the text for null. Up and Down adjust the value by the positive `Step`, initially one minute.
- Both time editors commit with Enter or when leaving the input. Escape restores the committed value. Without an edit, both keys reach the surrounding form or dialog.
- Malformed input is restored when a standalone editor loses focus. Inside a [`Form`](Forms.md), the text stays, the field reports the problem and the form does not save until the user corrects it.
- `MaskedTextBox` uses `MaskedTextProvider` mask syntax. For example, `0` requires a digit and `L` requires a letter. Entering `123456` with the mask above produces `123-456`. The `Text` property includes intervening literals. An incomplete entry is valid during editing. Use the read-only `IsComplete` property to detect when all required positions are filled. A bound value that does not fit the mask stays visible, and the user can edit it freely until it fits.

## Intervals and colors

```xml
<ui:RangeSlider Minimum="0" Maximum="250" SmallChange="5"
                LowerValue="{Bind MinimumPrice, Mode=TwoWay}"
                UpperValue="{Bind MaximumPrice, Mode=TwoWay}"/>
<ui:ColorPicker SelectedColor="{Bind CategoryColor, Mode=TwoWay}"/>
```

`RangeSlider` uses two separately focusable slider thumbs. Tab between them and use arrow keys to adjust the lower or upper endpoint. Dragging either thumb stops at the other. Programmatic updates clamp the visible interval to the bounds. Set the upper endpoint first when moving both endpoints above the current interval.

`ColorPicker` accepts a WPF `Color`. Choose a swatch with the mouse or keyboard or enter a six-digit RGB or eight-digit ARGB value. The leading `#` is optional. Enter and loss of focus commit, while Escape restores the previous color. Inside a `Form`, unreadable text stays visible and blocks Save. Provide an `IEnumerable<Color>` as `Palette` to replace the default colors.

## Edit a list in place

```xml
<ui:CollectionEditor ItemsSource="{Bind Tags, Mode=OneWay}"/>
```

Use a mutable `ObservableCollection<string>` for adding, editing, removing and reordering strings. Select an entry to edit it. Press Enter to commit or Escape to discard the text change. With focus in the list, Ctrl+N adds an item, Delete removes the current item and Alt+Up or Alt+Down moves it. Read-only and fixed-size collections disable editing.

For a list of records, provide an `ItemTemplate` for list rows and an `EditorTemplate` for the selected record. Assign `CreateItem` to a `Func<object>` that creates new records of the correct type. The editor works on the original `IList`. Give it a draft copy if a surrounding dialog needs Cancel semantics.

```xml
<ui:CollectionEditor x:Name="ToolEditor" ItemsSource="{Bind Tools, Mode=OneWay}">
    <ui:CollectionEditor.ItemTemplate>
        <DataTemplate><TextBlock Text="{Binding Name}"/></DataTemplate>
    </ui:CollectionEditor.ItemTemplate>
    <ui:CollectionEditor.EditorTemplate>
        <DataTemplate><ui:Field Bind="Name"/></DataTemplate>
    </ui:CollectionEditor.EditorTemplate>
</ui:CollectionEditor>
```

```csharp
ToolEditor.CreateItem = () => new Tool();
```

## Replace a template

[Specialized.xaml](../src/TypedXaml.Wpf.Controls/Themes/Specialized.xaml) contains the default templates. Keep the named parts that supply the behaviors you need.

| Control | Template parts |
| --- | --- |
| `DateTimePicker` | `PART_Date` (DatePicker), `PART_Time` (TextBox) |
| `TimeSpanBox` and `MaskedTextBox` | Standard WPF TextBox, including `PART_ContentHost` |
| `RangeSlider` | `PART_Lower` and `PART_Upper` (Slider) |
| `ColorPicker` | `PART_Palette` (ListBox), `PART_Hex` (TextBox) |
| `CollectionEditor` | `PART_Items` (ListBox), `PART_Text` (TextBox), `PART_Editor` (ContentPresenter), `PART_Add`, `PART_Remove`, `PART_Up` and `PART_Down` (ButtonBase) |
