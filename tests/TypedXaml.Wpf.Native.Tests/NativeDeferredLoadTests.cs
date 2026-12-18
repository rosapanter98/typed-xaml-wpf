using System;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeDeferredLoadTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;
    private static readonly XNamespace TypedXaml = "urn:typed-xaml";
    private static readonly XNamespace Xaml = NativeTestSchema.Xaml;
    private const string Template = """
        <ContentControl.Template>
          <ControlTemplate TargetType="ContentControl">
            <Border>
              <TextBlock x:Name="DeferredDetails" Text="Details" />
            </Border>
          </ControlTemplate>
        </ContentControl.Template>
        """;

    [Theory]
    [InlineData("ContentControl.Load", "Flag", "")]
    [InlineData("Load", "Path=Flag", "wx:Scope.DefaultBindMode='OneTime'")]
    public void Uses_stock_WPF_to_defer_the_inline_template(string directive, string path, string viewOptions)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <ContentControl wx:{{directive}}="{wx:Bind {{path}}}">
              {{Template}}
            </ContentControl>
            """, declarations: viewOptions);
        fixture.AssertSuccess(1);

        var host = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "ContentControl"));
        Assert.Null(host.Attribute(TypedXaml + directive));
        Assert.Null(host.Attribute("Template"));
        Assert.Null(host.Element(Wpf + "ContentControl.Template"));
        Assert.Null(host.Attribute("Visibility"));
        var style = Assert.Single(host.Elements(Wpf + "ContentControl.Style")).Element(Wpf + "Style");
        Assert.NotNull(style);
        var defaults = style.Elements(Wpf + "Setter").Concat(style.Elements(Wpf + "Style.Setters").Elements(Wpf + "Setter"));
        var unloadedTemplate = Assert.Single(defaults, setter => (string?)setter.Attribute("Property") == "Template");
        Assert.Single(unloadedTemplate.Descendants(Xaml + "Null"));
        Assert.Contains(defaults, setter =>
            (string?)setter.Attribute("Property") == "Visibility" && (string?)setter.Attribute("Value") == "Collapsed");

        var trigger = Assert.Single(style.Descendants(Wpf + "DataTrigger"));
        Assert.Equal("True", (string?)trigger.Attribute("Value"));
        Assert.False(string.IsNullOrWhiteSpace((string?)trigger.Attribute("Binding")));
        var template = Assert.Single(style.Descendants(Wpf + "ControlTemplate"));
        var loadedTemplate = Assert.Single(trigger.Descendants(Wpf + "Setter"), setter =>
            (string?)setter.Attribute("Property") == "Template");
        Assert.Same(template, Assert.Single(loadedTemplate.Descendants(Wpf + "ControlTemplate")));
        Assert.Equal("DeferredDetails", (string?)Assert.Single(template.Descendants(Wpf + "TextBlock")).Attribute(Xaml + "Name"));
        Assert.Contains(trigger.Descendants(Wpf + "Setter"), setter =>
            (string?)setter.Attribute("Property") == "Visibility" && (string?)setter.Attribute("Value") == "Visible");
        Assert.Contains("BindingMode.OneWay", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__source.@Flag", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Content=\"value\"")]
    [InlineData("Style=\"{x:Null}\"")]
    [InlineData("Visibility=\"Visible\"")]
    public void Rejects_properties_that_would_compete_with_deferred_loading(string attribute)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <ContentControl wx:ContentControl.Load="{wx:Bind Flag}" {{attribute}}>
              {{Template}}
            </ContentControl>
            """);

        AssertLoadFailure(fixture);
    }

    [Fact]
    public void Renamed_prefix_keeps_the_long_form_and_rejects_property_elements()
    {
        const string alias = "xmlns:defer=\"urn:typed-xaml\"";
        NativeTestSchema.Prepare($$"""
            <ContentControl defer:ContentControl.Load="{defer:Bind Flag}">
              {{Template}}
            </ContentControl>
            """, declarations: alias).AssertSuccess(1);

        var invalid = NativeTestSchema.Prepare("""
            <ContentControl>
              <defer:ContentControl.Load>True</defer:ContentControl.Load>
            </ContentControl>
            """, declarations: alias);
        invalid.AssertFailure("TX0218");
        Assert.Contains(invalid.Result.Diagnostics, d => d.Line == 3 && d.Message.Contains("as an attribute"));
    }

    [Fact]
    public void Requires_a_Boolean_guard()
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <ContentControl wx:ContentControl.Load="{wx:Bind Count}">
              {{Template}}
            </ContentControl>
            """);

        AssertLoadFailure(fixture);
    }

    [Fact]
    public void Requires_an_inline_template()
    {
        var fixture = NativeTestSchema.Prepare("""
            <ContentControl wx:ContentControl.Load="{wx:Bind Flag}" Template="{DynamicResource DetailsTemplate}" />
            """);

        AssertLoadFailure(fixture);
    }

    [Fact]
    public void Requires_the_stock_ContentControl_host()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Button wx:ContentControl.Load="{wx:Bind Flag}">
              <Button.Template>
                <ControlTemplate TargetType="Button"><TextBlock Text="Details" /></ControlTemplate>
              </Button.Template>
            </Button>
            """);

        AssertLoadFailure(fixture);
    }

    private static void AssertLoadFailure(NativeFixture fixture)
    {
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0218" && diagnostic.IsError &&
            diagnostic.FilePath == NativeTestSchema.FilePath && diagnostic.Line == 2);
    }
}
