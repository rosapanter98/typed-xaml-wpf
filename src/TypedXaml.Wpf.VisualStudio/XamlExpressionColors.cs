using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;
using Colors = TypedXaml.Wpf.VisualStudio.XamlExpressionFormats;

namespace TypedXaml.Wpf.VisualStudio;

internal static class XamlExpressionColors
{
    // Resolve aliases from the current solution, including project-wide prefixes. A linked
    // file must mean the same thing in each target before we decorate its text.
    internal static async Task<ImmutableArray<(TextSpan Span, string Kind)>> FindAsync(
        Project[] contexts, IReadOnlyCollection<string> owners, string path, SourceText text, CancellationToken token)
    {
        var projects = contexts.Where(p => p.Language == LanguageNames.CSharp).ToArray();
        if (!XamlBindingQuickFixProvider.HasCompleteFrameworkCoverage(projects, owners)) return ImmutableArray<(TextSpan, string)>.Empty;
        var source = text.ToString();
        if (source.IndexOf('{') < 0) return ImmutableArray<(TextSpan, string)>.Empty;
        ImmutableArray<(TextSpan, string)>? common = null;
        foreach (var project in projects)
        {
            var input = await XamlBindingQuickFixProvider.GetEditorInputAsync(project, path, source, token).ConfigureAwait(false);
            if (input is not { } page) return ImmutableArray<(TextSpan, string)>.Empty;
            var settings = WpfFrameworkProfile.Instance.BuildParserSettings(page.Compilation, page.Options);
            var spans = Read(text, settings.GlobalXmlnsPrefixes, page.Compilation,
                XamlBindingQuickFixProvider.UsesImplicitExtensions(project), page.Options.CSharpExpressionsEnabled, token);
            if (spans.IsEmpty || common is { } prior && !prior.SequenceEqual(spans)) return ImmutableArray<(TextSpan, string)>.Empty;
            common = spans;
        }
        return common ?? ImmutableArray<(TextSpan, string)>.Empty;
    }

