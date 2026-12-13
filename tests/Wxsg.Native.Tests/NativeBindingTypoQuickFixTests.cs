using System;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeBindingTypoQuickFixTests
{
    [Theory]
    [InlineData("""
        <TextBlock Text="{wx:Bind Chlid.Name, Mode=OneWay, FallbackValue='Chlid'}" />
        """, "Chlid", "Child", "Child")]
    [InlineData("""
        <TextBlock Text='{wx:Bind Mode=OneWay, FallbackValue=&quot;&#x1F600; Nmae&quot;,
            Path = &quot;Child.N&#x6d;ae&quot;}' />
        """, "N&#x6d;ae", "Name", "Name")]
    [InlineData("""
        <TextBlock Text="{wx:Bind Path='@Nmae'}" />
        """, "@Nmae", "@Name", "Name")]
    [InlineData("""
        <TextBlock xmlns:alias="urn:typed-xaml" Text="{alias:Bind Child.Nme}" />
        """, "Nme", "Name", "Name")]
    public void Changes_only_the_authored_path_member_in_positional_or_named_markup(
        string markup, string originalMember, string replacement, string suggestedMember)
    {
        var fixture = NativeTestSchema.Prepare(markup);
        var source = fixture.Input.Text.ReplaceLineEndings("\r\n");
        fixture = fixture with { Input = fixture.Input with { Text = source } };
        var memberStart = source.IndexOf(originalMember, StringComparison.Ordinal);
        var caret = new TextSpan(memberStart, 0);

        var fix = Find(fixture, caret);
        Assert.NotNull(fix);
        Assert.Equal(suggestedMember, fix.SuggestedMember);
        Assert.False(fix.IsPrefixCompletion);
        Assert.Equal(new WpfBindingMigrationEdit(memberStart, originalMember, replacement), Assert.Single(fix.Edits));
        Assert.Contains("Text=", source.Substring(fix.AttributeSpan.Start, fix.AttributeSpan.Length));
        Assert.True(fix.TryApply(source, out var updated));
        Assert.Equal(source.Remove(memberStart, originalMember.Length).Insert(memberStart, replacement), updated);

        var token = TestContext.Current.CancellationToken;
        var repaired = new WpfNativeBindingCompiler().Prepare(fixture.Input with { Text = updated },
            fixture.Compilation, fixture.Options, token);
        (fixture with { Result = repaired }).AssertSuccess(1);
    }

    [Theory]
    [InlineData("""<GridViewColumn DisplayMemberBinding="{wx:Bind Equipmnt}" />""", "DisplayMemberBinding")]
    [InlineData("""
        <GridViewColumn>
          <GridViewColumn.CellTemplate>
            <DataTemplate><TextBlock Text="{wx:Bind Equipmnt}" /></DataTemplate>
          </GridViewColumn.CellTemplate>
        </GridViewColumn>
        """, "Text")]
    public void Repairs_an_inferred_grid_view_row_binding(string column, string property)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <ListView ItemsSource="{Binding Rows}">
              <ListView.View>
                <GridView>{{column}}</GridView>
              </ListView.View>
            </ListView>
            """, dataType: "local:GridModel", extraSource: """
            namespace NativePrepareFixture;
            public sealed class GridModel : Model
            {
                public CheckoutRow[] Rows => System.Array.Empty<CheckoutRow>();
            }
            public class CheckoutRow : Model
            {
                public string Equipment => "";
            }
            """);
        var source = fixture.Input.Text;
        fixture.AssertFailure("TX0215");
        var memberStart = source.IndexOf("Equipmnt", StringComparison.Ordinal);

        var fix = Find(fixture, new TextSpan(memberStart, 0));

        Assert.NotNull(fix);
        Assert.Equal("Equipment", fix.SuggestedMember);
        Assert.Equal(new WpfBindingMigrationEdit(memberStart, "Equipmnt", "Equipment"), Assert.Single(fix.Edits));
        Assert.StartsWith(property + "=", source.Substring(fix.AttributeSpan.Start, fix.AttributeSpan.Length));
        Assert.True(fix.TryApply(source, out var updated));

        var repaired = new WpfNativeBindingCompiler().Prepare(fixture.Input with { Text = updated },
            fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
        (fixture with { Result = repaired }).AssertSuccess(1);
    }

    [Theory]
    [InlineData("ItemsSource=\"{Binding Rows}\"", "DataGridTextColumn", "Binding", "Equipmnt", "OneWay", "Equipment")]
    [InlineData("wx:DataGrid.RowType=\"local:CheckoutRow\"", "DataGridTextColumn", "Binding", "AssetCdoe", "TwoWay", "AssetCode")]
    [InlineData("wx:Grid.RowType=\"local:CheckoutRow\"", "DataGridTextColumn", "Binding", "AssetCdoe", "TwoWay", "AssetCode")]
    [InlineData("ItemsSource=\"{Binding Rows}\"", "DataGridTextColumn", "ClipboardContentBinding", "AssetCdoe", "TwoWay", "AssetCode")]
    [InlineData("ItemsSource=\"{Binding Rows}\"", "DataGridHyperlinkColumn", "ContentBinding", "Equipmnt", "OneWay", "Equipment")]
    [InlineData("ItemsSource=\"{Binding Rows}\"", "DataGridTextColumn", "Binding", "Equipmnt", "TwoWay", null)]
    [InlineData("ItemsSource=\"{Binding Rows}\"", "DataGridTextColumn", "Binding", "Equipmnt.Missing", "OneWay", null)]
    [InlineData("ItemsSource=\"{Binding UnknownRows}\"", "DataGridTextColumn", "Binding", "Equipmnt", "OneWay", null)]
    public void Repairs_direct_datagrid_column_paths_only_when_the_row_and_mode_support_them(
        string scope, string column, string property, string path, string mode, string? member)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <DataGrid {{scope}}>
              <DataGrid.Columns>
                <{{column}} {{property}}="{wx:Bind Path='{{path}}', Mode={{mode}}}" />
              </DataGrid.Columns>
            </DataGrid>
            """, dataType: "local:GridModel", extraSource: """
            namespace NativePrepareFixture;
            public sealed class GridModel : Model
            {
                public CheckoutRow[] Rows => [];
                public System.Collections.IEnumerable UnknownRows => Rows;
                public string Equipmnt => "";
            }
            public sealed class CheckoutRow : Model
            {
                public string Equipment => "";
                public string AssetCode { get; set; } = "";
            }
            """);
        fixture.AssertFailure("TX0215");
        var source = fixture.Input.Text;
        var start = source.IndexOf(path, StringComparison.Ordinal);
        var fix = Find(fixture, new TextSpan(start, 0));
        if (member is null)
        {
            Assert.Null(fix);
            return;
        }

        Assert.NotNull(fix);
        Assert.Equal(new WpfBindingMigrationEdit(start, path, member), Assert.Single(fix.Edits));
        Assert.True(fix.TryApply(source, out var updated));
        Assert.Equal(source.Remove(start, path.Length).Insert(start, member), updated);
        var repaired = new WpfNativeBindingCompiler().Prepare(fixture.Input with { Text = updated },
            fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
        (fixture with { Result = repaired }).AssertSuccess(1);
    }

    [Fact]
    public void Does_not_offer_a_row_member_fix_for_an_unproven_stock_collection()
    {
        var fixture = NativeTestSchema.Prepare("""
            <ListView ItemsSource="{Binding Rows}">
              <ListView.View><GridView><GridViewColumn DisplayMemberBinding="{wx:Bind Equipmnt}" /></GridView></ListView.View>
            </ListView>
            """, dataType: "local:OpenGridModel", extraSource: """
            namespace NativePrepareFixture;
            public class OpenGridModel { public CheckoutRow[] Rows => []; }
            public sealed class CheckoutRow { public string Equipment => ""; }
            """);

        fixture.AssertFailure("TX0215");
        var caret = fixture.Input.Text.IndexOf("Equipmnt", StringComparison.Ordinal);
        Assert.Null(Find(fixture, new TextSpan(caret, 0)));
    }

    [Fact]
    public void Repairs_only_one_binding_even_when_another_attribute_has_an_error_on_the_same_line()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel><TextBlock Tag="Old" Text="{wx:Bind Child.Nmae}" /><TextBlock Text="{wx:Bind Chlid.Missing}" /></StackPanel>
            """);
        var source = fixture.Input.Text;
        var token = TestContext.Current.CancellationToken;
        var problem = source.IndexOf("Nmae", StringComparison.Ordinal);
        var fix = Find(fixture, new TextSpan(problem, 0));
        Assert.NotNull(fix);
        Assert.Equal("Name", fix.SuggestedMember);
        Assert.True(fix.TryApply(source, out var updated));
        Assert.Contains("{wx:Bind Child.Name}", updated);
        Assert.Contains("{wx:Bind Chlid.Missing}", updated);

        var repaired = new WpfNativeBindingCompiler().Prepare(fixture.Input with { Text = updated },
            fixture.Compilation, fixture.Options, token);
        Assert.False(repaired.Success);
        var remaining = Assert.Single(repaired.Diagnostics, diagnostic => diagnostic.Id == "TX0215");
        Assert.Contains("Chlid.Missing", remaining.Message);

        var changed = source.Replace("Tag=\"Old\"", "Tag=\"New\"", StringComparison.Ordinal);
        Assert.False(fix.TryApply(changed, out var unchanged));
        Assert.Equal(changed, unchanged);
        Assert.Null(Find(fixture, new TextSpan(source.IndexOf("Old", StringComparison.Ordinal), 0)));
        Assert.Null(Find(fixture, new TextSpan(source.IndexOf("Missing", StringComparison.Ordinal), 0)));
    }

    [Theory]
    [InlineData("""<TextBlock Text="{wx:Bind Cest}" />""", "local:TypoModel", "Cest")]
    [InlineData("""<TextBlock Text="{wx:Bind Secre}" />""", "local:TypoModel", "Secre")]
    [InlineData("""<TextBox Text="{wx:Bind Capton}" />""", "local:TypoModel", "Capton")]
    [InlineData("""<TextBlock Text="{Binding Nmae}" />""", "local:Model", "Nmae")]
    [InlineData("""<TextBlock Text="{wx:Bind Nmae}" />""", null, "Nmae")]
    [InlineData("""<TextBlock Text="{wx:Bind Childs[0].Nmae}" />""", "local:TypoModel", "Nmae")]
    public void Suppresses_ties_unsupported_paths_and_unsound_repairs(string markup, string? dataType, string token)
    {
        var fixture = NativeTestSchema.Prepare(markup, dataType: dataType, extraSource: """
            namespace NativePrepareFixture;
            public class TypoModel : Model
            {
                public string Cast => "";
                public string Cost => "";
                public string Caption => "";
                private string Secret => "";
                public ChildModel[] Childs => System.Array.Empty<ChildModel>();
            }
            """);
        var caret = new TextSpan(fixture.Input.Text.IndexOf(token, StringComparison.Ordinal), 0);
        Assert.Null(Find(fixture, caret));
    }

    [Theory]
    [InlineData("Stock", "StockNumber")]
    [InlineData("Cata", null)]
    [InlineData("Rat", null)]
    [InlineData("Sec", null)]
    public void Completes_a_unique_readable_property_using_only_the_authored_scope(string prefix, string? member)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <TextBlock Text="{wx:Bind {{prefix}}}" />
            """, dataType: null, declarations: """wx:Scope.DataType="local:CompletionModel" """, extraSource: """
            namespace NativePrepareFixture;
            public class CompletionModel : Model
            {
                public string StockNumber => throw new System.InvalidOperationException();
                public string CatalogueTitle => "";
                public string CatalogueNumber => "";
                public string Bat => "";
                public string Mat => "";
                public string RatePerHour => "";
                private string Secret => "";
            }
            """);
        var source = fixture.Input.Text;
        var start = source.IndexOf(prefix, source.IndexOf("{wx:Bind ", StringComparison.Ordinal), StringComparison.Ordinal);

        var fix = Find(fixture, new TextSpan(start + prefix.Length, 0));

        if (member is null)
        {
            Assert.Null(fix);
            return;
        }

        Assert.NotNull(fix);
        Assert.Equal(member, fix.SuggestedMember);
        Assert.True(fix.IsPrefixCompletion);
        Assert.Null(Find(fixture, new TextSpan(start - "{wx:Bind ".Length, 0)));
        Assert.Equal(new WpfBindingMigrationEdit(start, prefix, member), Assert.Single(fix.Edits));
        Assert.True(fix.TryApply(source, out var updated));
        Assert.Equal(source.Remove(start, prefix.Length).Insert(start, member), updated);
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0215");
        Assert.DoesNotContain("Did you mean", diagnostic.Message);
    }

    [Theory]
    [InlineData("TextBlock", "Capton", true)]
    [InlineData("TextBox", "Capton", false)]
    [InlineData("TextBlock", "Cest", false)]
    public void Dictionary_corrections_require_a_unique_member_and_a_valid_repaired_binding(
        string control, string typo, bool expectRepair)
    {
        var fixture = NativeTestSchema.Prepare("<Grid />", extraSource: """
            namespace NativePrepareFixture;
            public sealed class Header : Model
            {
                public string Caption => "Heading";
                public string Cast => "";
                public string Cost => "";
            }
            """);
        var source = $$"""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:tx="urn:typed-xaml"
                xmlns:local="clr-namespace:NativePrepareFixture">
              <DataTemplate x:Key="HeaderTemplate" x:DataType="local:Header">
                <{{control}} Text="{tx:Bind {{typo}}}" />
              </DataTemplate>
            </ResourceDictionary>
            """;
        var input = fixture.Input with { Text = source };
        var token = TestContext.Current.CancellationToken;
        var fix = WpfBindingMigrationService.FindTypoFix(input, fixture.Compilation,
            new TextSpan(source.IndexOf(typo, StringComparison.Ordinal), 0), fixture.Options, namespaceOnly: true, token);
        if (!expectRepair)
        {
            Assert.Null(fix);
            return;
        }
        Assert.NotNull(fix);
        Assert.True(fix.TryApply(source, out var repaired));
        Assert.Equal(source.Replace(typo, "Caption"), repaired);
        Assert.True(new WpfNativeBindingCompiler().PrepareResourceDictionary(input with { Text = repaired },
            fixture.Compilation, fixture.Options, token).Success);
    }

    private static WpfBindingMigrationQuickFix? Find(NativeFixture fixture, TextSpan selection) =>
        WpfBindingMigrationService.FindTypoFix(fixture.Input, fixture.Compilation, selection,
            fixture.Options, TestContext.Current.CancellationToken);
}
