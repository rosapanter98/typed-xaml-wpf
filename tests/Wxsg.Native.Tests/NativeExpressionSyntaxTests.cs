using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Data;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeExpressionSyntaxTests
{
    private const string Models = """
        namespace NativePrepareFixture {
          public sealed class SyntaxModel {
            public string Name => "Ready";
            public string? ChildText { get; set; } = "Captured child";
            public bool Flag => true;
            public int Count => 3;
            public SyntaxModel? Child => null;
            public System.Collections.ObjectModel.ObservableCollection<string>? Items { get; set; }
          }
        }
        """;

    [Theory]
    [InlineData("(Name: Name, Flag: Flag)")]
    [InlineData("(Caption: Name, Enabled: Flag)")]
    public void Tuple_labels_leave_only_value_operands_as_dependencies(string code)
    {
        var (binding, model) = CompileBinding(code);
        Assert.Equal(("Ready", true), Assert.IsType<(string, bool)>(
            binding.Converter.Convert([model], typeof(object), null!, CultureInfo.InvariantCulture)));
        var properties = binding.Bindings.OfType<Binding>()
            .SelectMany(binding => binding.Path!.PathParameters.OfType<PropertyDescriptor>())
            .Select(property => property.Name);
        Assert.Equal(new[] { "Name", "Flag" }, properties);
    }

    [Theory]
    [InlineData("Items?[0] ?? 'None'", "indexing")]
    [InlineData("Items[0]", "indexing")]
    [InlineData("Items is [_, ..]", "List patterns")]
    [InlineData("Child is { Name: null }", "Property and positional patterns")]
    [InlineData("(Name, Flag) is (null, true)", "Property and positional patterns")]
    [InlineData("new { Name = Name }", "object creation")]
    [InlineData("ChildText is { } Name ? Name : 'None'", "Pattern variables")]
    [InlineData("ChildText is string local ? local : 'None'", "Pattern variables")]
    [InlineData("ChildText is var Name ? Name : 'None'", "Pattern variables")]
    [InlineData("ChildText switch { string Name => Name, _ => 'None' }", "Pattern variables")]
    public void Unsupported_reads_or_creation_report_the_authored_attribute(string code, string reason)
    {
        var fixture = Prepare(code);
        fixture.AssertFailure("WXSG0201");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Contains(reason, diagnostic.Message, StringComparison.OrdinalIgnoreCase);
        var owner = (IXmlLineInfo)Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo)
            .Descendants().Attributes("Tag"));
        Assert.Equal(fixture.Input.FilePath, diagnostic.FilePath);
        Assert.Equal(owner.LineNumber, diagnostic.Line);
        Assert.Equal(owner.LinePosition, diagnostic.Column);
    }

    [Theory]
    [InlineData("Child?.Name ?? 'None'")]
    [InlineData("Child is { }")]
    [InlineData("Count is > 0")]
    public void Observable_paths_and_patterns_without_implicit_reads_remain_supported(string code)
        => Prepare(code).AssertSuccess(1);

    [Fact]
    public void Null_coalescing_reads_the_child_and_uses_the_fallback_when_null()
    {
        var (binding, model) = CompileBinding("ChildText ?? 'None'");
        Assert.Equal("Captured child",
            binding.Converter.Convert([model], typeof(object), null!, CultureInfo.InvariantCulture));

        model.GetType().GetProperty("ChildText")!.SetValue(model, null);
        Assert.Equal("None",
            binding.Converter.Convert([model], typeof(object), null!, CultureInfo.InvariantCulture));
    }

    private static (MultiBinding Binding, object Model) CompileBinding(string code)
    {
        var fixture = Prepare(code);
        fixture.AssertSuccess(1);

        using var image = new MemoryStream();
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource));
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var method = assembly.GetType("NativePrepareFixture.View", throwOnError: true)!
            .GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        var binding = Assert.IsType<MultiBinding>(method.Invoke(null, [0]));
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.SyntaxModel", throwOnError: true)!)!;
        return (binding, model);
    }

    private static NativeFixture Prepare(string code)
    {
        var body = new XElement(XName.Get("Border", NativeTestSchema.Presentation), new XAttribute("Tag", "{= " + code + "}"));
        return NativeTestSchema.Prepare(body.ToString(SaveOptions.DisableFormatting), dataType: "local:SyntaxModel", extraSource: Models);
    }
}
