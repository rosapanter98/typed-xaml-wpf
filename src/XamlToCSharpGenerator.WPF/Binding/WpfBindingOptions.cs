using System;
using System.ComponentModel;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;

namespace XamlToCSharpGenerator.WPF.Binding;

internal enum WpfBindingOptionKind
{
    Unsupported, Path, Mode, UpdateSourceTrigger, String, StringFormat, Object,
    Converter, RelativeSource, Boolean, Delay
}

// One contract for semantic validation and both direct/template binding emission.
internal static class WpfBindingOptions
{
    internal static bool IsUpdateSourceTrigger(string value) =>
        value is "Default" or "PropertyChanged" or "LostFocus" or "Explicit";

    internal static WpfBindingOptionKind GetKind(string name) => name switch
    {
        "Path" => WpfBindingOptionKind.Path,
        "Mode" => WpfBindingOptionKind.Mode,
        "UpdateSourceTrigger" => WpfBindingOptionKind.UpdateSourceTrigger,
        "ElementName" or "XPath" or "BindingGroupName" => WpfBindingOptionKind.String,
        "StringFormat" => WpfBindingOptionKind.StringFormat,
        "Source" or "ConverterParameter" or "FallbackValue" or "TargetNullValue" or
            "AsyncState" => WpfBindingOptionKind.Object,
        "Converter" => WpfBindingOptionKind.Converter,
        "RelativeSource" => WpfBindingOptionKind.RelativeSource,
        "BindsDirectlyToSource" or "IsAsync" or "NotifyOnSourceUpdated" or
            "NotifyOnTargetUpdated" or "NotifyOnValidationError" or
            "ValidatesOnDataErrors" or "ValidatesOnExceptions" or
            "ValidatesOnNotifyDataErrors" => WpfBindingOptionKind.Boolean,
        "Delay" => WpfBindingOptionKind.Delay,
        _ => WpfBindingOptionKind.Unsupported
    };

    private static bool IsValidInteger(string value)
    {
        // WPF's Int32 converter also accepts hexadecimal literals; decimal-only parsing is stricter.
        try
        {
            return new Int32Converter().ConvertFromInvariantString(value) is int;
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException)
        {
            return false;
        }
    }

    internal static bool IsGeneratedCSharp(BindingContext context) =>
        context.Document.IsClassBacked && context.Compilation.Language == LanguageNames.CSharp;

    internal static bool Validate(MarkupExtensionInfo binding, BindingContext context, int line, int column)
    {
        // Validate the option dictionary for native and raw documents.
        if (!IsGeneratedCSharp(context))
        {
            var legacyValid = true;
            foreach (var option in binding.NamedArguments)
                legacyValid &= ValidateOption(option.Key, option.Value, context, line, column);
            return legacyValid;
        }

        var valid = ValidateUniqueNamedArguments(binding, "Binding", context, line, column);
        if (binding.PositionalArguments.Length > 1)
        {
            Report(context, line, column, "Binding accepts at most one positional path argument.");
            valid = false;
        }
        // Do not interpret values in a structurally invalid extension.
        if (!valid) return false;
        foreach (var argument in binding.Arguments)
        {
            if (!argument.IsNamed) continue;
            valid &= ValidateOption(argument.Name!, argument.Value, context, line, column);
            if (ArgumentParser.TryParseMarkupExtension(argument.RawValue ?? argument.Value, out var nested) &&
                WpfMarkupExtensionSemantics.Classify(nested.Name, context) == XamlMarkupExtensionKind.RelativeSource)
                valid &= ValidateUniqueNamedArguments(nested, "RelativeSource", context, line, column);
        }
        return valid;
    }

    private static readonly MarkupExpressionParser ArgumentParser = new();

    internal static bool ValidateUniqueNamedArguments(MarkupExtensionInfo markup, string extension,
        BindingContext context, int line, int column)
    {
        if (!IsGeneratedCSharp(context)) return true;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string>? reported = null;
        var valid = true;
        foreach (var argument in markup.Arguments)
        {
            if (!argument.IsNamed || seen.Add(argument.Name!)) continue;
            valid = false;
            reported ??= new HashSet<string>(StringComparer.Ordinal);
            if (reported.Add(argument.Name!))
                Report(context, line, column, extension + " option '" + argument.Name + "' is assigned more than once.");
        }
        return valid;
    }

    private static bool ValidateOption(string name, string rawValue, BindingContext context, int line, int column)
    {
        var kind = GetKind(name);
        var value = XamlQuotedValueSemantics.TrimAndUnquote(rawValue).Trim();
        string? error = null;
        if (kind == WpfBindingOptionKind.Unsupported)
            error = "Binding option '" + name + "' is not supported in markup syntax.";
        else if (!value.StartsWith("{", StringComparison.Ordinal))
        {
            if (kind == WpfBindingOptionKind.Boolean && !bool.TryParse(value, out _))
                error = "Binding option '" + name + "' requires a Boolean value.";
            else if (kind == WpfBindingOptionKind.Delay && !IsValidInteger(value))
                error = "Binding option 'Delay' requires an Int32 value.";
        }
        if (error is null) return true;
        Report(context, line, column, error);
        return false;
    }

    private static void Report(BindingContext context, int line, int column, string message) =>
        context.Diagnostics.Add(new DiagnosticInfo("TX0202", message,
            context.Document.FilePath, line, column, true));
}