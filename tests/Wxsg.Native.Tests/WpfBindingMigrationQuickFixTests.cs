using System;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class WpfBindingMigrationQuickFixTests
{
    [Theory]
    [InlineData(false, false, "wx:Bind")]
    [InlineData(true, false, "Bind")]
    [InlineData(true, true, "wx:Bind")]
    public void Conversion_respects_implicit_opt_in_and_the_local_default_namespace(
        bool enabled, bool foreign, string head)
    {
        var fixture = WpfBindingMigrationTests.PrepareDisplayMigration(foreign
            ? """<w:TextBlock xmlns:w="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns="clr-namespace:NativePrepareFixture" Text="{w:Binding Name}" />"""
            : """<TextBlock Text="{Binding Name}" />""");
        var source = fixture.Input.Text;
        var caret = new TextSpan(source.IndexOf("Binding Name", StringComparison.Ordinal), 0);
        var fix = WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation, caret,
            fixture.Options, enabled, TestContext.Current.CancellationToken);
        Assert.NotNull(fix);
        Assert.True(fix.TryApply(source, out var updated));
        Assert.Equal(source.Replace(foreign ? "{w:Binding Name}" : "{Binding Name}", "{" + head + " Name, Mode=OneWay}", StringComparison.Ordinal), updated);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("&#x20;")]
    public void Keeps_text_with_whitespace_before_a_binding_literal(string leadingSpace)
    {
        var fixture = WpfBindingMigrationTests.PrepareDisplayMigration($$"""
            <TextBlock Text="{{leadingSpace}}{Binding Path=Name, Mode=OneWay}" />
            """);
        var selection = new TextSpan(fixture.Input.Text.IndexOf("Path=Name", StringComparison.Ordinal), 0);

        Assert.Null(WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation, selection,
            fixture.Options, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Finds_only_the_exact_multiline_binding_attribute_and_preserves_unrelated_text()
    {
        var fixture = WpfBindingMigrationTests.PrepareDisplayMigration("""
            <StackPanel>
              <TextBlock Tag='A😀 &amp; B' Text
                  = '{Binding
                      Name, Mode=OneWay}' FontSize="18" />
              <TextBlock Text="{Binding Name}" />
            </StackPanel>
            """);
        var source = fixture.Input.Text.Replace(" xmlns:wx=\"urn:typed-xaml\"", "", StringComparison.Ordinal)
            .ReplaceLineEndings("\r\n");
        fixture = fixture with { Input = fixture.Input with { Text = source } };
        var attributeStart = source.IndexOf("Text\r\n", StringComparison.Ordinal);
        var attributeEnd = source.IndexOf("' FontSize=", StringComparison.Ordinal) + 1;
        var attribute = TextSpan.FromBounds(attributeStart, attributeEnd);
        var bindingStart = source.IndexOf("{Binding\r\n", StringComparison.Ordinal);
        var propertyStart = source.IndexOf("Name, Mode=OneWay", StringComparison.Ordinal);
        var token = TestContext.Current.CancellationToken;

        foreach (var selection in new[] { new TextSpan(attributeStart, 0), new TextSpan(propertyStart, 4), attribute })
        {
            var fix = Find(selection);
            Assert.NotNull(fix);
            Assert.Equal(attribute, fix.AttributeSpan);
            Assert.Equal(source, fix.SourceSnapshot);
            Assert.Equal(2, fix.Edits.Length);
            Assert.Equal(bindingStart, fix.Edits[1].Start);
            Assert.True(fix.TryApply(source, out var updated));
            var expected = source.Insert("<UserControl".Length, " xmlns:tx=\"urn:typed-xaml\"")
                .Replace("{Binding\r\n          Name, Mode=OneWay}", "{tx:Bind Name, Mode=OneWay}", StringComparison.Ordinal);
            Assert.Equal(expected, updated);
        }

        Assert.Null(Find(new TextSpan(attribute.End, 0)));
        Assert.Null(Find(new TextSpan(source.IndexOf("FontSize=", StringComparison.Ordinal), 0)));
        Assert.Null(Find(TextSpan.FromBounds(attribute.Start, attribute.End + 1)));
        Assert.Null(Find(TextSpan.FromBounds(attribute.Start, source.IndexOf("</StackPanel>", StringComparison.Ordinal))));
        Assert.Null(Find(new TextSpan(source.Length + 1, 0)));

        var second = source.IndexOf("Text=\"{Binding Name}\"", StringComparison.Ordinal);
        var secondFix = Find(new TextSpan(second, 0));
        Assert.NotNull(secondFix);
        Assert.Equal(new TextSpan(second, "Text=\"{Binding Name}\"".Length), secondFix.AttributeSpan);

        WpfBindingMigrationQuickFix? Find(TextSpan selection) =>
            WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation, selection, fixture.Options, token);
    }

    [Fact]
    public void Revalidates_design_scope_and_refuses_a_stale_snapshot_even_with_unchanged_edit_spans()
    {
        var fixture = WpfBindingMigrationTests.PrepareDisplayMigration("""
            <StackPanel design:DataContext="{design:DesignInstance local:MigrationParentModel}">
              <TextBlock Text="{Binding ParentOnly}" />
            </StackPanel>
            """, dataType: null, declarations: """
             xmlns:design="http://schemas.microsoft.com/expression/blend/2008"
             xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
             mc:Ignorable="design"
            """);
        var source = fixture.Input.Text;
        var binding = source.IndexOf("Binding ParentOnly", StringComparison.Ordinal);
        var selection = new TextSpan(binding, 0);
        var fix = Find(source);
        Assert.NotNull(fix);
        Assert.True(fix.TryApply(source, out var updated));
        Assert.Equal(
            source.Replace("design:DataContext=\"{design:DesignInstance local:MigrationParentModel}\"",
                    "design:DataContext=\"{design:DesignInstance local:MigrationParentModel}\" wx:Scope.DataType=\"local:MigrationParentModel\"",
                    StringComparison.Ordinal)
                .Replace("{Binding ParentOnly}", "{wx:Bind ParentOnly, Mode=OneWay}", StringComparison.Ordinal),
            updated);

        var changedSource = source.Replace("local:MigrationParentModel", "local:MigrationAbsentModel", StringComparison.Ordinal);
        Assert.Equal(binding, changedSource.IndexOf("Binding ParentOnly", StringComparison.Ordinal));
        Assert.False(fix.TryApply(changedSource, out var unmodified));
        Assert.Equal(changedSource, unmodified);
        Assert.Null(Find(changedSource));
        Assert.Null(Find(source.Replace("</StackPanel>", "", StringComparison.Ordinal)));
        Assert.Null(Find(updated));

        var originalModel = fixture.Compilation.GetTypeByMetadataName("NativePrepareFixture.MigrationParentModel")!
            .DeclaringSyntaxReferences.Single().SyntaxTree;
        var renamedModel = CSharpSyntaxTree.ParseText(
            originalModel.GetText().ToString().Replace("ParentOnly", "ParentGone", StringComparison.Ordinal));
        var renamedCompilation = fixture.Compilation.ReplaceSyntaxTree(originalModel, renamedModel);
        Assert.Null(WpfBindingMigrationService.FindQuickFix(fixture.Input, renamedCompilation, selection,
            fixture.Options, TestContext.Current.CancellationToken));

        WpfBindingMigrationQuickFix? Find(string text) =>
            WpfBindingMigrationService.FindQuickFix(fixture.Input with { Text = text }, fixture.Compilation, selection,
                fixture.Options, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Does_not_convert_unsupported_binding_options_or_ordinary_excluded_sources()
    {
        var fixture = WpfBindingMigrationTests.PrepareDisplayMigration("""
            <StackPanel>
              <TextBlock Text="{Binding Name, StringFormat='Name: {0}'}" />
              <TextBlock Text="{Binding Missing}" />
              <TextBlock Text="{Binding Name, ElementName=Other}" />
              <TextBox Text="{Binding Name}" />
              <TextBlock Text="{Binding Name}" />
            </StackPanel>
            """);
        foreach (var attr in new[]
        {
            "Binding Name, StringFormat",
            "Binding Missing",
            "Binding Name, ElementName",
            "TextBox Text=\"{Binding Name}"
        })
            Assert.Null(WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation,
                new TextSpan(fixture.Input.Text.IndexOf(attr, StringComparison.Ordinal), attr.Length), fixture.Options,
                TestContext.Current.CancellationToken));

        var textBoxBinding = fixture.Input.Text.IndexOf("<TextBox Text=\"{Binding Name}", StringComparison.Ordinal)
            + "<TextBox Text=\"{".Length;
        Assert.Null(WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation,
            new TextSpan(textBoxBinding, 0), fixture.Options, TestContext.Current.CancellationToken));

        var eligiblePosition = fixture.Input.Text.LastIndexOf("Binding Name", StringComparison.Ordinal);
        Assert.Null(WpfBindingMigrationService.FindQuickFix(fixture.Input with { SourceItemGroup = "Resource" }, fixture.Compilation,
            new TextSpan(eligiblePosition, 0), fixture.Options, TestContext.Current.CancellationToken));
        Assert.NotNull(WpfBindingMigrationService.FindQuickFix(fixture.Input, fixture.Compilation,
            new TextSpan(eligiblePosition, 0), cancellationToken: TestContext.Current.CancellationToken));
    }
}
