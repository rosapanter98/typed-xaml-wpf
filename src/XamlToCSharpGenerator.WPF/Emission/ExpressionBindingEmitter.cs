namespace XamlToCSharpGenerator.WPF.Emission;

internal static class ExpressionBindingEmitter
{
    internal const string UnmatchedSwitchExceptionName = "__WXSG_UnmatchedSwitchException";

    public static void EmitHelpers(GraphEmitter emitter)
        => EmitHelpers(emitter.Builder, emitter.MemberIndent);

    public static void EmitHelpers(System.Text.StringBuilder builder, string indent)
    {
        foreach (var line in new[]
        {
            "private sealed class __WXSG_ExpressionConverter : global::System.Windows.Data.IMultiValueConverter",
            "{",
            "    private readonly global::System.Func<object[], object> evaluate;",
            "    private readonly string location;",
            "    private readonly int rootCount;",
            "    private readonly bool preserveResult;",
            "    private readonly bool preserveNull;",
            "    public __WXSG_ExpressionConverter(global::System.Func<object[], object> evaluate, string location, int rootCount, bool preserveResult = false, bool preserveNull = false)",
            "    { this.evaluate = evaluate; this.location = location; this.rootCount = rootCount; this.preserveResult = preserveResult; this.preserveNull = preserveNull; }",
            "    public object Convert(object[] values, global::System.Type targetType, object parameter, global::System.Globalization.CultureInfo culture)",
            "    {",
            "        if (values is null || values.Length < rootCount)",
            "            return ReportFailure(location, global::System.Diagnostics.TraceEventType.Verbose, \"Required sources are unavailable.\");",
            "        for (var index = 0; index < rootCount; index++)",
            "        {",
            "            var value = values[index];",
            "            if (global::System.Object.ReferenceEquals(value, global::System.Windows.DependencyProperty.UnsetValue) ||",
            "                global::System.Object.ReferenceEquals(value, global::System.Windows.Data.Binding.DoNothing))",
            "                return ReportFailure(location, global::System.Diagnostics.TraceEventType.Verbose, \"A required source is unavailable.\");",
            "        }",
            "        try",
            "        {",
            "            var result = evaluate(values);",
            "            if (global::System.Object.ReferenceEquals(result, global::System.Windows.DependencyProperty.UnsetValue) ||",
            "                global::System.Object.ReferenceEquals(result, global::System.Windows.Data.Binding.DoNothing)) return result;",
            "            return !preserveResult && !(preserveNull && result is null) && targetType == typeof(string)",
            "                ? global::System.Convert.ToString(result, culture) : result;",
            "        }",
            "        catch (" + UnmatchedSwitchExceptionName + ")",
            "        { return ReportFailure(location, global::System.Diagnostics.TraceEventType.Warning, \"No switch arm matched.\"); }",
            "        catch (__WXSG_UnavailableValueException)",
            "        { return ReportFailure(location, global::System.Diagnostics.TraceEventType.Warning, \"A nullable value was unavailable.\"); }",
            "        catch (global::System.Exception error) when (error is global::System.NullReferenceException or",
            "            global::System.IndexOutOfRangeException or global::System.ArgumentOutOfRangeException or",
            "            global::System.Collections.Generic.KeyNotFoundException or global::System.InvalidCastException or",
            "            global::System.DivideByZeroException or global::System.OverflowException or global::System.FormatException)",
            "        { return ReportFailure(location, global::System.Diagnostics.TraceEventType.Warning, \"Evaluation failed with \" + error.GetType().Name + \".\"); }",
            "    }",
            "    internal static string RequireFormat(string format) =>",
            "        format ?? throw new global::System.FormatException(\"The composite format string is null.\");",
            "    internal static string FormatArray(string format, object[] args) =>",
            "        global::System.String.Format(RequireFormat(format), RequireFormatArguments(args));",
            "    internal static string FormatArray(global::System.IFormatProvider provider, string format, object[] args) =>",
            "        global::System.String.Format(provider, RequireFormat(format), RequireFormatArguments(args));",
            "    private static object[] RequireFormatArguments(object[] args) =>",
            "        args ?? throw new global::System.FormatException(\"The composite format argument array is null.\");",
            "    internal static object InvalidSource(object value, string source, string expectedType, string location) =>",
            "        value is null",
            "            ? ReportFailure(location, global::System.Diagnostics.TraceEventType.Verbose, source + \" is unavailable.\")",
            "            : ReportFailure(location, global::System.Diagnostics.TraceEventType.Warning, source + \" requires type '\" + expectedType + \"'.\");",
            "    private static object ReportFailure(string location, global::System.Diagnostics.TraceEventType severity, string reason)",
            "    {",
            "        global::System.Diagnostics.PresentationTraceSources.DataBindingSource.TraceEvent(severity, 401,",
            "            \"TX0401 Reactive expression at \" + location + \": \" + reason);",
            "        return global::System.Windows.DependencyProperty.UnsetValue;",
            "    }",
            "    public object[] ConvertBack(object value, global::System.Type[] targetTypes, object parameter, global::System.Globalization.CultureInfo culture)",
            "        => throw new global::System.NotSupportedException(\"Reactive expressions are one-way.\");",
            "}",
            "private sealed class " + UnmatchedSwitchExceptionName + " : global::System.Exception { }",
            "private sealed class __WXSG_UnavailableValueException : global::System.Exception { }",
            "private static T __WXSG_RequireValue<T>(T? value) where T : struct",
            "    => value.HasValue ? value.GetValueOrDefault() : throw new __WXSG_UnavailableValueException();",
        }) builder.AppendLine(indent + line);
    }
}
