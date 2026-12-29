using System;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeImplicitExtensionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Bare_extensions_use_the_explicit_binding_and_event_paths(bool omitHeaders)
    {
        const string view = """
            <StackPanel>
              <TextBox x:Name="NameBox" Text="{Bind Name, Mode=OneWay}" />
              <TextBlock Text="{Bind Text, ElementName=NameBox}" />
              <Button Visibility="{Visible Flag}"
                      Click="{Call Save(Name), When='Flag'}" />
            </StackPanel>
            """;
        const string source = """
            namespace NativePrepareFixture;
            public sealed class Editor : Model { public void Save(string name) { } }
            """;
        var expected = NativeTestSchema.Prepare(view.Replace("{", "{wx:", StringComparison.Ordinal),
            "local:Editor", omittedHeaders: omitHeaders, extraSource: source);
        var actual = NativeTestSchema.Prepare(view, "local:Editor", omittedHeaders: omitHeaders,
            extraSource: source, implicitExtensions: true);
        Assert.True(expected.Result.Success, string.Join(Environment.NewLine, expected.Result.Diagnostics));
        Assert.True(actual.Result.Success, string.Join(Environment.NewLine, actual.Result.Diagnostics));
        Assert.Equal(expected.Result.BindingCount, actual.Result.BindingCount);
        Assert.Equal(expected.Result.PreparedXaml, actual.Result.PreparedXaml);
        var button = XDocument.Parse(actual.Result.PreparedXaml).Descendants(XName.Get("Button", NativeTestSchema.Presentation)).Single();
        Assert.Matches("^[A-Za-z_][A-Za-z0-9_]*$", button.Attribute("Click")!.Value);
        Assert.NotNull(button.Attribute("IsEnabled"));
        NativeFixture.AssertCompiles(actual.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(actual.Result.GeneratedSource)));
    }

    [Theory]
    [InlineData("{Bind Name}")]
    [InlineData("{Call Save()}")]
    [InlineData("{Handler Save}")]
    [InlineData("{Visible Flag}")]
    public void Property_opt_in_alone_does_not_reinterpret_extension_names(string value)
    {
        var body = $"<Button Tag=\"{value}\" />";
        // An unknown head can already produce an expression diagnostic in a typed view.
        var original = NativeTestSchema.Prepare(body);
        var view = NativeTestSchema.Prepare(body, implicitProperties: true);
        Assert.Equal(original.Result.Diagnostics.ToArray(), view.Result.Diagnostics.ToArray());
        Assert.Equal(original.Result.PreparedXaml, view.Result.PreparedXaml);
        Assert.Equal(0, view.Result.BindingCount);
    }

    [Theory]
    [InlineData("Bind")]
    [InlineData("Call")]
    [InlineData("Handler")]
    [InlineData("Visible")]
    public void Custom_extensions_in_the_presentation_namespace_win(string name)
    {
        var source = $$"""
            [assembly: System.Windows.Markup.XmlnsDefinition("http://schemas.microsoft.com/winfx/2006/xaml/presentation", "Custom")]
            namespace Custom;
            public sealed class {{name}}Extension : System.Windows.Markup.MarkupExtension
            {
                public override object ProvideValue(System.IServiceProvider provider) => "custom";
            }
            """;
        var value = "{" + name + "}";
        var body = $"<Button Tag=\"{value}\" />";
        var original = NativeTestSchema.Prepare(body, extraSource: source);
        var view = NativeTestSchema.Prepare(body, extraSource: source, implicitExtensions: true);
        view.AssertSuccess(0);
        Assert.Equal(original.Result.PreparedXaml, view.Result.PreparedXaml);
        Assert.Contains(view.Result.Diagnostics, d => d.Id == "TX0235" && !d.IsError && d.Message.Contains("tx:" + name));
        Assert.Contains(name, view.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{Binding Name}")]
    [InlineData("{foreign:Bind Name}")]
    [InlineData("{foreign:Visible Flag}")]
    [InlineData("{foreign:Call Save()}")]
    [InlineData("{}{Bind Name}")]
    [InlineData("{}{Visible Flag}")]
    [InlineData("{}{Call Save()}")]
    [InlineData(" {Bind Name}")]
    [InlineData("{Binding Name, FallbackValue='{Visible Flag}'}")]
    [InlineData("{foreign:Wrap Value={Bind Name}}")]
    [InlineData("{foreign:Wrap Value={Visible Flag}}")]
    [InlineData("{foreign:Wrap Value={Call Save()}}")]
    public void Other_markup_and_literals_stay_intact(string value)
    {
        var view = NativeTestSchema.Prepare($"<Button Tag=\"{value}\" />",
            declarations: "xmlns:foreign=\"urn:other\"", implicitExtensions: true);
        view.AssertSuccess(0);
        Assert.Equal(value, (string?)XDocument.Parse(view.Result.PreparedXaml).Root!.Elements().Single().Attribute("Tag"));
    }

    [Fact]
    public void A_rebound_default_namespace_does_not_use_typed_shorthand()
    {
        const string body = """
            <w:Button xmlns:w="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      xmlns="clr-namespace:NativePrepareFixture" Content="{Bind Name}" />
            """;
        const string type = """
            namespace NativePrepareFixture;
            public sealed class BindExtension : System.Windows.Markup.MarkupExtension
            {
                public BindExtension(string name) { }
                public override object ProvideValue(System.IServiceProvider provider) => "foreign";
            }
            """;
        var view = NativeTestSchema.Prepare(body, extraSource: type, implicitExtensions: true);
        view.AssertSuccess(0);
        Assert.Contains("{Bind Name}", view.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Content=\"{Bind Nmae}\"", "TX0215")]
    [InlineData("Click=\"{Call Missing()}\"", "TX0233")]
    [InlineData("Visibility=\"{Visible Flga}\"", "TX0201")]
    public void Invalid_arguments_keep_the_existing_typed_diagnostic(string attribute, string diagnostic)
    {
        var view = NativeTestSchema.Prepare("<Button " + attribute + " />", implicitExtensions: true);
        view.AssertFailure(diagnostic);
    }
}
