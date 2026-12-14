using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private sealed record RenamePreviewRequest(string Property, string NewName, bool Json = false);
    private sealed record RenamePreviewEdit(string File, int Line, int Column, string OldText, string? NewText,
        int Start, string SourceHash, bool IsStock, string? DiagnosticId, string? Reason)
    {
        public int Length => OldText.Length;
        public string[] Frameworks { get; init; } = [];
    }
    private sealed record RenamePreviewReport(bool Found, RenamePreviewEdit[] Edits);

    private static bool TryReadRenamePreview(string property, string newName, out RenamePreviewRequest? request)
    {
        request = null;
        var members = property.Split('.');
        if (members.Length < 2 || !members.All(IsSimpleIdentifier) ||
            !IsSimpleIdentifier(newName) || members[^1] == newName)
            return false;

        request = new RenamePreviewRequest(property, newName);
        return true;

        // These values are used as MSBuild global properties. Allow only simple ASCII identifiers.
        static bool IsSimpleIdentifier(string value) =>
            value.Length > 0 && (char.IsAsciiLetter(value[0]) || value[0] == '_') &&
            value.Skip(1).All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
    }

    private static string GetRenamePreviewProjectHash(string project) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(project).ToUpperInvariant())));

    private static RenamePreviewReport ReadRenamePreviewReport(string? payload, string[] context,
        IReadOnlySet<string> files, IReadOnlySet<string>? nativePages, RenamePreviewRequest request)
    {
        var owner = $"{context[0]} [{context[1]}]";
        if (payload is null)
            throw new InvalidDataException($"No Typed XAML rename preview for {owner}. Use a matching Typed XAML tool and package.");

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (!root.TryGetProperty("SchemaVersion", out var schema) || schema.GetInt32() != 1)
                throw new InvalidDataException("Use a matching 1.3 or later Typed XAML package and CLI for rename previews.");

            var found = root.GetProperty("Found").GetBoolean();
            var edits = new List<RenamePreviewEdit>();
            var locations = new HashSet<BindingLocation>();
            foreach (var entry in root.GetProperty("Edits").EnumerateArray())
            {
                var path = entry.GetProperty("File").GetString();
                var line = entry.GetProperty("Line").GetInt32();
                var column = entry.GetProperty("Column").GetInt32();
                var oldText = entry.GetProperty("OldText").GetString();
                var newText = entry.GetProperty("NewText").GetString();
                var start = entry.GetProperty("Start").GetInt32();
                var sourceHash = entry.GetProperty("SourceHash").GetString();
                var stock = entry.GetProperty("IsStock").GetBoolean();
                var diagnostic = entry.GetProperty("DiagnosticId").GetString();
                var reason = entry.GetProperty("Reason").GetString();
                if (!found || path is null || !Path.IsPathFullyQualified(path) || line < 1 || column < 1 || start < 0 ||
                    sourceHash is not { Length: 64 } || !sourceHash.All(char.IsAsciiHexDigit) ||
                    string.IsNullOrEmpty(oldText) || oldText.Any(char.IsControl) ||
                    (stock ? diagnostic is not ("TX0701" or "TX0702" or "TX0703" or "TX0704") : diagnostic is not null) ||
                    (newText is null ? !stock || string.IsNullOrWhiteSpace(reason) :
                        reason is not null || newText != request.NewName && (stock || newText != "@" + request.NewName)))
                    throw new InvalidDataException("The report contains an invalid rename edit.");

                var file = Path.GetFullPath(path);
                if (!files.Contains(file) || !locations.Add(new BindingLocation(context[0], file, line, column)))
                    throw new InvalidDataException("The report contains an unknown or repeated rename location.");

                if (stock || nativePages?.Contains(file) == true)
                    edits.Add(new RenamePreviewEdit(file, line, column, oldText, newText, start, sourceHash, stock, diagnostic, reason));
            }

            return new RenamePreviewReport(found, edits.ToArray());
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or
                                      FormatException or ArgumentException)
        {
            throw new InvalidDataException($"Invalid Typed XAML rename preview for {owner}.", error);
        }
    }

    private static void PrintRenamePreview(IReadOnlyList<ProjectScan> reports, RenamePreviewRequest request)
    {
        if (!reports.Any(report => report.RenamePreview?.Found == true))
            throw new InvalidDataException($"Could not identify CLR property '{request.Property}' in the requested C# WPF project.");

        if (!reports.Any(report => report.NativePages is not null && report.RenamePreview?.Found == true))
            throw new InvalidDataException($"CLR property '{request.Property}' was found in stock WPF only. The rename preview requires an active Typed XAML Native project.");

        var targets = reports.Where(report => report.RenamePreview is not null)
            .OrderBy(report => report.Framework, StringComparer.Ordinal).ToArray();
        var edits = new List<RenamePreviewEdit>();
        var unresolved = new List<RenamePreviewEdit>();
        var files = targets.SelectMany(report => report.RenamePreview!.Edits)
            .GroupBy(edit => edit.File, StringComparer.OrdinalIgnoreCase)
            .OrderBy(file => file.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var source = ReadSourceDocument(file.Key).Text;
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
            var frameworks = targets.Where(report => report.Files.Contains(file.Key)).Select(report => report.Framework).ToArray();
            var end = 0;
            foreach (var site in file.GroupBy(edit => edit.Start).OrderBy(group => group.Key))
            {
                var edit = site.First() with { Frameworks = frameworks };
                if (site.Any(item => item.SourceHash != hash || item.Start > source.Length - item.Length ||
                        !source.AsSpan(item.Start, item.Length).SequenceEqual(item.OldText)))
                    throw new IOException($"{file.Key} changed during analysis. Run the rename preview again.");
                if (edit.Start < end)
                    throw new InvalidDataException($"Overlapping rename locations in {file.Key}.");
                end = edit.Start + edit.Length;

                // An omitted reference in another target can mean that it resolves to a different model.
                if (site.Count() != frameworks.Length || site.Any(item => item.OldText != edit.OldText ||
                        item.NewText != edit.NewText || item.IsStock != edit.IsStock))
                    edit = edit with { NewText = null, DiagnosticId = null,
                        Reason = "The target frameworks do not agree on this reference." };

                (edit.NewText is null ? unresolved : edits).Add(edit);
            }
        }

        if (request.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                schemaVersion = 1, targets[0].Project, request.Property, request.NewName, edits, unresolved
            }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return;
        }

        Console.WriteLine($"Read-only XAML rename preview for '{request.Property}' to '{request.NewName}'.");
        foreach (var edit in edits)
            Console.WriteLine($"{Location(edit)} {edit.OldText} -> {edit.NewText}");
        Console.WriteLine($"XAML rename preview: {edits.Count} candidate edit(s).");
        if (unresolved.Count > 0)
        {
            Console.WriteLine($"Review manually: {unresolved.Count} unresolved reference(s).");
            foreach (var item in unresolved)
                Console.WriteLine($"{Location(item)} {item.OldText} — {item.Reason}");
        }

        static string Location(RenamePreviewEdit edit) =>
            $"{edit.File}({edit.Line},{edit.Column}) [{string.Join(", ", edit.Frameworks)}]";
    }
}
