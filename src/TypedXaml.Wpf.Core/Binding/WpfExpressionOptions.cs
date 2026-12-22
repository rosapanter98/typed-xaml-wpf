using System;
using System.Collections.Generic;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Binding;

// Explicit compiler syntax adds binding options without changing compact expression semantics.
internal sealed class WpfExpressionOptions
{
    private static readonly MarkupExpressionParser Parser = new();

    private WpfExpressionOptions(string code, WpfBindingLiteral? fallback, WpfBindingLiteral? targetNullValue,
        string? stringFormat, bool hasNonEmptyStringFormat,
        string? error, string? visibilityWhenFalse = null, bool negatesBoolean = false, string? elementName = null,
        string? ancestorType = null, string? ancestorDataType = null, bool readsValidationError = false,
        bool observesTask = false, bool readsTaskStatus = false)
    {
        Code = code;
        Fallback = fallback;
        TargetNullValue = targetNullValue;
        StringFormatExpression = stringFormat;
        HasNonEmptyStringFormat = hasNonEmptyStringFormat;
        Error = error;
        VisibilityWhenFalse = visibilityWhenFalse;
        NegatesBoolean = negatesBoolean;
        ElementName = elementName;
        AncestorType = ancestorType;
        AncestorDataType = ancestorDataType;
        ReadsValidationError = readsValidationError;
        ObservesTask = observesTask;
        ReadsTaskStatus = readsTaskStatus;
    }

    internal string Code { get; }
    internal WpfBindingLiteral? Fallback { get; }
    internal WpfBindingLiteral? TargetNullValue { get; }
    internal string? StringFormatExpression { get; }
    internal bool HasNonEmptyStringFormat { get; }
    internal string? Error { get; }
    internal string? VisibilityWhenFalse { get; }
    internal bool NegatesBoolean { get; }
    internal string? ElementName { get; }
    internal string? AncestorType { get; }
    internal string? AncestorDataType { get; }
    internal bool ReadsValidationError { get; }
    internal bool ObservesTask { get; }
    internal bool ReadsTaskStatus { get; }

    internal static bool IsMarker(string value, BindingContext context, bool nested = false) =>
        TryGetMarker(value, context, out _, nested: nested);

    private static bool TryGetMarker(string value, BindingContext context, out string marker, bool templateParent = false, bool nested = false)
    {
        marker = string.Empty;
        var raw = value.Trim();
        // An owned head remains compiler syntax when its argument list is malformed.
        if (raw.Length < 2 || raw[0] != '{' || raw[raw.Length - 1] != '}' ||
            raw.StartsWith("{}", StringComparison.Ordinal) ||
            !XamlMarkupArgumentSemantics.TryParseHead(raw.Substring(1, raw.Length - 2), out var name, out _))
            return false;
        if (!nested && !templateParent && name == "Visible" &&
            WpfMarkupExtensionSemantics.IsImplicitExtension(name, value, context))
        {
            marker = name;
            return true;
        }
        if (!XamlTokenSplitSemantics.TrySplitAtFirstSeparator(name, ':', out var prefix, out var local) ||
            !(templateParent ? local == "TemplateBind" : IsExpressionName(local)) ||
            !context.XmlNamespaces.TryGetValue(prefix, out var uri) || !WpfXmlNamespaces.IsTypedXaml(uri))
            return false;
        marker = local;
        return true;
    }

    internal static bool IsExpressionName(string name) => name is "Expression" or "Visible" or "Not" or "Error" or "Async" or "Format";

    internal static bool ContainsMarker(string value, BindingContext context, bool nested = false)
    {
        var raw = value.Trim();
        if (raw.StartsWith("{}", StringComparison.Ordinal)) return false;
        if (IsMarker(value, context, nested)) return true;
        if (!Parser.TryParseMarkupExtension(raw, out var markup)) return false;
        foreach (var argument in markup.Arguments)
        {
            var token = (argument.RawValue ?? argument.Value).Trim();
            // Quoted leaves and escaped markup are data, not nested compiler syntax.
            if (!XamlQuotedValueSemantics.IsWrapped(token) && !token.StartsWith("{}", StringComparison.Ordinal) &&
                ContainsMarker(token, context, nested: true)) return true;
        }
        return false;
    }

