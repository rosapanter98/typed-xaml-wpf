using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.VisualStudio;

internal static partial class Program
{
    private static async Task VerifyNavigationAsync(Project project, string owner, string path, CancellationToken token)
    {
        await VerifyCrossProjectRenameAsync(project, path, token);
        var fix = await XamlBindingQuickFixProvider.FindAgreedProjectFixAsync(new[] { project }, new[] { owner },
            path, EditorXaml, new TextSpan(EditorXaml.IndexOf("Binding Name", StringComparison.Ordinal), 0), token);
        var markup = EditorXaml;
        Require(fix is not null && fix.TryApply(EditorXaml, out markup) &&
            markup.Contains("{Bind Name, Mode=OneWay}") && markup.Contains("tx:Scope.DataType=\"local:ViewModel\""),
            "An opted-in migration must retain the type declaration and use the supported shorthand.");
        markup = markup.Replace("<TextBlock ", "<TextBlock ToolTip=\"{Bind Name}\" ");
        var caret = markup.IndexOf("Name}", StringComparison.Ordinal);
        var target = await XamlBindingNavigation.FindDefinitionAsync(new[] { project }, new[] { owner },
            path, markup, new TextSpan(caret, 0), token) ?? throw new Exception("Shorthand definition was missing.");
        var searches = await XamlBindingNavigation.FindPropertiesAsync(project.Solution, target.Path,
            () => target.Text, target.Span, token);
        var hits = XamlBindingNavigation.FindReferences(searches,
            new Dictionary<string, SourceText?> { [path] = SourceText.From(markup) }, token);
        Require(hits.Select(hit => hit.Span.Start).SequenceEqual(new[] { caret, markup.IndexOf("Name,", StringComparison.Ordinal) })
            && hits.All(hit => hit.Matches(markup)), "The definition must round-trip to both unsaved XAML references.");
    }
}
