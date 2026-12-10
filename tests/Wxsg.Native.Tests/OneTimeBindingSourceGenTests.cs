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

public sealed class OneTimeBindingSourceGenTests
{
    [Fact]
    public void Plain_reference_path_emits_a_compilable_OneTime_dependency_property_binding()
    {
        var result = Generate("PlainRoot", "<TextBlock Text=\"{e:Bind Child.Name, Mode='OneTime'}\" />");
        var errors = result.Diagnostics.Concat(result.Output.GetDiagnostics(TestContext.Current.CancellationToken))
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
        Assert.NotEmpty(result.Run.GeneratedTrees);
        using var image = new MemoryStream();
        var emitted = result.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var generated = string.Join(Environment.NewLine, result.Run.GeneratedTrees.Select(tree => tree.GetText().ToString()));
        Assert.Contains("global::System.Windows.Data.BindingMode.OneTime", generated, StringComparison.Ordinal);
        Assert.Contains("global::System.Windows.Controls.TextBlock.TextProperty", generated, StringComparison.Ordinal);
        Assert.Contains("global::NativePrepareFixture.PlainRoot", generated, StringComparison.Ordinal);
        Assert.Contains("global::NativePrepareFixture.PlainChild", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void OneTime_still_rejects_a_dynamic_reference_source_at_the_original_attribute()
    {
        var result = Generate("DynamicRoot", "<TextBlock Text=\"{wx:Bind Name, Mode=OneTime}\" />");
        var error = Assert.Single(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.Equal("TX0215", error.Id);
        var span = error.Location.GetLineSpan();
        Assert.Equal(NativeTestSchema.FilePath, span.Path);
        var lines = result.InputText.Split('\n');
        int line = Array.FindIndex(lines, text => text.Contains("Text=", StringComparison.Ordinal));
        Assert.Equal(line, span.StartLinePosition.Line);
        Assert.Equal(lines[line].IndexOf("Text=", StringComparison.Ordinal), span.StartLinePosition.Character);
    }

    [Fact]
    public void SourceGen_reports_Native_debounce_at_the_authored_binding()
    {
        var result = Generate("PlainRoot", """<TextBlock Text="{wx:Bind Child.Name, Mode=OneTime, Debounce=250}" />""");
        var error = Assert.Single(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.Equal("TX0215", error.Id);
        Assert.Contains("Debounce", error.GetMessage(), StringComparison.Ordinal);
        Assert.Equal(NativeTestSchema.FilePath, error.Location.GetLineSpan().Path);
    }

    private static Generation Generate(string model, string body)
    {
        // Declared getters throw and must never run during generation or compilation.
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:" + model,
            declarations: "xmlns:e=\"urn:typed-xaml\"", extraSource: NativeOneTimeBindingTests.Models);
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
            ["build_property.TypedXamlEnabled"] = "true",
            ["build_property.TypedXamlBackend"] = "SourceGen"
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
