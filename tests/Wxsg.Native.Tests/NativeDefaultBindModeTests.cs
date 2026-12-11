using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Data;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeDefaultBindModeTests
{
    private const string Model = """
        namespace NativePrepareFixture;

        public sealed class EditableModel : Model
        {
            public string Editable { get; set; } = "";
        }
        """;

    [Theory]
    [InlineData(" OneTime ", "Name", BindingMode.OneTime)]
    [InlineData("OneWay", "Name", BindingMode.OneWay)]
    [InlineData("TwoWay", "Editable", BindingMode.TwoWay)]
    public void Uses_the_view_default_when_a_TextBox_binding_omits_Mode(
        string pageMode, string path, BindingMode expected)
    {
        var fixture = Prepare(pageMode, $"<TextBox Text=\"{{wx:Bind {path}}}\" />");

        var binding = ReadBinding(fixture);
        Assert.Equal(expected, binding.Mode);
        var root = XDocument.Parse(fixture.Result.PreparedXaml).Root!;
        Assert.Null(root.Attribute(XName.Get("Scope.DefaultBindMode", "urn:typed-xaml")));
    }

    [Theory]
    [InlineData("OneTime", "Editable", "Default", BindingMode.Default)]
    [InlineData("OneTime", "Editable", "TwoWay", BindingMode.TwoWay)]
    [InlineData("TwoWay", "Name", "OneWay", BindingMode.OneWay)]
    public void Explicit_binding_modes_take_precedence(
        string pageMode, string path, string mode, BindingMode expected)
    {
        var fixture = Prepare(pageMode, $"<TextBox Text=\"{{wx:Bind {path}, Mode={mode}}}\" />");

        Assert.Equal(expected, ReadBinding(fixture).Mode);
    }

    [Theory]
    [InlineData("TwoWay", "")]
    [InlineData("OneWay", ", Mode=Default")]
    [InlineData(null, "")]
    public void Keeps_TextBox_writer_requirements_when_effective_mode_writes_source(string? pageMode, string option)
    {
        var fixture = Prepare(pageMode, $"<TextBox Text=\"{{wx:Bind Name{option}}}\" />");

        fixture.AssertFailure("TX0215");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.IsError &&
            diagnostic.Message.Contains("public, non-init setter", StringComparison.Ordinal));
    }

    [Fact]
    public void Leaves_stock_WPF_bindings_unchanged()
    {
        var fixture = Prepare("OneTime", """<TextBox Text="{Binding Name}" />""");

        fixture.AssertSuccess(0);
        var textBox = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml)
            .Descendants(XName.Get("TextBox", NativeTestSchema.Presentation)));
        Assert.Equal("{Binding Name}", (string?)textBox.Attribute("Text"));
    }

    [Theory]
    [InlineData("Default")]
    [InlineData("oneway")]
    public void Rejects_invalid_view_defaults(string pageMode)
    {
        var fixture = Prepare(pageMode, """<TextBox Text="{wx:Bind Editable}" />""");

        fixture.AssertFailure("TX0218");
    }

    [Fact]
    public void Rejects_a_default_declared_on_a_child()
    {
        var fixture = Prepare(null, """<TextBox wx:Scope.DefaultBindMode="OneWay" Text="{wx:Bind Editable}" />""");

        fixture.AssertFailure("TX0218");
    }

    private static NativeFixture Prepare(string? pageMode, string body)
    {
        var declarations = pageMode is null
            ? ""
            : $"xmlns:scope=\"urn:typed-xaml\" scope:Scope.DefaultBindMode=\"{pageMode}\"";
        return NativeTestSchema.Prepare(body, dataType: "local:EditableModel",
            declarations: declarations, extraSource: Model);
    }

    private static Binding ReadBinding(NativeFixture fixture)
    {
        fixture.AssertSuccess(1);
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource));
        using var image = new MemoryStream();
        var result = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var factory = Assembly.Load(image.ToArray()).GetTypes().SelectMany(type => type.GetMethods(
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        return Assert.IsType<Binding>(factory.Invoke(null, new object[] { 0 }));
    }
}
