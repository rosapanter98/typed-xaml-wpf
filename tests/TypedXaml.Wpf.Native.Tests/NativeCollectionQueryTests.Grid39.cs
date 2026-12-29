using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class NativeCollectionQueryTests
{
    [Theory]
    [InlineData("", "Bind='Count' FilterMin='{Bind RequiredDepartmentId}'", "B")]
    [InlineData("", "Bind='Count' FilterMax='{Bind RequiredDepartmentId}'", "A")]
    [InlineData("", "Bind='Title' FilterHeader='True'", "B")]
    [InlineData("FilterHeaders='True'", "Bind='Title'", "B")]
    [InlineData("wx:DataGrid.FilterHeaders='True' FilterHeaderDelay='250'", "Bind='Title'", "B")]
    public void A_single_column_filter_owns_its_view_with_direct_bindings(string options, string column, string expected)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <DataGrid ItemsSource="{Bind Rows}" {{options}} CanUserAddRows="False">
              <Column {{column}} />
            </DataGrid>
            """, dataType: "local:TicketsVm", extraSource: TypedFilterModel,
            implicitProperties: true, implicitExtensions: true, directBindings: true);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var open = Enum.Parse(asm.GetType("NativePrepareFixture.TicketStatus", true)!, "Open");
            dynamic a = AddTicket(asm, vm, "A", open);
            dynamic b = AddTicket(asm, vm, "B", open);
            a.Count = 1;
            b.Count = 3;
            vm.RequiredDepartmentId = 2;
            view.DataContext = (object)vm;
            using var host = HostHeaders(view);
            Assert.IsAssignableFrom<ICollectionView>(grid.ItemsSource);
            if (grid.Columns[0].HeaderTemplate is not null)
            {
                var input = HeaderControl<TextBox>(grid, 0);
                input.SetCurrentValue(TextBox.TextProperty, expected);
                HeaderKey(host, input, Key.Enter);
            }
            VerifyTitles(grid, expected);
        });
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("2147483648")]
    [InlineData("{Bind Query}")]
    public void Filter_header_delay_requires_literal_milliseconds(string delay) =>
        PrepareTyped($$"""
            <DataGrid ItemsSource="{Bind Rows}" FilterHeaders="True" FilterHeaderDelay="{{delay}}">
              <Column Bind="Title" />
            </DataGrid>
            """).AssertFailure("TX0218");

    [Theory]
    [InlineData("<DataGrid ItemsSource='{Bind Rows}' FilterHeaders='True' FilterHeaderDelay='50'><Column Bind='Status'/></DataGrid>")]
    [InlineData("<DataGrid ItemsSource='{Bind Rows}' FilterHeaderDelay='50'><Column Bind='Title' Filter='{Bind TitleFilter}'/></DataGrid>")]
    [InlineData("<ListBox ItemsSource='{Bind Rows}' wx:DataGrid.FilterHeaderDelay='50'/>")]
    public void Filter_header_delay_needs_a_grid_with_generated_text_input(string markup) =>
        PrepareTyped(markup).AssertFailure("TX0218");

    [Theory]
    [InlineData("")]
    [InlineData("FilterHeaderDelay='0'")]
    public void Immediate_text_headers_do_not_emit_a_timer(string option)
    {
        var fixture = PrepareTyped($$"""
            <DataGrid ItemsSource="{Bind Rows}" FilterHeaders="True" CanUserAddRows="False" {{option}}>
              <Column Bind="Title" />
            </DataGrid>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        Assert.DoesNotContain("DispatcherTimer", fixture.Result.GeneratedSource);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var open = Enum.Parse(asm.GetType("NativePrepareFixture.TicketStatus", true)!, "Open");
            AddTicket(asm, vm, "A", open);
            AddTicket(asm, vm, "B", open);
            view.DataContext = (object)vm;
            using var host = HostHeaders(view);
            HeaderControl<TextBox>(grid, 0).SetCurrentValue(TextBox.TextProperty, "B");
            VerifyTitles(grid, "B");
        });
    }

    private static bool HeaderKey(HwndSource host, TextBox input, Key key)
    {
        var keyEvent = new KeyEventArgs(Keyboard.PrimaryDevice, host, 1, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        input.RaiseEvent(keyEvent);
        return keyEvent.Handled;
    }

    [Fact]
    public void Typing_across_dispatcher_turns_refreshes_once_and_clear_cannot_restore_a_draft()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}" FilterHeaders="True" FilterHeaderDelay="200" CanUserAddRows="False">
              <Column Bind="Title" Header="Equipment" Summary="Count" />
              <Column Bind="Department.Name" Header="Team" />
            </DataGrid>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var open = Enum.Parse(asm.GetType("NativePrepareFixture.TicketStatus", true)!, "Open");
            AddTicket(asm, vm, "Camera", open);
            AddTicket(asm, vm, "Tripod", open);
            view.DataContext = (object)vm;
            using var host = HostHeaders(view);
            var input = HeaderControl<TextBox>(grid, 0);
            var clear = HeaderControl<Button>(grid, 0);
            Assert.Equal("Filter Equipment", AutomationProperties.GetName(input));
            Assert.Contains("Enter", AutomationProperties.GetHelpText(input), StringComparison.Ordinal);
            var resets = 0;
            ((INotifyCollectionChanged)grid.Items).CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Reset) resets++;
            };
            foreach (var term in new[] { "C", "Ca", "Cam" })
            {
                input.SetCurrentValue(TextBox.TextProperty, term);
                VerifyTitles(grid, "Camera", "Tripod");
            }
            Assert.Equal(0, resets);
            PumpDispatcher(400);
            VerifyTitles(grid, "Camera");
            Assert.Equal(1, resets);

            input.SetCurrentValue(TextBox.TextProperty, "tri");
            Assert.True(HeaderKey(host, input, Key.Escape));
            VerifyTitles(grid, "Camera", "Tripod");
            Assert.Equal("", input.Text);
            Assert.Equal(2, resets);
            input.SetCurrentValue(TextBox.TextProperty, "cam");
            clear.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal("", input.Text);
            input.SetCurrentValue(TextBox.TextProperty, "tri");
            var team = HeaderControl<TextBox>(grid, 1);
            team.SetCurrentValue(TextBox.TextProperty, "sales");
            var all = Assert.IsType<MenuItem>(Assert.Single(clear.ContextMenu.Items.Cast<object>()));
            all.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal("", input.Text);
            Assert.Equal("", team.Text);
            PumpDispatcher(400);
            VerifyTitles(grid, "Camera", "Tripod");
            Assert.Equal(2, resets);
        });
    }

    [Fact]
    public void Dropdowns_and_bound_search_use_applied_terms_until_enter_then_respect_edit_deferral()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{wx:Bind Rows}" wx:Items.Search="{wx:Bind Query}" CanUserAddRows="False"
                      wx:DataGrid.FilterHeaderDelay="2147483647" wx:DataGrid.DeferFilterRefresh="False">
              <wx:Column Bind="Title" FilterHeader="True" Searchable="True" Editable="True" />
              <wx:Column Bind="Status" FilterHeader="True" />
            </DataGrid>
            """, compact: false);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var type = asm.GetType("NativePrepareFixture.TicketStatus", true)!;
            var open = Enum.Parse(type, "Open");
            object a = AddTicket(asm, vm, "A", open);
            AddTicket(asm, vm, "B", open);
            AddTicket(asm, vm, "AB", Enum.Parse(type, "Closed"));
            view.DataContext = (object)vm;
            using var host = HostHeaders(view);
            var input = HeaderControl<TextBox>(grid, 0);
            input.SetCurrentValue(TextBox.TextProperty, "a");
            HeaderControl<ComboBox>(grid, 1).SetCurrentValue(Selector.SelectedItemProperty, open);
            VerifyTitles(grid, "A", "B");
            vm.Query = "b";
            VerifyTitles(grid, "B");
            vm.Query = "";
            Assert.True(HeaderKey(host, input, Key.Enter));
            Assert.Equal(["A"], VisibleTitles(grid));
            var edit = Assert.IsAssignableFrom<IEditableCollectionView>(grid.ItemsSource);
            edit.EditItem(a);
            input.SetCurrentValue(TextBox.TextProperty, "b");
            Assert.True(HeaderKey(host, input, Key.Enter));
            VerifyTitles(grid, "A");
            Assert.True(edit.IsEditingItem);
            edit.CommitEdit();
            VerifyTitles(grid, "B");
            edit.AddNew();
            input.SetCurrentValue(TextBox.TextProperty, "a");
            Assert.True(HeaderKey(host, input, Key.Enter));
            Assert.True(edit.IsAddingNew);
            edit.CancelNew();
            VerifyTitles(grid, "A");
        });
    }

    [Fact]
    public void Header_composition_owns_enter_and_escape_and_delays_the_intermediate_text()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}" FilterHeaders="True" FilterHeaderDelay="80" CanUserAddRows="False">
              <Column Bind="Title" />
            </DataGrid>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var open = Enum.Parse(asm.GetType("NativePrepareFixture.TicketStatus", true)!, "Open");
            AddTicket(asm, vm, "東京", open);
            AddTicket(asm, vm, "大阪", open);
            view.DataContext = (object)vm;
            using var host = HostHeaders(view);
            var input = HeaderControl<TextBox>(grid, 0);
            var composition = new TextComposition(InputManager.Current, input, "東");
            input.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
                { RoutedEvent = TextCompositionManager.PreviewTextInputStartEvent });
            input.SetCurrentValue(TextBox.TextProperty, "to");
            Assert.False(HeaderKey(host, input, Key.Enter));
            Assert.False(HeaderKey(host, input, Key.Escape));
            Assert.Equal("to", input.Text);
            PumpDispatcher(200);
            VerifyTitles(grid, "東京", "大阪");
            dynamic refreshed = CreateTicketsVm(asm);
            AddTicket(asm, refreshed, "大阪", open);
            AddTicket(asm, refreshed, "東京", open);
            view.DataContext = (object)refreshed;
            VerifyTitles(grid, "大阪", "東京");
            input.SetCurrentValue(TextBox.TextProperty, "tou");
            PumpDispatcher(200);
            VerifyTitles(grid, "大阪", "東京");
            input.PreviewTextInput += (_, e) => e.Handled = true;
            input.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
                { RoutedEvent = TextCompositionManager.PreviewTextInputEvent });
            input.SetCurrentValue(TextBox.TextProperty, "東");
            PumpDispatcher(200);
            VerifyTitles(grid, "東京");
            input.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
                { RoutedEvent = TextCompositionManager.PreviewTextInputStartEvent });
            input.SetCurrentValue(TextBox.TextProperty, "");
            PumpDispatcher(200);
            VerifyTitles(grid, "東京");
            input.SetCurrentValue(TextBox.TextProperty, "大");
            input.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
                { RoutedEvent = TextCompositionManager.PreviewTextInputEvent });
            Assert.True(HeaderKey(host, input, Key.Enter));
            VerifyTitles(grid, "大阪");

            // A UI Automation client can invoke Clear without moving keyboard focus.
            input.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
                { RoutedEvent = TextCompositionManager.PreviewTextInputStartEvent });
            input.SetCurrentValue(TextBox.TextProperty, "tou");
            HeaderControl<Button>(grid, 0).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            VerifyTitles(grid, "大阪", "東京");
            var template = grid.Columns[0].HeaderTemplate;
            grid.Columns[0].HeaderTemplate = null;
            PumpDispatcher(200);
            grid.Columns[0].HeaderTemplate = template;
            VerifyTitles(grid, "大阪", "東京");
            Assert.Empty(HeaderControl<TextBox>(grid, 0).Text);
        });
    }

    [Fact]
    public void Header_delay_pauses_offscreen_and_resumes_once_after_reattaching_the_grid()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}" FilterHeaders="True" FilterHeaderDelay="150" CanUserAddRows="False">
              <Column Bind="Title" />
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
            view.DataContext = (object)vm;
            using var host = HostHeaders(view);
            var items = Assert.IsAssignableFrom<ICollectionView>(grid.ItemsSource);
            var resets = 0;
            items.CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Reset) resets++;
            };
            var input = HeaderControl<TextBox>(grid, 0);
            input.SetCurrentValue(TextBox.TextProperty, "b");
            host.RootVisual = null;
            PumpDispatcher(300);
            Assert.False(grid.IsLoaded);
            Assert.Equal(0, resets);
            host.RootVisual = view;
            PumpDispatcher(300);
            VerifyTitles(grid, "B");
            Assert.Equal(1, resets);

            var restored = HeaderControl<TextBox>(grid, 0);
            restored.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice,
                new TextComposition(InputManager.Current, restored, "A"))
                { RoutedEvent = TextCompositionManager.PreviewTextInputStartEvent });
            restored.SetCurrentValue(TextBox.TextProperty, "unfinished");
            var template = grid.Columns[0].HeaderTemplate;
            grid.Columns[0].HeaderTemplate = null;
            PumpDispatcher(300);
            grid.Columns[0].HeaderTemplate = template;
            VerifyTitles(grid, "B");
            Assert.Equal("b", HeaderControl<TextBox>(grid, 0).Text);
            Assert.Equal(1, resets);
        });
    }

    [Fact]
    public void Header_recreation_keeps_the_draft_and_replacing_the_source_drops_the_old_timer()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}" FilterHeaderDelay="400" CanUserAddRows="False">
              <Column Bind="Title" FilterHeader="True" />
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
            dynamic replacement = CreateTicketsVm(asm);
            AddTicket(asm, replacement, "A2", open);
            AddTicket(asm, replacement, "B2", open);
            view.DataContext = (object)vm;
            using var host = HostHeaders(view);
            var input = HeaderControl<TextBox>(grid, 0);
            var template = grid.Columns[0].HeaderTemplate;
            input.SetCurrentValue(TextBox.TextProperty, "a");
            grid.Columns[0].HeaderTemplate = null;
            VerifyTitles(grid, "A", "B");
            grid.Columns[0].HeaderTemplate = template;
            VerifyTitles(grid, "A", "B");
            var restored = HeaderControl<TextBox>(grid, 0);
            Assert.NotSame(input, restored);
            Assert.Equal("a", restored.Text);
            input.SetCurrentValue(TextBox.TextProperty, "detached");
            Assert.True(HeaderKey(host, restored, Key.Enter));
            VerifyTitles(grid, "A");
            var oldView = Assert.IsAssignableFrom<ICollectionView>(grid.ItemsSource);
            restored.SetCurrentValue(TextBox.TextProperty, "b");
            view.DataContext = (object)replacement;
            VerifyTitles(grid, "B2");
            var resets = 0;
            oldView.CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Reset) resets++;
            };
            PumpDispatcher(600);
            VerifyTitles(grid, "B2");
            Assert.Equal(0, resets);
        });
    }
}
