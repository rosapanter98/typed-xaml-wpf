using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.VisualStudio;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Native;

internal static partial class Program
{
    private static async Task VerifyResourcesAsync(Project project, string owner, string path, CancellationToken token)
    {
        const string dictionary = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:model="clr-namespace:QuickFixFixture">
                <DataTemplate x:Key="Detail" DataType="{x:Type model:ViewModel}" />
                <DataTemplate x:Key="Row" DataType="{x:Type model:CheckoutRow}" />
                <SolidColorBrush x:Key="Red" Color="Red" />
            </ResourceDictionary>
            """;
        const string page = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:local="clr-namespace:QuickFixFixture"
                xmlns:tx="urn:typed-xaml" x:Class="QuickFixFixture.View" tx:Scope.DataType="local:ViewModel">
                <UserControl.Resources>
                    <ResourceDictionary>
                        <ResourceDictionary.MergedDictionaries>
                            <ResourceDictionary Source="Shared.xaml" />
                        </ResourceDictionary.MergedDictionaries>
                    </ResourceDictionary>
                </UserControl.Resources>
                <ListBox ItemTemplate="{tx:Resource Key=Detail}" ItemsSource="{tx:Bind Rows}" />
            </UserControl>
            """;
        var shared = Path.Combine(Path.GetDirectoryName(path)!, "Shared.xaml");
        var config = CreateConfig(path, itemGroup: "WxsgNativePage") + $"""

            [{shared.Replace('\\', '/')}]
            build_metadata._TypedXamlResourceContext.TargetPath = Shared.xaml
            """;
        var dictionaryId = DocumentId.CreateNewId(project.Id);
        var pageId = project.AdditionalDocumentIds.Single();
        var solution = project.Solution.WithAnalyzerConfigDocumentText(project.AnalyzerConfigDocuments.Single().Id, SourceText.From(config))
            .WithAdditionalDocumentText(pageId, SourceText.From(page))
            .AddAdditionalDocument(dictionaryId, "Shared.xaml", SourceText.From(dictionary), filePath: shared);
        var contexts = new[] { solution.GetProject(project.Id)! };
        var owners = new[] { owner };
        var key = new TextSpan(page.IndexOf("Detail", StringComparison.Ordinal), "Detail".Length);
        var caret = new TextSpan(key.Start, 0);
        Require(XamlBindingMemberCompletionProvider.InTypedAttribute("ListBox ItemTemplate=\"{tx:Resource ", true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("ContentControl ContentTemplate=\"{StaticResource ResourceKey=", true) &&
            XamlBindingMemberCompletionProvider.InTypedAttribute("Button Background=\"{StaticResource ", true) &&
            !XamlBindingMemberCompletionProvider.InTypedAttribute("ListBox ItemTemplate=\"{DynamicResource ", true),
            "Static resource completion must leave dynamic lookups to WPF.");

        var scope = await XamlBindingQuickFixProvider.GetEditorInputAsync(contexts[0], path, page, token)
            ?? throw new InvalidOperationException("No selected native page.");
        var parser = WpfBindingMigrationService.CreateParser(scope.Compilation, scope.Options);
        var model = parser.Parse(new XamlFileInput(shared, "Shared.xaml", "Page", dictionary)).Document
            ?? throw new InvalidOperationException("The shared dictionary did not parse.");
        var compiler = new WpfNativeBindingCompiler(true, new[] { model });
        var build = compiler.Prepare(scope.Input, scope.Compilation, scope.Options, token);
        var mismatch = build.Diagnostics.Single(d => d.Id == "TX0234");
        var diagnostics = await XamlEditorDiagnostics.AnalyzeAsync(contexts, owners, path, SourceText.From(page), token);
        Require(diagnostics.Any(d => d.Diagnostic.Id == mismatch.Id && d.Message == mismatch.Message && d.Diagnostic.Location.SourceSpan == key),
            "Expected the build's template model mismatch at the exact key. " + string.Join(", ", diagnostics.Select(d => d.Message)));
        var info = await XamlPropertyQuickInfoProvider.FindAsync(contexts, owners, path, page, caret.Start, token);
        Require(info is { } tip && tip.Span == key && tip.Content.Contains("QuickFixFixture.ViewModel") &&
            tip.Content.Contains("QuickFixFixture.CheckoutRow") && tip.Content.Contains("Shared.xaml"),
            "Template hover lost the supplied type or the dictionary's model contract.");
        var target = await XamlBindingNavigation.FindDefinitionAsync(contexts, owners, path, page, key, token);
        Require(target?.Path == shared && target.Text.ToString(target.Span) == "Detail" && target.Matches(dictionary),
            "Template definition did not navigate to x:Key in the merged dictionary.");
        var fix = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(contexts, owners, path, page, caret, token);
        var corrected = page.Replace("Detail", "Row");
        Require(fix is not null && fix.TryApply(page, out var edited) && edited == corrected &&
            !fix.TryApply(page + " ", out _), "Expected a snapshot-checked TX0234 fix changing only the key.");
        var applied = solution.WithAdditionalDocumentText(pageId, SourceText.From(corrected));
        var after = await XamlEditorDiagnostics.AnalyzeAsync(new[] { applied.GetProject(project.Id)! }, owners, path,
            SourceText.From(corrected), token);
        Require(after.IsEmpty && compiler.Prepare(scope.Input with { Text = corrected }, scope.Compilation, scope.Options, token).Success,
            "The proposed template key must pass both build and design-time validation.");

        var partial = page.Replace("Detail", "");
        var members = await XamlBindingMemberCompletionProvider.FindMembersAsync(contexts, owners, path, partial, key.Start, token);
        Require(members is not null && members.Span == caret && members.Members.SequenceEqual(new[] { "Row" }),
            "Only the in-scope template accepting CheckoutRow should appear for an empty key.");
        var content = page.Replace("ListBox ItemTemplate=\"{tx:Resource Key=Detail}\" ItemsSource=\"{tx:Bind Rows}\"",
            "ContentControl Content=\"{tx:Bind Owner}\" ContentTemplate=\"{StaticResource D}\"");
        var offset = content.IndexOf(" D}", StringComparison.Ordinal) + 1;
        var details = await XamlBindingMemberCompletionProvider.FindMembersAsync(contexts, owners, path, content, offset + 1, token);
        Require(details is not null && details.Span == new TextSpan(offset, 1) && details.Members.SequenceEqual(new[] { "Detail" }),
            "ContentTemplate completion ignored the Content binding or its StaticResource prefix.");

        async Task CheckKeys(string consumer, string[] expected, string local = "")
        {
            var view = page.Substring(0, page.IndexOf("<ListBox", StringComparison.Ordinal)) + consumer + "</UserControl>";
            view = view.Replace("</ResourceDictionary>", local + "</ResourceDictionary>");
            var at = view.IndexOf('|');
            var result = await XamlBindingMemberCompletionProvider.FindMembersAsync(contexts, owners, path,
                view.Remove(at, 1), at, token);
            Require(expected.Length == 0 ? result is null : result != null && result.Members.SequenceEqual(expected),
                "Unexpected resource completion for " + consumer + ": " + string.Join(", ", result?.Members.ToArray() ?? Array.Empty<string>()));
        }

        await CheckKeys("<Button Background='{StaticResource |}'/>", new[] { "Red" });
        await CheckKeys("<Button Background='{tx:Resource Key=r|}'/>", new[] { "Red" },
            "<SolidColorBrush x:Key='Blue'/><SolidColorBrush x:Key='Red With Space'/>");
        await CheckKeys("<Button Background='{StaticResource |}'/>", Array.Empty<string>(),
            "<DataTemplate x:Key='Red'/>");
        await CheckKeys("<Button Background='{DynamicResource |}'/>", Array.Empty<string>());
        await CheckKeys("<Button Style='{StaticResource |}'/>", new[] { "Action" },
            "<Style x:Key='Action' TargetType='Button'/><Style x:Key='Editor' TargetType='TextBox'/>");
        await CheckKeys("<GroupBox Header='{tx:Bind Owner}' HeaderTemplate='{StaticResource |}'/>", new[] { "Detail" });
        foreach (var member in new[] { "CellTemplate", "CellEditingTemplate" })
            await CheckKeys("<DataGrid ItemsSource='{tx:Bind Rows}'><DataGrid.Columns><DataGridTemplateColumn " +
                member + "='{StaticResource |}'/></DataGrid.Columns></DataGrid>", new[] { "Row" });

        var alternate = dictionary.Replace("Key=\"Row\"", "Key=\"Other\"");
        var changed = solution.WithAdditionalDocumentText(dictionaryId, SourceText.From(alternate)).GetProject(project.Id)!;
        var replacement = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(new[] { changed }, owners, path, page, caret, token);
        Require(replacement?.Edits.Single().NewText == "Other", "A changed dictionary reused a stale template lookup.");
        var ambiguous = dictionary.Replace("</ResourceDictionary>",
            "<DataTemplate x:Key=\"Other\" DataType=\"{x:Type model:CheckoutRow}\" /></ResourceDictionary>");
        var multiple = solution.WithAdditionalDocumentText(dictionaryId, SourceText.From(ambiguous)).GetProject(project.Id)!;
        Require(await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(new[] { multiple }, owners, path, page, caret, token) is null,
            "A template repair must not choose arbitrarily between compatible keys.");
        var shadowed = page.Replace("</ResourceDictionary.MergedDictionaries>", """
            </ResourceDictionary.MergedDictionaries>
                        <DataTemplate x:Key="Detail" DataType="{x:Type local:CheckoutRow}" />
            """);
        var nearer = await XamlBindingNavigation.FindDefinitionAsync(contexts, owners, path, shadowed,
            new TextSpan(shadowed.LastIndexOf("Detail", StringComparison.Ordinal), 0), token);
        Require(nearer?.Path == path && nearer.Span.Start == shadowed.IndexOf("Detail", StringComparison.Ordinal),
            "The local dictionary must win over the merged one, even in an unsaved page.");
        var redirected = partial.Replace("<ListBox ", "<ListBox ItemContainerStyle='{DynamicResource Redirect}' ");
        Require(await XamlBindingMemberCompletionProvider.FindMembersAsync(contexts, owners, path, redirected,
            redirected.IndexOf("Key=}", StringComparison.Ordinal) + 4, token) is null,
            "A runtime container style can redirect the data supplied to a template.");
        var dynamicUse = page.Replace("tx:Resource Key=", "DynamicResource ");
        Require(await XamlBindingNavigation.FindDefinitionAsync(contexts, owners, path, dynamicUse,
            new TextSpan(dynamicUse.IndexOf("Detail", StringComparison.Ordinal), 0), token) is null,
            "A runtime resource was treated as a stable declaration.");
    }
}
