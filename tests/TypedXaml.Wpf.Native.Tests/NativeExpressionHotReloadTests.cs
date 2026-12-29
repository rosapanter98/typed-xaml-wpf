using System;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeExpressionHotReloadTests
{
    private const string OptIn = "TYPED_XAML_EXPRESSION_HOT_RELOAD";

    [Fact]
    public void Ordinary_debug_and_release_builds_keep_the_original_converter()
    {
        var fixture = NativeTestSchema.Prepare("""<TextBlock Text='{wx:Expression Name + "!"}' />""");
        fixture.AssertSuccess(1);
        Assert.DoesNotContain("__TypedXamlEvaluate_", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        foreach (var symbols in new[] { new[] { "DEBUG" }, new[] { OptIn } })
        {
            var ordinary = Prepare(fixture, symbols);
            Assert.Equal(fixture.Result.GeneratedSource, ordinary.Result.GeneratedSource);
            Assert.Equal(fixture.Result.PreparedXaml, ordinary.Result.PreparedXaml);
        }
    }

    [Fact]
    public void Only_supported_compiled_text_expressions_get_a_stable_method()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <TextBlock Text='{wx:Expression Name + "!"}' />
                <TextBlock Text="{= Count * 2}" />
                <TextBlock Text="{wx:Bind Name}" />
                <TextBlock Text='{wx:Expression Child.Name + "!"}' />
                <Button Content='{wx:Expression Name + "!"}' />
            </StackPanel>
            """);
        var watch = Prepare(fixture, "DEBUG", OptIn);
        watch.AssertSuccess(5);
        Assert.Equal(fixture.Result.PreparedXaml, watch.Result.PreparedXaml);
        var methods = CSharpSyntaxTree.ParseText(watch.Result.GeneratedSource)
            .GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Select(method => method.Identifier.Text)
            .Where(name => name.StartsWith("__TypedXamlEvaluate_", StringComparison.Ordinal));
        Assert.Equal(["__TypedXamlEvaluate_0", "__TypedXamlEvaluate_1"], methods);
    }

    private static NativeFixture Prepare(NativeFixture fixture, params string[] symbols)
    {
        var compilation = fixture.Compilation.RemoveAllSyntaxTrees().AddSyntaxTrees(fixture.Compilation.SyntaxTrees
            .Select(tree => tree.WithRootAndOptions(tree.GetRoot(TestContext.Current.CancellationToken),
                ((CSharpParseOptions)tree.Options).WithPreprocessorSymbols(symbols))));
        var result = new WpfNativeBindingCompiler(useBatchedValidation: true)
            .Prepare(fixture.Input, compilation, fixture.Options, TestContext.Current.CancellationToken);
        return fixture with { Compilation = compilation, Result = result };
    }
}
