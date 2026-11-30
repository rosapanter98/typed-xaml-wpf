namespace XamlToCSharpGenerator.WPF.Emission;

internal static class ExpressionBindingEmitter
{
    public static void EmitHelpers(GraphEmitter emitter)
        => EmitHelpers(emitter.Builder, emitter.MemberIndent);

    public static void EmitHelpers(System.Text.StringBuilder builder, string indent)
    {
        foreach (var line in new[]
        {
            "private sealed class __WXSG_ExpressionConverter : global::System.Windows.Data.IMultiValueConverter",
            "{",
            "    private readonly global::System.Func<object[], object> evaluate;",
            "    private readonly bool observationOnly;",
            "    private readonly bool preserveResult;",
            "    public __WXSG_ExpressionConverter(global::System.Func<object[], object> evaluate, bool observationOnly = false, bool preserveResult = false)",
            "    { this.evaluate = evaluate; this.observationOnly = observationOnly; this.preserveResult = preserveResult; }",
            "    public object Convert(object[] values, global::System.Type targetType, object parameter, global::System.Globalization.CultureInfo culture)",
            "    {",
            "        for (var index = 0; index < (observationOnly ? 1 : values.Length); index++)",
            "        {",
            "            var value = values[index];",
            "            if (global::System.Object.ReferenceEquals(value, global::System.Windows.DependencyProperty.UnsetValue) ||",
            "                global::System.Object.ReferenceEquals(value, global::System.Windows.Data.Binding.DoNothing))",
            "                return global::System.Windows.DependencyProperty.UnsetValue;",
            "        }",
            "        object result;",
            "        try { result = evaluate(values); }",
            "        catch (global::System.NullReferenceException) when (observationOnly) { return global::System.Windows.DependencyProperty.UnsetValue; }",
            "        catch (__WXSG_UnavailableValueException) when (observationOnly) { return global::System.Windows.DependencyProperty.UnsetValue; }",
            "        if (global::System.Object.ReferenceEquals(result, global::System.Windows.DependencyProperty.UnsetValue) ||",
            "            global::System.Object.ReferenceEquals(result, global::System.Windows.Data.Binding.DoNothing)) return result;",
            "        return !preserveResult && targetType == typeof(string) ? global::System.Convert.ToString(result, culture) : result;",
            "    }",
            "    public object[] ConvertBack(object value, global::System.Type[] targetTypes, object parameter, global::System.Globalization.CultureInfo culture)",
            "        => throw new global::System.NotSupportedException(\"Reactive expressions are one-way.\");",
            "}",
            "private sealed class __WXSG_UnavailableValueException : global::System.Exception { }",
            "private static T __WXSG_RequireValue<T>(T? value) where T : struct",
            "    => value.HasValue ? value.GetValueOrDefault() : throw new __WXSG_UnavailableValueException();",
        }) builder.AppendLine(indent + line);
    }
}
