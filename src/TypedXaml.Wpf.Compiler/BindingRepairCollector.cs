using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Compiler;

internal sealed class BindingRepairCollector(string directory, BindingRepairReport report)
{
    public static BindingRepairCollector? Create(AnalyzerConfigOptionsProvider provider)
    {
        var directory = Environment.GetEnvironmentVariable("TYPEDXAML_REPAIR_REPORTS");
        if (string.IsNullOrEmpty(directory) || !Path.IsPathFullyQualified(directory) ||
            !provider.GlobalOptions.TryGetValue("build_property.MSBuildProjectFullPath", out var project) ||
            !provider.GlobalOptions.TryGetValue("build_property.TargetFramework", out var framework))
            return null;
        return new BindingRepairCollector(directory, new BindingRepairReport(1, project, framework, []));
    }

    public void BeginPage(XamlFileInput input, WpfNativeBindingCompilation result)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input.Text)));
        // MSBuild reports TX0241 as an informational message. Pass decisions to
        // the CLI without parsing localized logs or treating them as warnings.
        List<BindingDecision>? decisions = null;
        if (!result.BindingExplanations.IsEmpty)
        {
            var summary = result.Diagnostics.First(item => item.Id == "TX0241");
            decisions = [new(summary.Message, 1, 1, 0, 0)];
            foreach (var item in result.BindingExplanations)
            {
                var span = item.Location;
                decisions.Add(new(item.Message, span.Start.Line + 1, span.Start.Character + 1,
                    span.End.Line + 1, span.End.Character + 1, item.Engine, item.ReasonCode, item.Suggestion));
            }
        }
        report.Pages.Add(new BindingRepairPage(input.FilePath, hash, [], decisions));
    }

    public LinePositionSpan? Record(string id, SourceText text, TextSpan selection, WpfBindingMigrationQuickFix? fix)
    {
        // Unique prefix completions are useful while typing, but are not verified spelling repairs.
        if (fix is not { IsPrefixCompletion: false, Edits: [var edit] } ||
            (selection.IsEmpty ? selection.Start != fix.AttributeSpan.Start :
                edit.Start != selection.Start || edit.OldText.Length != selection.Length)) return null;
        var location = text.Lines.GetLinePositionSpan(new TextSpan(edit.Start, edit.OldText.Length));
        report.Pages[^1].Edits.Add(new BindingRepair(id, location.Start.Line + 1, location.Start.Character + 1,
            edit.Start, edit.OldText, edit.NewText));
        return location;
    }

    public void Write()
    {
        var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json");
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, report);
    }
}
