using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class NativeCollectionQueryTests
{
    [Theory]
    [InlineData("SearchMode='Find'")]
    [InlineData("SearchMode='Filter' SearchMembers='Equipment'")]
    [InlineData("SearchMode='Find' Search='{Bind Query}'")]
    [InlineData("SearchMode='Find' Search='{Bind Count}' SearchMembers='Equipment'")]
    [InlineData("SearchMode='Find' Search='{Bind Query}' SearchMembers='Quantity'")]
    [InlineData("SearchMode='Find' Search='{Bind Query}' SearchMembers='Equipment.Length'")]
    [InlineData("SearchMode='' Search='{Bind Query}' SearchMembers='Equipment'")]
    [InlineData("SearchMode='Both' Search='{Bind Query}' SearchMembers='Equipment'")]
    [InlineData("SearchMode='{Bind Query}' Search='{Bind Query}' SearchMembers='Equipment'")]
    [InlineData("SearchMode='Filter' wx:DataGrid.SearchMode='Find' Search='{Bind Query}' SearchMembers='Equipment'")]
    public void Search_mode_requires_one_literal_and_a_valid_typed_search(string options) =>
        Prepare($"<DataGrid ItemsSource='{{Bind Rows}}' {options}/>").AssertFailure("TX0218");

    [Theory]
    [InlineData("ListBox")]
    [InlineData("ListView")]
    public void Search_mode_is_grid_only(string host) =>
        Prepare($$"""
            <{{host}} ItemsSource="{wx:Bind Rows}" wx:Items.Search="{wx:Bind Query}"
                      wx:Items.SearchMembers="Equipment" wx:DataGrid.SearchMode="Find"/>
            """, compact: false).AssertFailure("TX0218");

    [Theory]
    [InlineData("", "Department.Missing")]
    [InlineData("SearchMembers='Title'", "Department.Name")]
    public void Find_keeps_searchable_column_validation(string options, string path) =>
        PrepareTyped($$"""
            <DataGrid ItemsSource="{Bind Rows}" Search="{Bind Query}" SearchMode="Find" {{options}}>
                <Column Bind="{{path}}" Searchable="True"/>
            </DataGrid>
            """).AssertFailure("TX0218");

    [Theory]
    [InlineData("LiveFiltering='True'")]
    [InlineData("DeferFilterRefresh='True'")]
    [InlineData("DeferFilterRefresh='True' Filter='Returned'")]
    public void Find_does_not_supply_a_filter_for_live_or_deferred_refresh(string options) =>
        Prepare($$"""
            <DataGrid ItemsSource="{Bind Rows}" Search="{Bind Query}" SearchMembers="Equipment"
                      SearchMode="Find" {{options}}/>
            """).AssertFailure("TX0218");

    [Fact]
    public void Find_and_filter_can_share_lookup_types_and_use_independent_filtering()
    {
        var fixture = PrepareTyped("""
            <StackPanel>
                <DataGrid ItemsSource="{Bind Rows}" Search="{Bind Query}" SearchMode="find"
                          LiveFiltering="True" DeferFilterRefresh="True">
                    <Column Bind="Title" Filter="{Bind TitleFilter}"/>
                    <Column Bind="Department.Name" Searchable="True"/>
                    <Column Bind="DepartmentId" Lookup="{Bind Departments}" DisplayMemberPath="Name"
                            SelectedValuePath="Id" Searchable="True"/>
                </DataGrid>
                <DataGrid ItemsSource="{Bind Rows}" Search="{Bind Query}" SearchMode=" Filter "
                          LiveFiltering="True" DeferFilterRefresh="True">
                    <Column Bind="DepartmentId" Lookup="{Bind Departments}" DisplayMemberPath="Name"
                            SelectedValuePath="Id" Searchable="True"/>
                </DataGrid>
            </StackPanel>
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        var grids = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(XName.Get("DataGrid", NativeTestSchema.Presentation));
        Assert.DoesNotContain(grids.Attributes(), a => a.Name.LocalName.EndsWith("SearchMode"));
        NativeFixture.AssertCompiles(CSharpCompilation.Create("FindAndFilter",
            [CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, new CSharpParseOptions(LanguageVersion.CSharp9))],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));
    }

    [Fact]
    public void Qualified_find_supports_direct_members_and_a_live_row_predicate()
    {
        var fixture = Prepare("""
            <DataGrid wx:DataGrid.SearchMode="Find" wx:Items.SearchMembers="Equipment, Borrower"
                      wx:Items.Search="{wx:Bind Query}" ItemsSource="{wx:Bind Rows}"
                      wx:Items.LiveFiltering="True" wx:Items.Filter="Returned"/>
            """, compact: false);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
    }
}
