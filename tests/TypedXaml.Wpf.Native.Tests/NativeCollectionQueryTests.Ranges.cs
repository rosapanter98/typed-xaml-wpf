using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Controls;
using TypedXaml.Wpf.Core.Binding;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class NativeCollectionQueryTests
{
    [Fact]
    public void DateOnly_range_completion_uses_the_grid_model_for_matching_bounds()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}">
              <Column Bind="Due" FilterMin="{Bind StartDate}" />
            </DataGrid>
            """, dataType: "local:Bounds", extraSource: """
                namespace NativePrepareFixture;
                public sealed record Row(System.DateOnly? Due);
                public sealed class Bounds : System.ComponentModel.INotifyPropertyChanged
                {
                    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                    public System.DateOnly? StartDate => null;
                    public System.DateTime StartTime => default;
                    public Row[] Rows => [];
                }
                """, implicitProperties: true, implicitExtensions: true);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        WpfBindingMemberCompletion? Complete(string prefix, bool attribute) => WpfBindingMemberCompletion.Find(
            fixture.Input, fixture.Compilation, fixture.Options, false,
            fixture.Input.Text.IndexOf(prefix, StringComparison.Ordinal) + prefix.Length, TestContext.Current.CancellationToken,
            implicitProperties: true, attributeName: attribute, implicitExtensions: true);
        var options = Complete("FilterM", true);
        Assert.NotNull(options);
        Assert.Equal(new[] { "FilterMax", "FilterMin" }, options.Members);
        var bounds = Complete("Start", false);
        Assert.NotNull(bounds);
        Assert.Equal("StartDate", Assert.Single(bounds.Members));
    }

    [Theory]
    [InlineData("Bind='Title' FilterMin='{Bind Query}'")]
    [InlineData("Bind='Status' FilterMax='{Bind SelectedStatus}'")]
    [InlineData("Bind='TenantId' FilterMin='{Bind SelectedTenantId}'")]
    [InlineData("Bind='IsApproved' FilterMax='{Bind SelectedApproved}'")]
    [InlineData("Bind='Count' FilterMin='2'")]
    [InlineData("Bind='Count' FilterMin='{Binding SelectedDepartmentId}'")]
    [InlineData("Bind='Count' FilterMax='{Bind TitleFilter}'")]
    [InlineData("Bind='Count' FilterMax='{Bind SelectedLong}'")]
    [InlineData("Bind='Count' FilterMin='{Bind SelectedDepartmentId}' Filter='{Bind RequiredDepartmentId}'")]
    [InlineData("Bind='DepartmentId' Lookup='{Bind Departments}' SelectedValuePath='Id' DisplayMemberPath='Name' FilterMax='{Bind RequiredDepartmentId}'")]
    [InlineData("Bind='Count' FilterMin='{Bind RequiredDepartmentId}' FilterHeader='True'")]
    [InlineData("Bind='{= Count * 2}' FilterMin='{Bind SelectedDepartmentId}'")]
    public void Range_filters_reject_unsupported_members_sources_or_conflicts(string options) =>
        PrepareTyped($"<DataGrid ItemsSource='{{Bind Rows}}'><Column {options} /></DataGrid>").AssertFailure("TX0218");

    [Theory]
    [InlineData("int", "int.MinValue", "int.MaxValue")]
    [InlineData("uint", "uint.MinValue", "uint.MaxValue")]
    [InlineData("double", "double.MinValue", "double.NaN")]
    [InlineData("System.DateOnly", "System.DateOnly.MinValue", "System.DateOnly.MaxValue")]
    public void A_missing_parent_or_nullable_leaf_never_becomes_the_minimum_value(string type, string min, string other)
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}" CanUserAddRows="False">
              <Column Bind="Detail.Value" FilterMin="{Bind Lower}" FilterMax="{Bind Upper}" />
            </DataGrid>
            """, dataType: "local:Bounds", extraSource: $$"""
                namespace NativePrepareFixture;
                public sealed record Detail({{type}}? Value);
                public sealed record Line(string Title, Detail? Detail);
                public sealed class Bounds : System.ComponentModel.INotifyPropertyChanged
                {
                    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                    public {{type}} Lower => {{min}};
                    public {{type}}? Upper => {{min}};
                    public Line[] Rows { get; } = {
                        new Line("Missing", null),
                        new Line("Null", new Detail(null)),
                        new Line("Minimum", new Detail({{min}})),
                        new Line("Other", new Detail({{other}}))
                    };
                }
                """, implicitProperties: true, implicitExtensions: true);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            view.DataContext = Activator.CreateInstance(asm.GetType("NativePrepareFixture.Bounds", true)!);
            VerifyTitles(Assert.IsType<DataGrid>(view.Content), "Minimum");
        });
    }

    [Theory]
    [InlineData("struct DateOnly { }", "System.DateOnly")]
    [InlineData("class Custom { public struct DateOnly { } }", "System.Custom.DateOnly")]
    public void Range_filters_reject_lookalikes_without_date_comparisons(string declaration, string type)
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}">
              <Column Bind="Due" FilterMin="{Bind Lower}" />
            </DataGrid>
            """, dataType: "local:Bounds", extraSource: $$"""
                namespace System { public {{declaration}} }
                namespace NativePrepareFixture
                {
                    public sealed record Row({{type}} Due);
                    public sealed class Bounds : System.ComponentModel.INotifyPropertyChanged
                    {
                        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                        public {{type}} Lower => default;
                        public Row[] Rows => [];
                    }
                }
                """, implicitProperties: true, implicitExtensions: true);
        fixture.AssertFailure("TX0218");
    }

    [Theory]
    [InlineData("System.DateTime", "System.DateOnly?")]
    [InlineData("System.DateOnly?", "System.DateTime?")]
    [InlineData("decimal?", "double?")]
    [InlineData("double", "float")]
    public void Bound_type_mismatches_are_reported_at_the_specific_range_option(string type, string bound)
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}">
              <Column Bind="Value" FilterMax="{Bind Threshold}" />
            </DataGrid>
            """, dataType: "local:Bounds", extraSource: $$"""
                namespace NativePrepareFixture;
                public sealed class Row { public {{type}} Value { get; set; } }
                public sealed class Bounds : System.ComponentModel.INotifyPropertyChanged
                {
                    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
                    public {{bound}} Threshold { get; set; }
                    public Row[] Rows { get; } = { new Row() };
                }
                """, implicitProperties: true, implicitExtensions: true);
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Message.Contains("FilterMax"));
    }

    [Fact]
    public void Both_open_ends_include_nulls_and_activated_ranges_are_inclusive_and_read_each_value_once()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}" CanUserAddRows="False" DeferFilterRefresh="True">
              <Column Bind="Amount" Format="N2" FilterMax="{Bind High}" FilterMin="{Bind Low}" />
              <Column Bind="Due" FilterMin="{Bind Start}" FilterMax="{Bind End}" />
            </DataGrid>
            """, dataType: "local:RangeVm", extraSource: """
                using System;
                using System.ComponentModel;
                namespace NativePrepareFixture;
                public sealed class Charge(string title, decimal? amount, DateOnly? due)
                {
                    public string Title => title;
                    public int Reads { get; set; }
                    public decimal? Amount { get { Reads++; return amount; } }
                    public DateOnly? Due => due;
                }
                public sealed class RangeVm : INotifyPropertyChanged
                {
                    public event PropertyChangedEventHandler? PropertyChanged;
                    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
                    private decimal? low, high;
                    private DateOnly? start, end;
                    public decimal? Low { get => low; set { low = value; Raise(nameof(Low)); } }
                    public decimal? High { get => high; set { high = value; Raise(nameof(High)); } }
                    public DateOnly? Start { get => start; set { start = value; Raise(nameof(Start)); } }
                    public DateOnly? End { get => end; set { end = value; Raise(nameof(End)); } }
                    public Charge[] Rows { get; } = {
                        new Charge("A", 2.001m, new DateOnly(2028, 2, 28)),
                        new Charge("B", 2.002m, new DateOnly(2028, 2, 29)),
                        new Charge("C", 2.003m, new DateOnly(2028, 3, 1)),
                        new Charge("D", null, null)
                    };
                }
                """, implicitProperties: true, implicitExtensions: true);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = Activator.CreateInstance(asm.GetType("NativePrepareFixture.RangeVm", true)!)!;
            view.DataContext = (object)vm;
            VerifyTitles(grid, "A", "B", "C", "D");
            void CheckReads(int expected)
            {
                dynamic row = vm.Rows[1];
                row.Reads = 0;
                var predicate = Assert.IsAssignableFrom<ICollectionView>(grid.ItemsSource).Filter!;
                Assert.True(predicate((object)row));
                Assert.Equal(expected, (int)row.Reads);
            }
            CheckReads(0);
            var resets = 0;
            ((INotifyCollectionChanged)grid.Items).CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Reset) resets++;
            };
            vm.Low = 2.002m;
            vm.High = 2.003m;
            Assert.Equal(0, resets);
            VerifyTitles(grid, "B", "C");
            Assert.Equal(1, resets);
            CheckReads(1);
            vm.High = 2.002m;
            VerifyTitles(grid, "B");
            vm.High = 2.001m;
            VerifyTitles(grid);
            vm.Low = null;
            VerifyTitles(grid, "A");
            vm.High = null;
            vm.Start = new DateOnly(2028, 2, 29);
            VerifyTitles(grid, "B", "C");
            vm.End = new DateOnly(2028, 2, 29);
            VerifyTitles(grid, "B");
            vm.Start = null;
            VerifyTitles(grid, "A", "B");
            vm.End = null;
            VerifyTitles(grid, "A", "B", "C", "D");
        });
    }

    [Fact]
    public void Nested_ranges_follow_hidden_rows_and_work_with_other_filters_and_edits()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{wx:Bind Rows}" CanUserAddRows="False" wx:Items.LiveFiltering="True"
                      wx:DataGrid.FilterHeaders="True" wx:DataGrid.DeferFilterRefresh="True">
              <DataGrid.Columns>
                <wx:Column Bind="Department.Id" FilterMin="{wx:Bind Filters.RequiredDepartmentId}" FilterMax="{wx:Bind SelectedDepartmentId}" />
                <wx:Column Bind="Status" Filter="{wx:Bind SelectedStatus}" />
                <wx:Column Bind="Title" Summary="Count" />
              </DataGrid.Columns>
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
            dynamic a = AddTicket(asm, vm, "A", open);
            dynamic b = AddTicket(asm, vm, "B", Enum.Parse(type, "Closed"));
            dynamic c = AddTicket(asm, vm, "C", open);
            a.Department = vm.Departments[0];
            b.Department = vm.Departments[1];
            view.DataContext = (object)vm;
            using var host = HostHeaders(view);
            VerifyTitles(grid, "A", "B");
            var header = HeaderControl<TextBox>(grid, 2);
            c.Department = b.Department;
            VerifyTitles(grid, "A", "B", "C");
            vm.RequiredDepartmentId = 2;
            vm.SelectedDepartmentId = 2;
            vm.SelectedStatus = (dynamic)open;
            VerifyTitles(grid, "C");
            a.Department.Id = 2;
            VerifyTitles(grid, "A", "C");
            c.Department = null;
            VerifyTitles(grid, "A");
            header.SetCurrentValue(TextBox.TextProperty, "C");
            VerifyTitles(grid);
            header.SetCurrentValue(TextBox.TextProperty, "");
            VerifyTitles(grid, "A");
            var edit = Assert.IsAssignableFrom<IEditableCollectionView>(grid.ItemsSource);
            edit.EditItem((object)a);
            vm.RequiredDepartmentId = 3;
            VerifyTitles(grid, "A");
            edit.CommitEdit();
            VerifyTitles(grid);
        });
    }

    [Fact]
    public void Single_bounds_and_a_pair_on_nonnullable_columns_combine_with_exact_filters()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}" CanUserAddRows="False">
              <Column Bind="Count" FilterMin="{Bind RequiredDepartmentId}" FilterMax="{Bind SelectedDepartmentId}" />
              <Column Bind="DepartmentId" FilterMax="{Bind SelectedDepartmentId}" />
              <Column Bind="Department.Id" FilterMin="{Bind SelectedDepartmentId}" />
              <Column Bind="Status" Filter="{Bind SelectedStatus}" />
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
            dynamic b = AddTicket(asm, vm, "B", open);
            dynamic c = AddTicket(asm, vm, "C", open, deptId: 1);
            a.Count = b.Count = c.Count = 1;
            a.Department = b.Department = vm.Departments[0];
            view.DataContext = (object)vm;
            VerifyTitles(grid, "A", "B", "C");
            vm.SelectedDepartmentId = 1;
            VerifyTitles(grid, "A");
            vm.SelectedDepartmentId = null;
            VerifyTitles(grid, "A", "B", "C");
        });
    }
}
