using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using XamlToCSharpGenerator.Generator.WPF;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class GeneratedCSharpLiteralTests
{
    private static readonly Type Utilities = typeof(WpfNativeBindingCompiler).Assembly.GetType(
        "XamlToCSharpGenerator.WPF.Emission.CodeGenUtilities", throwOnError: true)!;

    [Theory]
    [InlineData("NaN", "global::System.Single.NaN")]
    [InlineData("Infinity", "global::System.Single.PositiveInfinity")]
    [InlineData("-Infinity", "global::System.Single.NegativeInfinity")]
    [InlineData("1.25", "1.25f")]
    public void Single_values_emit_valid_CSharp_expressions(string value, string expected)
    {
        var method = Utilities.GetMethod("ConvertLiteralExpression", BindingFlags.NonPublic | BindingFlags.Static)!;
        var expression = (string)method.Invoke(null, new object?[] { "\"" + value + "\"", "System.Single", null, null, true })!;
        Assert.Equal(expected, expression);
        Assert.False(SyntaxFactory.ParseExpression(expression).ContainsDiagnostics);
    }

    [Fact]
    public void String_literals_round_trip_control_and_Unicode_line_characters()
    {
        const string original = "value\"\\tab\tline\nreturn\rnull\0bell\aescape\u001bnext\u0085\u2028\u2029ä";
        var emit = Utilities.GetMethod("EscapeStringLiteral", BindingFlags.NonPublic | BindingFlags.Static)!;
        var literal = (string)emit.Invoke(null, new object[] { original })!;
        var expression = Assert.IsType<LiteralExpressionSyntax>(SyntaxFactory.ParseExpression(literal));
        Assert.False(expression.ContainsDiagnostics);
        Assert.Equal(original, expression.Token.ValueText);

        var decode = Utilities.GetMethod("TryUnquote", BindingFlags.NonPublic | BindingFlags.Static)!;
        var arguments = new object?[] { literal, null };
        Assert.Equal(true, decode.Invoke(null, arguments));
        Assert.Equal(original, arguments[1]);
    }

    [Fact]
    public void Classless_resource_pack_URI_is_emitted_as_one_literal()
    {
        const string assembly = "Fixture\"Assembly";
        const string path = "Themes/Accent\"\\\u2028.xaml";
        var emitter = typeof(WpfXamlSourceGenerator).GetMethod("BuildThemeLoaderSource", BindingFlags.NonPublic | BindingFlags.Static)!;
        var source = (string)emitter.Invoke(null, new object[] {
            assembly, ImmutableArray.Create(path), new HashSet<string>(StringComparer.OrdinalIgnoreCase) })!;
        var tree = CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(tree.GetDiagnostics(TestContext.Current.CancellationToken));
        var merge = Assert.Single(tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(call => call.Expression is IdentifierNameSyntax name && name.Identifier.ValueText == "MergeDict"));
        var argument = Assert.IsType<LiteralExpressionSyntax>(merge.ArgumentList.Arguments[1].Expression);
        Assert.Equal("pack://application:,,,/" + assembly + ";component/" + path, argument.Token.ValueText);
    }
}
