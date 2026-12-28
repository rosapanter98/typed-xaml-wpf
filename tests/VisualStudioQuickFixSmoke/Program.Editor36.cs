using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.VisualStudio;

internal static partial class Program
{
    private const string Editor36ExtraSource = """
        namespace QuickFixFixture
        {
            public sealed class AppStrings
            {
                public static System.Resources.ResourceManager ResourceManager { get; } =
                    new System.Resources.ResourceManager("AppStrings", typeof(AppStrings).Assembly);

                /// <summary>Looks up a localized string similar to Save changes.</summary>
                public static string SaveButton => ResourceManager.GetString(nameof(SaveButton)) ?? nameof(SaveButton);

                public static string CancelButton => ResourceManager.GetString(nameof(CancelButton)) ?? "Cancel";
                public static string CancelToolTip => "Discard unsaved edits";
                public static string Cast => "Cast";
                public static string Cost => "Cost";
            }

            public sealed class DirectGridRow : System.ComponentModel.INotifyPropertyChanged
            {
                /// <summary>Display name of the row.</summary>
                public string Title { get; set; } = "";
                public decimal Amount { get; set; }
                /// <summary>True when the loan is overdue.</summary>
                public bool IsOverdue { get; set; }
                public bool IsArchived { get; set; }
                public DirectGridRow Owner => this;
                public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
            }

            public sealed class Direct36Vm : System.ComponentModel.INotifyPropertyChanged
            {
                public System.Collections.ObjectModel.ObservableCollection<DirectGridRow> Items { get; } =
                    new System.Collections.ObjectModel.ObservableCollection<DirectGridRow>();
                public object Selected { get; set; }
                public RecordStatus Status { get; set; }
                public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
            }
        }
        """;

