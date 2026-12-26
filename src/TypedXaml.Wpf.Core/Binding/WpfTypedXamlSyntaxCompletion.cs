using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>Context-aware completions and Quick Info for Typed XAML 3.6 elements and directives.</summary>
internal static class WpfTypedXamlSyntaxCompletion
{
    private sealed class OpenElement
    {
        internal OpenElement(string? prefix, string localName, string? xmlNamespace,
            Dictionary<string, string> namespaces)
        {
            Prefix = prefix;
            LocalName = localName;
            XmlNamespace = xmlNamespace;
            Namespaces = namespaces;
        }

        internal string? Prefix { get; }
        internal string LocalName { get; }
        internal string? XmlNamespace { get; }
        internal Dictionary<string, string> Namespaces { get; }
        internal HashSet<string> DirectTypedChildren { get; } = new(StringComparer.Ordinal);
        internal bool IsTyped => XmlNamespace is not null && WpfXmlNamespaces.IsTypedXaml(XmlNamespace);
    }

    private sealed class TagInfo
    {
        internal int TagStart { get; set; }
        internal bool IsClosing { get; set; }
        internal int NameStart { get; set; }
        internal int NameEnd { get; set; }
        internal string? Prefix { get; set; }
        internal string LocalName { get; set; } = string.Empty;
        internal Dictionary<string, string> Namespaces { get; } = new(StringComparer.Ordinal);
        internal List<(string? Prefix, string LocalName, int NameStart, int NameEnd, string? Value)> Attributes { get; } = new();
    }

    internal static WpfBindingMemberCompletion? TryComplete(
        XamlFileInput input,
        Compilation compilation,
        GeneratorOptions options,
        bool namespaceOnly,
        int caret,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = input.Text;
        if (caret < 0 || caret > text.Length) return null;

        var globalPrefixes = WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options).GlobalXmlnsPrefixes;
        var (stack, currentTag) = ScanToOffset(text, caret, globalPrefixes, inclusiveEnd: true);
        if (currentTag is null || currentTag.IsClosing) return null;

        var namespaces = MergeNamespaces(globalPrefixes, stack, currentTag.Namespaces);
        bool IsTypedPrefix(string? prefix) =>
            !string.IsNullOrEmpty(prefix) &&
            namespaces.TryGetValue(prefix!, out var ns) &&
            WpfXmlNamespaces.IsTypedXaml(ns);

        // Case 1: Element tag name completion: <tx:| or <tx:Ma|
        if (caret >= currentTag.NameStart && caret <= currentTag.NameEnd)
        {
            var colon = text.IndexOf(':', currentTag.NameStart, currentTag.NameEnd - currentTag.NameStart);
            if (colon <= currentTag.NameStart || caret <= colon) return null;
            var xmlPrefix = text.Substring(currentTag.NameStart, colon - currentTag.NameStart);
            if (!IsTypedPrefix(xmlPrefix)) return null;

            var localStart = colon + 1;
            var localEnd = currentTag.NameEnd;
            var filter = text.Substring(localStart, caret - localStart);
            var parent = stack.Count > 0 ? stack[stack.Count - 1] : null;
            var candidates = GetElementCandidates(parent, stack.Count >= 2 ? stack[stack.Count - 2] : null);
            var matches = candidates
                .Where(name => name.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToImmutableArray();
            return matches.IsEmpty ? null : new WpfBindingMemberCompletion(TextSpan.FromBounds(localStart, localEnd), matches);
        }

        // Case 2 & 3: Attribute name completion inside the start tag (outside attribute quotes).
        if (!TryGetAttributeTokenAtCaret(text, currentTag, caret, out var attrPrefix, out var localAttrStart, out var localAttrEnd))
            return null;

        var attrFilter = text.Substring(localAttrStart, caret - localAttrStart);
        var existingAttrs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attr in currentTag.Attributes)
        {
            if (attr.NameStart <= caret && caret <= attr.NameEnd) continue;
            var key = attr.Prefix is null ? attr.LocalName : attr.Prefix + ":" + attr.LocalName;
            existingAttrs.Add(key);
            if (IsTypedPrefix(attr.Prefix))
                existingAttrs.Add("tx:" + attr.LocalName);
        }

