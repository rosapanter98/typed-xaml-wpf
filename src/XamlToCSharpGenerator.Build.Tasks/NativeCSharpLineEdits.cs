using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace XamlToCSharpGenerator.Build.Tasks;

/// <summary>Reversible metadata-only edits of stock WPF generated C# physical lines.</summary>
internal static class NativeCSharpLineEdits
{
    internal const string LineMarker = "// WXSG-CSHARP-LINE:1:";
    internal const string StampMarker = "// WXSG-CSHARP-STAMP:1:";
    private const string AnyLineMarker = "// WXSG-CSHARP-LINE:";
    private const string AnyStampMarker = "// WXSG-CSHARP-STAMP:";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Regex Classic = new("^[ \\t]*#line[ \\t]+[1-9][0-9]*[ \\t]+\"[^\"\\r\\n]+\"[ \\t]*$", RegexOptions.CultureInvariant);
    private static readonly Regex Enhanced = new("^[ \\t]*#line[ \\t]+\\([1-9][0-9]*,[ \\t]*[1-9][0-9]*\\)[ \\t]*-[ \\t]*\\([1-9][0-9]*,[ \\t]*[1-9][0-9]*\\)[ \\t]+[1-9][0-9]*[ \\t]+\"[^\"\\r\\n]+\"[ \\t]*$", RegexOptions.CultureInvariant);
    private static readonly Regex Checksum = new("^[ \\t]*#pragma[ \\t]+checksum[ \\t]+\"[^\"\\r\\n]+\"[ \\t]+\"\\{8829d00f-11b8-4213-878b-770e8597ac16\\}\"[ \\t]+\"[A-F0-9]{64}\"[ \\t]*$", RegexOptions.CultureInvariant);

    internal static string ComputeIdentity(string contextHash, string pristineText)
    {
        if (!IsHash(contextHash)) throw new ArgumentException("A complete context SHA256 is required.", nameof(contextHash));
        return Hash("WXSG-CSHARP-LINE:1\n" + contextHash + "\n" + Hash(pristineText));
    }

