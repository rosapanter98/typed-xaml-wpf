using System;
using System.Collections.Generic;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Emission;

namespace XamlToCSharpGenerator.WPF.Binding;

// Explicit compiler syntax adds binding options without changing compact expression semantics.
internal sealed class WpfExpressionOptions
{
    private static readonly MarkupExpressionParser Parser = new();

    private WpfExpressionOptions(string code, string? fallback, string? stringFormat, bool hasNonEmptyStringFormat,
        string? error, bool isVisibility, string? elementName = null)
    {
        Code = code;
        FallbackExpression = fallback;
        StringFormatExpression = stringFormat;
        HasNonEmptyStringFormat = hasNonEmptyStringFormat;
        Error = error;
        IsVisibility = isVisibility;
        ElementName = elementName;
    }

    internal string Code { get; }
    internal string? FallbackExpression { get; }
    internal string? StringFormatExpression { get; }
    internal bool HasNonEmptyStringFormat { get; }
    internal string? Error { get; }
    internal bool IsVisibility { get; }
    internal string? ElementName { get; }

    internal static bool IsMarker(string value, BindingContext context) => TryGetMarker(value, context, out _);

    private static bool TryGetMarker(string value, BindingContext context, out bool isVisibility)
    {
        isVisibility = false;
        var raw = value.Trim();
        // An owned head remains compiler syntax when its argument list is malformed.
        if (raw.Length < 2 || raw[0] != '{' || raw[raw.Length - 1] != '}' ||
            raw.StartsWith("{}", StringComparison.Ordinal) ||
            !XamlMarkupArgumentSemantics.TryParseHead(raw.Substring(1, raw.Length - 2), out var name, out _) ||
            !XamlTokenSplitSemantics.TrySplitAtFirstSeparator(name, ':', out var prefix, out var local) ||
            local is not ("Expression" or "Visible") || !context.XmlNamespaces.TryGetValue(prefix, out var uri) || uri != WpfCompiledBinding.XmlNamespace)
            return false;
        isVisibility = local == "Visible";
        return true;
    }

    internal static bool ContainsMarker(string value, BindingContext context)
    {
        var raw = value.Trim();
        if (raw.StartsWith("{}", StringComparison.Ordinal)) return false;
        if (IsMarker(raw, context)) return true;
        if (!Parser.TryParseMarkupExtension(raw, out var markup)) return false;
        foreach (var argument in markup.Arguments)
        {
            var token = (argument.RawValue ?? argument.Value).Trim();
            // Quoted leaves and escaped markup are data, not nested compiler syntax.
            if (!XamlQuotedValueSemantics.IsWrapped(token) && !token.StartsWith("{}", StringComparison.Ordinal) &&
                ContainsMarker(token, context)) return true;
        }
        return false;
    }

    internal static WpfExpressionOptions? Parse(string value, BindingContext context)
    {
        if (!TryGetMarker(value, context, out var isVisibility)) return null;
        if (!Parser.TryParseMarkupExtension(value.Trim(), out var markup)) return Failure("Invalid expression markup arguments.");
        string? code = null;
        string? fallback = null;
        string? stringFormat = null;
        string? elementName = null;
        var hasNonEmptyStringFormat = false;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var argument in markup.Arguments)
        {
            if (!argument.IsNamed)
            {
                if (code is not null) return Failure("Specify one expression, positionally or with Code, not both.");
                code = XamlQuotedValueSemantics.TrimAndUnquote(argument.Value).Trim();
                continue;
            }
            if (!names.Add(argument.Name!)) return Failure("Repeated option '" + argument.Name + "' is not supported.");
            if (argument.Name == "Code")
            {
                if (code is not null) return Failure("Specify one expression, positionally or with Code, not both.");
                code = XamlQuotedValueSemantics.TrimAndUnquote(argument.Value).Trim();
            }
            else if (argument.Name == "FallbackValue")
            {
                var literal = XamlQuotedValueSemantics.TrimAndUnquote(argument.Value);
                var raw = (argument.RawValue ?? argument.Value).Trim();
                if (XamlQuotedValueSemantics.UnquoteWrapped(raw).StartsWith("{}", StringComparison.Ordinal)) literal = literal.Substring(2);
                else if (raw.StartsWith("{", StringComparison.Ordinal))
                {
                    if (Parser.TryParseMarkupExtension(raw, out var nested) &&
                        WpfMarkupExtensionSemantics.Classify(nested.Name, context) == XamlMarkupExtensionKind.Null &&
                        nested.Arguments.IsEmpty)
                    { fallback = "null"; continue; }
                    return Failure("FallbackValue accepts literal text or x:Null; nested extensions are not supported.");
                }
                // BindingBase owns conversion of literal fallback text against the actual target DP.
                fallback = CodeGenUtilities.EscapeStringLiteral(literal);
            }
            else if (argument.Name == "StringFormat")
            {
                var raw = (argument.RawValue ?? argument.Value).Trim();
                var quoted = XamlQuotedValueSemantics.IsWrapped(raw);
                if (raw.Length > 0 && (raw[0] is '\'' or '"') && !quoted)
                    return Failure("StringFormat has an unmatched quote.");
                var literal = XamlQuotedValueSemantics.TrimAndUnquote(argument.Value);
                if (XamlQuotedValueSemantics.UnquoteWrapped(raw).StartsWith("{}", StringComparison.Ordinal)) literal = literal.Substring(2);
                else if (raw.StartsWith("{", StringComparison.Ordinal))
                {
                    if (Parser.TryParseMarkupExtension(raw, out var nested) &&
                        WpfMarkupExtensionSemantics.Classify(nested.Name, context) == XamlMarkupExtensionKind.Null &&
                        nested.Arguments.IsEmpty)
                    { stringFormat = "null"; continue; }
                    return Failure("StringFormat accepts literal text or x:Null; nested extensions are not supported.");
                }
                stringFormat = CodeGenUtilities.EscapeStringLiteral(literal);
                hasNonEmptyStringFormat = literal.Length != 0;
            }
            else if (argument.Name == "ElementName")
            {
                var literal = XamlQuotedValueSemantics.TrimAndUnquote(argument.Value).Trim();
                if (literal.Length == 0 || literal.IndexOfAny(new[] { '{', '}' }) >= 0 ||
                    !(Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(literal) ||
                      Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(literal) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None))
                    return Failure("ElementName requires one literal XAML name.");
                elementName = literal;
            }
            else return Failure("Only canonical Code, FallbackValue, StringFormat and ElementName options are supported.");
        }
        return string.IsNullOrWhiteSpace(code) ? Failure("Specify one nonempty expression, positionally or with Code.") :
            new WpfExpressionOptions(code!, fallback, stringFormat, hasNonEmptyStringFormat, null, isVisibility, elementName);

        WpfExpressionOptions Failure(string message) => new(string.Empty, null, null, false, message, isVisibility);
    }
}
