using System;
using System.Collections.Generic;

namespace XamlToCSharpGenerator.WPF.Framework;

// The compiler and the MSBuild selector consume the same project alias list.
internal static class WpfGlobalXmlnsPrefixes
{
    private static readonly char[] Separators = [';', ',', '\r', '\n'];

    internal static Dictionary<string, string> Parse(string? rawValue)
    {
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(rawValue)) return aliases;

        foreach (var entry in rawValue!.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = entry.IndexOf('=');
            if (separator < 0) continue;
            var xmlNamespace = entry.Substring(separator + 1).Trim();
            if (xmlNamespace.Length != 0)
                aliases[entry.Substring(0, separator).Trim()] = xmlNamespace;
        }

        return aliases;
    }
}
