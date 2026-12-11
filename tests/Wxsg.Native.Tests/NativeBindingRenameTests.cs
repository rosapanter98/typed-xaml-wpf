using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeBindingRenameTests
{
    [Theory]
    [InlineData(false, "DisplayName", "DisplayName")]
    [InlineData(true, "class", "@class")]
    public void Proposes_exact_edits_for_the_selected_property_and_recompiles_after_renaming(
        bool omitHeaders, string newName, string replacement)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{wx:Bind Name, Mode=OneWay, FallbackValue='Name'}" />
              <TextBlock Text="{wx:Bind Path='N&#x61;me', Mode=OneTime}" />
              <TextBlock Text="{wx:Bind Child.Name}" />
              <StackPanel wx:Scope.DataType="local:ChildModel">
                <TextBlock Text="{wx:Bind Name}" />
                <TextBlock Text="{Binding Name}" />
              </StackPanel>
            </StackPanel>
            """, dataType: null, declarations: """wx:Scope.DataType="local:Model" """, omittedHeaders: omitHeaders);
        fixture.AssertSuccess(4);
        var input = fixture.Input with { Text = fixture.Input.Text.ReplaceLineEndings("\r\n") };
        var property = Property(fixture.Compilation);
        var token = TestContext.Current.CancellationToken;

        var edits = WpfBindingRenameService.FindDirectPropertyEdits(input, fixture.Compilation, property,
            newName, fixture.Options, token);

        var first = input.Text.IndexOf("Name, Mode", StringComparison.Ordinal);
        var second = input.Text.IndexOf("N&#x61;me", StringComparison.Ordinal);
        Assert.Collection(edits,
            edit => Assert.Equal(new WpfBindingMigrationEdit(first, "Name", replacement), edit),
            edit => Assert.Equal(new WpfBindingMigrationEdit(second, "N&#x61;me", replacement), edit));
        var repaired = edits.Reverse().Aggregate(input.Text,
            (text, edit) => text.Remove(edit.Start, edit.OldText.Length).Insert(edit.Start, edit.NewText));
        Assert.Equal(input.Text.Replace("{wx:Bind Name, Mode", "{wx:Bind " + replacement + ", Mode", StringComparison.Ordinal)
            .Replace("Path='N&#x61;me'", "Path='" + replacement + "'", StringComparison.Ordinal), repaired);

        var declaration = (PropertyDeclarationSyntax)property.DeclaringSyntaxReferences.Single().GetSyntax(token);
        var tree = declaration.SyntaxTree;
        var newIdentifier = SyntaxFactory.ParseToken(replacement).WithTriviaFrom(declaration.Identifier);
        var renamedTree = tree.WithRootAndOptions(tree.GetRoot(token)
            .ReplaceNode(declaration, declaration.WithIdentifier(newIdentifier)), tree.Options);
        var renamedCompilation = fixture.Compilation.ReplaceSyntaxTree(tree, renamedTree);
        var result = new WpfNativeBindingCompiler().Prepare(input with { Text = repaired }, renamedCompilation,
            fixture.Options, token);
        (fixture with { Compilation = renamedCompilation, Result = result }).AssertSuccess(4);
    }

    [Fact]
    public void Skips_a_dotted_path_even_when_its_leaf_is_the_selected_property()
    {
        var fixture = NativeTestSchema.Prepare("""<TextBlock Text="{wx:Bind Owner.Name}" />""",
            dataType: "local:NestedModel", extraSource: """
                namespace NativePrepareFixture;
                public sealed class NestedModel : Model
                {
                    public Model Owner => this;
                }
                """);
        fixture.AssertSuccess(1);

        Assert.Empty(WpfBindingRenameService.FindDirectPropertyEdits(fixture.Input, fixture.Compilation,
            Property(fixture.Compilation), "DisplayName", fixture.Options, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Rejects_a_property_symbol_from_another_compilation()
    {
        var fixture = NativeTestSchema.Prepare("""<TextBlock Text="{wx:Bind Name}" />""");
        var other = NativeTestSchema.Prepare("""<TextBlock Text="{wx:Bind Name}" />""");

        Assert.Empty(WpfBindingRenameService.FindDirectPropertyEdits(fixture.Input, fixture.Compilation,
            Property(other.Compilation), "DisplayName", fixture.Options, TestContext.Current.CancellationToken));
    }

    private static IPropertySymbol Property(Compilation compilation) =>
        (IPropertySymbol)compilation.GetTypeByMetadataName("NativePrepareFixture.Model")!.GetMembers("Name").Single();
}