    private static ImmutableArray<(TextSpan Span, string Kind)> Read(SourceText text,
        IReadOnlyDictionary<string, string> prefixes, Compilation compilation,
        bool implicitExtensions, bool expressions, CancellationToken token)
    {
        var colors = ImmutableArray.CreateBuilder<(TextSpan, string)>();
        var table = new NameTable();
        var namespaces = new XmlNamespaceManager(table);
        foreach (var item in prefixes)
            if (item.Key is not ("xml" or "xmlns")) namespaces.AddNamespace(item.Key, item.Value);
        using var input = new StringReader(text.ToString());
        using var reader = XmlReader.Create(input,
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null },
            new XmlParserContext(table, namespaces, null, XmlSpace.None));
        try
        {
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (reader.NodeType != XmlNodeType.Element) continue;
                while (reader.MoveToNextAttribute())
                {
                    var value = reader.Value;
                    if (value.Length < 4 || value[0] != '{' || value[1] == '}' ||
                        reader.NamespaceURI == "http://www.w3.org/2000/xmlns/") continue;
                    var end = 1;
                    while (end < value.Length && !char.IsWhiteSpace(value[end])) end++;
                    if (end == value.Length || end == 1) continue;
                    var colon = value.IndexOf(':', 1, end - 1);
                    var nameStart = colon < 0 ? 1 : colon + 1;
                    var name = value.Substring(nameStart, end - nameStart);
                    if (colon < 0)
                    {
                        if (name != "=" && (!implicitExtensions || !WpfMarkupExtensionSemantics.IsImplicitExtension(
                            name, reader.LookupNamespace(string.Empty), compilation))) continue;
                    }
                    else if (colon == 1 || reader.LookupNamespace(value.Substring(1, colon - 1)) != WpfXmlNamespaces.TypedXaml ||
                        name is not ("Format" or "Expression" or "Visible" or "Not" or "Bind" or "Call" or "TemplateBind"))
                        continue;
                    if (!expressions && name is not ("Bind" or "Call" or "TemplateBind")) continue;

                    var line = (IXmlLineInfo)reader;
                    var raw = text.Lines[line.LineNumber - 1].Start + line.LinePosition - 1 + reader.Name.Length;
                    while (raw < text.Length && text[raw] != reader.QuoteChar) raw++;
                    if (raw >= text.Length) continue;
                    // Translate XML entities and CRLFs back to the exact snapshot positions.
                    var offsets = new int[value.Length + 1];
                    offsets[0] = ++raw;
                    var index = 0;
                    while (index < value.Length && raw < text.Length && text[raw] != reader.QuoteChar)
                    {
                        var ch = text[raw++];
                        if (ch == '&')
                        {
                            while (raw < text.Length && text[raw++] != ';') { }
                            if (char.IsHighSurrogate(value[index])) offsets[++index] = raw;
                        }
                        else if (ch == '\r' && raw < text.Length && text[raw] == '\n') raw++;
                        offsets[++index] = raw;
                    }
                    if (index != value.Length || raw >= text.Length || text[raw] != reader.QuoteChar) continue;
                    void Add(int start, int stop, string kind)
                    {
                        if (start >= 0 && stop <= value.Length && stop > start && offsets[stop] > offsets[start])
                            colors.Add((TextSpan.FromBounds(offsets[start], offsets[stop]), kind));
                    }
                    var outerDepth = Math.Max(0, reader.Depth);
                    var outerBrace = Pair(outerDepth);
                    Add(0, 1, outerBrace);
                    Add(1, end, Colors.Keyword);
                    var last = value.Length;
                    if (value[last - 1] == '}') Add(--last, value.Length, outerBrace);
                    var code = value.Substring(end, last - end).TrimStart();
                    var option = name switch { "Format" => "Pattern", "Bind" => "Path",
                        "TemplateBind" when code.StartsWith("Path", StringComparison.Ordinal) => "Path", _ => "Code" };
                    var strippedOption = false;
                    if (name != "=" && code.StartsWith(option, StringComparison.Ordinal))
                    {
                        var tail = code.Substring(option.Length).TrimStart();
                        if (tail.StartsWith("=", StringComparison.Ordinal) &&
                            !tail.StartsWith("==", StringComparison.Ordinal) &&
                            !tail.StartsWith("=>", StringComparison.Ordinal))
                        {
                            code = tail.Substring(1).TrimStart();
                            strippedOption = true;
                        }
                    }
                    var start = last - code.Length;
                    var trailingStart = -1;
                    if (name != "=" && code.Length > 0 && code[0] is '\'' or '"')
                    {
                        var close = FindClosingQuote(code, 0, code.Length);
                        if (close >= 0)
                        {
                            var afterClose = close + 1;
                            while (afterClose < code.Length && char.IsWhiteSpace(code[afterClose])) afterClose++;
                            if (strippedOption || afterClose >= code.Length || code[afterClose] == ',')
                            {
                                trailingStart = start + close + 1;
                                code = code.Substring(1, close - 1);
                                start++;
                            }
                        }
                    }
                    if (name == "Format")
                    {
                        code = "$\"" + MaskLiteralQuotesInFormat(code) + "\"";
                        start -= 2;
                    }
                    var depth = outerDepth + 1;
                    var parsed = SyntaxFactory.ParseExpression(code, consumeFullText: false);
                    foreach (var part in parsed.DescendantTokens())
                    {
                        if (part.IsMissing) continue;
                        var kind = part.Kind();
                        string? color = kind switch
                        {
                            SyntaxKind.IdentifierToken => Colors.Identifier,
                            SyntaxKind.StringLiteralToken or SyntaxKind.CharacterLiteralToken => Colors.String,
                            SyntaxKind.NumericLiteralToken => Colors.Number,
                            SyntaxKind.OpenParenToken or SyntaxKind.OpenBraceToken or SyntaxKind.OpenBracketToken => Pair(depth++),
                            SyntaxKind.CloseParenToken or SyntaxKind.CloseBraceToken or SyntaxKind.CloseBracketToken => Pair(depth = Math.Max(outerDepth + 1, depth - 1)),
                            _ when SyntaxFacts.IsKeywordKind(kind) => Colors.Keyword,
                            _ => null
                        };
                        if (color is not null) Add(start + part.SpanStart, start + part.Span.End, color);
                    }
                    if (name != "=")
                    {
                        var scan = trailingStart >= 0 ? trailingStart : start + parsed.FullSpan.End;
                        ColorTrailingOptions(value, scan, last, Add);
                    }
                }
                reader.MoveToElement();
            }
        }
        catch (XmlException) { /* Keep completed attributes while the next tag is being edited. */ }
        // Add emits the outer pair before the inner tokens. Publish in source order.
        colors.Sort((left, right) => left.Item1.Start.CompareTo(right.Item1.Start));
        return colors.ToImmutable();
    }

    private static void ColorTrailingOptions(string value, int start, int end, Action<int, int, string> add)
    {
        var i = start;
        while (i < end)
        {
            while (i < end && (char.IsWhiteSpace(value[i]) || value[i] == ',')) i++;
            if (i >= end) break;
            var nameStart = i;
            while (i < end && (char.IsLetterOrDigit(value[i]) || value[i] == '_')) i++;
            var nameEnd = i;
            while (i < end && char.IsWhiteSpace(value[i])) i++;
            if (nameEnd <= nameStart || i >= end || value[i] != '=')
            {
                while (i < end && value[i] != ',') i++;
                continue;
            }
            add(nameStart, nameEnd, Colors.Option);
            i++; // skip '='
            while (i < end && char.IsWhiteSpace(value[i])) i++;
            if (i >= end) break;
            if (value[i] is '\'' or '"')
            {
                var valStart = i;
                var close = FindClosingQuote(value, i, end);
                if (close < 0 || close >= end) break;
                add(valStart, close + 1, Colors.String);
                i = close + 1;
            }
            else if (value[i] == '{')
            {
                var braceDepth = 1;
                i++;
                while (i < end && braceDepth > 0)
                {
                    if (value[i] == '{') braceDepth++;
                    else if (value[i] == '}') braceDepth--;
                    i++;
                }
            }
            else
            {
                var valStart = i;
                while (i < end && value[i] != ',' && !char.IsWhiteSpace(value[i])) i++;
                var token = value.Substring(valStart, i - valStart);
                if (token.Length > 0)
                {
                    var isNum = true;
                    foreach (var ch in token)
                        if (!char.IsDigit(ch) && ch != '.') { isNum = false; break; }
                    add(valStart, i, isNum ? Colors.Number : Colors.Identifier);
                }
            }
        }
    }

    private static int FindClosingQuote(string text, int openIndex, int end)
    {
        var quote = text[openIndex];
        for (var i = openIndex + 1; i < end; i++)
        {
            if (text[i] == '\\')
            {
                i++;
                continue;
            }
            if (text[i] == quote) return i;
        }
        return -1;
    }

    private static string MaskLiteralQuotesInFormat(string pattern)
    {
        if (pattern.IndexOf('"') < 0) return pattern;
        var chars = pattern.ToCharArray();
        var braceDepth = 0;
        for (var i = 0; i < chars.Length; i++)
        {
            var ch = chars[i];
            if (braceDepth == 0)
            {
                if (ch == '{')
                {
                    if (i + 1 < chars.Length && chars[i + 1] == '{') { i++; continue; }
                    braceDepth = 1;
                }
                else if (ch == '}' && i + 1 < chars.Length && chars[i + 1] == '}')
                {
                    i++;
                }
                else if (ch == '"')
                {
                    chars[i] = ' ';
                }
            }
            else
            {
                if (ch == '@' && i + 1 < chars.Length && chars[i + 1] == '"')
                {
                    i += 2;
                    while (i < chars.Length)
                    {
                        if (chars[i] == '"')
                        {
                            if (i + 1 < chars.Length && chars[i + 1] == '"') { i += 2; continue; }
                            break;
                        }
                        i++;
                    }
                }
                else if (ch is '\'' or '"')
                {
                    var close = FindClosingQuote(pattern, i, chars.Length);
                    if (close < 0) break;
                    i = close;
                }
                else if (ch == '{') braceDepth++;
                else if (ch == '}') braceDepth--;
            }
        }
        return new string(chars);
    }

    private static string Pair(int depth) => (((depth % 3) + 3) % 3) switch
    {
        1 => Colors.BracePairLevelTwo,
        2 => Colors.BracePairLevelThree,
        _ => Colors.BracePairLevelOne
    };
}
