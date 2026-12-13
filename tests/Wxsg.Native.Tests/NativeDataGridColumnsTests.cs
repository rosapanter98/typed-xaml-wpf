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
