using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using XamlToCSharpGenerator.Core.Models;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeCompilerMarkerSyntaxTests
{
    private const string Bind = "{wx:Bind Name}";

    [Fact]
    public void Direct_column_attribute_remains_a_supported_compiler_binding()
    {
        var fixture = Prepare(Column(" Binding=\"" + Bind + "\""));
        Observe("direct-attribute", fixture);
        fixture.AssertSuccess(1);
    }

    [Fact]
    public void Column_property_element_brace_text_is_preserved_as_text_not_reclassified_as_markup()
    {
        var fixture = Prepare(Column(content: "<DataGridTextColumn.Binding>" + Bind + "</DataGridTextColumn.Binding>"));
        Observe("column-property-text", fixture);
        fixture.AssertSuccess(0);
        Assert.Equal(Bind, Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants()
            .Where(node => node.Name.LocalName == "DataGridTextColumn.Binding")).Value);
    }

    [Theory]
    [InlineData("Bind", "Path=\"Name\"")]
    [InlineData("Expression", "Code=\"Name\"")]
    [InlineData("Visible", "Code=\"Flag\"")]
    [InlineData("Not", "Code=\"Flag\"")]
    public void Reserved_compiler_object_elements_cannot_silently_survive_native_preparation(string name, string arguments)
    {
        var fixture = Prepare(Column(content: "<DataGridTextColumn.Binding><wx:" + name + " " + arguments + " /></DataGridTextColumn.Binding>"));
        Observe("object-" + name, fixture);
        AssertOwnedRejection(fixture);
        if (name == "Bind")
        {
            var alias = NativeTestSchema.Prepare("<DataGrid wx:RowType=\"local:ChildModel\"><DataGrid.Columns>"
                + Column(content: "<DataGridTextColumn.Binding><marker:Bind Path=\"Name\" /></DataGridTextColumn.Binding>")
                + "</DataGrid.Columns></DataGrid>", dataType: "local:ParentModel", declarations: "xmlns:marker=\"urn:typed-xaml\"");
            Observe("object-alias-Bind", alias);
            AssertOwnedRejection(alias);

            var ignored = NativeTestSchema.Prepare("<Grid><d:DesignThing><wx:Bind Path=\"Name\" /></d:DesignThing><TextBlock Text=\"native\" /></Grid>",
                declarations: "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" xmlns:d=\"http://schemas.microsoft.com/expression/blend/2008\" mc:Ignorable=\"d\"");
            Observe("ignored-unmodeled-object", ignored);
            ignored.AssertSuccess(0);
            var parsedGrid = Assert.Single(ignored.ParseOriginal().RootObject.ChildObjects);
            Assert.Equal("TextBlock", Assert.Single(parsedGrid.ChildObjects).XmlTypeName);
        }
    }

    [Fact]
    public void A_reserved_object_nested_in_an_ordinary_binding_source_is_still_owned()
    {
        var fixture = Prepare(Column(content: "<DataGridTextColumn.Binding><Binding><Binding.Source><wx:Bind Path=\"Name\" /></Binding.Source></Binding></DataGridTextColumn.Binding>"));
        Observe("nested-object-source", fixture);
        AssertOwnedRejection(fixture);
    }

    [Fact]
    public void A_real_nested_attribute_marker_keeps_its_existing_owning_diagnostic()
    {
        var fixture = Prepare(Column(content: "<DataGridTextColumn.Binding><Binding Source=\"" + Bind + "\" /></DataGridTextColumn.Binding>"));
        Observe("nested-attribute-source", fixture);
        fixture.AssertFailure("TX0215");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        var attribute = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants().Attributes("Source"));
        AssertLocation(fixture, error, (IXmlLineInfo)attribute);
    }

    [Fact]
    public void Scalar_brace_text_string_objects_poco_text_and_escaped_attributes_remain_literal()
    {
        var cases = new[]
        {
            ("text-property-literal", "<TextBlock><TextBlock.Text>" + Bind + "</TextBlock.Text></TextBlock>", "TextBlock.Text"),
            ("string-object-literal", "<Border><Border.Tag><x:String>" + Bind + "</x:String></Border.Tag></Border>", "String"),
            ("poco-property-literal", "<Border><Border.Tag><local:LiteralPayload><local:LiteralPayload.Text>" + Bind + "</local:LiteralPayload.Text></local:LiteralPayload></Border.Tag></Border>", "LiteralPayload.Text"),
            ("escaped-attribute-literal", "<TextBlock Text=\"{}" + Bind + "\" />", "")
        };
        foreach (var (name, body, localName) in cases)
        {
            var fixture = NativeTestSchema.Prepare(body, extraSource: "namespace NativePrepareFixture { public class LiteralPayload { public string? Text { get; set; } } }");
            Observe(name, fixture);
            fixture.AssertSuccess(0);
            var prepared = XDocument.Parse(fixture.Result.PreparedXaml);
            if (localName.Length == 0) Assert.Equal("{}" + Bind, (string?)Assert.Single(prepared.Descendants().Attributes("Text")));
            else Assert.Equal(Bind, Assert.Single(prepared.Descendants().Where(node => node.Name.LocalName == localName)).Value);
        }
        var foreign = NativeTestSchema.Prepare("<Border><Border.Tag><wx:Bind xmlns:wx=\"clr-namespace:NativePrepareFixture.Foreign\" Path=\"Name\" /></Border.Tag></Border>",
            extraSource: "namespace NativePrepareFixture.Foreign { public class Bind { public string? Path { get; set; } } }");
        Observe("foreign-rebound-object", foreign);
        foreign.AssertSuccess(0);
        var foreignObject = Assert.Single(XDocument.Parse(foreign.Result.PreparedXaml).Descendants().Where(node => node.Name.LocalName == "Bind"));
        Assert.Contains("NativePrepareFixture.Foreign", foreignObject.Name.NamespaceName, StringComparison.Ordinal);
        Assert.Equal("Name", (string?)foreignObject.Attribute("Path"));
    }

    [Fact]
    public void Quoted_and_escaped_nested_binding_options_are_literal_values()
    {
        foreach (var (name, value) in new[]
        {
            ("quoted-option-literal", "{Binding Name, FallbackValue='" + Bind + "'}"),
            ("escaped-option-literal", "{Binding Name, FallbackValue={}" + Bind + "}")
        })
        {
            var fixture = NativeTestSchema.Prepare("<TextBlock Text=\"" + value + "\" />");
            Observe(name, fixture);
            fixture.AssertSuccess(0);
            Assert.Equal(value, (string?)Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants().Attributes("Text")));
        }
    }

    [Fact]
    public void Tolerated_empty_separators_still_compile_to_the_same_typed_binding()
    {
        var fixture = Prepare(Column(" Binding=\"{wx:Bind Name,,}\""));
        Observe("tolerated-empty-separators", fixture);
        fixture.AssertSuccess(1);
        Assert.DoesNotContain("{wx:Bind Name,,}", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        var canonical = Prepare(Column(" Binding=\"" + Bind + "\""));
        canonical.AssertSuccess(1);
        Assert.Equal(canonical.Result.GeneratedSource, fixture.Result.GeneratedSource);
    }

    private static string Column(string attributes = "", string content = "")
        => "<DataGridTextColumn" + attributes + ">" + content + "</DataGridTextColumn>";

    private static NativeFixture Prepare(string column)
        => NativeTestSchema.Prepare("<DataGrid wx:RowType=\"local:ChildModel\"><DataGrid.Columns>" + column
            + "</DataGrid.Columns></DataGrid>", dataType: "local:ParentModel");

    private static void AssertOwnedRejection(NativeFixture fixture)
    {
        Assert.False(fixture.Result.Success, "Reserved compiler object syntax must not reach native BAML unchanged.");
        Assert.Empty(fixture.Result.PreparedXaml);
        Assert.Empty(fixture.Result.GeneratedSource);
        var node = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants()
            .Where(element => element.Name.NamespaceName == "urn:typed-xaml"));
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Equal(node.Name.LocalName == "Bind" ? "TX0215" : "TX0201", error.Id);
        AssertLocation(fixture, error, (IXmlLineInfo)node);
    }

    private static void AssertLocation(NativeFixture fixture, DiagnosticInfo error, IXmlLineInfo location)
    { Assert.Equal(fixture.Input.FilePath, error.FilePath); Assert.Equal(location.LineNumber, error.Line); Assert.Equal(location.LinePosition, error.Column); }

    // Optional characterization output is task-owned; normal unit runs perform no file writes.
    private static void Observe(string name, NativeFixture fixture)
    {
        var output = Environment.GetEnvironmentVariable("WXSG_MARKER_SYNTAX_OUTPUT");
        if (string.IsNullOrEmpty(output)) return;
        if (!Path.GetFullPath(output).StartsWith(@"E:\TestSpace\wxsg\native-marker-syntax-20261118\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Characterization output must stay in the assigned E task.");
        Directory.CreateDirectory(output);
        var nodes = new List<object>();
        Walk(fixture.ParseOriginal().RootObject, "Root", null);
        var xml = XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo);
        var raw = xml.Descendants().Select(element => new
        {
            Kind = element.Name.LocalName.Contains('.') ? "PropertyElement" : "ObjectElement", QName = element.Name.ToString(),
            Line = ((IXmlLineInfo)element).LineNumber, Column = ((IXmlLineInfo)element).LinePosition,
            Attributes = element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration).Select(attribute => new
            { QName = attribute.Name.ToString(), attribute.Value, Line = ((IXmlLineInfo)attribute).LineNumber, Column = ((IXmlLineInfo)attribute).LinePosition }).ToArray()
        }).ToArray();
        File.WriteAllText(Path.Combine(output, name + ".json"), JsonSerializer.Serialize(new
        { Name = name, fixture.Input.Text, fixture.Result.Success, fixture.Result.BindingCount, fixture.Result.Diagnostics, fixture.Result.PreparedXaml, GeneratedSourceLength = fixture.Result.GeneratedSource.Length, ParsedNodes = nodes, RawXmlDescriptors = raw }, new JsonSerializerOptions { WriteIndented = true }));

        void Walk(XamlObjectNode node, string role, string? owner)
        {
            nodes.Add(new { Kind = "XamlObjectNode", Role = role, Owner = owner, node.XmlNamespace, node.XmlTypeName, node.Line, node.Column,
                node.TextContent, node.RawTextContent, Attributes = node.PropertyAssignments });
            foreach (var child in node.ChildObjects) Walk(child, "ChildObject", node.XmlTypeName);
            foreach (var child in node.ConstructorArguments) Walk(child, "ConstructorArgument", node.XmlTypeName);
            foreach (var property in node.PropertyElements)
            {
                nodes.Add(new { Kind = "XamlPropertyElement", Role = "PropertyValue", Owner = node.XmlTypeName, property.PropertyName,
                    property.XmlNamespace, property.Line, property.Column, property.TextContent, property.RawTextContent, Attributes = property.Attributes });
                foreach (var child in property.ObjectValues) Walk(child, "PropertyElementObject", node.XmlTypeName + "." + property.PropertyName);
            }
        }
    }
}
