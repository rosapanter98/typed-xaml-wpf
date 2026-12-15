using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace TypedXaml.Wpf.Shared;

internal enum CompactOptOut { Compact, Properties, Extensions }

// Shared by the CLI and VS. Only plan changes to the supplied snapshot. The caller
// owns the preview, stale-buffer check, undo or rollback and verification.
internal static class CompactProjectEdit
{
    internal static string PropertyName(CompactOptOut option) => option switch
    {
        CompactOptOut.Compact => "TypedXamlCompact",
        CompactOptOut.Properties => "TypedXamlImplicitProperties",
        CompactOptOut.Extensions => "TypedXamlImplicitExtensions",
        _ => throw new ArgumentOutOfRangeException(nameof(option))
    };

    internal static bool TryPlan(string projectXml, CompactOptOut option, out string updated, out string reason)
    {
        updated = projectXml;
        var property = PropertyName(option);
        reason = "Edit " + property + " manually. Expected one unconditional literal or an omitted setting in an SDK project.";
        try
        {
            using var reader = XmlReader.Create(new StringReader(projectXml),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XDocument.Load(reader, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo).Root;
            if (root is null || root.Name != "Project" || root.Attribute("Sdk") is null || root.IsEmpty)
                return false;

            var matches = root.Descendants().Where(e =>
                string.Equals(e.Name.LocalName, property, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length > 1) return false;
            if (matches.Length == 1)
            {
                var element = matches[0];
                var group = element.Parent;
                if (group is null || group.Name != "PropertyGroup" || group.Parent != root ||
                    group.Attributes().Any(a => a.Name != "Label") || element.HasAttributes ||
                    element.FirstNode is not XText value || value is XCData || value.NextNode is not null)
                    return false;
                if (string.Equals(value.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase))
                {
                    reason = property + " is already false.";
                    return false;
                }
                if (!string.Equals(value.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase)) return false;
                // XML line endings can be normalized. Locate the literal in the original source.
                var start = projectXml.IndexOf('>', Offset(projectXml, element)) + 1;
                var end = projectXml.IndexOf('<', start);
                if (end < start || !string.Equals(projectXml.Substring(start, end - start).Trim(), "true",
                    StringComparison.OrdinalIgnoreCase)) return false;
                while (char.IsWhiteSpace(projectXml[start])) start++;
                updated = projectXml.Remove(start, 4).Insert(start, "false");
            }
            else
            {
                // Insert before the closing tag, never into a conditional group. Leave
                // comments, imports, whitespace and any text after the root untouched.
                var closing = Regex.Match(projectXml, @"</Project\s*>");
                if (!closing.Success || closing.NextMatch().Success) return false;
                var end = closing.Index;
                var newline = projectXml.Contains("\r\n") ? "\r\n" : "\n";
                var indent = projectXml.Contains(newline + "\t") ? "\t" : "  ";
                var xml = indent + "<PropertyGroup>" + newline +
                    indent + indent + "<" + property + ">false</" + property + ">" + newline +
                    indent + "</PropertyGroup>" + newline;
                updated = projectXml.Insert(end, (end > 0 && projectXml[end - 1] != '\n' ? newline : "") + xml);
            }
            reason = "";
            return true;
        }
        catch (XmlException)
        {
            reason = "The project XML could not be read safely.";
            return false;
        }
    }

    private static int Offset(string source, IXmlLineInfo location)
    {
        var offset = 0;
        for (var line = 1; line < location.LineNumber; line++)
        {
            while (offset < source.Length && source[offset] != '\n' && source[offset] != '\r') offset++;
            if (offset < source.Length && source[offset++] == '\r' && offset < source.Length && source[offset] == '\n') offset++;
        }
        return offset + location.LinePosition - 1;
    }
}
