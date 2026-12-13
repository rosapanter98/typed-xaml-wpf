using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace XamlToCSharpGenerator.Build.Tasks;

/// <summary>Exact lexical provenance for surviving authored Native XAML tokens.</summary>
internal sealed class NativeXamlSourceMap
{
    private readonly string originalHash;
    private readonly string preparedHash;
    private readonly int originalLength;
    private readonly int preparedLength;
    private readonly List<MappingSpan> spans;

    private NativeXamlSourceMap(string originalPath, string originalHash, string preparedHash,
        int originalLength, int preparedLength, List<MappingSpan> spans)
    {
        OriginalPath = originalPath;
        this.originalHash = originalHash;
        this.preparedHash = preparedHash;
        this.originalLength = originalLength;
        this.preparedLength = preparedLength;
        this.spans = spans;
    }

    internal string OriginalPath { get; }

    internal static (string PreparedText, string SourceMap) SerializeWithSourceMap(
        string originalPath, string originalText, XDocument finalDocument)
    {
        var originalLines = new LineIndex(originalText);
        var original = LexicalDocument.Read(originalText, originalLines);
        var preparedText = TryPreserveAuthoredLayout(originalText, finalDocument, out var projected, original, originalLines) ??
            finalDocument.ToString(SaveOptions.DisableFormatting);
        return (preparedText, Create(originalPath, originalText, preparedText, finalDocument, original, originalLines, projected));
    }

    internal static string Create(string originalPath, string originalText, string preparedText, XDocument finalDocument)
    {
        var originalLines = new LineIndex(originalText);
        var original = LexicalDocument.Read(originalText, originalLines);
        return Create(originalPath, originalText, preparedText, finalDocument, original, originalLines, serialized: null);
    }

    private static string Create(string originalPath, string originalText, string preparedText, XDocument finalDocument,
        LexicalDocument original, LineIndex originalLines, XDocument? serialized)
    {
        var preparedLines = new LineIndex(preparedText);
        var prepared = LexicalDocument.Read(preparedText, preparedLines);
        serialized ??= XDocument.Parse(preparedText, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
        var finalElements = finalDocument.Root?.DescendantsAndSelf().ToArray() ?? Array.Empty<XElement>();
        var serializedElements = serialized.Root?.DescendantsAndSelf().ToArray() ?? Array.Empty<XElement>();
        if (finalElements.Length != serializedElements.Length || finalElements.Length != prepared.Elements.Count)
            throw new InvalidDataException("Native XAML serialization changed its element inventory.");

        var mappings = new List<MappingSpan>();
        for (var index = 0; index < finalElements.Length; index++)
        {
            var element = finalElements[index];
            var serializedElement = serializedElements[index];
            if (element.Name != serializedElement.Name)
                throw new InvalidDataException("Native XAML serialization changed an element identity.");
            var target = prepared.Elements[index];
            if (!TryOffset(serializedElement, preparedLines, out var serializedStart) || target.Name.Start != serializedStart)
                throw new InvalidDataException("Cannot identify the serialized Native XAML element token.");
            if (TryOffset(element, originalLines, out var originalStart) &&
                original.ElementsByStart.TryGetValue(originalStart, out var authored))
            {
                AddName(mappings, originalText, authored.Name, preparedText, target.Name);
                if (authored.ClosingName is not null && target.ClosingName is not null)
                    AddName(mappings, originalText, authored.ClosingName, preparedText, target.ClosingName);
            }

            foreach (var attribute in element.Attributes())
            {
                var serializedAttribute = serializedElement.Attribute(attribute.Name);
                if (serializedAttribute is null || !TryOffset(serializedAttribute, preparedLines, out var targetStart) ||
                    !prepared.AttributesByStart.TryGetValue(targetStart, out var targetAttribute))
                    throw new InvalidDataException("Cannot identify the serialized Native XAML attribute token.");
                if (!TryOffset(attribute, originalLines, out originalStart) ||
                    !original.AttributesByStart.TryGetValue(originalStart, out var sourceAttribute)) continue;
                AddName(mappings, originalText, sourceAttribute.Name, preparedText, targetAttribute.Name);
                AddValue(mappings, originalText, sourceAttribute, preparedText, targetAttribute, attribute.Value);
            }
            AddText(mappings, originalText, original, originalLines, element,
                preparedText, prepared, preparedLines, serializedElement, target.Name.Start);
        }

        var ordered = Normalize(mappings);
        var xml = new XElement("NativeXamlSourceMap",
            new XAttribute("Version", "1"), new XAttribute("OriginalPath", originalPath),
            new XAttribute("OriginalSHA256", Hash(originalText)), new XAttribute("PreparedSHA256", Hash(preparedText)),
            new XAttribute("OriginalLength", originalText.Length), new XAttribute("PreparedLength", preparedText.Length),
            ordered.Select(span => new XElement("Span", new XAttribute("PreparedStart", span.PreparedStart),
                new XAttribute("OriginalStart", span.OriginalStart), new XAttribute("Length", span.Length))));
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(xml.ToString(SaveOptions.DisableFormatting)));
    }

