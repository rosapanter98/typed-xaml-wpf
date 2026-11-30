using System;
using System.Linq;
using System.Xml.Linq;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Native;
using XamlToCSharpGenerator.Core.Parsing;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeTypeScopeAnnotationTests
{
    private const string Scope = "urn:wxsg:scope";
    private const string Declarations = "xmlns:wxc=\"" + Scope + "\" " +
        "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" mc:Ignorable=\"wxc\"";

    [Fact]
    public void SelectedViewUsesTheAliasAndRemovesItFromNativeInput()
    {
        var fixture = Prepare("""
            <StackPanel wxc:DataType="local:Model">
              <TextBlock Text="{wx:Bind Name}" />
              <TextBlock Text="{Binding Missing}" />
            </StackPanel>
            """);
        fixture.AssertSuccess(1);
        Assert.DoesNotContain("wxc:DataType", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("__source.@Name", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var profile = WpfFrameworkProfile.Instance;
        var settings = profile.BuildParserSettings(fixture.Compilation, fixture.Options);
        var document = new SimpleXamlDocumentParser(settings.GlobalXmlnsPrefixes, settings.AllowImplicitDefaultXmlns,
            settings.ImplicitDefaultXmlns, profile.CreateNativeDocumentEnrichers()).Parse(fixture.Input).Document!;
        var diagnostic = Assert.Single(WpfSemanticBinder.ValidateNativeBindingPaths(
            document, fixture.Compilation, TestContext.Current.CancellationToken));
        Assert.Equal("WXSG0210", diagnostic.Id);
        Assert.Contains("Missing", diagnostic.Message, StringComparison.Ordinal);
        Assert.Null(fixture.ParseOriginal().RootObject.ChildObjects.Single().DataType);
    }

    [Fact]
    public void NestedAliasResolvesItsOwnLexicalNamespace()
    {
        var fixture = Prepare("""
            <StackPanel wxc:DataType="local:Model">
              <StackPanel xmlns:compiler="urn:wxsg:scope" xmlns:vm="clr-namespace:NativePrepareFixture"
                          DataContext="{Binding Child}" compiler:DataType="vm:ChildModel">
                <TextBlock Text="{wx:Bind Name}" />
              </StackPanel>
            </StackPanel>
            """);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.ChildModel", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void NamespaceNameMattersWhenThePrefixIsShadowed()
    {
        var fixture = Prepare("""
            <StackPanel xmlns:wxc="urn:another-scope" wxc:DataType="local:Model">
              <TextBlock Text="{wx:Bind Name}" />
            </StackPanel>
            """);
        fixture.AssertFailure("WXSG0215");
    }

    [Theory]
    [InlineData("<StackPanel x:DataType=\"local:Model\" wxc:DataType=\"local:Model\" />", "once")]
    [InlineData("<Border><Border.Child wxc:DataType=\"local:Model\"><TextBlock /></Border.Child></Border>", "object element")]
    public void MisplacedOrDuplicateAnnotationReportsItsAuthoredAttribute(string body, string reason)
    {
        var fixture = Prepare(body);
        fixture.AssertFailure("WXSG0218");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(item => item.Id == "WXSG0218"));
        var line = fixture.Input.Text.Split('\n')[diagnostic.Line - 1];
        Assert.Equal(line.IndexOf("wxc:DataType", StringComparison.Ordinal) + 1, diagnostic.Column);
        Assert.Contains(reason, diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ClasslessTemplateUsesAliasWithoutChangingItsWpfTypeKey()
    {
        var fixture = Prepare("<TextBlock />");
        var source = $$"""
            <ResourceDictionary xmlns="{{NativeTestSchema.Presentation}}" xmlns:x="{{NativeTestSchema.Xaml}}"
                                xmlns:local="clr-namespace:NativePrepareFixture" xmlns:wx="urn:wxsg"
                                xmlns:wxc="{{Scope}}" xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="wxc d">
              <DataTemplate DataType="{x:Type local:Model}" wxc:DataType="local:Model">
                <StackPanel>
                  <TextBlock Text="{wx:Bind Name}" />
                  <d:TextBlock wxc:DataType="local:MissingDesignOnly" />
                </StackPanel>
              </DataTemplate>
            </ResourceDictionary>
            """;
        const string path = "Resources/TypeScope.xaml";
        var input = new XamlFileInput(path, path, "Page", source);
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(
            input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
        new NativeFixture(fixture.Compilation, input, fixture.Options, result).AssertSuccess(1);
        var template = Assert.Single(XDocument.Parse(result.PreparedXaml).Root!.Elements());
        Assert.Equal("{x:Type local:Model}", (string?)template.Attribute("DataType"));
        Assert.Empty(template.DescendantsAndSelf().Attributes(XName.Get("DataType", Scope)));
    }

    private static NativeFixture Prepare(string body)
        => NativeTestSchema.Prepare(body, dataType: null, declarations: Declarations);
}
