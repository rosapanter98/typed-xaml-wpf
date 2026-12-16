# Typed XAML controls for WPF

The optional `TypedXaml.Wpf.Controls` package adds one WPF assembly and brings in the matching Typed XAML build tools. Apps that use only `TypedXaml.Wpf` keep their existing runtime dependencies. Install the controls in your WPF project with `dotnet add package TypedXaml.Wpf.Controls`. Declare the `ui` prefix as shown below.

```xml
<UserControl xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"
             DataType="local:CheckoutViewModel" xmlns:local="clr-namespace:EquipmentCheckout">
    <Grid Rows="Auto,Auto" Spacing="12" Loading="{Bind IsBusy}">
        <ui:ResponsiveWrapPanel ItemMinWidth="180" Spacing="12">
            <ui:Field Bind="Draft.Borrower"/>
            <ui:Field Bind="Draft.Quantity" Min="1" Max="99"/>
        </ui:ResponsiveWrapPanel>
        <ui:SplitButton Row="1" Text="Save" Command="{Bind SaveCommand}">
            <ui:SplitButton.Menu>
                <ContextMenu>
                    <MenuItem Header="Discard changes" Command="{Binding CancelCommand}"/>
                </ContextMenu>
            </ui:SplitButton.Menu>
        </ui:SplitButton>
    </Grid>
</UserControl>
```

## Choose a control

| Control | Use it for |
| --- | --- |
| [`Form`, `Section`, `FormActions`](Forms.md) | Edit a draft, track changes and save or revert fields (2.6 preview) |
| [`ValidationSummary`, `ConfirmButton`](Forms.md) | Navigate errors or confirm a command (2.6 preview) |
| `Field` | One labeled editor inferred from a property and its annotations |
| `PropertyGrid` | A vertical set of editors for an object's supported public properties |
| `NumberBox` | Nullable numeric editing, bounds, increment and display format |
| `AutoCompleteBox` | Local text matching or asynchronous suggestions with cancellation |
| `MultiSelectComboBox` | Select several items in a mutable list and remove individual selections |
| `NavigationView` | Select an item in a keyboard-navigable list and display its page |
| `StatusBadge` | A short label with an information, success, warning or error indicator |
| `InfoBar` | A dismissible message with a two-way `IsOpen` property |
| `SplitButton` | One primary command and a separate menu of alternatives |
| `ContentDialog` | A modal decision with an explicit owner, a Boolean result and optional cancellation |
| `NotificationHost` | Queue announcements with manual or timed dismissal |
| `DateTimePicker`, `TimeSpanBox` | A date with time, or a duration |
| `MaskedTextBox` | An identifier with required digits and separators |
| `RangeSlider`, `ColorPicker` | A bounded interval, or a color chosen by swatch or hexadecimal code |
| `CollectionEditor` | Add, edit, remove and reorder entries |

See the [input controls](InputControls.md), [specialized editors](Specialized.md), [dialogs and notifications](Feedback.md), [responsive layout](Layout.md) and [loading and error states](AsyncState.md) guides.
[LoanWorkspace.xaml](../samples/EquipmentCheckout/Views/LoanWorkspace.xaml) uses these controls in an editable WPF view.
[Gallery.xaml](../tests/ControlsSmoke/Gallery.xaml) shows the ten original controls. [MoreControls.xaml](../tests/ControlsSmoke/MoreControls.xaml) adds six specialized editors, notifications and stock text boxes.

## Scope a theme

Controls work without any application resources. To switch a window or an entire application together, merge a theme in the corresponding resources.

~~~xml
<ResourceDictionary>
    <ResourceDictionary.MergedDictionaries>
        <ui:Theme Mode="System" Accent="#235BC4" Density="Normal"/>
    </ResourceDictionary.MergedDictionaries>
</ResourceDictionary>
~~~

Change `Mode` to `Light`, `Dark` or `HighContrast` at runtime. Windows high contrast takes priority. The C# enum is `PaletteMode`. Set `Density="Compact"` for tighter spacing. Use `{DynamicResource Tx.Surface}` and `{DynamicResource Tx.Text}` on the surrounding view.

Stock controls opt in individually. Use the keyed styles `Tx.Button`, `Tx.PrimaryButton`, `Tx.TextBox`, `Tx.ListBox` and `Tx.ComboBox`. No implicit styles are added to the app. Individual controls support replacement WPF templates. Keep the named parts documented for each input or action.

~~~xml
<StackPanel Spacing="12">
    <TextBox Icon="Search" Placeholder="Find equipment" Hint="Search by name or serial number"/>
    <TextBox Prefix="NOK" Suffix="per day" Text="{Bind Price}"/>
    <Button Style="{DynamicResource Tx.PrimaryButton}" Content="Save" Command="{Bind SaveCommand}"/>
</StackPanel>
~~~

The optional text box properties require the controls namespace import. In ordinary WPF use `ui:Input.Icon`, `ui:Input.Hint`, `ui:Input.Prefix` and `ui:Input.Suffix`. Adornments use the package text box style unless a local style is already set. Base a custom style on `Tx.TextBox` to keep the adornments. The prefix and suffix never enter the text value. A hint also supplies automation help unless the app sets it.

## Run the interactive gallery

From a source checkout, use two fresh absolute output paths on Windows. The gallery runs only on request. The verification script tests both pages on a private desktop first.

~~~powershell
./eng/Test-Native.ps1 -PackageVersion 2.5.0-local -OutputRoot $verified
./eng/Test-Controls.ps1 -VerificationRoot $verified -OutputRoot $controls
$gallery = (Get-Content "$controls/result.json" -Raw | ConvertFrom-Json).Gallery
dotnet $gallery --gallery
~~~

Select the theme and density, try the search and selection popups, and open a dialog on the specialized editors tab.

## Navigation and feedback

```xml
<ui:NavigationView ItemsSource="{Bind Pages}" SelectedItem="{Bind Page, Mode=TwoWay}"
                   PaneWidth="160" NavigationItemTemplate="{StaticResource PageName}"
                   PageTemplate="{StaticResource PageContents}"/>
<ui:StatusBadge Text="On loan" Severity="Warning"/>
<ui:InfoBar Message="{Bind Message}" Severity="Success" IsOpen="{Bind ShowReceipt, Mode=TwoWay}"/>
```

A navigation item is the page's data context. Omit `PageTemplate` to let WPF choose an implicit data template. The split button keeps the primary command's enablement separate from the menu. Press Alt+Down or F4 to open it. The menu inherits the button's data context unless it already has a local value.

## Confirm a decision

```csharp
var dialog = new ContentDialog
{
    Title = "Return laser level?",
    Body = "This will make it available again.",
    PrimaryText = "Return"
};
if (await dialog.ShowAsync(this, cancellationToken))
    ReturnEquipment();
```

Call this from a visible owner window with an unparented dialog. Provide a WPF element as `Body` for richer content. The primary button accepts, while Cancel, Escape and closing the window decline. The same dialog can be shown again after it closes.

## Authoring notes

The controls package uses generated dependency properties and native WPF templates. Field paths and literal editor names are checked when a typed model is available. Editor choice and annotation lookup happen at runtime. The core package can still be used by itself.
