using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private static string PreserveRootDesignHints(string authored, string prepared)
    {
        XNamespace design = "http://schemas.microsoft.com/expression/blend/2008";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace markupCompatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";

        XElement? sourceRoot;
        XElement? preparedRoot;
        try
        {
            sourceRoot = ReadRoot(authored);
            if (sourceRoot is null || !sourceRoot.Attributes().Any(attribute => attribute.Name.Namespace == design))
                return prepared;

            preparedRoot = ReadRoot(prepared);
        }
        catch (XmlException)
        {
            // Native preparation accepts shorthand that may not be authored XML.
            return prepared;
        }

        if (preparedRoot is null || preparedRoot.Name != sourceRoot.Name ||
            (string?)preparedRoot.Attribute(xaml + "Class") != (string?)sourceRoot.Attribute(xaml + "Class"))
            return prepared;

        var ignorable = (string?)sourceRoot.Attribute(markupCompatibility + "Ignorable");
        if (ignorable is null || ignorable != (string?)preparedRoot.Attribute(markupCompatibility + "Ignorable"))
            return prepared;

        var declarations = sourceRoot.Attributes().Where(attribute => attribute.IsNamespaceDeclaration).ToArray();
        if (declarations.Any(declaration => (string?)preparedRoot.Attribute(declaration.Name) != declaration.Value))
            return prepared;

        var aliases = ignorable.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var designAlias = declarations.FirstOrDefault(declaration => declaration.Name.Namespace == XNamespace.Xmlns &&
            declaration.Value == design.NamespaceName && aliases.Contains(declaration.Name.LocalName, StringComparer.Ordinal));
        if (designAlias is null)
            return prepared;

        var insert = new StringBuilder();
        foreach (var hint in sourceRoot.Attributes().Where(attribute => attribute.Name.Namespace == design))
        {
            if (preparedRoot.Attribute(hint.Name) is { } current)
            {
                if (current.Value != hint.Value)
                    return prepared;
                continue;
            }

            insert.Append(' ').Append(designAlias.Name.LocalName).Append(':').Append(hint.Name.LocalName).Append("=\"");
            foreach (var character in hint.Value)
            {
                switch (character)
                {
                    case '&': insert.Append("&amp;"); break;
                    case '<': insert.Append("&lt;"); break;
                    case '>': insert.Append("&gt;"); break;
                    case '"': insert.Append("&quot;"); break;
                    case '\t': insert.Append("&#x9;"); break;
                    case '\r': insert.Append("&#xD;"); break;
                    case '\n': insert.Append("&#xA;"); break;
                    default: insert.Append(character); break;
                }
            }
            insert.Append('"');
        }

        if (insert.Length == 0)
            return prepared;

        var location = (IXmlLineInfo)preparedRoot;
        var offset = 0;
        for (var line = 1; line < location.LineNumber; line++)
        {
            var lineEnd = prepared.AsSpan(offset).IndexOfAny('\r', '\n');
            if (lineEnd < 0)
                return prepared;

            offset += lineEnd;
            if (prepared[offset++] == '\r' && offset < prepared.Length && prepared[offset] == '\n')
                offset++;
        }

        // LINQ to XML points at the first character of the root QName after '<'.
        var nameStart = offset + location.LinePosition - 1;
        if (!location.HasLineInfo() || nameStart <= offset || nameStart >= prepared.Length || prepared[nameStart - 1] != '<')
            return prepared;

        var nameEnd = nameStart;
        while (nameEnd < prepared.Length && prepared[nameEnd] is not (' ' or '\t' or '\r' or '\n' or '/' or '>'))
            nameEnd++;

        return nameEnd > nameStart && nameEnd < prepared.Length
            ? prepared.Insert(nameEnd, insert.ToString())
            : prepared;
    }

    private static XElement? ReadRoot(string text)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(text), settings);
        return XDocument.Load(reader, LoadOptions.SetLineInfo).Root;
    }
}
