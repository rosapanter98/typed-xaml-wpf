using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Generator;

namespace TypedXaml.Wpf.VisualStudio;

// The capture contributes a logical name and coordinates only. File paths always
// come from the current solution's design-time Page metadata.
internal static class XamlProfileNavigation
{
    internal const int MaxBytes = 16 * 1024 * 1024;
    internal const string Stale = "The XAML has changed or this measurement is stale. Rebuild and capture a new profile.";
    internal sealed class Site(string file, int line, int column, string documentHash, string siteId, bool control = false)
    {
        internal string File { get; } = file;
        internal int Line { get; } = line;
        internal int Column { get; } = column;
        internal string DocumentHash { get; } = documentHash;
        internal string SiteId { get; } = siteId;
        internal bool Control { get; } = control;
    }

    internal static bool LocalFile(string? path, string extension) =>
        !string.IsNullOrEmpty(path) && path!.Length >= 4 &&
        path[0] is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') &&
        path[1] == ':' && path[2] is '\\' or '/' &&
        path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    internal static bool LooksLikeCapture(string prefix)
    {
        if (XamlControlQuickInfoProvider.LooksLikeCapture(prefix)) return true;
        var entries = prefix.IndexOf("\"bindings\"", StringComparison.Ordinal);
        if (entries < 0 || !prefix.TrimStart().StartsWith("{", StringComparison.Ordinal)) return false;
        // CLI reports have a sort and summary before the array. Only the raw
        // capture owns this command.
        return prefix.IndexOf("\"schemaVersion\"", 0, entries, StringComparison.Ordinal) >= 0 &&
            prefix.IndexOf("\"timestampFrequency\"", 0, entries, StringComparison.Ordinal) >= 0 &&
            prefix.IndexOf("\"truncated\"", 0, entries, StringComparison.Ordinal) >= 0 &&
            prefix.IndexOf("\"summary\"", 0, entries, StringComparison.Ordinal) < 0;
    }

    // Utf8JsonReader positions are bytes. Map the editor caret once, so F12 also
    // works in minified captures with non-ASCII text in an earlier binding.
    internal static (Site? Entry, string? Error) Read(string text, int caret, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (caret < 0 || caret >= text.Length || text.Length > MaxBytes) return default;
        if (XamlControlQuickInfoProvider.LooksLikeCapture(text.Substring(0, Math.Min(512, text.Length))))
            return (XamlControlQuickInfoProvider.Read(text, caret, token)?.Site, null);
        if (Encode(text, caret, MaxBytes, out var at) is not { } bytes) return default;
        try { return ReadEntry(bytes, at, token); }
        catch (JsonException) { return default; }
        catch (InvalidOperationException) { return default; } // Invalid JSON string escape.
    }

    internal static byte[]? Encode(string text, int caret, int limit, out int at)
    {
        at = 0;
        if (caret < 0 || caret >= text.Length || text.Length > limit) return null;
        var byteCount = Encoding.UTF8.GetByteCount(text);
        if (byteCount > limit) return null;
        // Encode to one buffer without allocating a second copy of the prefix.
        if (caret > 0 && char.IsSurrogatePair(text, caret - 1)) caret--;
        var bytes = new byte[byteCount];
        at = Encoding.UTF8.GetBytes(text, 0, caret, bytes, 0);
        Encoding.UTF8.GetBytes(text, caret, text.Length - caret, bytes, at);
        return bytes;
    }