    /// <summary>Preserves proven authored element coordinates in Native lexical rewrites.</summary>
    internal static string? TryPreserveAuthoredLayout(string originalText, XDocument finalDocument) =>
        TryPreserveAuthoredLayout(originalText, finalDocument, out _);

    private static string? TryPreserveAuthoredLayout(string originalText, XDocument finalDocument, out XDocument? projectedDocument,
        LexicalDocument? original = null, LineIndex? lines = null)
    {
        projectedDocument = null;
        if (finalDocument.Root is not { } root ||
            finalDocument.Declaration?.Encoding is { Length: > 0 } encoding &&
            !encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            lines ??= new LineIndex(originalText);
            original ??= LexicalDocument.Read(originalText, lines);
            var elements = root.DescendantsAndSelf().ToArray();
            if (elements.Length < original.Elements.Count) return null;
            var hasInsertions = elements.Length > original.Elements.Count;
            int sourceIndex = 0;
            var edits = new List<(int Start, int Length, string Text)>();
            for (int index = 0; index < elements.Length; index++)
            {
                var element = elements[index];
                if (hasInsertions && OriginOf(element) is null) continue;
                if (sourceIndex >= original.Elements.Count) return null;
                var source = original.Elements[sourceIndex++];
                if (!TryOffset(element, lines, out var start) || start != source.Name.Start)
                    return null;

                var authoredName = originalText.Substring(source.Name.Start, source.Name.Length);
                var separator = authoredName.IndexOf(':');
                var authoredNamespace = separator < 0 ? element.GetDefaultNamespace() :
                    element.GetNamespaceOfPrefix(authoredName.Substring(0, separator));
                var renamed = authoredNamespace != element.Name.Namespace ||
                    !element.Name.LocalName.Equals(authoredName.Substring(separator + 1), StringComparison.Ordinal);
                if (renamed)
                {
                    var prefix = element.GetDefaultNamespace() == element.Name.Namespace ? string.Empty :
                        element.GetPrefixOfNamespace(element.Name.Namespace);
                    if (prefix is null)
                        return null;
                    var replacement = prefix.Length == 0 ? element.Name.LocalName : prefix + ":" + element.Name.LocalName;
                    edits.Add((source.Name.Start, source.Name.Length, replacement));
                    if (source.ClosingName is { } closingName)
                        edits.Add((closingName.Start, closingName.Length, replacement));
                }

                var retained = new HashSet<int>();
                var addedAttributes = new List<XAttribute>();
                int previous = -1;
                foreach (var attribute in element.Attributes())
                {
                    if (!TryOffset(attribute, lines, out var startOfAttribute))
                    {
                        // XAttribute.ToString uses the parent scope for qualified names.
                        // Don't emit a qualified attribute without an in-scope prefix.
                        if (!attribute.IsNamespaceDeclaration && attribute.Name.Namespace != XNamespace.None &&
                            string.IsNullOrEmpty(element.GetPrefixOfNamespace(attribute.Name.Namespace)))
                            return null;
                        addedAttributes.Add(attribute);
                        continue;
                    }

                    if (!original.AttributesByStart.TryGetValue(startOfAttribute, out var token) ||
                        token.ParentStart != start || startOfAttribute <= previous || !retained.Add(startOfAttribute))
                        return null;
                    previous = startOfAttribute;
                    if (token.DecodedValue != attribute.Value)
                    {
                        // Rewrite only this quoted value. The parsed equality check
                        // below rejects any change in XML namespace or node identity.
                        var replacement = System.Security.SecurityElement.Escape(attribute.Value)!
                            .Replace("\r", "&#xD;").Replace("\n", "&#xA;").Replace("\t", "&#x9;");
                        edits.Add((token.Value.Start, token.Value.Length, replacement));
                    }
                }

                foreach (var token in source.Attributes.Where(item => !retained.Contains(item.Name.Start)))
                {
                    var length = token.Value.Start + token.Value.Length + 1 - token.Name.Start;
                    char[] blank = originalText.Substring(token.Name.Start, length).ToCharArray();
                    for (int i = 0; i < blank.Length; i++)
                        if (blank[i] is not ('\r' or '\n' or '\t')) blank[i] = ' ';
                    edits.Add((token.Name.Start, length, new string(blank)));
                }

                var last = source.Attributes.LastOrDefault();
                var insertion = last is null
                    ? source.Name.Start + source.Name.Length
                    : last.Value.Start + last.Value.Length + 1;
                if (addedAttributes.Count != 0)
                    edits.Add((insertion, 0, " " + string.Join(" ", addedAttributes.Select(attribute => attribute.ToString()))));

                // A compact Grid prepends generated definition elements. Keep those
                // inline, leaving the original header, indentation and children in place.
                if (hasInsertions && element.FirstNode is XElement first && OriginOf(first) is null)
                {
                    var end = originalText.IndexOf('>', insertion);
                    if (end < 0 || renamed) return null;
                    var content = SerializeGeneratedPrefix(element);
                    if (source.ClosingName is null)
                        edits.Add((end - 1, 2, ">" + content + "</" + authoredName + ">"));
                    else
                        edits.Add((end + 1, 0, content));
                }
            }
            if (sourceIndex != original.Elements.Count) return null;

            var result = new StringBuilder(originalText.Length);
            var consumed = 0;
            foreach (var edit in edits.OrderBy(item => item.Start))
            {
                if (edit.Start < consumed) return null;
                result.Append(originalText, consumed, edit.Start - consumed).Append(edit.Text);
                consumed = edit.Start + edit.Length;
            }
            result.Append(originalText, consumed, originalText.Length - consumed);
            var text = result.ToString();
            var parsed = XDocument.Parse(text, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
            if (!XNode.DeepEquals(root, parsed.Root))
                return null;

            // A longer same-line attribute can shift a following element. Keep the
            // projection only when every authored element still has both coordinates.
            var projected = parsed.Root!.DescendantsAndSelf().ToArray();
            for (int index = 0; index < elements.Length; index++)
            {
                var location = (IXmlLineInfo)projected[index];
                var authored = OriginOf(elements[index]);
                if (hasInsertions && authored is null) continue;
                if (authored is null || location.LineNumber != authored.Line || location.LinePosition != authored.Column)
                    return null;
            }

            projectedDocument = parsed;
            return text;
        }
        catch (Exception error) when (error is XmlException or IOException or ArgumentException)
        {
            return null;
        }
    }

    private static string SerializeGeneratedPrefix(XElement parent)
    {
        // Reuse the Grid's namespace in the wrapper so the serializer does not
        // redeclare it on each definition when WPF has an explicit prefix.
        var definitions = parent.Nodes().TakeWhile(node => node is XElement child && OriginOf(child) is null);
        var wrapper = new XElement(parent.GetDefaultNamespace() + "scope", definitions);
        if (parent.Name.Namespace != parent.GetDefaultNamespace() &&
            parent.GetPrefixOfNamespace(parent.Name.Namespace) is { Length: > 0 } prefix)
            wrapper.Add(new XAttribute(XNamespace.Xmlns + prefix, parent.Name.NamespaceName));
        var xml = wrapper.ToString(SaveOptions.DisableFormatting);
        var start = xml.IndexOf('>') + 1;
        return xml.Substring(start, xml.LastIndexOf('<') - start);
    }

    /// <summary>Retains proven origin when a rewrite replaces an existing attribute object.</summary>
    internal static void CopyOrigin(XObject source, XObject replacement)
    {
        var location = OriginOf(source);
        if (location is not null) replacement.AddAnnotation(location);
    }

    internal static bool TryParse(string encoded, out NativeXamlSourceMap? map)
    {
        map = null;
        try
        {
            if (string.IsNullOrWhiteSpace(encoded)) return false;
            var text = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(encoded));
            using var reader = XmlReader.Create(new StringReader(text),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XDocument.Load(reader).Root;
            if (root?.Name != "NativeXamlSourceMap" || (string?)root.Attribute("Version") != "1") return false;
            var path = (string?)root.Attribute("OriginalPath");
            var originalHash = (string?)root.Attribute("OriginalSHA256");
            var preparedHash = (string?)root.Attribute("PreparedSHA256");
            if (string.IsNullOrWhiteSpace(path) || !IsHash(originalHash) || !IsHash(preparedHash) ||
                !Number(root, "OriginalLength", out var originalLength) ||
                !Number(root, "PreparedLength", out var preparedLength)) return false;
            var spans = new List<MappingSpan>();
            var previousEnd = 0;
            foreach (var entry in root.Elements())
            {
                if (entry.Name != "Span" || entry.HasElements || !Number(entry, "PreparedStart", out var target) ||
                    !Number(entry, "OriginalStart", out var original) || !Number(entry, "Length", out var length) ||
                    length == 0 || target < previousEnd || target > preparedLength || original > originalLength ||
                    length > preparedLength - target || length > originalLength - original) return false;
                spans.Add(new MappingSpan(target, original, length));
                previousEnd = target + length;
            }
            map = new NativeXamlSourceMap(path!, originalHash!, preparedHash!, originalLength, preparedLength, spans);
            return true;
        }
        catch (Exception error) when (error is FormatException or XmlException or ArgumentException)
        {
            return false;
        }
    }

    internal bool MatchesSnapshots(string originalText, string preparedText) =>
        originalText.Length == originalLength && preparedText.Length == preparedLength &&
        Hash(originalText) == originalHash && Hash(preparedText) == preparedHash;

    internal bool TryMap(string originalText, string preparedText, int preparedLine, int preparedColumn,
        out int originalLine, out int originalColumn)
    {
        originalLine = originalColumn = 0;
        if (!MatchesSnapshots(originalText, preparedText) ||
            !new LineIndex(preparedText).TryOffset(preparedLine, preparedColumn, out var offset)) return false;
        foreach (var span in spans)
        {
            if (offset < span.PreparedStart) return false;
            if (offset >= span.PreparedStart + span.Length) continue;
            if (string.CompareOrdinal(originalText, span.OriginalStart, preparedText, span.PreparedStart, span.Length) != 0)
                return false;
            new LineIndex(originalText).Location(span.OriginalStart + offset - span.PreparedStart, out originalLine, out originalColumn);
            return true;
        }
        return false;
    }

    // A generated QName prefix has no character mapping. An unknown-element diagnostic
    // may still identify its authored opening token through the whole surviving local name.
    internal bool TryMapElementNameStart(string originalText, string preparedText, int preparedLine, int preparedColumn,
        out int originalLine, out int originalColumn)
    {
        originalLine = originalColumn = 0;
        if (!MatchesSnapshots(originalText, preparedText) ||
            !new LineIndex(preparedText).TryOffset(preparedLine, preparedColumn, out var offset)) return false;
        try
        {
            var prepared = LexicalDocument.Read(preparedText);
            if (!prepared.ElementsByStart.TryGetValue(offset, out var element)) return false;
            var localStart = LocalNameStart(preparedText, element.Name);
            var localLength = element.Name.Start + element.Name.Length - localStart;
            MappingSpan? proof = null;
            foreach (var span in spans)
            {
                if (span.PreparedStart > localStart) break;
                var distance = localStart - span.PreparedStart;
                if (distance <= span.Length && localLength <= span.Length - distance)
                {
                    proof = span;
                    break;
                }
            }
            if (proof is null || string.CompareOrdinal(originalText, proof.OriginalStart,
                    preparedText, proof.PreparedStart, proof.Length) != 0) return false;
            var originalLocalStart = proof.OriginalStart + localStart - proof.PreparedStart;
            foreach (var authored in LexicalDocument.Read(originalText).Elements)
            {
                if (LocalNameStart(originalText, authored.Name) != originalLocalStart ||
                    authored.Name.Start + authored.Name.Length - originalLocalStart != localLength) continue;
                new LineIndex(originalText).Location(authored.Name.Start, out originalLine, out originalColumn);
                return true;
            }
        }
        catch (Exception error) when (error is XmlException or IOException or ArgumentException or InvalidOperationException)
        {
            // Missing lexical proof must leave the stock diagnostic untouched.
        }
        return false;
    }

    private static int LocalNameStart(string text, LexicalSpan name)
    {
        var colon = text.IndexOf(':', name.Start, name.Length);
        return colon < 0 ? name.Start : colon + 1;
    }

    private static void AddText(List<MappingSpan> spans, string source, LexicalDocument original, LineIndex originalLines,
        XElement element, string target, LexicalDocument prepared, LineIndex preparedLines,
        XElement serializedElement, int preparedParentStart)
    {
        if (!TryOffset(element, originalLines, out var originalParentStart) ||
            !original.ElementsByStart.ContainsKey(originalParentStart)) return;
        var nodes = element.Nodes().ToArray();
        var serializedNodes = serializedElement.Nodes().ToArray();
        if (nodes.Length != serializedNodes.Length) return;
        for (var index = 0; index < nodes.Length; index++)
            if (!SameNode(nodes[index], serializedNodes[index])) return;

        for (var index = 0; index < nodes.Length; index++)
        {
            if (nodes[index] is not XText text || serializedNodes[index] is not XText serializedText ||
                !TryOffset(text, originalLines, out var originalStart) ||
                !original.TextByStart.TryGetValue(originalStart, out var authored) ||
                !TryOffset(serializedText, preparedLines, out var preparedStart) ||
                !prepared.TextByStart.TryGetValue(preparedStart, out var emitted) ||
                authored.ParentStart != originalParentStart || emitted.ParentStart != preparedParentStart ||
                authored.IsCData != (text is XCData) || emitted.IsCData != (serializedText is XCData) ||
                authored.Value != text.Value || emitted.Value != text.Value ||
                authored.Content.Length == 0 || authored.Content.Length != emitted.Content.Length ||
                string.CompareOrdinal(source, authored.Content.Start, target, emitted.Content.Start, authored.Content.Length) != 0)
                continue;
            // Whole content only. No entity/newline offsets, delimiter mapping,
            // or content search can manufacture provenance for a changed token.
            spans.Add(new MappingSpan(emitted.Content.Start, authored.Content.Start, authored.Content.Length));
        }
    }

    private static bool SameNode(XNode first, XNode second)
    {
        if (first.NodeType != second.NodeType) return false;
        if (first is XElement element && second is XElement serializedElement) return element.Name == serializedElement.Name;
        if (first is XText text && second is XText serializedText) return text.Value == serializedText.Value;
        if (first is XComment comment && second is XComment serializedComment) return comment.Value == serializedComment.Value;
        if (first is XProcessingInstruction instruction && second is XProcessingInstruction serializedInstruction)
            return instruction.Target == serializedInstruction.Target && instruction.Data == serializedInstruction.Data;
        return false;
    }

    private static void AddName(List<MappingSpan> spans, string source, LexicalSpan original, string target, LexicalSpan prepared)
    {
        var sourceName = source.Substring(original.Start, original.Length);
        var targetName = target.Substring(prepared.Start, prepared.Length);
        if (sourceName == targetName)
            spans.Add(new MappingSpan(prepared.Start, original.Start, original.Length));
        else
        {
            // A namespace prefix can be generated; only the surviving local name is authored.
            var sourcePrefix = sourceName.IndexOf(':') + 1;
            var targetPrefix = targetName.IndexOf(':') + 1;
            if (sourceName.Substring(sourcePrefix) == targetName.Substring(targetPrefix))
                spans.Add(new MappingSpan(prepared.Start + targetPrefix, original.Start + sourcePrefix, original.Length - sourcePrefix));
        }
    }

    private static void AddValue(List<MappingSpan> spans, string source, AttributeToken original,
        string target, AttributeToken prepared, string finalValue)
    {
        if (!TryValue(source, original.Value, out var sourceUnits, out var sourceValue) ||
            !TryValue(target, prepared.Value, out var targetUnits, out var targetValue) ||
            sourceValue != finalValue || targetValue != finalValue || sourceUnits.Count != targetUnits.Count) return;
        if (source[original.Value.Start - 1] == target[prepared.Value.Start - 1])
        {
            spans.Add(new MappingSpan(prepared.Value.Start - 1, original.Value.Start - 1, 1));
            spans.Add(new MappingSpan(prepared.Value.Start + prepared.Value.Length, original.Value.Start + original.Value.Length, 1));
        }
        for (var index = 0; index < sourceUnits.Count; index++)
        {
            var first = sourceUnits[index];
            var second = targetUnits[index];
            if (first.Length == second.Length &&
                string.CompareOrdinal(source, first.Start, target, second.Start, first.Length) == 0)
                spans.Add(new MappingSpan(second.Start, first.Start, first.Length));
        }
    }

    private static bool TryValue(string text, LexicalSpan span, out List<LexicalSpan> units, out string value)
    {
        units = new List<LexicalSpan>();
        var decoded = new StringBuilder();
        var end = span.Start + span.Length;
        for (var offset = span.Start; offset < end;)
        {
            var start = offset;
            var current = text[offset++];
            string content;
            if (current == '&')
            {
                var semicolon = text.IndexOf(';', offset);
                if (semicolon < 0 || semicolon >= end) { value = ""; return false; }
                var entity = text.Substring(offset, semicolon - offset);
                content = entity switch { "amp" => "&", "lt" => "<", "gt" => ">", "apos" => "'", "quot" => "\"", _ => "" };
                if (content.Length == 0)
                {
                    var hex = entity.StartsWith("#x", StringComparison.Ordinal);
                    var digits = entity.StartsWith("#", StringComparison.Ordinal) ? entity.Substring(hex ? 2 : 1) : "";
                    if (!int.TryParse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                        CultureInfo.InvariantCulture, out var scalar) || scalar <= 0 || scalar > 0x10FFFF ||
                        scalar is >= 0xD800 and <= 0xDFFF) { value = ""; return false; }
                    content = char.ConvertFromUtf32(scalar);
                }
                offset = semicolon + 1;
            }
            else if (current is '\r' or '\n' or '\t')
            {
                if (current == '\r' && offset < end && text[offset] == '\n') offset++;
                content = " "; // XML attribute whitespace normalization, before any XAML conversion.
            }
            else content = current.ToString();
            decoded.Append(content);
            foreach (var character in content) units.Add(new LexicalSpan(start, offset - start));
        }
        value = decoded.ToString();
        return true;
    }