    private static async Task VerifyEditor36Async()
    {
        var token = CancellationToken.None;
        using var workspace = new AdhocWorkspace();
        var root = AppContext.BaseDirectory;
        var path = Path.Combine(root, "Editor36.xaml");
        var owner = Path.Combine(root, "Editor36.csproj");
        var (solution, id, sourceId, configId) = AddProject(workspace.CurrentSolution, owner, path, EditorXaml,
            CreateConfig(path, itemGroup: "WxsgNativePage"));
        solution = solution.WithDocumentText(sourceId, SourceText.From(ModelSource + Environment.NewLine + Editor36ExtraSource));

        Project MakeProject(bool implicitExtensions = false, bool implicitProperties = false,
            bool directBindings = false, bool report = false, string itemGroup = "WxsgNativePage", bool editor36 = true,
            bool editor37 = false)
        {
            var cfg = CreateConfig(path, itemGroup: itemGroup, implicitProperties: implicitProperties,
                implicitExtensions: implicitExtensions, grid35: true).Replace("is_global = true", $"""
                is_global = true
                {(editor36 ? "build_property._TypedXamlSupportsEditor36 = true" : "")}
                {(editor37 ? "build_property._TypedXamlSupportsEditor37 = true" : "")}
                build_property.TypedXamlDirectBindings = {directBindings}
                build_property.TypedXamlDirectBindingsReport = {report}
                """);
            return solution.WithAnalyzerConfigDocumentText(configId, SourceText.From(cfg)).GetProject(id)!;
        }

        // 1. Trigger checks for {tx:Loc} / {Loc} and 3.6 syntax elements/attributes.
        Require(XamlBindingMemberCompletionProvider.InTypedAttribute("Button Content=\"{tx:Loc ", typedCharacter: true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("Button Content=\"{tx:Loc Key=", typedCharacter: true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("Button Content=\"{tx:Loc Key = '", typedCharacter: true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("Button Content=\"{tx:Loc Key=&quot;", typedCharacter: true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("Button Content=\"{tx:Loc &#x27;", typedCharacter: true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("Button Content=\"{tx:Loc Key=&amp;", typedCharacter: true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("Button Content=\"{tx:Loc Key=&quot;Name&quot;", typedCharacter: true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("Button Content=\"{tx:Loc WrongKey=", typedCharacter: true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("Button Content=\"{}{tx:Loc ", typedCharacter: true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("Button Content=\"{Loc ", typedCharacter: true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("Button Content=\"{Loc Key='", typedCharacter: true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("Button Content=\"{Loc SaveButton, ", typedCharacter: true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("Button Content=\"{tx:Loc SaveButton, Owner.", typedCharacter: true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("Button Content=\"{tx:Loc Sav", typedCharacter: false),
            "Expected {tx:Loc}/{Loc} completion triggers.");

        Require(XamlBindingMemberCompletionProvider.TryGetTrigger("tx:", typedCharacter: true, out var elemAttr) && elemAttr &&
            XamlBindingMemberCompletionProvider.TryGetTrigger("ui.local:", typedCharacter: true, out elemAttr) && elemAttr &&
            !XamlBindingMemberCompletionProvider.TryGetTrigger("UserControl xmlns:", typedCharacter: true, out _) &&
            XamlBindingMemberCompletionProvider.TryGetTrigger("tx:Ma", typedCharacter: false, out elemAttr) && elemAttr &&
            !XamlBindingMemberCompletionProvider.TryGetTrigger("tx:Ma", typedCharacter: true, out _) &&
            XamlBindingMemberCompletionProvider.TryGetTrigger("UserControl tx:", typedCharacter: true, out elemAttr) && elemAttr &&
            XamlBindingMemberCompletionProvider.TryGetTrigger("UserControl tx:Loc", typedCharacter: false, out elemAttr) && elemAttr &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("tx:", typedCharacter: true),
            "Expected prefixed 3.6 element/attribute completion triggers.");

        // 2. {tx:Loc} and {Loc} completions
        var explicitProject = MakeProject(implicitExtensions: false);
        var compactProject = MakeProject(implicitExtensions: true, implicitProperties: true);
        var previousProject = MakeProject(implicitExtensions: true, implicitProperties: true, directBindings: true, editor36: false);

        const string locPageTemplate = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:tx="urn:typed-xaml"
                         xmlns:local="clr-namespace:QuickFixFixture"
                         x:Class="QuickFixFixture.View"
                         tx:LocSource="local:AppStrings">
                BODY
            </UserControl>
            """;

        async Task CheckLocCompletion(Project proj, string body, string[] expected, params string[] excluded)
        {
            var markup = locPageTemplate.Replace("BODY", body);
            var at = markup.IndexOf('|');
            var list = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { proj }, new[] { owner },
                path, markup.Remove(at, 1), at, token, attributeName: false).ConfigureAwait(false);
            var members = list?.Members.ToArray() ?? Array.Empty<string>();
            Require(expected.All(members.Contains) && !excluded.Any(members.Contains),
                $"Unexpected {{Loc}} completion for {body}: [{string.Join(", ", members)}]");
        }

        await CheckLocCompletion(explicitProject, """<Button Content="{tx:Loc |}" />""",
            new[] { "SaveButton", "CancelButton", "CancelToolTip" }, "ResourceManager").ConfigureAwait(false);
        await CheckLocCompletion(explicitProject, """<Button Content="{tx:Loc Key=Can|}" />""",
            new[] { "CancelButton", "CancelToolTip" }, "SaveButton").ConfigureAwait(false);
        await CheckLocCompletion(explicitProject, """<Button Content="{tx:Loc Sav|" />""",
            new[] { "SaveButton" }, "CancelButton").ConfigureAwait(false);
        await CheckLocCompletion(explicitProject, """<Button Content="{tx:Loc Key='Sav|" />""",
            new[] { "SaveButton" }, "CancelButton").ConfigureAwait(false);
        await CheckLocCompletion(explicitProject, """<Button Content="{tx:Loc Key=&quot;S&#97;v|&quot;}" />""",
            new[] { "SaveButton" }, "CancelButton").ConfigureAwait(false);
        await CheckLocCompletion(compactProject, """<Button Content="{Loc Can|}" />""",
            new[] { "CancelButton", "CancelToolTip" }, "SaveButton").ConfigureAwait(false);
        await CheckLocCompletion(explicitProject, """<Button Content="{Loc Can|}" />""",
            Array.Empty<string>(), "CancelButton").ConfigureAwait(false);
        await CheckLocCompletion(previousProject, """<Button Content="{tx:Loc Sav|}" />""",
            Array.Empty<string>(), "SaveButton").ConfigureAwait(false);

        var formatProject = MakeProject(implicitExtensions: true, implicitProperties: true, editor37: true);
        const string formatBody = """<Button x:DataType="local:DirectGridRow" Content="{tx:Loc SaveButton, Owner.Title}" />""";
        var memberBody = formatBody.Replace("Owner.Title", "Owner.|");
        await CheckLocCompletion(formatProject, memberBody, new[] { "Title", "Amount" }, "SaveButton").ConfigureAwait(false);
        await CheckLocCompletion(formatProject, formatBody.Replace("tx:Loc SaveButton, Owner.Title", "Loc SaveButton, |"),
            new[] { "Owner", "Amount" }, "SaveButton").ConfigureAwait(false);
        await CheckLocCompletion(compactProject, memberBody, Array.Empty<string>(), "Title", "Amount").ConfigureAwait(false);
        await CheckLocCompletion(compactProject, formatBody.Replace("SaveButton", "Sav|"),
            Array.Empty<string>(), "SaveButton").ConfigureAwait(false);

        // 3. {tx:Loc} / {Loc} Quick Info hover & Go to Definition
        var locHoverPage = locPageTemplate.Replace("BODY",
            """<StackPanel><Button Content="{tx:Loc SaveButton}" /><Button Content="{Loc CancelButton}" ToolTip="{tx:Loc Key='CancelToolTip'}" /></StackPanel>""");

        var saveKeyPos = locHoverPage.IndexOf("SaveButton", StringComparison.Ordinal);
        var saveHover = await XamlPropertyQuickInfoProvider.FindAsync(new[] { compactProject }, new[] { owner },
            path, locHoverPage, saveKeyPos + 2, token).ConfigureAwait(false);
        Require(saveHover is { } saveInfo &&
            locHoverPage.Substring(saveInfo.Span.Start, saveInfo.Span.Length) == "SaveButton" &&
            saveInfo.Content.Contains("string AppStrings.SaveButton") &&
            saveInfo.Content.Contains("Looks up a localized string similar to Save changes.") &&
            saveInfo.Content.Contains("AppStrings.ResourceManager"),
            "Unexpected {tx:Loc} XML-doc hover: " + saveHover?.Content);

        var locKeywordPos = locHoverPage.IndexOf("{tx:Loc SaveButton}", StringComparison.Ordinal) + 4;
        var locKeywordHover = await XamlPropertyQuickInfoProvider.FindAsync(new[] { compactProject }, new[] { owner },
            path, locHoverPage, locKeywordPos, token).ConfigureAwait(false);
        Require(locKeywordHover is { } kwInfo &&
            locHoverPage.Substring(kwInfo.Span.Start, kwInfo.Span.Length) == "{tx:Loc SaveButton}" &&
            kwInfo.Content.Contains("string AppStrings.SaveButton"),
            "Hovering tx:Loc keyword should show localization summary: " + locKeywordHover?.Content);

        var cancelKeyPos = locHoverPage.IndexOf("CancelButton", StringComparison.Ordinal);
        var cancelHover = await XamlPropertyQuickInfoProvider.FindAsync(new[] { compactProject }, new[] { owner },
            path, locHoverPage, cancelKeyPos + 1, token).ConfigureAwait(false);
        Require(cancelHover is { } cancelInfo &&
            cancelInfo.Content.Contains("string AppStrings.CancelButton") &&
            cancelInfo.Content.Contains("Default: \"Cancel\""),
            "Unexpected bare {Loc} hover with default literal: " + cancelHover?.Content);

        var locDef = await XamlBindingNavigation.FindDefinitionAsync(new[] { compactProject }, new[] { owner },
            path, locHoverPage, new TextSpan(saveKeyPos + 1, 0), token).ConfigureAwait(false);
        Require(locDef is not null && locDef.Text.ToString(locDef.Span) == "SaveButton",
            "Go to Definition on {tx:Loc SaveButton} should navigate to AppStrings.SaveButton.");
        Require(await XamlBindingNavigation.FindDefinitionAsync(new[] { previousProject }, new[] { owner },
            path, locHoverPage, new TextSpan(saveKeyPos + 1, 0), token).ConfigureAwait(false) is null &&
            await XamlPropertyQuickInfoProvider.FindAsync(new[] { previousProject }, new[] { owner },
                path, locHoverPage, saveKeyPos + 2, token).ConfigureAwait(false) is null,
            "A project missing the 3.6 capability must not get localization navigation or Quick Info.");

        var formatted = locPageTemplate.Replace("BODY", formatBody);
        var argumentPosition = formatted.IndexOf("Title", StringComparison.Ordinal) + 1;
        var argumentHover = await XamlPropertyQuickInfoProvider.FindAsync(new[] { formatProject }, new[] { owner },
            path, formatted, argumentPosition, token).ConfigureAwait(false);
        var argumentDefinition = await XamlBindingNavigation.FindDefinitionAsync(new[] { formatProject }, new[] { owner },
            path, formatted, new TextSpan(argumentPosition, 0), token).ConfigureAwait(false);
        Require(argumentHover is { } argumentInfo && argumentInfo.Content.Contains("Display name of the row.") &&
            formatted.Substring(argumentInfo.Span.Start, argumentInfo.Span.Length) == "Title" &&
            argumentDefinition is not null && argumentDefinition.Text.ToString(argumentDefinition.Span) == "Title",
            "Formatted localization must navigate to the argument property on hover and F12: " + argumentHover?.Content);
        Require(await XamlBindingNavigation.FindDefinitionAsync(new[] { compactProject }, new[] { owner },
                path, formatted, new TextSpan(argumentPosition, 0), token).ConfigureAwait(false) is null &&
            await XamlPropertyQuickInfoProvider.FindAsync(new[] { compactProject }, new[] { owner },
                path, formatted, argumentPosition, token).ConfigureAwait(false) is null,
            "3.6 must not show 3.7 format argument navigation or Quick Info.");

        // 4. TX0243 Quick Fix for unknown {tx:Loc} / {Loc} keys
        var locTypoPage = locPageTemplate.Replace("BODY", """<Button Content="{tx:Loc SaveButon}" />""");
        var typoOffset = locTypoPage.IndexOf("SaveButon", StringComparison.Ordinal);
        var locFix = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(new[] { explicitProject }, new[] { owner },
            path, locTypoPage, new TextSpan(typoOffset + 2, 0), token).ConfigureAwait(false);
        Require(locFix is { SuggestedLocalizationKey: "SaveButton", IsPrefixCompletion: false } &&
            locFix.TryApply(locTypoPage, out var locRepaired) &&
            locRepaired == locTypoPage.Replace("SaveButon", "SaveButton"),
            "Expected TX0243 quick fix for SaveButon -> SaveButton.");

        var bareLocTypoPage = locPageTemplate.Replace("BODY", """<Button Content="{Loc CancelButotn}" />""");
        var bareTypoOffset = bareLocTypoPage.IndexOf("CancelButotn", StringComparison.Ordinal);
        var bareLocFix = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(new[] { compactProject }, new[] { owner },
            path, bareLocTypoPage, new TextSpan(bareTypoOffset, 0), token).ConfigureAwait(false);
        Require(bareLocFix is { SuggestedLocalizationKey: "CancelButton" } &&
            bareLocFix.TryApply(bareLocTypoPage, out var bareLocRepaired) &&
            bareLocRepaired == bareLocTypoPage.Replace("CancelButotn", "CancelButton"),
            "Expected TX0243 quick fix for bare {Loc CancelButotn} -> CancelButton.");

        var ambiguousLocPage = locPageTemplate.Replace("BODY", """<Button Content="{tx:Loc Cest}" />""");
        var ambigFix = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(new[] { explicitProject }, new[] { owner },
            path, ambiguousLocPage, new TextSpan(ambiguousLocPage.IndexOf("Cest", StringComparison.Ordinal), 0), token).ConfigureAwait(false);
        Require(ambigFix is null, "Tied TX0243 key typo must not offer an ambiguous quick fix.");
        Require(await XamlBindingQuickFixProvider.FindProjectFixAsync(previousProject, path, locTypoPage,
            new TextSpan(typoOffset + 2, 0), token).ConfigureAwait(false) is null,
            "A project missing the 3.6 capability must not get a TX0243 quick fix.");
        var missingPrefix = locTypoPage.Replace("xmlns:tx=\"urn:typed-xaml\"", "");
        var missingAt = new TextSpan(missingPrefix.IndexOf("SaveButon", StringComparison.Ordinal), 0);
        Require(await XamlBindingQuickFixProvider.FindProjectFixAsync(explicitProject, path, missingPrefix,
                    missingAt, token).ConfigureAwait(false) is { ImportsTypedNamespace: true } &&
                await XamlBindingQuickFixProvider.FindProjectFixAsync(previousProject, path, missingPrefix,
                    missingAt, token).ConfigureAwait(false) is null,
            "Only a 3.6 compiler supports importing a namespace for tx:Loc.");

        var formatTypo = formatted.Replace("SaveButton", "SaveButon");
        var formatAt = new TextSpan(formatTypo.IndexOf("SaveButon", StringComparison.Ordinal) + 1, 0);
        var formatFix = await XamlBindingQuickFixProvider.FindProjectFixAsync(formatProject, path, formatTypo,
            formatAt, token).ConfigureAwait(false);
        Require(formatFix is { SuggestedLocalizationKey: "SaveButton" } &&
                formatFix.TryApply(formatTypo, out var formatRepaired) && formatRepaired == formatted &&
                await XamlBindingQuickFixProvider.FindProjectFixAsync(compactProject, path, formatTypo,
                    formatAt, token).ConfigureAwait(false) is null,
            "Only a 3.7 compiler supports key corrections in formatted lookups.");
        var formatMissing = formatted.Replace("xmlns:tx=\"urn:typed-xaml\"", "");
        var importAt = new TextSpan(formatMissing.IndexOf("SaveButton", StringComparison.Ordinal), 0);
        Require(await XamlBindingQuickFixProvider.FindProjectFixAsync(formatProject, path, formatMissing,
                    importAt, token).ConfigureAwait(false) is { ImportsTypedNamespace: true } &&
                await XamlBindingQuickFixProvider.FindProjectFixAsync(compactProject, path, formatMissing,
                    importAt, token).ConfigureAwait(false) is null,
            "Only a 3.7 compiler supports importing a namespace for formatted lookups.");

        // 5. 3.6 XAML syntax completions (tx:Match, tx:Case, tx:Default, tx:ThemeGroup, tx:LocSource)
        async Task CheckSyntaxCompletion(Project proj, string xamlWithPipe, string[] expected, params string[] excluded)
        {
            var at = xamlWithPipe.IndexOf('|');
            var list = await XamlBindingMemberCompletionProvider.FindMembersAsync(new[] { proj }, new[] { owner },
                path, xamlWithPipe.Remove(at, 1), at, token, attributeName: true).ConfigureAwait(false);
            var members = list?.Members.ToArray() ?? Array.Empty<string>();
            Require(expected.All(members.Contains) && !excluded.Any(members.Contains),
                $"Unexpected syntax completion: [{string.Join(", ", members)}]");
        }

        await CheckSyntaxCompletion(explicitProject,
            locPageTemplate.Replace("BODY", "<Grid><tx:|</Grid>"),
            new[] { "Match", "Switch", "If", "For", "Await" }, "Case", "Default").ConfigureAwait(false);
        await CheckSyntaxCompletion(previousProject, locPageTemplate.Replace("BODY", "<Grid><tx:|</Grid>"),
            Array.Empty<string>(), "Match", "LocSource").ConfigureAwait(false);
        await CheckSyntaxCompletion(explicitProject,
            locPageTemplate.Replace("BODY", """<tx:Match Value="{tx:Bind Selected}"><tx:|</tx:Match>"""),
            new[] { "When", "Default" }, "Case").ConfigureAwait(false);
        await CheckSyntaxCompletion(explicitProject,
            locPageTemplate.Replace("BODY", """<tx:Switch Value="{tx:Bind Status}"><tx:|</tx:Switch>"""),
            new[] { "Case", "Default" }, "When").ConfigureAwait(false);
        await CheckSyntaxCompletion(explicitProject,
            locPageTemplate.Replace("BODY", """<tx:Match |"""),
            new[] { "Value" }, "Type").ConfigureAwait(false);
        await CheckSyntaxCompletion(explicitProject,
            locPageTemplate.Replace("BODY", """<tx:Match Value="{tx:Bind Selected}"><tx:When |"""),
            new[] { "Type" }, "Value").ConfigureAwait(false);
        await CheckSyntaxCompletion(explicitProject,
            locPageTemplate.Replace("BODY", """<tx:Switch Value="{tx:Bind Status}"><tx:Case |"""),
            new[] { "Is" }, "When").ConfigureAwait(false);

        var dictProject = MakeProject(itemGroup: "WxsgNativeResourceDictionary");
        await CheckSyntaxCompletion(dictProject, """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:tx="urn:typed-xaml"
                                tx:|>
            </ResourceDictionary>
            """, new[] { "ThemeGroup", "LocSource" }).ConfigureAwait(false);

        // 6. 3.6 XAML syntax Quick Info hover
        var syntaxHoverPage = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:tx="urn:typed-xaml"
                         xmlns:local="clr-namespace:QuickFixFixture"
                         x:Class="QuickFixFixture.View"
                         x:DataType="local:Direct36Vm"
                         tx:LocSource="local:AppStrings">
                <StackPanel>
                    <tx:Match Value="{tx:Bind Selected}">
                        <tx:When Type="local:DirectGridRow">
                            <TextBlock Text="{tx:Bind Title}" />
                        </tx:When>
                        <tx:Default>
                            <TextBlock Text="Empty" />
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

        async Task CheckSyntaxHover(Project proj, string pageText, string tokenText, string expectedSubstring)
        {
            var pos = pageText.IndexOf(tokenText, StringComparison.Ordinal) + Math.Min(3, tokenText.Length - 1);
            var info = await XamlPropertyQuickInfoProvider.FindAsync(new[] { proj }, new[] { owner },
                path, pageText, pos, token).ConfigureAwait(false);
            Require(info is { } hit && hit.Content.Contains(expectedSubstring),
                $"Expected hover containing '{expectedSubstring}' for '{tokenText}', got: {info?.Content}");
        }

        await CheckSyntaxHover(explicitProject, syntaxHoverPage, "tx:LocSource", "QuickFixFixture.AppStrings (5 keys)").ConfigureAwait(false);
        await CheckSyntaxHover(explicitProject, syntaxHoverPage, "tx:Match", "runtime type").ConfigureAwait(false);
        await CheckSyntaxHover(explicitProject, syntaxHoverPage, "tx:Switch", "tx:Case").ConfigureAwait(false);
        await CheckSyntaxHover(explicitProject, syntaxHoverPage, "tx:Case", "tx:Switch").ConfigureAwait(false);
        await CheckSyntaxHover(explicitProject, syntaxHoverPage, "tx:Default", "tx:Match").ConfigureAwait(false);
        Require(await XamlPropertyQuickInfoProvider.FindAsync(new[] { previousProject }, new[] { owner },
            path, syntaxHoverPage, syntaxHoverPage.IndexOf("tx:Match", StringComparison.Ordinal) + 3, token)
            .ConfigureAwait(false) is null, "A project missing the 3.6 capability must not get tx:Match Quick Info.");

        var themeDict = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:tx="urn:typed-xaml"
                                tx:ThemeGroup="AppTheme">
            </ResourceDictionary>
            """;
        await CheckSyntaxHover(dictProject, themeDict, "tx:ThemeGroup", "TX0242").ConfigureAwait(false);
        await CheckSyntaxHover(dictProject, themeDict, "tx:ThemeGroup", "AppTheme").ConfigureAwait(false);

        // 7. Direct-engine hover badges for compiled direct DataTriggers and direct DataGrid columns
        var direct36Page = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:tx="urn:typed-xaml"
                         xmlns:local="clr-namespace:QuickFixFixture"
                         x:Class="QuickFixFixture.View"
                         x:DataType="local:Direct36Vm">
                <StackPanel>
                    <ListBox ItemsSource="{Bind Items}">
                        <ListBox.ItemTemplate>
                            <DataTemplate>
                                <TextBlock Text="{Bind Title}">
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
                    <ItemsControl ItemsSource="{Bind Items}">
                        <ItemsControl.ItemTemplate>
                            <DataTemplate DataType="{x:Type local:DirectGridRow}">
                                <TextBlock x:Name="StatusText" />
                                <DataTemplate.Triggers>
                                    <MultiDataTrigger>
                                        <MultiDataTrigger.Conditions>
                                            <Condition Binding="{tx:Bind Path=IsOverdue}" Value="True" />
                                            <Condition Binding="{Bind IsArchived}" Value="False" />
                                        </MultiDataTrigger.Conditions>
                                        <Setter TargetName="StatusText" Property="Foreground" Value="Red" />
                                    </MultiDataTrigger>
                                </DataTemplate.Triggers>
                            </DataTemplate>
                        </ItemsControl.ItemTemplate>
                    </ItemsControl>
                    <DataGrid ItemsSource="{Bind Items}">
                        <Column Bind="Title" />
                        <Column Bind="Amount" Format="N2" />
                        <Column Bind="Owner.Title" />
                    </DataGrid>
                </StackPanel>
            </UserControl>
            """;

        var directBadgeProject = MakeProject(implicitExtensions: true, implicitProperties: true, directBindings: true, report: false);
        var directReportProject = MakeProject(implicitExtensions: true, implicitProperties: true, directBindings: true, report: true);
        var stockProject = MakeProject(implicitExtensions: true, implicitProperties: true, directBindings: false, report: false);

        var overduePos = direct36Page.IndexOf("IsOverdue", StringComparison.Ordinal);
        var triggerBadge = await XamlPropertyQuickInfoProvider.FindAsync(new[] { directBadgeProject }, new[] { owner },
            path, direct36Page, overduePos + 1, token).ConfigureAwait(false);
        Require(triggerBadge is { } tb &&
            tb.Content.Contains("True when the loan is overdue.") &&
            tb.Content.Contains("Direct binding (DataTrigger)") &&
            !tb.Content.Contains("[direct-data-trigger]"),
            "Direct DataTrigger must show concise Direct binding (DataTrigger) badge. " + triggerBadge?.Content);

        var triggerBindPos = direct36Page.IndexOf("{Bind IsOverdue}", StringComparison.Ordinal) + 2;
        var triggerKwBadge = await XamlPropertyQuickInfoProvider.FindAsync(new[] { directBadgeProject }, new[] { owner },
            path, direct36Page, triggerBindPos, token).ConfigureAwait(false);
        Require(triggerKwBadge is { } tkw &&
            direct36Page.Substring(tkw.Span.Start, tkw.Span.Length) == "{Bind IsOverdue}" &&
            tkw.Content == "Direct binding (DataTrigger)",
            "Hovering Bind on direct DataTrigger must show Direct binding (DataTrigger). " + triggerKwBadge?.Content);

        var triggerReport = await XamlPropertyQuickInfoProvider.FindAsync(new[] { directReportProject }, new[] { owner },
            path, direct36Page, overduePos + 1, token).ConfigureAwait(false);
        Require(triggerReport is { } tr &&
            tr.Content.Contains("[direct-data-trigger]") &&
            tr.Content.Contains("Foreground"),
            "Report mode must include [direct-data-trigger] details. " + triggerReport?.Content);

        var triggerStock = await XamlPropertyQuickInfoProvider.FindAsync(new[] { stockProject }, new[] { owner },
            path, direct36Page, overduePos + 1, token).ConfigureAwait(false);
        Require(triggerStock is { } ts &&
            ts.Content.Contains("True when the loan is overdue.") &&
            !ts.Content.Contains("Direct binding"),
            "Disabled direct bindings must not show DataTrigger badge. " + triggerStock?.Content);

        foreach (var operand in new[] { "Path=IsOverdue", "IsArchived" })
        {
            var offset = direct36Page.IndexOf(operand, StringComparison.Ordinal) + operand.Length - 1;
            var info = await XamlPropertyQuickInfoProvider.FindAsync(new[] { directReportProject }, new[] { owner },
                path, direct36Page, offset, token).ConfigureAwait(false);
            Require(info is { } condition && condition.Content.Contains("[direct-data-trigger]") &&
                condition.Content.Contains("Foreground") && condition.Content.Contains("DirectGridRow."),
                "Direct MultiDataTrigger condition must preserve property hover and target. " + info?.Content);
            var definition = await XamlBindingNavigation.FindDefinitionAsync(new[] { directReportProject }, new[] { owner },
                path, direct36Page, new TextSpan(offset, 0), token).ConfigureAwait(false);
            Require(definition is not null && definition.Text.ToString(definition.Span) == operand.Split('=').Last(),
                "MultiDataTrigger conditions must navigate to the corresponding source property.");
        }

        var directColPos = direct36Page.IndexOf("Bind=\"Title\"", StringComparison.Ordinal) + "Bind=\"".Length;
        var colBadge = await XamlPropertyQuickInfoProvider.FindAsync(new[] { directBadgeProject }, new[] { owner },
            path, direct36Page, directColPos + 1, token).ConfigureAwait(false);
        Require(colBadge is { } cb &&
            cb.Content.Contains("Display name of the row.") &&
            cb.Content.Contains("Direct binding (DataGrid column)") &&
            !cb.Content.Contains("[direct-column]"),
            "Direct DataGrid column must show concise Direct binding (DataGrid column) badge. " + colBadge?.Content);

        var fmtColPos = direct36Page.IndexOf("Bind=\"Amount\"", StringComparison.Ordinal) + "Bind=\"".Length;
        var fmtColReport = await XamlPropertyQuickInfoProvider.FindAsync(new[] { directReportProject }, new[] { owner },
            path, direct36Page, fmtColPos + 1, token).ConfigureAwait(false);
        Require(fmtColReport is { } fcr &&
            fcr.Content.Contains("[direct-column]") &&
            fcr.Content.Contains("N2"),
            "Direct formatted DataGrid column report must include [direct-column] and format. " + fmtColReport?.Content);

        var dottedColPos = direct36Page.IndexOf("Bind=\"Owner.Title\"", StringComparison.Ordinal) + "Bind=\"Owner.".Length;
        var dottedColBadge = await XamlPropertyQuickInfoProvider.FindAsync(new[] { directBadgeProject }, new[] { owner },
            path, direct36Page, dottedColPos + 1, token).ConfigureAwait(false);
        Require(dottedColBadge is { } dcb &&
            dcb.Content.Contains("Direct binding (DataGrid column)") &&
            dcb.Content.Contains("Display name of the row."),
            "Observable dotted column must show the leaf property and direct badge. " + dottedColBadge?.Content);
        var dottedOwner = await XamlPropertyQuickInfoProvider.FindAsync(new[] { directReportProject }, new[] { owner },
            path, direct36Page, dottedColPos - 3, token).ConfigureAwait(false);
        Require(dottedOwner is { } ownerInfo && ownerInfo.Content.Contains("DirectGridRow.Owner") &&
            ownerInfo.Content.Contains("[direct-column]") && ownerInfo.Content.Contains("Owner.Title"),
            "Observable dotted paths should report the complete path even on their first member. " + dottedOwner?.Content);
        foreach (var offset in new[] { overduePos + 1, directColPos + 1, dottedColPos + 1 })
        {
            var oldHover = await XamlPropertyQuickInfoProvider.FindAsync(new[] { previousProject }, new[] { owner },
                path, direct36Page, offset, token).ConfigureAwait(false);
            Require(oldHover is { } old && old.Content.Contains("DirectGridRow.") &&
                !old.Content.Contains("Direct binding") && old.Content.Contains("WPF binding:"),
                "Pre-3.6 projects should retain source navigation and WPF fallback badges. " + oldHover?.Content);
        }

        // 8. TX0242 Quick Fix for missing theme parity resource keys (including multi-TFM agreement and 3.6 gate)
        var lightPath = Path.Combine(root, "Themes", "Light.xaml");
        var darkPath = Path.Combine(root, "Themes", "Dark.xaml");
        var themeOwner = Path.Combine(root, "ThemeParity.csproj");
        const string lightThemeXaml = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:tx="urn:typed-xaml"
                                tx:ThemeGroup="AppTheme">
                <SolidColorBrush x:Key="AccentBrush" Color="#0078D4" />
                <SolidColorBrush x:Key="SurfaceBrush" Color="#FFFFFF" />
            </ResourceDictionary>
            """;
        const string darkThemeXaml = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                xmlns:tx="urn:typed-xaml"
                                tx:ThemeGroup="AppTheme">
                <SolidColorBrush x:Key="SurfaceBrush" Color="#1E1E1E" />
            </ResourceDictionary>
            """;

        string CreateThemeConfig(string targetFramework, string targetFrameworks, bool editor36)
        {
            var baseCfg = CreateConfig(darkPath, itemGroup: "WxsgNativeResourceDictionary",
                targetFramework: targetFramework, targetFrameworks: targetFrameworks, grid35: true)
                .Replace("is_global = true", $"""
                    is_global = true
                    {(editor36 ? "build_property._TypedXamlSupportsEditor36 = true" : "")}
                    """)
                .Replace("TargetPath = Editor.xaml", "TargetPath = Themes/Dark.xaml");
            return baseCfg + $"""

                [{lightPath.Replace('\\', '/')}]
                build_metadata.AdditionalFiles.SourceItemGroup = WxsgNativeResourceDictionary
                build_metadata.AdditionalFiles.TypedXamlAutomaticSelection = False
                build_metadata.AdditionalFiles.TargetPath = Themes/Light.xaml
                """;
        }

        Project AddThemeProject(Solution targetSolution, string targetFramework, string targetFrameworks, bool editor36, out Solution nextSolution)
        {
            var (added, projId, _, _) = AddProject(targetSolution, themeOwner, darkPath, darkThemeXaml,
                CreateThemeConfig(targetFramework, targetFrameworks, editor36));
            nextSolution = added.AddAdditionalDocument(DocumentId.CreateNewId(projId), "Light.xaml",
                SourceText.From(lightThemeXaml), filePath: lightPath);
            return nextSolution.GetProject(projId)!;
        }

        using var themeWorkspace = new AdhocWorkspace();
        var themeProjectNet48 = AddThemeProject(themeWorkspace.CurrentSolution, "net48", "net48,net481", editor36: true, out var themeSolution);
        var themeProjectNet481 = AddThemeProject(themeSolution, "net481", "net48,net481", editor36: true, out themeSolution);
        var themeContexts = new[] { themeSolution.GetProject(themeProjectNet48.Id)!, themeSolution.GetProject(themeProjectNet481.Id)! };

        var themeGroupPos = darkThemeXaml.IndexOf("tx:ThemeGroup", StringComparison.Ordinal) + 3;
        var themeFix = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(
            themeContexts, new[] { themeOwner }, darkPath, darkThemeXaml, new TextSpan(themeGroupPos, 0), token).ConfigureAwait(false);
        string fixedDarkTheme = string.Empty;
        Require(themeFix is { SuggestedThemeResource: "AccentBrush", SuggestedThemeSource: "Light.xaml" } &&
            XamlBindingQuickFixProvider.GetActionLabel(themeFix) == "Add missing resource 'AccentBrush' from 'Light.xaml'" &&
            themeFix.TryApply(darkThemeXaml, out fixedDarkTheme) &&
            fixedDarkTheme.IndexOf("<SolidColorBrush x:Key=\"AccentBrush\" Color=\"#0078D4\" />", StringComparison.Ordinal) >= 0 &&
            fixedDarkTheme.IndexOf("</ResourceDictionary>", StringComparison.Ordinal) >
                fixedDarkTheme.IndexOf("AccentBrush", StringComparison.Ordinal),
            "Expected agreed multi-TFM TX0242 quick fix to insert AccentBrush from Light.xaml.");

        Require(await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(
            themeContexts, new[] { themeOwner }, darkPath, fixedDarkTheme, new TextSpan(themeGroupPos, 0), token).ConfigureAwait(false) is null,
            "Applying the TX0242 quick fix must clear the missing-key quick fix.");

        var conflictDarkTheme = darkThemeXaml.Replace(
            "<SolidColorBrush x:Key=\"SurfaceBrush\" Color=\"#1E1E1E\" />",
            "<SolidColorBrush x:Key=\"AccentBrush\" Color=\"#0078D4\" />\r\n    <Color x:Key=\"SurfaceBrush\">#FF1E1E1E</Color>");
        Require(await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(
            themeContexts, new[] { themeOwner }, darkPath, conflictDarkTheme, new TextSpan(1, 0), token).ConfigureAwait(false) is null,
            "Incompatible-type TX0242 must not offer an insert quick fix.");

        using var pre36ThemeWorkspace = new AdhocWorkspace();
        var pre36ThemeProject = AddThemeProject(pre36ThemeWorkspace.CurrentSolution, "net48", "", editor36: false, out _);
        Require(await XamlBindingQuickFixProvider.FindProjectFixAsync(
            pre36ThemeProject, darkPath, darkThemeXaml, new TextSpan(themeGroupPos, 0), token).ConfigureAwait(false) is null,
            "A project missing the 3.6 capability must not get a TX0242 quick fix.");
    }
}
