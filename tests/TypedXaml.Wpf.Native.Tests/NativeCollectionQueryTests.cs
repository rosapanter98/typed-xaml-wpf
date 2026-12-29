using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Binding;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class NativeCollectionQueryTests
{
    private const string Model = """
        namespace NativePrepareFixture
        {
            public sealed class Loan
            {
                public string Equipment => "";
                public string? Borrower => null;
                public bool Returned => false;
                public int Quantity => 1;
                public static string Global => "";
                public string Secret { private get; set; } = "";
            }
            public sealed class Loans : System.ComponentModel.INotifyPropertyChanged
            {
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
                public Loan[] Rows => new Loan[0];
                public System.ComponentModel.BindingList<Loan> Bound => new System.ComponentModel.BindingList<Loan>();
                public string Query => "";
                public int Count => 0;
            }
        }
        """;

    private static NativeFixture Prepare(string body, bool compact = true) =>
        NativeTestSchema.Prepare(body, dataType: "local:Loans", extraSource: Model,
            implicitProperties: compact, implicitExtensions: compact);

    [Theory]
    [InlineData("ListBox")]
    [InlineData("ListView")]
    [InlineData("DataGrid")]
    public void Query_uses_view_model_for_search_and_rows_for_each_member(string host)
    {
        var fixture = Prepare($$"""
            <{{host}} SortBy="Equipment desc" GroupBy="Returned" Filter="Returned"
                      SearchMembers="Equipment, Borrower" Search="{Bind Query}" ItemsSource="{Bind Rows}" />
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        var control = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(XName.Get(host, NativeTestSchema.Presentation)).Single();
        Assert.Null(control.Attribute("ItemsSource"));
        Assert.Contains(control.Attributes(), a => a.Name.LocalName.EndsWith(".QuerySource"));
        Assert.Contains(control.Attributes(), a => a.Name.LocalName.EndsWith(".Search"));
        Assert.Contains(control.Attributes(), a => a.Name.LocalName.EndsWith(".QueryPlan"));
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
    }

    [Fact]
    public void Qualified_queries_keep_plans_separate_and_ordinary_sources_untouched()
    {
        var fixture = Prepare("""
            <StackPanel>
              <ListBox ItemsSource="{wx:Bind Rows}" wx:Items.SortBy="Quantity asc" />
              <ListBox wx:Items.Filter="Returned" ItemsSource="{wx:Bind Rows}" />
              <ListBox ItemsSource="{wx:Bind Rows}" />
            </StackPanel>
            """, compact: false);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        var lists = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(XName.Get("ListBox", NativeTestSchema.Presentation)).ToArray();
        var selectors = lists.SelectMany(list => list.Attributes()).Where(a => a.Name.LocalName.EndsWith(".QueryPlan")).ToArray();
        Assert.Equal(2, selectors.Length);
        Assert.NotEqual(selectors[0].Value, selectors[1].Value);
        Assert.NotNull(lists[2].Attribute("ItemsSource"));
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
    }

    [Fact]
    public void Sorting_with_implicit_columns_keeps_the_inferred_row()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Rows}" SortBy="Equipment" CanUserAddRows="False">
              <Column Bind="Equipment" IsReadOnly="True"/>
            </DataGrid>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        Assert.Contains("DataGridTextColumn", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("SearchProperty", fixture.Result.GeneratedSource);
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
    }

    [Fact]
    public void Compact_columns_share_a_single_grid_query_and_keep_independent_typed_filters()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Rows}" Search="{Bind Query}" LiveSorting="True" LiveFiltering="True">
              <Column Bind="Equipment" Sort="Ascending" Searchable="True" Filter="{Bind Query}"/>
              <Column Bind="Borrower" Sort="Desc" Searchable="True" Filter="{Bind Query}"/>
            </DataGrid>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        var grid = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(XName.Get("DataGrid", NativeTestSchema.Presentation)).Single();
        Assert.Null(grid.Attribute("ItemsSource"));
        Assert.Single(grid.Attributes(), a => a.Name.LocalName.EndsWith(".QueryPlan"));
        Assert.Single(grid.Attributes(), a => a.Name.LocalName.EndsWith(".Search"));
        Assert.Equal(2, grid.Attributes().Count(a => a.Name.LocalName.Contains(".ColumnFilter")));
        Assert.DoesNotContain(grid.Descendants().Attributes(), a => a.Name.LocalName is "Filter" or "Searchable" or "Sort");
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
    }

    [Theory]
    [InlineData("Sort='Descending'")]
    [InlineData("Filter='{wx:Bind Query}'")]
    public void Qualified_column_query_does_not_require_a_second_grid_option(string option)
    {
        var fixture = Prepare($$"""
            <DataGrid ItemsSource="{wx:Bind Rows}">
              <DataGrid.Columns>
                <wx:Column Bind="Borrower" {{option}} />
              </DataGrid.Columns>
            </DataGrid>
            """, compact: false);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        var grid = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(XName.Get("DataGrid", NativeTestSchema.Presentation)).Single();
        Assert.Single(grid.Attributes(), a => a.Name.LocalName.EndsWith(".QueryPlan"));
        Assert.Single(grid.Attributes(), a => a.Name.LocalName.EndsWith(".QuerySource"));
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
    }

    [Theory]
    [InlineData("", "Bind='Borrower' Sort='Sideways'")]
    [InlineData("SortBy='Equipment'", "Bind='Borrower' Sort='Ascending'")]
    [InlineData("", "Bind='Borrower' Searchable='True'")]
    [InlineData("Search='{Bind Query}'", "Bind='Borrower' Searchable='Yes'")]
    [InlineData("Search='{Bind Query}'", "Bind='Quantity' Searchable='True'")]
    [InlineData("Search='{Bind Query}' SearchMembers='Equipment'", "Bind='Borrower' Searchable='True'")]
    [InlineData("", "Bind='Borrower' Filter='{Bind Count}'")]
    [InlineData("", "Bind='Borrower' Filter='{Binding Query}'")]
    [InlineData("", "Bind='Quantity' Filter='{Bind Query}'")]
    public void Column_query_rejects_conflicting_options_and_untyped_filters(string grid, string column) =>
        Prepare($"<DataGrid ItemsSource='{{Bind Rows}}' {grid}><Column {column}/></DataGrid>").AssertFailure("TX0218");

    [Theory]
    [InlineData("Equipment", "", true, true, true)]
    [InlineData("Borrower", "SortBy='Quantity'", false, true, true)]
    [InlineData("Equipment", "SearchMembers='Borrower' Search='{Bind Query}'", true, false, true)]
    [InlineData("Quantity", "", true, false, true)]
    [InlineData("Returned", "", true, false, true)]
    public void Column_query_completion_respects_the_row_type_and_grid_query(string path, string options, bool sort, bool searchable, bool filter)
    {
        var fixture = Prepare($"<DataGrid ItemsSource='{{Bind Rows}}' {options}><Column Bind='{path}' /></DataGrid>");
        var completion = WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options, false,
            fixture.Input.Text.IndexOf("/>", System.StringComparison.Ordinal), TestContext.Current.CancellationToken,
            implicitProperties: true, attributeName: true, implicitExtensions: true);
        Assert.NotNull(completion);
        Assert.Equal(sort, completion.Members.Contains("Sort"));
        Assert.Equal(searchable, completion.Members.Contains("Searchable"));
        Assert.Equal(filter, completion.Members.Contains("Filter"));
    }

    [Fact]
    public void Disabled_column_search_does_not_take_ownership_of_items_source()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Rows}"><Column Bind="Quantity" Searchable="False"/></DataGrid>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        Assert.DoesNotContain("QueryState", fixture.Result.GeneratedSource);
    }

    [Fact]
    public void Live_options_are_independent_per_query_and_support_both_spellings()
    {
        var fixture = Prepare("""
            <StackPanel>
              <ListView ItemsSource="{Bind Rows}" SortBy="Equipment desc, Borrower ASC"
                        GroupBy="Returned, Equipment" LiveSorting="True" LiveGrouping="True"/>
              <ListBox ItemsSource="{wx:Bind Rows}" wx:Items.Search="{wx:Bind Query}"
                       wx:Items.SearchMembers="Equipment, Borrower" wx:Items.LiveFiltering="True"/>
              <DataGrid ItemsSource="{Bind Rows}" Filter="Returned" LiveFiltering="True"/>
            </StackPanel>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
        Assert.DoesNotContain("LiveSorting", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("LiveGrouping", fixture.Result.PreparedXaml);
        Assert.DoesNotContain("LiveFiltering", fixture.Result.PreparedXaml);
    }

    [Fact]
    public void Each_key_is_a_separate_reference_including_the_original_xml_spelling()
    {
        var fixture = Prepare("""
            <ListBox ItemsSource="{Bind Rows}" SortBy="Equipment desc,   Qu&#97;ntity ASC"
                     GroupBy="Returned, Borrower" />
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        var keys = WpfBindingReferenceService.FindPropertyReferences(fixture.Input, fixture.Compilation, fixture.Options,
            TestContext.Current.CancellationToken, directOnly: false, implicitProperties: true, implicitExtensions: true)
            .Where(reference => reference.Property.ContainingType.Name == "Loan").ToArray();
        Assert.Equal(["Equipment", "Quantity", "Returned", "Borrower"], keys.Select(key => key.Property.Name));
        Assert.Equal(["Equipment", "Qu&#97;ntity", "Returned", "Borrower"],
            keys.Select(key => fixture.Input.Text.Substring(key.Span.Start, key.Span.Length)));
    }

    [Fact]
    public void Disabled_live_options_do_not_create_a_view_or_emit_live_shaping()
    {
        var fixture = Prepare("""<ListBox ItemsSource="{Bind Rows}" LiveSorting="False" />""");
        fixture.AssertSuccess(1);
        var list = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(XName.Get("ListBox", NativeTestSchema.Presentation)).Single();
        Assert.NotNull(list.Attribute("ItemsSource"));
        Assert.Null(list.Attribute("LiveSorting"));
        Assert.DoesNotContain("ICollectionViewLiveShaping", fixture.Result.GeneratedSource);
    }

    [Theory]
    [InlineData("SortBy", "Quantity desc,   Missing asc")]
    [InlineData("GroupBy", "Equipment, Missing, Returned")]
    public void Invalid_later_key_points_to_the_authored_member(string option, string value)
    {
        var fixture = Prepare($"<ListView ItemsSource='{{Bind Rows}}' {option}='{value}' />");
        fixture.AssertFailure("TX0218");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, error => error.Id == "TX0218");
        var span = fixture.Result.DiagnosticSpans[diagnostic];
        Assert.Equal("Missing", fixture.Input.Text.Substring(span.Start, span.Length));
    }

    [Theory]
    [InlineData("Filter='Equipment'")]
    [InlineData("GroupBy='Equipment.Length'")]
    [InlineData("SortBy='Missing'")]
    [InlineData("SortBy='Equipment desc, Equipment asc'")]
    [InlineData("SortBy='Equipment desc, Borrower sideways'")]
    [InlineData("SortBy='Equipment desc,'")]
    [InlineData("SortBy='Equipment,,Borrower'")]
    [InlineData("GroupBy='Equipment, Equipment'")]
    [InlineData("GroupBy='Returned, Quantity desc'")]
    [InlineData("GroupBy=',Equipment'")]
    [InlineData("GroupBy='Returned' LiveGrouping='{Bind Query}'")]
    [InlineData("SortBy='Equipment' LiveSorting='Yes'")]
    [InlineData("LiveSorting='True'")]
    [InlineData("LiveGrouping='True'")]
    [InlineData("LiveFiltering='True' SortBy='Equipment'")]
    [InlineData("LiveFiltering='True' Filter='Returned' wx:Items.LiveFiltering='True'")]
    [InlineData("SortBy='Quantity sideways'")]
    [InlineData("SortBy='Secret'")]
    [InlineData("SortBy='Global'")]
    [InlineData("SortBy='Equipment' wx:Items.SortBy='Quantity'")]
    [InlineData("SearchMembers='Equipment'")]
    [InlineData("Search='{Bind Query}'")]
    [InlineData("Search='{Bind Count}' SearchMembers='Borrower'")]
    [InlineData("Search='{Binding Query}' SearchMembers='Borrower'")]
    [InlineData("Search='{Bind Query}' SearchMembers='Equipment, Quantity'")]
    [InlineData("Search='{Bind Query}' SearchMembers='Equipment, Equipment'")]
    [InlineData("Search='{Bind Query}' SearchMembers='Equipment,'")]
    public void Reject_bad_member_names_types_or_incomplete_queries(string options) =>
        Prepare($"<ListBox ItemsSource='{{Bind Rows}}' {options} />").AssertFailure("TX0218");

    [Theory]
    [InlineData("<ListBox SortBy='Quantity'/>")]
    [InlineData("<ListBox SortBy='Quantity' ItemsSource='{Binding Rows}'/>")]
    [InlineData("<ListBox SortBy='Quantity' ItemsSource='{Bind Bound}'/>")]
    [InlineData("<ComboBox wx:Items.SortBy='Quantity' ItemsSource='{Bind Rows}'/>")]
    public void Reject_unsupported_sources_and_hosts(string body) => Prepare(body).AssertFailure("TX0218");

    [Fact]
    public void Collection_query_emits_csharp9_code_and_clears_detached_source()
    {
        var fixture = Prepare("""
            <DataGrid ItemsSource="{Bind Rows}" Search="{Bind Query}" LiveSorting="True" LiveFiltering="True">
              <Column Bind="Equipment" Sort="Ascending" Searchable="True" Filter="{Bind Query}"/>
              <Column Bind="Borrower" Filter="{Bind Query}"/>
            </DataGrid>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        Assert.Contains("Source.Source = null;", fixture.Result.GeneratedSource);
        var parse9 = new CSharpParseOptions(LanguageVersion.CSharp9);
        NativeFixture.AssertCompiles(CSharpCompilation.Create(
            "Query9_" + System.Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9)],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary)));
    }

    private const string TypedFilterModel = """
        using System;
        using System.Collections.ObjectModel;
        using System.ComponentModel;
        namespace NativePrepareFixture
        {
            public enum TicketStatus { Open, InProgress, Closed }
            public enum PriorityLevel { Low, High }
            public sealed class DeptItem : INotifyPropertyChanged
            {
                private int id;
                private string name = "";
                private DeptItem? parent;
                public event PropertyChangedEventHandler? PropertyChanged;
                private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
                public int Id { get => id; set { id = value; Raise(nameof(Id)); } }
                public string Name { get => name; set { name = value; Raise(nameof(Name)); } }
                public DeptItem? Parent { get => parent; set { parent = value; Raise(nameof(Parent)); } }
                public string @class => Name;
            }
            public sealed class RegionItem
            {
                public string Code { get; set; } = "";
                public string Label { get; set; } = "";
            }
            public sealed class TicketRow : INotifyPropertyChanged
            {
                private string title = "";
                private TicketStatus status;
                private TicketStatus? secondaryStatus;
                private bool isUrgent;
                private bool? isApproved;
                private int? departmentId;
                private string? regionCode;
                private Guid tenantId;
                private int count;
                public event PropertyChangedEventHandler? PropertyChanged;
                private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
                public string Title { get => title; set { title = value; Raise(nameof(Title)); } }
                public TicketStatus Status { get => status; set { status = value; Raise(nameof(Status)); } }
                public TicketStatus? SecondaryStatus { get => secondaryStatus; set { secondaryStatus = value; Raise(nameof(SecondaryStatus)); } }
                public bool IsUrgent { get => isUrgent; set { isUrgent = value; Raise(nameof(IsUrgent)); } }
                public bool? IsApproved { get => isApproved; set { isApproved = value; Raise(nameof(IsApproved)); } }
                public int? DepartmentId { get => departmentId; set { departmentId = value; Raise(nameof(DepartmentId)); } }
                public string? RegionCode { get => regionCode; set { regionCode = value; Raise(nameof(RegionCode)); } }
                public Guid TenantId { get => tenantId; set { tenantId = value; Raise(nameof(TenantId)); } }
                public int Count { get => count; set { count = value; Raise(nameof(Count)); } }
                private DeptItem? department;
                public DeptItem? Department { get => department; set { department = value; Raise(nameof(Department)); } }
            }
            public sealed class TicketsVm : INotifyPropertyChanged
            {
                private string query = "";
                private string titleFilter = "";
                private TicketStatus? selectedStatus;
                private TicketStatus requiredStatus = TicketStatus.Open;
                private PriorityLevel? selectedPriority;
                private bool? selectedUrgent;
                private bool requiredUrgent;
                private bool? selectedApproved;
                private int? selectedDepartmentId;
                private int requiredDepartmentId = 1;
                private long? selectedLong;
                private string? selectedRegionCode;
                private Guid? selectedTenantId;
                public event PropertyChangedEventHandler? PropertyChanged;
                private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
                public ObservableCollection<TicketRow> Rows { get; } = new ObservableCollection<TicketRow>();
                public string[] Titles { get; } = new[] { "Repair camera", "Return camera", "Clean lens" };
                private ObservableCollection<DeptItem> departments = new ObservableCollection<DeptItem>
                {
                    new DeptItem { Id = 1, Name = "Engineering" },
                    new DeptItem { Id = 2, Name = "Sales" }
                };
                public ObservableCollection<DeptItem> Departments { get => departments; set { departments = value; Raise(nameof(Departments)); } }
                public ObservableCollection<RegionItem> Regions { get; } = new ObservableCollection<RegionItem>
                {
                    new RegionItem { Code = "US", Label = "United States" },
                    new RegionItem { Code = "US-East", Label = "US East" },
                    new RegionItem { Code = "EU", Label = "Europe" }
                };
                public string Query { get => query; set { query = value; Raise(nameof(Query)); } }
                public string TitleFilter { get => titleFilter; set { titleFilter = value; Raise(nameof(TitleFilter)); } }
                public TicketStatus? SelectedStatus { get => selectedStatus; set { selectedStatus = value; Raise(nameof(SelectedStatus)); } }
                public TicketStatus RequiredStatus { get => requiredStatus; set { requiredStatus = value; Raise(nameof(RequiredStatus)); } }
                public PriorityLevel? SelectedPriority { get => selectedPriority; set { selectedPriority = value; Raise(nameof(SelectedPriority)); } }
                public bool? SelectedUrgent { get => selectedUrgent; set { selectedUrgent = value; Raise(nameof(SelectedUrgent)); } }
                public bool RequiredUrgent { get => requiredUrgent; set { requiredUrgent = value; Raise(nameof(RequiredUrgent)); } }
                public bool? SelectedApproved { get => selectedApproved; set { selectedApproved = value; Raise(nameof(SelectedApproved)); } }
                public int? SelectedDepartmentId { get => selectedDepartmentId; set { selectedDepartmentId = value; Raise(nameof(SelectedDepartmentId)); } }
                public int RequiredDepartmentId { get => requiredDepartmentId; set { requiredDepartmentId = value; Raise(nameof(RequiredDepartmentId)); } }
                public long? SelectedLong { get => selectedLong; set { selectedLong = value; Raise(nameof(SelectedLong)); } }
                public string? SelectedRegionCode { get => selectedRegionCode; set { selectedRegionCode = value; Raise(nameof(SelectedRegionCode)); } }
                public Guid? SelectedTenantId { get => selectedTenantId; set { selectedTenantId = value; Raise(nameof(SelectedTenantId)); } }
                public DeptItem? SelectedDepartment { get; set; }
                public TicketsVm Filters => this;
            }
        }
        """;

    private static NativeFixture PrepareTyped(string body, bool compact = true) =>
        NativeTestSchema.Prepare(body, dataType: "local:TicketsVm", extraSource: TypedFilterModel,
            implicitProperties: compact, implicitExtensions: compact);

    private static NativeFixture PrepareFilterSource(string? column, string path) =>
        PrepareTyped(column is null
            ? $"<ListBox ItemsSource='{{Bind Rows}}' SearchMembers='Title' Search='{{Bind {path}}}'/>"
            : $"<DataGrid ItemsSource='{{Bind Rows}}'><Column Bind='{column}' Filter='{{Bind {path}}}'/></DataGrid>");

    [Theory]
    [InlineData("Status", "SelectedStatus", "RequiredStatus", "SelectedStatus")]
    [InlineData("SecondaryStatus", "Filters.RequiredStatus", "RequiredStatus", "SelectedStatus")]
    [InlineData("Count", "SelectedDepartmentId", "RequiredDepartmentId", "SelectedDepartmentId")]
    [InlineData("Department.Parent.Id", "SelectedDepartmentId", "RequiredDepartmentId", "SelectedDepartmentId")]
    [InlineData("IsApproved", "RequiredUrgent", "RequiredUrgent", "SelectedApproved", "SelectedUrgent")]
    [InlineData("TenantId", "SelectedTenantId", "SelectedTenantId")]
    [InlineData("Title", "TitleFilter", "Query", "SelectedRegionCode", "TitleFilter")]
    [InlineData(null, "Filters.Query", "Query", "SelectedRegionCode", "TitleFilter")]
    public void Filter_source_completion_accepts_only_compatible_view_model_properties(
        string? column, string path, params string[] expected)
    {
        var fixture = PrepareFilterSource(column, path);
        fixture.AssertSuccess(column is null ? 2 : 3);
        var caret = fixture.Input.Text.IndexOf(path, StringComparison.Ordinal) + path.LastIndexOf('.') + 1;
        var completion = WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options, false,
            caret, TestContext.Current.CancellationToken, implicitProperties: true, attributeName: false, implicitExtensions: true);
        Assert.NotNull(completion);
        Assert.Equal(expected, completion.Members.ToArray());
    }

    [Theory]
    [InlineData("Status", "Filters.SelectedStatu", "SelectedStatus")]
    [InlineData("Status", "Filtes.SelectedStatus", "Filters")]
    [InlineData("Status", "SelectedPriorty", null)]
    [InlineData("Count", "SelectedLon", null)]
    [InlineData(null, "Qury", "Query")]
    [InlineData(null, "SelectedLon", null)]
    public void Filter_source_typo_hints_check_the_leaf_type_and_preserve_intermediate_receivers(
        string? column, string path, string? expected)
    {
        var fixture = PrepareFilterSource(column, path);
        fixture.AssertFailure("TX0215");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0215");
        if (expected is null) Assert.DoesNotContain("Did you mean", diagnostic.Message, StringComparison.Ordinal);
        else Assert.Contains($"Did you mean '{expected}'?", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Typed_enum_column_filters_update_clear_and_refilter_at_runtime()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}">
              <Column Bind="Title" />
              <Column Bind="Status" Filter="{Bind SelectedStatus}" />
              <Column Bind="SecondaryStatus" Filter="{Bind SelectedStatus}" />
            </DataGrid>
            """);
        fixture.AssertSuccess(6);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var statusType = asm.GetType("NativePrepareFixture.TicketStatus", true)!;
            var open = Enum.Parse(statusType, "Open");
            var closed = Enum.Parse(statusType, "Closed");
            var inProgress = Enum.Parse(statusType, "InProgress");
            AddTicket(asm, vm, "A", open, open);
            AddTicket(asm, vm, "B", closed, closed);
            AddTicket(asm, vm, "C", open, null);
            AddTicket(asm, vm, "D", inProgress, inProgress);

            view.DataContext = (object)vm;
            PumpDispatcher(20);
            Assert.Equal(["A", "B", "C", "D"], VisibleTitles(grid));

            vm.SelectedStatus = (dynamic)open;
            PumpDispatcher(20);
            Assert.Equal(["A"], VisibleTitles(grid));

            vm.SelectedStatus = null;
            PumpDispatcher(20);
            Assert.Equal(["A", "B", "C", "D"], VisibleTitles(grid));

            vm.SelectedStatus = (dynamic)closed;
            PumpDispatcher(20);
            Assert.Equal(["B"], VisibleTitles(grid));
        });
    }

    [Fact]
    public void Typed_boolean_column_filters_distinguish_null_true_and_false()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}">
              <Column Bind="Title" />
              <Column Bind="IsUrgent" Filter="{Bind SelectedUrgent}" />
              <Column Bind="IsApproved" Filter="{Bind SelectedApproved}" />
            </DataGrid>
            """);
        fixture.AssertSuccess(6);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var statusType = asm.GetType("NativePrepareFixture.TicketStatus", true)!;
            var open = Enum.Parse(statusType, "Open");
            AddTicket(asm, vm, "UrgentApproved", open, isUrgent: true, isApproved: true);
            AddTicket(asm, vm, "UrgentUnset", open, isUrgent: true, isApproved: null);
            AddTicket(asm, vm, "NormalRejected", open, isUrgent: false, isApproved: false);

            view.DataContext = (object)vm;
            PumpDispatcher(20);
            Assert.Equal(["UrgentApproved", "UrgentUnset", "NormalRejected"], VisibleTitles(grid));

            vm.SelectedUrgent = true;
            PumpDispatcher(20);
            Assert.Equal(["UrgentApproved", "UrgentUnset"], VisibleTitles(grid));

            vm.SelectedApproved = true;
            PumpDispatcher(20);
            Assert.Equal(["UrgentApproved"], VisibleTitles(grid));

            vm.SelectedApproved = null;
            vm.SelectedUrgent = false;
            PumpDispatcher(20);
            Assert.Equal(["NormalRejected"], VisibleTitles(grid));

            vm.SelectedUrgent = null;
            PumpDispatcher(20);
            Assert.Equal(["UrgentApproved", "UrgentUnset", "NormalRejected"], VisibleTitles(grid));
        });
    }

    [Fact]
    public void Typed_column_filter_matches_substrings_when_lookup_items_are_the_strings_themselves()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}" CanUserAddRows="False">
              <Column Bind="Title" Lookup="{Bind Titles}" Filter="{Bind TitleFilter}" />
            </DataGrid>
            """);
        fixture.AssertSuccess(4);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var open = Enum.Parse(asm.GetType("NativePrepareFixture.TicketStatus", true)!, "Open");
            foreach (string title in vm.Titles) AddTicket(asm, vm, title, open);
            view.DataContext = (object)vm;
            vm.TitleFilter = "  CaMeRa  ";
            PumpDispatcher(20);
            Assert.Equal(["Repair camera", "Return camera"], VisibleTitles(grid));
            vm.TitleFilter = "";
            PumpDispatcher(20);
            Assert.Equal(["Repair camera", "Return camera", "Clean lens"], VisibleTitles(grid));
        });
    }

    [Fact]
    public void Key_backed_lookup_and_scalar_filters_match_exact_keys()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}">
              <Column Bind="Title" />
              <Column Bind="DepartmentId" Lookup="{Bind Departments}" SelectedValuePath="Id" DisplayMemberPath="Name"
                      Filter="{Bind SelectedDepartmentId}" />
              <Column Bind="RegionCode" Lookup="{Bind Regions}" SelectedValuePath="Code" DisplayMemberPath="Label"
                      Filter="{Bind SelectedRegionCode}" />
              <Column Bind="TenantId" Filter="{Bind SelectedTenantId}" />
            </DataGrid>
            """);
        fixture.AssertSuccess(10);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var statusType = asm.GetType("NativePrepareFixture.TicketStatus", true)!;
            var open = Enum.Parse(statusType, "Open");
            var tenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
            var tenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
            AddTicket(asm, vm, "EngUS", open, deptId: 1, regionCode: "US", tenantId: tenantA);
            AddTicket(asm, vm, "EngUSEast", open, deptId: 1, regionCode: "US-East", tenantId: tenantB);
            AddTicket(asm, vm, "SalesEU", open, deptId: 2, regionCode: "EU", tenantId: tenantA);
            AddTicket(asm, vm, "Unassigned", open, deptId: null, regionCode: null, tenantId: tenantB);

            view.DataContext = (object)vm;
            PumpDispatcher(20);
            Assert.Equal(["EngUS", "EngUSEast", "SalesEU", "Unassigned"], VisibleTitles(grid));

            // Key-backed int? lookup filter
            vm.SelectedDepartmentId = 1;
            PumpDispatcher(20);
            Assert.Equal(["EngUS", "EngUSEast"], VisibleTitles(grid));

            // Key-backed string lookup filter must exact-match ("US" must not match "US-East")
            vm.SelectedRegionCode = "US";
            PumpDispatcher(20);
            Assert.Equal(["EngUS"], VisibleTitles(grid));

            // Clearing string key to whitespace restores all matching rows
            vm.SelectedRegionCode = "   ";
            PumpDispatcher(20);
            Assert.Equal(["EngUS", "EngUSEast"], VisibleTitles(grid));

            // Guid? exact-match scalar filter
            vm.SelectedDepartmentId = null;
            vm.SelectedTenantId = tenantA;
            PumpDispatcher(20);
            Assert.Equal(["EngUS", "SalesEU"], VisibleTitles(grid));

            vm.SelectedTenantId = null;
            vm.SelectedRegionCode = "";
            PumpDispatcher(20);
            Assert.Equal(["EngUS", "EngUSEast", "SalesEU", "Unassigned"], VisibleTitles(grid));
        });
    }

    [Fact]
    public void Combined_search_string_and_typed_filters_support_live_filtering_and_deferred_edits()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}" Search="{Bind Query}" LiveFiltering="True">
              <Column Bind="Title" Searchable="True" Filter="{Bind TitleFilter}" />
              <Column Bind="Status" Filter="{Bind SelectedStatus}" />
              <Column Bind="IsUrgent" Filter="{Bind SelectedUrgent}" />
            </DataGrid>
            """);
        fixture.AssertSuccess(8);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            dynamic vm = CreateTicketsVm(asm);
            var statusType = asm.GetType("NativePrepareFixture.TicketStatus", true)!;
            var open = Enum.Parse(statusType, "Open");
            var closed = Enum.Parse(statusType, "Closed");
            dynamic alpha = AddTicket(asm, vm, "Alpha Server", open, isUrgent: true);
            dynamic beta = AddTicket(asm, vm, "Beta Server", closed, isUrgent: true);
            AddTicket(asm, vm, "Alpha Client", open, isUrgent: false);

            view.DataContext = (object)vm;
            vm.Query = "server";
            vm.TitleFilter = "alpha";
            vm.SelectedStatus = (dynamic)open;
            vm.SelectedUrgent = true;
            PumpDispatcher(20);
            Assert.Equal(["Alpha Server"], VisibleTitles(grid));

            // LiveFiltering="True" removes row when Status changes
            alpha.Status = (dynamic)closed;
            PumpDispatcher(20);
            Assert.Empty(VisibleTitles(grid));

            // Re-enabling match via live mutation brings row back
            vm.TitleFilter = "";
            beta.Status = (dynamic)open;
            PumpDispatcher(20);
            Assert.Equal(["Beta Server"], VisibleTitles(grid));

            // Deferred IEditableCollectionView refresh during active edit transaction
            var editable = Assert.IsAssignableFrom<IEditableCollectionView>(grid.ItemsSource);
            editable.EditItem((object)beta);
            Assert.True(editable.IsEditingItem);
            vm.SelectedStatus = (dynamic)closed;
            PumpDispatcher(20);
            // Still deferred while editing
            Assert.Equal(["Beta Server"], VisibleTitles(grid));

            editable.CommitEdit();
            PumpDispatcher(30);
            Assert.Equal(["Alpha Server"], VisibleTitles(grid));
        });
    }

    [Fact]
    public void Mixed_grids_sharing_column_filter_slots_with_different_types_work_independently()
    {
        var fixture = PrepareTyped("""
            <StackPanel>
              <DataGrid x:Name="TextGrid" ItemsSource="{Bind Rows}">
                <Column Bind="Title" Filter="{Bind TitleFilter}" />
              </DataGrid>
              <DataGrid x:Name="EnumGrid" ItemsSource="{Bind Rows}">
                <Column Bind="Status" Filter="{Bind SelectedStatus}" />
                <Column Bind="IsUrgent" Filter="{Bind RequiredUrgent}" />
              </DataGrid>
            </StackPanel>
            """);
        fixture.AssertSuccess(8);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var panel = Assert.IsType<StackPanel>(view.Content);
            var textGrid = Assert.IsType<DataGrid>(panel.Children[0]);
            var enumGrid = Assert.IsType<DataGrid>(panel.Children[1]);
            dynamic vm = CreateTicketsVm(asm);
            var statusType = asm.GetType("NativePrepareFixture.TicketStatus", true)!;
            var open = Enum.Parse(statusType, "Open");
            var closed = Enum.Parse(statusType, "Closed");
            AddTicket(asm, vm, "Alpha", open, isUrgent: false);
            AddTicket(asm, vm, "Beta", closed, isUrgent: true);

            view.DataContext = (object)vm;
            vm.TitleFilter = "  alp  ";
            vm.SelectedStatus = (dynamic)closed;
            vm.RequiredUrgent = true;
            PumpDispatcher(20);
            Assert.Equal(["Alpha"], VisibleTitles(textGrid));
            Assert.Equal(["Beta"], VisibleTitles(enumGrid));
        });
    }

    [Theory]
    [InlineData("Count", "{Bind SelectedLong}", "int", "long?")]
    [InlineData("Status", "{Bind SelectedPriority}", "TicketStatus", "PriorityLevel?")]
    public void Typed_column_filter_mismatch_identifies_expected_and_actual_types_at_the_filter(
        string column, string filter, string expected, string actual)
    {
        var fixture = PrepareTyped($"<DataGrid ItemsSource='{{Bind Rows}}'><Column Bind='{column}' Filter='{filter}'/></DataGrid>");
        fixture.AssertFailure("TX0218");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0218");
        Assert.Contains(expected, diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(actual, diagnostic.Message, StringComparison.Ordinal);
        var span = fixture.Result.DiagnosticSpans[diagnostic];
        Assert.Equal(filter, fixture.Input.Text.Substring(span.Start, span.Length));
    }

    [Theory]
    [InlineData("", "Bind='Status' Filter='{Bind Query}'")]
    [InlineData("", "Bind='Status' Filter='{Bind SelectedDepartmentId}'")]
    [InlineData("", "Bind='Status' Filter='{Bind SelectedPriority}'")]
    [InlineData("", "Bind='IsUrgent' Filter='{Bind SelectedDepartmentId}'")]
    [InlineData("", "Bind='IsUrgent' Filter='{Bind Query}'")]
    [InlineData("", "Bind='Count' Filter='{Bind Query}'")]
    [InlineData("", "Bind='Count' Filter='{Bind SelectedLong}'")]
    [InlineData("", "Bind='DepartmentId' Lookup='{Bind Departments}' SelectedValuePath='Id' Filter='{Bind Query}'")]
    [InlineData("", "Bind='RegionCode' Lookup='{Bind Regions}' SelectedValuePath='Code' Filter='{Bind SelectedDepartmentId}'")]
    [InlineData("", "Bind='Department' Lookup='{Bind Departments}' DisplayMemberPath='Name' Filter='{Bind SelectedDepartment}'")]
    [InlineData("Search='{Bind Query}'", "Bind='Status' Searchable='True'")]
    [InlineData("Search='{Bind Query}'", "Bind='IsUrgent' Searchable='True'")]
    [InlineData("Search='{Bind Query}'", "Bind='RegionCode' Lookup='{Bind Regions}' SelectedValuePath='Code' Searchable='True'")]
    public void Typed_column_filters_reject_mismatched_types_and_keep_searchable_string_only(string grid, string column) =>
        PrepareTyped($"<DataGrid ItemsSource='{{Bind Rows}}' {grid}><Column {column}/></DataGrid>").AssertFailure("TX0218");

    [Theory]
    [InlineData("Bind='Status'", false, true)]
    [InlineData("Bind='SecondaryStatus'", false, true)]
    [InlineData("Bind='IsUrgent'", false, true)]
    [InlineData("Bind='IsApproved'", false, true)]
    [InlineData("Bind='TenantId'", false, true)]
    [InlineData("Bind='DepartmentId' Lookup='{Bind Departments}' SelectedValuePath='Id' DisplayMemberPath='Name'", true, true)]
    [InlineData("Bind='RegionCode' Lookup='{Bind Regions}' SelectedValuePath='Code' DisplayMemberPath='Label'", true, true)]
    [InlineData("Bind='DepartmentId' Lookup='{Bind Departments}' SelectedValuePath='Id' DisplayMemberPath='Id'", false, true)]
    [InlineData("Bind='Department.Parent.Name'", true, true)]
    [InlineData("Bind='Department.Parent.Id'", false, true)]
    [InlineData("Bind='Department' Lookup='{Bind Departments}' DisplayMemberPath='Name'", false, false)]
    [InlineData("Bind='Status' Filter='{Bind SelectedStatus}'", false, false)]
    public void Typed_column_completion_offers_filter_on_enum_bool_scalar_and_key_lookup_only(string attrs, bool searchable, bool filter)
    {
        var fixture = PrepareTyped($"<DataGrid ItemsSource='{{Bind Rows}}'><Column {attrs} /></DataGrid>");
        var completion = WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options, false,
            fixture.Input.Text.IndexOf("/>", StringComparison.Ordinal), TestContext.Current.CancellationToken,
            implicitProperties: true, attributeName: true, implicitExtensions: true);
        Assert.NotNull(completion);
        Assert.Equal(searchable, completion.Members.Contains("Searchable"));
        Assert.Equal(filter, completion.Members.Contains("Filter"));
    }

    [Fact]
    public void Typed_column_filters_emit_csharp73_compatible_code()
    {
        var fixture = PrepareTyped("""
            <DataGrid ItemsSource="{Bind Rows}" Search="{Bind Query}" LiveFiltering="True">
              <Column Bind="Title" Searchable="True" Filter="{Bind TitleFilter}" />
              <Column Bind="Status" Filter="{Bind SelectedStatus}" />
              <Column Bind="SecondaryStatus" Filter="{Bind RequiredStatus}" />
              <Column Bind="IsUrgent" Filter="{Bind SelectedUrgent}" />
              <Column Bind="IsApproved" FilterHeader="True" />
              <Column Bind="DepartmentId" Lookup="{Bind Departments}" SelectedValuePath="Id" DisplayMemberPath="Name"
                      Filter="{Bind SelectedDepartmentId}" />
              <Column Bind="RegionCode" Lookup="{Bind Regions}" SelectedValuePath="Code" DisplayMemberPath="Label"
                      Filter="{Bind SelectedRegionCode}" />
              <Column Bind="TenantId" Filter="{Bind SelectedTenantId}" />
            </DataGrid>
            """);
        fixture.AssertSuccess(19);
        var parse9 = new CSharpParseOptions(LanguageVersion.CSharp9);
        NativeFixture.AssertCompiles(CSharpCompilation.Create(
            "Query9_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9)],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));

        // Also verify the emitted collection-query behavior class itself is C# 7.3 compatible.
        var controlsTree = CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9);
        var controlsDecl = controlsTree.GetRoot().DescendantNodes()
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax>()
            .Single(c => c.Identifier.ValueText.StartsWith("__WXSG_Controls_", StringComparison.Ordinal));
        var controlsClass = "namespace NativePrepareFixture\n{\n" + controlsDecl.ToFullString() + "\n}\n";
        var parse73 = new CSharpParseOptions(LanguageVersion.CSharp7_3);
        NativeFixture.AssertCompiles(CSharpCompilation.Create(
            "Query73_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(controlsClass, parse73)],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));
    }

    private static dynamic CreateTicketsVm(Assembly asm) =>
        Activator.CreateInstance(asm.GetType("NativePrepareFixture.TicketsVm", true)!)!;

    private static dynamic AddTicket(Assembly asm, dynamic vm, string title, object status,
        object? secondaryStatus = null, bool isUrgent = false, bool? isApproved = null,
        int? deptId = null, string? regionCode = null, Guid? tenantId = null)
    {
        dynamic row = Activator.CreateInstance(asm.GetType("NativePrepareFixture.TicketRow", true)!)!;
        row.Title = title;
        row.Status = (dynamic)status;
        if (secondaryStatus is not null) row.SecondaryStatus = (dynamic)secondaryStatus;
        row.IsUrgent = isUrgent;
        row.IsApproved = isApproved;
        row.DepartmentId = deptId;
        row.RegionCode = regionCode;
        if (tenantId is { } id) row.TenantId = id;
        vm.Rows.Add(row);
        return row;
    }

    private static string[] VisibleTitles(DataGrid grid)
    {
        var list = new List<string>();
        foreach (dynamic item in grid.Items)
            if (item != CollectionView.NewItemPlaceholder)
                list.Add((string)item.Title);
        return list.ToArray();
    }

    private static (Assembly Assembly, UserControl View) LoadLiveView(NativeFixture fixture)
    {
        var compilation = fixture.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, cancellationToken: TestContext.Current.CancellationToken));
        using var pe = new MemoryStream();
        var emit = compilation.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        pe.Position = 0;
        var asm = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromStream(pe);
        var asmName = asm.GetName().Name!;
        var xaml = Regex.Replace(fixture.Result.PreparedXaml, "\\s+x:Class=\"[^\"]+\"", string.Empty);
        xaml = xaml.Replace("clr-namespace:NativePrepareFixture\"", $"clr-namespace:NativePrepareFixture;assembly={asmName}\"");
        using var sr = new StringReader(xaml);
        using var xr = System.Xml.XmlReader.Create(sr);
        var schema = XamlReader.GetWpfSchemaContext();
        using var xamlReader = new System.Xaml.XamlXmlReader(xr, schema, new System.Xaml.XamlXmlReaderSettings { LocalAssembly = asm });
        return (asm, (UserControl)XamlReader.Load(xamlReader));
    }

    private static void PumpDispatcher(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
            finally
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                if (!dispatcher.HasShutdownStarted)
                    dispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
