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
using XamlToCSharpGenerator.Native.WPF.Compiler;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeCSharpLineMapperTests
{
    private static readonly CSharpParseOptions Options = new(LanguageVersion.CSharp14);

    [Fact]
    public void CSharp9ParseOptions_KeepEnhancedLineMappingSyntaxValid()
    {
        var fixture = Fixture();
        var options = new CSharpParseOptions(LanguageVersion.CSharp9);
        var mapped = NativeCSharpLineMapper.Map(fixture.GeneratedPath, fixture.Code,
            new[] { fixture.Page }, Identity(fixture), options);
        Assert.Equal(1, mapped.MappedHookups);
        var tree = CSharpSyntaxTree.ParseText(mapped.Text, options, fixture.GeneratedPath);
        Assert.DoesNotContain(tree.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Contains("#line (", mapped.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    public void NamedHook_ChangesOnlyMetadataAndRestoresExactPhysicalText(string ending)
    {
        var fixture = Fixture(ending: ending);
        var mapped = Map(fixture);
        Assert.Equal(1, mapped.MappedHookups);
        Assert.NotEqual(fixture.Code, mapped.Text);
        Assert.Equal(fixture.Code, NativeCSharpLineEdits.Restore(mapped.Text, out var identity));
        Assert.Equal(Identity(fixture), identity);
        Assert.Equal(SourceText.From(fixture.Code).Lines.Count, SourceText.From(mapped.Text).Lines.Count);
        Assert.Equal(Tokens(fixture.Code), Tokens(mapped.Text));
        Assert.Equal(mapped.Text, NativeCSharpLineMapper.Map(fixture.GeneratedPath, mapped.Text, new[] { fixture.Page }, Identity(fixture), Options).Text);
        var originalChecksum = CSharpSyntaxTree.ParseText(mapped.Text, Options).GetRoot().DescendantTrivia(descendIntoTrivia: true)
            .Select(trivia => trivia.GetStructure()).OfType<PragmaChecksumDirectiveTriviaSyntax>()
            .Single(checksum => checksum.File.ValueText == fixture.Page.OriginalPath);
        Assert.Equal("{8829d00f-11b8-4213-878b-770e8597ac16}", originalChecksum.Guid.ValueText);
        Assert.Equal(fixture.Page.OriginalByteSHA256, originalChecksum.Bytes.ValueText);
        Assert.Contains(fixture.PreparedChecksum, mapped.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MissingHandler", "CS1061", false, false)]
    [InlineData("OnAction", "CS0123", true, false)]
    [InlineData("MissingHandler", "CS1061", false, true)]
    [InlineData("OnAction", "CS0123", true, true)]
    public void CSharpCompiler_OwnsTheErrorAndUsesTheProvenEnhancedSpan(string handler, string code, bool wrongSignature, bool sdkHelper)
    {
        var fixture = Fixture(handler: handler);
        if (sdkHelper) fixture = WithSdkCreateDelegate(fixture);
        var mapped = Map(fixture);
        Assert.Equal(1, mapped.MappedHookups);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path)).ToArray();
        var user = wrongSignature ? "namespace Probe { public partial class View { private void OnAction(object sender) {} } }" : "";
        var compilation = CSharpCompilation.Create("CSharpLineFixture", new[]
        {
            CSharpSyntaxTree.ParseText(mapped.Text, Options, fixture.GeneratedPath),
            CSharpSyntaxTree.ParseText(user, Options)
        }, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var diagnostic = Assert.Single(compilation.GetDiagnostics().Where(item => item.Id == code));
        var span = diagnostic.Location.GetMappedLineSpan();
        Assert.Equal(fixture.Page.OriginalPath, span.Path);
        var name = fixture.Page.OriginalText.IndexOf("Click", StringComparison.Ordinal);
        var value = fixture.Page.OriginalText.IndexOf(handler, StringComparison.Ordinal);
        var namePoint = Point(fixture.Page.OriginalText, name);
        var valuePoint = Point(fixture.Page.OriginalText, value);
        Assert.Equal(namePoint.Line - 1, span.StartLinePosition.Line);
        Assert.Equal((wrongSignature ? namePoint.Column : valuePoint.Column) - 1, span.StartLinePosition.Character);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void SdkCreateDelegate_WithProvenHook_MapsOnlyMetadataAndRestoresExactText(string ending)
    {
        var fixture = WithSdkCreateDelegate(Fixture(ending: ending));
        var mapped = Map(fixture);
        Assert.Equal(1, mapped.MappedHookups);
        Assert.Equal(fixture.Code, NativeCSharpLineEdits.Restore(mapped.Text, out var identity));
        Assert.Equal(Identity(fixture), identity);
        Assert.Equal(Tokens(fixture.Code), Tokens(mapped.Text));
        Assert.Equal(SourceText.From(fixture.Code).Lines.Count, SourceText.From(mapped.Text).Lines.Count);
        Assert.Equal(mapped.Text, NativeCSharpLineMapper.Map(fixture.GeneratedPath, mapped.Text,
            new[] { fixture.Page }, Identity(fixture), Options).Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ServicingSdk16_WithProvenHook_MapsAndRestoresExactText(bool sdkHelper)
    {
        var fixture = Fixture();
        if (sdkHelper) fixture = WithSdkCreateDelegate(fixture);
        fixture = fixture with { Code = fixture.Code.Replace("10.0.15.0", "10.0.16.0", StringComparison.Ordinal) };

        var mapped = Map(fixture);

        Assert.Equal(1, mapped.MappedHookups);
        Assert.Equal(Tokens(fixture.Code), Tokens(mapped.Text));
        Assert.Equal(fixture.Code, NativeCSharpLineEdits.Restore(mapped.Text, out var identity));
        Assert.Equal(Identity(fixture), identity);
    }

    [Fact]
    public void MixedSdkStamps_KeepExactStockTextWithoutACache()
    {
        var fixture = WithSdkCreateDelegate(Fixture());
        const string original = "10.0.15.0";
        var lastStamp = fixture.Code.LastIndexOf(original, StringComparison.Ordinal);
        Assert.True(lastStamp >= 0);
        fixture = fixture with { Code = fixture.Code.Remove(lastStamp, original.Length).Insert(lastStamp, "10.0.16.0") };

        var mapped = Map(fixture);

        Assert.Equal(0, mapped.MappedHookups);
        Assert.Equal(fixture.Code, mapped.Text);
    }

    [Theory]
    [InlineData("missing-page")]
    [InlineData("imports")]
    public void SdkCreateDelegate_WithoutMatchingContext_CachesOnlyAReversibleComment(string change)
    {
        var fixture = WithSdkCreateDelegate(Fixture());
        var pages = new[] { fixture.Page };
        if (change == "missing-page") pages = Array.Empty<NativeCSharpMappingPage>();
        else fixture = fixture with { Code = fixture.Code.Replace("using System;",
            "using System.Linq;\r\nusing System;", StringComparison.Ordinal) };
        var mapped = NativeCSharpLineMapper.Map(fixture.GeneratedPath, fixture.Code, pages, Identity(fixture), Options);
        Assert.Equal(0, mapped.MappedHookups);
        Assert.Contains(NativeCSharpLineEdits.StampMarker, mapped.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(NativeCSharpLineEdits.LineMarker, mapped.Text, StringComparison.Ordinal);
        Assert.Equal(fixture.Code, NativeCSharpLineEdits.Restore(mapped.Text, out var identity));
        Assert.Equal(Identity(fixture), identity);
        Assert.Equal(Tokens(fixture.Code), Tokens(mapped.Text));
        Assert.Equal(SourceText.From(fixture.Code).Lines.Count, SourceText.From(mapped.Text).Lines.Count);
        Assert.Equal(mapped.Text, NativeCSharpLineMapper.Map(fixture.GeneratedPath, mapped.Text, pages, Identity(fixture), Options).Text);
        var before = CompilerError(fixture, fixture.Code, "CS1061");
        var after = CompilerError(fixture, mapped.Text, "CS1061");
        Assert.Equal(before.GetMessage(), after.GetMessage());
        Assert.Equal(before.Location.GetMappedLineSpan(), after.Location.GetMappedLineSpan());
        Assert.Equal(before.Location.GetLineSpan(), after.Location.GetLineSpan());
        Assert.Equal(fixture.Page.PreparedPath, after.Location.GetMappedLineSpan().Path);
    }

    [Theory]
    [InlineData("return-type")]
    [InlineData("visibility")]
    [InlineData("static")]
    [InlineData("generic")]
    [InlineData("default")]
    [InlineData("ref")]
    [InlineData("extra-statement")]
    [InlineData("wrong-call")]
    [InlineData("wrong-argument")]
    [InlineData("unknown-method")]
    [InlineData("extra-attribute")]
    [InlineData("duplicate-helper")]
    [InlineData("aliased-using")]
    public void NearMissDelegateHelpersOrUnknownLayouts_KeepExactStockTextWithoutACache(string change)
    {
        var original = WithSdkCreateDelegate(Fixture());
        var helper = change switch
        {
            "return-type" => SdkCreateDelegate.Replace("internal System.Delegate", "internal object", StringComparison.Ordinal),
            "visibility" => SdkCreateDelegate.Replace("internal System.Delegate", "public System.Delegate", StringComparison.Ordinal),
            "static" => SdkCreateDelegate.Replace("internal System.Delegate", "internal static System.Delegate", StringComparison.Ordinal),
            "generic" => SdkCreateDelegate.Replace("_CreateDelegate(", "_CreateDelegate<T>(", StringComparison.Ordinal),
            "default" => SdkCreateDelegate.Replace("string handler)", "string handler = null)", StringComparison.Ordinal),
            "ref" => SdkCreateDelegate.Replace("System.Type delegateType", "ref System.Type delegateType", StringComparison.Ordinal),
            "extra-statement" => SdkCreateDelegate.Replace("return System.Delegate", "System.GC.KeepAlive(handler); return System.Delegate", StringComparison.Ordinal),
            "wrong-call" => SdkCreateDelegate.Replace("System.Delegate.CreateDelegate(", "System.Delegate.Remove(", StringComparison.Ordinal),
            "wrong-argument" => SdkCreateDelegate.Replace("delegateType, this, handler", "delegateType, null, handler", StringComparison.Ordinal),
            "unknown-method" => SdkCreateDelegate.Replace("_CreateDelegate(", "CreateSomethingElse(", StringComparison.Ordinal),
            "extra-attribute" => "[System.Obsolete]\n" + SdkCreateDelegate,
            "duplicate-helper" => SdkCreateDelegate + "\n" + SdkCreateDelegate,
            "aliased-using" => SdkCreateDelegate,
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        var fixture = WithSdkCreateDelegate(Fixture(), helper);
        if (change == "aliased-using")
            fixture = fixture with { Code = fixture.Code.Replace("using System;",
                "using OtherDelegate = System.Delegate;\r\nusing System;", StringComparison.Ordinal) };
        Assert.NotEqual(original.Code, fixture.Code);
        var result = Map(fixture);
        Assert.Equal(0, result.MappedHookups);
        Assert.Equal(fixture.Code, result.Text);
    }

    [Fact]
    public void RootThisHook_UsesTheRootEventAttribute()
    {
        var fixture = Fixture(rootEvent: true);
        Assert.Equal(1, Map(fixture).MappedHookups);
    }

    [Fact]
    public void ChangedAuthoredAttributeCoordinates_WithIdenticalPreparedBytesReplacesTheOldProjection()
    {
        var first = Fixture();
        var moved = Fixture(extraAttributeLine: true);
        Assert.Equal(first.Page.PreparedText, moved.Page.PreparedText);
        Assert.Equal(first.Code, moved.Code);
        Assert.NotEqual(first.Page.SourceMap, moved.Page.SourceMap);
        var before = Map(first);
        var after = NativeCSharpLineMapper.Map(moved.GeneratedPath, before.Text, new[] { moved.Page }, Identity(moved), Options);
        Assert.Equal(1, after.MappedHookups);
        Assert.NotEqual(before.Text, after.Text);
        Assert.Equal(moved.Code, NativeCSharpLineEdits.Restore(after.Text, out var identity));
        Assert.Equal(Identity(moved), identity);
        var handler = CSharpSyntaxTree.ParseText(after.Text, Options, moved.GeneratedPath).GetRoot().DescendantNodes()
            .OfType<MemberAccessExpressionSyntax>().Single(node => node.Name.Identifier.ValueText == "MissingHandler").Name;
        var actual = handler.SyntaxTree.GetMappedLineSpan(handler.Span).StartLinePosition;
        Assert.Equal(Point(moved.Page.OriginalText, moved.Page.OriginalText.IndexOf("MissingHandler", StringComparison.Ordinal)).Line - 1, actual.Line);
    }

    [Fact]
    public void OriginalChecksum_UsesCallerVerifiedRawBytesIncludingBom()
    {
        var fixture = Fixture();
        var bytes = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(fixture.Page.OriginalText)).ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        Assert.NotEqual(hash, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fixture.Page.OriginalText))));
        var page = fixture.Page with { OriginalByteSHA256 = hash };
        var mapped = NativeCSharpLineMapper.Map(fixture.GeneratedPath, fixture.Code, new[] { page }, Identity(fixture), Options);
        Assert.Equal(1, mapped.MappedHookups);
        Assert.Contains("\"" + hash + "\"", mapped.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("delegate")]
    [InlineData("sdk")]
    [InlineData("imports")]
    [InlineData("receiver")]
    [InlineData("escaped")]
    [InlineData("proof")]
    [InlineData("checksum")]
    [InlineData("shared-region")]
    public void UnknownOrUnprovenShapes_KeepStockLocations(string change)
    {
        var fixture = Fixture();
        var code = fixture.Code;
        var page = fixture.Page;
        switch (change)
        {
            case "delegate": code = code.Replace("new System.Windows.RoutedEventHandler", "new System.EventHandler", StringComparison.Ordinal); break;
            case "sdk": code = code.Replace("10.0.15.0", "99.0.0.0", StringComparison.Ordinal); break;
            case "imports": code = code.Replace("using System;", "using static System.Math;", StringComparison.Ordinal); break;
            case "receiver": code = code.Replace("this.Action.Click", "((System.Windows.Controls.Button)target).Click", StringComparison.Ordinal); break;
            case "escaped": code = code.Replace("this.MissingHandler", "this.@MissingHandler", StringComparison.Ordinal); break;
            case "proof": page = page with { CSharpEventProof = string.Empty }; break;
            case "checksum": code = code.Replace(fixture.PreparedDigest, new string('0', 40), StringComparison.Ordinal); break;
            case "shared-region": code = code.Replace(fixture.Statement, fixture.Statement + "\n            this.Action.Click += new System.Windows.RoutedEventHandler(this.MissingHandler);", StringComparison.Ordinal); break;
        }
        var result = NativeCSharpLineMapper.Map(fixture.GeneratedPath, code, new[] { page }, Identity(fixture), Options);
        Assert.Equal(0, result.MappedHookups);
        Assert.DoesNotContain(NativeCSharpLineEdits.LineMarker, result.Text, StringComparison.Ordinal);
        Assert.Equal(code, NativeCSharpLineEdits.Restore(result.Text, out _));
        if (change == "sdk") Assert.Equal(code, result.Text);
        else Assert.Contains(NativeCSharpLineEdits.StampMarker, result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AmbiguousNamedTargetOrPage_DoesNotBorrowAnotherOrigin()
    {
        var fixture = Fixture(duplicateTarget: true);
        var duplicate = Map(fixture);
        Assert.Equal(0, duplicate.MappedHookups);
        Assert.DoesNotContain(NativeCSharpLineEdits.LineMarker, duplicate.Text, StringComparison.Ordinal);
        Assert.Equal(fixture.Code, NativeCSharpLineEdits.Restore(duplicate.Text, out _));
        var normal = Fixture();
        var ambiguous = NativeCSharpLineMapper.Map(normal.GeneratedPath, normal.Code, new[] { normal.Page, normal.Page }, Identity(normal), Options);
        Assert.Equal(0, ambiguous.MappedHookups);
        Assert.DoesNotContain(NativeCSharpLineEdits.LineMarker, ambiguous.Text, StringComparison.Ordinal);
        Assert.Equal(normal.Code, NativeCSharpLineEdits.Restore(ambiguous.Text, out _));
    }

    [Fact]
    public void TwoHooksOnOnePhysicalLine_DoNotShareOneEnhancedDirective()
    {
        var fixture = Fixture();
        var code = fixture.Code.Replace(fixture.Statement, fixture.Statement + " " + fixture.Statement.TrimStart(), StringComparison.Ordinal);
        var result = NativeCSharpLineMapper.Map(fixture.GeneratedPath, code, new[] { fixture.Page }, Identity(fixture), Options);
        Assert.Equal(0, result.MappedHookups);
        Assert.DoesNotContain(NativeCSharpLineEdits.LineMarker, result.Text, StringComparison.Ordinal);
        Assert.Equal(code, NativeCSharpLineEdits.Restore(result.Text, out _));
    }

    [Theory]
    [InlineData("entity")]
    [InlineData("split-name-value")]
    [InlineData("large-original-gap")]
    public void UnprovenOrNonlinearOriginalAttribute_KeepsStockDirectives(string change)
    {
        var fixture = Fixture(originalChange: change);
        var result = Map(fixture);
        Assert.Equal(0, result.MappedHookups);
        Assert.DoesNotContain(NativeCSharpLineEdits.LineMarker, result.Text, StringComparison.Ordinal);
        Assert.Equal(fixture.Code, NativeCSharpLineEdits.Restore(result.Text, out _));
    }

    [Fact]
    public void StaleSourceMap_RestoresOldDirectivesAndCachesOnlyAComment()
    {
        var fixture = Fixture();
        var mapped = Map(fixture);
        var stale = fixture.Page with { OriginalText = fixture.Page.OriginalText + " " };
        var result = NativeCSharpLineMapper.Map(fixture.GeneratedPath, mapped.Text, new[] { stale }, Identity(fixture), Options);
        Assert.Equal(0, result.MappedHookups);
        Assert.DoesNotContain(NativeCSharpLineEdits.LineMarker, result.Text, StringComparison.Ordinal);
        Assert.Equal(fixture.Code, NativeCSharpLineEdits.Restore(result.Text, out _));
        Assert.Contains(fixture.PreparedChecksum, result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void NoHookKnownFile_CarriesOnlyAReversibleNoopStamp()
    {
        var fixture = Fixture();
        var code = fixture.Code.Replace(fixture.Statement, string.Empty, StringComparison.Ordinal);
        var result = NativeCSharpLineMapper.Map(fixture.GeneratedPath, code, new[] { fixture.Page }, Identity(fixture), Options);
        Assert.Equal(0, result.MappedHookups);
        Assert.Contains(NativeCSharpLineEdits.StampMarker, result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(NativeCSharpLineEdits.LineMarker, result.Text, StringComparison.Ordinal);
        Assert.Equal(code, NativeCSharpLineEdits.Restore(result.Text, out _));
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    public void KnownUnnamedHook_CachesOnlyACommentAndRestoresExactStockText(string ending)
    {
        var fixture = Fixture(ending: ending);
        var code = fixture.Code.Replace("this.Action.Click", "((System.Windows.Controls.Button)target).Click", StringComparison.Ordinal);
        var result = NativeCSharpLineMapper.Map(fixture.GeneratedPath, code, new[] { fixture.Page }, Identity(fixture), Options);
        Assert.Equal(0, result.MappedHookups);
        Assert.Contains(NativeCSharpLineEdits.StampMarker, result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(NativeCSharpLineEdits.LineMarker, result.Text, StringComparison.Ordinal);
        Assert.Equal(code, NativeCSharpLineEdits.Restore(result.Text, out var identity));
        Assert.Equal(Identity(fixture), identity);
        Assert.Equal(Tokens(code), Tokens(result.Text));
        Assert.Equal(SourceText.From(code).Lines.Count, SourceText.From(result.Text).Lines.Count);
        Assert.Equal(result.Text, NativeCSharpLineMapper.Map(fixture.GeneratedPath, result.Text, new[] { fixture.Page }, Identity(fixture), Options).Text);
    }

    [Fact]
    public void UnnamedHookCache_KeepsTheRealCompilerErrorAndItsStockLocation()
    {
        var fixture = Fixture();
        var code = fixture.Code.Replace("this.Action.Click", "((System.Windows.Controls.Button)target).Click", StringComparison.Ordinal);
        var result = NativeCSharpLineMapper.Map(fixture.GeneratedPath, code, new[] { fixture.Page }, Identity(fixture), Options);
        Assert.Contains(NativeCSharpLineEdits.StampMarker, result.Text, StringComparison.Ordinal);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path)).ToArray();
        Diagnostic Error(string text) => Assert.Single(CSharpCompilation.Create("UnmappedHook",
            new[] { CSharpSyntaxTree.ParseText(text, Options, fixture.GeneratedPath) }, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).GetDiagnostics().Where(d => d.Id == "CS1061"));
        var before = Error(code);
        var after = Error(result.Text);
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(before.GetMessage(), after.GetMessage());
        Assert.Equal(before.Location.GetMappedLineSpan(), after.Location.GetMappedLineSpan());
        Assert.Equal(before.Location.GetLineSpan(), after.Location.GetLineSpan());
        Assert.Equal(fixture.Page.PreparedPath, after.Location.GetMappedLineSpan().Path);
    }

    [Theory]
    [InlineData("const string S = \"// WXSG-CSHARP-STAMP:1:value\";")]
    [InlineData("const string S = \"// WXSG-CSHARP-LINE:2:value\";")]
    [InlineData("// ordinary comment mentioning // WXSG-CSHARP-STAMP:1:value")]
    [InlineData("// ordinary comment mentioning // WXSG-CSHARP-LINE:1:value")]
    public void MarkerTextInsideOrdinaryCodeOrComments_IsNotOwned(string line)
    {
        var text = "// header\r\n\r\nclass Factory {\r\n" + line + "\r\n}\r\n";
        Assert.Equal(text, NativeCSharpLineEdits.Restore(text, out var identity));
        Assert.Null(identity);
    }

    [Theory]
    [InlineData("Console.WriteLine(1);")]
    [InlineData("\n#line 1 \"source.xaml\"")]
    [InlineData("/* a comment */")]
    public void MarkerCannotRestoreExecutableOrMultilineContent(string forgedOriginal)
    {
        var fixture = Fixture();
        var mapped = Map(fixture).Text;
        var start = mapped.IndexOf(NativeCSharpLineEdits.LineMarker, StringComparison.Ordinal) + NativeCSharpLineEdits.LineMarker.Length;
        var end = mapped.IndexOfAny(new[] { '\r', '\n' }, start);
        var forged = mapped.Substring(0, start) + Convert.ToBase64String(Encoding.UTF8.GetBytes(forgedOriginal)) + mapped.Substring(end);
        Assert.Throws<InvalidDataException>(() => NativeCSharpLineEdits.Restore(forged, out _));
    }

    [Fact]
    public void UnknownOwnedMarkerVersionOrNonblankStampOriginal_IsRejected()
    {
        var mapped = Map(Fixture()).Text;
        Assert.Throws<InvalidDataException>(() => NativeCSharpLineEdits.Restore(mapped.Replace("WXSG-CSHARP-LINE:1:", "WXSG-CSHARP-LINE:2:", StringComparison.Ordinal), out _));
        var marker = mapped.IndexOf(NativeCSharpLineEdits.StampMarker, StringComparison.Ordinal) + NativeCSharpLineEdits.StampMarker.Length + 65;
        var end = mapped.IndexOfAny(new[] { '\r', '\n' }, marker);
        var forged = mapped.Substring(0, marker) + Convert.ToBase64String(Encoding.UTF8.GetBytes("return;")) + mapped.Substring(end);
        Assert.Throws<InvalidDataException>(() => NativeCSharpLineEdits.Restore(forged, out _));
    }

    // Captured WPF SDK helper for a generated page containing local control types.
    private const string SdkCreateDelegate = """
        [System.Diagnostics.DebuggerNonUserCodeAttribute()]
        [System.CodeDom.Compiler.GeneratedCodeAttribute("PresentationBuildTasks", "10.0.15.0")]
        [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute("Microsoft.Performance", "CA1811:AvoidUncalledPrivateCode")]
        internal System.Delegate _CreateDelegate(System.Type delegateType, string handler) {
            return System.Delegate.CreateDelegate(delegateType, this, handler);
        }
        """;

    private static Data WithSdkCreateDelegate(Data fixture, string helper = SdkCreateDelegate)
    {
        var ending = fixture.Code.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var anchor = "[System.CodeDom.Compiler.GeneratedCodeAttribute(\"PresentationBuildTasks\", \"10.0.15.0\")]"
            + ending + "void System.Windows.Markup.IComponentConnector.Connect";
        Assert.Contains(anchor, fixture.Code, StringComparison.Ordinal);
        return fixture with { Code = fixture.Code.Replace(anchor,
            helper.ReplaceLineEndings(ending) + ending + anchor, StringComparison.Ordinal) };
    }

    private static Diagnostic CompilerError(Data fixture, string code, string id)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        return Assert.Single(CSharpCompilation.Create("DelegateHelperError",
            new[] { CSharpSyntaxTree.ParseText(code, Options, fixture.GeneratedPath) }, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).GetDiagnostics().Where(item => item.Id == id));
    }

    private static NativeCSharpLineMappingResult Map(Data fixture) => NativeCSharpLineMapper.Map(fixture.GeneratedPath, fixture.Code,
        new[] { fixture.Page }, Identity(fixture), Options);
    private static string Identity(Data fixture) => NativeCSharpLineEdits.ComputeIdentity(fixture.Page.OriginalByteSHA256, fixture.Code);
    private static string[] Tokens(string code) => CSharpSyntaxTree.ParseText(code, Options).GetRoot().DescendantTokens()
        .Select(token => token.RawKind + ":" + token.Text).ToArray();

    private static Data Fixture(string ending = "\r\n", string handler = "MissingHandler", bool rootEvent = false,
        bool extraAttributeLine = false, bool duplicateTarget = false, string originalChange = "")
    {
        var fixtureRoot = Path.GetFullPath("native-csharp-lines-unit");
        var originalPath = Path.Combine(fixtureRoot, "Views", "View.xaml");
        var intermediate = Path.Combine(fixtureRoot, "obj");
        const string basename = "view_BBBBBBBBBBBBBBBBBBBBBBBB";
        var preparedPath = Path.Combine(intermediate, "wxsg", "native-content", "objects", "AAAAAAAAAAAAAAAAAAAAAAAA", "prepared", basename + ".xaml");
        var original = "<UserControl xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" x:Class=\"Probe.View\""
            + (rootEvent ? " Loaded=\"" + handler + "\"" : "") + ">\n    <Button x:Name=\"Action\"\n"
            + (extraAttributeLine ? "\n" : "") + "        Click=\"" + handler + "\" />\n"
            + (duplicateTarget ? "    <Button x:Name=\"Action\" Click=\"" + handler + "\" />\n" : "") + "</UserControl>";
        if (originalChange == "entity") original = original.Replace(handler, "Missing&#72;andler", StringComparison.Ordinal);
        if (originalChange == "split-name-value") original = original.Replace("Click=", "Click\n        =", StringComparison.Ordinal);
        if (originalChange == "large-original-gap") original = original.Replace("Click=", "Click" + new string(' ', 100) + "=", StringComparison.Ordinal);
        var document = XDocument.Parse(original, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
        var prepared = document.ToString(SaveOptions.DisableFormatting);
        var xmlRoot = XDocument.Parse(prepared, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace).Root!;
        var eventName = rootEvent ? "Loaded" : "Click";
        var attribute = rootEvent ? xmlRoot.Attribute(eventName)! : xmlRoot.Descendants().First().Attribute(eventName)!;
        var eventLine = ((IXmlLineInfo)attribute).LineNumber;
        var imports = NativeCSharpEventProof.GetUsingNames("Probe");
        var proof = Convert.ToBase64String(Encoding.UTF8.GetBytes(new XElement("NativeCSharpEventProof", new XAttribute("Version", "1"),
            new XAttribute("XClass", "Probe.View"), new XAttribute("RootNamespace", "Probe"),
            new XAttribute("UsingSHA256", NativeCSharpEventProof.GetUsingFingerprint(imports)),
            new XAttribute("DelegateType", "System.Windows.RoutedEventHandler")).ToString(SaveOptions.DisableFormatting)));
        var digest = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(prepared)));
        var checksum = "#pragma checksum \"" + preparedPath + "\" \"{ff1816ec-aa5e-4d10-87f7-6f4963833460}\" \"" + digest + "\"";
        var statement = "            " + (rootEvent ? "this.Loaded" : "this.Action.Click") + " += new System.Windows.RoutedEventHandler(this." + handler + ");";
        var code = string.Join(ending, new[] { checksum, "// <auto-generated>", "// </auto-generated>", "" }
            .Concat(imports.Select(name => "using " + name + ";")).Concat(new[]
            {
                "namespace Probe {", "public partial class View : System.Windows.Controls.UserControl, System.Windows.Markup.IComponentConnector {",
                "internal System.Windows.Controls.Button Action;",
                "[System.CodeDom.Compiler.GeneratedCodeAttribute(\"PresentationBuildTasks\", \"10.0.15.0\")]",
                "public void InitializeComponent() {}",
                "[System.CodeDom.Compiler.GeneratedCodeAttribute(\"PresentationBuildTasks\", \"10.0.15.0\")]",
                "void System.Windows.Markup.IComponentConnector.Connect(int connectionId, object target) {",
                "            #line " + eventLine + " \"" + preparedPath + "\"", statement, "", "            #line default", "            #line hidden",
                "}", "}", "}", ""
            }));
        var page = new NativeCSharpMappingPage(originalPath, original, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(original))),
            preparedPath, prepared, NativeXamlSourceMap.Create(originalPath, original, prepared, document), proof);
        return new Data(page, Path.Combine(intermediate, basename + ".g.cs"), code, statement, checksum, digest);
    }

    private static (int Line, int Column) Point(string text, int offset)
    {
        var point = SourceText.From(text).Lines.GetLinePosition(offset); return (point.Line + 1, point.Character + 1);
    }
    private sealed record Data(NativeCSharpMappingPage Page, string GeneratedPath, string Code, string Statement,
        string PreparedChecksum, string PreparedDigest);
}
