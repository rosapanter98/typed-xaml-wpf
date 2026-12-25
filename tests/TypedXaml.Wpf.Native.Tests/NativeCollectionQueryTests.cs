using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Binding;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeCollectionQueryTests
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
    [InlineData("Quantity", "", true, false, false)]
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
}
