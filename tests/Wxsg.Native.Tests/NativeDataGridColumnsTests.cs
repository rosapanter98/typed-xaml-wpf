using System;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Build.Tasks;
using XamlToCSharpGenerator.WPF.Binding;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeDataGridColumnsTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;
    private const string Tx = "xmlns:tx=\"urn:typed-xaml\"";

    [Fact]
    public void Compact_columns_preserve_order_and_bind_nested_and_boolean_members()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid wx:DataGrid.RowType="local:Model">
                <Column Header="Customer" Width="2*" Bind="Child.Name" />
                <Column Bind="Flag" />
            </DataGrid>
            """, implicitProperties: true);
        fixture.AssertSuccess(2);
        var grid = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "DataGrid").Single();
        Assert.Equal("False", (string?)grid.Attribute("AutoGenerateColumns"));
        var columns = grid.Element(Wpf + "DataGrid.Columns")!.Elements().ToArray();
        Assert.Equal(["DataGridTextColumn", "DataGridCheckBoxColumn"], columns.Select(c => c.Name.LocalName));
        Assert.Equal("Customer", (string?)columns[0].Attribute("Header"));
        Assert.Equal("Child.Name", (string?)columns[0].Attribute("SortMemberPath"));
        Assert.Equal("2*", (string?)columns[0].Attribute("Width"));
        Assert.Equal("Flag", (string?)columns[1].Attribute("Header"));
        Assert.All(columns, c => Assert.Contains("__WXSG_Binding_", (string?)c.Attribute("Binding")));
    }

    [Fact]
    public void A_real_presentation_column_wins_over_the_short_name()
    {
        const string source = """
            [assembly: System.Windows.Markup.XmlnsDefinition("http://schemas.microsoft.com/winfx/2006/xaml/presentation", "Custom")]
            namespace Custom;
            public sealed class Column : System.Windows.Controls.DataGridTextColumn
            {
                public string Bind { get; set; } = "";
            }
            """;
        const string body = "<DataGrid><DataGrid.Columns><Column Bind='Custom'/></DataGrid.Columns></DataGrid>";
        var view = NativeTestSchema.Prepare(body, extraSource: source, implicitProperties: true);
        view.AssertSuccess(0);
        var stock = NativeTestSchema.Prepare(body, extraSource: source);
        stock.AssertSuccess(0);
        Assert.Equal(stock.Result.PreparedXaml, view.Result.PreparedXaml);
        var prepared = XDocument.Parse(view.Result.PreparedXaml);
        Assert.True(prepared.Descendants().Any(e => e.Name.LocalName == "Column" && (string?)e.Attribute("Bind") == "Custom"),
            view.Result.PreparedXaml);
    }

    [Fact]
    public void Explicit_column_can_share_a_native_collection()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid tx:DataGrid.RowType="local:Model" AutoGenerateColumns="False">
              <DataGrid.Columns>
                <tx:Column Bind="Name"/>
                <DataGridTextColumn Header="Notes" Binding="{Binding Notes}" />
              </DataGrid.Columns>
            </DataGrid>
            """, declarations: Tx);
        fixture.AssertSuccess(1);
        Assert.Equal(2, XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "DataGridTextColumn").Count());
    }

    [Theory]
    [InlineData("<StackPanel><Column Bind='Name'/></StackPanel>")]
    [InlineData("<DataGrid><Column Bind='Name'/></DataGrid>")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model'><Column Bind='Child.Typo'/></DataGrid>")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model'><Column Bind='Name' IsReadOnly='False'/></DataGrid>")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model' AutoGenerateColumns='True'><Column Bind='Name'/></DataGrid>")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model' tx:DataGrid.Columns='Flag'><Column Bind='Name'/></DataGrid>")]
    public void Invalid_compact_columns_fail_at_the_view(string body)
    {
        var result = NativeTestSchema.Prepare(body, declarations: Tx, implicitProperties: true).Result;
        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.IsError);
    }

    [Fact]
    public void Selected_columns_infer_the_row_and_compile_distinct_read_only_bindings_in_order()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid tx:DataGrid.Columns="Name, Quantity, Returned, Inspected" ItemsSource="{tx:Bind Rows}" />
            """, dataType: "local:Editor", declarations: Tx, extraSource: """
                namespace NativePrepareFixture;
                public sealed class Editor : Model
                {
                    public System.Collections.Generic.List<Checkout> Rows { get; } = new();
                }
                public sealed record Checkout(string Name, int Quantity, bool Returned, bool? Inspected);
                """);
        fixture.AssertSuccess(5);
        var grid = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "DataGrid").Single();
        Assert.Equal("False", (string?)grid.Attribute("AutoGenerateColumns"));
        Assert.Null(grid.Attribute(XName.Get("DataGrid.Columns", "urn:typed-xaml")));
        var columns = grid.Element(Wpf + "DataGrid.Columns")!.Elements().ToArray();
        Assert.Equal(["Name", "Quantity", "Returned", "Inspected"], columns.Select(c => (string?)c.Attribute("Header")));
        Assert.Equal(["DataGridTextColumn", "DataGridTextColumn", "DataGridCheckBoxColumn", "DataGridCheckBoxColumn"],
            columns.Select(c => c.Name.LocalName));
        Assert.Null(columns[2].Attribute("IsThreeState"));
        Assert.Equal("True", (string?)columns[3].Attribute("IsThreeState"));
        Assert.Equal(4, columns.Select(c => (string?)c.Attribute("Binding")).Distinct().Count());
        foreach (var column in columns)
        {
            Assert.Equal("True", (string?)column.Attribute("IsReadOnly"));
            Assert.Equal((string?)column.Attribute("Header"), (string?)column.Attribute("SortMemberPath"));
            Assert.Contains("__WXSG_Binding_", (string?)column.Attribute("Binding"), StringComparison.Ordinal);
        }
        Assert.Contains("BindingMode.OneTime", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Explicit_notifying_row_keeps_live_bindings_and_editor_references()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid tx:DataGrid.RowType="local:Model" AutoGenerateColumns="False" tx:DataGrid.Columns="Flag, Na&#109;e" />
            """, dataType: null, declarations: Tx);
        fixture.AssertSuccess(2);
        Assert.Contains("BindingMode.OneWay", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var references = WpfBindingReferenceService.FindPropertyReferences(fixture.Input, fixture.Compilation,
            fixture.Options, TestContext.Current.CancellationToken);
        Assert.Equal(["Flag", "Name"], references.Select(r => r.Property.Name));
        Assert.Equal(["Flag", "Na&#109;e"], references.Select(r => fixture.Input.Text.Substring(r.Span.Start, r.Span.Length)));
    }

    [Theory]
    [InlineData("<Grid tx:DataGrid.Columns='Name' />")]
    [InlineData("<DataGrid tx:DataGrid.Columns='Name' />")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model' tx:DataGrid.Columns='Name, Name' />")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model' tx:DataGrid.Columns='Name,' />")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model' tx:DataGrid.Columns='Child.Name' />")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model' tx:DataGrid.Columns='Name' AutoGenerateColumns='True' />")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model' tx:DataGrid.Columns='Name' AutoGenerateColumns='{Binding Flag}' />")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model' tx:DataGrid.Columns='Name'><DataGrid.Columns><DataGridTextColumn /></DataGrid.Columns></DataGrid>")]
    [InlineData("<DataGrid tx:DataGrid.RowType='local:Model'><tx:DataGrid.Columns>Name</tx:DataGrid.Columns></DataGrid>")]
    public void Invalid_or_conflicting_lists_fail_at_compile_time(string body)
        => NativeTestSchema.Prepare(body, declarations: Tx).AssertFailure("TX0218");

    [Fact]
    public void A_missing_row_member_points_at_its_token()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid tx:DataGrid.RowType="local:Model" tx:DataGrid.Columns="Name, Co&#117;tn, Flag" />
            """, declarations: Tx);
        fixture.AssertFailure("TX0215");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, error => error.Id == "TX0215");
        var span = fixture.Result.DiagnosticSpans[diagnostic];
        Assert.Equal("Co&#117;tn", fixture.Input.Text.Substring(span.Start, span.Length));
    }

    [Fact]
    public void The_source_map_distinguishes_synthetic_columns_from_authored_grid_properties()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid tx:DataGrid.RowType="local:Model" tx:DataGrid.Columns="Name,Flag" Tag="authored-marker" />
            """, declarations: Tx);
        fixture.AssertSuccess(2);
        var original = fixture.Input.Text;
        var prepared = fixture.Result.PreparedXaml;
        Assert.True(NativeXamlSourceMap.TryParse(fixture.Result.SourceMap, out var map));
        var authored = Point(original, "authored-marker");
        var survived = Point(prepared, "authored-marker");
        Assert.True(map!.TryMap(original, prepared, survived.Line, survived.Column, out var line, out var column));
        Assert.Equal(authored, (line, column));
        var generated = Point(prepared, "DataGridTextColumn");
        Assert.False(map.TryMap(original, prepared, generated.Line, generated.Column, out _, out _));

        static (int Line, int Column) Point(string text, string token)
        {
            var point = SourceText.From(text).Lines.GetLinePosition(text.IndexOf(token, StringComparison.Ordinal));
            return (point.Line + 1, point.Character + 1);
        }
    }
}
