using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Wxsg.Native.Tests;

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

    [Theory]
    [InlineData("Filter='Equipment'")]
    [InlineData("GroupBy='Equipment.Length'")]
    [InlineData("SortBy='Missing'")]
    [InlineData("SortBy='Equipment desc, Borrower'")]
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
}
