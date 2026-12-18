namespace ControlsSmoke;

internal readonly record struct GallerySnippet(string Name, string Xaml);

internal static class GallerySnippets
{
    internal static IReadOnlyList<GallerySnippet> ForTab(int tabIndex) => tabIndex switch
    {
        0 => Basic,
        1 => Specialized,
        2 => Surfaces,
        3 => Settings,
        4 => Extras,
        _ => Basic
    };

    private static readonly GallerySnippet[] Basic =
    [
        new("Window + Theme + Backdrop", """
            <Window xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"
                    ui:WindowAppearance.SyncTitleBar="True"
                    ui:WindowAppearance.Backdrop="Mica">
                <Window.Resources>
                    <ResourceDictionary>
                        <ResourceDictionary.MergedDictionaries>
                            <ui:Theme Mode="System" Density="Normal" />
                        </ResourceDictionary.MergedDictionaries>
                    </ResourceDictionary>
                </Window.Resources>
            </Window>
            """),
        new("NumberBox", """
            <ui:NumberBox Value="{Bind Quantity}" Minimum="1" Maximum="10" />
            """),
        new("AutoCompleteBox", """
            <ui:AutoCompleteBox Text="{Bind Query}" ItemsSource="{Bind Suggestions}" />
            """),
        new("MultiSelectComboBox", """
            <ui:MultiSelectComboBox ItemsSource="{Bind AvailableTags}" SelectedItems="{Bind Tags}" />
            """),
        new("Field", """
            <ui:Field Bind="Borrower" />
            """),
        new("PropertyGrid", """
            <ui:PropertyGrid SelectedObject="{Bind Item, Mode=OneTime}">
                <ui:Editor For="Quantity" Min="1" Max="12" Unit="pcs" />
            </ui:PropertyGrid>
            """),
        new("StatusBadge", """
            <StackPanel Orientation="Horizontal" Spacing="10">
                <ui:StatusBadge Severity="Success" Text="Available" />
                <ui:StatusBadge Severity="Warning" Text="On loan" />
                <ui:StatusBadge Severity="Error" Text="Overdue" />
            </StackPanel>
            """),
        new("InfoBar", """
            <ui:InfoBar Severity="Information" Message="The return is due on Friday." />
            """),
        new("SplitButton", """
            <ui:SplitButton Text="Check out" Click="{Call CheckOut()}">
                <ui:SplitButton.Menu>
                    <ContextMenu>
                        <MenuItem Header="Check out and print" Click="{Call CheckOutAndPrint()}" />
                        <MenuItem Header="Save as draft" Click="{Call SaveDraft()}" />
                    </ContextMenu>
                </ui:SplitButton.Menu>
            </ui:SplitButton>
            """),
        new("NavigationView", """
            <ui:NavigationView ItemsSource="{Bind Pages}" SelectedItem="{Bind CurrentPage}" PaneWidth="145">
                <ui:NavigationView.PageTemplate>
                    <DataTemplate>
                        <StackPanel Margin="0,10,0,0">
                            <TextBlock Text="{Binding}" FontWeight="SemiBold" />
                            <TextBlock Text="3 items due this week" Margin="0,6,0,0" />
                        </StackPanel>
                    </DataTemplate>
                </ui:NavigationView.PageTemplate>
            </ui:NavigationView>
            """),
        new("ContentDialog", """
            <ui:ContentDialog Title="Return laser level?" PrimaryText="Return"
                              Body="This will make it available again." />
            """)
    ];

