using System;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Build.Tasks;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeGridShorthandTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;
    private const string TypedNamespace = "xmlns:tx=\"urn:typed-xaml\"";

    [Fact]
    public void Compact_lengths_and_placement_lower_alongside_compiled_bindings()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Grid RowDefinitions=" Auto, *, 30 " ColumnDefinitions="1.5*, 120, 0">
              <Border tx:Grid=" 1, 2, 2, 3 " Tag="{wx:Bind Name}" />
            </Grid>
            """, declarations: TypedNamespace);
        fixture.AssertSuccess(1);
        var grid = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "Grid"));
        Assert.Equal(new[] { "Grid.RowDefinitions", "Grid.ColumnDefinitions", "Border" },
            grid.Elements().Select(element => element.Name.LocalName));
        Assert.Equal(new[] { "Auto", "*", "30" },
            grid.Element(Wpf + "Grid.RowDefinitions")!.Elements(Wpf + "RowDefinition").Select(row => (string?)row.Attribute("Height")));
        Assert.Equal(new[] { "1.5*", "120", "0" },
            grid.Element(Wpf + "Grid.ColumnDefinitions")!.Elements(Wpf + "ColumnDefinition").Select(column => (string?)column.Attribute("Width")));
        Assert.Null(grid.Attribute("RowDefinitions"));
        Assert.Null(grid.Attribute("ColumnDefinitions"));
        var placed = grid.Element(Wpf + "Border")!;
        Assert.Null(placed.Attribute(XName.Get("Grid", "urn:typed-xaml")));
        Assert.Equal("1", (string?)placed.Attribute("Grid.Row"));
        Assert.Equal("2", (string?)placed.Attribute("Grid.Column"));
        Assert.Equal("2", (string?)placed.Attribute("Grid.RowSpan"));
        Assert.Equal("3", (string?)placed.Attribute("Grid.ColumnSpan"));
        Assert.Contains("__WXSG_Binding_", (string?)placed.Attribute("Tag"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_prefixed_child_gets_canonical_Wpf_placement_in_a_different_default_namespace()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Grid xmlns:p="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <p:Border xmlns="urn:other" tx:Grid="1,2" />
            </Grid>
            """, declarations: TypedNamespace);
        fixture.AssertSuccess(0);
        var child = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "Border"));
        Assert.Equal("1", (string?)child.Attribute(Wpf + "Grid.Row"));
        Assert.Equal("2", (string?)child.Attribute(Wpf + "Grid.Column"));
    }

    [Fact]
    public void Stock_definitions_and_nonconflicting_placement_survive()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Grid ColumnDefinitions="Auto,2*">
              <Grid.RowDefinitions>
                <RowDefinition Height="40" />
              </Grid.RowDefinitions>
              <Grid.Children>
                <Border tx:Grid="0,1" Grid.ColumnSpan="2" />
              </Grid.Children>
            </Grid>
            """, declarations: TypedNamespace);
        fixture.AssertSuccess(0);
        var xml = XDocument.Parse(fixture.Result.PreparedXaml);
        var row = Assert.Single(xml.Descendants(Wpf + "RowDefinition"));
        Assert.Equal("40", (string?)row.Attribute("Height"));
        var child = Assert.Single(xml.Descendants(Wpf + "Border"));
        Assert.Equal("0", (string?)child.Attribute("Grid.Row"));
        Assert.Equal("1", (string?)child.Attribute("Grid.Column"));
        Assert.Equal("2", (string?)child.Attribute("Grid.ColumnSpan"));
    }

    [Fact]
    public void Compact_grid_also_lowers_inside_a_classless_resource()
    {
        var fixture = NativeTestSchema.Prepare("<Border />");
        var input = new XamlFileInput("LayoutResources.xaml", "LayoutResources.xaml", "Page", """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:tx="urn:typed-xaml">
              <DataTemplate x:Key="Compact">
                <Grid RowDefinitions="Auto">
                  <Border tx:Grid="0,0" />
                </Grid>
              </DataTemplate>
            </ResourceDictionary>
            """);
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(input, fixture.Compilation, fixture.Options,
            TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var xml = XDocument.Parse(result.PreparedXaml);
        Assert.Equal("Auto", (string?)Assert.Single(xml.Descendants(Wpf + "RowDefinition")).Attribute("Height"));
        Assert.Equal("0", (string?)Assert.Single(xml.Descendants(Wpf + "Border")).Attribute("Grid.Row"));
    }

    [Theory]
    [InlineData("<Grid RowDefinitions='Auto,,*' />", "RowDefinitions", "comma-separated")]
    [InlineData("<Grid RowDefinitions='NaN' />", "RowDefinitions", "nonnegative")]
    [InlineData("<Grid ColumnDefinitions='1e900*' />", "ColumnDefinitions", "nonnegative")]
    [InlineData("<Grid ColumnDefinitions='-0.5*' />", "ColumnDefinitions", "nonnegative")]
    [InlineData("<Grid RowDefinitions='Auto'><Grid.RowDefinitions><RowDefinition /></Grid.RowDefinitions></Grid>", "RowDefinitions", "only once")]
    [InlineData("<Grid xml:space='preserve' RowDefinitions='Auto' />", "RowDefinitions", "xml:space")]
    [InlineData("<StackPanel><Border tx:Grid='0,0' /></StackPanel>", "Grid", "object children")]
    [InlineData("<Grid><Grid.Background tx:Grid='0,1'><SolidColorBrush Color='White' /></Grid.Background></Grid>", "Grid", "object children")]
    [InlineData("<Grid><Border tx:Grid='0,1,2' /></Grid>", "Grid", "row,column")]
    [InlineData("<Grid><Border tx:Grid='-1,0' /></Grid>", "Grid", "nonnegative")]
    [InlineData("<Grid><Border tx:Grid='0,1,0,1' /></Grid>", "Grid", "positive spans")]
    [InlineData("<Grid><Border tx:Grid='0,1' Grid.Row='0' /></Grid>", "Grid", "Grid.Row")]
    [InlineData("<Grid xmlns:p='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Border tx:Grid='0,1' p:Grid.Column='1' /></Grid>", "Grid", "Grid.Column")]
    [InlineData("<Grid><Border tx:Grid='0,1,2,3'><Grid.RowSpan>2</Grid.RowSpan></Border></Grid>", "Grid", "Grid.RowSpan")]
    public void Invalid_or_ambiguous_shorthand_reports_the_authored_attribute(string body, string name, string messagePart)
    {
        var fixture = NativeTestSchema.Prepare(body, declarations: TypedNamespace);
        fixture.AssertFailure("TX0218");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Contains(messagePart, diagnostic.Message, StringComparison.Ordinal);
        var source = XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo);
        var attribute = source.Descendants().Attributes().First(attribute => attribute.Name.LocalName == name &&
            (name != "Grid" || attribute.Name.NamespaceName == "urn:typed-xaml"));
        var line = (IXmlLineInfo)attribute;
        Assert.Equal(fixture.Input.FilePath, diagnostic.FilePath);
        Assert.Equal((line.LineNumber, line.LinePosition), (diagnostic.Line, diagnostic.Column));
    }

    [Fact]
    public void Alternate_prefixes_cannot_duplicate_the_same_xml_attribute()
    {
        const string body = "<Grid xmlns:alias='urn:typed-xaml'><Border tx:Grid='0,1' alias:Grid='0,1' /></Grid>";
        var fixture = NativeTestSchema.Prepare(body, declarations: TypedNamespace);

        fixture.AssertFailure("AXSG0001");
        var error = Assert.Single(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "AXSG0001");
        Assert.Equal((fixture.Input.FilePath, 2, body.IndexOf("alias:Grid", StringComparison.Ordinal) + 1),
            (error.FilePath, error.Line, error.Column));
    }

    [Fact]
    public void Source_map_keeps_authored_neighbors_and_leaves_synthetic_nodes_unmapped()
    {
        var fixture = NativeTestSchema.Prepare(
            "<Grid RowDefinitions='Auto,*'>\r\n  <Border tx:Grid='1,0' Tag='authored-marker' />\r\n</Grid>",
            declarations: TypedNamespace);
        fixture.AssertSuccess(0);
        var original = fixture.Input.Text;
        var prepared = fixture.Result.PreparedXaml;
        Assert.True(NativeXamlSourceMap.TryParse(fixture.Result.SourceMap, out var map));
        var originalPoint = Point(original, "authored-marker");
        var preparedPoint = Point(prepared, "authored-marker");
        Assert.True(map!.TryMap(original, prepared, preparedPoint.Line, preparedPoint.Column, out var line, out var column));
        Assert.Equal(originalPoint, (line, column));
        foreach (var token in new[] { "Grid.RowDefinitions", "RowDefinition Height", "Grid.Row=" })
        {
            var generated = Point(prepared, token);
            Assert.False(map.TryMap(original, prepared, generated.Line, generated.Column, out _, out _));
        }
    }

    private static (int Line, int Column) Point(string text, string token)
    {
        var index = text.IndexOf(token, StringComparison.Ordinal);
        Assert.True(index >= 0, "Missing token " + token);
        var point = SourceText.From(text).Lines.GetLinePosition(index);
        return (point.Line + 1, point.Character + 1);
    }
}
