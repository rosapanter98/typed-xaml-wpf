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
}
