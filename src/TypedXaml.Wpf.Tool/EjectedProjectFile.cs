using System.Globalization;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private sealed record EjectedCompileItems(string? Configuration, string? Framework, string[] Files);

    private static string PrepareEjectedProject(string project, string source,
        IReadOnlyList<EjectedCompileItems>? compileAdditions = null)
    {
        const string packageId = "TypedXaml.Wpf";
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new StringReader(source), settings);
            document = XDocument.Load(reader, LoadOptions.SetLineInfo);
        }
        catch (XmlException error)
        {
            throw new InvalidDataException($"{project}: Could not read the project XML for ejection. {error.Message}", error);
        }

        var root = document.Root;
        if (!Path.GetExtension(project).Equals(".csproj", StringComparison.OrdinalIgnoreCase) ||
            root is null || root.Name.LocalName != "Project" ||
            root.Name.NamespaceName is not ("" or "http://schemas.microsoft.com/developer/msbuild/2003"))
            throw new InvalidDataException($"{project}: Ejection requires an SDK-style C# project.");

        var ns = root.Name.Namespace;
        var hasSdk = !string.IsNullOrWhiteSpace(root.Attribute("Sdk")?.Value) ||
            root.Elements(ns + "Sdk").Any(sdk => !string.IsNullOrWhiteSpace(sdk.Attribute("Name")?.Value)) ||
            root.Elements(ns + "Import").Any(import => !string.IsNullOrWhiteSpace(import.Attribute("Sdk")?.Value));
        if (!hasSdk)
            throw new InvalidDataException($"{project}: Ejection requires an SDK declared in the C# project.");

        var references = root.Descendants(ns + "PackageReference").ToArray();
        if (references.Any(reference => HasPackageId(reference, "XamlToCSharpGenerator.Generator.WPF") ||
                                        HasPackageId(reference, "XamlToCSharpGenerator.Build.WPF")))
            throw new InvalidDataException($"{project}: Ejection requires TypedXaml.Wpf. Remove or migrate the legacy WPF generator reference first.");

        var matching = references.Where(reference => HasPackageId(reference, packageId)).ToArray();
        if (matching.Length != 1)
            throw UnsupportedReference();

        var item = matching[0];
        var group = item.Parent;
        if (group is null || group.Name != ns + "ItemGroup" || group.Parent != root ||
            item.Attribute("Condition") is not null || group.Attribute("Condition") is not null ||
            item.Attribute("Update") is not null || item.Attribute("Remove") is not null ||
            !string.Equals(item.Attribute("Include")?.Value.Trim(), packageId, StringComparison.OrdinalIgnoreCase))
            throw UnsupportedReference();

        // The XML reader locates the authored tokens. Keep the rest of the text
        // unchanged, including encoding markers handled by the caller, quotes,
        // comments, and any sibling items on the same line.
        var lineStarts = ProjectLineStarts(source);

        var location = (IXmlLineInfo)item;
        var lineStart = lineStarts[location.LineNumber - 1];
        var start = lineStart + location.LinePosition - 2; // LinePosition points to the name after '<'.
        using var exactReader = XmlReader.Create(new StringReader(source), settings);
        var exactLocation = (IXmlLineInfo)exactReader;
        while (exactReader.Read())
        {
            if (exactReader.NodeType != XmlNodeType.Element || exactLocation.LineNumber != location.LineNumber ||
                exactLocation.LinePosition != location.LinePosition)
                continue;

            var depth = exactReader.Depth;
            if (exactReader.IsEmptyElement)
                return RewriteProject(start, TagEnd(start));
            while (exactReader.Read())
            {
                if (exactReader.NodeType == XmlNodeType.EndElement && exactReader.Depth == depth)
                    return RewriteProject(start, TagEnd(lineStarts[exactLocation.LineNumber - 1] + exactLocation.LinePosition - 3));
            }
            break;
        }

        throw new InvalidDataException($"{project}: Could not locate the authored TypedXaml.Wpf package reference.");

        InvalidDataException UnsupportedReference() => new(
            $"{project}: Ejection requires exactly one unconditioned <PackageReference Include=\"{packageId}\"> in an unconditioned project ItemGroup. " +
            "Check duplicate, conditional, imported, or combined package items.");

        int TagEnd(int offset)
        {
            var quote = '\0';
            for (var index = offset + 1; index < source.Length; index++)
            {
                var character = source[index];
                if (quote != '\0')
                {
                    if (character == quote) quote = '\0';
                }
                else if (character is '\'' or '"') quote = character;
                else if (character == '>') return index + 1;
            }

            throw new InvalidDataException($"{project}: Could not find the end of the authored package reference.");
        }

        string RewriteProject(int rangeStart, int rangeEnd)
        {
            var remainingLine = source.AsSpan(rangeEnd);
            var lineLength = remainingLine.IndexOfAny('\r', '\n');
            if (lineLength < 0) lineLength = remainingLine.Length;
            if (source.AsSpan(lineStart, rangeStart - lineStart).IndexOfAnyExcept(' ', '\t') < 0 &&
                remainingLine[..lineLength].IndexOfAnyExcept(' ', '\t') < 0)
            {
                rangeStart = lineStart;
                rangeEnd += lineLength;
                if (rangeEnd < source.Length && source[rangeEnd] == '\r') rangeEnd++;
                if (rangeEnd < source.Length && source[rangeEnd] == '\n') rangeEnd++;
            }
            var removedLength = rangeEnd - rangeStart;
            var stock = source.Remove(rangeStart, removedLength);
            if (compileAdditions is not { Count: > 0 }) return stock;

            while (exactReader.Read())
            {
                if (exactReader.NodeType != XmlNodeType.EndElement || exactReader.Depth != 0) continue;

                var closingLine = lineStarts[exactLocation.LineNumber - 1];
                var closingTag = closingLine + exactLocation.LinePosition - 3;
                var indentation = source.AsSpan(closingLine, closingTag - closingLine);
                var onOwnLine = indentation.IndexOfAnyExcept(' ', '\t') < 0;
                var indent = onOwnLine ? indentation.ToString() : "";
                var prefix = exactReader.Prefix.Length == 0 ? "" : exactReader.Prefix + ":";
                var newLine = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" :
                    source.Contains('\n') ? "\n" : source.Contains('\r') ? "\r" : Environment.NewLine;
                var compileItems = new StringBuilder(onOwnLine ? "" : newLine);
                foreach (var addition in compileAdditions)
                {
                    var items = SecurityElement.Escape(string.Join(';', addition.Files.Select(EscapeItemSpec)));
                    var conditions = new List<string>();
                    if (addition.Configuration is { } configuration) conditions.Add($"'$(Configuration)' == '{configuration}'");
                    if (addition.Framework is { } framework) conditions.Add($"'$(TargetFramework)' == '{framework}'");
                    var condition = conditions.Count == 0 ? "" : " Condition=\"" + string.Join(" and ", conditions) + "\"";
                    compileItems.Append(indent).Append("  <").Append(prefix).Append("ItemGroup").Append(condition).Append('>').Append(newLine);
                    compileItems.Append(indent).Append("    <").Append(prefix).Append("Compile Include=\"").Append(items)
                        .Append("\" Exclude=\"@(Compile)\" />").Append(newLine);
                    compileItems.Append(indent).Append("  </").Append(prefix).Append("ItemGroup>").Append(newLine);
                }

                return stock.Insert((onOwnLine ? closingLine : closingTag) - removedLength, compileItems.ToString());
            }

            throw new InvalidDataException($"{project}: Could not locate the project end tag for ejected compile items.");
        }
    }

    private static List<int> ProjectLineStarts(string source)
    {
        var lineStarts = new List<int> { 0 };
        for (var index = 0; index < source.Length; index++)
        {
            if (source[index] == '\r' && index + 1 < source.Length && source[index + 1] == '\n') index++;
            if (source[index] is '\r' or '\n') lineStarts.Add(index + 1);
        }
        return lineStarts;
    }

    private static string EscapeItemSpec(string fileName)
    {
        var result = new StringBuilder(fileName.Length);
        foreach (var character in fileName)
        {
            if (character is '%' or '$' or '@' or '(' or ')' or ';' or '?' or '*' or '\'')
                result.Append('%').Append(((int)character).ToString("X2", CultureInfo.InvariantCulture));
            else
                result.Append(character);
        }
        return result.ToString();
    }

    private static bool HasPackageId(XElement item, string packageId) => item.Attributes()
        .Where(attribute => attribute.Name.NamespaceName.Length == 0 &&
                            attribute.Name.LocalName is "Include" or "Update" or "Remove")
        .SelectMany(attribute => attribute.Value.Split(';', StringSplitOptions.TrimEntries))
        .Any(value => value.Equals(packageId, StringComparison.OrdinalIgnoreCase));
}
