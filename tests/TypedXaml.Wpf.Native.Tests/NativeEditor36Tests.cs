using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeEditor36Tests
{
    private const string LocalizationExtraSource = """
        using System.Resources;

        namespace NativePrepareFixture
        {
            public class LocStrings
            {
                public static ResourceManager ResourceManager { get; } = new ResourceManager("LocStrings", typeof(LocStrings).Assembly);

                /// <summary>Looks up a localized string similar to Save changes.</summary>
                public static string SaveButton => ResourceManager.GetString(nameof(SaveButton)) ?? nameof(SaveButton);

                public static string CancelButton => ResourceManager.GetString(nameof(CancelButton)) ?? "Cancel";
                public static string CancelToolTip => "Discard edits";
                public static string Cast => "Cast";
                public static string Cost => "Cost";
                public static int NumericSetting => 42;
                public string InstanceOnly => "ignored";
                internal static string InternalOnly => "hidden";
            }

            public sealed class OrderItem : Model
            {
                public string OrderNumber { get; set; } = "";
            }

            public sealed class MatchVm : Model
            {
                public object? Selected { get; set; }
                public RowState Status { get; set; }
            }

            public enum RowState { Pending, Active, Closed }
        }
        """;

    [Theory]
    [InlineData("""<TextBlock Text="{wx:Loc |}" />""", false, new[] { "CancelButton", "CancelToolTip", "Cast", "Cost", "SaveButton" }, new[] { "ResourceManager", "NumericSetting", "InstanceOnly", "InternalOnly" })]
    [InlineData("""<TextBlock Text="{wx:Loc Sav|}" />""", false, new[] { "SaveButton" }, new[] { "CancelButton", "Cast" })]
    [InlineData("""<TextBlock Text="{wx:Loc Key=Can|}" />""", false, new[] { "CancelButton", "CancelToolTip" }, new[] { "SaveButton" })]
    [InlineData("""<TextBlock Text="{wx:Loc 'Sav|'}" />""", false, new[] { "SaveButton" }, new[] { "CancelButton" })]
    [InlineData("""<TextBlock Text="{wx:Loc Key='Sav|" />""", false, new[] { "SaveButton" }, new[] { "CancelButton" })]
    [InlineData("""<TextBlock Text="{wx:Loc Key = 'Sav|" />""", false, new[] { "SaveButton" }, new[] { "CancelButton" })]
    [InlineData("""<TextBlock Text="{wx:Loc Key='Sav|}" />""", false, new[] { "SaveButton" }, new[] { "CancelButton" })]
    [InlineData("""<TextBlock Text='{wx:Loc "Sav|"' />""", false, new[] { "SaveButton" }, new[] { "CancelButton" })]
    [InlineData("""<TextBlock Text="{wx:Loc &quot;Sav|&quot;}" />""", false, new[] { "SaveButton" }, new[] { "CancelButton" })]
    [InlineData("""<TextBlock Text="{wx:Loc &quot;Sa|" />""", false, new[] { "SaveButton" }, new[] { "CancelButton" })]
    [InlineData("""<TextBlock Text='{wx:Loc &apos;Sa|' />""", false, new[] { "SaveButton" }, new[] { "CancelButton" })]
    [InlineData("""<TextBlock Text="{wx:Loc Sav|" />""", false, new[] { "SaveButton" }, new[] { "CancelButton" })]
    [InlineData("""<TextBlock Text="{Loc Can|}" />""", true, new[] { "CancelButton", "CancelToolTip" }, new[] { "SaveButton" })]
    [InlineData("""<TextBlock Text="{Loc Key=|}" />""", true, new[] { "CancelButton", "CancelToolTip", "Cast", "Cost", "SaveButton" }, new[] { "ResourceManager" })]
    public void Completes_localization_keys_from_active_LocSource(
        string body, bool implicitExtensions, string[] expected, string[] excluded)
    {
        var fixture = NativeTestSchema.Prepare("<Grid />", extraSource: LocalizationExtraSource);
        var xaml = $$"""
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:wx="urn:typed-xaml"
                         xmlns:local="clr-namespace:NativePrepareFixture"
                         x:Class="NativePrepareFixture.View"
                         wx:LocSource="local:LocStrings">
                {{body}}
            </UserControl>
            """;
        var caret = xaml.IndexOf('|');
        var source = xaml.Remove(caret, 1);

        var result = WpfBindingMemberCompletion.Find(
            fixture.Input with { Text = source },
            fixture.Compilation,
            fixture.Options,
            namespaceOnly: false,
            caret: caret,
            cancellationToken: TestContext.Current.CancellationToken,
            implicitProperties: false,
            attributeName: false,
            implicitExtensions: implicitExtensions);

        Assert.NotNull(result);
        foreach (var member in expected)
            Assert.Contains(member, result.Members);
        foreach (var member in excluded)
            Assert.DoesNotContain(member, result.Members);
    }

    [Theory]
    [InlineData("""<TextBlock Text="{wx:Loc Key=&quot;Sav|" />""", true)]
    [InlineData("""<TextBlock Text='{wx:Loc &apos;Sav|}' />""", true)]
    [InlineData("""<TextBlock Text="{wx:Loc &#34;Sav|&#x22;" />""", true)]
    [InlineData("""<TextBlock Text="{wx:Loc 'Sav|&#39;" />""", true)]
    [InlineData("""<TextBlock Text="{wx:Loc &quotSav|" />""", false)]
    [InlineData("""<TextBlock Text="{wx:Loc &quot;Sav|&quo" />""", false)]
    [InlineData("""<TextBlock Text="{wx:Loc &unknown;Sav|" />""", false)]
    [InlineData("""<TextBlock Text="{wx:Loc &quot;Sav|&apos;" />""", false)]
    public void Incomplete_loc_completion_preserves_encoded_delimiters(string body, bool valid)
    {
        var fixture = NativeTestSchema.Prepare("<Grid />", declarations: """wx:LocSource="local:LocStrings" """,
            extraSource: LocalizationExtraSource);
        var text = fixture.Input.Text.Replace("<Grid />", body, StringComparison.Ordinal);
        var caret = text.IndexOf('|');
        var input = fixture.Input with { Text = text.Remove(caret, 1) };
        var result = WpfBindingMemberCompletion.Find(input, fixture.Compilation, fixture.Options, false,
            caret, TestContext.Current.CancellationToken);
        if (!valid)
        {
            Assert.Null(result);
            return;
        }
        Assert.NotNull(result);
        Assert.Equal("SaveButton", Assert.Single(result.Members));
        Assert.Equal(new TextSpan(caret - 3, 3), result.Span);
    }

    [Theory]
    [InlineData("S&#97;v|")]
    [InlineData("Sa|v&#x65;Button")]
    [InlineData("&#83;aveBut|ton")]
    [InlineData("Sav&#x65;|Button")]
    public void Completing_an_encoded_localization_key_replaces_only_its_entire_authored_key(string encoded)
    {
        var fixture = NativeTestSchema.Prepare("<Grid />", declarations: """wx:LocSource="local:LocStrings" """,
            extraSource: LocalizationExtraSource);
        var page = fixture.Input.Text.Replace("<Grid />", """<Button Content="{wx:Loc Key=&quot;  KEY  &quot;}" />""",
            StringComparison.Ordinal);
        var caret = page.IndexOf("KEY", StringComparison.Ordinal) + encoded.IndexOf('|');
        var original = encoded.Replace("|", "", StringComparison.Ordinal);
        var input = fixture.Input with { Text = page.Replace("KEY", original, StringComparison.Ordinal) };
        var completion = WpfBindingMemberCompletion.Find(input, fixture.Compilation, fixture.Options, false, caret,
            TestContext.Current.CancellationToken);
        Assert.NotNull(completion);
        var candidate = Assert.Single(completion.Members);
        Assert.Equal("SaveButton", candidate);
        Assert.Equal(original, input.Text.Substring(completion.Span.Start, completion.Span.Length));
        Assert.Equal(page.Replace("KEY", candidate, StringComparison.Ordinal),
            input.Text.Remove(completion.Span.Start, completion.Span.Length).Insert(completion.Span.Start, candidate));
    }

    [Fact]
    public void Localization_tools_respect_hidden_keys_and_navigate_visible_base_members()
    {
        const string derived = """
            namespace NativePrepareFixture
            {
                public class Derived : LocStrings
                {
                    public new static int SaveButton => 1;
                    public new static string CancelButton => "Derived";
                }
            }
            """;
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <Button Content="{wx:Loc SaveButton}" />
                <Button Content="{wx:Loc CancelButton}" ToolTip="{wx:Loc CancelToolTip}" />
            </StackPanel>
            """, declarations: """wx:LocSource="local:Derived" """, extraSource: LocalizationExtraSource + "\n" + derived);
        fixture.AssertFailure("TX0243");
        var token = TestContext.Current.CancellationToken;
        var references = WpfBindingReferenceService.FindLocalizationReferences(
            fixture.Input, fixture.Compilation, fixture.Options, implicitExtensions: false, token);
        Assert.Equal(new[] { "Derived.CancelButton", "LocStrings.CancelToolTip" },
            references.Select(r => r.Property.ContainingType.Name + "." + r.Property.Name));
        var start = fixture.Input.Text.IndexOf("SaveButton", StringComparison.Ordinal);
        var completion = WpfBindingMemberCompletion.Find(
            fixture.Input, fixture.Compilation, fixture.Options, false, start, token);
        Assert.NotNull(completion);
        Assert.Contains("CancelToolTip", completion.Members);
        Assert.DoesNotContain("SaveButton", completion.Members);
        var typo = fixture.Input with { Text = fixture.Input.Text.Replace("SaveButton", "SaveButon", StringComparison.Ordinal) };
        Assert.Null(WpfBindingMigrationService.FindLocalizationKeyFix(typo, fixture.Compilation, new TextSpan(start, 0),
            fixture.Options, cancellationToken: token));
    }

    [Fact]
    public void Completion_probe_keeps_project_capabilities_separate_on_the_same_compilation()
    {
        var fixture = NativeTestSchema.Prepare("""<Button Content="{wx:Loc SaveButton}" />""",
            declarations: """wx:LocSource="local:LocStrings" """, extraSource: LocalizationExtraSource);
        var at = fixture.Input.Text.IndexOf("SaveButton", StringComparison.Ordinal) + 3;
        WpfBindingMemberCompletion? Complete(bool current) => WpfBindingMemberCompletion.Find(
            fixture.Input, fixture.Compilation, fixture.Options, false, at, TestContext.Current.CancellationToken,
            implicitProperties: false, attributeName: false, implicitExtensions: false,
            supportsGrid35: true, supportsEditor36: current);

        Assert.Equal("SaveButton", Assert.Single(Complete(true)!.Members));
        Assert.Null(Complete(false));
        var restored = Complete(true);
        Assert.NotNull(restored);
        Assert.Equal("SaveButton", fixture.Input.Text.Substring(restored.Span.Start, restored.Span.Length));
    }

    [Fact]
    public void Suppresses_bare_Loc_completion_when_implicit_extensions_disabled()
    {
        var fixture = NativeTestSchema.Prepare("<Grid />", extraSource: LocalizationExtraSource);
        var xaml = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:wx="urn:typed-xaml"
                         xmlns:local="clr-namespace:NativePrepareFixture"
                         x:Class="NativePrepareFixture.View"
                         wx:LocSource="local:LocStrings">
                <TextBlock Text="{Loc Sav|}" />
            </UserControl>
            """;
        var caret = xaml.IndexOf('|');
        var source = xaml.Remove(caret, 1);

        var result = WpfBindingMemberCompletion.Find(
            fixture.Input with { Text = source },
            fixture.Compilation,
            fixture.Options,
            namespaceOnly: false,
            caret: caret,
            cancellationToken: TestContext.Current.CancellationToken,
            implicitProperties: false,
            attributeName: false,
            implicitExtensions: false);

        Assert.Null(result);
    }

    [Fact]
    public void Localization_navigation_uses_only_the_authored_key_even_with_entities_and_nested_scopes()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel xmlns:ui="urn:typed-xaml">
                <Button Content="{ui:Loc Key=&quot;&#32;S&#97;veButton &#32;&quot;}" />
                <Button Content="{}{ui:Loc SaveButton}" />
                <Button xmlns:ui="urn:other" Content="{ui:Loc SaveButton}" />
                <Button Content="{ui:Loc CancelButton}" />
            </StackPanel>
            """, declarations: """wx:LocSource="local:LocStrings" """, extraSource: LocalizationExtraSource);
        var references = WpfBindingReferenceService.FindLocalizationReferences(fixture.Input, fixture.Compilation,
            fixture.Options, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "SaveButton", "CancelButton" }, references.Select(r => r.Key));
        Assert.Equal("S&#97;veButton", fixture.Input.Text.Substring(references[0].KeySpan.Start, references[0].KeySpan.Length));
    }

    [Fact]
    public void Extracts_localization_references_with_default_literals_and_spans()
    {
        var fixture = NativeTestSchema.Prepare("<Grid />", extraSource: LocalizationExtraSource);
        var source = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:tx="urn:typed-xaml"
                         xmlns:local="clr-namespace:NativePrepareFixture"
                         x:Class="NativePrepareFixture.View"
                         tx:LocSource="local:LocStrings">
                <StackPanel>
                    <Button Content="{tx:Loc SaveButton}" />
                    <Button Content="{tx:Loc Key='CancelButton'}" ToolTip="{Loc CancelToolTip}" />
                </StackPanel>
            </UserControl>
            """;

        var refs = WpfBindingReferenceService.FindLocalizationReferences(
            fixture.Input with { Text = source },
            fixture.Compilation,
            fixture.Options,
            implicitExtensions: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(3, refs.Length);

        var save = refs[0];
        Assert.Equal("SaveButton", save.Key);
        Assert.Equal("LocStrings", save.SourceType.Name);
        Assert.Equal("SaveButton", source.Substring(save.KeySpan.Start, save.KeySpan.Length));
        Assert.Equal("{tx:Loc SaveButton}", source.Substring(save.ValueSpan.Start, save.ValueSpan.Length));
        Assert.Null(save.DefaultValue); // Uses nameof(SaveButton), not string literal

        var cancel = refs[1];
        Assert.Equal("CancelButton", cancel.Key);
        Assert.Equal("CancelButton", source.Substring(cancel.KeySpan.Start, cancel.KeySpan.Length));
        Assert.Equal("Cancel", cancel.DefaultValue);

        var tip = refs[2];
        Assert.Equal("CancelToolTip", tip.Key);
        Assert.Equal("CancelToolTip", source.Substring(tip.KeySpan.Start, tip.KeySpan.Length));
        Assert.Equal("Discard edits", tip.DefaultValue);
    }

    [Theory]
    [InlineData("""<Button Content="{tx:Loc SaveButon}" />""", "SaveButon", "SaveButton", false, false)]
    [InlineData("""<Button Content="{tx:Loc Key='savebutton'}" />""", "savebutton", "SaveButton", false, false)]
    [InlineData("""<Button Content="{tx:Loc Key=&quot;  S&#97;veButon&#32;&quot;}" />""", "S&#97;veButon", "SaveButton", false, false)]
    [InlineData("""<Button xmlns:other="urn:typed-xaml" Content="{other:Loc Key=' SaveButon '}" />""", "SaveButon", "SaveButton", false, false)]
    [InlineData("""<Button Content="{Loc CancelButotn}" />""", "CancelButotn", "CancelButton", true, false)]
    [InlineData("""<Button Content="{tx:Loc SaveBu}" />""", "SaveBu", "SaveButton", false, true)]
    public void Repairs_TX0243_unknown_Loc_key_with_closest_suggestion_or_unique_prefix(
        string body, string typo, string expectedKey, bool implicitExtensions, bool expectedPrefix)
    {
        var fixture = NativeTestSchema.Prepare("<Grid />", extraSource: LocalizationExtraSource);
        var source = $$"""
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:tx="urn:typed-xaml"
                         xmlns:local="clr-namespace:NativePrepareFixture"
                         x:Class="NativePrepareFixture.View"
                         tx:LocSource="local:LocStrings">
                {{body}}
            </UserControl>
            """;
        var typoStart = source.IndexOf(typo, StringComparison.Ordinal);
        var input = fixture.Input with { Text = source };
        var token = TestContext.Current.CancellationToken;

        var fix = WpfBindingMigrationService.FindLocalizationKeyFix(
            input, fixture.Compilation, new TextSpan(typoStart + 1, 0),
            fixture.Options, namespaceOnly: false, implicitExtensions: implicitExtensions, token);

        Assert.NotNull(fix);
        Assert.Equal(expectedKey, fix.SuggestedLocalizationKey);
        Assert.Equal(expectedPrefix, fix.IsPrefixCompletion);
        var edit = Assert.Single(fix.Edits);
        Assert.Equal(new WpfBindingMigrationEdit(typoStart, typo, expectedKey), edit);
        Assert.True(fix.TryApply(source, out var updated));
        Assert.False(fix.TryApply(source + " ", out _));
        Assert.Equal(source.Remove(typoStart, typo.Length).Insert(typoStart, expectedKey), updated);

        var repaired = new WpfNativeBindingCompiler(useBatchedValidation: false, implicitProperties: false,
            implicitExtensions: implicitExtensions).Prepare(input with { Text = updated }, fixture.Compilation, fixture.Options, token);
        Assert.True(repaired.Success, string.Join(Environment.NewLine, repaired.Diagnostics.Select(d => d.Message)));
    }

    [Theory]
    [InlineData("""<Button Content="{tx:Loc Cest}" />""", "Cest")]      // tie between Cast and Cost
    [InlineData("""<Button Content="{tx:Loc Cancel}" />""", "Cancel")]  // ambiguous prefix: CancelButton vs CancelToolTip
    [InlineData("""<Button Content="{tx:Loc Unknown}" />""", "Unknown")] // no close match
    [InlineData("""<Button Content="{}{tx:Loc SaveButon}" />""", "SaveButon")]
    [InlineData("""<Button Content="{Binding Source={tx:Loc SaveButon}}" />""", "SaveButon")]
    [InlineData("""<Button xmlns:tx="urn:other" Content="{tx:Loc SaveButon}" />""", "SaveButon")]
    public void Suppresses_TX0243_fix_for_ambiguous_or_distant_keys(string body, string typo)
    {
        var fixture = NativeTestSchema.Prepare("<Grid />", extraSource: LocalizationExtraSource);
        var source = $$"""
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:tx="urn:typed-xaml"
                         xmlns:local="clr-namespace:NativePrepareFixture"
                         x:Class="NativePrepareFixture.View"
                         tx:LocSource="local:LocStrings">
                {{body}}
            </UserControl>
            """;
        var typoStart = source.IndexOf(typo, StringComparison.Ordinal);

        var fix = WpfBindingMigrationService.FindLocalizationKeyFix(
            fixture.Input with { Text = source }, fixture.Compilation, new TextSpan(typoStart, 0),
            fixture.Options, namespaceOnly: false, implicitExtensions: false, TestContext.Current.CancellationToken);

        Assert.Null(fix);
    }

    [Theory]
    [InlineData("""<Grid><tx:|</Grid>""", new[] { "Match", "Switch", "If", "For", "Await" }, new[] { "Case", "Default" })]
    [InlineData("""<Grid xmlns:ui.local="urn:typed-xaml"><ui.local:Ma|</Grid>""", new[] { "Match" }, new[] { "Case", "Default" })]
    [InlineData("""<Grid xmlns:ui="urn:typed&#45;xaml"><ui:Ma|</Grid>""", new[] { "Match" }, new[] { "Case", "Default" })]
    [InlineData("""<Grid><Grid xmlns:tx="urn:other" /><tx:Ma|</Grid>""", new[] { "Match" }, new[] { "Case", "Default" })]
    [InlineData("""<Grid><TextBlock Text="unfinished><tx:Ma|</Grid>""", new[] { "Match" }, new[] { "Case", "Default" })]
    [InlineData("""<local:DataGrid><tx:|</local:DataGrid>""", new[] { "Match" }, new[] { "Column" })]
    [InlineData("""<local:ContentControl><tx:|</local:ContentControl>""", new[] { "Match" }, new[] { "Match.Cases" })]
    [InlineData("""<tx:Match Value="{tx:Bind Selected}"><tx:|</tx:Match>""", new[] { "When", "Default" }, new[] { "Case", "Match" })]
    [InlineData("""<tx:Match Value="{tx:Bind Selected}"><tx:Default><TextBlock /></tx:Default><tx:|</tx:Match>""", new[] { "When" }, new[] { "Default" })]
    [InlineData("""<tx:Match Value="{tx:Bind Selected}"><tx:|<tx:Default><TextBlock /></tx:Default></tx:Match>""", new[] { "When" }, new[] { "Default" })]
    [InlineData("""<tx:Match Value="{tx:Bind Selected}"><tx:|><tx:Default><TextBlock Text="x" /></tx:Default></tx:Match>""", new[] { "When" }, new[] { "Default" })]
    [InlineData("""<tx:Match Value="{tx:Bind Selected}"><tx:|When Type="local:OrderItem"><tx:Default /></tx:When></tx:Match>""", new[] { "When", "Default" }, new[] { "Case" })]
    [InlineData("""<tx:Match><tx:|<tx:When><tx:Match><tx:Default /></tx:Match></tx:When></tx:Match>""", new[] { "When", "Default" }, new[] { "Case" })]
    [InlineData("""<tx:Match><tx:|<tx:Default xmlns:tx="urn:other" /></tx:Match>""", new[] { "When", "Default" }, new[] { "Case" })]
    [InlineData("""<tx:Match><tx:Def|ault><Grid /></tx:Default></tx:Match>""", new[] { "Default" }, new[] { "When" })]
    [InlineData("""<tx:Await><tx:|<!-- <tx:Error /> --><tx:Loaded><Grid /></tx:Loaded></tx:Await>""", new[] { "Loading", "Error" }, new[] { "Loaded" })]
    [InlineData("""<ContentControl><tx:Match.Cases><tx:|<tx:Case /></tx:Match.Cases></ContentControl>""", new[] { "Case" }, new[] { "Default" })]
    [InlineData("""<ContentControl><tx:Match.Cases><tx:|><tx:Case When="True" Template="{StaticResource A}" /><tx:Default Template="{StaticResource B}" /></tx:Match.Cases></ContentControl>""", new[] { "Case" }, new[] { "Default" })]
    [InlineData("""<tx:Switch Value="{tx:Bind Status}"><tx:|</tx:Switch>""", new[] { "Case", "Default" }, new[] { "When", "Match" })]
    [InlineData("""<ContentControl><tx:Match.Cases><tx:|</tx:Match.Cases></ContentControl>""", new[] { "Case", "Default" }, new[] { "When" })]
    [InlineData("""<tx:Match |""", new[] { "Value" }, new[] { "Type", "Is" })]
    [InlineData("""<tx:Match Value="{tx:Bind Selected}"><tx:When |""", new[] { "Type" }, new[] { "Value", "Is" })]
    [InlineData("""<tx:Switch Value="{tx:Bind Status}"><tx:Case |""", new[] { "Is" }, new[] { "When", "Template" })]
    [InlineData("""<ContentControl><tx:Match.Cases><tx:Case |""", new[] { "Template", "When" }, new[] { "Is" })]
    [InlineData("""<ContentControl><tx:Match.Cases><tx:Default |""", new[] { "Template" }, new[] { "When", "Is" })]
    public void Completes_36_control_flow_elements_and_attributes(
        string body, string[] expected, string[] excluded)
    {
        var fixture = NativeTestSchema.Prepare("<Grid />", extraSource: LocalizationExtraSource);
        var xaml = $$"""
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:tx="urn:typed-xaml"
                         xmlns:local="clr-namespace:NativePrepareFixture"
                         x:Class="NativePrepareFixture.View"
                         x:DataType="local:MatchVm">
                {{body}}
            </UserControl>
            """;
        var caret = xaml.IndexOf('|');
        var source = xaml.Remove(caret, 1);

        var result = WpfBindingMemberCompletion.Find(
            fixture.Input with { Text = source },
            fixture.Compilation,
            fixture.Options,
            namespaceOnly: false,
            caret: caret,
            cancellationToken: TestContext.Current.CancellationToken,
            implicitProperties: false,
            attributeName: true,
            implicitExtensions: false);

        Assert.NotNull(result);
        foreach (var member in expected)
            Assert.Contains(member, result.Members);
        foreach (var member in excluded)
            Assert.DoesNotContain(member, result.Members);
    }

    [Fact]
    public void Syntax_suggestions_respect_shadowed_aliases_branch_order_and_unfinished_values()
    {
        var fixture = NativeTestSchema.Prepare("<Grid />");
        var token = TestContext.Current.CancellationToken;
        WpfBindingMemberCompletion? Complete(string text, bool dictionary = false)
        {
            var caret = text.IndexOf('|');
            return WpfTypedXamlSyntaxCompletion.TryComplete(fixture.Input with { Text = text.Remove(caret, 1) },
                fixture.Compilation, fixture.Options, dictionary, caret, token);
        }
        Assert.Null(Complete("""<Grid xmlns:t="urn:typed-xaml"><Grid xmlns:t="urn:other"><t:|</Grid></Grid>"""));
        Assert.Null(Complete("""<Grid xmlns:t="urn:typed-xaml"><!-- <t:| --> </Grid>"""));
        Assert.Null(Complete("""<Grid xmlns:t="urn:typed-xaml"><![CDATA[ <t:| ]]></Grid>"""));
        Assert.Null(Complete("""<Grid xmlns:t="urn:typed-xaml"><t:Match Value= |></Grid>"""));
        Assert.Null(Complete("""<Grid xmlns:t="urn:typed-xaml"><t:Match Value=" |"></Grid>"""));
        Assert.Null(Complete("""<Grid xmlns:t="urn:typed-xaml"><t:Match Va|lue:bad="x"/></Grid>"""));
        Assert.Null(Complete("""<Grid xmlns:t="urn:typed-xaml"><t:|</Grid>""", dictionary: true));
        Assert.Null(Complete("""
            <ContentControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:t="urn:typed-xaml">
                <t:Match.Cases><t:Case /><t:Default /><t:|</t:Match.Cases>
            </ContentControl>
            """));
        Assert.Null(Complete("""<Grid xmlns:t="urn:typed-xaml" xmlns:u="urn:typed-xaml" u:LocSource="local:Strings" t:| />"""));
        Assert.Equal("LocSource", Assert.Single(Complete("""
            <ResourceDictionary xmlns="urn:other" xmlns:t="urn:typed-xaml" xmlns:tx="urn:other" tx:LocSource="other" t:| />
            """, dictionary: true)!.Members));
        Assert.Null(Complete("""
            <tx:Match xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:tx="urn:typed-xaml">
                <tx:De|><tx:Default><TextBlock Text="x" /></tx:Default>
            </tx:Match>
            """));
        Assert.Null(Complete("""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:tx="urn:typed-xaml">
                <tx:Style TargetType="Slider"><tx:When | /></tx:Style>
            </ResourceDictionary>
            """, dictionary: true));
        Assert.Null(Complete("""
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:tx="urn:typed-xaml">
                <UserControl.Resources>
                    <tx:Style TargetType="Slider"><tx:When | /></tx:Style>
                </UserControl.Resources>
            </UserControl>
            """));
    }

    [Fact]
    public void Completes_root_ThemeGroup_and_LocSource_directives_only_on_valid_roots()
    {
        var fixture = NativeTestSchema.Prepare("<Grid />", extraSource: LocalizationExtraSource);
        var token = TestContext.Current.CancellationToken;

        var viewXaml = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:tx="urn:typed-xaml"
                         x:Class="NativePrepareFixture.View"
                         tx:|>
                <Grid />
            </UserControl>
            """;
        var viewCaret = viewXaml.IndexOf('|');
        var viewResult = WpfBindingMemberCompletion.Find(
            fixture.Input with { Text = viewXaml.Remove(viewCaret, 1) },
            fixture.Compilation, fixture.Options, namespaceOnly: false, caret: viewCaret,
            cancellationToken: token, implicitProperties: false, attributeName: true);
        Assert.NotNull(viewResult);
        Assert.Contains("LocSource", viewResult.Members);
        Assert.DoesNotContain("ThemeGroup", viewResult.Members);

        var dictXaml = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:tx="urn:typed-xaml"
                                tx:|>
            </ResourceDictionary>
            """;
        var dictCaret = dictXaml.IndexOf('|');
        var dictResult = WpfBindingMemberCompletion.Find(
            fixture.Input with { Text = dictXaml.Remove(dictCaret, 1) },
            fixture.Compilation, fixture.Options, namespaceOnly: true, caret: dictCaret,
            cancellationToken: token, implicitProperties: false, attributeName: true);
        Assert.NotNull(dictResult);
        Assert.Contains("ThemeGroup", dictResult.Members);
        Assert.Contains("LocSource", dictResult.Members);

        var childXaml = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:tx="urn:typed-xaml"
                         x:Class="NativePrepareFixture.View">
                <Grid tx:| />
            </UserControl>
            """;
        var childCaret = childXaml.IndexOf('|');
        var childResult = WpfBindingMemberCompletion.Find(
            fixture.Input with { Text = childXaml.Remove(childCaret, 1) },
            fixture.Compilation, fixture.Options, namespaceOnly: false, caret: childCaret,
            cancellationToken: token, implicitProperties: false, attributeName: true);
        Assert.Null(childResult);
    }

    [Fact]
    public void Provides_hover_info_for_Match_Case_Default_ThemeGroup_and_LocSource()
    {
        var fixture = NativeTestSchema.Prepare("<Grid />", extraSource: LocalizationExtraSource);
        var token = TestContext.Current.CancellationToken;

        var viewSource = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:tx="urn:typed-xaml"
                         xmlns:local="clr-namespace:NativePrepareFixture"
                         x:Class="NativePrepareFixture.View"
                         x:DataType="local:MatchVm"
                         tx:LocSource="local:LocStrings">
                <StackPanel>
                    <tx:Match Value="{tx:Bind Selected}">
                        <tx:When Type="local:OrderItem">
                            <TextBlock Text="{tx:Bind OrderNumber}" />
                        </tx:When>
                        <tx:Default>
                            <TextBlock Text="None" />
                        </tx:Default>
                    </tx:Match>
                    <tx:Switch Value="{tx:Bind Status}">
                        <tx:Case Is="Active">
                            <TextBlock Text="Active" />
                        </tx:Case>
                        <tx:Default>
                            <TextBlock Text="Other" />
                        </tx:Default>
                    </tx:Switch>
                </StackPanel>
            </UserControl>
            """;
        var viewInput = fixture.Input with { Text = viewSource };

        var locSourceHover = WpfTypedXamlSyntaxCompletion.TryHover(viewInput, fixture.Compilation, fixture.Options,
            viewSource.IndexOf("tx:LocSource", StringComparison.Ordinal) + 3, token);
        Assert.NotNull(locSourceHover);
        Assert.Equal("tx:LocSource", viewSource.Substring(locSourceHover.Value.Span.Start, locSourceHover.Value.Span.Length));
        Assert.Contains("NativePrepareFixture.LocStrings", locSourceHover.Value.Content);
        Assert.Contains("5 keys", locSourceHover.Value.Content);

        var matchHover = WpfTypedXamlSyntaxCompletion.TryHover(viewInput, fixture.Compilation, fixture.Options,
            viewSource.IndexOf("tx:Match", StringComparison.Ordinal) + 3, token);
        Assert.NotNull(matchHover);
        Assert.Equal("tx:Match", viewSource.Substring(matchHover.Value.Span.Start, matchHover.Value.Span.Length));
        Assert.Contains("runtime type", matchHover.Value.Content);

        var caseHover = WpfTypedXamlSyntaxCompletion.TryHover(viewInput, fixture.Compilation, fixture.Options,
            viewSource.IndexOf("tx:Case", StringComparison.Ordinal) + 3, token);
        Assert.NotNull(caseHover);
        Assert.Equal("tx:Case", viewSource.Substring(caseHover.Value.Span.Start, caseHover.Value.Span.Length));
        Assert.Contains("tx:Switch", caseHover.Value.Content);

        var switchAt = viewSource.IndexOf("tx:Switch", StringComparison.Ordinal);
        Assert.Contains("tx:Case", WpfTypedXamlSyntaxCompletion.TryHover(viewInput, fixture.Compilation,
            fixture.Options, switchAt + 4, token)!.Value.Content);
        Assert.Contains("tx:Switch.Value", WpfTypedXamlSyntaxCompletion.TryHover(viewInput, fixture.Compilation,
            fixture.Options, viewSource.IndexOf("Value", switchAt, StringComparison.Ordinal) + 2, token)!.Value.Content);
        Assert.Contains("tx:Case", WpfTypedXamlSyntaxCompletion.TryHover(viewInput, fixture.Compilation,
            fixture.Options, viewSource.IndexOf("</tx:Switch>", StringComparison.Ordinal) + 5, token)!.Value.Content);

        var matchDefaultHover = WpfTypedXamlSyntaxCompletion.TryHover(viewInput, fixture.Compilation, fixture.Options,
            viewSource.IndexOf("tx:Default", StringComparison.Ordinal) + 3, token);
        Assert.NotNull(matchDefaultHover);
        Assert.Equal("tx:Default", viewSource.Substring(matchDefaultHover.Value.Span.Start, matchDefaultHover.Value.Span.Length));
        Assert.Contains("tx:Match", matchDefaultHover.Value.Content);

        var dictSource = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:tx="urn:typed-xaml"
                                tx:ThemeGroup="AppTheme &amp; Palette">
            </ResourceDictionary>
            """;
        var themeHover = WpfTypedXamlSyntaxCompletion.TryHover(fixture.Input with { Text = dictSource },
            fixture.Compilation, fixture.Options, dictSource.IndexOf("tx:ThemeGroup", StringComparison.Ordinal) + 3, token);
        Assert.NotNull(themeHover);
        Assert.Equal("tx:ThemeGroup", dictSource.Substring(themeHover.Value.Span.Start, themeHover.Value.Span.Length));
        Assert.Contains("TX0242", themeHover.Value.Content);
        Assert.Contains("AppTheme & Palette", themeHover.Value.Content);
    }

    [Fact]
    public void Direct_explanations_recognize_direct_DataTriggers_and_direct_DataGrid_columns()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <ListBox ItemsSource="{Bind Rows}">
                    <ListBox.ItemTemplate>
                        <DataTemplate>
                            <TextBlock Text="{Bind Name}">
                                <TextBlock.Style>
                                    <Style TargetType="TextBlock">
                                        <Style.Triggers>
                                            <DataTrigger Binding="{Bind IsOverdue}" Value="True">
                                                <Setter Property="Foreground" Value="Red" />
                                            </DataTrigger>
                                        </Style.Triggers>
                                    </Style>
                                </TextBlock.Style>
                            </TextBlock>
                        </DataTemplate>
                    </ListBox.ItemTemplate>
                </ListBox>
                <DataGrid ItemsSource="{Bind Rows}">
                    <Column Bind="Name" />
                    <Column Bind="Price" Format="N2" />
                    <Column Bind="Owner.Name" />
                </DataGrid>
            </StackPanel>
            """, dataType: "local:GridAndTriggerVm", extraSource: """
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class GridAndTriggerRow : INotifyPropertyChanged
            {
                public string Name { get; set; } = "";
                public decimal Price { get; set; }
                public bool IsOverdue { get; set; }
                public GridAndTriggerRow? Owner { get; set; }
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            public sealed class GridAndTriggerVm
            {
                public ObservableCollection<GridAndTriggerRow> Rows { get; } = new();
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);

        fixture.AssertSuccess(7);

        var explanations = ImmutableArray.CreateBuilder<WpfBindingExplanation>();
        var refs = WpfBindingReferenceService.FindPropertyReferences(
            fixture.Input, fixture.Compilation, fixture.Options,
            TestContext.Current.CancellationToken,
            directOnly: false, implicitExtensions: true, implicitProperties: true,
            explanations: explanations);

        var built = explanations.ToImmutable();
        var triggerExp = Assert.Single(built, e => e.ReasonCode == "direct-data-trigger");
        Assert.Equal("Direct", triggerExp.Engine);
        Assert.Equal("{Bind IsOverdue}", fixture.Input.Text.Substring(triggerExp.Span.Start, triggerExp.Span.Length));
        Assert.Contains("IsOverdue", triggerExp.Message);
        Assert.Contains("Foreground", triggerExp.Message);

        // Property reference for IsOverdue must still be recorded for hover/navigation!
        Assert.Contains(refs, r => r.Property.Name == "IsOverdue" && triggerExp.Span.Contains(r.Span));

        var colExps = built.Where(e => e.ReasonCode == "direct-column").ToArray();
        Assert.Equal(3, colExps.Length);
        Assert.All(colExps, e => Assert.Equal("Direct", e.Engine));
        Assert.Contains(colExps, e => e.Message.Contains("Name") && !e.Message.Contains("format"));
        Assert.Contains(colExps, e => e.Message.Contains("Price") && e.Message.Contains("N2"));
        var nested = Assert.Single(colExps, e => e.Message.Contains("Owner.Name"));
        Assert.Equal("Owner.Name", fixture.Input.Text.Substring(nested.Span.Start, nested.Span.Length));
        var nestedRefs = refs.Where(item => nested.Span.Contains(item.Span)).ToArray();
        Assert.Equal(new[] { "Owner", "Name" }, nestedRefs.Select(item => item.Property.Name));
        Assert.All(nestedRefs, item => Assert.Equal(item.Property.Name,
            fixture.Input.Text.Substring(item.Span.Start, item.Span.Length)));

        var oldExplanations = ImmutableArray.CreateBuilder<WpfBindingExplanation>();
        var oldRefs = WpfBindingReferenceService.FindPropertyReferences(
            fixture.Input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken,
            directOnly: false, implicitExtensions: true, implicitProperties: true, explanations: oldExplanations,
            supportsEditor36: false);
        Assert.DoesNotContain(oldExplanations, e => e.ReasonCode is "direct-column" or "direct-data-trigger");
        Assert.Contains(oldExplanations, e => e.Span == nested.Span && e.Engine == "WPF");
        Assert.Contains(oldExplanations, e => e.Span == triggerExp.Span && e.Engine == "WPF");
        Assert.Equal(refs.Select(item => item.Span), oldRefs.Select(item => item.Span));
    }

    [Fact]
    public void Repairs_TX0242_missing_theme_resource_by_inserting_peer_entry_and_clearing_diagnostic()
    {
        var fixture = NativeTestSchema.Prepare("<Grid />");
        var token = TestContext.Current.CancellationToken;
        var lightSource =
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\r\n" +
            "                    xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\r\n" +
            "                    xmlns:tx=\"urn:typed-xaml\"\r\n" +
            "                    tx:ThemeGroup=\"AppTheme\">\r\n" +
            "    <SolidColorBrush x:Key=\"AccentBrush\" Color=\"#0078D4\" />\r\n" +
            "    <LinearGradientBrush x:Key=\"HeroBrush\" StartPoint=\"0,0\" EndPoint=\"1,1\">\r\n" +
            "        <GradientStop Color=\"#0078D4\" Offset=\"0\" />\r\n" +
            "        <GradientStop Color=\"#005A9E\" Offset=\"1\" />\r\n" +
            "    </LinearGradientBrush>\r\n" +
            "    <SolidColorBrush x:Key=\"SurfaceBrush\" Color=\"#FFFFFF\" />\r\n" +
            "</ResourceDictionary>";
        var darkSource =
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\n" +
            "                    xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n" +
            "                    xmlns:tx=\"urn:typed-xaml\"\n" +
            "                    tx:ThemeGroup=\"AppTheme\">\n" +
            "  <SolidColorBrush x:Key=\"SurfaceBrush\" Color=\"#1E1E1E\" />\n" +
            "</ResourceDictionary>";

        var light = new XamlFileInput("Themes/Light.xaml", "Themes/Light.xaml", "Page", lightSource);
        var dark = new XamlFileInput("Themes/Dark.xaml", "Themes/Dark.xaml", "Page", darkSource);

        // Caret on a child element should not offer the root TX0242 insert action.
        var childPos = darkSource.IndexOf("SurfaceBrush", StringComparison.Ordinal);
        Assert.Null(WpfBindingMigrationService.FindThemeParityFix(
            dark, new[] { light, dark }, fixture.Compilation, new TextSpan(childPos, 0), fixture.Options, token));

        // First quick fix inserts AccentBrush with 2-space indent and LF line endings.
        var rootCaret = darkSource.IndexOf("tx:ThemeGroup", StringComparison.Ordinal) + 3;
        var firstFix = WpfBindingMigrationService.FindThemeParityFix(
            dark, new[] { light, dark }, fixture.Compilation, new TextSpan(rootCaret, 0), fixture.Options, token);
        Assert.NotNull(firstFix);
        Assert.Equal("AccentBrush", firstFix.SuggestedThemeResource);
        Assert.Equal("Light.xaml", firstFix.SuggestedThemeSource);
        Assert.Single(firstFix.Edits);
        Assert.False(firstFix.TryApply(darkSource + " ", out _));
        Assert.True(firstFix.TryApply(darkSource, out var updatedOnce));
        Assert.Equal(
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\n" +
            "                    xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n" +
            "                    xmlns:tx=\"urn:typed-xaml\"\n" +
            "                    tx:ThemeGroup=\"AppTheme\">\n" +
            "  <SolidColorBrush x:Key=\"SurfaceBrush\" Color=\"#1E1E1E\" />\n" +
            "  <SolidColorBrush x:Key=\"AccentBrush\" Color=\"#0078D4\" />\n" +
            "</ResourceDictionary>",
            updatedOnce);

        // Second quick fix inserts the multi-line HeroBrush with normalized 2-space indentation and LF newlines.
        var darkOnce = dark with { Text = updatedOnce };
        var secondFix = WpfBindingMigrationService.FindThemeParityFix(
            darkOnce, new[] { light }, fixture.Compilation, new TextSpan(1, 0), fixture.Options, token);
        Assert.NotNull(secondFix);
        Assert.Equal("HeroBrush", secondFix.SuggestedThemeResource);
        Assert.Equal("Light.xaml", secondFix.SuggestedThemeSource);
        Assert.Single(secondFix.Edits);
        Assert.True(secondFix.TryApply(updatedOnce, out var updatedTwice));
        Assert.Equal(
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\n" +
            "                    xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n" +
            "                    xmlns:tx=\"urn:typed-xaml\"\n" +
            "                    tx:ThemeGroup=\"AppTheme\">\n" +
            "  <SolidColorBrush x:Key=\"SurfaceBrush\" Color=\"#1E1E1E\" />\n" +
            "  <SolidColorBrush x:Key=\"AccentBrush\" Color=\"#0078D4\" />\n" +
            "  <LinearGradientBrush x:Key=\"HeroBrush\" StartPoint=\"0,0\" EndPoint=\"1,1\">\n" +
            "      <GradientStop Color=\"#0078D4\" Offset=\"0\" />\n" +
            "      <GradientStop Color=\"#005A9E\" Offset=\"1\" />\n" +
            "  </LinearGradientBrush>\n" +
            "</ResourceDictionary>",
            updatedTwice);

        var parser = WpfBindingMigrationService.CreateParser(fixture.Compilation, fixture.Options);
        var lightDoc = parser.Parse(light).Document!;
        var updatedDarkDoc = parser.Parse(dark with { Text = updatedTwice }).Document!;
        Assert.Empty(WpfNativeThemeParity.Analyze(new[] { lightDoc, updatedDarkDoc }, fixture.Compilation, token));
        Assert.Null(WpfBindingMigrationService.FindThemeParityFix(
            dark with { Text = updatedTwice }, new[] { light }, fixture.Compilation, new TextSpan(1, 0), fixture.Options, token));
    }

    [Fact]
    public void Expands_self_closing_theme_dictionary_when_inserting_missing_resource()
    {
        var fixture = NativeTestSchema.Prepare("<Grid />");
        var token = TestContext.Current.CancellationToken;
        var light = new XamlFileInput("Themes/Light.xaml", "Themes/Light.xaml", "Page",
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" xmlns:tx=\"urn:typed-xaml\" tx:ThemeGroup=\"AppTheme\">\r\n" +
            "    <SolidColorBrush x:Key=\"AccentBrush\" Color=\"#0078D4\" />\r\n" +
            "</ResourceDictionary>");
        var darkSource =
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" xmlns:tx=\"urn:typed-xaml\" tx:ThemeGroup=\"AppTheme\" />";
        var dark = new XamlFileInput("Themes/Dark.xaml", "Themes/Dark.xaml", "Page", darkSource);

        var fix = WpfBindingMigrationService.FindThemeParityFix(
            dark, new[] { light }, fixture.Compilation, new TextSpan(1, 0), fixture.Options, token);

        Assert.NotNull(fix);
        Assert.Equal("AccentBrush", fix.SuggestedThemeResource);
        Assert.Equal("Light.xaml", fix.SuggestedThemeSource);
        Assert.Single(fix.Edits);
        Assert.True(fix.TryApply(darkSource, out var updated));
        Assert.Equal(
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" xmlns:tx=\"urn:typed-xaml\" tx:ThemeGroup=\"AppTheme\">\r\n" +
            "    <SolidColorBrush x:Key=\"AccentBrush\" Color=\"#0078D4\" />\r\n" +
            "</ResourceDictionary>",
            updated);

        var parser = WpfBindingMigrationService.CreateParser(fixture.Compilation, fixture.Options);
        var lightDoc = parser.Parse(light).Document!;
        var updatedDarkDoc = parser.Parse(dark with { Text = updated }).Document!;
        Assert.Empty(WpfNativeThemeParity.Analyze(new[] { lightDoc, updatedDarkDoc }, fixture.Compilation, token));
    }

    [Fact]
    public void Suppresses_TX0242_insert_fix_for_incompatible_types_and_undeclared_prefixes()
    {
        var fixture = NativeTestSchema.Prepare("<Grid />");
        var token = TestContext.Current.CancellationToken;

        // Incompatible-type TX0242 must NOT offer an insert fix.
        var lightType = new XamlFileInput("Themes/Light.xaml", "Themes/Light.xaml", "Page",
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" xmlns:tx=\"urn:typed-xaml\" tx:ThemeGroup=\"AppTheme\">\n" +
            "    <SolidColorBrush x:Key=\"SurfaceBrush\" Color=\"White\" />\n" +
            "</ResourceDictionary>");
        var darkConflictSource =
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" xmlns:tx=\"urn:typed-xaml\" tx:ThemeGroup=\"AppTheme\">\n" +
            "    <Color x:Key=\"SurfaceBrush\">Black</Color>\n" +
            "</ResourceDictionary>";
        var darkConflict = new XamlFileInput("Themes/Dark.xaml", "Themes/Dark.xaml", "Page", darkConflictSource);

        var parser = WpfBindingMigrationService.CreateParser(fixture.Compilation, fixture.Options);
        var parityErrors = WpfNativeThemeParity.Analyze(
            new[] { parser.Parse(lightType).Document!, parser.Parse(darkConflict).Document! },
            fixture.Compilation, token);
        Assert.Single(parityErrors, d => d.Id == "TX0242" && d.Message.Contains("incompatible types", StringComparison.Ordinal));
        Assert.Null(WpfBindingMigrationService.FindThemeParityFix(
            darkConflict, new[] { lightType }, fixture.Compilation, new TextSpan(1, 0), fixture.Options, token));
        Assert.Null(WpfBindingMigrationService.FindThemeParityFix(
            darkConflict, new[] { lightType }, fixture.Compilation,
            new TextSpan(darkConflictSource.IndexOf("Color", StringComparison.Ordinal), 0), fixture.Options, token));

        // Undeclared XML namespace prefix on the target dictionary must not emit broken XML.
        var lightWithSys = new XamlFileInput("Themes/Light.xaml", "Themes/Light.xaml", "Page",
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" " +
            "xmlns:tx=\"urn:typed-xaml\" " +
            "xmlns:sys=\"clr-namespace:System;assembly=mscorlib\" " +
            "tx:ThemeGroup=\"AppTheme\">\n" +
            "    <sys:Double x:Key=\"BodyFontSize\">14</sys:Double>\n" +
            "</ResourceDictionary>");
        var darkWithoutSys = new XamlFileInput("Themes/Dark.xaml", "Themes/Dark.xaml", "Page",
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" " +
            "xmlns:tx=\"urn:typed-xaml\" " +
            "tx:ThemeGroup=\"AppTheme\">\n" +
            "</ResourceDictionary>");
        Assert.Null(WpfBindingMigrationService.FindThemeParityFix(
            darkWithoutSys, new[] { lightWithSys }, fixture.Compilation, new TextSpan(1, 0), fixture.Options, token));

        // When one missing key uses an undeclared prefix and another is compatible, offer the compatible key.
        var lightMixed = lightWithSys with
        {
            Text = lightWithSys.Text.Replace(
                "</ResourceDictionary>",
                "    <SolidColorBrush x:Key=\"AccentBrush\" Color=\"#0078D4\" />\n</ResourceDictionary>",
                StringComparison.Ordinal)
        };
        var mixedFix = WpfBindingMigrationService.FindThemeParityFix(
            darkWithoutSys, new[] { lightMixed }, fixture.Compilation, new TextSpan(1, 0), fixture.Options, token);
        Assert.NotNull(mixedFix);
        Assert.Equal("AccentBrush", mixedFix.SuggestedThemeResource);
        Assert.Equal("Light.xaml", mixedFix.SuggestedThemeSource);
    }
}
