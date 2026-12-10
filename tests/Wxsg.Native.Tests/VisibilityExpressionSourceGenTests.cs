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

public class VisibilityExpressionSourceGenTests
{
    [Fact]
    public void Named_element_operands_require_explicit_Native_preparation()
    {
        var result = Generate("<StackPanel><TextBox x:Name=\"Editor\" />" +
            "<Border Visibility=\"{wx:Visible Element.IsEnabled, ElementName=Editor}\" /></StackPanel>");
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Id == "TX0201" &&
            diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.GetMessage().Contains("Native", StringComparison.Ordinal));
    }

    [Fact]
    public void Ancestor_visibility_requires_native_preparation()
    {
        var result = Generate("<Border Visibility=\"{wx:Visible Flag, AncestorType=DataGrid, x:DataType=local:Model}\" />");
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Id == "TX0201" &&
            diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.GetMessage().Contains("Native", StringComparison.Ordinal));
    }

    [Fact]
    public void BooleanVisibility_EmitsACompilableClassedDependencyPropertyBinding()
    {
        var result = Generate("<Border Visibility=\"{wx:Visible Flag}\" />");
        var generated = AssertEmits(result);

        Assert.Contains("InitializeComponent", generated, StringComparison.Ordinal);
        Assert.Contains("global::System.Windows.Data.BindingOperations.SetBinding(", generated, StringComparison.Ordinal);
        Assert.Contains("global::System.Windows.UIElement.VisibilityProperty", generated, StringComparison.Ordinal);
        Assert.Contains("new global::System.Windows.Data.MultiBinding", generated, StringComparison.Ordinal);
        Assert.Contains("global::System.Windows.Data.BindingMode.OneWay", generated, StringComparison.Ordinal);
        Assert.Contains("__context.@Flag", generated, StringComparison.Ordinal);
        Assert.Contains("global::System.Windows.Visibility.Visible", generated, StringComparison.Ordinal);
        Assert.Contains("global::System.Windows.Visibility.Collapsed", generated, StringComparison.Ordinal);
        Assert.Contains("private sealed class __WXSG_ExpressionConverter", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void Boolean_helpers_generate_compilable_bindings_in_SourceGen()
    {
        var result = Generate("""
            <StackPanel>
              <Button IsEnabled="{wx:Not Flag}" />
              <Border Visibility="{wx:Visible 'Name is not null', Hidden=True}" />
            </StackPanel>
            """);
        var generated = AssertEmits(result);
        Assert.Equal(2, generated.Split("new global::System.Windows.Data.MultiBinding", StringSplitOptions.None).Length - 1);
        Assert.Contains("!(__context.@Flag)", generated, StringComparison.Ordinal);
        Assert.Contains("global::System.Windows.Visibility.Hidden", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void NegatedAndNamedCodeForms_EmitWithAnExplicitFallback()
    {
        var result = Generate("""
            <StackPanel>
              <Border Visibility="{wx:Visible !Flag}" />
              <Border Visibility="{wx:Visible Code='!Flag', FallbackValue=Hidden}" />
            </StackPanel>
            """);
        var generated = AssertEmits(result);

        Assert.Equal(2, generated.Split("new global::System.Windows.Data.MultiBinding", StringSplitOptions.None).Length - 1);
        Assert.Contains("!__context.@Flag", generated, StringComparison.Ordinal);
        Assert.Contains("FallbackValue = \"Hidden\"", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("wx:Visible", generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Visibility", "Count")]
    [InlineData("Text", "Flag")]
    public void NonbooleanOrNonvisibilityUsage_ReportsAnAuthoredXamlError(string property, string expression)
    {
        var element = property == "Text" ? "TextBlock" : "Border";
        var result = Generate("<" + element + " " + property + "=\"{wx:Visible " + expression + "}\" />");
        var errors = result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();

        Assert.Contains(errors, diagnostic => diagnostic.Id == "TX0201");
        Assert.All(errors.Where(diagnostic => diagnostic.Id == "TX0201"), diagnostic =>
        {
            var span = diagnostic.Location.GetLineSpan();
            Assert.Equal(NativeTestSchema.FilePath, span.Path);
            Assert.True(span.StartLinePosition.Line > 0);
        });
    }

    [Fact]
    public void Property_patterns_emit_a_visibility_binding_in_SourceGen()
    {
        var result = Generate("""
            <Border Visibility="{wx:Visible 'Child is { Name: not null }'}" />
            """);

        var generated = AssertEmits(result);
        Assert.Contains("new global::System.Windows.Data.MultiBinding", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void Shared_expression_binder_emits_named_tuples_on_object_targets()
    {
        var result = Generate("<Border Tag=\"{= (Name: Name, Flag: Flag)}\" />");
        var generated = AssertEmits(result);
        Assert.Contains("new global::System.Windows.Data.MultiBinding", generated, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Name?[0]", "Indexing")]
    [InlineData("Name is { } Name ? Name : 'None'", "Pattern variables")]
    public void Shared_expression_binder_reports_unsupported_reads_on_the_attribute(string code, string reason)
    {
        var result = Generate("<Border Tag=\"{= " + code + "}\" />");
        var diagnostic = Assert.Single(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.Equal("TX0201", diagnostic.Id);
        Assert.Contains(reason, diagnostic.GetMessage(), StringComparison.Ordinal);
        var span = diagnostic.Location.GetLineSpan();
        Assert.Equal(NativeTestSchema.FilePath, span.Path);
        Assert.Equal(new Microsoft.CodeAnalysis.Text.LinePosition(1, 8), span.StartLinePosition);
    }

    private static string AssertEmits(Generation result)
    {
        var errors = result.Diagnostics.Concat(result.Output.GetDiagnostics(TestContext.Current.CancellationToken))
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
        Assert.NotEmpty(result.Run.GeneratedTrees);
        using var image = new MemoryStream();
        var emitted = result.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return string.Join(Environment.NewLine, result.Run.GeneratedTrees.Select(tree => tree.GetText().ToString()));
    }

    private static Generation Generate(string body)
    {
        // Reuse the real WPF/schema references; its throwing getters are never invoked.
        var fixture = NativeTestSchema.Prepare(body);
        var parseOptions = (CSharpParseOptions)fixture.Compilation.SyntaxTrees.First().Options;
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new WpfXamlSourceGenerator().AsSourceGenerator()],
            additionalTexts: [new XamlText(fixture.Input.FilePath, fixture.Input.Text)],
            parseOptions: parseOptions,
            optionsProvider: new OptionsProvider());
        driver = driver.RunGeneratorsAndUpdateCompilation(fixture.Compilation, out var output, out var diagnostics,
            TestContext.Current.CancellationToken);
        var run = driver.GetRunResult();
        Assert.All(run.Results, result => Assert.Null(result.Exception));
        return new(output, diagnostics, run);
    }

    private sealed record Generation(Compilation Output, ImmutableArray<Diagnostic> Diagnostics, GeneratorDriverRunResult Run);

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