    private static (Site? Entry, string? Error) ReadEntry(byte[] bytes, int at, CancellationToken token)
    {
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = 8 });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return default;
        var fields = new HashSet<string>(StringComparer.Ordinal);
        var version = 0;
        Site? selected = null;
        var inside = false;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var field = reader.GetString()!;
            if (!fields.Add(field) || !reader.Read()) return default;
            switch (field)
            {
                case "schemaVersion" when reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out version):
                case "timestampFrequency" when reader.TokenType == JsonTokenType.Number &&
                    reader.TryGetInt64(out var frequency) && frequency > 0:
                case "truncated" when reader.TokenType is JsonTokenType.True or JsonTokenType.False:
                    break;
                case "dispatcher" when reader.TokenType == JsonTokenType.StartObject:
                    reader.Skip();
                    break;
                case "bindings" when reader.TokenType == JsonTokenType.StartArray:
                    var count = 0;
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    {
                        token.ThrowIfCancellationRequested();
                        if (++count > 4096 || reader.TokenType != JsonTokenType.StartObject) return default;
                        var start = reader.TokenStartIndex;
                        var entry = reader;
                        reader.Skip();
                        if (at < start || at >= reader.BytesConsumed) continue;
                        inside = true;
                        using var row = JsonDocument.ParseValue(ref entry);
                        selected = ReadSite(row.RootElement);
                    }
                    break;
                default:
                    return default;
            }
        }
        if (!inside || reader.TokenType != JsonTokenType.EndObject || reader.Read() ||
            !fields.IsSupersetOf(new[] { "schemaVersion", "timestampFrequency", "truncated", "bindings" })) return default;
        if (version is not (2 or 3))
            return (null, "This profile has no supported source identity. Capture a version 2 or 3 profile with Typed XAML.");
        return fields.Contains("dispatcher") && selected is not null
            ? (selected, null) : (null, "This profile entry has an invalid source location or identity.");
    }

    private static Site? ReadSite(JsonElement row)
    {
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in row.EnumerateObject())
            if (!fields.Add(property.Name)) return null;
        string? Label(string key) => row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
        int Coordinate(string key) => row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt32(out var coordinate) ? coordinate : 0;
        static bool Hash(string? value) => value is { Length: 64 } &&
            value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
        var line = Coordinate("line");
        var column = Coordinate("column");
        var document = Label("documentHash");
        var identity = Label("siteId");
        if (line <= 0 || column <= 0 || !Hash(document) || !Hash(identity) ||
            Label("engine") is not ("direct" or "direct-grid" or "direct-trigger" or "wpf") ||
            string.IsNullOrWhiteSpace(Label("member")) || string.IsNullOrWhiteSpace(Label("target")) ||
            Label("file") is not { Length: > 0 and <= 32767 } file ||
            !file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) ||
            file.Any(c => c is ':' or '\\' || char.IsControl(c)) ||
            file.Split('/').Any(part => part is "" or "." or "..")) return null;
        return new Site(file, line, column, document!, identity!);
    }

    internal static IEnumerable<AdditionalText> Pages(Solution solution, Site site, CancellationToken token)
    {
        foreach (var project in solution.Projects)
        {
            token.ThrowIfCancellationRequested();
            if (!XamlBindingQuickFixProvider.IsNativeProject(project) ||
                !(site.Control ? XamlBindingQuickFixProvider.SupportsEditor310(project)
                    : XamlBindingQuickFixProvider.SupportsEditor39(project))) continue;
            var options = project.AnalyzerOptions;
            foreach (var file in options.AdditionalFiles)
            {
                token.ThrowIfCancellationRequested();
                if (!LocalFile(file.Path, ".xaml")) continue;
                var metadata = WpfNativeDesignTimeItem.Read(options.AnalyzerConfigOptionsProvider.GetOptions(file),
                    includeMigration: true);
                if (string.Equals(metadata?.TargetPath?.Replace('\\', '/'), site.File, StringComparison.OrdinalIgnoreCase))
                    yield return file;
            }
        }
    }

    internal static (XamlBindingNavigation.Target? Target, string? Error) Resolve(Site site,
        IReadOnlyCollection<AdditionalText> pages, IReadOnlyDictionary<string, SourceText?> open, CancellationToken token)
    {
        if (pages.Count == 0) return (null, site.Control
            ? "For control captures, the matching XAML file must belong to a loaded project using Typed XAML 3.10 or later."
            : "For binding profiles, the matching XAML file must belong to a loaded project using Typed XAML 3.9 or later.");
        XamlBindingNavigation.Target? match = null;
        foreach (var group in pages.GroupBy(page => Path.GetFullPath(page.Path), StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var path = group.Key;
            if (!open.TryGetValue(path, out var text))
            {
                text = group.First().GetText(token);
                if (text is not null && group.Skip(1).Any(other =>
                    other.GetText(token) is not { } linked || !text.ContentEquals(linked))) return (null, Stale);
            }
            // An open document whose buffer cannot be read may also match.
            if (text is null) return (null, Stale);
            var markup = text.ToString();
            var start = SourceOffset(markup, site);
            if (start < 0) continue;
            var source = new WpfBindingProfileSource(markup);
            if (source.Hash != site.DocumentHash || source.SiteId(site.Line, site.Column) != site.SiteId) continue;
            var end = start;
            while (end < markup.Length && (char.IsLetterOrDigit(markup[end]) || markup[end] is '_' or '.' or ':' or '-')) end++;
            if (end == start) continue;
            if (match is not null) return (null, "Several XAML files match this measurement in the current solution.");
            match = new XamlBindingNavigation.Target(path, text, TextSpan.FromBounds(start, end), site.File);
        }
        return match is null ? (null, Stale) : (match, null);
    }

    // XML counts CR, LF and CRLF. Roslyn also counts Unicode line separators,
    // which can occur inside a comment or a translated string.
    private static int SourceOffset(string text, Site site)
    {
        var line = 1;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\r' or '\n')) continue;
            if (line == site.Line) return site.Column <= i - start ? start + site.Column - 1 : -1;
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            line++;
            start = i + 1;
        }
        return line == site.Line && site.Column <= text.Length - start ? start + site.Column - 1 : -1;
    }
}