    private static List<MappingSpan> Normalize(List<MappingSpan> spans)
    {
        var ordered = spans.GroupBy(span => Tuple.Create(span.PreparedStart, span.OriginalStart, span.Length))
            .Select(group => group.First()).OrderBy(span => span.PreparedStart).ThenBy(span => span.OriginalStart).ToArray();
        var result = new List<MappingSpan>();
        foreach (var next in ordered)
        {
            var previous = result.Count == 0 ? null : result[result.Count - 1];
            if (previous is not null)
            {
                if (previous.PreparedStart == next.PreparedStart && previous.OriginalStart == next.OriginalStart &&
                    previous.Length == next.Length) continue;
                if (next.PreparedStart < previous.PreparedStart + previous.Length)
                    throw new InvalidDataException("Native source provenance overlaps ambiguously.");
                if (previous.PreparedStart + previous.Length == next.PreparedStart &&
                    previous.OriginalStart + previous.Length == next.OriginalStart)
                {
                    result[result.Count - 1] = new MappingSpan(previous.PreparedStart, previous.OriginalStart, previous.Length + next.Length);
                    continue;
                }
            }
            result.Add(next);
        }
        return result;
    }

    private static Origin? OriginOf(XObject value)
    {
        var saved = value.Annotation<Origin>();
        if (saved is not null) return saved;
        var info = (IXmlLineInfo)value;
        return info.HasLineInfo() ? new Origin(info.LineNumber, info.LinePosition) : null;
    }

