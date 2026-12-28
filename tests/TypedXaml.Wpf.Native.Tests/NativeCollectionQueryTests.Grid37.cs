using System;
using System.ComponentModel;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Binding;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class NativeCollectionQueryTests
{
    [Fact]
    public void Nested_search_and_typed_filters_follow_hidden_rows_and_replaced_parents()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}" Search="{Bind Query}" LiveFiltering="True" CanUserAddRows="False">
              <Column Bind="Department.Parent.Name" Searchable="True" Filter="{Bind TitleFilter}" />
              <Column Bind="Department.Parent.Id" Filter="{Bind SelectedDepartmentId}" />
            </DataGrid>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var open = Enum.Parse(asm.GetType("NativePrepareFixture.TicketStatus", true)!, "Open");
            dynamic a = AddTicket(asm, vm, "A", open);
            dynamic b = AddTicket(asm, vm, "B", open);
            vm.Query = "  ENGINE  ";
            vm.TitleFilter = "eer";
            vm.SelectedDepartmentId = 1;
            view.DataContext = (object)vm;
            VerifyTitles(grid);
            a.Department = vm.Departments[1];
            VerifyTitles(grid);
            a.Department.Parent = vm.Departments[0];
            VerifyTitles(grid, "A");
            b.Department = a.Department;
            VerifyTitles(grid, "A", "B");
            dynamic old = a.Department.Parent;
            dynamic replacement = CreateTicketsVm(asm).Departments[0];
            a.Department.Parent = replacement;
            old.Name = "Detached";
            VerifyTitles(grid, "A", "B");
            replacement.Name = "Engine";
            VerifyTitles(grid);
            replacement.Name = "Engineering";
            VerifyTitles(grid, "A", "B");
            replacement.Id = 0;
            VerifyTitles(grid);
            a.Department = null;
            vm.SelectedDepartmentId = 0;
            VerifyTitles(grid, "B");
            vm.Query = "";
            vm.TitleFilter = null;
            VerifyTitles(grid, "B"); // A missing receiver is not the numeric default.
            vm.SelectedDepartmentId = null;
            VerifyTitles(grid, "A", "B");
        });
    }

    [Fact]
    public void Key_lookup_matches_labels_before_any_cell_exists_and_reconnects_after_removal()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}" Search="{Bind Query}" LiveFiltering="True" CanUserAddRows="False">
              <Column Bind="Title" Searchable="True" />
              <Column Bind="DepartmentId" Lookup="{Bind Departments}" DisplayMemberPath="Name" SelectedValuePath="Id"
                      Searchable="True" Filter="{Bind SelectedDepartmentId}" />
            </DataGrid>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var open = Enum.Parse(asm.GetType("NativePrepareFixture.TicketStatus", true)!, "Open");
            dynamic a = AddTicket(asm, vm, "A", open, deptId: 1);
            AddTicket(asm, vm, "B", open, deptId: 2);
            AddTicket(asm, vm, "C", open, deptId: 99);
            AddTicket(asm, vm, "D", open);
            AddTicket(asm, vm, "Sales by title", open);
            vm.Query = "  SaLeS ";
            view.DataContext = (object)vm;
            VerifyTitles(grid, "B", "Sales by title");
            Assert.Null(grid.ItemContainerGenerator.ContainerFromIndex(0));
            vm.SelectedDepartmentId = 2;
            VerifyTitles(grid, "B");
            vm.SelectedDepartmentId = null;
            vm.Query = "2";
            VerifyTitles(grid);
            vm.Query = "sales";
            dynamic duplicate = CreateTicketsVm(asm).Departments[1];
            duplicate.Id = 1;
            vm.Departments.Add(duplicate); // The first matching key still supplies the displayed label.
            VerifyTitles(grid, "B", "Sales by title");
            vm.Departments.RemoveAt(0);
            VerifyTitles(grid, "A", "B", "Sales by title");
            duplicate.Name = "Support";
            vm.Departments[0].Id = 99;
            VerifyTitles(grid, "C", "Sales by title");
            a.DepartmentId = 99;
            VerifyTitles(grid, "A", "C", "Sales by title");
            var lookup = grid.Columns[1];
            grid.Columns.Remove(lookup);
            VerifyTitles(grid, "Sales by title");
            vm.Departments = CreateTicketsVm(asm).Departments;
            grid.Columns.Insert(0, lookup);
            VerifyTitles(grid, "B", "Sales by title");
            dynamic fresh = CreateTicketsVm(asm);
            fresh.Departments[1].Name = "Customer support";
            vm.Departments = fresh.Departments;
            VerifyTitles(grid, "Sales by title");
            vm.Departments[1].Name = "Field Sales";
            VerifyTitles(grid, "B", "Sales by title");
            view.DataContext = null;
            VerifyTitles(grid);
            fresh.Query = "field";
            AddTicket(asm, fresh, "New", open, deptId: 2);
            view.DataContext = (object)fresh;
            VerifyTitles(grid, "New");
        });
    }

    [Fact]
    public void Search_tracks_nested_keys_and_labels_across_nulls_replacements_and_directory_reset()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}" Search="{Bind Query}" LiveFiltering="True" CanUserAddRows="False">
              <Column Bind="Department.Id" Lookup="{Bind Departments}" SelectedValuePath="Id"
                      DisplayMemberPath="Parent.Name" Searchable="True" IsReadOnly="True" />
            </DataGrid>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var open = Enum.Parse(asm.GetType("NativePrepareFixture.TicketStatus", true)!, "Open");
            dynamic a = AddTicket(asm, vm, "A", open);
            dynamic keys = CreateTicketsVm(asm).Departments;
            dynamic choice = vm.Departments[0];
            dynamic parent = CreateTicketsVm(asm).Departments[1];
            choice.Id = 0;
            choice.Parent = parent;
            vm.Query = "sales";
            view.DataContext = (object)vm;
            VerifyTitles(grid); // A missing receiver does not match key zero.
            a.Department = keys[0];
            keys[0].Id = 0;
            VerifyTitles(grid, "A");
            choice.Parent = null;
            VerifyTitles(grid);
            choice.Parent = keys[1];
            parent.Name = "Detached";
            VerifyTitles(grid, "A");
            keys[1].Name = "Engineering";
            VerifyTitles(grid);
            keys[1].Name = "Sales";
            VerifyTitles(grid, "A");
            vm.Departments.Clear();
            VerifyTitles(grid);
            vm.Departments.Add(choice);
            VerifyTitles(grid, "A");
        });
    }

    [Fact]
    public void Search_uses_the_same_custom_key_equality_as_lookup_display()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}" Search="{Bind Query}" CanUserAddRows="False">
              <Column Bind="Code" Lookup="{Bind Rows}" SelectedValuePath="Code" DisplayMemberPath="Title"
                      Searchable="True" IsReadOnly="True" />
            </DataGrid>
            """, dataType: "local:TicketsVm", implicitProperties: true, implicitExtensions: true, extraSource: """
            namespace NativePrepareFixture
            {
                // Lookup display compares boxed keys. Typed equality can be a coarser relation.
                public sealed class Code : System.IEquatable<Code>
                {
                    public int Group { get; set; }
                    public bool Equals(Code? other) => Group == other?.Group;
                    public override int GetHashCode() => Group;
                }
                public sealed class Entry
                {
                    public Code Code { get; } = new Code();
                    public string Title { get; set; } = "";
                }
                public sealed class TicketsVm : System.ComponentModel.INotifyPropertyChanged
                {
                    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
                    public string Query => "north";
                    public Entry[] Rows { get; } = { new Entry { Title = "North" }, new Entry { Title = "South" } };
                }
            }
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            view.DataContext = (object)vm;
            VerifyTitles(grid, "North");
            Assert.Equal("South", grid.Columns[0].OnCopyingCellClipboardContent((object)vm.Rows[1]));
        });
    }

    [Fact]
    public void Lookup_search_preserves_exact_string_filter_and_defers_refresh_during_edit()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}" Search="{Bind Query}" CanUserAddRows="False">
              <Column Bind="RegionCode" Lookup="{Bind Regions}" DisplayMemberPath="Label" SelectedValuePath="Code"
                      Searchable="True" Filter="{Bind SelectedRegionCode}" />
              <Column Bind="DepartmentId" Lookup="{Bind Departments}" DisplayMemberPath="Name" SelectedValuePath="Id"
                      Searchable="True" />
            </DataGrid>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var open = Enum.Parse(asm.GetType("NativePrepareFixture.TicketStatus", true)!, "Open");
            object a = AddTicket(asm, vm, "A", open, deptId: 1, regionCode: "US");
            AddTicket(asm, vm, "B", open, deptId: 2, regionCode: "US-East");
            view.DataContext = (object)vm;
            vm.Query = "us";
            VerifyTitles(grid, "B"); // "US" is a stored key, not a substring of "United States".
            vm.SelectedRegionCode = "US";
            VerifyTitles(grid);
            vm.Query = "united";
            VerifyTitles(grid, "A");
            vm.SelectedRegionCode = null;
            vm.Query = "engine";
            VerifyTitles(grid, "A");
            var cursor = Assert.IsAssignableFrom<ICollectionView>(grid.ItemsSource);
            Assert.True(cursor.MoveCurrentTo(a));
            int resets = 0;
            cursor.CollectionChanged += (_, e) =>
            {
                if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++;
            };
            vm.Departments[0].Name = "Engine room";
            vm.Departments[1].Name = "Field Sales";
            VerifyTitles(grid, "A");
            Assert.Same(a, cursor.CurrentItem);
            Assert.Equal(0, resets);
            Assert.Equal("Engine room", grid.Columns[1].OnCopyingCellClipboardContent(a));
            var edits = Assert.IsAssignableFrom<IEditableCollectionView>(cursor);
            edits.EditItem(a);
            vm.Departments[0].Name = "Support";
            vm.Departments[1].Name = "Engineering";
            VerifyTitles(grid, "A");
            Assert.True(edits.IsEditingItem);
            edits.CommitEdit();
            VerifyTitles(grid, "B");

            edits.AddNew();
            vm.Departments[1].Name = "Sales";
            vm.Departments[0].Name = "Engineering";
            VerifyTitles(grid, "B", "");
            Assert.True(edits.IsAddingNew);
            edits.CancelNew();
            VerifyTitles(grid, "A");
        });
    }

    private static void VerifyTitles(DataGrid grid, params string[] titles)
    {
        grid.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
        Assert.Equal(titles, VisibleTitles(grid));
    }

    [Fact]
    public void Nearby_grids_keep_text_filter_whitespace_independent_of_exact_keys()
    {
        var fixture = PrepareTyped("""
            <StackPanel>
              <DataGrid ItemsSource="{Bind Rows}" CanUserAddRows="False">
                <Column Bind="Department.Name" Filter="{Bind TitleFilter}" />
              </DataGrid>
              <DataGrid ItemsSource="{Bind Rows}" CanUserAddRows="False">
                <Column Bind="RegionCode" Lookup="{Bind Regions}" SelectedValuePath="Code"
                        DisplayMemberPath="Label" Filter="{Bind SelectedRegionCode}" />
              </DataGrid>
            </StackPanel>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grids = Assert.IsType<StackPanel>(view.Content).Children;
            var departments = Assert.IsType<DataGrid>(grids[0]);
            var regions = Assert.IsType<DataGrid>(grids[1]);
            dynamic vm = CreateTicketsVm(asm);
            var open = Enum.Parse(asm.GetType("NativePrepareFixture.TicketStatus", true)!, "Open");
            AddTicket(asm, vm, "A", open, regionCode: "US").Department = vm.Departments[0];
            AddTicket(asm, vm, "B", open, regionCode: "EU").Department = vm.Departments[1];
            vm.TitleFilter = "eng";
            vm.SelectedRegionCode = "US";
            view.DataContext = (object)vm;
            VerifyTitles(departments, "A");
            VerifyTitles(regions, "A");

            var rows = Assert.IsAssignableFrom<ICollectionView>(departments.ItemsSource);
            int resets = 0;
            rows.CollectionChanged += (_, e) =>
            {
                if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++;
            };
            vm.TitleFilter = " eng ";
            vm.SelectedRegionCode = " US ";
            VerifyTitles(regions);
            VerifyTitles(departments, "A");
            Assert.Equal(0, resets);
            vm.TitleFilter = " sales ";
            VerifyTitles(departments, "B");
        });
    }

    [Theory]
    [InlineData("Bind='DepartmentId' Lookup='{Bind Departments}' DisplayMemberPath='Id' SelectedValuePath='Id'")]
    [InlineData("Bind='DepartmentId' Lookup='{StaticResource List}' DisplayMemberPath='Name' SelectedValuePath='Id'")]
    [InlineData("Bind='Department.Parent.Id'")]
    public void Search_rejects_untyped_or_non_string_labels(string column) =>
        PrepareTyped($"<DataGrid ItemsSource='{{Bind Rows}}' Search='{{Bind Query}}'><Column {column} Searchable='True'/></DataGrid>")
            .AssertFailure("TX0218");

    [Theory]
    [InlineData("Bind='Department.Parent.Name'", false)]
    [InlineData("Bind='DepartmentId' Lookup='{Bind Departments}' SelectedValuePath='Id' DisplayMemberPath='Name'", true)]
    public void Older_packages_do_not_offer_query_extensions(string column, bool existingFilter)
    {
        var fixture = PrepareTyped($"<DataGrid ItemsSource='{{Bind Rows}}'><Column {column} /></DataGrid>");
        foreach (var current in new[] { true, false, true })
        {
            var completion = WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options, false,
                fixture.Input.Text.IndexOf("/>", StringComparison.Ordinal), TestContext.Current.CancellationToken,
                implicitProperties: true, attributeName: true, implicitExtensions: true, supportsGrid35: true, supportsGrid37: current);
            Assert.NotNull(completion);
            Assert.Equal(current, completion.Members.Contains("Searchable"));
            Assert.Equal(current || existingFilter, completion.Members.Contains("Filter"));
        }
    }

    [Fact]
    public void Qualified_nested_query_escapes_keywords_and_omits_unused_lookup_search()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{wx:Bind Rows}" wx:Items.Search="{wx:Bind Query}">
              <DataGrid.Columns>
                <wx:Column Bind="Department.class" Searchable="True" Filter="{wx:Bind TitleFilter}"/>
                <wx:Column Bind="DepartmentId" Lookup="{wx:Bind Departments}" SelectedValuePath="Id" DisplayMemberPath="Name"/>
              </DataGrid.Columns>
            </DataGrid>
            """, compact: false);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        Assert.DoesNotContain("MatchingKeys", fixture.Result.GeneratedSource);
        Assert.DoesNotContain("WatchLookups", fixture.Result.GeneratedSource);
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
    }
}
