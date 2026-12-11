using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeResourceKeyClassTests
{
    private static readonly XNamespace Wpf = WpfXmlNamespaces.Presentation;
    private static readonly XNamespace Xaml = WpfXmlNamespaces.Xaml;
    private static readonly XNamespace Typed = WpfXmlNamespaces.TypedXaml;

    [Fact]
    public void Emits_exact_direct_keys_as_stable_compile_time_constants()
    {
        string[] keys = ["Accent", "Accent.Brush", "Accent-Brush", "Accent_Brush", "accent", "class", "Key_002D",
                         "ThemeKeys", "ToString", "{}", "{}{literal}", " {x:Type Button}", "{}{Binding Path=Missing}", "line\nquote\"slash\\", "A\u200BB", "line\u2028paragraph\u2029"];
        var entries = keys.Select(Key).ToArray();
        var dictionary = Dictionary("Shop.ThemeKeys", entries);
        dictionary.Add(
            new XElement(Wpf + "ResourceDictionary.MergedDictionaries", new XElement(Wpf + "ResourceDictionary", Key("Merged"))),
            new XElement(Wpf + "Style", new XAttribute("TargetType", "Button")),
            Key("{x:Type Button}"),
            new XElement(Wpf + "Style", new XAttribute(Xaml + "Key", "ButtonStyle"),
                new XElement(Wpf + "Style.Resources", Key("StylePrivate"))));

        var (first, diagnostics) = Emit(dictionary);
        Assert.Empty(diagnostics);
        var values = ReadFields(first, "Shop.ThemeKeys");
        Assert.Equal("class", values["class"]);
        Assert.Equal("Accent", values["Accent"]);
        Assert.Equal("accent", values["accent"]);
        Assert.Equal("Accent_Brush", values["Accent_Brush"]);
        var expected = keys.Select(key => key.StartsWith("{}", StringComparison.Ordinal) ? key.Substring(2) : key)
            .Append("ButtonStyle").OrderBy(key => key, StringComparer.Ordinal);
        Assert.Equal(expected, values.Values.OrderBy(key => key, StringComparer.Ordinal));
        Assert.Equal(first, Emit(Dictionary("Shop.ThemeKeys", entries.Reverse().Append(Key("ButtonStyle")))).Source);
    }

    [Fact]
    public void Escaped_class_and_reserved_field_prefix_do_not_collide()
    {
        var (source, diagnostics) = Emit(Dictionary("@namespace.Key_002D", [Key("-"), Key("Key2_002D"), Key("Key_002D")]));
        Assert.Empty(diagnostics);
        var fields = ReadFields(source, "namespace.Key_002D");
        Assert.Equal(3, fields.Count);
        Assert.DoesNotContain("Key_002D", fields.Keys);
        Assert.Contains("-", fields.Values);
        Assert.Contains("Key2_002D", fields.Values);
        Assert.Contains("Key_002D", fields.Values);
    }

    [Fact]
    public void Duplicate_decoded_string_keys_report_the_second_entry_and_emit_nothing()
    {
        var (source, diagnostics) = Emit(Dictionary("Shop.ThemeKeys", [Key("Accent"), Key("{}Accent")]));
        Assert.Empty(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("TX0232", diagnostic.Id);
        Assert.True(diagnostic.IsError);
        Assert.Equal(3, diagnostic.Line);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ThemeKeys")]
    [InlineData("Shop..ThemeKeys")]
    [InlineData("Shop.Key-Type")]
    [InlineData("Shop.class")]
    [InlineData("Shop.ThemeKeys<T>")]
    public void Rejects_invalid_qualified_names(string name)
    {
        var (source, diagnostics) = Emit(Dictionary(name, []));
        Assert.Empty(source);
        Assert.Equal("TX0218", Assert.Single(diagnostics).Id);
    }

    [Fact]
    public void Class_backed_dictionaries_generate_a_distinct_key_class()
    {
        var dictionary = Dictionary("Shop.ThemeKeys", []);
        dictionary.SetAttributeValue(Xaml + "Class", "Shop.CustomDictionary");
        var (classSource, classDiagnostics) = Emit(dictionary);
        Assert.Empty(classDiagnostics);
        Assert.Empty(ReadFields(classSource, "Shop.ThemeKeys"));
        dictionary.SetAttributeValue(Typed + "ResourceKeys.Class", "@Shop.@CustomDictionary");
        Assert.Equal("TX0218", Assert.Single(Emit(dictionary).Diagnostics).Id);
    }

    [Fact]
    public void Only_the_stock_dictionary_and_typed_marker_generate()
    {
        var dictionary = Dictionary("Shop.ThemeKeys", []);
        dictionary.Name = XName.Get("ResourceDictionary", "urn:custom");
        Assert.Equal("TX0218", Assert.Single(Emit(dictionary).Diagnostics).Id);
        dictionary.Attribute(Typed + "ResourceKeys.Class")!.Remove();
        dictionary.SetAttributeValue(XName.Get("ResourceKeys.Class", "urn:foreign"), "Shop.ThemeKeys");
        var (source, diagnostics) = Emit(dictionary);
        Assert.Empty(source);
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Prepared_key_only_dictionary_publishes_compilable_source_and_strips_the_marker(bool classBacked)
    {
        var fixture = PrepareDictionary(classBacked, "tx:ResourceKeys.Class='Shop.ThemeKeys'",
            "<SolidColorBrush x:Key='Accent' Color='Red' />");

        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        Assert.Equal(0, fixture.Result.BindingCount);
        Assert.EndsWith(".g.cs", fixture.Result.HintName, StringComparison.Ordinal);
        Assert.DoesNotContain("ResourceKeys.Class", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Equal("Accent", Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml).Root!.Elements()).Attribute(Xaml + "Key")?.Value);
        AssertKeysCompile(fixture);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dictionary_binding_adapter_and_key_constant_compile_together(bool classBacked)
    {
        var fixture = PrepareDictionary(classBacked, "tx:ResourceKeys.Class='Shop.ThemeKeys'", """
            <SolidColorBrush x:Key="Accent" Color="Blue" />
            <DataTemplate x:Key="Row" x:DataType="local:Model">
                <TextBlock Text="{tx:Bind Name, Mode=OneWay}" />
            </DataTemplate>
            """);

        fixture.AssertSuccess(1);
        Assert.DoesNotContain("ResourceKeys.Class", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("__source.@Name", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        AssertKeysCompile(fixture);
    }

    [Theory]
    [InlineData("", "<SolidColorBrush x:Key='Accent' tx:ResourceKeys.Class='Shop.ThemeKeys' />", "root ResourceDictionary")]
    [InlineData("mc:Ignorable='tx' tx:ResourceKeys.Class='Shop.ThemeKeys'", "<SolidColorBrush x:Key='Accent' />", "ignored namespace")]
    public void Invalid_marker_placement_fails_preparation(string attributes, string entries, string expected)
    {
        var fixture = PrepareDictionary(false, attributes, entries);

        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, issue => issue.Id == "TX0218" && issue.Message.Contains(expected, StringComparison.Ordinal));
    }

    private static NativeFixture PrepareDictionary(bool classBacked, string attributes, string entries)
    {
        var schema = NativeTestSchema.Prepare("", dataType: null,
            extraSource: "namespace NativePrepareFixture { public partial class Theme : System.Windows.ResourceDictionary {} }");
        var classHeader = classBacked ? "x:Class='NativePrepareFixture.Theme'" : "";
        var text = $"""
            <ResourceDictionary xmlns="{Wpf}" xmlns:x="{Xaml}" xmlns:tx="{Typed}" xmlns:mc="{WpfXmlNamespaces.MarkupCompatibility}"
                                xmlns:local="clr-namespace:NativePrepareFixture" {classHeader} {attributes}>
              {entries}
            </ResourceDictionary>
            """;
        var input = new XamlFileInput("Theme.xaml", "Themes/Theme.xaml", "Page", text);
        var compiler = new WpfNativeBindingCompiler();
        var token = TestContext.Current.CancellationToken;
        var result = classBacked ? compiler.Prepare(input, schema.Compilation, schema.Options, token)
            : compiler.PrepareResourceDictionary(input, schema.Compilation, schema.Options, token);
        return new NativeFixture(schema.Compilation, input, schema.Options, result);
    }

    private static void AssertKeysCompile(NativeFixture fixture)
    {
        var consumer = CSharpSyntaxTree.ParseText("class Consumer { public const string BrushKey = Shop.ThemeKeys.Accent; }");
        var assembly = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource), consumer);
        NativeFixture.AssertCompiles(assembly);
        var field = Assert.IsAssignableFrom<IFieldSymbol>(Assert.Single(assembly.GetTypeByMetadataName("Consumer")!.GetMembers("BrushKey")));
        Assert.Equal("Accent", field.ConstantValue);
    }

    private static XElement Key(string key) => new(Wpf + "SolidColorBrush", new XAttribute(Xaml + "Key", key));

    private static XElement Dictionary(string name, IEnumerable<XElement> entries) => new(Wpf + "ResourceDictionary",
        new XAttribute(XNamespace.Xmlns + "x", Xaml), new XAttribute(XNamespace.Xmlns + "tx", Typed),
        new XAttribute(Typed + "ResourceKeys.Class", name), entries);

    private static (string Source, ImmutableArray<DiagnosticInfo> Diagnostics) Emit(XElement root)
    {
        var input = new XamlFileInput("Theme.xaml", "Themes/Theme.xaml", "Page", root.ToString());
        var parsed = new SimpleXamlDocumentParser().Parse(input);
        Assert.NotNull(parsed.Document);
        Assert.Empty(parsed.Diagnostics);
        var diagnostics = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        var source = WpfNativeResourceKeyClass.Emit(parsed.Document, diagnostics, TestContext.Current.CancellationToken);
        return (source, diagnostics.ToImmutable());
    }

    private static Dictionary<string, string> ReadFields(string source, string className)
    {
        var compilation = CSharpCompilation.Create("ResourceKeys", [CSharpSyntaxTree.ParseText(source)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken));
        var type = compilation.GetTypeByMetadataName(className);
        Assert.NotNull(type);
        Assert.True(type.IsStatic);
        Assert.Equal(Microsoft.CodeAnalysis.Accessibility.Public, type.DeclaredAccessibility);
        return type.GetMembers().OfType<IFieldSymbol>().ToDictionary(field => field.Name, field =>
        {
            Assert.True(field.IsConst);
            Assert.Equal(Microsoft.CodeAnalysis.Accessibility.Public, field.DeclaredAccessibility);
            return Assert.IsType<string>(field.ConstantValue);
        }, StringComparer.Ordinal);
    }
}
