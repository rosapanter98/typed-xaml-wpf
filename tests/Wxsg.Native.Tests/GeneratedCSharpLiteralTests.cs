using System;
using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
}
