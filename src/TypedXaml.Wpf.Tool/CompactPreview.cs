using System.Text.Json;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private sealed record CompactFinding(string File, int Line, int Column, string Message);

    private static CompactFinding[] ReadCompactPreview(string? json, IReadOnlySet<string> files, string project)
    {
        if (json is null)
            throw new InvalidDataException($"No compact preview for {project}. Use a matching library and CLI.");
        var findings = JsonSerializer.Deserialize<CompactFinding[]>(json);
        if (findings is null || findings.Any(item => item is null || !files.Contains(item.File) ||
            item.Line < 1 || item.Column < 1 || string.IsNullOrWhiteSpace(item.Message)))
            throw new InvalidDataException($"Invalid compact preview for {project}.");
        return findings;
    }

    private static void PrintCompactPreview(MigrationAnalysis analysis)
    {
        Console.WriteLine("Compact syntax preview (read-only). Review before removing prefixes.");
        foreach (var report in analysis.Reports.OrderBy(r => r.Project, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(r => r.Framework, StringComparer.Ordinal))
        {
            var findings = report.Compact!;
            Console.WriteLine($"{report.Project} [{report.Framework}] — {findings.Length} potential conflicts");
            foreach (var item in findings.OrderBy(f => f.File, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(f => f.Line).ThenBy(f => f.Column))
                Console.WriteLine($"  {item.File}({item.Line},{item.Column}): {item.Message}");
        }
    }
}
