using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    private enum ColumnSummaryKind { Count, Sum, Avg, Min, Max }

    private readonly record struct SummaryPathSegment(
        string Member,
        bool IsNullableValue,
        bool IsReference);

    private sealed record ColumnSummary(
        int Slot,
        ColumnSummaryKind Kind,
        string RowType,
        string UnwrappedValueType,
        SummaryPathSegment[] Segments,
        bool LeafIsNullableValue,
        bool LeafIsReference,
        string AccumulatorType,
        string? Format);

    private Dictionary<XElement, ColumnSummary>? columnSummaries;
    private XName? columnSummaryOwner;

    private XName ColumnSummaryOwner(BindingContext context) =>
        columnSummaryOwner ??= XName.Get("__WXSG_Summary_" + WpfNativeBindingCompiler.Identity(context.Document),
            "clr-namespace:" + context.Document.ClassNamespace);

    private static bool IsColumnPropertyElementNamespace(string xmlNamespace, XamlObjectNode column) =>
        xmlNamespace.Length == 0 ||
        xmlNamespace == column.XmlNamespace ||
        xmlNamespace == WpfXmlNamespaces.Presentation ||
        WpfXmlNamespaces.IsTypedXaml(xmlNamespace);

    private static bool HasHeaderTemplate(XamlObjectNode column) =>
        column.PropertyAssignments.Any(p => p.XmlNamespace.Length == 0 &&
            p.PropertyName is "HeaderTemplate" or "DataGridColumn.HeaderTemplate") ||
        column.PropertyElements.Any(p => IsColumnPropertyElementNamespace(p.XmlNamespace, column) &&
            p.PropertyName is "HeaderTemplate" or "Column.HeaderTemplate" or "DataGridColumn.HeaderTemplate");

    private static bool TryParseColumnSummary(XamlObjectNode column, BindingContext context,
        out ColumnSummaryKind? kind, out XamlPropertyAssignment? summary)
    {
        kind = null;
        summary = null;
        var summaryElement = column.PropertyElements.FirstOrDefault(p =>
            IsColumnPropertyElementNamespace(p.XmlNamespace, column) &&
            p.PropertyName is "Summary" or "Column.Summary");
        if (summaryElement is not null)
        {
            Report(context, summaryElement.Line, summaryElement.Column,
                "Column Summary requires a literal attribute value: Sum, Count, Avg, Average, Min, or Max.");
            return false;
        }
        summary = column.PropertyAssignments.FirstOrDefault(p =>
            p.XmlNamespace.Length == 0 && p.PropertyName == "Summary");
        if (summary is null) return true;

        if (summary.Condition is not null)
        {
            ReportSummaryError(context, summary, "Column Summary must be unconditional.");
            return false;
        }
        if (HasHeaderTemplate(column))
        {
            ReportSummaryError(context, summary, "Column Summary cannot be combined with HeaderTemplate.");
            return false;
        }
        var raw = summary.Value.Trim();
        if (raw.Equals("Sum", StringComparison.OrdinalIgnoreCase)) kind = ColumnSummaryKind.Sum;
        else if (raw.Equals("Count", StringComparison.OrdinalIgnoreCase)) kind = ColumnSummaryKind.Count;
        else if (raw.Equals("Avg", StringComparison.OrdinalIgnoreCase) ||
                 raw.Equals("Average", StringComparison.OrdinalIgnoreCase)) kind = ColumnSummaryKind.Avg;
        else if (raw.Equals("Min", StringComparison.OrdinalIgnoreCase)) kind = ColumnSummaryKind.Min;
        else if (raw.Equals("Max", StringComparison.OrdinalIgnoreCase)) kind = ColumnSummaryKind.Max;
        else
        {
            ReportSummaryError(context, summary,
                "Column Summary requires Sum, Count, Avg, Average, Min, or Max.");
            return false;
        }
        return true;
    }

    private static void ReportSummaryError(BindingContext context, XamlPropertyAssignment summary, string message)
    {
        var diagnostic = new DiagnosticInfo("TX0218", message,
            context.Document.FilePath, summary.Line, summary.Column, true);
        context.Diagnostics.Add(diagnostic);
        context.RecordAttributeValueSpan?.Invoke(diagnostic, summary, new TextSpan(0, summary.Value.Length));
    }

    private static bool IsNumericSummaryType(ITypeSymbol type)
    {
        switch (WpfExpressionPaths.UnwrapNullable(type).SpecialType)
        {
            case SpecialType.System_SByte:
            case SpecialType.System_Byte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_Decimal:
                return true;
            default:
                return false;
        }
    }

    private static bool IsComparableSummaryType(ITypeSymbol type)
    {
        var unwrapped = WpfExpressionPaths.UnwrapNullable(type);
        if (unwrapped.TypeKind == TypeKind.Enum) return true;
        if (IsComparableInterface(unwrapped, unwrapped)) return true;
        foreach (var iface in unwrapped.AllInterfaces)
            if (IsComparableInterface(iface, unwrapped)) return true;
        return false;

        static bool IsComparableInterface(ITypeSymbol candidate, ITypeSymbol target)
        {
            if (candidate is not INamedTypeSymbol named) return false;
            if (named.Name != "IComparable" || named.ContainingNamespace.ToDisplayString() != "System") return false;
            if (named.Arity == 0) return true;
            return named.Arity == 1 && SymbolEqualityComparer.Default.Equals(named.TypeArguments[0], target);
        }
    }

    private bool TryPrepareColumnSummary(XElement element, INamedTypeSymbol rowType, string path,
        ITypeSymbol valueType, ColumnSummaryKind kind, XamlPropertyAssignment summary, string? format,
        BindingContext context)
    {
        if (kind is ColumnSummaryKind.Sum or ColumnSummaryKind.Avg && !IsNumericSummaryType(valueType))
        {
            ReportSummaryError(context, summary,
                $"Column Summary=\"{summary.Value.Trim()}\" requires a numeric property, but '{path}' has type '{valueType.ToDisplayString()}'.");
            return false;
        }
        if (kind is ColumnSummaryKind.Min or ColumnSummaryKind.Max && !IsComparableSummaryType(valueType))
        {
            ReportSummaryError(context, summary,
                $"Column Summary=\"{summary.Value.Trim()}\" requires a comparable property, but '{path}' has type '{valueType.ToDisplayString()}'.");
            return false;
        }
        if (IsDesignerPreview) return true;

        var parts = path.Split('.');
        var segments = new SummaryPathSegment[parts.Length];
        ITypeSymbol current = rowType;
        for (int i = 0; i < parts.Length; i++)
        {
            var unwrappedCurrent = WpfExpressionPaths.UnwrapNullable(current);
            var member = parts[i];
            if (unwrappedCurrent is IArrayTypeSymbol && member == "Length")
            {
                var intType = context.Compilation.GetSpecialType(SpecialType.System_Int32);
                segments[i] = new SummaryPathSegment(member, IsNullableValue: false, IsReference: false);
                current = intType;
                continue;
            }
            var property = unwrappedCurrent is INamedTypeSymbol named
                ? TypeMemberFinder.FindProperty(named, member)
                : null;
            var nextType = property?.Type ?? valueType;
            var isNullable = nextType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
            segments[i] = new SummaryPathSegment(member, isNullable, !nextType.IsValueType);
            current = nextType;
        }

        var unwrapped = WpfExpressionPaths.UnwrapNullable(valueType);
        var leafIsNullable = valueType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
        var leafIsReference = !valueType.IsValueType;
        var accumulator = kind switch
        {
            ColumnSummaryKind.Sum => unwrapped.SpecialType switch
            {
                SpecialType.System_Decimal or SpecialType.System_Int64 or SpecialType.System_UInt64 => "decimal",
                SpecialType.System_Single or SpecialType.System_Double => "double",
                _ => "long"
            },
            ColumnSummaryKind.Avg => unwrapped.SpecialType is SpecialType.System_Decimal or SpecialType.System_Int64 or SpecialType.System_UInt64
                ? "decimal" : "double",
            _ => string.Empty
        };

        ColumnSummaryOwner(context);
        columnSummaries ??= new();
        columnSummaries.Add(element, new ColumnSummary(
            columnSummaries.Count,
            kind,
            rowType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            unwrapped.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            segments,
            leafIsNullable,
            leafIsReference,
            accumulator,
            format));
        return true;
    }

    private void ApplyColumnSummary(XElement column, XElement grid)
    {
        column.Attribute("Summary")?.Remove();
        if (IsDesignerPreview || columnSummaries is null || !columnSummaries.TryGetValue(column, out var summary))
            return;

        var owner = columnSummaryOwner!;
        var ownerPrefix = Qualify(owner.NamespaceName);
        grid.SetAttributeValue(owner.Namespace + (owner.LocalName + ".Enabled"), "True");
        column.SetAttributeValue(owner.Namespace + (owner.LocalName + ".Slot"),
            summary.Slot.ToString(CultureInfo.InvariantCulture));

        XNamespace wpf = WpfXmlNamespaces.Presentation;
        var wpfPrefix = column.GetPrefixOfNamespace(wpf);
        var wpfQual = string.IsNullOrEmpty(wpfPrefix) ? string.Empty : wpfPrefix + ":";
        var xPrefix = column.GetPrefixOfNamespace(WpfXmlNamespaces.Xaml) ?? Qualify(WpfXmlNamespaces.Xaml);
        var summaryBinding = "{" + wpfQual + "Binding Path=Column.(" + ownerPrefix + ":" + owner.LocalName +
            ".Text), RelativeSource={" + wpfQual + "RelativeSource AncestorType={" + xPrefix + ":Type " +
            wpfQual + "DataGridColumnHeader}}}";
        var automationName = string.IsNullOrEmpty(wpfPrefix)
            ? XName.Get("AutomationProperties.Name")
            : wpf + "AutomationProperties.Name";

        column.Add(new XElement(wpf + "DataGridColumn.HeaderTemplate",
            new XElement(wpf + "DataTemplate",
                new XElement(wpf + "StackPanel",
                    new XElement(wpf + "ContentPresenter", new XAttribute("Content", "{" + wpfQual + "Binding}")),
                    new XElement(wpf + "TextBlock",
                        new XAttribute("Text", summaryBinding),
                        new XAttribute("Opacity", "0.72"),
                        new XAttribute("FontWeight", "Normal"),
                        new XAttribute(automationName, summaryBinding))))));
    }

    private string EmitColumnSummaries()
    {
        var owner = columnSummaryOwner!.LocalName;
        var ordered = columnSummaries!.Values.OrderBy(s => s.Slot).ToArray();
        var needsFormat = ordered.Any(s => s.Kind != ColumnSummaryKind.Count);
        var cases = new StringBuilder();
        foreach (var summary in ordered)
            EmitSummaryCase(cases, summary);

        var formatHelper = needsFormat ? """

                private static string FormatValue(object value, string format, global::System.Globalization.CultureInfo culture)
                {
                    if (value == null) return string.Empty;
                    if (value is global::System.IFormattable formattable)
                    {
                        try { return formattable.ToString(format, culture); }
                        catch (global::System.FormatException) { return formattable.ToString(null, culture); }
                    }
                    return value.ToString() ?? string.Empty;
                }
            """ : string.Empty;

        return $$"""
            public static class {{owner}}
            {
                public static readonly global::System.Windows.DependencyProperty TextProperty =
                    global::System.Windows.DependencyProperty.RegisterAttached("Text", typeof(string), typeof({{owner}}),
                        new global::System.Windows.PropertyMetadata(string.Empty));

                public static string GetText(global::System.Windows.DependencyObject target) =>
                    (string)target.GetValue(TextProperty);

                public static void SetText(global::System.Windows.DependencyObject target, string value) =>
                    target.SetValue(TextProperty, value);

                public static readonly global::System.Windows.DependencyProperty SlotProperty =
                    global::System.Windows.DependencyProperty.RegisterAttached("Slot", typeof(int), typeof({{owner}}),
                        new global::System.Windows.PropertyMetadata(-1));

                public static int GetSlot(global::System.Windows.DependencyObject target) =>
                    (int)target.GetValue(SlotProperty);

                public static void SetSlot(global::System.Windows.DependencyObject target, int value) =>
                    target.SetValue(SlotProperty, value);

                public static readonly global::System.Windows.DependencyProperty EnabledProperty =
                    global::System.Windows.DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof({{owner}}),
                        new global::System.Windows.PropertyMetadata(false, OnEnabledChanged));

                public static bool GetEnabled(global::System.Windows.DependencyObject target) =>
                    (bool)target.GetValue(EnabledProperty);

                public static void SetEnabled(global::System.Windows.DependencyObject target, bool value) =>
                    target.SetValue(EnabledProperty, value);

                private static readonly global::System.Windows.DependencyProperty StateProperty =
                    global::System.Windows.DependencyProperty.RegisterAttached("State", typeof(SummaryState), typeof({{owner}}));

                private static void OnEnabledChanged(global::System.Windows.DependencyObject target,
                    global::System.Windows.DependencyPropertyChangedEventArgs args)
                {
                    if (!(target is global::System.Windows.Controls.DataGrid grid)) return;
                    if (grid.GetValue(StateProperty) is SummaryState existing)
                    {
                        existing.Dispose();
                        grid.ClearValue(StateProperty);
                    }
                    if (!(bool)args.NewValue) return;
                    var state = new SummaryState(grid);
                    grid.SetValue(StateProperty, state);
                    state.Attach();
                }

                private static global::System.Globalization.CultureInfo ResolveCulture(global::System.Windows.Controls.DataGrid grid)
                {
                    var language = grid.Language;
                    if (language != null && !string.IsNullOrEmpty(language.IetfLanguageTag))
                    {
                        try { return language.GetSpecificCulture(); }
                        catch (global::System.InvalidOperationException) { }
                    }
                    return global::System.Globalization.CultureInfo.CurrentCulture;
                }
            {{formatHelper}}

                private static string Compute(int slot, global::System.Collections.IEnumerable items,
                    global::System.Globalization.CultureInfo culture)
                {
                    switch (slot)
                    {
            {{cases}}            default: return string.Empty;
                    }
                }

                private sealed class SummaryState
                {
                    private readonly global::System.Windows.Controls.DataGrid grid;
                    private volatile bool attached;
                    private int refreshPending;
                    private int editRefreshPending;
                    private global::System.Action refreshCallback;
                    private global::System.Action editRefreshCallback;
                    private global::System.EventHandler abortCallback;
                    private global::System.EventHandler editAbortCallback;

                    internal SummaryState(global::System.Windows.Controls.DataGrid grid)
                    {
                        this.grid = grid;
                        grid.Loaded += OnLoaded;
                        grid.Unloaded += OnUnloaded;
                    }

                    internal void Attach()
                    {
                        if (!attached)
                        {
                            attached = true;
                            global::System.Collections.Specialized.CollectionChangedEventManager.AddHandler(
                                (global::System.Collections.Specialized.INotifyCollectionChanged)grid.Items, OnCollectionChanged);
                            global::System.Collections.Specialized.CollectionChangedEventManager.AddHandler(
                                grid.Columns, OnCollectionChanged);
                            grid.CellEditEnding += OnCellEditEnding;
                            grid.RowEditEnding += OnRowEditEnding;
                        }
                        Update();
                    }

                    private void DetachHandlers()
                    {
                        if (!attached) return;
                        attached = false;
                        global::System.Threading.Interlocked.Exchange(ref refreshPending, 0);
                        global::System.Threading.Interlocked.Exchange(ref editRefreshPending, 0);
                        global::System.Collections.Specialized.CollectionChangedEventManager.RemoveHandler(
                            (global::System.Collections.Specialized.INotifyCollectionChanged)grid.Items, OnCollectionChanged);
                        global::System.Collections.Specialized.CollectionChangedEventManager.RemoveHandler(
                            grid.Columns, OnCollectionChanged);
                        grid.CellEditEnding -= OnCellEditEnding;
                        grid.RowEditEnding -= OnRowEditEnding;
                    }

                    internal void Dispose()
                    {
                        DetachHandlers();
                        grid.Loaded -= OnLoaded;
                        grid.Unloaded -= OnUnloaded;
                    }

                    private void OnLoaded(object sender, global::System.Windows.RoutedEventArgs args) => Attach();

                    private void OnUnloaded(object sender, global::System.Windows.RoutedEventArgs args) => DetachHandlers();

                    private void OnCollectionChanged(object sender, global::System.Collections.Specialized.NotifyCollectionChangedEventArgs args) =>
                        ScheduleUpdate();

                    private void OnCellEditEnding(object sender, global::System.Windows.Controls.DataGridCellEditEndingEventArgs args)
                    {
                        ScheduleEditUpdate();
                    }

                    private void OnRowEditEnding(object sender, global::System.Windows.Controls.DataGridRowEditEndingEventArgs args)
                    {
                        ScheduleEditUpdate();
                    }

                    private void ScheduleEditUpdate()
                    {
                        if (!attached) return;
                        if (global::System.Threading.Interlocked.Exchange(ref editRefreshPending, 1) != 0) return;
                        var callback = editRefreshCallback;
                        if (callback == null)
                            editRefreshCallback = callback = () =>
                            {
                                global::System.Threading.Interlocked.Exchange(ref editRefreshPending, 0);
                                if (attached) Update();
                            };
                        var onAbort = editAbortCallback;
                        if (onAbort == null)
                            editAbortCallback = onAbort = (s, e) => global::System.Threading.Interlocked.Exchange(ref editRefreshPending, 0);
                        global::System.Windows.Threading.DispatcherOperation op;
                        try
                        {
                            op = grid.Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Background, callback);
                        }
                        catch
                        {
                            global::System.Threading.Interlocked.Exchange(ref editRefreshPending, 0);
                            throw;
                        }
                        op.Aborted += onAbort;
                        if (op.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)
                            global::System.Threading.Interlocked.Exchange(ref editRefreshPending, 0);
                    }

                    private void ScheduleUpdate()
                    {
                        if (!attached) return;
                        if (global::System.Threading.Interlocked.Exchange(ref refreshPending, 1) != 0) return;
                        var callback = refreshCallback;
                        if (callback == null)
                            refreshCallback = callback = () =>
                            {
                                global::System.Threading.Interlocked.Exchange(ref refreshPending, 0);
                                if (attached) Update();
                            };
                        var onAbort = abortCallback;
                        if (onAbort == null)
                            abortCallback = onAbort = (s, e) => global::System.Threading.Interlocked.Exchange(ref refreshPending, 0);
                        global::System.Windows.Threading.DispatcherOperation op;
                        try
                        {
                            op = grid.Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.DataBind, callback);
                        }
                        catch
                        {
                            global::System.Threading.Interlocked.Exchange(ref refreshPending, 0);
                            throw;
                        }
                        op.Aborted += onAbort;
                        if (op.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)
                            global::System.Threading.Interlocked.Exchange(ref refreshPending, 0);
                    }

                    private void Update()
                    {
                        var columns = grid.Columns;
                        if (columns.Count == 0) return;
                        var items = grid.Items;
                        var culture = ResolveCulture(grid);
                        for (int i = 0; i < columns.Count; i++)
                        {
                            var column = columns[i];
                            var slot = GetSlot(column);
                            if (slot < 0) continue;
                            var next = Compute(slot, items, culture);
                            if (!string.Equals(GetText(column), next, global::System.StringComparison.Ordinal))
                                SetText(column, next);
                        }
                    }
                }
            }
            """;
    }

    private static void EmitSummaryCase(StringBuilder cases, ColumnSummary summary)
    {
        var slot = summary.Slot.ToString(CultureInfo.InvariantCulture);
        var formatLiteral = summary.Format is null ? "null" : CodeGenUtilities.EscapeStringLiteral(summary.Format);
        cases.Append("            case ").Append(slot).AppendLine(":");
        cases.AppendLine("            {");
        switch (summary.Kind)
        {
            case ColumnSummaryKind.Count:
                cases.AppendLine("                int count = 0;");
                cases.AppendLine("                foreach (var item in items)");
                cases.AppendLine("                {");
                cases.AppendLine("                    if (item == null || global::System.Object.ReferenceEquals(item, global::System.Windows.Data.CollectionView.NewItemPlaceholder)) continue;");
                cases.Append("                    if (item is ").Append(summary.RowType).AppendLine(") count++;");
                cases.AppendLine("                }");
                cases.AppendLine("                return count.ToString(culture);");
                break;

            case ColumnSummaryKind.Sum:
                cases.Append("                ").Append(summary.AccumulatorType).Append(" sum = ")
                    .Append(ZeroLiteral(summary.AccumulatorType)).AppendLine(";");
                if (summary.AccumulatorType == "decimal")
                {
                    cases.AppendLine("                try");
                    cases.AppendLine("                {");
                    cases.AppendLine("                    foreach (var item in items)");
                    cases.AppendLine("                    {");
                    EmitRowRead(cases, summary, out var sumVal);
                    cases.Append("                        sum += ").Append(sumVal).AppendLine(";");
                    cases.AppendLine("                    }");
                    cases.AppendLine("                }");
                    cases.AppendLine("                catch (global::System.OverflowException) { return string.Empty; }");
                }
                else
                {
                    cases.AppendLine("                foreach (var item in items)");
                    cases.AppendLine("                {");
                    EmitRowRead(cases, summary, out var sumVal);
                    cases.Append("                    sum += ").Append(sumVal).AppendLine(";");
                    cases.AppendLine("                }");
                }
                cases.Append("                return FormatValue(sum, ").Append(formatLiteral).AppendLine(", culture);");
                break;

            case ColumnSummaryKind.Avg:
                cases.Append("                ").Append(summary.AccumulatorType).Append(" avg = ")
                    .Append(ZeroLiteral(summary.AccumulatorType)).AppendLine(";");
                cases.AppendLine("                int count = 0;");
                cases.AppendLine("                foreach (var item in items)");
                cases.AppendLine("                {");
                EmitRowRead(cases, summary, out var avgVal);
                cases.AppendLine("                    count++;");
                if (summary.AccumulatorType == "decimal")
                    cases.Append("                    avg += ((decimal)").Append(avgVal).AppendLine(" - avg) / count;");
                else
                    cases.Append("                    avg += ((double)").Append(avgVal).AppendLine(" - avg) / count;");
                cases.AppendLine("                }");
                cases.Append("                return count == 0 ? string.Empty : FormatValue(avg, ")
                    .Append(formatLiteral).AppendLine(", culture);");
                break;

            case ColumnSummaryKind.Min:
            case ColumnSummaryKind.Max:
                var op = summary.Kind == ColumnSummaryKind.Min ? "< 0" : "> 0";
                var isFloat = summary.UnwrappedValueType is "float" or "global::System.Single";
                var isDouble = summary.UnwrappedValueType is "double" or "global::System.Double";
                var isString = summary.UnwrappedValueType is "string" or "global::System.String";
                cases.AppendLine("                bool hasValue = false;");
                cases.Append("                ").Append(summary.UnwrappedValueType).Append(" best = default(")
                    .Append(summary.UnwrappedValueType).AppendLine(");");
                cases.AppendLine("                foreach (var item in items)");
                cases.AppendLine("                {");
                EmitRowRead(cases, summary, out var cmpVal);
                if (isFloat)
                    cases.Append("                    if (float.IsNaN(").Append(cmpVal).AppendLine(")) continue;");
                else if (isDouble)
                    cases.Append("                    if (double.IsNaN(").Append(cmpVal).AppendLine(")) continue;");
                if (isString)
                    cases.Append("                    if (!hasValue || string.Compare(").Append(cmpVal)
                        .Append(", best, culture, global::System.Globalization.CompareOptions.None) ").Append(op).AppendLine(")");
                else
                    cases.Append("                    if (!hasValue || global::System.Collections.Generic.Comparer<")
                        .Append(summary.UnwrappedValueType).Append(">.Default.Compare(").Append(cmpVal)
                        .Append(", best) ").Append(op).AppendLine(")");
                cases.AppendLine("                    {");
                cases.Append("                        best = ").Append(cmpVal).AppendLine(";");
                cases.AppendLine("                        hasValue = true;");
                cases.AppendLine("                    }");
                cases.AppendLine("                }");
                cases.Append("                return !hasValue ? string.Empty : FormatValue(best, ")
                    .Append(formatLiteral).AppendLine(", culture);");
                break;
        }
        cases.AppendLine("            }");
    }

    private static void EmitRowRead(StringBuilder cases, ColumnSummary summary, out string valueExpr)
    {
        cases.AppendLine("                    if (item == null || global::System.Object.ReferenceEquals(item, global::System.Windows.Data.CollectionView.NewItemPlaceholder)) continue;");
        cases.Append("                    if (!(item is ").Append(summary.RowType).AppendLine(" row)) continue;");
        var receiver = "row";
        for (int i = 0; i < summary.Segments.Length - 1; i++)
        {
            var seg = summary.Segments[i];
            var varName = "s" + i.ToString(CultureInfo.InvariantCulture);
            cases.Append("                    var ").Append(varName).Append(" = ").Append(receiver)
                .Append('.').Append(CodeGenUtilities.EscapeIdentifier(seg.Member)).AppendLine(";");
            if (seg.IsReference)
            {
                cases.Append("                    if (global::System.Object.ReferenceEquals(").Append(varName).AppendLine(", null)) continue;");
                receiver = varName;
            }
            else if (seg.IsNullableValue)
            {
                cases.Append("                    if (!").Append(varName).AppendLine(".HasValue) continue;");
                receiver = varName + ".Value";
            }
            else
            {
                receiver = varName;
            }
        }
        var leaf = summary.Segments[summary.Segments.Length - 1];
        cases.Append("                    var v = ").Append(receiver).Append('.')
            .Append(CodeGenUtilities.EscapeIdentifier(leaf.Member)).AppendLine(";");
        if (summary.LeafIsNullableValue)
        {
            cases.AppendLine("                    if (!v.HasValue) continue;");
            valueExpr = "v.Value";
        }
        else if (summary.LeafIsReference)
        {
            cases.AppendLine("                    if (global::System.Object.ReferenceEquals(v, null)) continue;");
            valueExpr = "v";
        }
        else
        {
            valueExpr = "v";
        }
    }

    private static string ZeroLiteral(string accumulatorType) => accumulatorType switch
    {
        "decimal" => "0m",
        "double" => "0d",
        _ => "0L"
    };
}