        // Case 2: Prefixed root directives (tx:ThemeGroup, tx:LocSource).
        if (attrPrefix is not null)
        {
            if (!IsTypedPrefix(attrPrefix) || stack.Count != 0) return null;
            var rootAttrs = new List<string>();
            if (!existingAttrs.Contains("tx:LocSource"))
                rootAttrs.Add("LocSource");
            if ((namespaceOnly || string.Equals(currentTag.LocalName, "ResourceDictionary", StringComparison.Ordinal)) &&
                !existingAttrs.Contains("tx:ThemeGroup"))
                rootAttrs.Add("ThemeGroup");

            var rootMatches = rootAttrs
                .Where(name => name.StartsWith(attrFilter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToImmutableArray();
            return rootMatches.IsEmpty ? null : new WpfBindingMemberCompletion(TextSpan.FromBounds(localAttrStart, localAttrEnd), rootMatches);
        }

        // Case 3: Unprefixed attributes on Typed XAML control-flow elements (tx:Match, tx:When in tx:Match, tx:Case, tx:Default, tx:Switch).
        if (!IsTypedPrefix(currentTag.Prefix)) return null;
        var parentElement = stack.Count > 0 ? stack[stack.Count - 1] : null;
        IEnumerable<string>? elementAttrs = currentTag.LocalName switch
        {
            "Match" => new[] { "Value" },
            "Switch" => new[] { "Value" },
            "When" when parentElement is { IsTyped: true, LocalName: "Match" } => new[] { "Type" },
            "Case" when parentElement is { IsTyped: true, LocalName: "Switch" } => new[] { "Is" },
            "Case" when parentElement is { IsTyped: true, LocalName: "Match.Cases" } => new[] { "When", "Template" },
            "Default" when parentElement is { IsTyped: true, LocalName: "Match.Cases" } => new[] { "Template" },
            _ => null
        };
        if (elementAttrs is null) return null;

        var attrMatches = elementAttrs
            .Where(name => !existingAttrs.Contains(name) && name.StartsWith(attrFilter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToImmutableArray();
        return attrMatches.IsEmpty ? null : new WpfBindingMemberCompletion(TextSpan.FromBounds(localAttrStart, localAttrEnd), attrMatches);
    }

    internal static (TextSpan Span, string Content)? TryHover(
        XamlFileInput input,
        Compilation compilation,
        GeneratorOptions options,
        int position,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = input.Text;
        if (position < 0 || position >= text.Length) return null;

        var globalPrefixes = WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options).GlobalXmlnsPrefixes;
        var (stack, currentTag) = ScanToOffset(text, position, globalPrefixes, inclusiveEnd: false);
        if (currentTag is null) return null;

        var namespaces = MergeNamespaces(globalPrefixes, stack, currentTag.Namespaces);
        bool IsTypedPrefix(string? prefix) =>
            !string.IsNullOrEmpty(prefix) &&
            namespaces.TryGetValue(prefix!, out var ns) &&
            WpfXmlNamespaces.IsTypedXaml(ns);

        var parent = stack.Count > 0 ? stack[stack.Count - 1] : null;
        if (currentTag.IsClosing && parent is not null &&
            string.Equals(parent.LocalName, currentTag.LocalName, StringComparison.Ordinal) &&
            string.Equals(parent.Prefix, currentTag.Prefix, StringComparison.Ordinal))
        {
            parent = stack.Count >= 2 ? stack[stack.Count - 2] : null;
        }

        // Hovering element tag name: <tx:Match>, <tx:Case>, <tx:Default>, <tx:When> (inside tx:Match), <tx:Match.Cases>
        if (position >= currentTag.NameStart && position < currentTag.NameEnd && IsTypedPrefix(currentTag.Prefix))
        {
            var span = TextSpan.FromBounds(currentTag.NameStart, currentTag.NameEnd);
            var description = DescribeElement(currentTag.LocalName, parent);
            if (description is not null)
                return (span, "tx:" + currentTag.LocalName + Environment.NewLine + description);
            return null;
        }

        if (currentTag.IsClosing) return null;

        // Hovering an attribute name on the tag.
        foreach (var attr in currentTag.Attributes)
        {
            if (position < attr.NameStart || position >= attr.NameEnd) continue;
            var span = TextSpan.FromBounds(attr.NameStart, attr.NameEnd);

            // Root directives: tx:ThemeGroup, tx:LocSource
            if (IsTypedPrefix(attr.Prefix) && stack.Count == 0)
            {
                if (attr.LocalName == "ThemeGroup" &&
                    string.Equals(currentTag.LocalName, "ResourceDictionary", StringComparison.Ordinal))
                {
                    var groupName = attr.Value?.Trim();
                    var detail = "tx:ThemeGroup" + Environment.NewLine +
                        "Groups peer ResourceDictionaries for compile-time theme parity checking (TX0242) across resource keys and value types.";
                    if (!string.IsNullOrEmpty(groupName))
                        detail += Environment.NewLine + $"Theme group: {groupName}.";
                    return (span, detail);
                }
                if (attr.LocalName == "LocSource")
                {
                    var detail = "tx:LocSource" + Environment.NewLine +
                        "Declares the static resource class for compile-time {tx:Loc} / {Loc} localization (TX0243).";
                    if (TryDescribeLocSource(input, compilation, options, out var resolvedSummary))
                        detail += Environment.NewLine + resolvedSummary;
                    return (span, detail);
                }
            }

            // Unprefixed attributes on Typed XAML 3.6 elements.
            if (attr.Prefix is null && IsTypedPrefix(currentTag.Prefix))
            {
                var content = (currentTag.LocalName, attr.LocalName) switch
                {
                    ("Match", "Value") => "tx:Match.Value" + Environment.NewLine +
                        "Typed binding whose runtime value type is matched against tx:When branches.",
                    ("When", "Type") when parent is { IsTyped: true, LocalName: "Match" } => "tx:When.Type" + Environment.NewLine +
                        "CLR type to match against tx:Match Value. Narrows DataContext inside this branch.",
                    ("Case", "Is") when parent is { IsTyped: true, LocalName: "Switch" } => "tx:Case.Is" + Environment.NewLine +
                        "Literal or enum member value matched against tx:Switch Value.",
                    ("Case", "When") when parent is { IsTyped: true, LocalName: "Match.Cases" } => "tx:Case.When" + Environment.NewLine +
                        "Boolean expression evaluated to decide whether this tx:Case branch is active.",
                    ("Case", "Template") when parent is { IsTyped: true, LocalName: "Match.Cases" } => "tx:Case.Template" + Environment.NewLine +
                        "DataTemplate resource applied when this tx:Case branch matches.",
                    ("Default", "Template") when parent is { IsTyped: true, LocalName: "Match.Cases" } => "tx:Default.Template" + Environment.NewLine +
                        "Fallback DataTemplate resource applied when no tx:Case branch matches.",
                    _ => null
                };
                if (content is not null)
                    return (span, content);
            }
            return null;
        }

        return null;
    }

    /// <summary>Fast syntactic check for Quick Info to avoid semantic work on ordinary WPF tags.</summary>
    internal static bool MayBeSyntaxHover(string tagText, int relativePosition)
    {
        if (relativePosition < 0 || relativePosition >= tagText.Length) return false;
        var start = relativePosition;
        var end = relativePosition + 1;
        while (start > 0 && IsXmlNameChar(tagText[start - 1])) start--;
        while (end < tagText.Length && IsXmlNameChar(tagText[end])) end++;
        if (end <= start) return false;

        var token = tagText.Substring(start, end - start);
        var colon = token.IndexOf(':');
        var local = colon < 0 ? token : token.Substring(colon + 1);

        // Element name right after '<' or '</'
        if (start == 0 || (start == 1 && tagText[0] == '/'))
            return colon > 0 && local is "Match" or "Match.Cases" or "When" or "Case" or "Default";

        // Attribute name followed by '='
        if (!char.IsWhiteSpace(tagText[start - 1])) return false;
        var eq = end;
        while (eq < tagText.Length && char.IsWhiteSpace(tagText[eq])) eq++;
        if (eq >= tagText.Length || tagText[eq] != '=') return false;

        if (colon > 0)
            return local is "ThemeGroup" or "LocSource";

        // Unprefixed attribute on a prefixed control-flow tag
        var tagEnd = 0;
        while (tagEnd < tagText.Length && IsXmlNameChar(tagText[tagEnd])) tagEnd++;
        var tagColon = tagText.IndexOf(':', 0, tagEnd);
        if (tagColon <= 0) return false;
        var tagLocal = tagText.Substring(tagColon + 1, tagEnd - tagColon - 1);
        return (tagLocal, local) is ("Match", "Value") or ("When", "Type") or
            ("Case", "Is" or "When" or "Template") or ("Default", "Template");
    }

    internal static string? DescribeMember(string name) => name switch
    {
        "Match" => "Dispatches on the runtime type of Value across tx:When branches and an optional tx:Default fallback.",
        "Match.Cases" => "Selects a ContentTemplate on a ContentControl using predicate tx:Case branches and an optional tx:Default fallback.",
        "When" => "Branch matching a runtime type inside tx:Match (or a trigger state inside tx:Style / tx:Template).",
        "Case" => "Branch matching a value inside tx:Switch (Is) or a predicate inside tx:Match.Cases (When / Template).",
        "Default" => "Fallback branch rendered when no tx:When or tx:Case branch matches.",
        "ThemeGroup" => "Groups peer ResourceDictionaries for compile-time theme parity checking (TX0242).",
        "LocSource" => "Declares the static resource class for compile-time {tx:Loc} / {Loc} localization (TX0243).",
        "Switch" => "Dispatches on a typed enum or literal Value across tx:Case branches and an optional tx:Default fallback.",
        "Value" => "Typed binding evaluated by this control-flow element.",
        "Type" => "CLR type matched by this tx:When branch; narrows DataContext inside the branch.",
        "Is" => "Literal or enum member value matched by this tx:Case branch.",
        _ => null
    };

    private static string? DescribeElement(string localName, OpenElement? parent) => localName switch
    {
        "Match" => "Dispatches on the runtime type of Value across tx:When Type=\"...\" branches and an optional tx:Default fallback, narrowing DataContext inside each branch.",
        "Match.Cases" => "Selects a ContentTemplate on a ContentControl using predicate tx:Case branches and an optional tx:Default fallback.",
        "When" when parent is { IsTyped: true, LocalName: "Match" } =>
            "Type-match branch inside tx:Match. Renders its child when Value matches Type, narrowing DataContext to that type.",
        "Case" when parent is { IsTyped: true, LocalName: "Switch" } =>
            "Value branch inside tx:Switch. Renders its child when Value equals Is.",
        "Case" when parent is { IsTyped: true, LocalName: "Match.Cases" } =>
            "Predicate branch inside tx:Match.Cases. Applies Template when the Boolean When expression is true.",
        "Case" => "Branch inside tx:Switch (Is=\"...\") or tx:Match.Cases (When=\"...\" Template=\"...\").",
        "Default" when parent is { IsTyped: true, LocalName: "Match" } =>
            "Fallback branch inside tx:Match rendered when no tx:When branch matches the runtime type.",
        "Default" when parent is { IsTyped: true, LocalName: "Switch" } =>
            "Fallback branch inside tx:Switch rendered when no tx:Case branch matches Value.",
        "Default" when parent is { IsTyped: true, LocalName: "Match.Cases" } =>
            "Fallback branch inside tx:Match.Cases used when no tx:Case predicate matches.",
        "Default" => "Fallback branch inside tx:Match, tx:Switch, or tx:Match.Cases when no branch matches.",
        _ => null
    };

    private static IEnumerable<string> GetElementCandidates(OpenElement? parent, OpenElement? grandParent)
    {
        if (parent is null) return Array.Empty<string>();
        if (parent.IsTyped)
        {
            switch (parent.LocalName)
            {
                case "Match":
                    return parent.DirectTypedChildren.Contains("Default")
                        ? new[] { "When" }
                        : new[] { "When", "Default" };
                case "Switch":
                case "Match.Cases":
                    return parent.DirectTypedChildren.Contains("Default")
                        ? new[] { "Case" }
                        : new[] { "Case", "Default" };
                case "If":
                    return parent.DirectTypedChildren.Contains("Else")
                        ? new[] { "Await", "For", "If", "Match", "Switch" }
                        : new[] { "Await", "Else", "For", "If", "Match", "Switch" };
                case "For":
                    return parent.DirectTypedChildren.Contains("Empty")
                        ? new[] { "Await", "For", "If", "Match", "Switch" }
                        : new[] { "Await", "Empty", "For", "If", "Match", "Switch" };
                case "Await":
                    return new[] { "Error", "Loaded", "Loading" }
                        .Where(name => !parent.DirectTypedChildren.Contains(name));
                case "Style":
                    return new[] { "When" };
                case "Template":
                    return new[] { "Await", "For", "If", "Match", "Switch", "When" };
                case "When" when grandParent is { IsTyped: true, LocalName: "Template" }:
                    return new[] { "Set" };
            }
        }

        if (parent.LocalName == "ResourceDictionary" ||
            parent.LocalName.EndsWith(".Resources", StringComparison.Ordinal))
            return new[] { "Style", "Template" };

        if (parent.LocalName is "DataGrid" or "DataGrid.Columns")
            return new[] { "Column" };

        if (parent.LocalName == "ContentControl")
            return new[] { "Await", "For", "If", "Match", "Match.Cases", "Switch" };

        return new[] { "Await", "For", "If", "Match", "Switch" };
    }

    private static bool TryDescribeLocSource(
        XamlFileInput input,
        Compilation compilation,
        GeneratorOptions options,
        out string summary)
    {
        summary = string.Empty;
        var profile = WpfFrameworkProfile.Instance;
        var settings = profile.BuildParserSettings(compilation, options);
        if (WpfBindingMigrationEdits.TryRead(input.Text, settings.GlobalXmlnsPrefixes) is not { } xml)
            return false;
        var parsed = profile.CreateNativeParser(compilation, options, settings).Parse(input);
        if (parsed.Document is not { IsValid: true } document) return false;
        var context = new BindingContext(document, compilation,
            XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation),
            ImmutableArray.CreateBuilder<DiagnosticInfo>(), options.StrictMode,
            options.CSharpExpressionsEnabled, options.ImplicitCSharpExpressionsEnabled)
            .WithXmlNamespaces(document.RootObject.XmlNamespaces);
        if (WpfNativeLocalization.TryResolveSourceType(xml.Root, context) is not { } sourceType)
            return false;

        var keyCount = WpfNativeLocalization.EnumeratePublicStaticStringProperties(sourceType).Count();
        summary = $"Resolved source: {sourceType.ToDisplayString()} ({keyCount} {(keyCount == 1 ? "key" : "keys")}).";
        return true;
    }

    private static bool TryGetAttributeTokenAtCaret(
        string text,
        TagInfo tag,
        int caret,
        out string? prefix,
        out int localStart,
        out int localEnd)
    {
        prefix = null;
        localStart = caret;
        localEnd = caret;
        if (caret <= tag.NameEnd) return false;

        // Ensure caret is not inside a quoted attribute value.
        var quote = '\0';
        for (var i = tag.NameEnd; i < caret; i++)
        {
            var ch = text[i];
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
            }
            else if (ch is '"' or '\'')
            {
                quote = ch;
            }
        }
        if (quote != '\0') return false;

        var start = caret;
        var end = caret;
        while (start > tag.NameEnd && IsXmlNameChar(text[start - 1])) start--;
        while (end < text.Length && IsXmlNameChar(text[end])) end++;
        if (start == tag.NameEnd || !char.IsWhiteSpace(text[start - 1])) return false;

        var colon = text.IndexOf(':', start, end - start);
        if (colon >= 0)
        {
            if (colon == start || caret <= colon) return false;
            prefix = text.Substring(start, colon - start);
            localStart = colon + 1;
            localEnd = end;
            return true;
        }

        localStart = start;
        localEnd = end;
        return true;
    }

