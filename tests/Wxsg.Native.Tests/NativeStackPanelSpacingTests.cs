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

public sealed class NativeStackPanelSpacingTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;
    private static readonly XNamespace Tx = "urn:typed-xaml";
    private static readonly XNamespace Xaml = NativeTestSchema.Xaml;
    private const string TypedNamespace = "xmlns:tx=\"urn:typed-xaml\"";

    [Fact]
    public void Vertical_spacing_preserves_order_names_and_compiled_bindings()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel tx:Spacing="8">
              <Border x:Name="InitiallyCollapsed" Visibility="Collapsed" />
              <Border x:Name="First" Margin="{DynamicResource FirstMargin}" />
              <Border x:Name="Collapsed" Visibility="Collapsed" Margin="{DynamicResource CollapsedMargin}" />
              <Border x:Name="Second" Margin="2" Tag="{tx:Bind Name}" />
              <Border x:Name="Third" />
            </StackPanel>
            """, declarations: TypedNamespace);
        fixture.AssertSuccess(1);
        var panel = ReadPanel(fixture);
        var children = panel.Elements().ToArray();
        Assert.Null(panel.Attribute(Tx + "Spacing"));
        Assert.Equal(new[] { "InitiallyCollapsed", "First", "Collapsed", "Second", "Third" },
            children.Select(child => (string?)child.Attribute(Xaml + "Name")));
        Assert.Equal(new[] { null, "{DynamicResource FirstMargin}", "{DynamicResource CollapsedMargin}", "2,10,2,2", "0,8,0,0" },
            children.Select(child => (string?)child.Attribute("Margin")));
        Assert.Contains("__WXSG_Binding_", (string?)children[3].Attribute("Tag"), StringComparison.Ordinal);
    }

    [Fact]
    public void Horizontal_spacing_handles_explicit_children_and_qualified_properties()
    {
        var fixture = NativeTestSchema.Prepare("""
            <p:StackPanel xmlns:p="http://schemas.microsoft.com/winfx/2006/xaml/presentation" tx:StackPanel.Spacing="2">
              <p:StackPanel.Orientation>Horizontal</p:StackPanel.Orientation>
              <p:StackPanel.Children>
                <p:TextBlock />
                <p:TextBlock Margin="1 3" />
                <p:TextBlock p:FrameworkElement.Margin="-2, 3, 4, 5" />
                <p:TextBlock xmlns="urn:other" />
              </p:StackPanel.Children>
            </p:StackPanel>
            """, declarations: TypedNamespace);
        fixture.AssertSuccess(0);
        var panel = ReadPanel(fixture);
        var children = panel.Element(Wpf + "StackPanel.Children")!.Elements().ToArray();
        Assert.Null(panel.Attribute(Tx + "StackPanel.Spacing"));
        Assert.Equal(4, children.Length);
        Assert.Null(children[0].Attribute("Margin"));
        Assert.Equal("3,3,1,3", (string?)children[1].Attribute("Margin"));
        Assert.Equal("0,3,4,5", (string?)children[2].Attribute(Wpf + "FrameworkElement.Margin"));
        Assert.Equal("2,0,0,0", (string?)children[3].Attribute("Margin"));
    }

    [Fact]
    public void Zero_spacing_preserves_dynamic_orientation_and_unmodified_margins()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel tx:Spacing="0" Orientation="{DynamicResource StackDirection}">
              <Border />
              <Border Margin="{DynamicResource ChildMargin}" />
            </StackPanel>
            """, declarations: TypedNamespace);
        fixture.AssertSuccess(0);
        var panel = ReadPanel(fixture);
        Assert.Null(panel.Attribute(Tx + "Spacing"));
        Assert.Equal("{DynamicResource StackDirection}", (string?)panel.Attribute("Orientation"));
        Assert.Equal(new[] { null, "{DynamicResource ChildMargin}" },
            panel.Elements().Select(child => (string?)child.Attribute("Margin")));
    }

    [Fact]
    public void Ignored_elements_and_explicitly_collapsed_property_elements_do_not_count()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel tx:Spacing="1in">
              <ignored:StackPanel tx:Spacing="bad" />
              <Border>
                <Border.Visibility>Collapsed</Border.Visibility>
              </Border>
              <Border />
              <Border Margin="1pt,0.5in,3px,0" />
            </StackPanel>
            """, declarations: TypedNamespace + """
             xmlns:ignored="urn:test:ignored" xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="ignored" mc:ProcessContent="ignored:Other"
            """);
        fixture.AssertSuccess(0);
        var children = ReadPanel(fixture).Elements(Wpf + "Border").ToArray();
        Assert.Null(children[0].Attribute("Margin"));
        Assert.Null(children[1].Attribute("Margin"));
        Assert.Equal(144, double.Parse(((string)children[2].Attribute("Margin")!).Split(',')[1],
            System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("ignored:Wrapper")]
    [InlineData("ignored:*")]
    public void Spacing_rejects_compatibility_wrappers_that_would_promote_children(string processContent)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel tx:Spacing="4">
              <ignored:Wrapper><Border /></ignored:Wrapper>
              <Border />
            </StackPanel>
            """, declarations: TypedNamespace + " xmlns:ignored='urn:test:ignored' " +
                "xmlns:mc='http://schemas.openxmlformats.org/markup-compatibility/2006' " +
                "mc:Ignorable='ignored' mc:ProcessContent='" + processContent + "'");
        var wrapper = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo)
            .Descendants(XName.Get("Wrapper", "urn:test:ignored")));
        AssertSpacingError(fixture, wrapper, "content promotion");
    }

    [Fact]
    public void Spacing_lowers_inside_classless_template_resources()
    {
        var fixture = NativeTestSchema.Prepare("<Border />");
        var dictionary = new XamlFileInput("SpacingResources.xaml", "SpacingResources.xaml", "Page", """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:tx="urn:typed-xaml">
              <DataTemplate x:Key="Spaced">
                <StackPanel tx:Spacing="4">
                  <TextBlock />
                  <TextBlock />
                </StackPanel>
              </DataTemplate>
            </ResourceDictionary>
            """);
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(dictionary, fixture.Compilation, fixture.Options,
            TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.Empty(result.GeneratedSource);
        var panel = Assert.Single(XDocument.Parse(result.PreparedXaml).Descendants(Wpf + "StackPanel"));
        Assert.Equal(new[] { null, "0,4,0,0" }, panel.Elements().Select(child => (string?)child.Attribute("Margin")));
    }

    [Theory]
    [InlineData("<Grid tx:Spacing='8' />", "Spacing", "stock WPF StackPanel")]
    [InlineData("<StackPanel tx:Spacing='NaN' />", "Spacing", "finite nonnegative")]
    [InlineData("<StackPanel tx:Spacing='-1' />", "Spacing", "finite nonnegative")]
    [InlineData("<StackPanel tx:Spacing='1e1000' />", "Spacing", "finite nonnegative")]
    [InlineData("<StackPanel tx:Spacing='6' tx:StackPanel.Spacing='8' />", "Spacing", "only once")]
    [InlineData("<StackPanel tx:Spacing='8' Orientation='{Binding Direction}' />", "Orientation", "literal Horizontal or Vertical")]
    [InlineData("<StackPanel tx:Spacing='8'><Border /><Border Margin='{Binding Offset}' /></StackPanel>", "Margin", "literal Margin")]
    [InlineData("<StackPanel tx:Spacing='8'><Border /><Border Margin='{tx:Bind Count}' /></StackPanel>", "Margin", "literal Margin")]
    [InlineData("<StackPanel tx:Spacing='8'><Border /><Border Margin='1,,2' /></StackPanel>", "Margin", "literal Margin")]
    [InlineData("<StackPanel tx:Spacing='8'><Border /><Border Margin='1,2,3' /></StackPanel>", "Margin", "literal Margin")]
    [InlineData("<StackPanel tx:Spacing='1e308'><Border /><Border Margin='1e308' /></StackPanel>", "Margin", "finite length")]
    public void Invalid_spacing_reports_the_authored_attribute(string body, string attributeName, string message)
    {
        var fixture = NativeTestSchema.Prepare(body, declarations: TypedNamespace);
        var source = XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo)
            .Descendants().Attributes().First(attribute => attribute.Name.LocalName == attributeName);
        AssertSpacingError(fixture, source, message);
    }

    [Fact]
    public void Margin_property_element_reports_the_element_instead_of_replacing_it()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel tx:Spacing="4">
              <Border />
              <Border><Border.Margin>2</Border.Margin></Border>
            </StackPanel>
            """, declarations: TypedNamespace);
        var element = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants(Wpf + "Border.Margin"));
        AssertSpacingError(fixture, element, "literal Margin");
    }

    [Fact]
    public void Inherited_local_and_xmlns_mapped_margin_assignments_are_adjusted_once()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel tx:Spacing="4" xmlns:ui="urn:spacing-test:controls">
              <Border />
              <local:LocalBorder LocalBorder.Margin="2" />
              <ui:MappedBorder ui:MappedBorder.Margin="1" />
            </StackPanel>
            """, declarations: TypedNamespace, extraSource: """
            [assembly: System.Windows.Markup.XmlnsDefinition("urn:spacing-test:controls", "SpacingTestControls")]
            namespace NativePrepareFixture
            {
                public class LocalBorder : System.Windows.Controls.Border { }
            }
            namespace SpacingTestControls
            {
                public class MappedBorder : System.Windows.Controls.Border { }
            }
            """);
        fixture.AssertSuccess(0);
        var children = ReadPanel(fixture).Elements().Skip(1).ToArray();
        Assert.Equal(2, children.Length);
        Assert.Equal("2,6,2,2", Assert.Single(children[0].Attributes().Where(attribute =>
            attribute.Name.LocalName.EndsWith("Margin", StringComparison.Ordinal))).Value);
        Assert.Equal("1,5,1,1", Assert.Single(children[1].Attributes().Where(attribute =>
            attribute.Name.LocalName.EndsWith("Margin", StringComparison.Ordinal))).Value);
    }

    [Fact]
    public void A_hidden_margin_member_does_not_capture_an_injected_layout_value()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel tx:Spacing="4">
              <Border />
              <local:CustomMarginBorder />
            </StackPanel>
            """, declarations: TypedNamespace, extraSource: """
            namespace NativePrepareFixture
            {
                public class CustomMarginBorder : System.Windows.Controls.Border
                {
                    public new string Margin { get; set; } = "";
                }
            }
            """);
        var element = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo)
            .Descendants(XName.Get("CustomMarginBorder", "clr-namespace:NativePrepareFixture")));
        AssertSpacingError(fixture, element, "stock FrameworkElement.Margin");
    }

    [Fact]
    public void Generated_margin_keeps_an_authored_neighbor_mapping()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel tx:Spacing="4">
              <Border />
              <Border Tag="authored-neighbor" />
            </StackPanel>
            """, declarations: TypedNamespace);
        fixture.AssertSuccess(0);
        var original = fixture.Input.Text;
        var prepared = fixture.Result.PreparedXaml;
        Assert.True(NativeXamlSourceMap.TryParse(fixture.Result.SourceMap, out var map));
        var authored = PositionOf(original, "authored-neighbor");
        var after = PositionOf(prepared, "authored-neighbor");
        Assert.True(map!.TryMap(original, prepared, after.Line, after.Column, out var line, out var column));
        Assert.Equal(authored, (line, column));
        var synthetic = PositionOf(prepared, "Margin=");
        Assert.False(map.TryMap(original, prepared, synthetic.Line, synthetic.Column, out _, out _));
    }

    private static XElement ReadPanel(NativeFixture fixture) =>
        Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "StackPanel"));

    private static void AssertSpacingError(NativeFixture fixture, XObject source, string message)
    {
        fixture.AssertFailure("TX0226");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        var line = (IXmlLineInfo)source;
        Assert.Equal((line.LineNumber, line.LinePosition), (diagnostic.Line, diagnostic.Column));
        Assert.Equal(fixture.Input.FilePath, diagnostic.FilePath);
        Assert.Contains(message, diagnostic.Message, StringComparison.Ordinal);
    }

    private static (int Line, int Column) PositionOf(string text, string token)
    {
        var index = text.IndexOf(token, StringComparison.Ordinal);
        Assert.True(index >= 0, "Missing token " + token);
        var point = SourceText.From(text).Lines.GetLinePosition(index);
        return (point.Line + 1, point.Character + 1);
    }
}
