using System;
using System.Linq;
using System.Threading;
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
    public void Rename_preview_includes_prefix_free_bindings_only_when_enabled()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{wx:Bind Name}" />
              <TextBlock Text="{Bind Path=Name, Mode=OneWay}" />
              <TextBlock Text="{Binding Name}" />
            </StackPanel>
            """, implicitExtensions: true);
        fixture.AssertSuccess(2);
        var property = Property(fixture.Compilation);
        var token = TestContext.Current.CancellationToken;

        var defaults = WpfBindingRenameService.FindPropertyEdits(fixture.Input, fixture.Compilation,
            property, "Caption", fixture.Options, token);
        var enabled = WpfBindingRenameService.FindPropertyEdits(fixture.Input, fixture.Compilation,
            property, "Caption", fixture.Options, token, directOnly: false, implicitExtensions: true);

        var first = fixture.Input.Text.IndexOf("Name}", StringComparison.Ordinal);
        var second = fixture.Input.Text.IndexOf("Name, Mode", StringComparison.Ordinal);
        Assert.Equal(new WpfBindingMigrationEdit(first, "Name", "Caption"), Assert.Single(defaults));
        Assert.Collection(enabled,
            edit => Assert.Equal(new WpfBindingMigrationEdit(first, "Name", "Caption"), edit),
            edit => Assert.Equal(new WpfBindingMigrationEdit(second, "Name", "Caption"), edit));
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
    public void Renames_nested_and_repeated_expression_members_by_declaration_and_recompiles()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{wx:Bind Path='Child.N&#x61;me', FallbackValue='Name'}" />
              <TextBlock Text='{wx:Expression FallbackValue="Name", Code="Name + \"Child.Name\" + Child.Name + Child.@Name"}' />
              <TextBlock Text="{= Child?.Name ?? Name}" />
              <TextBlock Text="{Binding Child.Name}" />
            </StackPanel>
            """, omittedHeaders: true);
        fixture.AssertSuccess(3);
        var input = fixture.Input with { Text = fixture.Input.Text.ReplaceLineEndings("\r\n") };
        var property = (IPropertySymbol)fixture.Compilation.GetTypeByMetadataName("NativePrepareFixture.ChildModel")!
            .GetMembers("Name").Single();
        var token = TestContext.Current.CancellationToken;

        var edits = WpfBindingRenameService.FindPropertyEdits(input, fixture.Compilation, property,
            "Caption", fixture.Options, token);
        Assert.Equal(["N&#x61;me", "Name", "@Name", "Name"], edits.Select(edit => edit.OldText));
        var repaired = edits.Reverse().Aggregate(input.Text,
            (text, edit) => text.Remove(edit.Start, edit.OldText.Length).Insert(edit.Start, edit.NewText));
        Assert.Equal(input.Text.Replace("Child.N&#x61;me", "Child.Caption", StringComparison.Ordinal)
            .Replace(" + Child.Name + Child.@Name", " + Child.Caption + Child.@Caption", StringComparison.Ordinal)
            .Replace("Child?.Name", "Child?.Caption", StringComparison.Ordinal), repaired);

        var declaration = (PropertyDeclarationSyntax)property.DeclaringSyntaxReferences.Single().GetSyntax(token);
        var tree = declaration.SyntaxTree;
        var renamedTree = tree.WithRootAndOptions(tree.GetRoot(token).ReplaceToken(declaration.Identifier,
            SyntaxFactory.Identifier("Caption").WithTriviaFrom(declaration.Identifier)), tree.Options);
        var compilation = fixture.Compilation.ReplaceSyntaxTree(tree, renamedTree);
        var result = new WpfNativeBindingCompiler().Prepare(input with { Text = repaired }, compilation, fixture.Options, token);
        (fixture with { Compilation = compilation, Result = result }).AssertSuccess(3);
    }

    [Fact]
    public void Cancelling_on_the_last_reference_cancels_the_editor_query()
    {
        var fixture = NativeTestSchema.Prepare("""<TextBlock Text="{wx:Bind Name}" />""");
        fixture.AssertSuccess(1);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var query = new WpfNativePathQuery { RecordPathProperty = (_, _, _, _) => cancellation.Cancel() };

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            WpfNativeBindingCompiler.CollectPathMembers(fixture.Input, fixture.Compilation, fixture.Options,
                namespaceOnly: false, query, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    [Fact]
    public void Maps_each_intermediate_receiver_and_leaf_to_the_original_compilation()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{wx:Bind Parent.Child.Name}" />
              <TextBlock Text="{= Parent.Child.Name + Name + Parent.Name}" />
            </StackPanel>
            """, dataType: "local:Editor", extraSource: """
                namespace NativePrepareFixture;
                public sealed class Editor : Model
                {
                    public Model Parent => this;
                    public new string Name => "";
                }
                """);
        fixture.AssertSuccess(2);
        var token = TestContext.Current.CancellationToken;
        var references = WpfBindingReferenceService.FindPropertyReferences(fixture.Input, fixture.Compilation, fixture.Options, token);
        var expected = new[] { "Editor.Parent", "Model.Child", "ChildModel.Name",
            "Editor.Parent", "Model.Child", "ChildModel.Name", "Editor.Name", "Editor.Parent", "Model.Name" };
        Assert.Equal(expected, references.Select(reference => reference.Property.ContainingType.Name + "." + reference.Property.Name));
        foreach (var reference in references)
        {
            Assert.Equal(reference.Property.Name, fixture.Input.Text.Substring(reference.Span.Start, reference.Span.Length));
            Assert.True(SymbolEqualityComparer.Default.Equals(fixture.Compilation.Assembly, reference.Property.ContainingAssembly));
        }
        var child = (IPropertySymbol)fixture.Compilation.GetTypeByMetadataName("NativePrepareFixture.Model")!
            .GetMembers("Child").Single();
        var edits = WpfBindingRenameService.FindPropertyEdits(fixture.Input, fixture.Compilation, child, "class", fixture.Options, token);
        Assert.Equal([references[1].Span.Start, references[4].Span.Start], edits.Select(edit => edit.Start));
        Assert.All(edits, edit => Assert.Equal("@class", edit.NewText));
    }

    [Theory]
    [InlineData("""<TextBlock Text="{wx:Expression Code='Code + &quot;Code&quot;'}" />""", "Code", "Code +")]
    [InlineData("""<TextBlock Visibility="{wx:Visible Flag}" />""", "Flag", "Flag}")]
    [InlineData("""<TextBlock IsEnabled="{wx:Not Flag}" />""", "Flag", "Flag}")]
    [InlineData("""<TextBlock Text='{= $"Name {N&#x61;me}"}' />""", "N&#x61;me", "N&#x61;me")]
    [InlineData("""<TextBlock Text="{= Child is { Name: null } ? Name : 'Name'}" />""", "Name", "Name:")]
    public void Maps_authored_identifiers_through_expression_rewriting(string markup, string oldText, string anchor)
    {
        var fixture = NativeTestSchema.Prepare(markup, dataType: "local:Editor", extraSource: """
            namespace NativePrepareFixture;
            public sealed class Editor : Model { public string Code => ""; }
            """);
        fixture.AssertSuccess(1);
        var references = WpfBindingReferenceService.FindPropertyReferences(fixture.Input, fixture.Compilation,
            fixture.Options, TestContext.Current.CancellationToken);
        var selected = Assert.Single(references, reference =>
            reference.Span.Start == fixture.Input.Text.IndexOf(anchor, StringComparison.Ordinal));
        Assert.Equal(oldText, fixture.Input.Text.Substring(selected.Span.Start, selected.Span.Length));
        if (anchor == "Name:") Assert.Equal("ChildModel", selected.Property.ContainingType.Name);
    }

    [Fact]
    public void Finds_both_forms_in_a_classless_dictionary_template()
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock />");
        var input = fixture.Input with
        {
            Text = """
                <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:wx="urn:typed-xaml"
                    xmlns:local="clr-namespace:NativePrepareFixture">
                  <DataTemplate x:Key="Row" x:DataType="local:Model">
                    <TextBlock Text="{wx:Bind Name}" Tag="{= Name + 'Title'}" />
                  </DataTemplate>
                </ResourceDictionary>
                """
        };
        var edits = WpfBindingRenameService.FindPropertyEdits(input, fixture.Compilation,
            Property(fixture.Compilation), "Title", fixture.Options, TestContext.Current.CancellationToken);
        Assert.Equal([input.Text.IndexOf("Name}", StringComparison.Ordinal), input.Text.IndexOf("Name +", StringComparison.Ordinal)],
            edits.Select(edit => edit.Start));
    }

    [Fact]
    public void Rejects_partial_and_unresolved_reads()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{wx:Bind Name.Missing}" />
              <TextBlock Text="{= Name + Missing}" />
              <TextBlock Text="{Binding Name}" />
            </StackPanel>
            """);
        Assert.False(fixture.Result.Success);
        Assert.Empty(WpfBindingReferenceService.FindPropertyReferences(fixture.Input, fixture.Compilation,
            fixture.Options, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Excludes_referenced_assembly_properties_even_when_the_declaration_tree_is_linked()
    {
        var fixture = NativeTestSchema.Prepare("<TextBlock />");
        var linked = CSharpSyntaxTree.ParseText("""
            namespace Shared;
            public class Item : System.ComponentModel.INotifyPropertyChanged
            {
                public string Name => "";
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            }
            """);
        var other = CSharpCompilation.Create("Other", [linked, CSharpSyntaxTree.ParseText("""
            namespace Other;
            public class Container : System.ComponentModel.INotifyPropertyChanged
            {
                public Shared.Item Item => new();
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
            }
            """)], fixture.Compilation.References, fixture.Compilation.Options);
        var compilation = fixture.Compilation.AddReferences(other.ToMetadataReference()).AddSyntaxTrees(linked,
            CSharpSyntaxTree.ParseText("""
                namespace NativePrepareFixture;
                public class Owner : Model { public Other.Container External => new(); }
                """));
        var input = fixture.Input with
        {
            Text = fixture.Input.Text.Replace("local:Model", "local:Owner", StringComparison.Ordinal)
                .Replace("<TextBlock />", """<TextBlock Text="{wx:Bind External.Item.Name}" Tag="{= External.Item.Name + 'ok'}" />""",
                    StringComparison.Ordinal)
        };
        var token = TestContext.Current.CancellationToken;
        var result = new WpfNativeBindingCompiler().Prepare(input, compilation, fixture.Options, token);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        var references = WpfBindingReferenceService.FindPropertyReferences(input, compilation, fixture.Options, token);
        Assert.Equal(["External", "External"], references.Select(reference => reference.Property.Name));
    }

    [Fact]
    public void Rejects_a_property_symbol_from_another_compilation()
    {
        var fixture = NativeTestSchema.Prepare("""<TextBlock Text="{wx:Bind Name}" />""");
        var other = NativeTestSchema.Prepare("""<TextBlock Text="{wx:Bind Name}" />""");

        Assert.Empty(WpfBindingRenameService.FindDirectPropertyEdits(fixture.Input, fixture.Compilation,
            Property(other.Compilation), "DisplayName", fixture.Options, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Preview_matches_typed_and_stable_ordinary_property_tokens_without_guessing_sources(bool omitHeaders)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{wx:Bind Owner.Name}" />
              <TextBlock Text="{Binding Path=Owner.N&#x61;me, FallbackValue=Name}" />
              <TextBlock><TextBlock.Text><Binding Path="Owner.Name" /></TextBlock.Text></TextBlock>
              <TextBlock Text="{Binding Name, ElementName=Name}" />
              <TextBlock x:Name="Name" Text="Name" />
              <TextBlock wx:Scope.DataType="local:Other" Text="{Binding Name}" />
            </StackPanel>
            """, dataType: "local:Editor", omittedHeaders: omitHeaders, extraSource: """
                namespace NativePrepareFixture;
                public sealed class Editor : Model { public Editor Owner => this; }
                public sealed class Other { public string Name => ""; }
                """);

        var candidates = WpfBindingRenameService.PreviewPropertyRename(fixture.Input, fixture.Compilation,
            Property(fixture.Compilation), "Caption", fixture.Options, false, TestContext.Current.CancellationToken);
        var source = fixture.Input.Text;
        Assert.Collection(candidates,
            typed =>
            {
                Assert.False(typed.IsStock);
                Assert.Equal("Caption", typed.NewText);
                Assert.Equal(source.IndexOf("Name}", StringComparison.Ordinal), typed.Span.Start);
            },
            inline =>
            {
                Assert.True(inline.IsStock);
                Assert.Equal("Caption", inline.NewText);
                Assert.Equal("N&#x61;me", inline.OldText);
                Assert.Equal(source.IndexOf(inline.OldText, StringComparison.Ordinal), inline.Span.Start);
            },
            element =>
            {
                Assert.True(element.IsStock);
                Assert.Equal("Caption", element.NewText);
                Assert.Equal(source.IndexOf("Name\"", StringComparison.Ordinal), element.Span.Start);
            },
            review =>
            {
                Assert.True(review.IsStock);
                Assert.Null(review.NewText);
                Assert.Equal("TX0704", review.DiagnosticId);
                Assert.NotEmpty(review.Reason!);
                Assert.Equal(source.IndexOf("Name, Element", StringComparison.Ordinal), review.Span.Start);
            });
    }

    [Fact]
    public void Preview_does_not_treat_unknown_polymorphic_or_design_time_sources_as_proof()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel xmlns:d="http://schemas.microsoft.com/expression/blend/2008">
                <TextBlock Text="{Binding Name}" />
                <TextBlock wx:Scope.DataType="local:Model" Text="{Binding Name}" />
                <TextBlock d:DataContext="{d:DesignInstance local:Editor}" Text="{Binding Name}" />
            </StackPanel>
            """, dataType: null, extraSource: """
                namespace NativePrepareFixture;
                public sealed class Editor : Model { }
                """);
        var candidates = WpfBindingRenameService.PreviewPropertyRename(fixture.Input, fixture.Compilation,
            Property(fixture.Compilation), "Caption", fixture.Options, false, TestContext.Current.CancellationToken);
        Assert.Equal(3, candidates.Length);
        Assert.All(candidates, candidate =>
        {
            Assert.Null(candidate.NewText);
            Assert.NotEmpty(candidate.Reason!);
        });
    }

    [Fact]
    public void Preview_rejects_a_new_name_that_would_bind_to_a_different_derived_member()
    {
        var fixture = NativeTestSchema.Prepare("""
            <TextBlock Text="{Binding Name}" Tag="{wx:Bind Name}" />
            """, dataType: "local:Editor", extraSource: """
                namespace NativePrepareFixture;
                public sealed class Editor : Model { public string Caption => ""; }
                """);
        var property = Property(fixture.Compilation);
        Assert.NotNull(WpfBindingRenameService.ValidatePropertyRename(property, "Caption", fixture.Compilation));
        Assert.Empty(WpfBindingRenameService.PreviewPropertyRename(fixture.Input, fixture.Compilation, property,
            "Caption", fixture.Options, false, TestContext.Current.CancellationToken));
    }

    private static IPropertySymbol Property(Compilation compilation) =>
        (IPropertySymbol)compilation.GetTypeByMetadataName("NativePrepareFixture.Model")!.GetMembers("Name").Single();
}
