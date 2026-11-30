using System;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeControlTemplateBodyBindingTests
{
    private const string Source = """
        namespace NativePrepareFixture
        {
            public sealed class TemplateRow : Model
            {
                public string Caption { get; set; } = "";
            }
        }
        """;

    [Theory]
    [InlineData(""" x:DataType="local:TemplateRow" """, "<TextBlock Text=\"{wx:Bind Caption}\" />")]
    [InlineData("", """
        <Border DataContext="{Binding Tag, RelativeSource={RelativeSource TemplatedParent}}" x:DataType="local:TemplateRow">
          <TextBlock Text="{wx:Bind Caption}" />
        </Border>
        """)]
    public void TypedClassBackedControlTemplateVisualCanCompile(string contract, string body)
    {
        var fixture = Prepare(Template(contract, body));
        fixture.AssertSuccess(1);
        Assert.Contains("NativePrepareFixture.TemplateRow", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("__source.@Caption", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("wx:Bind", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "<TextBlock Text=\"{wx:Bind Name}\" />", "explicit, resolvable x:DataType")]
    [InlineData(""" x:DataType="local:TemplateRow" """, """
        <Border DataContext="{Binding Tag, RelativeSource={RelativeSource TemplatedParent}}">
          <TextBlock Text="{wx:Bind Name}" />
        </Border>
        """, "explicit, resolvable x:DataType")]
    [InlineData(""" x:DataType="local:TemplateRow" """, """
        <Border>
          <Border.Resources>
            <TextBlock x:Key="Label" x:DataType="local:TemplateRow" Text="{wx:Bind Caption}" />
          </Border.Resources>
        </Border>
        """, "requires native Binding")]
    public void UntypedVisualsAndNestedResourcesStayFenced(string contract, string body, string reason)
    {
        var fixture = Prepare(Template(contract, body));
        fixture.AssertFailure("WXSG0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains(reason, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(""" x:DataType="local:TemplateRow" """, "<TextBlock Text=\"{wx:Bind Caption, Mode=OneTime}\" />")]
    [InlineData("", """
        <Border DataContext="{Binding Tag, RelativeSource={RelativeSource TemplatedParent}}" x:DataType="local:TemplateRow">
          <TextBlock Text="{wx:Bind Caption}" />
        </Border>
        """)]
    public void TypedClasslessControlTemplateUsesDictionaryFactory(string contract, string body)
    {
        var fixture = PrepareDictionary(contract, body);
        fixture.AssertSuccess(1);
        Assert.Contains("__source.@Caption", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("wx:Bind", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("x:DataType", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("x:Class", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void TypedClasslessControlTemplateVisualCanWrite()
    {
        var fixture = PrepareDictionary(""" x:DataType="local:TemplateRow" """,
            """<TextBox Text="{wx:Bind Caption, Mode=TwoWay}" />""");
        fixture.AssertSuccess(1);
        Assert.Contains("(__source, __value) => __source.@Caption = __value",
            fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "<TextBlock Text=\"{wx:Bind Caption}\" />", "WXSG0215")]
    [InlineData(""" x:DataType="local:TemplateRow" """, "<TextBox Text=\"{wx:Bind Name, Mode=TwoWay}\" />", "WXSG0215")]
    [InlineData(""" x:DataType="local:TemplateRow" """, """
        <Border DataContext="{Binding Tag, RelativeSource={RelativeSource TemplatedParent}}">
          <TextBlock Text="{wx:Bind Caption}" />
        </Border>
        """, "WXSG0215")]
    [InlineData(""" x:DataType="local:TemplateRow" """, """
        <ControlTemplate.Resources>
          <TextBlock x:Key="Label" x:DataType="local:TemplateRow" Text="{wx:Bind Caption}" />
        </ControlTemplate.Resources>
        <Border />
        """, "WXSG0218")]
    [InlineData(""" x:DataType="local:TemplateRow" """, """
        <Border>
          <Border.Resources>
            <TextBlock x:Key="Label" x:DataType="local:TemplateRow" Text="{wx:Bind Caption}" />
          </Border.Resources>
        </Border>
        """, "WXSG0218")]
    [InlineData(""" x:DataType="local:TemplateRow" """, """
        <Button>
          <Button.Template>
            <ControlTemplate TargetType="Button">
              <ControlTemplate.Resources>
                <TextBlock x:Key="Label" Text="{wx:Bind Caption}" />
              </ControlTemplate.Resources>
              <Border />
            </ControlTemplate>
          </Button.Template>
        </Button>
        """, "WXSG0218")]
    public void ClasslessTemplateAuthorityStopsAtVisualBoundary(string contract, string body, string diagnostic)
        => PrepareDictionary(contract, body).AssertFailure(diagnostic);

    private static NativeFixture PrepareDictionary(string contract, string body)
    {
        var schema = Prepare("<TextBlock />");
        var text = $$"""
            <ResourceDictionary xmlns="{{NativeTestSchema.Presentation}}" xmlns:x="{{NativeTestSchema.Xaml}}"
                                xmlns:local="clr-namespace:NativePrepareFixture" xmlns:wx="urn:wxsg">
              <ControlTemplate x:Key="Card" TargetType="Button"{{contract}}>
                {{body}}
              </ControlTemplate>
            </ResourceDictionary>
            """;
        const string path = "Resources/Card.xaml";
        var input = new XamlFileInput(path, path, "Page", text);
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(input, schema.Compilation,
            schema.Options, TestContext.Current.CancellationToken);
        return new NativeFixture(schema.Compilation, input, schema.Options, result);
    }

    private static NativeFixture Prepare(string markup) =>
        NativeTestSchema.Prepare(markup, dataType: "local:Model", extraSource: Source);

    private static string Template(string contract, string body) => $$"""
        <UserControl.Resources>
          <ControlTemplate x:Key="Card" TargetType="Button"{{contract}}>
            {{body}}
          </ControlTemplate>
        </UserControl.Resources>
        <Button Template="{StaticResource Card}" />
        """;
}