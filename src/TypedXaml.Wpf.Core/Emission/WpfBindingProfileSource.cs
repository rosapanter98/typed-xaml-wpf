using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TypedXaml.Wpf.Core.Binding;

namespace TypedXaml.Wpf.Core.Emission;

// Compute once per profiled page, never in the user's application. Logical file
// ownership is checked separately by the report reader and by Visual Studio.
internal sealed class WpfBindingProfileSource
{
    private readonly string text;
    private readonly List<int> lines = new() { 0 };
    internal string Hash { get; }

    internal WpfBindingProfileSource(string source)
    {
        text = Normalize(source);
        Hash = Digest(text);
        for (int i = 0; i < text.Length; i++)
            if (text[i] == '\n') lines.Add(i + 1);
    }

    private static string Normalize(string source) => source.Replace("\r\n", "\n").Replace('\r', '\n');

    internal static string DocumentHash(string source) => Digest(Normalize(source));

    private static string Digest(string value)
    {
        using var sha = SHA256.Create();
        var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(value));
        var result = new StringBuilder(64);
        foreach (byte b in bytes) result.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        return result.ToString();
    }

    internal string SiteId(int line, int column)
    {
        if (line > 0 && line <= lines.Count && column > 0)
        {
            var start = lines[line - 1];
            var end = line < lines.Count ? lines[line] - 1 : text.Length;
            if (column <= end - start && Anchor(start + column - 1) is { } anchor) return Digest(anchor);
        }

        // Lowered property elements may have no original attribute. Only match
        // them across captures from the very same version of this document.
        return Digest(Hash + ":" + line.ToString(CultureInfo.InvariantCulture) + ":" + column.ToString(CultureInfo.InvariantCulture));
    }

    private string? Anchor(int offset)
    {
        // Trigger sites cover the entire rule, including the other conditions
        // in a MultiDataTrigger. XML readers point just past the opening '<'.
        var tag = text.LastIndexOf('<', offset);
        if (tag < 0) return null;
        if (offset == tag) return null;
        if (offset == tag + 1)
            return WpfBindingMigrationEdits.TryScanElementSpan(text, tag, out var end, out _)
                ? text.Substring(tag, end - tag) : null;

        // Identify a binding by its authored opening tag and attribute, not
        // the selected engine or position. Identical tags remain ambiguous.
        if (!WpfBindingMigrationEdits.TryGetValueSpan(text, offset, out var value, out var finish)) return null;
        for (int i = finish + 1; i < text.Length; i++)
        {
            if (text[i] == '<') return null;
            if (text[i] == '>')
                return text.Substring(tag, i + 1 - tag) + "\0" + text.Substring(offset, value - offset);
            if (text[i] is not ('"' or '\'')) continue;
            i = text.IndexOf(text[i], i + 1);
            if (i < 0) return null;
        }
        return null;
    }
}
