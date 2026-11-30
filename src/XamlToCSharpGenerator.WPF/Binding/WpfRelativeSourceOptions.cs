using System;
using System.Collections.Immutable;
using System.ComponentModel;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;

namespace XamlToCSharpGenerator.WPF.Binding;

internal static class WpfRelativeSourceOptions
{
    private const string ModePrefix = "global::System.Windows.Data.RelativeSourceMode.";

    internal static bool ValidateLiteralConflicts(MarkupExtensionInfo markup,
        ImmutableArray<ResolvedProvidedMarkupArgument> provided, BindingContext context, int line, int column)
    {
        if (!WpfBindingOptions.IsGeneratedCSharp(context)) return true;

        string? constructorMode = null;
        string? namedMode = null;
        var hasConstructorMode = false;
        var hasNamedMode = false;
        foreach (var argument in markup.Arguments)
        {
            if (!argument.IsNamed && !hasConstructorMode)
            {
                hasConstructorMode = true;
                constructorMode = LiteralMode(argument, provided);
            }
            else if (argument.IsNamed && argument.Name == "Mode")
            {
                hasNamedMode = true;
                namedMode = LiteralMode(argument, provided);
            }
        }

        // Do not infer the outcome of a constructor followed by a different or runtime mode setter.
        if (hasNamedMode && (namedMode is null || hasConstructorMode && constructorMode != namedMode))
            return true;
        var mode = hasNamedMode ? namedMode : constructorMode;
        if (mode is not ("Self" or "TemplatedParent" or "PreviousData")) return true;

        var valid = true;
        foreach (var argument in markup.Arguments)
        {
            // WPF may ignore positional ancestor arguments for other constructor modes.
            if (!argument.IsNamed) continue;
            var conflict = argument.Name == "AncestorLevel" && IsNonzeroLiteralLevel(argument.Value);
            if (argument.Name == "AncestorType")
            {
                var expression = ProvidedExpression(argument, provided);
                conflict = expression is not null && expression.StartsWith("typeof(", StringComparison.Ordinal) &&
                    expression.EndsWith(")", StringComparison.Ordinal) && expression.Length > "typeof()".Length;
            }
            if (!conflict) continue;
            valid = false;
            context.Diagnostics.Add(new DiagnosticInfo("WXSG0202",
                "RelativeSource option '" + argument.Name + "' cannot be set for mode '" + mode + "'.",
                context.Document.FilePath, line, column, true));
        }
        return valid;
    }

    private static string? LiteralMode(MarkupExtensionArgument argument,
        ImmutableArray<ResolvedProvidedMarkupArgument> provided)
    {
        var expression = ProvidedExpression(argument, provided);
        if (expression is null || !expression.StartsWith(ModePrefix, StringComparison.Ordinal)) return null;
        var mode = expression.Substring(ModePrefix.Length);
        return mode is "Self" or "TemplatedParent" or "PreviousData" or "FindAncestor" ? mode : null;
    }

    private static string? ProvidedExpression(MarkupExtensionArgument argument,
        ImmutableArray<ResolvedProvidedMarkupArgument> provided)
    {
        if (provided.IsDefaultOrEmpty) return null;
        foreach (var value in provided)
            if (value.Name == argument.Name && value.ArgumentPath.Length == 1 &&
                value.ArgumentPath[0] == argument.Position)
                return value.ValueExpression;
        return null;
    }

    private static bool IsNonzeroLiteralLevel(string value)
    {
        var literal = XamlQuotedValueSemantics.TrimAndUnquote(value).Trim();
        if (literal.StartsWith("{", StringComparison.Ordinal)) return false;
        try
        {
            return new Int32Converter().ConvertFromInvariantString(literal) is int level && level != 0;
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException)
        {
            return false;
        }
    }
}
