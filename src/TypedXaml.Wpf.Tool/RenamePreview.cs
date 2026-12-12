using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private sealed record RenamePreviewRequest(string Property, string NewName);
    private sealed record RenamePreviewEdit(string File, int Line, int Column, string OldText, string NewText);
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
                if (!found || path is null || !Path.IsPathFullyQualified(path) || line < 1 || column < 1 ||
                    string.IsNullOrEmpty(oldText) || oldText.Any(char.IsControl) || newText is null ||
                    (newText != request.NewName && newText != "@" + request.NewName))
                    throw new InvalidDataException("The report contains an invalid rename edit.");

                var file = Path.GetFullPath(path);
                if (!files.Contains(file) || !locations.Add(new BindingLocation(context[0], file, line, column)))
                    throw new InvalidDataException("The report contains an unknown or repeated rename location.");

                if (nativePages?.Contains(file) == true)
                    edits.Add(new RenamePreviewEdit(file, line, column, oldText, newText));
            }

            return new RenamePreviewReport(found, edits.ToArray());
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or
                                      FormatException or ArgumentException or InvalidDataException)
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

        Console.WriteLine($"Read-only XAML rename preview for '{request.Property}' to '{request.NewName}'.");
        Console.WriteLine("Candidates cover verified typed binding paths and reactive expressions in Native-prepared XAML.");
        var count = 0;
        foreach (var report in reports.Where(report => report.RenamePreview is not null)
                     .OrderBy(report => report.Framework, StringComparer.Ordinal))
        {
            var edits = report.RenamePreview!.Edits;
            if (edits.Length == 0)
                continue;

            Console.WriteLine($"{report.Project} [{report.Framework}]");
            foreach (var edit in edits.OrderBy(edit => edit.File, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(edit => edit.Line).ThenBy(edit => edit.Column))
                Console.WriteLine($"{edit.File}({edit.Line},{edit.Column}) [{report.Framework}] {edit.OldText} -> {edit.NewText}");

            count += edits.Length;
        }

        Console.WriteLine($"XAML rename preview: {count} candidate edit(s).");
    }
}
