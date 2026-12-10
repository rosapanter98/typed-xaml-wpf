using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Build.Tasks;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.Native.WPF.Compiler;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeUnnamedLineMapperTests
{
    private static readonly CSharpParseOptions Options = new(LanguageVersion.CSharp14);

    [Theory]
    [InlineData("Button")]
    [InlineData("MenuItem")]
    public void ProvenUnnamedReceiver_MapsTheRealMissingHandlerError(string element)
    {
        var fixture = Fixture(element);
        var result = Map(fixture);
        Assert.Equal(1, result.MappedHookups);
        Assert.Equal(fixture.Code, NativeCSharpLineEdits.Restore(result.Text, out _));
        Assert.Equal(Tokens(fixture.Code), Tokens(result.Text));
        Assert.Equal(SourceText.From(fixture.Code).Lines.Count, SourceText.From(result.Text).Lines.Count);
        var before = Error(fixture, fixture.Code, "CS1061");
        var after = Error(fixture, result.Text, "CS1061");
        Assert.Equal(before.GetMessage(), after.GetMessage());
        Assert.Equal(fixture.Page.PreparedPath, before.Location.GetMappedLineSpan().Path);
        var expected = SourceText.From(fixture.Page.OriginalText).Lines.GetLinePosition(
            fixture.Page.OriginalText.IndexOf("MissingHandler", StringComparison.Ordinal));
        Assert.Equal(fixture.Page.OriginalPath, after.Location.GetMappedLineSpan().Path);
        Assert.Equal(expected, after.Location.GetMappedLineSpan().StartLinePosition);
    }

    [Fact]
    public void UnnamedMenuItem_WrongSignatureMapsToTheWholeAuthoredEventAttribute()
    {
        var fixture = Fixture("MenuItem", "OnAction", "namespace NativePrepareFixture { public partial class View { private void OnAction(object sender) { } } }");
        var result = Map(fixture);
        Assert.Equal(1, result.MappedHookups);
        var before = Error(fixture, fixture.Code, "CS0123");
        var after = Error(fixture, result.Text, "CS0123");
        Assert.Equal(before.GetMessage(), after.GetMessage());
        Assert.Equal(fixture.Page.OriginalPath, after.Location.GetMappedLineSpan().Path);
        var expected = SourceText.From(fixture.Page.OriginalText).Lines.GetLinePosition(
            fixture.Page.OriginalText.IndexOf("Click=", StringComparison.Ordinal));
        Assert.Equal(expected, after.Location.GetMappedLineSpan().StartLinePosition);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WideAttributeWhitespace_DoesNotProjectAConstructorErrorIntoTheGap(bool named)
    {
        var fixture = Fixture("MenuItem", "OnAction", "namespace NativePrepareFixture { public partial class View { private void OnAction(object sender) { } } }", originalGap: 60, named: named);
        var result = Map(fixture);
        var before = Error(fixture, fixture.Code, "CS0123");
        var after = Error(fixture, result.Text, "CS0123");
        Assert.Equal(before.GetMessage(), after.GetMessage());
        var actual = after.Location.GetMappedLineSpan();
        if (actual.Path == fixture.Page.OriginalPath)
        {
            var expected = SourceText.From(fixture.Page.OriginalText).Lines.GetLinePosition(
                fixture.Page.OriginalText.IndexOf("Click", StringComparison.Ordinal));
            Assert.Equal(expected, actual.StartLinePosition);
        }
        else Assert.Equal(before.Location.GetMappedLineSpan(), actual);
        Assert.Equal(fixture.Code, NativeCSharpLineEdits.Restore(result.Text, out _));
        Assert.Equal(Tokens(fixture.Code), Tokens(result.Text));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("cast")]
    [InlineData("event")]
    [InlineData("point")]
    [InlineData("duplicate")]
    public void MissingMismatchedOrAmbiguousReceiverProof_KeepsStockDirectives(string change)
    {
        var fixture = Fixture();
        var proof = XElement.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(fixture.Page.CSharpEventProof)));
        var receiver = Assert.Single(proof.Elements("Receiver"));
        switch (change)
        {
            case "missing": receiver.Remove(); break;
            case "cast": receiver.SetAttributeValue("CastType", "System.Windows.Controls.MenuItem"); break;
            case "event": receiver.SetAttributeValue("EventName", "Loaded"); break;
            case "point": receiver.SetAttributeValue("OriginalColumn", 1); break;
            case "duplicate": proof.Add(new XElement(receiver)); break;
        }
        var page = fixture.Page with { CSharpEventProof = Convert.ToBase64String(Encoding.UTF8.GetBytes(proof.ToString(SaveOptions.DisableFormatting))) };
        var result = Map(fixture with { Page = page });
        Assert.Equal(0, result.MappedHookups);
        Assert.Equal(Directives(fixture.Code), Directives(result.Text));
        Assert.Equal(fixture.Code, NativeCSharpLineEdits.Restore(result.Text, out _));
    }

    [Fact]
    public void TwoMatchingUnnamedAttributesOnOnePreparedLine_DoNotBorrowAnOrigin()
    {
        var fixture = Fixture(duplicate: true);
        var result = Map(fixture);
        Assert.Equal(0, result.MappedHookups);
        Assert.Equal(Directives(fixture.Code), Directives(result.Text));
        Assert.Equal(fixture.Code, NativeCSharpLineEdits.Restore(result.Text, out _));
    }

    [Theory]
    [InlineData("different-parameter")]
    [InlineData("member-target")]
    [InlineData("nested-callback")]
    public void AReceiverThatIsNotTheConnectObjectParameter_KeepsStockLocations(string change)
    {
        var fixture = Fixture();
        var code = fixture.Code;
        if (change == "different-parameter") code = code.Replace("(target)).Click", "(other)).Click", StringComparison.Ordinal);
        else if (change == "member-target") code = code.Replace("(target)).Click", "(this.Content)).Click", StringComparison.Ordinal);
        else
        {
            var start = code.IndexOf("            #line ", StringComparison.Ordinal);
            var end = code.IndexOf("            return;", start, StringComparison.Ordinal);
            var body = code.Substring(start, end - start);
            code = code.Substring(0, start) + "            void Nested(object target) {\n" + body + "            }\n            Nested(target);\n" + code.Substring(end);
        }
        Assert.NotEqual(fixture.Code, code);
        var result = Map(fixture with { Code = code });
        Assert.Equal(0, result.MappedHookups);
        Assert.Equal(Directives(code), Directives(result.Text));
        Assert.Equal(code, NativeCSharpLineEdits.Restore(result.Text, out _));
    }

    private static NativeCSharpLineMappingResult Map(Data fixture) => NativeCSharpLineMapper.Map(fixture.GeneratedPath,
        fixture.Code, new[] { fixture.Page }, NativeCSharpLineEdits.ComputeIdentity(fixture.Page.OriginalByteSHA256, fixture.Code), Options);

    private static Diagnostic Error(Data fixture, string code, string id) => Assert.Single(fixture.Compilation
        .AddSyntaxTrees(CSharpSyntaxTree.ParseText(code, Options, fixture.GeneratedPath)).GetDiagnostics()
        .Where(diagnostic => diagnostic.Id == id));

    private static string[] Tokens(string code) => CSharpSyntaxTree.ParseText(code, Options).GetRoot().DescendantTokens()
        .Select(token => token.RawKind + ":" + token.Text).ToArray();

    private static string[] Directives(string code) => CSharpSyntaxTree.ParseText(code, Options).GetRoot()
        .DescendantTrivia(descendIntoTrivia: true).Select(trivia => trivia.GetStructure())
        .OfType<DirectiveTriviaSyntax>().Select(directive => directive.ToString()).ToArray();

    private static Data Fixture(string element = "Button", string handler = "MissingHandler", string extraSource = "", bool duplicate = false, int originalGap = 0, bool named = false)
    {
        var child = "<" + element + (named ? " x:Name=\"Action\"" : "") + " Click=\"" + handler + "\" />";
        child = child.Replace("Click=", "Click" + new string(' ', originalGap) + "=", StringComparison.Ordinal);
        var body = "<StackPanel>\n" + child + (duplicate ? child : "") + "\n</StackPanel>";
        var schema = NativeTestSchema.Prepare(body, dataType: null, extraSource: extraSource);
        var fixtureRoot = Path.GetFullPath("native-unnamed-lines-unit");
        var originalPath = Path.Combine(fixtureRoot, "Views", "View.xaml");
        var intermediate = Path.Combine(fixtureRoot, "obj");
        const string basename = "view_BBBBBBBBBBBBBBBBBBBBBBBB";
        var input = new XamlFileInput(originalPath, originalPath, "Page", schema.Input.Text);
        var prepared = new WpfNativeBindingCompiler().Prepare(input, schema.Compilation, schema.Options, TestContext.Current.CancellationToken);
        Assert.True(prepared.Success, string.Join(Environment.NewLine, prepared.Diagnostics));
        Assert.NotEmpty(prepared.EventReceivers);
        var proof = NativeCSharpEventProof.Create(schema.Compilation, "NativePrepareFixture.View", "NativePrepareFixture",
            TestContext.Current.CancellationToken, prepared.EventReceivers);
        Assert.Equal(duplicate ? 2 : 1, XElement.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(proof))).Elements("Receiver").Count());
        var preparedPath = Path.Combine(intermediate, "wxsg", "native-content", "objects", "AAAAAAAAAAAAAAAAAAAAAAAA", "prepared", basename + ".xaml");
        var page = new NativeCSharpMappingPage(originalPath, input.Text, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input.Text))),
            preparedPath, prepared.PreparedXaml, prepared.SourceMap, proof);
        var checksum = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(prepared.PreparedXaml)));
        var lines = new List<string> { "#pragma checksum \"" + preparedPath + "\" \"{ff1816ec-aa5e-4d10-87f7-6f4963833460}\" \"" + checksum + "\"", "// <auto-generated>", "// </auto-generated>", "" };
        lines.AddRange(NativeCSharpEventProof.GetUsingNames("NativePrepareFixture").Select(name => "using " + name + ";"));
        lines.AddRange(new[] { "namespace NativePrepareFixture {", "public partial class View : System.Windows.Controls.UserControl, System.Windows.Markup.IComponentConnector {" });
        if (named) lines.Add("internal System.Windows.Controls." + element + " Action;");
        lines.AddRange(new[] {
            "[System.CodeDom.Compiler.GeneratedCodeAttribute(\"PresentationBuildTasks\", \"10.0.15.0\")] public void InitializeComponent() { }",
            "[System.CodeDom.Compiler.GeneratedCodeAttribute(\"PresentationBuildTasks\", \"10.0.15.0\")] void System.Windows.Markup.IComponentConnector.Connect(int connectionId, object target) {",
            "switch (connectionId) {" });
        var number = 0;
        foreach (var attribute in XDocument.Parse(prepared.PreparedXaml, LoadOptions.SetLineInfo).Descendants().Attributes("Click"))
        {
            lines.Add("case " + (++number) + ":");
            lines.Add("            #line " + ((IXmlLineInfo)attribute).LineNumber + " \"" + preparedPath + "\"");
            var receiver = named ? "this.Action" : "((System.Windows.Controls." + attribute.Parent!.Name.LocalName + ")(target))";
            lines.Add("            " + receiver + ".Click += new System.Windows.RoutedEventHandler(this." + attribute.Value + ");");
            lines.AddRange(new[] { "", "            #line default", "            #line hidden", "            return;" });
        }
        lines.AddRange(new[] { "}", "}", "}", "}", "" });
        return new Data(page, Path.Combine(intermediate, basename + ".g.cs"), string.Join("\n", lines), schema.Compilation);
    }

    private sealed record Data(NativeCSharpMappingPage Page, string GeneratedPath, string Code, CSharpCompilation Compilation);
}