    private static readonly GallerySnippet[] Specialized =
    [
        new("DateTimePicker", """
            <ui:DateTimePicker Value="{Bind ReturnBy}" AutomationProperties.Name="Return by" />
            """),
        new("TimeSpanBox", """
            <ui:TimeSpanBox Value="02:30:00" AutomationProperties.Name="Duration" />
            """),
        new("MaskedTextBox", """
            <ui:MaskedTextBox Mask="000-000" Text="{Bind AssetCode}" AutomationProperties.Name="Asset code" />
            """),
        new("RangeSlider", """
            <ui:RangeSlider LowerValue="{Bind MinPrice}" UpperValue="{Bind MaxPrice}"
                            AutomationProperties.Name="Price range" />
            """),
        new("ColorPicker", """
            <ui:ColorPicker SelectedColor="#2563EB" AutomationProperties.Name="Label color" />
            """),
        new("TextBox adornments", """
            <TextBox Icon="Search" Hint="Find equipment" Text="{Bind Filter}" />
            <TextBox Prefix="NOK" Suffix="per day" Text="{Bind Price}" />
            """),
        new("CollectionEditor", """
            <ui:CollectionEditor ItemsSource="{Bind KitContents}" AutomationProperties.Name="Kit contents" />
            """),
        new("NotificationHost", """
            <ui:NotificationHost x:Name="Messages" />
            <!-- In code: Messages.Show("The kit is ready for pickup.", Severity.Success); -->
            """)
    ];

    private static readonly GallerySnippet[] Extras =
    [
        new("TagInput", """
            <ui:TagInput Tags="{Bind Tags}" Placeholder="Add tag..." MaxTags="8" />
            """),
        new("FilePathBox", """
            <ui:FilePathBox Path="{Bind ExportPath}" Mode="SaveFile" Filter="CSV files (*.csv)|*.csv" />
            """),
        new("CopyButton", """
            <ui:CopyButton Value="{Bind ConnectionString}" Content="Copy connection" />
            """),
        new("Drawer", """
            <ui:Drawer Header="Inspector" IsOpen="{Bind IsInspectorOpen}" PaneWidth="320">
                <TextBlock Text="Select an item to inspect its details." />
            </ui:Drawer>
            """),
        new("ProgressRing", """
            <ui:ProgressRing IsActive="{Bind IsBusy}" Width="24" Height="24" />
            """),
        new("Skeleton", """
            <StackPanel Spacing="8">
                <ui:Skeleton Width="40" Height="40" IsCircular="True" />
                <ui:Skeleton Width="220" Height="16" />
            </StackPanel>
            """),
        new("DataGrid ColumnChooser", """
            <DataGrid ItemsSource="{Bind Rows}" ui:DataGridBehaviors.ColumnChooser="True" />
            """),
        new("SegmentedControl", """
            <ui:SegmentedControl ItemsSource="{Bind Ranges}" SelectedItem="{Bind SelectedRange}" />
            """),
        new("Badge", """
            <ui:Badge Count="{Bind UnreadCount}" MaxCount="99" Severity="Error">
                <Button Content="Inbox" Style="{DynamicResource Tx.Button}" />
            </ui:Badge>
            """),
        new("Pagination", """
            <ui:Pagination Page="{Bind CurrentPage}" TotalPages="{Bind TotalPages}" />
            """),
        new("StepBar", """
            <ui:StepBar ItemsSource="{Bind Steps}" StepIndex="{Bind ActiveStep}" />
            """),
        new("Avatar", """
            <ui:Avatar DisplayName="{Bind User.FullName}" Source="{Bind User.Photo}" />
            """),
        new("Rating", """
            <ui:Rating Value="{Bind Stars}" Maximum="5" />
            """),
        new("FileDropZone", """
            <ui:FileDropZone Title="Drop attachments here"
                             Subtitle="PNG, JPG, or PDF"
                             Accept=".png,.jpg,.pdf"
                             FilesDroppedCommand="{Call ImportFiles}" />
            """),
        new("HotkeyBox", """
            <ui:HotkeyBox Gesture="{Bind SaveShortcut}" Placeholder="Press shortcut..." />
            """),
        new("PinCodeBox", """
            <ui:PinCodeBox Length="6" Code="{Bind OtpCode}" CompletedCommand="{Call VerifyOtp}" />
            """),
        new("TransitionContentControl", """
            <ui:TransitionContentControl Content="{Bind ActiveView}" Transition="SlideUp" DurationMilliseconds="180" />
            """),
        new("EmptyState", """
            <ui:EmptyState Title="No matching items"
                           Description="Try clearing your search filter or adding a new record."
                           ActionText="Clear filters"
                           ActionCommand="{Call ClearFilters}" />
            """),
        new("SplitContainer", """
            <ui:SplitContainer Orientation="Horizontal" Pane1Length="260" MinPane1Length="160">
                <ui:SplitContainer.Pane1>
                    <ListBox ItemsSource="{Bind Items}" />
                </ui:SplitContainer.Pane1>
                <ui:SplitContainer.Pane2>
                    <TextBlock Text="Detail pane" Margin="12" />
                </ui:SplitContainer.Pane2>
            </ui:SplitContainer>
            """),
        new("Clip.Radius", """
            <Image Source="{Bind PhotoUrl}" ui:Clip.Radius="12" Width="120" Height="120" Stretch="UniformToFill" />
            """)
    ];

