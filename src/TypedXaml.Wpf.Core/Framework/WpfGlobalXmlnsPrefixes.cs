using System;
using System.Collections.Generic;

namespace TypedXaml.Wpf.Core.Framework;

// The compiler and the MSBuild selector consume the same project alias list.
internal static class WpfGlobalXmlnsPrefixes
{
    private static readonly char[] Separators = [';', ',', '\r', '\n'];

    internal static Dictionary<string, string> Parse(string? rawValue)
    {
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(rawValue)) return aliases;

        string? lastKey = null;
        foreach (var entry in rawValue!.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = entry.IndexOf('=');
            if (separator < 0) continue;
            var key = entry.Substring(0, separator).Trim();
            var xmlNamespace = entry.Substring(separator + 1).Trim();
            if (xmlNamespace.Length == 0) continue;
            if (string.Equals(key, "assembly", StringComparison.OrdinalIgnoreCase) &&
                lastKey is not null &&
                aliases.TryGetValue(lastKey, out var previous) &&
                previous.StartsWith("clr-namespace:", StringComparison.OrdinalIgnoreCase) &&
                previous.IndexOf(";assembly=", StringComparison.OrdinalIgnoreCase) < 0)
            {
                aliases[lastKey] = previous + ";assembly=" + xmlNamespace;
                continue;
            }
            aliases[key] = xmlNamespace;
            lastKey = key;
        }

        return aliases;
    }
}