    private static bool TryOffset(XObject value, LineIndex lines, out int offset)
    {
        var origin = OriginOf(value);
        offset = 0;
        return origin is not null && lines.TryOffset(origin.Line, origin.Column, out offset);
    }

    private static bool Number(XElement element, string name, out int number) =>
        int.TryParse((string?)element.Attribute(name), NumberStyles.None, CultureInfo.InvariantCulture, out number);

    private static bool IsHash(string? value) => value is not null && value.Length == 64 &&
        value.All(character => character is >= '0' and <= '9' or >= 'A' and <= 'F');

    private static string Hash(string text)
    {
        using var algorithm = SHA256.Create();
        return BitConverter.ToString(algorithm.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");
    }

    private sealed class Origin
    {
        internal Origin(int line, int column) { Line = line; Column = column; }
        internal int Line { get; }
        internal int Column { get; }
    }

    private sealed class MappingSpan
    {
        internal MappingSpan(int preparedStart, int originalStart, int length)
        { PreparedStart = preparedStart; OriginalStart = originalStart; Length = length; }
        internal int PreparedStart { get; }
        internal int OriginalStart { get; }
        internal int Length { get; }
    }

    internal sealed class LineIndex
    {
        private readonly string text;
        private readonly int[] starts;
        internal LineIndex(string text)
        {
            this.text = text;
            var lines = new List<int> { 0 };
            for (var index = 0; index < text.Length; index++)
            {
                if (text[index] == '\r')
                {
                    if (index + 1 < text.Length && text[index + 1] == '\n') index++;
                    lines.Add(index + 1);
                }
                else if (text[index] == '\n') lines.Add(index + 1);
            }
            starts = lines.ToArray();
        }
        internal bool TryOffset(int line, int column, out int offset)
        {
            offset = 0;
            if (line <= 0 || line > starts.Length || column <= 0) return false;
            var start = starts[line - 1];
            var end = line == starts.Length ? text.Length : starts[line];
            while (end > start && text[end - 1] is '\r' or '\n') end--;
            if (column - 1 > end - start) return false;
            offset = start + column - 1;
            return true;
        }
        internal void Location(int offset, out int line, out int column)
        {
            var index = Array.BinarySearch(starts, offset);
            if (index < 0) index = ~index - 1;
            line = index + 1;
            column = offset - starts[index] + 1;
        }
    }

    private sealed class LexicalSpan
    {
        internal LexicalSpan(int start, int length) { Start = start; Length = length; }
        internal int Start { get; }
        internal int Length { get; }
    }

    private sealed class AttributeToken
    {
        internal AttributeToken(LexicalSpan name, LexicalSpan value, string decodedValue, int parentStart)
        { Name = name; Value = value; DecodedValue = decodedValue; ParentStart = parentStart; }
        internal LexicalSpan Name { get; }
        internal LexicalSpan Value { get; }
        internal string DecodedValue { get; }
        internal int ParentStart { get; }
    }

    private sealed class TextToken
    {
        internal TextToken(LexicalSpan content, int parentStart, bool isCData, string value)
        { Content = content; ParentStart = parentStart; IsCData = isCData; Value = value; }
        internal LexicalSpan Content { get; }
        internal int ParentStart { get; }
        internal bool IsCData { get; }
        internal string Value { get; }
    }

    private sealed class ElementToken
    {
        internal ElementToken(LexicalSpan name) { Name = name; }
        internal LexicalSpan Name { get; }
        internal LexicalSpan? ClosingName { get; set; }
        internal List<AttributeToken> Attributes { get; } = new();
    }

    private sealed class LexicalDocument
    {
        internal List<ElementToken> Elements { get; } = new();
        internal Dictionary<int, ElementToken> ElementsByStart { get; } = new();
        internal Dictionary<int, AttributeToken> AttributesByStart { get; } = new();
        internal Dictionary<int, TextToken> TextByStart { get; } = new();

        internal static LexicalDocument Read(string text, LineIndex? lines = null)
        {
            var result = new LexicalDocument();
            lines ??= new LineIndex(text);
            var stack = new Stack<ElementToken>();
            // Namespace processing is deliberately disabled: the authored text may
            // receive its namespaces through the compiler's XmlParserContext.
            using var reader = new XmlTextReader(new StringReader(text))
            {
                Namespaces = false,
                Normalization = true,
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            };
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    var element = new ElementToken(Name(reader, lines, text));
                    result.Elements.Add(element);
                    result.ElementsByStart.Add(element.Name.Start, element);
                    var empty = reader.IsEmptyElement;
                    if (reader.MoveToFirstAttribute())
                    {
                        do
                        {
                            var name = Name(reader, lines, text);
                            var offset = name.Start + name.Length;
                            Space(text, ref offset);
                            Require(text, ref offset, '=');
                            Space(text, ref offset);
                            if (offset >= text.Length || text[offset] is not ('\'' or '"'))
                                throw new InvalidDataException("An XML attribute requires a quoted value.");
                            var quote = text[offset++];
                            var start = offset;
                            var end = text.IndexOf(quote, start);
                            if (end < 0) throw new InvalidDataException("Unterminated XML attribute value.");
                            var attribute = new AttributeToken(name, new LexicalSpan(start, end - start), reader.Value, element.Name.Start);
                            element.Attributes.Add(attribute);
                            result.AttributesByStart.Add(name.Start, attribute);
                        } while (reader.MoveToNextAttribute());
                        reader.MoveToElement();
                    }
                    if (!empty) stack.Push(element);
                }
                else if (reader.NodeType == XmlNodeType.EndElement)
                {
                    var name = Name(reader, lines, text);
                    if (stack.Count == 0) throw new InvalidDataException("Unmatched XML closing token.");
                    stack.Pop().ClosingName = name;
                }
                else if (stack.Count != 0 && reader.NodeType is XmlNodeType.Text or XmlNodeType.Whitespace or
                    XmlNodeType.SignificantWhitespace or XmlNodeType.CDATA)
                {
                    if (!lines.TryOffset(reader.LineNumber, reader.LinePosition, out var start))
                        throw new InvalidDataException("The XML reader text has no lexical source position.");
                    var cdata = reader.NodeType == XmlNodeType.CDATA;
                    if (cdata && (start < 9 || string.CompareOrdinal(text, start - 9, "<![CDATA[", 0, 9) != 0))
                        throw new InvalidDataException("The XML reader CDATA content has no exact opening delimiter.");
                    var end = cdata ? text.IndexOf("]]>", start, StringComparison.Ordinal) : text.IndexOf('<', start);
                    if (end < 0) throw new InvalidDataException("The XML reader text has no lexical closing delimiter.");
                    result.TextByStart.Add(start,
                        new TextToken(new LexicalSpan(start, end - start), stack.Peek().Name.Start, cdata, reader.Value));
                }
            }
            if (stack.Count != 0) throw new InvalidDataException("Unterminated XML element.");
            return result;
        }

        private static LexicalSpan Name(XmlTextReader reader, LineIndex lines, string text)
        {
            if (!lines.TryOffset(reader.LineNumber, reader.LinePosition, out var offset) ||
                reader.Name.Length > text.Length - offset ||
                string.CompareOrdinal(text, offset, reader.Name, 0, reader.Name.Length) != 0)
                throw new InvalidDataException("The XML reader name has no exact lexical source token.");
            return new LexicalSpan(offset, reader.Name.Length);
        }

        private static void Space(string text, ref int offset)
        {
            while (offset < text.Length && text[offset] is ' ' or '\t' or '\r' or '\n') offset++;
        }

        private static void Require(string text, ref int offset, char value)
        {
            if (offset >= text.Length || text[offset++] != value)
                throw new InvalidDataException("Invalid XML lexical token.");
        }
    }
}
