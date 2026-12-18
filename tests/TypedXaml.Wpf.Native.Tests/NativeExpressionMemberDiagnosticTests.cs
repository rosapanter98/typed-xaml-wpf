using System;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeExpressionMemberDiagnosticTests
{
    [Theory]
    [InlineData("""<TextBlock Text='{wx:Expression Code="Name == \"Coutn\" ? Name : Coutn"}' />""", "Coutn", "Count")]
    [InlineData("""<TextBlock Text='{wx:Expression Code="N&#x6d;ae == \"ok\" ? Name : Name"}' />""", "N&#x6d;ae", "Name")]
    [InlineData("""<TextBlock Text="{= MissingMember + Name}" />""", "MissingMember", null)]
    [InlineData("<TextBlock Text='{wx:Expression Code=\"Name == \\\"ok\\\" ?\r\n  Nmae : Name\"}' />", "Nmae", "Name")]
    public void Reports_the_authored_identifier_in_build_and_editor(string markup, string token, string? suggestion)
    {
        var fixture = NativeTestSchema.Prepare(markup);
        var editor = new WpfNativeBindingCompiler().PrepareForEditor(
            fixture.Input, fixture.Compilation, fixture.Options, namespaceOnly: false, TestContext.Current.CancellationToken);
        var start = fixture.Input.Text.LastIndexOf(token, StringComparison.Ordinal);
        foreach (var result in new[] { fixture.Result, editor })
        {
            var diagnostic = Assert.Single(result.Diagnostics, error => error.Id == "TX0201");
            Assert.True(result.DiagnosticSpans.TryGetValue(diagnostic, out var span));
            Assert.Equal(new TextSpan(start, token.Length), span);
            if (suggestion is null) Assert.DoesNotContain("Did you mean", diagnostic.Message);
            else Assert.EndsWith("Did you mean '" + suggestion + "'?", diagnostic.Message);
        }
    }

    [Theory]
    [InlineData("Cest")]
    [InlineData("Sttaus")]
    [InlineData("Secre")]
    [InlineData("Calculat")]
    public void Omits_tied_and_unreadable_property_suggestions(string name)
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock Text=\"{= " + name + " + Name}\" />",
            dataType: "local:CandidateModel", extraSource: """
            namespace NativePrepareFixture;
            public class CandidateModel : Model
            {
                public string Cast => "";
                public string Cost => "";
                public static string Status => "";
                public string Secret { private get; set; } = "";
                public string Calculate() => "";
            }
            """);
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, error => error.Id == "TX0201");
        Assert.DoesNotContain("Did you mean", diagnostic.Message);
        Assert.Equal(new TextSpan(fixture.Input.Text.IndexOf(name, StringComparison.Ordinal), name.Length),
            fixture.Result.DiagnosticSpans[diagnostic]);
    }

    [Fact]
    public void Ambiguous_markup_occurrence_keeps_the_attribute_location()
    {
        var fixture = NativeTestSchema.Prepare("""<TextBlock Text='{wx:Expression Code="Code + Name"}' />""");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, error => error.Id == "TX0201");
        var start = fixture.Input.Text.IndexOf("Text=", StringComparison.Ordinal);
        var position = SourceText.From(fixture.Input.Text).Lines.GetLinePosition(start);
        Assert.Equal(position.Line + 1, diagnostic.Line);
        Assert.Equal(position.Character + 1, diagnostic.Column);
        Assert.False(fixture.Result.DiagnosticSpans.ContainsKey(diagnostic));
    }

    [Fact]
    public void Correct_named_expression_still_compiles_with_escaped_quotes()
        => NativeTestSchema.Prepare("""<TextBlock Text='{wx:Expression Code="Name == \"Coutn\" ? Name : Name"}' />""").AssertSuccess(1);
}
