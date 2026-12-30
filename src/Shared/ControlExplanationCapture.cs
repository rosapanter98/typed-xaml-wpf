using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using TypedXaml.Wpf.Core.Emission;

namespace TypedXaml.Wpf;

// The CLI and the VS JSON editor must agree about what may be displayed.
// Never return partial data or echo an unknown field or parser error.
internal static class ControlExplanationCapture
{
    internal const int MaxBytes = 4 * 1024 * 1024;
    private static readonly string[] RootFields =
    {
        "schemaVersion", "kind", "control", "name", "property", "valueSource", "expression", "coerced",
        "animated", "enabled", "visible", "hasError", "causes", "bindings"
    };
    private static readonly string[] Flags = { "expression", "coerced", "animated", "enabled", "visible", "hasError" };
    private static readonly string[] CauseFields = { "code", "detail" };
    private static readonly string[] SiteFields =
    {
        "file", "line", "column", "documentHash", "siteId", "member", "target", "engine", "state", "branch"
    };

    internal static JsonDocument? Read(byte[] bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bytes.Length == 0 || bytes.Length > MaxBytes) return null;
        JsonDocument? document = null;
        try
        {
            var bom = bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
            document = JsonDocument.Parse(new ReadOnlyMemory<byte>(bytes, bom, bytes.Length - bom),
                new JsonDocumentOptions { MaxDepth = 4 });
            if (!Validate(document.RootElement, token)) return null;
            var valid = document;
            document = null;
            return valid;
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; } // Invalid Unicode or a field with the wrong JSON type.
        finally { document?.Dispose(); }
    }

    private static bool Validate(JsonElement root, CancellationToken token)
    {
        if (!Fields(root, RootFields) || !root.GetProperty("schemaVersion").TryGetInt32(out var version) || version != 1 ||
            Text(root, "kind") != "control" || !Identifier(Text(root, "control")) ||
            !Identifier(Text(root, "property")) || Text(root, "name") is not { } name ||
            name.Length != 0 && !Identifier(name) ||
            Text(root, "valueSource") is not ("Unknown" or "Default" or "Inherited" or "DefaultStyle" or
                "DefaultStyleTrigger" or "Style" or "TemplateTrigger" or "StyleTrigger" or "ImplicitStyleReference" or
                "ParentTemplate" or "ParentTemplateTrigger" or "Local") ||
            Flags.Any(key => root.GetProperty(key).ValueKind is not (JsonValueKind.True or JsonValueKind.False))) return false;

        var causes = root.GetProperty("causes");
        var bindings = root.GetProperty("bindings");
        if (causes.GetArrayLength() > WpfControlExplanationCauses.Details.Count || bindings.GetArrayLength() > 4096)
            return false;
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cause in causes.EnumerateArray())
        {
            if (!Fields(cause, CauseFields) || Text(cause, "code") is not { } code || !codes.Add(code) ||
                !WpfControlExplanationCauses.Details.TryGetValue(code, out var detail) || detail != Text(cause, "detail"))
                return false;
        }
        if (codes.Contains("coerced") != root.GetProperty("coerced").GetBoolean() ||
            codes.Contains("animated") != root.GetProperty("animated").GetBoolean() ||
            codes.Contains("validation-error") != root.GetProperty("hasError").GetBoolean() ||
            root.GetProperty("enabled").GetBoolean() &&
                (codes.Contains("ancestor-disabled") || codes.Contains("disabled-value"))) return false;
        if (!codes.Contains("command-present") &&
            codes.Any(code => code == "command-unknown" || code.StartsWith("form-", StringComparison.Ordinal) ||
                code.StartsWith("guard", StringComparison.Ordinal) || code.StartsWith("method-", StringComparison.Ordinal))) return false;

        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sites = new HashSet<(string, int, int)>();
        foreach (var site in bindings.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (!Fields(site, SiteFields) || Text(site, "file") is not { } file || !LogicalFile(file) ||
                !site.GetProperty("line").TryGetInt32(out var line) || line <= 0 ||
                !site.GetProperty("column").TryGetInt32(out var column) || column <= 0 ||
                !sites.Add((file.ToUpperInvariant(), line, column)) ||
                Text(site, "documentHash") is not { } hash || !Hash(hash) || !Hash(Text(site, "siteId")) ||
                files.TryGetValue(file, out var previous) && previous != hash) return false;
            files[file] = hash;
            var engine = Text(site, "engine");
            var state = Text(site, "state");
            var branch = site.GetProperty("branch");
            if (engine is not ("direct" or "direct-trigger" or "direct-grid" or "wpf") ||
                (engine == "wpf" ? state is not ("attached" or "failed") : state is not ("success" or "failed")) ||
                branch.ValueKind != JsonValueKind.Null && (engine == "wpf" || branch.GetString() is not ("true" or "false")) ||
                !PathList(Text(site, "member"), engine == "direct-trigger") ||
                !PathList(Text(site, "target"), engine == "direct-trigger")) return false;
        }
        return true;
    }

    private static bool Fields(JsonElement value, string[] expected)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
            if (!fields.Add(property.Name) || fields.Count > expected.Length) return false;
        return fields.SetEquals(expected);
    }

    private static string? Text(JsonElement item, string name) => item.GetProperty(name).GetString();
    private static bool Hash(string? text) => text is { Length: 64 } &&
        text.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool Identifier(string? value, int limit = 128)
    {
        if (string.IsNullOrEmpty(value) || value!.Length > limit) return false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '_' || char.IsLetter(c)) continue;
            if (i == 0 || !char.IsDigit(c) && char.GetUnicodeCategory(c) is not
                (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)) return false;
        }
        return true;
    }

    private static bool PathList(string? value, bool multiple)
    {
        if (value is not { Length: > 0 and <= 4096 } || !multiple && value.Contains(",")) return false;
        var parts = value.Split(',');
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (i > 0 && part.StartsWith(" ", StringComparison.Ordinal)) part = part.Substring(1);
            foreach (var member in part.Split('.'))
                if (!Identifier(member, 4096)) return false;
        }
        return true;
    }

    private static bool LogicalFile(string file) =>
        file.Length <= 32767 && file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) &&
        !file.Any(c => c is ':' or '\\' or '<' or '>' or '"' or '|' or '?' or '*' ||
            char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) &&
        file.Split('/').All(part => part.Length > 0 && part[part.Length - 1] is not ('.' or ' '));
}
