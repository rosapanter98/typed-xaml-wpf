using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;

namespace XamlToCSharpGenerator.Native.WPF.Compiler;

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

    public void BeginPage(XamlFileInput input)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input.Text)));
        report.Pages.Add(new BindingRepairPage(input.FilePath, hash, []));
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
