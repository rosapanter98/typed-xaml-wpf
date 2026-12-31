# Typed XAML controls for WPF

Run `dotnet add package TypedXaml.Wpf.Controls` in your WPF project. This
optional package adds one runtime assembly and the matching Typed XAML
build tools. Apps using only `TypedXaml.Wpf` keep their existing dependencies.

In a typed view, use `ui` for controls and `tx` for features such as form
handlers. Replace the example's class and model names with your own.
Set the view's `DataContext` to the model instance at runtime.

```xml
<UserControl x:Class="EquipmentCheckout.LoanEditor"
             xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"
             xmlns:tx="urn:typed-xaml"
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

## Upgrading from 2.x

In 3.0, `Rating.Value`, `Pagination.Page`, `FilePathBox.Path`, `Drawer.IsOpen`,
`StepBar.StepIndex` and `FileDropZone.SelectedFiles` bind two-way by default.
Set `Mode=OneWay` for a read-only source or a display-only binding.
`TimeSpanBox` requires a colon in nonempty input. Enter `01:30:00` for 90 minutes.
See the [3.0 upgrade guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Upgrade3.md#4-control-defaults).

## Choose a control

| Control | Use it for |
| --- | --- |
| [`PagedRows` and `Paging`](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/LargeData.md#page-a-read-only-grid) | Scroll, search and sort a read-only data set without loading it all into memory |
| [`LatestSnapshot`](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/LargeData.md#show-the-latest-reading) | Display the newest complete reading when producers outpace the UI |
| [`Form`, `Section`, `FormActions`](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Forms.md#save-or-discard-edits) | Edit a draft, save it or retry a refresh after a committed write |
| [`ChangeSummary`, `ValidationSummary`](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Forms.md#review-changed-fields) | Review changes, revert individual fields or navigate errors |
| [`GuardedCommand`, `ConfirmButton`](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Forms.md#share-one-draft-guard-across-commands) | Protect a draft across navigation commands or confirm a single action |
| `Field` | One labeled editor inferred from a property and its annotations |
| `PropertyGrid` | A vertical set of editors for an object's supported public properties |
| `NumberBox` | Nullable numeric editing, bounds, increment and display format |
| [`AutoCompleteBox`](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/InputControls.md#autocompletebox) | Find one item with local search or asynchronous suggestions |
| [`MultiSelectComboBox`](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/InputControls.md#multiselectcombobox) | Filter local or remote choices and remove individual selections |
| `NavigationView` | Select an item in a keyboard-navigable list and display its page |
| `StatusBadge` | A short label with an information, success, warning or error indicator |
| `InfoBar` | A dismissible message with a two-way `IsOpen` property |
| `SplitButton` | One primary command and a separate menu of alternatives |
| `DropDownButton` | Open a menu without a primary action |
| `SettingsCard`, `SettingsExpander` | Pair a setting with its editor or reveal a group of options |
| `ContentDialog` | A modal decision with an explicit owner, a Boolean result and optional cancellation |
| `NotificationHost` | Queue announcements with manual or timed dismissal |
| `DateTimePicker`, `TimeSpanBox` | A date with time, or a duration |
| `MaskedTextBox` | An identifier with required digits and separators |
| `RangeSlider`, `ColorPicker` | A bounded interval, or a color chosen by swatch or hexadecimal code |
| `CollectionEditor` | Add, edit, remove and reorder entries |
| `Skeleton`, `ProgressRing` | Shimmer loading placeholders and indeterminate activity indicators |
| `Drawer` | Slide-over side panel with scrim overlay and Escape dismissal |
| `TagInput` | Multi-tag chip editor with backspace removal, deduplication, and `MaxTags` |
| `FilePathBox`, `FileDropZone` | File/folder picker input and dashed drag-and-drop upload zone with extension filtering |
| `CopyButton`, `TextHighlight` | One-click clipboard copy with feedback and inline search-term highlighting |
| `SegmentedControl`, `Badge` | Pill-style segmented selector and notification count/dot badge |
| `Pagination`, `StepBar` | Page navigation bar and interactive multi-step wizard progress bar |
| `Avatar`, `Rating` | User initials/image avatar and interactive star rating |
| `HotkeyBox`, `PinCodeBox` | Keyboard shortcut (`KeyGesture`) recorder and OTP / 2FA multi-cell PIN input |
| `TransitionContentControl` | Hardware-accelerated `Fade`, `SlideUp`, `SlideLeft`, and `Scale` content transitions |
| `EmptyState`, `SplitContainer` | Themed empty-state placeholder with CTA and two-pane resizable split container |
| `Clip.Radius`, `DataGridBehaviors.ColumnChooser` | Frozen rounded-corner clipping for any `FrameworkElement` and right-click `DataGrid` column visibility menu |

See the [input controls](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/InputControls.md), [specialized editors](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Specialized.md), [dialogs and notifications](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Feedback.md), [responsive layout](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Layout.md) and [loading and error states](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/AsyncState.md) guides.
[LoanWorkspace.xaml](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/samples/EquipmentCheckout/Views/LoanWorkspace.xaml) uses these controls in an editable WPF view.
[Gallery.xaml](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/tests/ControlsSmoke/Gallery.xaml) shows the ten original controls. [MoreControls.xaml](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/tests/ControlsSmoke/MoreControls.xaml) adds six specialized editors, notifications and stock text boxes.

## Translate control labels

With 3.11, add a neutral resource file such as `Properties/ControlLabels.resx`
and a translation such as `Properties/ControlLabels.nb.resx`. Set
`ControlText.Source` on a window or subtree to the neutral file's
`System.Resources.ResourceManager`. Replace `EquipmentCheckout` with your
project's root namespace. Set WPF's `Language` to choose the display language.

~~~csharp
// After InitializeComponent() in the window constructor.
var labels = new System.Resources.ResourceManager(
    "EquipmentCheckout.Properties.ControlLabels", GetType().Assembly);
TypedXaml.Wpf.Controls.ControlText.SetSource(this, labels);
Language = System.Windows.Markup.XmlLanguage.GetLanguage("nb-NO");
~~~

If you already have a generated resource class, you can use
`Properties.ControlLabels.ResourceManager` for `labels`.
For example, add `Save` with value `Lagre` and `PageSummary` with value
`Side {0} av {1}` in `ControlLabels.nb.resx`. For `nb-NO`, .NET checks
the regional resources, then `nb`, then the neutral resources. Missing,
blank or malformed format strings fall back to the built-in English text.

Children inherit the manager and language. Changing `Language` updates
template captions, tooltips and accessible names. Dialogs follow their
owner. Validation messages and prompts use the language in effect when
created. A local label such as `ClearButtonText="Reset"` takes precedence.
Set `ui:ControlText.Source="{x:Null}"` on a child to restore the defaults
in that subtree. Translate application messages and server errors separately.

| Where the text appears | Resource keys |
| --- | --- |
| Save and navigate | `Save`, `Cancel`, `Discard`, `KeepEditing`, `UnsavedChanges`, `ConfirmDiscardTitle`, `ConfirmDiscardMessage`, `SaveBeforeSwitch`, `SaveFailed`, `RetryRefresh`, `RefreshPending`, `RefreshFailed`, `UniqueSelectionKey`, `ValidSelectionKey` |
| Fields and summary | `Revert`, `RevertValue`, `RestoreFailed`, `PendingInput`, `ValidationErrors`, `ThisField`, `CannotEdit`, `FieldNeeds`, `FieldRequired`, `CheckField`, `CorrectRecord` |
| Valid input descriptions | `WholeNumber`, `Number`, `ValidDate`, `ValidTime`, `ValidDuration`, `ValidColor` |
| Search and select | `ClearSearch`, `SearchSuggestions`, `LoadingSuggestions`, `SuggestionsUnavailable`, `NoMatches`, `ChooseItems`, `Items`, `RemoveValue`, `AddTag`, `RemoveTag`, `SearchCommands`, `CommandHelp`, `NoMatchingCommands` |
| Collection actions | `Add`, `AddItem`, `AddItemTip`, `Remove`, `RemoveItem`, `RemoveItemTip`, `EditSelectedItem`, `MoveUp`, `MoveUpTip`, `MoveDown`, `MoveDownTip` |
| Navigation | `Navigation`, `NavigationPane`, `ResizePanes`, `PageSummary`, `FirstPage`, `LastPage`, `Next`, `NextPage`, `Previous`, `PreviousPage` |
| Prompts and feedback | `ConfirmAction`, `ConfirmMessage`, `Continue`, `OK`, `Close`, `Dismiss`, `Loading`, `LoadingMessage`, `NothingHere`, `Copied`, `Retry`, `RetryButton`, `MoreActions`, `MoreActionsTip` |
| Input controls | `CapsLock`, `ClearShortcut`, `PressShortcut`, `Date`, `Time`, `SelectDate`, `ChooseDate`, `ChooseDateTip`, `Palette`, `HexadecimalColor`, `LowerBound`, `UpperBound`, `Decrease`, `DecreaseTip`, `Increase`, `IncreaseTip` |
| File dialogs | `SelectPath`, `Browse`, `SelectFolder`, `OpenFile`, `SaveFile`, `AllFiles`, `AcceptedFiles`, `DropFiles` |

Keep both placeholders for `PageSummary` (current page and total) and
`FieldNeeds` (label and input description). Use `{0}` for the label in
`CannotEdit`, `CheckField`, `FieldRequired`, `RemoveValue`, `RestoreFailed` and
`RevertValue`, or the error text in `RefreshFailed`. Translate only the
captions for `AllFiles` and `AcceptedFiles`. The control adds the file patterns.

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

Set `UseSystemAccent="True"` to follow the RGB channels of WPF's Windows colorization value (`SystemParameters.WindowGlassColor`). High contrast uses the Windows highlight and highlight text instead. Turning the option off restores your configured `Accent`. The option defaults to false, including in system mode.

To sync the native Windows 10/11 title bar with the active `Theme` (and optionally enable a Windows 11 `Mica`, `Acrylic`, or `Tabbed` backdrop), opt in on the `Window`:

~~~xml
<Window x:Class="EquipmentCheckout.MainWindow"
        xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"
        ui:WindowAppearance.SyncTitleBar="True"
        ui:WindowAppearance.Backdrop="Mica">
    <Window.Resources>
        <ui:Theme Mode="System" />
    </Window.Resources>
</Window>
~~~

`SyncTitleBar` updates the DWM dark/light title bar automatically whenever `Theme.Mode` or Windows dark mode changes. `Backdrop` applies `DWMWA_SYSTEMBACKDROP_TYPE` on Windows 11 22H2+ and gracefully falls back to the window's normal background on older Windows versions or High Contrast mode.

Stock controls opt in individually by default. Set `ApplyToStockControls="True"`
on the theme to apply these styles automatically in its scope.

- `Tx.Button`, `Tx.TextBox`, `Tx.ListBox`, `Tx.ComboBox`, `Tx.CheckBox`, `Tx.RadioButton`
- `Tx.TabControl`, `Tx.TabItem`, `Tx.DataGrid`, `Tx.ScrollBar`
- `Tx.ToolTip`, `Tx.ContextMenu`, `Tx.MenuItem`

Choose `Tx.PrimaryButton` explicitly for a primary action. The typography
styles are `Tx.H1`, `Tx.H2`, `Tx.MutedText` and `Tx.Mono`.

~~~xml
<StackPanel Spacing="12">
    <TextBox Icon="Search" Placeholder="Find equipment" Hint="Search by name or serial number"/>
    <TextBox Prefix="NOK" Suffix="per day" Text="{Bind Price}"/>
    <Button Style="{DynamicResource Tx.PrimaryButton}" Content="Save" Command="{Bind SaveCommand}"/>
</StackPanel>
~~~

The optional text box properties require the controls namespace import. In ordinary WPF use `ui:Input.Icon`, `ui:Input.Hint`, `ui:Input.Prefix` and `ui:Input.Suffix`. Adornments use the package text box style unless a local style is already set. Base a custom style on `Tx.TextBox` to keep the adornments. The prefix and suffix never enter the text value. A hint also supplies automation help unless the app sets it.

## Buttons and cards

Import the controls namespace as shown above to use these controls and stock Button options.

~~~xml
<ui:Card Header="Equipment" Padding="16">
    <StackPanel Spacing="12">
        <ui:Field Bind="SerialNumber"/>
        <ui:Divider/>
        <ui:ExpandableSection Header="Reminders">
            <ui:ToggleSwitch Content="Email before the due date" IsChecked="{Bind SendReminder, Mode=TwoWay}"/>
        </ui:ExpandableSection>
        <StackPanel Orientation="Horizontal" Spacing="8">
            <Button Variant="Primary" Icon="Save" Content="Save" Command="{Bind SaveCommand}"/>
            <Button Variant="Danger" Icon="Delete" Content="Delete" Command="{Bind DeleteCommand}"/>
        </StackPanel>
    </StackPanel>
</ui:Card>
~~~

Use `Variant` for Secondary, Primary, Danger, Success or Ghost. `Size` accepts Small, Normal and Large. `Icon` accepts Add, Edit, Save, Delete, Search, Check or None. Use a text label or supply `AutomationProperties.Name` for icon-only buttons. These options keep WPF content, commands and access keys. An explicit style takes precedence. Base it on `Tx.Button` to retain the triggers.

In ordinary WPF use `ui:ButtonStyle.Variant`, `ui:ButtonStyle.Size` and `ui:ButtonStyle.Icon`. A scoped theme updates button colors, density and the `CardPadding` and `CardRadius` resources. [Try the gallery](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/tests/ControlsSmoke/SurfacesGallery.xaml) to see the states together.

## Settings

Use a card for a single setting and an expander for related settings. The card leaves keyboard input to the editor on the right. Give an unlabeled editor an automation name. The expander header toggles with Space and supports WPF's `IsExpanded` binding and UI Automation expand/collapse pattern.

~~~xml
<StackPanel Spacing="12">
    <ui:SettingsCard Header="Loan period" Description="Default duration for new loans.">
        <ui:DropDownButton Text="{Binding DurationLabel}">
            <ui:DropDownButton.Menu>
                <ContextMenu>
                    <MenuItem Header="7 days" Command="{Binding SetDays}" CommandParameter="7"/>
                    <MenuItem Header="14 days" Command="{Binding SetDays}" CommandParameter="14"/>
                </ContextMenu>
            </ui:DropDownButton.Menu>
        </ui:DropDownButton>
    </ui:SettingsCard>
    <ui:SettingsExpander Header="Returns" Description="Checks required at the end of a loan.">
        <ui:ToggleSwitch Content="Require an inspection" IsChecked="{Binding Inspect}"/>
    </ui:SettingsExpander>
</StackPanel>
~~~

Open the menu with Enter, Space, F4 or Alt+Down. The button is disabled without a menu. For both `DropDownButton` and `SplitButton`, the menu follows the trigger's `DataContext` unless you supply one on the menu or in its style. A replacement template needs a `ButtonBase` named `PART_TriggerButton`. Collapsing a `SettingsExpander` while focus is inside its content returns keyboard focus to the header. [Try the settings gallery](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/tests/ControlsSmoke/SettingsGallery.xaml).

## Search and password hints

Use a searchable text field with a clear button and a localized label. WPF's optional `Delay` waits for a pause before updating the source.

~~~xml
<ui:SearchBox Text="{Binding Query, UpdateSourceTrigger=PropertyChanged, Delay=200}"
              AutomationProperties.Name="Find a loan" ClearButtonText="Clear search"/>
<PasswordBox ui:Password.Hint="Enter your account password"
             ui:Password.CapsLockText="Caps Lock is on"/>
~~~

Escape clears an editable query. A second Escape reaches the surrounding dialog. The password hint enables a focused Caps Lock warning. The behavior reads keyboard state and leaves password handling to WPF. An explicit password template can bind to the read-only `ui:Password.IsCapsLockOn` property.

## Navigation and commands

~~~xml
<Grid x:Name="Workspace">
    <ui:NavigationView ItemsSource="{Binding Pages}" SelectedItem="{Binding CurrentPage}"
                       IsCompact="{Binding Compact}" CompactPaneWidth="64"
                       CompactItemTemplate="{StaticResource PageIcon}"/>
    <ui:CommandPalette x:Name="Palette" GestureScope="{Binding ElementName=Workspace}"
                       OpenGesture="Ctrl+K">
        <ui:PaletteCommand Title="Save checkout" Command="{Binding SaveCommand}"/>
        <ui:PaletteCommand Title="Copy checkout ID" Command="{Binding CopyLoanIdCommand}"
                           Gesture="Ctrl+Shift+C"/>
    </ui:CommandPalette>
</Grid>
~~~

Place the palette last in a Grid. Open it with Ctrl+K, `Palette.Open()` or a binding to `IsOpen`. Filter by title or shortcut, move with the arrows, press Enter to run an enabled command or Escape to close.

`GestureScope` names the ancestor where the palette listens for unhandled keys. While focus is inside that scope, Ctrl+Shift+C can run the copy command even when the palette is closed. An editor or input binding can handle the key before it reaches the scope. The opener wins a conflict, followed by the first matching enabled command in list order. Give commands distinct gestures. The palette ignores key repeats and detaches on unload.

`Gesture` supplies the displayed shortcut and automation text. An opener can bind its tooltip to `OpenGestureText`. If your app already registers shortcuts, omit `GestureScope` and keep `Shortcut` as a searchable hint. [Checkout](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/samples/EquipmentCheckout/Views/LoanWorkspace.xaml) shows the complete setup.

Search keeps the host's collection filter intact. Hidden, collapsed and disabled commands are skipped by keyboard navigation. `HasMatches` follows changes to the title, shortcut and visibility of each command while the palette is open. Disabled commands still count as visible matches. If the app hides the selected command, use the arrow keys to choose another before pressing Enter.

If a command can leave an unsaved draft, share one
[`GuardedCommand` across the button, palette and shortcut](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Forms.md#share-one-draft-guard-across-commands).

### Navigation pane and breadcrumbs

The navigation pane starts open with no toggle. Set `IsPaneToggleVisible="True"` to add a keyboard-accessible toggle and localize its tooltip and automation name with `PaneToggleText`. Bind `IsPaneOpen` to control the pane from the host. Closing the pane keeps the selected page visible. If focus is in the list, it moves to the visible pane toggle. Reopening it restores the current `IsCompact` layout.

For string pages, the compact rail retains the full label as a tooltip and automation name. For object pages, set `RailItemStyle` to a style targeting `ListBoxItem` with `ToolTip` and `AutomationProperties.Name` bound to your label property. Use `PageTemplate` to wrap long page content in narrow windows.

For a path above the page, use `<ui:Breadcrumbs ItemsSource="{Binding PathItems}" NavigateCommand="{Binding NavigateCommand}"/>`. Supply items from root to current page. Each ancestor passes its original item to the command. The current page is a label.

## Local typography and spacing

Merge `<ui:Theme FontFamily="Segoe UI" FontSize="15" Spacing="10"/>` in the nearest resource dictionary to change themed buttons, inputs and cards in that scope. Omit `FontSize` to inherit the host size. `Spacing` sets the card header gap in DIPs and card padding to 1.5 times that gap. Without an override the gap follows density (12 normal, 8 compact). Explicit control values take precedence.

## Run the interactive gallery

From a source checkout on Windows, use PowerShell 7 to pack the core
package and test the controls at the checkout's version. The verification
script tests the pages on a private desktop. The last command opens the
interactive gallery.

~~~powershell
$run = Join-Path ([IO.Path]::GetTempPath()) ("typed-xaml-gallery-" + [guid]::NewGuid())
$verified = Join-Path $run 'native'
$controls = Join-Path $run 'controls'
./eng/Test-Native.ps1 -PackOnly -OutputRoot $verified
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

A navigation item is the page's data context. Omit `PageTemplate` to let WPF choose an implicit data template. The split button keeps the primary command's enablement separate from the menu. Press Alt+Down or F4 to open it.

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

## Tags, loading skeletons, and drawers

- **`TagInput`**: editable chip/tag input (`Tags`, `Placeholder`, `AllowDuplicates`, `MaxTags`). Press Enter or comma to add a tag, Backspace on an empty box to remove the last tag, or click `×` (`TagInput.RemoveTagCommand`) to remove any chip. Bind `Tags` to an initialized mutable collection, including a getter-only property. If the source starts as `null`, use `Tags="{Bind Tags, Mode=TwoWay}"` on a writable property to receive the new list.
- **`Skeleton`**: themed loading placeholder (`IsAnimating`, `CornerRadius`, `IsCircular`). Automatically stops animating when hidden, unloaded, in High Contrast, or when Windows client-area animations are disabled.
- **`Drawer`**: collapsible side pane (`IsOpen`, `Header`, `Placement` (`Right` | `Left`), `PaneWidth`, `CloseOnEscape`, `ShowCloseButton`) for inspectors and item details.
- **`ProgressRing`**: themed circular loading spinner (`IsActive`, `StrokeThickness`) that stops animating when inactive, hidden, in High Contrast, or when Windows animations are disabled.
- **`FilePathBox`**: path input + Browse button (`Path`, `Mode` (`OpenFile` | `SaveFile` | `Folder`), `Filter`, `AllowDropPath`) with file/folder drag-and-drop.
- **`CopyButton`**: button (`Value`, `CopiedText`, `ResetDelayMilliseconds`, `IsCopied`) that copies text safely and briefly flips to `"Copied"`.
- **`DataGridBehaviors.ColumnChooser`**: attached property on stock `DataGrid` that adds a right-click column-header checkbox menu to show/hide columns (preventing hiding the last visible column).
- **`SegmentedControl`**: horizontal single-selection pill switcher with arrow-key navigation (`ItemsSource`, `SelectedItem`, `SelectedIndex`).
- **`Badge`**: overlay notification counter or status dot (`Count`, `MaxCount`, `Text`, `ShowZero`, `IsDot`, `Severity`) wrapped around any button or icon.
- **`Pagination`**: keyboard-accessible page navigator (`Page`, `TotalPages`, `PageChanged`).
- **`StepBar`**: horizontal multi-step wizard progress bar (`ItemsSource`, `StepIndex`) tracking `Completed`, `Active`, and `Pending` states.
- **`Avatar`**: circular user photo or automatic initials (`DisplayName`, `Source`, `Initials`).
- **`Rating`**: keyboard-accessible star rating (`Value`, `Maximum`, `IsReadOnly`, `AllowClear`, `ValueChanged`).
- **`TextHighlight`**: attached behavior on stock `TextBlock` (`ui:TextHighlight.Text="{Bind Name}" ui:TextHighlight.Query="{Bind Query}"`) that highlights matching search substrings automatically.

~~~xml
<ui:TagInput Tags="{Bind Tags}" Placeholder="Add tag..." MaxTags="8" />
<ui:Skeleton Width="220" Height="16" />
<ui:Drawer Header="Inspector" IsOpen="{Bind IsInspectorOpen}" PaneWidth="320">
    <TextBlock Text="Select an item to inspect its details." />
</ui:Drawer>
~~~

## Authoring notes

A replacement `SearchBox` template should provide a `Button` named
`PART_ClearButton`. The multi-select arrow follows the `Open` and `Closed`
visual states. You can change its transition in your template. The default
templates and event handlers live in the optional controls package.

The controls package uses generated dependency properties and native WPF templates. Field paths and literal editor names are checked when a typed model is available. Editor choice and annotation lookup happen at runtime. The core package can still be used by itself.
