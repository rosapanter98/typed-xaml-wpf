using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.Text;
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
        Assert.Equal(source.Remove(typoStart, typo.Length).Insert(typoStart, expectedKey), updated);

        var repaired = new WpfNativeBindingCompiler(useBatchedValidation: false, implicitProperties: false,
            implicitExtensions: implicitExtensions).Prepare(input with { Text = updated }, fixture.Compilation, fixture.Options, token);
        Assert.True(repaired.Success, string.Join(Environment.NewLine, repaired.Diagnostics.Select(d => d.Message)));
    }

    [Theory]
    [InlineData("""<Button Content="{tx:Loc Cest}" />""", "Cest")]      // tie between Cast and Cost
    [InlineData("""<Button Content="{tx:Loc Cancel}" />""", "Cancel")]  // ambiguous prefix: CancelButton vs CancelToolTip
    [InlineData("""<Button Content="{tx:Loc Unknown}" />""", "Unknown")] // no close match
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
    [InlineData("""<tx:Match Value="{tx:Bind Selected}"><tx:|</tx:Match>""", new[] { "When", "Default" }, new[] { "Case", "Match" })]
    [InlineData("""<tx:Match Value="{tx:Bind Selected}"><tx:Default><TextBlock /></tx:Default><tx:|</tx:Match>""", new[] { "When" }, new[] { "Default" })]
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

        var matchDefaultHover = WpfTypedXamlSyntaxCompletion.TryHover(viewInput, fixture.Compilation, fixture.Options,
            viewSource.IndexOf("tx:Default", StringComparison.Ordinal) + 3, token);
        Assert.NotNull(matchDefaultHover);
        Assert.Equal("tx:Default", viewSource.Substring(matchDefaultHover.Value.Span.Start, matchDefaultHover.Value.Span.Length));
        Assert.Contains("tx:Match", matchDefaultHover.Value.Content);

        var dictSource = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:tx="urn:typed-xaml"
                                tx:ThemeGroup="AppTheme">
            </ResourceDictionary>
            """;
        var themeHover = WpfTypedXamlSyntaxCompletion.TryHover(fixture.Input with { Text = dictSource },
            fixture.Compilation, fixture.Options, dictSource.IndexOf("tx:ThemeGroup", StringComparison.Ordinal) + 3, token);
        Assert.NotNull(themeHover);
        Assert.Equal("tx:ThemeGroup", dictSource.Substring(themeHover.Value.Span.Start, themeHover.Value.Span.Length));
        Assert.Contains("TX0242", themeHover.Value.Content);
        Assert.Contains("AppTheme", themeHover.Value.Content);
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
                public event PropertyChangedEventHandler? PropertyChanged;
            }
            public sealed class GridAndTriggerVm
            {
                public ObservableCollection<GridAndTriggerRow> Rows { get; } = new();
            }
            """, implicitProperties: true, implicitExtensions: true, directBindings: true);

        fixture.AssertSuccess(6);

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
        Assert.Equal(2, colExps.Length);
        Assert.All(colExps, e => Assert.Equal("Direct", e.Engine));
        Assert.Contains(colExps, e => e.Message.Contains("Name") && !e.Message.Contains("format"));
        Assert.Contains(colExps, e => e.Message.Contains("Price") && e.Message.Contains("N2"));
    }
}
