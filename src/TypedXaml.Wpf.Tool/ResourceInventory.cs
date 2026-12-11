using System.Text.Json;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private sealed record ResourceDeclaration(string Key, string File, int Line, int Column);
    private sealed record ResourceInventory(ResourceDeclaration[] Declarations, string[] References, bool HasUnresolvedReferences);

    private static ResourceInventory ReadResourceInventory(string? payload, IReadOnlySet<string> files,
        string project, string framework)
    {
        var context = $"{project} [{framework}]";
        if (payload is null)
            throw new InvalidDataException($"No Typed XAML resource inventory for {context}. Use a resource-inventory capable tool and, for Native projects, a matching TypedXaml.Wpf package.");

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            var unresolved = root.GetProperty("HasUnresolvedReferences").GetBoolean();
            var references = root.GetProperty("References").EnumerateArray().Select(ReadKey).ToArray();
            var declarations = root.GetProperty("Declarations").EnumerateArray().Select(declaration =>
            {
                var path = declaration.GetProperty("File").GetString();
                var line = declaration.GetProperty("Line").GetInt32();
                var column = declaration.GetProperty("Column").GetInt32();
                if (path is null || !Path.IsPathFullyQualified(path) || line < 1 || column < 1 ||
                    !files.Contains(Path.GetFullPath(path)))
                    throw new InvalidDataException("A resource declaration was not in the authored XAML scan.");
                return new ResourceDeclaration(ReadKey(declaration.GetProperty("Key")), Path.GetFullPath(path), line, column);
            }).ToArray();
            return new ResourceInventory(declarations, references, unresolved);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or
                                      FormatException or ArgumentException or InvalidDataException)
        {
            throw new InvalidDataException($"Invalid Typed XAML resource inventory for {context}.", error);
        }

        static string ReadKey(JsonElement element) =>
            element.GetString() ?? throw new InvalidDataException("A resource key was missing.");
    }

    private static void PrintResourceInventory(MigrationAnalysis analysis)
    {
        var inventories = analysis.Reports.Select(report => report.Resources!).ToArray();
        var declarations = inventories.SelectMany(inventory => inventory.Declarations)
            .GroupBy(declaration => declaration.File, StringComparer.OrdinalIgnoreCase)
            .SelectMany(file => file.DistinctBy(declaration => (declaration.Line, declaration.Column, declaration.Key)))
            .OrderBy(declaration => declaration.File, StringComparer.OrdinalIgnoreCase)
            .ThenBy(declaration => declaration.Line)
            .ThenBy(declaration => declaration.Column)
            .ThenBy(declaration => declaration.Key, StringComparer.Ordinal)
            .ToArray();
        var references = inventories.SelectMany(inventory => inventory.References).ToHashSet(StringComparer.Ordinal);
        Console.WriteLine($"Resource inventory: {declarations.Length} declaration(s), {references.Count} referenced key(s).");

        var reportsByProject = analysis.Reports.ToLookup(report => report.Project, StringComparer.OrdinalIgnoreCase);
        var incomplete = analysis.KnownSources.Any(owner => !reportsByProject[owner.Project].Any(report =>
            (owner.Framework.Length == 0 || report.Framework == owner.Framework) && report.Files.Contains(owner.File)));
        if (incomplete || inventories.Any(inventory => inventory.HasUnresolvedReferences))
        {
            Console.WriteLine("Resource candidates withheld because the scan has unresolved references or incomplete project or framework coverage.");
            return;
        }

        var candidates = declarations.Where(declaration => !references.Contains(declaration.Key)).ToArray();
        Console.WriteLine($"Resource declarations without a scanned reference: {candidates.Length}.");
        foreach (var candidate in candidates)
            Console.WriteLine($"{candidate.File}({candidate.Line},{candidate.Column}) {JsonSerializer.Serialize(candidate.Key)}");
    }
}