    private static readonly GallerySnippet[] Surfaces =
    [
        new("Card + Divider + ToggleSwitch", """
            <ui:Card Header="Thermal camera">
                <StackPanel Spacing="16">
                    <Grid Columns="*,Auto">
                        <TextBlock Foreground="{DynamicResource Tx.Muted}" Text="FLIR E8   ·   TC-0834" />
                        <ui:StatusBadge Column="1" Severity="Success" Text="Available" />
                    </Grid>
                    <ui:Divider />
                    <ui:ToggleSwitch Content="Send a reminder before the loan expires" IsChecked="True" />
                </StackPanel>
            </ui:Card>
            """),
        new("ExpandableSection", """
            <ui:ExpandableSection Header="Checkout options" IsExpanded="True">
                <Grid Columns="*,Auto" Spacing="12">
                    <TextBlock VerticalAlignment="Center" Foreground="{DynamicResource Tx.Muted}" Text="Default loan period" />
                    <StackPanel Column="1" Orientation="Horizontal" Spacing="10">
                        <TextBlock VerticalAlignment="Center" Text="14 days" />
                        <Button Variant="Secondary" Size="Small" Icon="Edit" Content="Edit" />
                    </StackPanel>
                </Grid>
            </ui:ExpandableSection>
            """),
        new("Button variants", """
            <Grid Columns="Auto,*,Auto,Auto" Spacing="10">
                <Button Variant="Danger" Icon="Delete" Content="Delete" />
                <Button Column="2" Variant="Ghost" Content="Cancel" />
                <Button Column="3" Variant="Primary" Icon="Save" Content="Save changes" />
            </Grid>
            """)
    ];

    private static readonly GallerySnippet[] Settings =
    [
        new("SettingsCard + ToggleSwitch", """
            <ui:SettingsCard Header="Email reminders"
                             Description="Notify borrowers before a loan is due.">
                <ui:ToggleSwitch IsChecked="{Bind EmailReminders}" />
            </ui:SettingsCard>
            """),
        new("SettingsCard + DropDownButton", """
            <ui:SettingsCard Header="Loan period" Description="Default duration for new loans.">
                <ui:DropDownButton Text="{Bind DefaultDuration}">
                    <ui:DropDownButton.Menu>
                        <ContextMenu>
                            <MenuItem Header="7 days" Click="{Call SetDuration(7)}" />
                            <MenuItem Header="14 days" Click="{Call SetDuration(14)}" />
                            <MenuItem Header="30 days" Click="{Call SetDuration(30)}" />
                        </ContextMenu>
                    </ui:DropDownButton.Menu>
                </ui:DropDownButton>
            </ui:SettingsCard>
            """),
        new("SettingsExpander", """
            <ui:SettingsExpander Header="Returns" Description="Checks required at the end of a loan.">
                <StackPanel Spacing="12">
                    <ui:ToggleSwitch Content="Require an inspection" IsChecked="True" />
                    <ui:ToggleSwitch Content="Print a return receipt" />
                </StackPanel>
            </ui:SettingsExpander>
            """)
    ];
}
