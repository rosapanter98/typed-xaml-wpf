using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.VisualStudio;

internal static partial class Program
{
    private static async Task VerifyEnumCasesAsync(AnalyzerReference reference)
    {
        using var workspace = new AdhocWorkspace();
        var path = Path.Combine(AppContext.BaseDirectory, "Cases.xaml");
        var owner = Path.Combine(AppContext.BaseDirectory, "Enums.csproj");
        var owners = new[] { owner };
        var token = CancellationToken.None;
        var xaml = EditorXaml.Replace("d:DataContext=\"{d:DesignInstance Type=local:ViewModel}\"",
            "xmlns:flow=\"urn:typed-xaml\" flow:Scope.DataType=\"local:ViewModel\"")
            .Replace("<TextBlock Text=\"{Binding Name}\" />", """
                <flow:Switch Exhaustive="True" Value="{flow:Bind Status}">
                    <flow:Case Is="Draft"><Border /></flow:Case>
                    <!-- Existing entries must not be rewritten. -->
                    <flow:Default><TextBlock Text="Other" /></flow:Default>
                </flow:Switch>
                """);
        var first = AddProject(workspace.CurrentSolution, owner, path, EditorXaml, Options("net48", true));
        var second = AddProject(first.Solution, owner, path, EditorXaml, Options("net481", true));
        var current = second.Solution;
        var older = current.WithAnalyzerConfigDocumentText(second.ConfigId, SourceText.From(Options("net481", false)));
        Require(await Find(first.Solution, "Switch") is null && await Find(older, "Switch") is null,
            "An unavailable or older compiler must block generation.");
        var fix = await Find(current, "Status");
        Require(fix is not null && fix.Edits.Length == 1 &&
            XamlBindingQuickFixProvider.GetActionLabel(fix).Contains("override Default") &&
            XamlBindingQuickFixProvider.GetActionPreview(fix) is { } preview &&
            preview.Contains("Default") && preview.Contains("<flow:Case Is=\"Retired\">") &&
            fix.TryApply(xaml, out var applied) && applied.Contains("<flow:Case Is=\"Active\"><Border /></flow:Case>") &&
            applied.IndexOf("Retired", StringComparison.Ordinal) < applied.IndexOf("<!--", StringComparison.Ordinal) &&
            !fix.TryApply(xaml + " ", out _), "Expected one previewed edit with fallback impact and stale-text protection.");
        Require(await Find(current, "Exhaustive") is not null && await Find(current, "Draft") is null,
            "Only the opted-in switch header should offer the case action.");
        var divergent = current.WithDocumentText(second.SourceId, SourceText.From(
            ModelSource.Replace("Active, Draft, Retired", "Active = 4, Draft, Retired")));
        Require(await Find(divergent, "Switch") is null, "Same names with different enum values cannot agree across target frameworks.");
        var projects = current.Projects.ToArray();
        var previous = older.Projects.ToArray();
        var opened = SourceText.From(xaml);
        var diagnostics = await XamlEditorDiagnostics.AnalyzeAsync(
            projects.Select(project => project.Solution.WithAdditionalDocumentText(project.AdditionalDocumentIds.Single(), opened)
                .GetProject(project.Id)!.AddAnalyzerReference(reference)).ToArray(), owners, path, opened, token);
        Require(diagnostics.Length == 1 && diagnostics[0].Diagnostic.Id == "TX0245" &&
            diagnostics[0].Diagnostic.Severity == DiagnosticSeverity.Warning &&
            opened.ToString(diagnostics[0].Diagnostic.Location.SourceSpan) == "{flow:Bind Status}",
            "Expected one merged warning on the original switch selection. Got " + string.Join(", ", diagnostics.Select(d => d.Message)));
        var offset = xaml.IndexOf("Exhaustive", StringComparison.Ordinal);
        var pending = xaml.Replace("Exhaustive=\"True\"", "Exh");
        var suggested = await XamlBindingMemberCompletionProvider.FindMembersAsync(projects, owners, path,
            pending, offset + 3, token, attributeName: true);
        var blocked = await XamlBindingMemberCompletionProvider.FindMembersAsync(previous, owners, path,
            pending, offset + 3, token, attributeName: true);
        Require(suggested?.Members.SequenceEqual(new[] { "Exhaustive" }) == true &&
            blocked?.Members.Contains("Exhaustive") != true, "Enum syntax completion must respect compiler capabilities.");
        Require(await XamlPropertyQuickInfoProvider.FindAsync(projects, owners, path, xaml, offset, token) is { } hover &&
            hover.Content.Contains("TX0245") &&
            await XamlPropertyQuickInfoProvider.FindAsync(previous, owners, path, xaml, offset, token) is null,
            "Exhaustive hover must describe the warning only where it is supported.");

        foreach (var condition in new[]
        {
            """<flow:If When="{= CanEdit &amp;&amp; Owner.CanEdit}"><Border /></flow:If>""",
            """<Border flow:Load="{= CanEdit &amp;&amp; Owner.CanEdit}"/>""",
            """<ContentControl flow:ContentControl.Load="{= CanEdit &amp;&amp; Owner.CanEdit}"><ContentControl.Template><ControlTemplate TargetType="ContentControl"><Border/></ControlTemplate></ContentControl.Template></ContentControl>"""
        })
        {
            var guarded = xaml.Substring(0, xaml.IndexOf("<flow:Switch", StringComparison.Ordinal)) + condition + "</UserControl>";
            var property = guarded.LastIndexOf("CanEdit", StringComparison.Ordinal);
            var selected = new TextSpan(property + 2, 0);
            var members = await XamlBindingMemberCompletionProvider.FindMembersAsync(projects, owners, path, guarded, property + 3, token);
            Require(members?.Members.Contains("CanEdit") == true &&
                await XamlPropertyQuickInfoProvider.FindAsync(projects, owners, path, guarded, property, token) is { } guardInfo &&
                guardInfo.Content.Contains("CanEdit") &&
                await XamlBindingNavigation.FindDefinitionAsync(projects, owners, path, guarded, selected, token) is not null,
                "A Boolean condition must expose its nested member at the authored position. " + condition);
            Require(await XamlBindingMemberCompletionProvider.FindMembersAsync(previous, owners, path, guarded, property + 3, token) is null &&
                await XamlPropertyQuickInfoProvider.FindAsync(previous, owners, path, guarded, property, token) is null &&
                await XamlBindingNavigation.FindDefinitionAsync(previous, owners, path, guarded, selected, token) is null,
                "An older consuming project should block Boolean condition features. " + condition);
        }

        string Options(string framework, bool enabled) =>
            CreateConfig(path, itemGroup: "WxsgNativePage", targetFramework: framework, targetFrameworks: "net48,net481")
                .Replace("is_global = true", "is_global = true\nbuild_property._TypedXamlSupportsEditor36 = true" +
                    "\nbuild_property._TypedXamlSupportsEditor37 = true\nbuild_property._TypedXamlSupportsEditor38 = " +
                    (enabled ? "true" : "false"));
        Task<WpfBindingMigrationQuickFix?> Find(Solution solution, string marker) =>
            XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(solution.Projects.ToArray(), owners, path, xaml,
                new TextSpan(xaml.IndexOf(marker, StringComparison.Ordinal), 0), token);
    }
}
