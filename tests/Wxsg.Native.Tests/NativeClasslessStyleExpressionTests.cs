using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Data;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeClasslessStyleExpressionTests
{
    private const string ModelSource = """
        namespace NativePrepareFixture {
          public class StyleModel : System.ComponentModel.INotifyPropertyChanged {
            public bool Flag { get; set; } = true;
            public int Count => 5;
            public string Name => "model";
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
          }
        }
        """;

    [Theory]
    [InlineData("attribute")]
    [InlineData("type-extension")]
    [InlineData("property-text-nested")]
    public void Own_typed_direct_setters_use_the_model_and_the_target_dp_contract(string form)
    {
        var fixture = Prepare(Style(form));
        AssertFactories(fixture);
        var xml = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.Null(xml.Root!.Attribute(XName.Get("Class", NativeTestSchema.Xaml)));
        Assert.Empty(xml.Root!.DescendantsAndSelf().Attributes(XName.Get("DataType", NativeTestSchema.Xaml)));
        Assert.DoesNotContain("wx:Visible", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Class_backed_style_keeps_the_same_setter_target_type_contract()
    {
        var fixture = NativeTestSchema.Prepare("<UserControl.Resources>" + Style("attribute") + "</UserControl.Resources>",
            dataType: "local:StyleModel", extraSource: ModelSource);
        AssertFactories(fixture);
    }

    [Theory]
    [InlineData("<Style x:Key=\"S\" x:DataType=\"local:StyleModel\"><Setter Property=\"Visibility\" Value=\"{wx:Visible Flag}\" /></Style>", "WXSG0218", "{wx:Visible Flag}")]
    [InlineData("<Style x:Key=\"S\" x:DataType=\"local:StyleModel\" TargetType=\"{Binding Target}\"><Setter Property=\"Visibility\" Value=\"{wx:Visible Flag}\" /></Style>", "WXSG0218", "{wx:Visible Flag}")]
    [InlineData("<Style x:Key=\"S\" x:DataType=\"local:StyleModel\" TargetType=\"TextBlock\"><Setter Value=\"{wx:Visible Flag}\" /></Style>", "WXSG0218", "{wx:Visible Flag}")]
    [InlineData("<Style x:Key=\"S\" x:DataType=\"local:StyleModel\" TargetType=\"TextBlock\"><Setter Property=\"Missing\" Value=\"{wx:Visible Flag}\" /></Style>", "WXSG0218", "{wx:Visible Flag}")]
    [InlineData("<Style x:Key=\"S\" x:DataType=\"local:StyleModel\" TargetType=\"TextBlock\"><Setter Property=\"Visibility\" TargetName=\"Named\" Value=\"{wx:Visible Flag}\" /></Style>", "WXSG0218", "{wx:Visible Flag}")]
    [InlineData("<Style x:Key=\"S\" x:DataType=\"local:StyleModel\" TargetType=\"TextBlock\"><Setter Property=\"Visibility\" Value=\"{wx:Expression Count}\" /></Style>", "WXSG0201", "{wx:Expression Count}")]
    public void Unsupported_setter_contracts_fail_at_the_original_value_without_outputs(string body, string id, string value)
    {
        AssertFailure(Prepare(body), id, "Value", value);
    }

    [Theory]
    [InlineData("<Style.Resources><Style x:Key=\"Inner\" TargetType=\"TextBlock\"><Setter Property=\"Text\" Value=\"{Count + 1}\" /></Style></Style.Resources>", "Value", "{Count + 1}")]
    [InlineData("<Setter Property=\"Tag\"><Setter.Value><DataTemplate><TextBlock Text=\"{Count + 1}\" /></DataTemplate></Setter.Value></Setter>", "Text", "{Count + 1}")]
    [InlineData("<Style.Resources><Border x:Key=\"R\" Tag=\"{wx:Expression Count}\" /></Style.Resources>", "Tag", "{wx:Expression Count}")]
    [InlineData("<Style.Triggers><Trigger Property=\"IsEnabled\" Value=\"True\"><Setter Property=\"Text\" Value=\"{Count + 1}\" /></Trigger></Style.Triggers>", "Value", "{Count + 1}")]
    [InlineData("<Setter Property=\"Tag\"><Setter.Value><Border Tag=\"{wx:Expression Count}\" /></Setter.Value></Setter>", "Tag", "{wx:Expression Count}")]
    public void Untyped_nested_scopes_do_not_inherit_direct_setter_admission(string content, string attribute, string value)
    {
        AssertFailure(Prepare("<Style x:Key=\"Outer\" x:DataType=\"local:StyleModel\" TargetType=\"TextBlock\">"
            + content + "</Style>"), "WXSG0218", attribute, value);
    }

    [Fact]
    public void Compiled_property_binding_uses_the_explicit_typed_classless_style_contract()
    {
        const string value = "{wx:Bind Name}";
        Prepare("<Style x:Key=\"S\" x:DataType=\"local:StyleModel\" TargetType=\"TextBlock\">"
            + "<Setter Property=\"Text\" Value=\"" + value + "\" /></Style>").AssertSuccess(1);
    }

    [Fact]
    public void Ordinary_bindings_keep_native_values_and_resource_template_and_alternate_source_fences()
    {
        var fixture = Prepare("""
            <Style x:Key="S" x:DataType="local:StyleModel" TargetType="TextBlock">
              <Style.Resources>
                <TextBlock x:Key="Other" Text="external" />
                <TextBlock x:Key="Resource" Text="{Binding MissingOnModel}" />
                <DataTemplate x:Key="Template"><TextBlock Text="{Binding TemplateOnly}" /></DataTemplate>
                <Style x:Key="Inner" TargetType="Border"><Setter Property="Tag" Value="{Binding InnerOnly}" /></Style>
              </Style.Resources>
              <Setter Property="Text" Value="{Binding Name}" />
              <Setter Property="Tag" Value="{Binding Text, Source={StaticResource Other}}" />
            </Style>
            """);
        fixture.AssertSuccess(0);
        var diagnostics = WpfSemanticBinder.ValidateResourceDictionaryBindingPaths(fixture.ParseOriginal(),
            fixture.Compilation, TestContext.Current.CancellationToken);
        Assert.Empty(diagnostics);
        static string[] Bindings(string text) => XDocument.Parse(text).Descendants().Attributes()
            .Select(attribute => attribute.Value).Where(value => value.StartsWith("{Binding", StringComparison.Ordinal)).ToArray();
        Assert.Equal(Bindings(fixture.Input.Text), Bindings(fixture.Result.PreparedXaml));
    }

    [Fact]
    public void Direct_ordinary_path_uses_the_style_model_and_reports_its_original_value_attribute()
    {
        const string value = "{Binding Text}"; // Text exists on the target TextBlock, not on StyleModel.
        var fixture = Prepare("<Style x:Key=\"S\" x:DataType=\"local:StyleModel\" TargetType=\"TextBlock\">"
            + "<Setter Property=\"Text\" Value=\"" + value + "\" /></Style>");
        fixture.AssertSuccess(0);
        var error = Assert.Single(WpfSemanticBinder.ValidateResourceDictionaryBindingPaths(fixture.ParseOriginal(),
            fixture.Compilation, TestContext.Current.CancellationToken));
        Assert.Equal("WXSG0210", error.Id);
        Assert.Contains("NativePrepareFixture.StyleModel", error.Message, StringComparison.Ordinal);
        AssertLocation(fixture, error.FilePath, error.Line, error.Column, "Value", value);
    }

    [Fact]
    public void Canonical_automation_name_accepts_a_compilable_typed_style_property_binding()
    {
        var fixture = Prepare("""
            <Style x:Key="Automation" x:DataType="local:StyleModel" TargetType="MenuItem">
              <Setter Property="AutomationProperties.Name" Value="{wx:Bind Name}" />
            </Style>
            """);
        fixture.AssertSuccess(1);
    }

    private static string Style(string form)
    {
        var target = form == "attribute" ? " TargetType=\"TextBlock\"" :
            form == "type-extension" ? " TargetType=\"{x:Type TextBlock}\"" : "";
        var setters = "<Setter Property=\"Visibility\" Value=\"{wx:Visible Flag}\" />\n"
            + "<Setter Property=\"Text\" Value=\"{Count + 1}\" />";
        if (form != "attribute") setters = "<Style.Setters>\n" + setters + "\n</Style.Setters>";
        var body = "<Style x:Key=\"S\" x:DataType=\"local:StyleModel\"" + target + ">\n"
            + (form == "property-text-nested" ? "<Style.TargetType>TextBlock</Style.TargetType>\n" : "")
            + setters + "\n</Style>";
        return form == "property-text-nested" ? "<ResourceDictionary x:Key=\"Nested\">" + body + "</ResourceDictionary>" : body;
    }

    private static NativeFixture Prepare(string body)
    {
        var schema = NativeTestSchema.Prepare("<TextBlock />", extraSource: ModelSource);
        var text = "<ResourceDictionary xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml
            + "\" xmlns:local=\"clr-namespace:NativePrepareFixture\" xmlns:wx=\"urn:wxsg\">\n" + body + "\n</ResourceDictionary>";
        var input = new XamlFileInput("E:/TestSpace/wxsg/classless-style/Styles.xaml", "Resources/Styles.xaml", "Page", text);
        return new(schema.Compilation, input, schema.Options, new WpfNativeBindingCompiler().PrepareResourceDictionary(
            input, schema.Compilation, schema.Options, TestContext.Current.CancellationToken));
    }

    private static void AssertFactories(NativeFixture fixture)
    {
        fixture.AssertSuccess(2);
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var method = assembly.GetTypes().SelectMany(type => type.GetMethods(
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.StyleModel", true)!)!;
        var visible = Assert.IsType<MultiBinding>(method.Invoke(null, new object[] { 0 }));
        var text = Assert.IsType<MultiBinding>(method.Invoke(null, new object[] { 1 }));
        Assert.Equal(Visibility.Visible, Assert.IsType<Visibility>(visible.Converter.Convert(
            new[] { model }, typeof(Visibility), null!, CultureInfo.InvariantCulture)));
        Assert.Equal("6", text.Converter.Convert(new[] { model }, typeof(string), null!, CultureInfo.InvariantCulture));
        model.GetType().GetProperty("Flag")!.SetValue(model, false);
        Assert.Equal(Visibility.Collapsed, Assert.IsType<Visibility>(visible.Converter.Convert(
            new[] { model }, typeof(Visibility), null!, CultureInfo.InvariantCulture)));
        Assert.Null(Application.Current);
    }

    private static void AssertFailure(NativeFixture fixture, string id, string attribute, string value)
    {
        fixture.AssertFailure(id);
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Equal(id, error.Id);
        AssertLocation(fixture, error.FilePath, error.Line, error.Column, attribute, value);
    }

    private static void AssertLocation(NativeFixture fixture, string? filePath, int line, int column, string attribute, string value)
    {
        var owner = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants()
            .Attributes(attribute).Where(candidate => candidate.Value == value));
        var location = (IXmlLineInfo)owner;
        Assert.Equal(fixture.Input.FilePath, filePath);
        Assert.Equal(location.LineNumber, line);
        Assert.Equal(location.LinePosition, column);
    }
}
