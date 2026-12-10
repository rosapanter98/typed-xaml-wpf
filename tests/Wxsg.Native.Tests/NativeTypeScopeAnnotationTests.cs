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
    private const string Scope = "urn:typed-xaml:scope";
    private const string LegacyScope = "urn:wxsg:scope";

    [Theory]
    [InlineData(Scope)]
    [InlineData(LegacyScope)]
    public void SelectedViewUsesTheAliasAndRemovesItFromNativeInput(string scope)
    {
        var fixture = Prepare("""
            <StackPanel wxc:DataType="local:Model">
              <TextBlock Text="{wx:Bind Name}" />
              <TextBlock Text="{Binding Missing}" />
            </StackPanel>
            """, scope);
        fixture.AssertSuccess(1);
        Assert.DoesNotContain("wxc:DataType", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("__source.@Name", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var profile = WpfFrameworkProfile.Instance;
        var settings = profile.BuildParserSettings(fixture.Compilation, fixture.Options);
        var document = new SimpleXamlDocumentParser(settings.GlobalXmlnsPrefixes, settings.AllowImplicitDefaultXmlns,
            settings.ImplicitDefaultXmlns, profile.CreateNativeDocumentEnrichers()).Parse(fixture.Input).Document!;
        var diagnostic = Assert.Single(WpfSemanticBinder.ValidateNativeBindingPaths(
            document, fixture.Compilation, TestContext.Current.CancellationToken));
        Assert.Equal("TX0210", diagnostic.Id);
        Assert.Contains("Missing", diagnostic.Message, StringComparison.Ordinal);
        Assert.Null(fixture.ParseOriginal().RootObject.ChildObjects.Single().DataType);
    }

    [Fact]
    public void NestedAliasResolvesItsOwnLexicalNamespace()
    {
        var fixture = Prepare("""
            <StackPanel wxc:DataType="local:Model">
              <StackPanel xmlns:compiler="urn:typed-xaml:scope" xmlns:vm="clr-namespace:NativePrepareFixture"
                          DataContext="{Binding Child}" compiler:DataType="vm:ChildModel">
                <TextBlock Text="{wx:Bind Name}" />
              </StackPanel>
            </StackPanel>
            """);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.ChildModel", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void AttachedAnnotationScopesRootAndNestedElementsWithoutIgnorableNamespaces()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{tx:Bind Name}" />
              <Border xmlns:scope="urn:typed-xaml" xmlns:vm="clr-namespace:NativePrepareFixture"
                      DataContext="{Binding Child}" scope:Scope.DataType="vm:ChildModel" Tag="preserved">
                <TextBlock Text="{tx:Bind Name}" />
              </Border>
            </StackPanel>
            """, dataType: null, declarations: "xmlns:tx='urn:typed-xaml' tx:Scope.DataType='local:Model'");
        fixture.AssertSuccess(2);
        Assert.Contains("global::NativePrepareFixture.Model,", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("global::NativePrepareFixture.ChildModel,", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var attached = XName.Get("Scope.DataType", WpfXmlNamespaces.TypedXaml);
        Assert.Empty(XDocument.Parse(fixture.Result.PreparedXaml).Root!.DescendantsAndSelf().Attributes(attached));
        var tag = fixture.Input.Text.Split('\n').Single(line => line.Contains("Tag=", StringComparison.Ordinal));
        var preparedTag = fixture.Result.PreparedXaml.Split('\n').Single(line => line.Contains("Tag=", StringComparison.Ordinal));
        Assert.Equal(tag.IndexOf("Tag=", StringComparison.Ordinal), preparedTag.IndexOf("Tag=", StringComparison.Ordinal));
    }

    [Fact]
    public void DesignerPreviewOptInDoesNotEnterPreparedRuntimeMarkup()
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock Text='{wx:Bind Name}' />",
            declarations: "wx:Scope.PreviewBindings='True'");
        fixture.AssertSuccess(1);
        Assert.DoesNotContain("Scope.PreviewBindings", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("__source.@Name", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void AttachedAnnotationInAnotherNamespaceRemainsAuthoredMarkup()
    {
        var fixture = NativeTestSchema.Prepare("""
            <Border xmlns:tx="clr-namespace:NativePrepareFixture" tx:Scope.DataType="local:ChildModel">
              <TextBlock Text="{wx:Bind Count}" />
            </Border>
            """, dataType: null, declarations: "x:DataType='local:Model'");
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.Model,", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var attached = XName.Get("Scope.DataType", "clr-namespace:NativePrepareFixture");
        var border = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Root!.Elements());
        Assert.Equal("local:ChildModel", (string?)border.Attribute(attached));
    }

    [Fact]
    public void AttachedAnnotationReportsAnUnresolvableType()
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock Text='{wx:Bind Name}' />", dataType: null,
            declarations: "xmlns:tx='urn:typed-xaml' tx:Scope.DataType='local:MissingType'");
        fixture.AssertFailure("TX0200");
        Assert.Contains(fixture.Result.Diagnostics, item => item.Id == "TX0200" &&
            item.Message.Contains("local:MissingType", StringComparison.Ordinal));
    }

    [Fact]
    public void NamespaceNameMattersWhenThePrefixIsShadowed()
    {
        var fixture = Prepare("""
            <StackPanel xmlns:wxc="urn:another-scope" wxc:DataType="local:Model">
              <TextBlock Text="{wx:Bind Name}" />
            </StackPanel>
            """);
        fixture.AssertFailure("TX0215");
    }

    [Theory]
    [InlineData("""<StackPanel x:DataType="local:Model" wxc:DataType="local:Model" />""", "once", "wxc:DataType")]
    [InlineData("""<StackPanel xmlns:legacy="urn:wxsg:scope" wxc:DataType="local:Model" legacy:DataType="local:Model" />""", "once", "legacy:DataType")]
    [InlineData("""<StackPanel xmlns:legacy="urn:wxsg:scope" legacy:DataType="local:Model" wxc:DataType="local:Model" />""", "once", "wxc:DataType")]
    [InlineData("""<Border><Border.Child wxc:DataType="local:Model"><TextBlock /></Border.Child></Border>""", "object element", "wxc:DataType")]
    [InlineData("""<StackPanel x:DataType="local:Model" wx:Scope.DataType="local:Model" />""", "once", "wx:Scope.DataType")]
    [InlineData("""<StackPanel wxc:DataType="local:Model" wx:Scope.DataType="local:Model" />""", "once", "wx:Scope.DataType")]
    [InlineData("""<StackPanel wx:Scope.DataType="local:Model" wxc:DataType="local:Model" />""", "once", "wxc:DataType")]
    [InlineData("""<Border><Border.Child wx:Scope.DataType="local:Model"><TextBlock /></Border.Child></Border>""", "object element", "wx:Scope.DataType")]
    public void MisplacedOrDuplicateAnnotationReportsItsAuthoredAttribute(string body, string reason, string attribute)
    {
        var fixture = Prepare(body);
        fixture.AssertFailure("TX0218");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(item => item.Id == "TX0218"));
        var line = fixture.Input.Text.Split('\n')[diagnostic.Line - 1];
        Assert.Equal(line.IndexOf(attribute, StringComparison.Ordinal) + 1, diagnostic.Column);
        Assert.Contains(reason, diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Scope, "DataType")]
    [InlineData(LegacyScope, "DataType")]
    [InlineData(WpfXmlNamespaces.TypedXaml, "Scope.DataType")]
    public void ClasslessTemplateUsesAliasWithoutChangingItsWpfTypeKey(string scope, string localName)
    {
        var fixture = Prepare("<TextBlock />");
        var source = $$"""
            <ResourceDictionary xmlns="{{NativeTestSchema.Presentation}}" xmlns:x="{{NativeTestSchema.Xaml}}"
                                xmlns:local="clr-namespace:NativePrepareFixture" xmlns:wx="urn:typed-xaml"
                                xmlns:wxc="{{scope}}" xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="wxc d">
              <DataTemplate DataType="{x:Type local:ChildModel}" wxc:{{localName}}="local:Model">
                <StackPanel>
                  <TextBlock Text="{wx:Bind Count}" />
                  <d:TextBlock wxc:{{localName}}="local:MissingDesignOnly" />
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
        Assert.Equal("{x:Type local:ChildModel}", (string?)template.Attribute("DataType"));
        Assert.Empty(template.DescendantsAndSelf().Attributes(XName.Get(localName, scope)));
    }

    private static NativeFixture Prepare(string body, string scope = Scope)
        => NativeTestSchema.Prepare(body, dataType: null,
            declarations: "xmlns:wxc=\"" + scope + "\" " +
                "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" mc:Ignorable=\"wxc\"");
}
