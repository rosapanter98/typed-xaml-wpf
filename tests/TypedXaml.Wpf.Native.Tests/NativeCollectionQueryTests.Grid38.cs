using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class NativeCollectionQueryTests
{
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static HwndSource HostHeaders(UserControl view)
    {
        var host = new HwndSource(new HwndSourceParameters("FilterHeaders")
            { WindowStyle = 0, Width = 640, Height = 210 }) { RootVisual = view };
        view.Measure(new Size(640, 210));
        view.Arrange(new Rect(0, 0, 640, 210));
        view.UpdateLayout();
        view.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
        return host;
    }

    private static T HeaderControl<T>(DataGrid grid, int column) where T : Control =>
        Assert.Single(Descendants<T>(Assert.Single(Descendants<DataGridColumnHeader>(grid),
            h => h.Column == grid.Columns[column])));

    [Fact]
    public void Filter_header_accessible_names_follow_caption_changes_and_identify_blank_columns()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}" FilterHeaders="True" CanUserAddRows="False">
              <Column Bind="Department.Name" Header="" />
              <Column Bind="Status" Header=" " />
            </DataGrid>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            view.DataContext = CreateTicketsVm(asm);
            using var host = HostHeaders(view);
            void Check(string title)
            {
                grid.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal("Filter " + title, AutomationProperties.GetName(HeaderControl<TextBox>(grid, 0)));
                Assert.Equal("Clear filter for " + title, AutomationProperties.GetName(HeaderControl<Button>(grid, 0)));
            }
            Check("Department.Name");
            Assert.Equal("Filter Status", AutomationProperties.GetName(HeaderControl<ComboBox>(grid, 1)));
            grid.Columns[0].Header = "Team";
            Check("Team");
            grid.Columns[0].Header = null;
            Check("Department.Name");
        });
    }

    [Theory]
    [InlineData("False")]
    [InlineData("True")]
    public void Filter_headers_keep_null_items_out_of_the_grid_without_removing_the_placeholder(string live)
    {
        var fixture = PrepareTyped($$"""
            <DataGrid ItemsSource="{Bind Rows}" FilterHeaders="True" CanUserAddRows="True" LiveFiltering="{{live}}">
              <Column Bind="Title" Editable="True" />
              <Column Bind="Status" />
            </DataGrid>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var open = Enum.Parse(asm.GetType("NativePrepareFixture.TicketStatus", true)!, "Open");
            object ticket = AddTicket(asm, vm, "A", open);
            view.DataContext = (object)vm;
            using var host = HostHeaders(view);
            var status = HeaderControl<ComboBox>(grid, 1);
            var text = HeaderControl<TextBox>(grid, 0);
            vm.Rows.Add(null);
            VerifyTitles(grid, "A");
            vm.Rows[0] = null;
            VerifyTitles(grid);
            vm.Rows[0] = (dynamic)ticket;
            VerifyTitles(grid, "A");
            Assert.Equal([ticket, CollectionView.NewItemPlaceholder], grid.Items.Cast<object?>().ToArray());
            status.SetCurrentValue(Selector.SelectedItemProperty, open);
            VerifyTitles(grid, "A");
            Assert.NotNull(grid.Items.Filter);
            text.SetCurrentValue(TextBox.TextProperty, "missing");
            status.SetCurrentValue(Selector.SelectedIndexProperty, 0);
            VerifyTitles(grid);
            Assert.Same(CollectionView.NewItemPlaceholder, grid.Items[0]);
            text.SetCurrentValue(TextBox.TextProperty, "   ");
            grid.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal([ticket, CollectionView.NewItemPlaceholder], grid.Items.Cast<object?>().ToArray());
        });
    }

    [Fact]
    public void Filter_headers_reactivate_live_filtering_without_disturbing_live_sorting()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}" FilterHeaders="True" LiveFiltering="True" LiveSorting="True"
                      CanUserAddRows="False">
              <Column Bind="Title" Sort="Ascending" />
            </DataGrid>
            """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var open = Enum.Parse(asm.GetType("NativePrepareFixture.TicketStatus", true)!, "Open");
            dynamic first = AddTicket(asm, vm, "B", open);
            AddTicket(asm, vm, "A", open);
            view.DataContext = (object)vm;
            using var host = HostHeaders(view);
            var text = HeaderControl<TextBox>(grid, 0);
            VerifyTitles(grid, "A", "B");
            text.SetCurrentValue(TextBox.TextProperty, "A");
            VerifyTitles(grid, "A");
            first.Title = "AA";
            VerifyTitles(grid, "A", "AA");
            text.SetCurrentValue(TextBox.TextProperty, "");
            VerifyTitles(grid, "A", "AA");
            first.Title = "0";
            VerifyTitles(grid, "0", "A");
            text.SetCurrentValue(TextBox.TextProperty, "A");
            VerifyTitles(grid, "A");
            first.Title = "AB";
            VerifyTitles(grid, "A", "AB");
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Filter_headers_skip_the_idle_copy_only_when_the_source_accepts_a_null_check(bool rejectsNull)
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}" FilterHeaders="True" CanUserAddRows="False">
              <Column Bind="Title" />
            </DataGrid>
            """, dataType: "local:Probe", implicitProperties: true, implicitExtensions: true, extraSource: """
                using System;
                using System.ComponentModel;
                namespace NativePrepareFixture
                {
                    public class Item : INotifyPropertyChanged
                    {
                        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                        public bool Fault { get; set; }
                        public string Title => Fault ? throw new InvalidOperationException() : "Camera";
                    }
                    public sealed class Items : System.Collections.ObjectModel.ReadOnlyCollection<Item>, System.Collections.IList
                    {
                        public Items() : base(new[] { new Item(), new Item() }) { }
                        public bool RejectsNull { get; set; }
                        bool System.Collections.IList.Contains(object? value) =>
                            value is null && RejectsNull ? throw new InvalidOperationException() :
                            value is Item item && Contains(item);
                    }
                    public class Probe : INotifyPropertyChanged
                    {
                        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                        public Items Rows { get; } = new Items();
                    }
                }
                """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic model = Activator.CreateInstance(asm.GetType("NativePrepareFixture.Probe", true)!)!;
            model.Rows.RejectsNull = rejectsNull;
            view.DataContext = model;
            using var host = HostHeaders(view);
            var input = HeaderControl<TextBox>(grid, 0);
            Assert.Equal(rejectsNull, grid.Items.Filter != null);
            dynamic bad = grid.Items[0];
            var good = grid.Items[1];
            bad.Fault = true;
            input.SetCurrentValue(TextBox.TextProperty, "cam");
            VerifyTitles(grid, "Camera");
            Assert.Same(good, grid.Items[0]);
            bad.Fault = false;
            input.SetCurrentValue(TextBox.TextProperty, "ca");
            VerifyTitles(grid, "Camera", "Camera");
            input.SetCurrentValue(TextBox.TextProperty, "");
            VerifyTitles(grid, "Camera", "Camera");
            Assert.Equal(rejectsNull, grid.Items.Filter != null);
        });
    }

    [Fact]
    public void Filter_headers_disable_for_runtime_binding_lists_and_reconnect_to_supported_sources()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}" FilterHeaders="True" CanUserAddRows="False">
              <Column Bind="Title" />
            </DataGrid>
            """, dataType: "local:SourceProbe", implicitProperties: true, implicitExtensions: true,
            extraSource: TypedFilterModel + """
                namespace NativePrepareFixture
                {
                    public sealed class SourceProbe : System.ComponentModel.INotifyPropertyChanged
                    {
                        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                        public System.Collections.Generic.IEnumerable<TicketRow> Rows { get; set; } =
                            new System.ComponentModel.BindingList<TicketRow>
                            {
                                new TicketRow { Title = "X" }, new TicketRow { Title = "Y" }
                            };
                    }
                }
                """);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var open = Enum.Parse(asm.GetType("NativePrepareFixture.TicketStatus", true)!, "Open");
            AddTicket(asm, vm, "A", open);
            AddTicket(asm, vm, "B", open);
            var type = asm.GetType("NativePrepareFixture.SourceProbe", true)!;
            var unsupported = Activator.CreateInstance(type)!;
            dynamic supported = Activator.CreateInstance(type)!;
            supported.Rows = vm.Rows;
            view.DataContext = unsupported;
            using var host = HostHeaders(view);
            var text = HeaderControl<TextBox>(grid, 0);
            Assert.False(text.IsEnabled);
            VerifyTitles(grid, "X", "Y");
            view.DataContext = (object)supported;
            VerifyTitles(grid, "A", "B");
            Assert.True(text.IsEnabled);
            text.SetCurrentValue(TextBox.TextProperty, "B");
            VerifyTitles(grid, "B");
            view.DataContext = unsupported;
            VerifyTitles(grid, "X", "Y");
            Assert.False(text.IsEnabled);
            view.DataContext = (object)supported;
            VerifyTitles(grid, "B");
            Assert.True(text.IsEnabled);
        });
    }

    [Fact]
    public void Filter_headers_compose_with_sort_summary_nullable_choices_and_external_filters()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}" FilterHeaders="True" Search="{Bind Query}" CanUserAddRows="False">
              <Column Bind="Title" Header="Task" Summary="Count" Searchable="True" Sort="Ascending" />
              <Column Bind="SecondaryStatus" Header="Status" />
              <Column Bind="IsApproved" Header="Approved" />
              <Column Bind="Status" Filter="{Bind SelectedStatus}" />
              <Column Bind="RegionCode" FilterHeader="False" />
              <Column Bind="DepartmentId" Lookup="{Bind Departments}" DisplayMemberPath="Name" SelectedValuePath="Id" />
              <Column Bind="Count" />
            </DataGrid>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var statusType = asm.GetType("NativePrepareFixture.TicketStatus", true)!;
            var open = Enum.Parse(statusType, "Open");
            var closed = Enum.Parse(statusType, "Closed");
            AddTicket(asm, vm, "B", open, closed, isApproved: true);
            AddTicket(asm, vm, "Ab", open, closed, isApproved: false);
            AddTicket(asm, vm, "Bc", closed, open);
            AddTicket(asm, vm, "C", open, null);
            view.DataContext = (object)vm;
            using var host = HostHeaders(view);
            VerifyTitles(grid, "Ab", "B", "Bc", "C");
            Assert.All(grid.Columns.Skip(3), column => Assert.Null(column.HeaderTemplate));
            var text = HeaderControl<TextBox>(grid, 0);
            var status = HeaderControl<ComboBox>(grid, 1);
            var approved = HeaderControl<ComboBox>(grid, 2);
            var clear = HeaderControl<Button>(grid, 0);
            Assert.Equal("Filter Task", AutomationProperties.GetName(text));
            Assert.Equal("Clear filter for Task", AutomationProperties.GetName(clear));
            Assert.Equal("Filter Approved", AutomationProperties.GetName(approved));
            Assert.True(text.IsTabStop && status.IsTabStop && approved.IsTabStop);
            Assert.Contains("Esc", AutomationProperties.GetHelpText(text), StringComparison.Ordinal);
            Assert.Equal("All", status.SelectedItem);
            Assert.Equal("All", approved.SelectedItem);
            Assert.Equal(Visibility.Hidden, clear.Visibility);
            var summary = Assert.Single(Descendants<TextBlock>(grid), block => AutomationProperties.GetName(block) == "4");
            var resets = 0;
            ((INotifyCollectionChanged)grid.Items).CollectionChanged += (_, args) =>
            {
                if (args.Action == NotifyCollectionChangedAction.Reset) resets++;
            };
            text.SetCurrentValue(TextBox.TextProperty, "  B ");
            status.SetCurrentValue(Selector.SelectedItemProperty, closed);
            approved.SetCurrentValue(Selector.SelectedItemProperty, false);
            vm.Query = "b";
            vm.SelectedStatus = (dynamic)open;
            Assert.Equal(0, resets);
            VerifyTitles(grid, "Ab");
            Assert.Equal(1, resets);
            Assert.Equal("1", summary.Text);
            Assert.Equal(Visibility.Visible, clear.Visibility);
            approved.SetCurrentValue(Selector.SelectedIndexProperty, 0);
            VerifyTitles(grid, "Ab", "B");
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, host, 1, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            status.RaiseEvent(escape);
            Assert.True(escape.Handled);
            Assert.Equal("All", status.SelectedItem);
            vm.Query = string.Empty;
            clear.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            VerifyTitles(grid, "Ab", "B", "C");
            Assert.Equal("", text.Text);
            Assert.Equal(Visibility.Hidden, clear.Visibility);
            Assert.Equal("3", summary.Text);
            Assert.Equal(open, (object)vm.SelectedStatus);
            Assert.Equal(ListSortDirection.Ascending, Assert.Single(grid.Items.SortDescriptions).Direction);
            var enter = new KeyEventArgs(Keyboard.PrimaryDevice, host, 2, Key.Enter)
                { RoutedEvent = Keyboard.KeyDownEvent };
            text.RaiseEvent(enter);
            Assert.True(enter.Handled);
            Assert.Equal(ListSortDirection.Ascending, Assert.Single(grid.Items.SortDescriptions).Direction);
        });
    }

    [Fact]
    public void Filter_headers_keep_nested_values_on_recreation_and_clear_only_their_own_grid()
    {
        var fixture = PrepareTyped("""
            <StackPanel>
              <DataGrid ItemsSource="{Bind Rows}" Height="102" Virtualize="True"
                        LiveFiltering="True" CanUserAddRows="False">
                <Column Bind="Department.Name" Header="Team" FilterHeader="True" />
                <Column Bind="Status" FilterHeader="True" />
                <Column Bind="Title" Filter="{Bind TitleFilter}" />
              </DataGrid>
              <DataGrid ItemsSource="{Bind Rows}" Height="102" FilterHeaders="True" CanUserAddRows="False">
                <Column Bind="Title" />
              </DataGrid>
            </StackPanel>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var layout = Assert.IsType<StackPanel>(view.Content);
            var grid = Assert.IsType<DataGrid>(layout.Children[0]);
            var sibling = Assert.IsType<DataGrid>(layout.Children[1]);
            dynamic vm = CreateTicketsVm(asm);
            var type = asm.GetType("NativePrepareFixture.TicketStatus", true)!;
            var open = Enum.Parse(type, "Open");
            var closed = Enum.Parse(type, "Closed");
            dynamic a = AddTicket(asm, vm, "A", open);
            dynamic b = AddTicket(asm, vm, "Ab", open);
            AddTicket(asm, vm, "Ac", closed);
            AddTicket(asm, vm, "C", closed);
            a.Department = vm.Departments[1];
            vm.TitleFilter = "a";
            view.DataContext = (object)vm;
            using var host = HostHeaders(view);
            var initial = HeaderControl<TextBox>(grid, 0);
            initial.SetCurrentValue(TextBox.TextProperty, "sal");
            HeaderControl<ComboBox>(grid, 1).SetCurrentValue(Selector.SelectedItemProperty, open);
            HeaderControl<TextBox>(sibling, 0).SetCurrentValue(TextBox.TextProperty, "c");
            VerifyTitles(grid, "A");
            VerifyTitles(sibling, "Ac", "C");
            b.Department = a.Department;
            VerifyTitles(grid, "A", "Ab");
            a.Department = null;
            VerifyTitles(grid, "Ab");

            var template = grid.Columns[0].HeaderTemplate;
            grid.Columns[0].HeaderTemplate = null;
            VerifyTitles(grid, "Ab");
            grid.Columns[0].HeaderTemplate = template;
            VerifyTitles(grid, "Ab");
            var restored = HeaderControl<TextBox>(grid, 0);
            Assert.NotSame(initial, restored);
            Assert.Equal("sal", restored.Text);
            initial.SetCurrentValue(TextBox.TextProperty, "detached");
            VerifyTitles(grid, "Ab");

            var clear = HeaderControl<Button>(grid, 0);
            var all = Assert.IsType<MenuItem>(Assert.Single(clear.ContextMenu.Items.Cast<object>()));
            Assert.Equal("Ctrl+Shift+Delete", all.InputGestureText);
            all.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            VerifyTitles(grid, "A", "Ab", "Ac");
            VerifyTitles(sibling, "Ac", "C");
            Assert.Equal("", restored.Text);
            Assert.Equal("All", HeaderControl<ComboBox>(grid, 1).SelectedItem);
            Assert.Equal("a", (string)vm.TitleFilter);
        });
    }

    [Fact]
    public void Filter_headers_wait_for_edit_completion_and_discard_queued_updates_from_the_previous_source()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}" CanUserAddRows="False" FilterHeaders="True">
              <Column Bind="Title" Editable="True" />
            </DataGrid>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var open = Enum.Parse(asm.GetType("NativePrepareFixture.TicketStatus", true)!, "Open");
            object a = AddTicket(asm, vm, "A", open);
            AddTicket(asm, vm, "B", open);
            view.DataContext = (object)vm;
            using var host = HostHeaders(view);
            var input = HeaderControl<TextBox>(grid, 0);
            var items = Assert.IsAssignableFrom<IEditableCollectionView>(grid.ItemsSource);
            items.EditItem(a);
            input.SetCurrentValue(TextBox.TextProperty, "A");
            VerifyTitles(grid, "A", "B");
            input.SetCurrentValue(TextBox.TextProperty, "B");
            items.CommitEdit();
            VerifyTitles(grid, "B");
            items.AddNew();
            input.SetCurrentValue(TextBox.TextProperty, "A");
            grid.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(items.IsAddingNew);
            items.CancelNew();
            VerifyTitles(grid, "A");

            dynamic replacement = CreateTicketsVm(asm);
            AddTicket(asm, replacement, "B1", open);
            AddTicket(asm, replacement, "A1", open);
            input.SetCurrentValue(TextBox.TextProperty, "B");
            view.DataContext = (object)replacement;
            VerifyTitles(grid, "B1");
            Assert.NotSame(items, grid.ItemsSource);
            Assert.Equal("B", HeaderControl<TextBox>(grid, 0).Text);
        });
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("DeferFilterRefresh='False'", false)]
    [InlineData("DeferFilterRefresh='True'", true)]
    public void Filter_header_batching_can_be_selected_independently_for_bound_filter_grids(string option, bool defer)
    {
        var fixture = PrepareTyped($$"""
            <DataGrid ItemsSource="{Bind Rows}" Search="{Bind Query}" CanUserAddRows="False" {{option}}>
              <Column Bind="Title" Searchable="True" Filter="{Bind TitleFilter}" />
            </DataGrid>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var open = Enum.Parse(asm.GetType("NativePrepareFixture.TicketStatus", true)!, "Open");
            AddTicket(asm, vm, "A", open);
            AddTicket(asm, vm, "B", open);
            AddTicket(asm, vm, "AB", open);
            view.DataContext = (object)vm;
            VerifyTitles(grid, "A", "B", "AB");
            var resets = 0;
            ((INotifyCollectionChanged)grid.Items).CollectionChanged += (_, args) =>
            {
                if (args.Action == NotifyCollectionChangedAction.Reset) resets++;
            };
            vm.Query = "b";
            vm.TitleFilter = "a";
            Assert.Equal(defer ? 0 : 2, resets);
            VerifyTitles(grid, "AB");
            Assert.Equal(defer ? 1 : 2, resets);
        });
    }

    [Theory]
    [InlineData("", "Bind='Title' FilterHeader='True' Filter='{Bind TitleFilter}'")]
    [InlineData("", "Bind='Title' FilterHeader='True' HeaderTemplate='{StaticResource Header}'")]
    [InlineData("", "Bind='RegionCode' FilterHeader='True' Lookup='{Bind Regions}' SelectedValuePath='Code' DisplayMemberPath='Label'")]
    [InlineData("", "Bind='Count' FilterHeader='True'")]
    [InlineData("", "Bind='Title' FilterHeader='Yes'")]
    [InlineData("FilterHeaders='Yes'", "Bind='Title'")]
    [InlineData("FilterHeaders='True'", "Bind='Count'")]
    [InlineData("DeferFilterRefresh='True'", "Bind='Title'")]
    public void Filter_headers_reject_unsupported_or_conflicting_options(string options, string column) =>
        PrepareTyped($"<DataGrid ItemsSource='{{Bind Rows}}' {options}><Column {column} /></DataGrid>")
            .AssertFailure("TX0218");
}