    private static (List<OpenElement> Stack, TagInfo? CurrentTag) ScanToOffset(
        string text,
        int targetOffset,
        IReadOnlyDictionary<string, string> globalPrefixes,
        bool inclusiveEnd)
    {
        var stack = new List<OpenElement>();
        var i = 0;
        var len = text.Length;
        while (i < len)
        {
            var lt = text.IndexOf('<', i);
            if (lt < 0 || lt > targetOffset)
                return (stack, null);

            if (lt + 3 < len && text[lt + 1] == '!' && text[lt + 2] == '-' && text[lt + 3] == '-')
            {
                var closeComment = text.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                if (closeComment < 0) return (stack, null);
                i = closeComment + 3;
                if (targetOffset < i) return (stack, null);
                continue;
            }

            if (lt + 1 < len && text[lt + 1] == '?')
            {
                var closePi = text.IndexOf("?>", lt + 2, StringComparison.Ordinal);
                if (closePi < 0) return (stack, null);
                i = closePi + 2;
                if (targetOffset < i) return (stack, null);
                continue;
            }

            if (lt + 8 < len && string.CompareOrdinal(text, lt, "<![CDATA[", 0, 9) == 0)
            {
                var closeCdata = text.IndexOf("]]>", lt + 9, StringComparison.Ordinal);
                if (closeCdata < 0) return (stack, null);
                i = closeCdata + 3;
                if (targetOffset < i) return (stack, null);
                continue;
            }

            var tag = ParseTag(text, lt, out var tagEnd, out var selfClosing);
            if (tag is null)
            {
                i = lt + 1;
                continue;
            }

            // If targetOffset falls inside this tag (before its '>' or before the next '<' for an incomplete tag)
            var endedAtNextTag = tagEnd < len && text[tagEnd] == '<';
            if (targetOffset >= lt && (endedAtNextTag ? (inclusiveEnd ? targetOffset <= tagEnd : targetOffset < tagEnd) : targetOffset <= tagEnd))
                return (stack, tag);

            if (tag.IsClosing)
            {
                for (var idx = stack.Count - 1; idx >= 0; idx--)
                {
                    if (string.Equals(stack[idx].LocalName, tag.LocalName, StringComparison.Ordinal) &&
                        string.Equals(stack[idx].Prefix, tag.Prefix, StringComparison.Ordinal))
                    {
                        stack.RemoveRange(idx, stack.Count - idx);
                        break;
                    }
                }
            }
            else
            {
                var merged = MergeNamespaces(globalPrefixes, stack, tag.Namespaces);
                string? ns = null;
                if (tag.Prefix is not null)
                    merged.TryGetValue(tag.Prefix, out ns);
                else
                    merged.TryGetValue(string.Empty, out ns);

                if (stack.Count > 0 && WpfXmlNamespaces.IsTypedXaml(ns))
                    stack[stack.Count - 1].DirectTypedChildren.Add(tag.LocalName);

                if (!selfClosing)
                    stack.Add(new OpenElement(tag.Prefix, tag.LocalName, ns, tag.Namespaces));
            }

            i = tagEnd < len && text[tagEnd] == '>' ? tagEnd + 1 : Math.Max(lt + 1, tagEnd);
        }

        return (stack, null);
    }

