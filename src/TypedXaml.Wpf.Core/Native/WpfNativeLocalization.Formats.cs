using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeLocalization
{
    private bool TryReadArguments(XamlPropertyAssignment assignment, MarkupExtensionInfo markup, out TextSpan[] spans)
    {
        spans = Array.Empty<TextSpan>();
        var value = assignment.Value;
        var separator = value.IndexOf(',');
        if (separator < 0 && markup.Arguments.Length == 1) return true;

        // The key is a CLR property name. Every subsequent argument must be a
        // plain property path. No quoting, nesting or indexing can hide a comma.
        var end = value.TrimEnd().Length - 1;
        spans = new TextSpan[markup.Arguments.Length - 1];
        for (var i = 0; i < spans.Length; i++)
        {
            var arg = markup.Arguments[i + 1];
            var start = separator + 1;
            var next = value.IndexOf(',', start);
            var stop = next < 0 ? end : next;
            while (start < stop && char.IsWhiteSpace(value[start])) start++;
            while (stop > start && char.IsWhiteSpace(value[stop - 1])) stop--;
            if (separator < 0 || arg.IsNamed || stop <= start ||
                value.Substring(start, stop - start) != arg.Value || !WpfCompiledBinding.TryParsePath(arg.Value, out _))
            {
                Report(assignment, "Each tx:Loc argument after the resource key must be a positional property path.");
                return false;
            }
            spans[i] = TextSpan.FromBounds(start, stop);
            separator = next;
        }
        if (separator < 0) return true;
        Report(assignment, "A tx:Loc format argument cannot be empty.");
        return false;
    }

    private void BindFormat(XamlPropertyAssignment assignment, BindingContext scope, string key, TextSpan[] arguments,
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings)
    {
        // Let the standard Native binding factory own the child descriptors,
        // including interface dispatch, nested INPC, and batched path validation.
        var children = new string[arguments.Length + 1];
        children[0] = "new global::System.Windows.Data.Binding { Mode = global::System.Windows.Data.BindingMode.OneWay, " +
            "RelativeSource = global::System.Windows.Data.RelativeSource.Self, " +
            "Path = new global::System.Windows.PropertyPath(global::System.Windows.FrameworkElement.LanguageProperty) }";
        var awaitingValidation = false;
        for (var i = 0; i < arguments.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                children[i + 1] = WpfCompiledBinding.BindLocalizationArgument(assignment, arguments[i], scope);
            }
            catch (WpfPendingBindingValidationException pending) when (
                ReferenceEquals(pending.Session, scope.ValidationSession) && !pending.Session.Unsupported)
            {
                awaitingValidation = true;
            }
        }
        if (awaitingValidation) throw new WpfPendingBindingValidationException(scope.ValidationSession!);

        var owner = string.IsNullOrEmpty(context.Document.ClassNamespace) ? "global::" :
            "global::" + string.Join(".", context.Document.ClassNamespace.Split('.').Select(CodeGenUtilities.EscapeIdentifier)) + ".";
        var expression = "new global::System.Windows.Data.MultiBinding { Mode = global::System.Windows.Data.BindingMode.OneWay, " +
            "Converter = " + owner + TypeName + ".Formatter, ConverterParameter = " + CodeGenUtilities.EscapeStringLiteral(key) +
            ", Bindings = { " + string.Join(", ", children) + " } }";
        bindings.Add(new ResolvedPropertyAssignment(assignment.PropertyName, expression, null, null,
            assignment.Line, assignment.Column, ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true));
    }

    private string FormatConverter => $$"""
                public object Convert(object[] values, global::System.Type targetType, object parameter, global::System.Globalization.CultureInfo culture)
                {
                    var key = parameter as string;
                    if (key == null) return string.Empty;
                    if (values == null || values.Length == 0) return key;
                    var locCulture = LanguageCulture(values[0], culture);
                    var format = ReadText(key, locCulture);
                    var args = new object[values.Length - 1];
                    for (int i = 0; i < args.Length; i++)
                    {
                        var argument = values[i + 1];
                        if (global::System.Object.ReferenceEquals(argument, global::System.Windows.DependencyProperty.UnsetValue))
                            return key;
                        args[i] = argument;
                    }
                    try
                    {
        {{(context.Compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly.Name == "mscorlib" ? DesktopBraces : "")}}
                        return global::System.String.Format(locCulture, format, args);
                    }
                    catch (global::System.FormatException) { return key; }
                }

                public object[] ConvertBack(object value, global::System.Type[] targetTypes, object parameter, global::System.Globalization.CultureInfo culture)
                {
                    return null;
                }
        """;

    // .NET Framework consumes escaped braces inside a format specifier, so
    // "{{{0:F1}}}" renders as "{F1}" and "{0:}}x}" renders "}x" instead of throwing.
    // Validate specifier closing braces and end each formatting segment at the first
    // brace of an odd run so desktop .NET matches modern .NET.
    private const string DesktopBraces = """
                        {
                            bool inPlaceholder = false;
                            bool inFormat = false;
                            for (int i = 0; i < format.Length; i++)
                            {
                                char ch = format[i];
                                if (!inPlaceholder)
                                {
                                    if (ch == '{')
                                    {
                                        if (i + 1 < format.Length && format[i + 1] == '{') i++;
                                        else { inPlaceholder = true; inFormat = false; }
                                    }
                                    else if (ch == '}')
                                    {
                                        if (i + 1 < format.Length && format[i + 1] == '}') i++;
                                        else throw new global::System.FormatException();
                                    }
                                }
                                else if (ch == ':') inFormat = true;
                                else if (ch == '}')
                                {
                                    if (inFormat && i + 1 < format.Length && format[i + 1] == '}')
                                    {
                                        int run = i;
                                        while (run < format.Length && format[run] == '}') run++;
                                        if ((run - i) % 2 == 0) throw new global::System.FormatException();
                                        i = run - 1;
                                    }
                                    inPlaceholder = false;
                                    inFormat = false;
                                }
                            }
                        }
                        int close = format.IndexOf("}}}", global::System.StringComparison.Ordinal);
                        if (close >= 0)
                        {
                            var output = new global::System.Text.StringBuilder();
                            int start = 0;
                            do
                            {
                                int end = close + 3;
                                while (end < format.Length && format[end] == '}') end++;
                                if ((end - close) % 2 != 0)
                                {
                                    output.AppendFormat(locCulture, format.Substring(start, close + 1 - start), args);
                                    output.Append('}', (end - close - 1) / 2);
                                    start = end;
                                }
                                close = format.IndexOf("}}}", end, global::System.StringComparison.Ordinal);
                            } while (close >= 0);
                            return output.AppendFormat(locCulture, format.Substring(start), args).ToString();
                        }
        """;
}