    internal static WpfExpressionOptions? Parse(string value, BindingContext context) =>
        Parse(value, context, templateParent: false);

    internal static WpfExpressionOptions? ParseTemplateParent(string value, BindingContext context) =>
        Parse(value, context, templateParent: true);

    private static WpfExpressionOptions? Parse(string value, BindingContext context, bool templateParent)
    {
        if (!TryGetMarker(value, context, out var marker, templateParent)) return null;
        if (!Parser.TryParseMarkupExtension(value.Trim(), out var markup)) return Failure("Invalid expression markup arguments.");
        string? code = null;
        WpfBindingLiteral? fallback = null;
        WpfBindingLiteral? targetNullValue = null;
        string? stringFormat = null;
        string? elementName = null;
        string? ancestorType = null;
        string? ancestorDataType = null;
        var visibilityWhenFalse = marker == "Visible" ? "Collapsed" : null;
        var hasNonEmptyStringFormat = false;
        var readsValidationError = marker == "Error";
        var observesTask = marker == "Async";
        var readsTaskStatus = false;
        var expressionArgument = marker switch
        {
            "Async" or "Error" => "Path",
            "Format" => "Pattern",
            _ => "Code"
        };
        var duplicateExpressionMessage = marker switch
        {
            "Async" => "Specify one task property path, positionally or with Path.",
            "Error" => "Specify one property name, positionally or with Path.",
            "TemplateBind" => "Specify Code once and omit the binding path.",
            "Format" => "Specify one quoted Format pattern, positionally or with Pattern.",
            _ => "Specify one expression, positionally or with Code, not both."
        };
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var argument in markup.Arguments)
        {
            if (argument.IsNamed && !names.Add(argument.Name!)) return Failure("Repeated option '" + argument.Name + "' is not supported.");
            if (!argument.IsNamed || argument.Name == expressionArgument)
            {
                if (code is not null || templateParent && !argument.IsNamed) return Failure(duplicateExpressionMessage);
                if (marker == "Format")
                {
                    if (!XamlQuotedValueSemantics.IsWrapped(argument.RawValue ?? argument.Value))
                        return Failure(duplicateExpressionMessage);
                    // Escape XAML text once. Roslyn owns placeholders, doubled braces and format
                    // specifiers, and the normal expression binder owns observation and rename.
                    code = "$" + CodeGenUtilities.EscapeStringLiteral(WpfBindingLiteral.ReadMarkupText(argument));
                }
                else code = XamlQuotedValueSemantics.TrimAndUnquote(argument.Value).Trim();
            }
            else if (marker == "Format" && argument.Name != "FallbackValue")
                return Failure("Format supports Pattern and FallbackValue.");
            else if (argument.Name is "FallbackValue" or "TargetNullValue")
            {
                if (argument.Name == "TargetNullValue" && marker is not ("Expression" or "Async" or "TemplateBind"))
                    return Failure("TargetNullValue requires an Expression or Async result that can produce null.");
                if (WpfCompiledBinding.HasUnclosedQuote(argument.RawValue ?? argument.Value))
                    return Failure(argument.Name + " has an unterminated quoted value.");
                string? literal = WpfBindingLiteral.ReadMarkupText(argument);
                var raw = XamlQuotedValueSemantics.UnquoteWrapped((argument.RawValue ?? argument.Value).Trim());
                if (raw.StartsWith("{}", StringComparison.Ordinal)) literal = literal.Substring(2);
                else if (raw.StartsWith("{", StringComparison.Ordinal))
                {
                    if (!Parser.TryParseMarkupExtension(raw, out var nested) ||
                        WpfMarkupExtensionSemantics.Classify(nested.Name, context) != XamlMarkupExtensionKind.Null ||
                        !nested.Arguments.IsEmpty)
                        return Failure(argument.Name + " accepts literal text or x:Null.");
                    literal = null;
                }
                // WPF still converts the authored replacement against the actual DP.
                if (argument.Name == "FallbackValue") fallback = new WpfBindingLiteral(literal);
                else targetNullValue = new WpfBindingLiteral(literal);
            }
            else if (observesTask && argument.Name == "Status")
            {
                if (!bool.TryParse(XamlQuotedValueSemantics.TrimAndUnquote(argument.Value), out readsTaskStatus))
                    return Failure("Async option 'Status' requires a Boolean literal.");
            }
            else if (!readsValidationError && !observesTask && argument.Name == "StringFormat")
            {
                var raw = (argument.RawValue ?? argument.Value).Trim();
                var quoted = XamlQuotedValueSemantics.IsWrapped(raw);
                if (raw.Length > 0 && (raw[0] is '\'' or '"') && !quoted)
                    return Failure("StringFormat has an unmatched quote.");
                var literal = WpfBindingLiteral.ReadMarkupText(argument);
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
            else if (!templateParent && !readsValidationError && !observesTask && argument.Name == "ElementName")
            {
                var literal = XamlQuotedValueSemantics.TrimAndUnquote(argument.Value).Trim();
                if (literal.Length == 0 || literal.IndexOfAny(new[] { '{', '}' }) >= 0 ||
                    !(Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(literal) ||
                      Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(literal) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None))
                    return Failure("ElementName requires one literal XAML name.");
                elementName = literal;
            }
            else if (visibilityWhenFalse is not null &&
                (argument.Name is "AncestorType" or "DataType" || WpfBindingPathValidator.IsDataTypeOption(argument, context)))
            {
                var typeToken = XamlQuotedValueSemantics.TrimAndUnquote(argument.Value).Trim();
                if (typeToken.Length == 0 || typeToken.IndexOfAny(new[] { '{', '}' }) >= 0)
                    return Failure(argument.Name + " requires a literal type name.");
                if (argument.Name == "AncestorType")
                    ancestorType = typeToken;
                else
                {
                    if (ancestorDataType is not null) return Failure("Specify the ancestor context type once, with DataType or x:DataType.");
                    ancestorDataType = typeToken;
                }
            }
            else if (argument.Name == "Hidden" && visibilityWhenFalse is not null)
            {
                if (!bool.TryParse(XamlQuotedValueSemantics.TrimAndUnquote(argument.Value), out var hidden))
                    return Failure("Visible option 'Hidden' requires a Boolean literal.");
                visibilityWhenFalse = hidden ? "Hidden" : "Collapsed";
            }
            else return Failure(marker switch
            {
                "Async" => "Async supports Path, Status, FallbackValue, and TargetNullValue.",
                "Error" => "Error supports Path and FallbackValue.",
                "Visible" => "Visible supports Code, FallbackValue, StringFormat, ElementName, Hidden, and AncestorType with DataType or x:DataType.",
                "Expression" => "Only canonical Code, FallbackValue, TargetNullValue, StringFormat and ElementName options are supported.",
                "TemplateBind" => "TemplateBind expressions are read-only and use the templated parent. Use Code, FallbackValue, TargetNullValue, or StringFormat.",
                _ => "Only canonical Code, FallbackValue, StringFormat and ElementName options are supported."
            });
        }
        return string.IsNullOrWhiteSpace(code) ? Failure(marker switch
        {
            "TemplateBind" => "Specify a nonempty Code expression.",
            "Async" or "Error" or "Format" => duplicateExpressionMessage,
            _ => "Specify one nonempty expression, positionally or with Code."
        }) :
            new WpfExpressionOptions(code!, fallback, targetNullValue, stringFormat, hasNonEmptyStringFormat,
                null, visibilityWhenFalse, marker == "Not", elementName, ancestorType, ancestorDataType,
                readsValidationError, observesTask, readsTaskStatus);

        WpfExpressionOptions Failure(string message) => new(string.Empty, null, null, null, false, message);
    }
}
