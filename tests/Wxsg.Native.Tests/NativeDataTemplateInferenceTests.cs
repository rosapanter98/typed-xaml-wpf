using System;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeDataTemplateInferenceTests
{
    private static readonly XNamespace Wpf = NativeTestSchema.Presentation;
    private static readonly XNamespace Xaml = NativeTestSchema.Xaml;

    private const string TemplateItemsSource = """
        namespace NativePrepareFixture
        {
            public sealed class TemplateItems : Model
            {
                public ParentModel[] Rows { get; } = System.Array.Empty<ParentModel>();
            }
        }
        """;

    [Fact]
    public void Inline_template_infers_the_authored_type_and_preserves_the_Wpf_attribute()
    {
        var fixture = PrepareInline("""
            <DataTemplate DataType="{x:Type local:ParentModel}">
              <TextBlock Text="{wx:Bind ParentOnly}" />
            </DataTemplate>
            """);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.ParentModel", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Equal("{x:Type local:ParentModel}", (string?)ReadTemplate(fixture).Attribute("DataType"));
        Assert.Null(ReadTemplate(fixture).Attribute(Xaml + "DataType"));
    }

    [Fact]
    public void Explicit_annotation_controls_binding_and_preserves_the_Wpf_selection_key()
    {
        var fixture = PrepareInline("""
            <DataTemplate x:DataType="local:ParentModel" DataType="{x:Type local:Model}">
              <TextBlock Text="{wx:Bind ParentOnly}" />
            </DataTemplate>
            """);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.ParentModel", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Equal("{x:Type local:Model}", (string?)ReadTemplate(fixture).Attribute("DataType"));
        Assert.Null(ReadTemplate(fixture).Attribute(Xaml + "DataType"));
    }

    [Theory]
    [InlineData("", "TX0215")]
    [InlineData("local:NoSuchType", "TX0200")]
    public void Empty_or_unresolved_explicit_annotation_does_not_fall_back(string annotation, string diagnostic)
    {
        var fixture = PrepareInline($$"""
            <DataTemplate x:DataType="{{annotation}}" DataType="{x:Type local:ParentModel}">
              <TextBlock Text="{wx:Bind ParentOnly}" />
            </DataTemplate>
            """);
        fixture.AssertFailure(diagnostic);
    }

    [Theory]
    [InlineData("http://schemas.microsoft.com/winfx/2006/xaml", "Type")]
    [InlineData("http://schemas.microsoft.com/winfx/2006/xaml", "TypeExtension")]
    [InlineData("clr-namespace:System.Windows.Markup;assembly=System.Xaml", "Type")]
    [InlineData("clr-namespace:System.Windows.Markup;assembly=System.Xaml", "TypeExtension")]
    public void Classless_template_infers_a_scoped_type_alias_and_retains_its_implicit_key(string xmlNamespace, string extension)
    {
        var dataType = "{language:" + extension + " TypeName=vm:ParentModel}";
        var fixture = PrepareDictionary($$"""
            <DataTemplate xmlns:language="{{xmlNamespace}}"
                          xmlns:vm="clr-namespace:NativePrepareFixture"
                          DataType="{{dataType}}">
              <DataTemplate.Triggers>
                <DataTrigger Binding="{wx:Bind ParentOnly}" Value="ready" />
              </DataTemplate.Triggers>
              <TextBlock Text="{wx:Bind ParentOnly}" />
            </DataTemplate>
            """);
        fixture.AssertSuccess(2);
        Assert.Contains("global::NativePrepareFixture.ParentModel", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var template = ReadTemplate(fixture);
        Assert.Equal(dataType, (string?)template.Attribute("DataType"));
        Assert.Null(template.Attribute(Xaml + "Key"));
        Assert.Null(template.Attribute(Xaml + "DataType"));
    }

    [Theory]
    [InlineData(false, "http://schemas.microsoft.com/winfx/2006/xaml", "Type")]
    [InlineData(true, "http://schemas.microsoft.com/winfx/2006/xaml", "Type")]
    [InlineData(true, "http://schemas.microsoft.com/winfx/2006/xaml", "TypeExtension")]
    [InlineData(true, "clr-namespace:System.Windows.Markup;assembly=System.Xaml", "Type")]
    [InlineData(true, "clr-namespace:System.Windows.Markup;assembly=System.Xaml", "TypeExtension")]
    public void Stock_type_element_infers_the_operand_scope_and_preserves_the_Wpf_template_key(
        bool classless, string typeNamespace, string typeElement)
    {
        var markup = $$"""
            <DataTemplate xmlns:vm="urn:shadowed">
              <DataTemplate.DataType>
                <language:{{typeElement}} xmlns:language="{{typeNamespace}}"
                                         xmlns:vm="clr-namespace:NativePrepareFixture" TypeName="vm:ParentModel" />
              </DataTemplate.DataType>
              <TextBlock Text="{wx:Bind ParentOnly}" />
            </DataTemplate>
            """;
        var fixture = classless ? PrepareDictionary(markup) : PrepareInline(markup);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.ParentModel", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var template = ReadTemplate(fixture);
        var dataType = Assert.Single(template.Elements(Wpf + "DataTemplate.DataType"));
        var value = Assert.Single(dataType.Elements(XName.Get(typeElement, typeNamespace)));
        Assert.Equal("vm:ParentModel", (string?)value.Attribute("TypeName"));
        Assert.Equal("clr-namespace:NativePrepareFixture", value.GetNamespaceOfPrefix("vm")?.NamespaceName);
        Assert.Null(template.Attribute(Xaml + "Key"));
        Assert.Null(template.Attribute(Xaml + "DataType"));
    }

    [Fact]
    public void Explicit_annotation_takes_precedence_over_a_stock_type_element()
    {
        var fixture = PrepareInline("""
            <DataTemplate x:DataType="local:ParentModel">
              <DataTemplate.DataType><x:Type TypeName="local:Model" /></DataTemplate.DataType>
              <TextBlock Text="{wx:Bind ParentOnly}" />
            </DataTemplate>
            """);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.ParentModel", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Equal("local:Model", (string?)ReadTemplate(fixture).Element(Wpf + "DataTemplate.DataType")?
            .Element(Xaml + "Type")?.Attribute("TypeName"));
    }

    [Theory]
    [InlineData("""<StaticResourceExtension ResourceKey="RuntimeType" />""")]
    [InlineData("""<x:Type TypeName="local:Missing" />""")]
    [InlineData("""<x:Type xmlns:local="urn:shadowed" TypeName="local:ParentModel" />""")]
    public void Unproven_data_type_elements_do_not_fall_back_to_the_item_collection(string value)
    {
        var markup = $$"""
            <ListBox ItemsSource="{Binding Rows}" xmlns:vm="clr-namespace:NativePrepareFixture">
              <ListBox.ItemTemplate>
                <DataTemplate>
                  <DataTemplate.DataType>{{value}}</DataTemplate.DataType>
                  <TextBlock Text="{wx:Bind ParentOnly}" />
                </DataTemplate>
              </ListBox.ItemTemplate>
            </ListBox>
            """;
        var withoutDataType = markup.Replace("<DataTemplate.DataType>" + value + "</DataTemplate.DataType>", "",
            StringComparison.Ordinal);
        NativeTestSchema.Prepare(withoutDataType, dataType: "local:TemplateItems", extraSource: TemplateItemsSource).AssertSuccess(1);
        NativeTestSchema.Prepare(markup, dataType: "local:TemplateItems", extraSource: TemplateItemsSource).AssertFailure("TX0215");
    }

    [Fact]
    public void An_ignorable_foreign_property_owner_does_not_override_the_item_collection_type()
    {
        var fixture = NativeTestSchema.Prepare("""
            <ListBox ItemsSource="{Binding Rows}">
              <ListBox.ItemTemplate>
                <DataTemplate>
                  <fake:DataTemplate.DataType>
                    <x:Type TypeName="local:Model" />
                  </fake:DataTemplate.DataType>
                  <TextBlock Text="{wx:Bind ParentOnly}" />
                </DataTemplate>
              </ListBox.ItemTemplate>
            </ListBox>
            """, dataType: "local:TemplateItems", extraSource: TemplateItemsSource,
            declarations: """
                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                xmlns:fake="urn:ignored-owner" mc:Ignorable="fake"
                """);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.ParentModel", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var property = Assert.Single(ReadTemplate(fixture).Elements().Where(element =>
            element.Name.LocalName == "DataTemplate.DataType"));
        Assert.Equal("urn:ignored-owner", property.Name.NamespaceName);
    }

    [Fact]
    public void Classless_inferred_template_reports_a_typo_at_the_authored_binding()
    {
        var fixture = PrepareDictionary("""
            <DataTemplate DataType="{x:Type local:ParentModel}">
                <TextBlock Text="{wx:Bind ParntOnly}" />
            </DataTemplate>
            """);

        fixture.AssertFailure("TX0215");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(item => item.Id == "TX0215"));
        Assert.Contains("ParntOnly", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("ParentModel", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal("Resources/Templates.xaml", diagnostic.FilePath);
        Assert.Equal(3, diagnostic.Line);
        Assert.Equal(16, diagnostic.Column);
    }

    [Fact]
    public void Classless_inferred_templates_admit_explicit_data_context_within_the_body()
    {
        var fixture = PrepareDictionary("""
            <DataTemplate DataType="{x:Type local:ParentModel}">
              <Border DataContext="{Binding Child}" x:DataType="local:ChildModel">
                <TextBlock Text="{wx:Bind Name}" />
              </Border>
            </DataTemplate>
            """);
        fixture.AssertSuccess(1);
        Assert.Contains("global::NativePrepareFixture.ChildModel", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        var border = Assert.Single(ReadTemplate(fixture).Elements(Wpf + "Border"));
        Assert.Equal("{Binding Child}", (string?)border.Attribute("DataContext"));
        Assert.Null(border.Attribute(Xaml + "DataType"));
    }

    [Theory]
    [InlineData("ParentModel")]
    [InlineData("local:ParentModel")]
    [InlineData("{}{x:Type local:ParentModel}")]
    [InlineData("{StaticResource TemplateKey}")]
    [InlineData("{x:Type missing:ParentModel}")]
    [InlineData("{other:Type local:ParentModel}")]
    public void Other_datatype_forms_remain_native_without_inference(string dataType)
    {
        var template = $$"""
            <DataTemplate xmlns:other="urn:unrelated" DataType="{{dataType}}">
              <TextBlock Text="{Binding ParentOnly}" />
            </DataTemplate>
            """;
        var fixture = PrepareInline(template);
        fixture.AssertSuccess(0);
        Assert.Equal(dataType, (string?)ReadTemplate(fixture).Attribute("DataType"));
        Assert.Equal("{Binding ParentOnly}", (string?)ReadTemplate(fixture).Element(Wpf + "TextBlock")!.Attribute("Text"));
        PrepareInline(template.Replace("{Binding ParentOnly}", "{wx:Bind ParentOnly}", StringComparison.Ordinal))
            .AssertFailure("TX0215");
    }

    [Fact]
    public void Native_path_validation_uses_the_inferred_type_in_the_body_only()
    {
        var fixture = PrepareInline("""
            <DataTemplate DataType="{x:Type local:ParentModel}">
              <DataTemplate.Resources>
                <TextBlock x:Key="NativeResource" Text="{Binding MissingResourcePath}" />
              </DataTemplate.Resources>
              <TextBlock Text="{Binding MissingBodyPath}" />
            </DataTemplate>
            """);
        fixture.AssertSuccess(0);
        var document = fixture.ParseOriginal();
        var error = Assert.Single(WpfSemanticBinder.ValidateNativeBindingPaths(document, fixture.Compilation,
            TestContext.Current.CancellationToken));
        Assert.Equal("TX0210", error.Id);
        Assert.Contains("MissingBodyPath", error.Message, StringComparison.Ordinal);
        Assert.Empty(WpfSemanticBinder.ValidateBindingPaths(document, fixture.Compilation,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Compiled_bindings_do_not_inherit_the_inferred_type_in_template_resources()
    {
        var fixture = PrepareInline("""
            <DataTemplate DataType="{x:Type local:ParentModel}">
              <DataTemplate.Resources>
                <TextBlock x:Key="NativeResource" Text="{wx:Bind ParentOnly}" />
              </DataTemplate.Resources>
              <TextBlock />
            </DataTemplate>
            """);
        fixture.AssertFailure("TX0215");
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("x:DataType='local:ParentModel'", true)]
    public void Template_factory_requires_an_explicit_compiled_source_type(string annotation, bool expectSuccess)
    {
        var fixture = PrepareInline($$"""
            <DataTemplate DataType="{x:Type local:ParentModel}" x:FactoryMethod="Create" {{annotation}}>
              <TextBlock Text="{wx:Bind ParentOnly}" />
            </DataTemplate>
            """);

        if (expectSuccess)
            fixture.AssertSuccess(1);
        else
            fixture.AssertFailure("TX0215");
    }

    private static XElement ReadTemplate(NativeFixture fixture) =>
        Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Wpf + "DataTemplate"));

    private static NativeFixture PrepareInline(string template) =>
        NativeTestSchema.Prepare("<ContentControl><ContentControl.ContentTemplate>" + template +
            "</ContentControl.ContentTemplate></ContentControl>", dataType: null);

    private static NativeFixture PrepareDictionary(string template)
    {
        var schema = NativeTestSchema.Prepare("<Border />");
        var text = "<ResourceDictionary xmlns='" + Wpf + "' xmlns:x='" + Xaml +
            "' xmlns:local='clr-namespace:NativePrepareFixture' xmlns:wx='urn:typed-xaml'>\n" +
            template + "\n</ResourceDictionary>";
        var input = new XamlFileInput("Resources/Templates.xaml", "Resources/Templates.xaml", "Page", text);
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(input, schema.Compilation, schema.Options,
            TestContext.Current.CancellationToken);
        return new NativeFixture(schema.Compilation, input, schema.Options, result);
    }
}
