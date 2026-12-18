using System;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeMatchTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;
    private static readonly XNamespace TypedXaml = "urn:typed-xaml";

    [Fact]
    public void Lowers_to_stock_ContentTemplate_triggers_in_first_match_order()
    {
        var fixture = NativeTestSchema.Prepare("""
            <UserControl.Resources>
              <DataTemplate x:Key="Loading"><TextBlock Text="Loading" /></DataTemplate>
              <DataTemplate x:Key="Ready"><TextBlock Text="Ready" /></DataTemplate>
            </UserControl.Resources>
            <ContentControl>
              <wx:Match.Cases>
                <wx:Case When="Flag" Template="{wx:Resource Loading}" />
                <wx:Case When="{= Count > 0}">
                  <DataTemplate><TextBlock Text="Has items" /></DataTemplate>
                </wx:Case>
                <wx:Default Template="{wx:Resource Ready}" />
              </wx:Match.Cases>
            </ContentControl>
            """);
        fixture.AssertSuccess(2);

        var host = ReadHost(fixture);
        var style = ReadStyle(host);
        var fallback = ReadTemplateSetter(style);
        Assert.Equal("{StaticResource ResourceKey=Ready}", (string?)fallback.Attribute("Value"));
        var triggers = Assert.Single(style.Elements(Wpf + "Style.Triggers")).Elements().ToArray();
        Assert.All(triggers, trigger =>
        {
            Assert.Equal(Wpf + "DataTrigger", trigger.Name);
            Assert.Equal("True", (string?)trigger.Attribute("Value"));
            Assert.False(string.IsNullOrWhiteSpace((string?)trigger.Attribute("Binding")));
        });
        Assert.Collection(triggers, later =>
        {
            var text = Assert.Single(ReadTemplateSetter(later).Descendants(Wpf + "TextBlock"));
            Assert.Equal("Has items", (string?)text.Attribute("Text"));
        }, earlier =>
        {
            Assert.Equal("{StaticResource ResourceKey=Loading}", (string?)ReadTemplateSetter(earlier).Attribute("Value"));
        });
        Assert.Contains("__context.@Flag", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__context.@Count", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Classless_DataTemplate_host_uses_its_typed_item_and_an_empty_fallback()
    {
        var schema = NativeTestSchema.Prepare("<Border />", dataType: null);
        var input = schema.Input with
        {
            Text = """
                <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                    xmlns:local="clr-namespace:NativePrepareFixture"
                                    xmlns:wx="urn:typed-xaml">
                  <DataTemplate x:Key="Item" wx:Scope.DataType="local:Model">
                    <ContentControl>
                      <wx:Match.Cases>
                        <wx:Case When="Flag">
                          <DataTemplate wx:Scope.DataType="local:Model">
                            <TextBlock Text="{wx:Bind Name}" />
                          </DataTemplate>
                        </wx:Case>
                      </wx:Match.Cases>
                    </ContentControl>
                  </DataTemplate>
                </ResourceDictionary>
                """
        };
        var compiler = new WpfNativeBindingCompiler();
        var result = compiler.PrepareResourceDictionary(input, schema.Compilation, schema.Options,
            TestContext.Current.CancellationToken);
        var fixture = schema with { Input = input, Result = result };
        fixture.AssertSuccess(2);

        var style = ReadStyle(ReadHost(fixture));
        var fallback = Assert.Single(ReadTemplateSetter(style).Descendants(Wpf + "DataTemplate"));
        var placeholder = Assert.Single(fallback.Elements());
        Assert.Equal(Wpf + "Grid", placeholder.Name);
        Assert.Empty(placeholder.Elements());
        var trigger = Assert.Single(style.Descendants(Wpf + "DataTrigger"));
        var text = Assert.Single(ReadTemplateSetter(trigger).Descendants(Wpf + "TextBlock"));
        Assert.NotNull(text.Attribute("Text"));
        Assert.Contains("__context.@Flag", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__source.@Name", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Count")]
    [InlineData("MissingFlag")]
    public void Reports_invalid_Boolean_conditions_at_When(string condition)
    {
        var fixture = NativeTestSchema.Prepare(MatchHost(
            $$"""<wx:Case When="{{condition}}"><DataTemplate><Border /></DataTemplate></wx:Case>"""));

        fixture.AssertFailure("TX0201");
        AssertAuthoredDiagnostic(fixture, "TX0201", "When", condition, error: true);
    }

    [Theory]
    [InlineData("Accent", "TX0227", true)]
    [InlineData("NullTemplate", "TX0227", true)]
    [InlineData("MissingTemplate", "TX0228", false)]
    public void Checks_Template_resources_at_the_authored_attribute(string key, string diagnosticId, bool error)
    {
        var value = "{wx:Resource " + key + "}";
        var fixture = NativeTestSchema.Prepare("""
            <UserControl.Resources>
              <SolidColorBrush x:Key="Accent" Color="Blue" />
              <x:Null x:Key="NullTemplate" />
            </UserControl.Resources>
            """ + "\n" + MatchHost($$"""<wx:Case When="Flag" Template="{{value}}" />"""));

        if (error)
            fixture.AssertFailure(diagnosticId);
        else
            fixture.AssertSuccess(1);
        AssertAuthoredDiagnostic(fixture, diagnosticId, "Template", value, error);
        Assert.Contains(fixture.Result.Diagnostics, diagnostic =>
            diagnostic.Id == diagnosticId && diagnostic.Message.Contains(key, StringComparison.Ordinal));
    }

    [Fact]
    public void Rejects_a_template_lookup_that_bypasses_the_typed_catalog()
    {
        var fixture = NativeTestSchema.Prepare(MatchHost("""<wx:Case When="Flag" Template="{StaticResource Loading}" />"""));

        fixture.AssertFailure("TX0218");
    }

    [Theory]
    [InlineData("Content=\"manual\"")]
    [InlineData("Style=\"{x:Null}\"")]
    [InlineData("Template=\"{x:Null}\"")]
    [InlineData("ContentTemplate=\"{x:Null}\"")]
    [InlineData("ContentTemplateSelector=\"{x:Null}\"")]
    [InlineData("wx:ContentControl.Load=\"{wx:Bind Flag}\"")]
    public void Rejects_an_authored_value_for_a_property_owned_by_Match(string attribute)
    {
        var fixture = NativeTestSchema.Prepare(MatchHost(
            """<wx:Case When="Flag"><DataTemplate><Border /></DataTemplate></wx:Case>""", attribute));

        fixture.AssertFailure("TX0218");
    }

    [Fact]
    public void Rejects_multiple_defaults()
    {
        var fixture = NativeTestSchema.Prepare(MatchHost("""
            <wx:Case When="Flag"><DataTemplate><Border /></DataTemplate></wx:Case>
            <wx:Default><DataTemplate><Border /></DataTemplate></wx:Default>
            <wx:Default><DataTemplate><TextBlock /></DataTemplate></wx:Default>
            """));

        fixture.AssertFailure("TX0218");
    }

    private static string MatchHost(string branches, string attributes = "") => $$"""
        <ContentControl{{(attributes.Length == 0 ? "" : " " + attributes)}}>
          <wx:Match.Cases>
            {{branches}}
          </wx:Match.Cases>
        </ContentControl>
        """;

    private static XElement ReadHost(NativeFixture fixture)
    {
        var document = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.DoesNotContain(document.Descendants(), element => element.Name.Namespace == TypedXaml);
        var host = Assert.Single(document.Descendants(Wpf + "ContentControl"));
        Assert.Equal("{Binding}", (string?)host.Attribute("Content"));
        return host;
    }

    private static XElement ReadStyle(XElement host) =>
        Assert.Single(Assert.Single(host.Elements(Wpf + "ContentControl.Style")).Elements(Wpf + "Style"));

    private static XElement ReadTemplateSetter(XElement owner) =>
        Assert.Single(owner.Elements(Wpf + "Setter").Concat(owner.Elements(Wpf + "Style.Setters").Elements(Wpf + "Setter")),
            setter => (string?)setter.Attribute("Property") == "ContentTemplate");

    private static void AssertAuthoredDiagnostic(NativeFixture fixture, string diagnosticId, string attributeName,
        string value, bool error)
    {
        var authored = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants()
            .Attributes(attributeName), attribute => attribute.Value == value);
        var location = (IXmlLineInfo)authored;
        Assert.Contains(fixture.Result.Diagnostics, diagnostic =>
            diagnostic.Id == diagnosticId && diagnostic.IsError == error && diagnostic.FilePath == fixture.Input.FilePath &&
            diagnostic.Line == location.LineNumber && diagnostic.Column == location.LinePosition);
    }
}
