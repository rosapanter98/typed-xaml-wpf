using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Generator.WPF;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class ExpressionFormatSourceGenTests
{
    [Fact]
    public void Canonical_alias_and_named_code_emit_a_compilable_formatted_dependency_property_binding()
    {
        var result = Generate("<TextBlock Text=\"{e:Expression Code='Count + 1', StringFormat='{}{0:D4}'}\" />");
        var errors = result.Diagnostics.Concat(result.Output.GetDiagnostics(TestContext.Current.CancellationToken))
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
        Assert.NotEmpty(result.Run.GeneratedTrees);
        using var image = new MemoryStream();
        var emitted = result.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var generated = string.Join(Environment.NewLine, result.Run.GeneratedTrees.Select(tree => tree.GetText().ToString()));
        Assert.Contains("StringFormat = \"{0:D4}\"", generated, StringComparison.Ordinal);
        Assert.Contains("global::System.Windows.Controls.TextBlock.TextProperty", generated, StringComparison.Ordinal);
        Assert.Contains("new global::System.Windows.Data.MultiBinding", generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""StringFormat=\{0:D3\}""", "StringFormat = \"{0:D3}\"")]
    [InlineData("""FallbackValue=\{ready\}""", "FallbackValue = \"{ready}\"")]
    [InlineData("""FallbackValue=\{\}waiting""", "FallbackValue = \"{}waiting\"")]
    [InlineData("StringFormat={x:Null}", "StringFormat = null")]
    public void Escaped_expression_options_are_emitted_as_literals(string option, string expected)
    {
        var result = Generate("<TextBlock Text=\"{wx:Expression Count, " + option + "}\" />");
        Assert.Empty(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var generated = string.Join(Environment.NewLine, result.Run.GeneratedTrees.Select(tree => tree.GetText().ToString()));
        Assert.Contains(expected, generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{wx:Expression Count, StringFormat='a', StringFormat='b'}")]
    [InlineData("{wx:Expression Count, StringFormat={StaticResource Format}}")]
    public void Invalid_format_options_report_the_original_text_attribute(string value)
    {
        var result = Generate("<TextBlock Text=\"" + value + "\" />");
        var error = Assert.Single(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.Equal("WXSG0201", error.Id);
        var span = error.Location.GetLineSpan();
        Assert.Equal(NativeTestSchema.FilePath, span.Path);
        var lines = result.InputText.Split('\n');
        int line = Array.FindIndex(lines, text => text.Contains("Text=", StringComparison.Ordinal));
        Assert.Equal(line, span.StartLinePosition.Line);
        Assert.Equal(lines[line].IndexOf("Text=", StringComparison.Ordinal), span.StartLinePosition.Character);
    }

    [Fact]
    public void Keyword_string_empty_uses_the_shared_typed_expression_path_in_sourcegen()
    {
        var result = Generate("""
            <Border Visibility="{e:Expression 'Name == string.Empty ? Visibility.Collapsed : Visibility.Visible'}" />
            """);
        var errors = result.Diagnostics.Concat(result.Output.GetDiagnostics(TestContext.Current.CancellationToken))
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
        Assert.NotEmpty(result.Run.GeneratedTrees);
        using var image = new MemoryStream();
        var emitted = result.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
    }

    [Theory]
    [InlineData("{wx:Expression string.Empty}")]
    [InlineData("{wx:Expression 'Name == string.Missing'}")]
    [InlineData("{wx:Expression 'string.IsNullOrEmpty(Name)'}")]
    [InlineData("{wx:Expression 'Name == string.Empty&lt;int&gt;'}")]
    public void Unsupported_string_static_shapes_keep_the_original_sourcegen_attribute_diagnostic(string value)
    {
        var result = Generate("<TextBlock Text=\"" + value + "\" />");
        var error = Assert.Single(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.Equal("WXSG0201", error.Id);
        var span = error.Location.GetLineSpan();
        Assert.Equal(NativeTestSchema.FilePath, span.Path);
        var lines = result.InputText.Split('\n');
        int line = Array.FindIndex(lines, text => text.Contains("Text=", StringComparison.Ordinal));
        Assert.Equal(line, span.StartLinePosition.Line);
        Assert.Equal(lines[line].IndexOf("Text=", StringComparison.Ordinal), span.StartLinePosition.Character);
    }

    private static Generation Generate(string body)
    {
        // Schema getters throw: compilation must never evaluate model values.
        var fixture = NativeTestSchema.Prepare(body, declarations: "xmlns:e=\"urn:wxsg\"");
        var parseOptions = (CSharpParseOptions)fixture.Compilation.SyntaxTrees.First().Options;
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new WpfXamlSourceGenerator().AsSourceGenerator()],
            additionalTexts: [new XamlText(fixture.Input.FilePath, fixture.Input.Text)],
            parseOptions: parseOptions, optionsProvider: new OptionsProvider());
        driver = driver.RunGeneratorsAndUpdateCompilation(fixture.Compilation, out var output, out var diagnostics,
            TestContext.Current.CancellationToken);
        var run = driver.GetRunResult();
        Assert.All(run.Results, result => Assert.Null(result.Exception));
        return new(output, diagnostics, run, fixture.Input.Text);
    }

    private sealed record Generation(Compilation Output, ImmutableArray<Diagnostic> Diagnostics,
        GeneratorDriverRunResult Run, string InputText);

    private sealed class XamlText(string path, string text) : AdditionalText
    {
        public override string Path => path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text, Encoding.UTF8);
    }

    private sealed class OptionsProvider : AnalyzerConfigOptionsProvider
    {
        private static readonly AnalyzerConfigOptions Global = new Options(new Dictionary<string, string>
        {
            ["build_property.XamlSourceGenEnabled"] = "true",
            ["build_property.XamlSourceGenBackend"] = "SourceGen"
        });
        private static readonly AnalyzerConfigOptions File = new Options(new Dictionary<string, string>
        {
            ["build_metadata.AdditionalFiles.SourceItemGroup"] = "Page",
            ["build_metadata.AdditionalFiles.TargetPath"] = NativeTestSchema.FilePath
        });
        public override AnalyzerConfigOptions GlobalOptions => Global;
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Global;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => File;
    }

    private sealed class Options(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value!);
    }
}
