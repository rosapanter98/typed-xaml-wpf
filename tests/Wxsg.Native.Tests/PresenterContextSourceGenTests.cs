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

public sealed class PresenterContextSourceGenTests
{
    [Fact]
    public void Typed_presenter_content_uses_parent_while_its_other_expression_uses_child()
    {
        var result = Generate("{wx:Expression Child}");
        var errors = result.Diagnostics.Concat(result.Output.GetDiagnostics(TestContext.Current.CancellationToken))
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
        Assert.NotEmpty(result.Run.GeneratedTrees);
        // Both declared getters throw: generation and compilation must only inspect their symbols.
        using var image = new MemoryStream();
        var emitted = result.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
    }

    [Fact]
    public void Invalid_parent_content_member_reports_the_original_content_attribute()
    {
        var result = Generate("{wx:Expression MissingParent}");
        var error = Assert.Single(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.Equal("WXSG0201", error.Id);
        Assert.Contains("ParentModel", error.GetMessage(), StringComparison.Ordinal);
        Assert.Contains("MissingParent", error.GetMessage(), StringComparison.Ordinal);
        var span = error.Location.GetLineSpan();
        Assert.Equal(NativeTestSchema.FilePath, span.Path);
        var lines = result.InputText.Split('\n');
        int line = Array.FindIndex(lines, text => text.Contains("Content=", StringComparison.Ordinal));
        Assert.Equal(line, span.StartLinePosition.Line);
        Assert.Equal(lines[line].IndexOf("Content=", StringComparison.Ordinal), span.StartLinePosition.Character);
    }

    private static Generation Generate(string content)
    {
        var fixture = NativeTestSchema.Prepare(
            "<ContentPresenter x:DataType=\"local:ChildModel\" Content=\"" + content
                + "\" Tag=\"{wx:Expression Name}\" />", dataType: "local:ParentModel");
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new WpfXamlSourceGenerator().AsSourceGenerator()],
            additionalTexts: [new XamlText(fixture.Input.FilePath, fixture.Input.Text)],
            parseOptions: (CSharpParseOptions)fixture.Compilation.SyntaxTrees.First().Options,
            optionsProvider: new OptionsProvider());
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
