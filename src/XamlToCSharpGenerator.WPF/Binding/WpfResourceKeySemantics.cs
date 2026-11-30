using System;
using System.Text;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Emission;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>Bind resource keys once, preserving their object identity through resource lookup emission.</summary>
internal static class WpfResourceKeySemantics
{
    private const string CompiledKeyPrefix = "\u001ewxsg-key\u001f";

    internal static bool TryBindKnownKey(string text, BindingContext context, int line, int column, out string expression)
    {
        expression = string.Empty;
        if (!context.Document.IsClassBacked || context.Compilation.Language != LanguageNames.CSharp ||
            !CodeGenUtilities.MarkupParser.TryParseMarkupExtension(text, out var markup)) return false;

        switch (WpfMarkupExtensionSemantics.Classify(markup.Name, context))
        {
            case XamlMarkupExtensionKind.Type:
                if (!MarkupExtensionResolver.TryConvertTypeMarkupExtension(markup, context, out expression))
                    return Error(context, line, column, "Cannot resolve resource key type '" + text + "'.", out expression);
                return true;
            case XamlMarkupExtensionKind.Static:
                expression = "(object)(" + WpfStaticMemberBinder.BindMarkup(markup, context, line, column).FactoryExpression + ")";
                return true;
        }

        var resourceKeyType = context.Compilation.GetTypeByMetadataName("System.Windows.ComponentResourceKey");
        var resolvedType = WpfMarkupExtensionSemantics.ResolveCustom(markup.Name, context).Type;
        if (resourceKeyType is null || !SymbolEqualityComparer.Default.Equals(resourceKeyType, resolvedType)) return false;

        if (!TryReadArguments(markup, context, line, column, out var typeToken, out var idToken, out expression)) return true;
        if (!TryBindType(typeToken!, context, line, column, out var typeExpression))
            return Error(context, line, column, "ComponentResourceKey.TypeInTargetAssembly must resolve to a type.", out expression);
        if (!TryBindIdentifier(idToken!, context, line, column, out var idExpression))
            return Error(context, line, column, "ComponentResourceKey.ResourceId must be a literal, x:Static, or x:Type value.", out expression);

        expression = "new global::System.Windows.ComponentResourceKey(" + typeExpression + ", (object)(" + idExpression + "))";
        return true;
    }

    private static bool TryReadArguments(MarkupExtensionInfo markup, BindingContext context, int line, int column,
        out string? typeToken, out string? idToken, out string expression)
    {
        typeToken = null;
        idToken = null;
        expression = string.Empty;
        var positionalCount = 0;
        var sawNamed = false;
        foreach (var argument in markup.Arguments)
        {
            if (!argument.IsNamed)
            {
                if (sawNamed || positionalCount >= 2)
                {
                    Error(context, line, column, "ComponentResourceKey accepts two positional arguments before named properties.", out expression);
                    return false;
                }
                if (positionalCount++ == 0) typeToken = argument.Value;
                else idToken = argument.Value;
                continue;
            }
            sawNamed = true;
            if (argument.Name == "TypeInTargetAssembly" && typeToken is null) typeToken = argument.Value;
            else if (argument.Name == "ResourceId" && idToken is null) idToken = argument.Value;
            else
            {
                Error(context, line, column, "Unsupported or duplicate ComponentResourceKey property '" + argument.Name + "'.", out expression);
                return false;
            }
        }
        if (positionalCount == 1 || typeToken is null || idToken is null)
        {
            Error(context, line, column, "ComponentResourceKey requires TypeInTargetAssembly and ResourceId, or two positional arguments.", out expression);
            return false;
        }
        return true;
    }

    private static bool TryBindType(string text, BindingContext context, int line, int column, out string expression)
    {
        expression = string.Empty;
        var token = XamlQuotedValueSemantics.TrimAndUnquote(text);
        if (CodeGenUtilities.MarkupParser.TryParseMarkupExtension(token, out var markup))
        {
            switch (WpfMarkupExtensionSemantics.Classify(markup.Name, context))
            {
                case XamlMarkupExtensionKind.Type:
                    return MarkupExtensionResolver.TryConvertTypeMarkupExtension(markup, context, out expression);
                case XamlMarkupExtensionKind.Static:
                    var value = WpfStaticMemberBinder.BindMarkup(markup, context, line, column);
                    if (value.TypeName != "global::System.Type") return false;
                    expression = value.FactoryExpression!;
                    return true;
                default:
                    return false;
            }
        }
        var type = TypeResolver.ResolveTypeToken(token, context);
        if (type is null) return false;
        expression = "typeof(" + type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")";
        return true;
    }

    private static bool TryBindIdentifier(string text, BindingContext context, int line, int column, out string expression)
    {
        expression = string.Empty;
        var token = XamlQuotedValueSemantics.TrimAndUnquote(text);
        if (token.StartsWith("{}", StringComparison.Ordinal))
        {
            expression = CodeGenUtilities.EscapeStringLiteral(token.Substring(2));
            return true;
        }
        if (!CodeGenUtilities.MarkupParser.TryParseMarkupExtension(token, out var markup))
        {
            expression = CodeGenUtilities.EscapeStringLiteral(token);
            return true;
        }
        switch (WpfMarkupExtensionSemantics.Classify(markup.Name, context))
        {
            case XamlMarkupExtensionKind.Static:
                expression = WpfStaticMemberBinder.BindMarkup(markup, context, line, column).FactoryExpression!;
                return true;
            case XamlMarkupExtensionKind.Type:
                return MarkupExtensionResolver.TryConvertTypeMarkupExtension(markup, context, out expression);
            default:
                return false;
        }
    }

    internal static string EncodeExpression(string expression) => CompiledKeyPrefix +
        Convert.ToBase64String(Encoding.UTF8.GetBytes(expression)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static bool TryDecodeExpression(string token, out string expression)
    {
        expression = string.Empty;
        if (!token.StartsWith(CompiledKeyPrefix, StringComparison.Ordinal)) return false;
        var encoded = token.Substring(CompiledKeyPrefix.Length).Replace('-', '+').Replace('_', '/');
        try
        {
            expression = Encoding.UTF8.GetString(Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '=')));
            return expression.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool Error(BindingContext context, int line, int column, string message, out string expression)
    {
        context.Diagnostics.Add(new DiagnosticInfo("WXSG0213", message, context.Document.FilePath, line, column, true));
        expression = "default(object)";
        return true;
    }
}