    private static TagInfo? ParseTag(string text, int lt, out int endOffset, out bool selfClosing)
    {
        endOffset = lt;
        selfClosing = false;
        var len = text.Length;
        var cursor = lt + 1;
        if (cursor >= len) return null;

        var isClosing = false;
        if (text[cursor] == '/')
        {
            isClosing = true;
            cursor++;
        }
        if (cursor >= len || !IsXmlNameStartChar(text[cursor]))
            return null;

        var nameStart = cursor;
        while (cursor < len && IsXmlNameChar(text[cursor])) cursor++;
        var nameEnd = cursor;

        var fullName = text.Substring(nameStart, nameEnd - nameStart);
        var colon = fullName.IndexOf(':');
        var tag = new TagInfo
        {
            TagStart = lt,
            IsClosing = isClosing,
            NameStart = nameStart,
            NameEnd = nameEnd,
            Prefix = colon > 0 ? fullName.Substring(0, colon) : null,
            LocalName = colon >= 0 ? fullName.Substring(colon + 1) : fullName
        };

        while (cursor < len)
        {
            while (cursor < len && char.IsWhiteSpace(text[cursor])) cursor++;
            if (cursor >= len)
            {
                endOffset = cursor;
                return tag;
            }
            if (text[cursor] == '>')
            {
                endOffset = cursor;
                return tag;
            }
            if (text[cursor] == '/' && cursor + 1 < len && text[cursor + 1] == '>')
            {
                selfClosing = true;
                endOffset = cursor + 1;
                return tag;
            }
            if (text[cursor] == '<')
            {
                // Unclosed tag stopped at the start of the next element.
                endOffset = cursor;
                return tag;
            }

            if (isClosing || !IsXmlNameStartChar(text[cursor]))
            {
                cursor++;
                continue;
            }

            var attrNameStart = cursor;
            while (cursor < len && IsXmlNameChar(text[cursor])) cursor++;
            var attrNameEnd = cursor;
            var attrFullName = text.Substring(attrNameStart, attrNameEnd - attrNameStart);
            var attrColon = attrFullName.IndexOf(':');
            var attrPrefix = attrColon > 0 ? attrFullName.Substring(0, attrColon) : null;
            var attrLocal = attrColon >= 0 ? attrFullName.Substring(attrColon + 1) : attrFullName;

            var afterName = cursor;
            while (cursor < len && char.IsWhiteSpace(text[cursor])) cursor++;
            string? attrValue = null;
            if (cursor < len && text[cursor] == '=')
            {
                cursor++;
                while (cursor < len && char.IsWhiteSpace(text[cursor])) cursor++;
                if (cursor < len && text[cursor] is '"' or '\'')
                {
                    var quote = text[cursor++];
                    var valStart = cursor;
                    while (cursor < len && text[cursor] != quote) cursor++;
                    attrValue = text.Substring(valStart, cursor - valStart);
                    if (cursor < len && text[cursor] == quote) cursor++;
                }
            }
            else
            {
                cursor = afterName;
            }

            if (attrPrefix is null && attrLocal == "xmlns" && attrValue is not null)
                tag.Namespaces[string.Empty] = attrValue;
            else if (attrPrefix == "xmlns" && attrValue is not null)
                tag.Namespaces[attrLocal] = attrValue;
            else
                tag.Attributes.Add((attrPrefix, attrLocal, attrNameStart, attrNameEnd, attrValue));
        }

        endOffset = len;
        return tag;
    }

    private static Dictionary<string, string> MergeNamespaces(
        IReadOnlyDictionary<string, string> globalPrefixes,
        List<OpenElement> stack,
        Dictionary<string, string> currentTagNamespaces)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in globalPrefixes)
            merged[entry.Key] = entry.Value;
        foreach (var open in stack)
            foreach (var entry in open.Namespaces)
                merged[entry.Key] = entry.Value;
        foreach (var entry in currentTagNamespaces)
            merged[entry.Key] = entry.Value;
        return merged;
    }

    private static bool IsXmlNameStartChar(char ch) => char.IsLetter(ch) || ch == '_';
    private static bool IsXmlNameChar(char ch) => char.IsLetterOrDigit(ch) || ch is '_' or ':' or '.' or '-';
}