    internal static string Restore(string text, out string? identity)
    {
        identity = null;
        if (text.IndexOf(AnyLineMarker, StringComparison.Ordinal) < 0 &&
            text.IndexOf(AnyStampMarker, StringComparison.Ordinal) < 0) return text;

        var lines = Split(text);
        var replacements = new Dictionary<int, string>();
        var stamp = -1;
        var firstCode = FirstCodeLine(lines);
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index].Text;
            var trimmed = line.TrimStart(' ', '\t');
            var editIndex = Directive(trimmed, "#line") ? line.IndexOf(AnyLineMarker, StringComparison.Ordinal) : -1;
            var pragmaBody = Directive(trimmed, "#pragma") ? trimmed.Substring(7).TrimStart(' ', '\t') : string.Empty;
            var stampSlot = index < firstCode && (trimmed.StartsWith(AnyStampMarker, StringComparison.Ordinal) || Directive(pragmaBody, "checksum"));
            var stampIndex = stampSlot ? line.IndexOf(AnyStampMarker, StringComparison.Ordinal) : -1;
            if (editIndex < 0 && stampIndex < 0) continue;
            if (editIndex >= 0 && stampIndex >= 0) throw InvalidMarker();
            if (editIndex >= 0)
            {
                if (line.IndexOf(AnyLineMarker, editIndex + AnyLineMarker.Length, StringComparison.Ordinal) >= 0
                    || !line.Substring(editIndex).StartsWith(LineMarker, StringComparison.Ordinal)
                    || !Enhanced.IsMatch(line.Substring(0, editIndex).TrimEnd())) throw InvalidMarker();
                var original = Decode(line.Substring(editIndex + LineMarker.Length));
                if (!Classic.IsMatch(original)) throw InvalidMarker();
                replacements.Add(index, original);
            }
            else
            {
                if (stamp >= 0 || line.IndexOf(AnyStampMarker, stampIndex + AnyStampMarker.Length, StringComparison.Ordinal) >= 0
                    || !line.Substring(stampIndex).StartsWith(StampMarker, StringComparison.Ordinal)) throw InvalidMarker();
                var prefix = line.Substring(0, stampIndex).TrimEnd();
                if (prefix.Length != 0 && !Checksum.IsMatch(prefix)) throw InvalidMarker();
                var payload = line.Substring(stampIndex + StampMarker.Length);
                if (payload.Length < 65 || payload[64] != ':' || !IsHash(payload.Substring(0, 64))) throw InvalidMarker();
                var original = Decode(payload.Substring(65));
                if (!Whitespace(original)) throw InvalidMarker();
                identity = payload.Substring(0, 64);
                replacements.Add(index, original);
                stamp = index;
            }
        }
        if (replacements.Count == 0) return text;
        if (stamp < 0) throw InvalidMarker();
        var restored = Join(lines, replacements);
        if (stamp >= FirstCodeLine(Split(restored))) throw InvalidMarker();
        return restored;
    }

    internal static string Apply(string pristineText, string identity, int stampLineIndex,
        string? checksumPragma, IReadOnlyDictionary<int, string> directiveReplacements)
    {
        if (!IsHash(identity)) throw new ArgumentException("A complete edit identity is required.", nameof(identity));
        var restored = Restore(pristineText, out var previousIdentity);
        if (previousIdentity != null || restored != pristineText) throw new InvalidDataException("Line edits require pristine stock C#.");
        var lines = Split(pristineText);
        if (stampLineIndex < 0 || stampLineIndex >= lines.Count || !Whitespace(lines[stampLineIndex].Text)
            || stampLineIndex >= FirstCodeLine(lines)) throw new InvalidDataException("The edit stamp requires a pre-existing blank header line.");
        if (checksumPragma != null && !Checksum.IsMatch(checksumPragma)) throw new InvalidDataException("Invalid original-source checksum pragma.");
        var replacements = new Dictionary<int, string>();
        foreach (var edit in directiveReplacements)
        {
            if (edit.Key < 0 || edit.Key >= lines.Count || edit.Key == stampLineIndex || !Classic.IsMatch(lines[edit.Key].Text)
                || !Enhanced.IsMatch(edit.Value)) throw new InvalidDataException("Only a complete classic line directive can be replaced.");
            replacements.Add(edit.Key, edit.Value + " " + LineMarker + Encode(lines[edit.Key].Text));
        }
        var stampPrefix = checksumPragma == null ? string.Empty : checksumPragma.TrimEnd() + " ";
        replacements.Add(stampLineIndex, stampPrefix + StampMarker + identity + ":" + Encode(lines[stampLineIndex].Text));
        var result = Join(lines, replacements);
        if (Restore(result, out var appliedIdentity) != pristineText || appliedIdentity != identity)
            throw new InvalidDataException("Generated C# line edits are not exactly reversible.");
        return result;
    }

    internal static int FindStampLine(string pristineText)
    {
        var lines = Split(pristineText);
        var firstCode = FirstCodeLine(lines);
        for (var index = 0; index < firstCode; index++)
            if (Whitespace(lines[index].Text)) return index;
        return -1;
    }

    private static int FirstCodeLine(IReadOnlyList<PhysicalLine> lines)
    {
        for (var index = 0; index < lines.Count; index++)
        {
            var text = lines[index].Text.TrimStart(' ', '\t');
            if (text.Length != 0 && !text.StartsWith("//", StringComparison.Ordinal) && !text.StartsWith("#", StringComparison.Ordinal)) return index;
        }
        return lines.Count;
    }

    private static List<PhysicalLine> Split(string text)
    {
        var lines = new List<PhysicalLine>();
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != '\r' && text[index] != '\n') continue;
            var end = index;
            if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
            lines.Add(new PhysicalLine(text.Substring(start, end - start), text.Substring(end, index - end + 1)));
            start = index + 1;
        }
        if (start < text.Length || lines.Count == 0) lines.Add(new PhysicalLine(text.Substring(start), string.Empty));
        return lines;
    }

    private static string Join(IReadOnlyList<PhysicalLine> lines, IReadOnlyDictionary<int, string> replacements)
    {
        var result = new StringBuilder();
        for (var index = 0; index < lines.Count; index++)
            result.Append(replacements.TryGetValue(index, out var replacement) ? replacement : lines[index].Text).Append(lines[index].Ending);
        return result.ToString();
    }
    private static bool Whitespace(string text) => text.All(character => character is ' ' or '\t');
    private static bool Directive(string text, string keyword) => text.StartsWith(keyword, StringComparison.Ordinal)
        && text.Length > keyword.Length && text[keyword.Length] is ' ' or '\t';
    private static bool IsHash(string value) => value.Length == 64 && value.All(character => character is >= '0' and <= '9' or >= 'A' and <= 'F');
    private static string Hash(string text)
    {
        using var hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(Utf8.GetBytes(text))).Replace("-", string.Empty);
    }
    private static string Encode(string text) => Convert.ToBase64String(Utf8.GetBytes(text));
    private static string Decode(string encoded)
    {
        try
        {
            var value = Utf8.GetString(Convert.FromBase64String(encoded));
            if (Encode(value) != encoded || value.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0) throw InvalidMarker();
            return value;
        }
        catch (Exception error) when (error is ArgumentException or FormatException)
        { throw new InvalidDataException("Invalid generated C# line-edit marker.", error); }
    }
    private static InvalidDataException InvalidMarker() => new("Invalid generated C# line-edit marker.");
    private sealed class PhysicalLine
    {
        internal PhysicalLine(string text, string ending) { Text = text; Ending = ending; }
        internal string Text { get; }
        internal string Ending { get; }
    }
}
