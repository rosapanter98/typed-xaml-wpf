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
        bool MayBeComputed,
        string AccumulatorType,
        string? Format,
        ColumnExpression? Expression);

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
        // The completion marker is resolved after Bind has supplied the column's leaf type.
        if (raw == context.NativePathQuery?.ProbeMember) return true;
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

    private static void OfferSummaryValues(WpfNativePathQuery query, ITypeSymbol? type)
    {
        OfferColumnValues(query, "Count");
        // An incomplete row path can still be edited. Narrow only when its type is known.
        if (type is null or { TypeKind: TypeKind.Error } || IsNumericSummaryType(type))
            OfferColumnValues(query, "Sum", "Avg", "Average");
        if (type is null or { TypeKind: TypeKind.Error } || IsComparableSummaryType(type))
            OfferColumnValues(query, "Min", "Max");
    }

    private static void ReportSummaryError(BindingContext context, XamlPropertyAssignment summary, string message)
    {
        var diagnostic = new DiagnosticInfo("TX0218", message,
            context.Document.FilePath, summary.Line, summary.Column, true);
        context.Diagnostics.Add(diagnostic);
        context.RecordAttributeValueSpan?.Invoke(diagnostic, summary, new TextSpan(0, summary.Value.Length));
    }

    private static bool IsNumericSummaryType(ITypeSymbol type) =>
        WpfCompiledBinding.IsNumericColumn(WpfExpressionPaths.UnwrapNullable(type));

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

    private bool TryPrepareExpressionSummary(XElement element, INamedTypeSymbol rowType, ColumnExpression? plan,
        ColumnSummaryKind kind, XamlPropertyAssignment summary, string? format, BindingContext context)
    {
        // Count depends only on membership. It never evaluates an expression or
        // subscribes to a row, even for a WPF-only display binding.
        if (kind != ColumnSummaryKind.Count && plan is not { CanSummarize: true })
        {
            ReportSummaryError(context, summary,
                $"Column Summary=\"{summary.Value.Trim()}\" requires a numeric expression over observable row properties. " +
                "Use nullable arithmetic or ?? instead of Nullable.Value or a cast to a non-nullable value. For other expressions, use Count or expose a numeric row property.");
            return false;
        }
        if (!IsDesignerPreview)
            RegisterColumnSummary(element, rowType, kind == ColumnSummaryKind.Count
                    ? context.Compilation.GetSpecialType(SpecialType.System_Int32) : plan!.ResultType,
                Array.Empty<SummaryPathSegment>(), kind, format, context, kind == ColumnSummaryKind.Count ? null : plan);
        return true;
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

        RegisterColumnSummary(element, rowType, valueType, segments, kind, format, context);
        return true;
    }

    private void RegisterColumnSummary(XElement element, INamedTypeSymbol rowType, ITypeSymbol valueType,
        SummaryPathSegment[] segments, ColumnSummaryKind kind, string? format, BindingContext context,
        ColumnExpression? expression = null)
    {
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

        // A read-only getter can depend on other values on the row. Preserve its
        // previous refresh when another summarized property raises a notification.
        bool MayCompute(string name) => TypeMemberFinder.FindProperty(rowType, name) is not
            { IsVirtual: false, IsOverride: false, IsAbstract: false, SetMethod.IsInitOnly: false };
        var mayBeComputed = kind != ColumnSummaryKind.Count && (expression is null
            ? MayCompute(segments[0].Member)
            : expression.Paths.Any(path => MayCompute(path[0].PropertyName)));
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
            mayBeComputed,
            accumulator,
            format,
            expression));
    }

    private void ApplyColumnHeader(XElement column, XElement grid)
    {
        column.Attribute("Summary")?.Remove();
        if (IsDesignerPreview) return;
        ColumnSummary? summary = null;
        columnSummaries?.TryGetValue(column, out summary);
        var hasFilter = columnFilterHeaders?.ContainsKey(column) == true;
        if (summary is null && !hasFilter) return;

        XNamespace wpf = WpfXmlNamespaces.Presentation;
        var wpfPrefix = column.GetPrefixOfNamespace(wpf);
        var wpfQual = string.IsNullOrEmpty(wpfPrefix) ? string.Empty : wpfPrefix + ":";
        var title = new XElement(wpf + "ContentPresenter", new XAttribute("Content", "{" + wpfQual + "Binding}"));
        var content = new XElement(wpf + "StackPanel");
        var heading = hasFilter && summary is not null ? new XElement(wpf + "DockPanel") : content;
        if (heading != content) content.Add(heading);
        heading.Add(title);
        if (summary is not null)
        {
            var owner = columnSummaryOwner!;
            var ownerPrefix = Qualify(owner.NamespaceName);
            grid.SetAttributeValue(owner.Namespace + (owner.LocalName + ".Enabled"), "True");
            column.SetAttributeValue(owner.Namespace + (owner.LocalName + ".Slot"),
                summary.Slot.ToString(CultureInfo.InvariantCulture));
            var xPrefix = column.GetPrefixOfNamespace(WpfXmlNamespaces.Xaml) ?? Qualify(WpfXmlNamespaces.Xaml);
            var summaryBinding = "{" + wpfQual + "Binding Path=Column.(" + ownerPrefix + ":" + owner.LocalName +
                ".Text), RelativeSource={" + wpfQual + "RelativeSource AncestorType={" + xPrefix + ":Type " +
                wpfQual + "DataGridColumnHeader}}}";
            var automationName = string.IsNullOrEmpty(wpfPrefix)
                ? XName.Get("AutomationProperties.Name")
                : wpf + "AutomationProperties.Name";
            // Keep filter controls on the same baseline even if only some columns have summaries.
            heading.Add(new XElement(wpf + "TextBlock",
                hasFilter ? new XAttribute("Margin", "8,0,0,0") : null,
                hasFilter ? new XAttribute("HorizontalAlignment", "Right") : null,
                new XAttribute(owner.Namespace + (owner.LocalName + ".Enabled"), "True"),
                new XAttribute("Text", summaryBinding),
                new XAttribute("Opacity", "0.72"),
                new XAttribute("FontWeight", "Normal"),
                new XAttribute(automationName, summaryBinding)));
        }
        if (columnFilterHeaders is not null && columnFilterHeaders.TryGetValue(column, out var header))
            content.Add(FilterHeaderPanel(header, wpf, wpfQual));
        column.Add(new XElement(wpf + "DataGridColumn.HeaderTemplate",
            new XElement(wpf + "DataTemplate", content)));
    }

    private static XElement FilterHeaderPanel(ColumnFilterHeader header, XNamespace wpf, string wpfQual)
    {
        XName Attached(string name) => wpfQual.Length == 0 ? XName.Get(name) : wpf + name;
        var help = (header.Delayed ? "Pause typing or press Enter to filter. " : "Filter this column. ") +
            "Esc clears this filter. Ctrl+Shift+Delete clears all header filters.";
        var input = new XElement(wpf + (header.Text ? "TextBox" : "ComboBox"),
            new XAttribute("MinHeight", 24), new XAttribute("MinWidth", 64),
            new XAttribute("FontWeight", "Normal"), new XAttribute("TabIndex", 0),
            new XAttribute("ToolTip", help), new XAttribute(Attached("AutomationProperties.HelpText"), help),
            header.Text ? new XAttribute("VerticalContentAlignment", "Center") : new XAttribute("IsSynchronizedWithCurrentItem", "False"));
        var clear = new XElement(wpf + "Button", new XAttribute(Attached("DockPanel.Dock"), "Right"),
            new XAttribute("Content", "×"), new XAttribute("MinWidth", 22), new XAttribute("TabIndex", 1),
            new XAttribute("Padding", "2,0,2,0"), new XAttribute("Margin", "2,0,0,0"),
            new XAttribute("Visibility", "Hidden"),
            new XAttribute("ToolTip", "Clear filter (Esc). Right-click for all header filters."),
            new XElement(wpf + "Button.ContextMenu", new XElement(wpf + "ContextMenu",
                new XElement(wpf + "MenuItem", new XAttribute("Header", "Clear all header filters"),
                    new XAttribute("InputGestureText", "Ctrl+Shift+Delete")))));
        return new XElement(wpf + "DockPanel", new XAttribute(header.Property, header.Slot),
            new XAttribute("Margin", "0,3,0,2"), new XAttribute(Attached("KeyboardNavigation.TabNavigation"), "Local"),
            clear, input);
    }

    private string EmitColumnSummaries()
    {
        var owner = columnSummaryOwner!.LocalName;
        var ordered = columnSummaries!.Values.OrderBy(s => s.Slot).ToArray();
        var needsFormat = ordered.Any(s => s.Kind != ColumnSummaryKind.Count);
        var cases = new StringBuilder();
        foreach (var summary in ordered)
            EmitSummaryCase(cases, summary);
        var observed = ordered.Where(s => s.Kind != ColumnSummaryKind.Count).ToArray();
        var countOnly = EmitCountOnly(ordered);
        var recovery = EmitNestedRecovery(observed);
        var properties = observed.SelectMany(s => (s.Expression is { } expression
                ? expression.Paths.SelectMany(path => path.Select(step => step.PropertyName))
                : s.Segments.Select(segment => segment.Member))
            .Distinct(StringComparer.Ordinal).Select(name => (name, s.Slot)));
        var notifications = new StringBuilder();
        var fallback = observed.Length <= 1 || ordered.Length > 32 ||
                observed.Any(s => s.MayBeComputed && HasNestedReceiver(s))
            ? -1 : observed.Where(s => s.MayBeComputed).Aggregate(0, (bits, s) => bits | (1 << s.Slot));
        foreach (var group in properties.GroupBy(p => p.name, StringComparer.Ordinal))
        {
            // A changed nested owner can alter the block's shared subscriptions. Keep the
            // full refresh for those paths and for views too wide for a single atomic mask.
            var mask = fallback == -1 || group.Any(p => HasNestedReceiver(ordered[p.Slot]))
                ? -1 : group.Aggregate(fallback, (bits, p) => bits | (1 << p.Slot));
            notifications.Append("                                case ").Append(CodeGenUtilities.EscapeStringLiteral(group.Key)).AppendLine(":");
            if (group.Count() < observed.Length)
            {
                var active = string.Join(" || ", group.Select(p => "block.Owner.Observes(" + p.Slot.ToString(CultureInfo.InvariantCulture) + ")"));
                notifications.Append("                                    if (!(").Append(active).AppendLine(")) return;");
            }
            notifications.Append("                                    slots = ").Append(mask.ToString(CultureInfo.InvariantCulture)).AppendLine("; break;");
        }
        var observeSlot = string.Join(" || ", observed.Select(s => "slot == " + s.Slot.ToString(CultureInfo.InvariantCulture)));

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
                    if (target is global::System.Windows.Controls.TextBlock header)
                    {
                        if ((bool)args.NewValue) header.Loaded += OnHeaderLoaded;
                        else header.Loaded -= OnHeaderLoaded;
                        return;
                    }
                    if (!(target is global::System.Windows.Controls.DataGrid grid)) return;
                    if (grid.GetValue(StateProperty) is SummaryState existing) existing.Dispose();
                    if ((bool)args.NewValue) Track(grid);
                }

                // A column can move to a grid that never declared a summary. The header
                // knows its new owner without registering handlers on unrelated grids.
                private static void OnHeaderLoaded(object sender, global::System.Windows.RoutedEventArgs args)
                {
                    var node = (global::System.Windows.DependencyObject)sender;
                    global::System.Windows.Controls.DataGridColumn column = null;
                    while ((node = global::System.Windows.Media.VisualTreeHelper.GetParent(node)) != null)
                    {
                        if (node is global::System.Windows.Controls.Primitives.DataGridColumnHeader header)
                            column = header.Column;
                        if (!(node is global::System.Windows.Controls.DataGrid grid)) continue;
                        if (grid.GetValue(StateProperty) == null && column != null &&
                            GetSlot(column) >= 0 && grid.Columns.Contains(column)) Track(grid);
                        return;
                    }
                }

                private static void Track(global::System.Windows.Controls.DataGrid grid)
                {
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

                private struct Part<T>
                {
                    internal readonly T Value;
                    internal readonly int Count;
                    internal Part(T value, int count) { Value = value; Count = count; }
                }

                private static string Compute(int slot, global::System.Collections.Generic.List<Block> blocks,
                    global::System.Globalization.CultureInfo culture)
                {
                    switch (slot)
                    {
            {{cases}}            default: return string.Empty;
                    }
                }

                private static bool ObservesRows(int slot) => {{(observeSlot.Length == 0 ? "false" : observeSlot)}};

                private static bool IsCounted<TRow>(object item) => item is TRow &&
                    !global::System.Object.ReferenceEquals(item, global::System.Windows.Data.CollectionView.NewItemPlaceholder);

                // One weak delegate per block. A retained row cannot keep an abandoned
                // grid alive, even if the grid was constructed but never loaded.
                private sealed class Listener
                {
                    private readonly global::System.WeakReference<Block> target;
                    internal readonly global::System.ComponentModel.PropertyChangedEventHandler Handler;

                    internal Listener(Block block)
                    {
                        target = new global::System.WeakReference<Block>(block);
                        Handler = Changed;
                    }

                    private void Changed(object sender, global::System.ComponentModel.PropertyChangedEventArgs args)
                    {
                        if (!target.TryGetTarget(out var block))
                        {
                            if (sender is global::System.ComponentModel.INotifyPropertyChanged source)
                                source.PropertyChanged -= Handler;
                            return;
                        }
                        int slots;
                        switch (args?.PropertyName)
                        {
                            case null:
                            case "": slots = -1; break;
            {{notifications}}                            default: return;
                        }
                        block.Invalidate(slots);
                        block.Owner.ScheduleUpdate();
                    }
                }

                // A notification dirties a bounded group of rows. Shared receivers and
                // duplicate rows have one subscription per block, independent of column count.
                private sealed class Block : global::System.Collections.Generic.IEqualityComparer<object>
                {
                    internal readonly SummaryState Owner;
                    internal readonly global::System.Collections.Generic.List<object> Rows =
                        new global::System.Collections.Generic.List<object>(64);
                    internal readonly object[] Results = new object[{{ordered.Length}}];
                    private Listener listener;
                    private global::System.Collections.Generic.HashSet<object> sources, next;
                    private bool hasSilentReceiver;
                    private int pending = -1;
                    private int dirtySlots;
                    private bool RefreshSubscriptions => dirtySlots == -1;

                    internal Block(SummaryState owner) { Owner = owner; }

                    bool global::System.Collections.Generic.IEqualityComparer<object>.Equals(object a, object b) =>
                        global::System.Object.ReferenceEquals(a, b);
                    int global::System.Collections.Generic.IEqualityComparer<object>.GetHashCode(object value) =>
                        global::System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value);

                    internal int Begin(bool recalculateAll)
                    {
                        // A racing notification schedules a fresh dispatcher pass.
                        if (!recalculateAll && global::System.Threading.Volatile.Read(ref pending) == 0) return 0;
                        dirtySlots = global::System.Threading.Interlocked.Exchange(ref pending, 0);
                        // Drop cached Min/Max objects even for slots that have left the grid.
                        if (recalculateAll)
                        {
                            dirtySlots = -1;
                            global::System.Array.Clear(Results, 0, Results.Length);
                        }
                        // Drop provisional subscriptions from a failed read before retrying.
                        if (next != null) DiscardPending();
                        if (RefreshSubscriptions) hasSilentReceiver = false;
                        return dirtySlots;
                    }

                    internal bool NeedsRead(int slot) => (dirtySlots & (1 << slot)) != 0;
                    internal void Invalidate(int slots = -1)
                    {
                        if (slots == -1) { global::System.Threading.Interlocked.Exchange(ref pending, -1); return; }
                        // Notifications can race one another and the dispatcher's snapshot.
                        int prior;
                        do { prior = global::System.Threading.Volatile.Read(ref pending); }
                        while (global::System.Threading.Interlocked.CompareExchange(ref pending, prior | slots, prior) != prior);
                    }

                    internal void Watch(object value, bool nested = false)
                    {
                        if (!RefreshSubscriptions) return;
                        if (!(value is global::System.ComponentModel.INotifyPropertyChanged source))
                        {
                            if (nested) hasSilentReceiver = true;
                            return;
                        }
                        if (next == null) next = new global::System.Collections.Generic.HashSet<object>(this);
                        if (next.Add(value) && (sources == null || !sources.Contains(value)))
                        {
                            if (listener == null) listener = new Listener(this);
                            source.PropertyChanged += listener.Handler;
                        }
                    }

                    private void DiscardPending()
                    {
                        if (next == null) return;
                        foreach (var item in next)
                            if (sources == null || !sources.Contains(item))
                                ((global::System.ComponentModel.INotifyPropertyChanged)item).PropertyChanged -= listener.Handler;
                        next = null;
                    }

                    internal bool Finish(bool detach, bool completed = true, bool reset = false)
                    {
                        if (detach)
                        {
                            if (listener != null)
                            {
                                if (sources != null)
                                    foreach (var item in sources)
                                        ((global::System.ComponentModel.INotifyPropertyChanged)item).PropertyChanged -= listener.Handler;
                                DiscardPending();
                            }
                            sources = null;
                            dirtySlots = 0;
                            return false;
                        }
                        if (!completed)
                        {
                            Invalidate();
                            if (!RefreshSubscriptions) return sources != null;
                            // A getter may have failed before reaching later rows or columns.
                            // Keep the last complete set and the current attempt until retry.
                            // A rebuild must still retire rows no longer present in the view.
                            hasSilentReceiver = true;
                            foreach (var row in Rows) Watch(row);
                            {{(recovery.Length == 0 ? "" : "Owner.RecoverNested(this);")}}
                            if (!reset) return sources != null || next != null;
                        }
                        if (dirtySlots == 0) return sources != null;
                        if (RefreshSubscriptions)
                        {
                            if (sources != null)
                                foreach (var item in sources)
                                    if (next == null || !next.Contains(item))
                                        ((global::System.ComponentModel.INotifyPropertyChanged)item).PropertyChanged -= listener.Handler;
                            sources = next;
                            next = null;
                        }
                        dirtySlots = 0;
                        return sources != null;
                    }

                    internal void InvalidateEdit(object row)
                    {
                        // A non-notifying receiver can be shared with an edited row in another block.
                        if (hasSilentReceiver) { Invalidate(); return; }
                        if (row is global::System.ComponentModel.INotifyPropertyChanged)
                        {
                            if (sources != null && sources.Contains(row)) Invalidate();
                            return;
                        }
                        foreach (var item in Rows)
                            if (global::System.Object.ReferenceEquals(item, row)) { Invalidate(); break; }
                    }
                }

                private sealed class SummaryState : global::System.Windows.DependencyObject
                {
                    private static readonly global::System.Windows.DependencyProperty LanguageProperty =
                        global::System.Windows.DependencyProperty.Register("Language", typeof(global::System.Windows.Markup.XmlLanguage),
                            typeof(SummaryState), new global::System.Windows.PropertyMetadata(null,
                                (d, e) => ((SummaryState)d).InvalidateAll()));
                    private readonly global::System.Windows.Controls.DataGrid grid;
                    private readonly global::System.Collections.Generic.List<Block> blocks = new global::System.Collections.Generic.List<Block>();
                    private volatile bool[] activeSlots;
                    private bool observesRows;
                    private global::System.Collections.Generic.HashSet<object> removedRows;
                    private global::System.Collections.Generic.Dictionary<int, object> replacements;
                    private int unchangedPrefix = -1;
                    private int expectedCount;
                    private bool rebuild;
                    private bool recalculateAll;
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
                        // String extrema depend on the comparison culture, not just display formatting.
                        global::System.Windows.Data.BindingOperations.SetBinding(this, LanguageProperty,
                            new global::System.Windows.Data.Binding
                            {
                                Source = grid,
                                Path = new global::System.Windows.PropertyPath(global::System.Windows.FrameworkElement.LanguageProperty),
                                Mode = global::System.Windows.Data.BindingMode.OneWay
                            });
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
                                grid.Columns, OnColumnsChanged);
                            grid.CellEditEnding += OnCellEditEnding;
                            grid.RowEditEnding += OnRowEditEnding;
                        }
                        Update(true);
                    }

                    private void DetachHandlers()
                    {
                        if (!attached) return;
                        attached = false;
                        activeSlots = null;
                        removedRows = null;
                        replacements = null;
                        unchangedPrefix = -1;
                        ClearBlocks();
                        global::System.Threading.Interlocked.Exchange(ref refreshPending, 0);
                        global::System.Threading.Interlocked.Exchange(ref editRefreshPending, 0);
                        global::System.Collections.Specialized.CollectionChangedEventManager.RemoveHandler(
                            (global::System.Collections.Specialized.INotifyCollectionChanged)grid.Items, OnCollectionChanged);
                        global::System.Collections.Specialized.CollectionChangedEventManager.RemoveHandler(
                            grid.Columns, OnColumnsChanged);
                        grid.CellEditEnding -= OnCellEditEnding;
                        grid.RowEditEnding -= OnRowEditEnding;
                    }

                    internal void Dispose()
                    {
                        DetachHandlers();
                        global::System.Windows.Data.BindingOperations.ClearBinding(this, LanguageProperty);
                        grid.Loaded -= OnLoaded;
                        grid.Unloaded -= OnUnloaded;
                        grid.ClearValue(StateProperty);
                    }

                    private void OnLoaded(object sender, global::System.Windows.RoutedEventArgs args) => Attach();

                    private void OnUnloaded(object sender, global::System.Windows.RoutedEventArgs args)
                    {
                        if (GetEnabled(grid)) DetachHandlers();
                        else Dispose();
                    }

                    private void InvalidateAll()
                    {
                        if (!attached) return;
                        removedRows = null;
                        replacements = null;
                        unchangedPrefix = -1;
                        recalculateAll = rebuild = true;
                        ScheduleUpdate();
                    }

                    // One view can contain multiple grids. Worker notifications must never
                    // inspect the live column collection or a partially updated snapshot.
                    internal bool Observes(int slot) => activeSlots?[slot] == true;

                    private void OnColumnsChanged(object sender, global::System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
                    {
                        activeSlots = null;
                        // A grid activated only by a moved header needs no permanent listener.
                        if (!GetEnabled(grid))
                        {
                            foreach (var column in grid.Columns)
                                if (GetSlot(column) >= 0) { InvalidateAll(); return; }
                            Dispose();
                            return;
                        }
                        InvalidateAll();
                    }

                    private void OnCollectionChanged(object sender, global::System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
                    {
                        // No summary is active, or a column change already queued a full refresh.
                        if (activeSlots == null) return;
                        if (recalculateAll || args.Action == global::System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                        {
                            InvalidateAll();
                            return;
                        }
                        if (!observesRows) { {{(countOnly.Length == 0 ? "" : "ChangeCounts(args); ")}}return; }
                        // A row can leave the view and return to its original position before
                        // SyncRows runs. Its values and nested receivers may have changed.
                        if (blocks.Count != 0 && args.OldItems != null &&
                            args.Action != global::System.Collections.Specialized.NotifyCollectionChangedAction.Move)
                        {
                            if (removedRows == null) removedRows = new global::System.Collections.Generic.HashSet<object>(blocks[0]);
                            foreach (var row in args.OldItems) removedRows.Add(row);
                        }
                        if (removedRows != null && args.NewItems != null)
                            foreach (var row in args.NewItems)
                                if (removedRows.Contains(row)) { InvalidateAll(); return; }
                        TrackChanges(args);
                        rebuild = true;
                        ScheduleUpdate();
                    }

                    // Positions in the prefix are stable across tail edits and same-position
                    // replacements. Indices belong to the view, never the source collection.
                    private void TrackChanges(global::System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
                    {
                        if (!rebuild)
                        {
                            unchangedPrefix = -1;
                            if (blocks.Count == 0) return;
                            unchangedPrefix = expectedCount = (blocks.Count - 1) * 64 + blocks[blocks.Count - 1].Rows.Count;
                        }
                        if (unchangedPrefix < 0) return;
                        if (args.Action == global::System.Collections.Specialized.NotifyCollectionChangedAction.Add &&
                            args.NewStartingIndex == expectedCount && args.NewItems != null)
                            expectedCount += args.NewItems.Count;
                        else if (args.Action == global::System.Collections.Specialized.NotifyCollectionChangedAction.Remove &&
                            args.OldStartingIndex >= 0 && args.OldItems != null &&
                            args.OldStartingIndex == expectedCount - args.OldItems.Count)
                        {
                            expectedCount = args.OldStartingIndex;
                            unchangedPrefix = global::System.Math.Min(unchangedPrefix, expectedCount);
                        }
                        else if (args.Action == global::System.Collections.Specialized.NotifyCollectionChangedAction.Replace &&
                            args.OldStartingIndex >= 0 && args.OldStartingIndex == args.NewStartingIndex &&
                            args.OldItems != null && args.NewItems != null && args.OldItems.Count == args.NewItems.Count &&
                            args.OldStartingIndex <= expectedCount - args.OldItems.Count)
                        {
                            for (int n = 0; n < args.OldItems.Count; n++)
                            {
                                int index = args.OldStartingIndex + n;
                                if (index >= unchangedPrefix) break; // Already covered by the tail scan.
                                if (replacements == null) replacements = new global::System.Collections.Generic.Dictionary<int, object>();
                                if (!replacements.TryGetValue(index, out var old)) old = blocks[index / 64].Rows[index % 64];
                                if (!global::System.Object.ReferenceEquals(old, args.OldItems[n])) { unchangedPrefix = -1; return; }
                                replacements[index] = args.NewItems[n];
                            }
                        }
                        else unchangedPrefix = -1;
                    }

                    private void OnCellEditEnding(object sender, global::System.Windows.Controls.DataGridCellEditEndingEventArgs args)
                    {
                        ScheduleEditUpdate(args.Row.Item);
                    }

                    private void OnRowEditEnding(object sender, global::System.Windows.Controls.DataGridRowEditEndingEventArgs args)
                    {
                        ScheduleEditUpdate(args.Row.Item);
                    }

                    private void ScheduleEditUpdate(object row)
                    {
                        // Count only follows membership. A filter change has its own view notification.
                        if (!attached || !observesRows) return;
                        foreach (var block in blocks) block.InvalidateEdit(row);
                        if (global::System.Threading.Interlocked.Exchange(ref editRefreshPending, 1) != 0) return;
                        var callback = editRefreshCallback;
                        if (callback == null)
                            editRefreshCallback = callback = () =>
                            {
                                global::System.Threading.Interlocked.Exchange(ref editRefreshPending, 0);
                                if (attached) Update(rebuild || blocks.Count == 0);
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

                    internal void ScheduleUpdate()
                    {
                        if (!attached) return;
                        if (global::System.Threading.Interlocked.Exchange(ref refreshPending, 1) != 0) return;
                        var callback = refreshCallback;
                        if (callback == null)
                            refreshCallback = callback = () =>
                            {
                                global::System.Threading.Interlocked.Exchange(ref refreshPending, 0);
                                // WPF may pump DataBind inside CommitEdit, before a silent setter runs.
                                // Let the pending background edit pass consume both invalidations.
                                if (attached && editRefreshPending == 0) Update(rebuild);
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

                    private void ClearBlocks(int keep = 0)
                    {
                        for (int i = keep; i < blocks.Count; i++) blocks[i].Finish(true);
                        blocks.RemoveRange(keep, blocks.Count - keep);
                    }{{recovery}}

                    private void SyncRows()
                    {
                        int count = 0;
                        Block block = null;
                        global::System.Collections.Generic.List<object> rows = null;
                        int prefix = unchangedPrefix;
                        int end = expectedCount;
                        var pending = replacements;
                        replacements = null;
                        unchangedPrefix = -1;
                        if (prefix > 0 && grid.Items.Count != end) prefix = -1;
                        if (prefix > 0 && pending != null)
                        {
                            foreach (var change in pending)
                            {
                                int index = change.Key;
                                if (index >= prefix) continue; // A subsequent removal shortened the prefix.
                                if (!global::System.Object.ReferenceEquals(grid.Items[index], change.Value)) { prefix = -1; break; }
                                var changed = blocks[index / 64];
                                changed.Rows[index % 64] = change.Value;
                                changed.Invalidate();
                            }
                        }
                        if (prefix > 0)
                        {
                            count = prefix;
                            for (int i = prefix; i < end; i++) Sync(grid.Items[i]);
                        }
                        else
                        {
                            foreach (var item in grid.Items) Sync(item);
                        }
                        int keep = count / 64;
                        int last = count % 64;
                        if (last != 0)
                        {
                            block = blocks[keep++];
                            rows = block.Rows;
                            if (last < rows.Count)
                            {
                                rows.RemoveRange(last, rows.Count - last);
                                block.Invalidate();
                            }
                        }
                        ClearBlocks(keep);

                        void Sync(object item)
                        {
                            int index = count % 64;
                            if (index == 0 || block == null)
                            {
                                int group = count / 64;
                                if (group == blocks.Count)
                                    blocks.Add(new Block(this));
                                block = blocks[group];
                                rows = block.Rows;
                            }
                            if (index == rows.Count) { rows.Add(item); block.Invalidate(); }
                            else if (!global::System.Object.ReferenceEquals(rows[index], item))
                            {
                                rows[index] = item;
                                block.Invalidate();
                            }
                            count++;
                        }
                    }

            {{countOnly}}
                    private void Update(bool reset)
                    {
                        var columns = grid.Columns;
                        bool refreshAll = recalculateAll;
                        recalculateAll = false;
                        if (reset)
                        {
                            removedRows = null;
                            rebuild = false;
                            if (activeSlots == null)
                            {
                                bool[] slots = null;
                                observesRows = false;
                                foreach (var column in columns)
                                {
                                    int slot = GetSlot(column);
                                    if (slot < 0 || slot >= {{ordered.Length}}) continue;
                                    if (slots == null) slots = new bool[{{ordered.Length}}];
                                    slots[slot] = true;
                                    if (ObservesRows(slot)) observesRows = true;
                                }
                                activeSlots = slots;
                            }
                            if (activeSlots == null) { ClearBlocks(); return; }
                            if (observesRows) SyncRows();
                            else ClearBlocks();
                        }
                        else if (activeSlots == null) return;
                        if (!observesRows) { {{(countOnly.Length == 0 ? "" : "UpdateCounts(reset); ")}}return; }
                        if (!reset && blocks.Count == 0) return;
                        // A reset can remove entire blocks, changing every aggregate.
                        int changed = reset ? -1 : 0;
                        foreach (var block in blocks) changed |= block.Begin(refreshAll);
                        var culture = ResolveCulture(grid);
                        var completed = false;
                        try
                        {
                            for (int i = 0; i < columns.Count; i++)
                            {
                                var column = columns[i];
                                var slot = GetSlot(column);
                                if (slot < 0 || (changed & (1 << slot)) == 0) continue;
                                var next = Compute(slot, blocks, culture);
                                Publish(column, next);
                            }
                            completed = true;
                        }
                        finally
                        {
                            bool tracking = false;
                            foreach (var block in blocks)
                                tracking |= block.Finish(false, completed, reset);
                            if (!tracking) blocks.Clear();
                        }
                    }

                    private static void Publish(global::System.Windows.Controls.DataGridColumn column, string next)
                    {
                        if (!string.Equals(GetText(column), next, global::System.StringComparison.Ordinal))
                            SetText(column, next);
                    }
                }
            }
            """;
    }

    private static string EmitCountOnly(ColumnSummary[] ordered)
    {
        var counters = new StringBuilder();
        foreach (var group in ordered.Where(s => s.Kind == ColumnSummaryKind.Count).GroupBy(s => s.RowType, StringComparer.Ordinal))
        {
            // Duplicate count headers share one enumeration. Other grids in the same view
            // can declare unrelated row types, which need no work on this grid.
            var slots = group.Select(s => s.Slot.ToString(CultureInfo.InvariantCulture)).ToArray();
            counters.Append("                if (").Append(string.Join(" || ", slots.Select(s => $"slots[{s}]"))).AppendLine(")");
            counters.Append("                    ").Append(string.Join(" = ", slots.Select(s => $"counts[{s}]")))
                .Append(" += delta * CountRows<").Append(group.Key).AppendLine(">(rows);");
        }
        if (counters.Length == 0) return string.Empty;
        return $$"""
                    // A count-only grid needs membership, never the row objects or their properties.
                    // Count the view's change payloads, including duplicate occurrences.
                    private int[] counts;

                    private static int CountRows<TRow>(global::System.Collections.IEnumerable rows)
                    {
                        // ObservableCollection normally publishes one item per notification.
                        if (rows is global::System.Collections.IList items && items.Count == 1)
                            return IsCounted<TRow>(items[0]) ? 1 : 0;
                        int result = 0;
                        foreach (var item in rows)
                            if (IsCounted<TRow>(item)) result++;
                        return result;
                    }

                    private void AdjustCounts(global::System.Collections.IEnumerable rows, int delta)
                    {
                        var slots = activeSlots;
        {{counters}}            }

                    private void ChangeCounts(global::System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
                    {
                        if (counts == null || args.Action == global::System.Collections.Specialized.NotifyCollectionChangedAction.Move) return;
                        var added = args.NewItems;
                        var removed = args.OldItems;
                        if (added == null && args.Action != global::System.Collections.Specialized.NotifyCollectionChangedAction.Remove ||
                            removed == null && args.Action != global::System.Collections.Specialized.NotifyCollectionChangedAction.Add)
                        {
                            InvalidateAll();
                            return;
                        }
                        if (removed != null) { AdjustCounts(removed, -1); expectedCount -= removed.Count; }
                        if (added != null) { AdjustCounts(added, 1); expectedCount += added.Count; }
                        ScheduleUpdate();
                    }

                    private void UpdateCounts(bool reset)
                    {
                        if (reset || counts == null || expectedCount != grid.Items.Count)
                        {
                            expectedCount = grid.Items.Count;
                            counts = new int[{{ordered.Length}}];
                            AdjustCounts(grid.Items, 1);
                        }
                        var culture = ResolveCulture(grid);
                        foreach (var column in grid.Columns)
                        {
                            int slot = GetSlot(column);
                            if (slot >= 0 && slot < counts.Length) Publish(column, counts[slot].ToString(culture));
                        }
                    }

        """;
    }

    private static void EmitSummaryCase(StringBuilder cases, ColumnSummary summary)
    {
        var slot = summary.Slot.ToString(CultureInfo.InvariantCulture);
        var format = summary.Format is null ? "null" : CodeGenUtilities.EscapeStringLiteral(summary.Format);
        var type = summary.Kind switch
        {
            ColumnSummaryKind.Count => "int",
            ColumnSummaryKind.Sum or ColumnSummaryKind.Avg => summary.AccumulatorType,
            _ => summary.UnwrappedValueType
        };
        var part = "Part<" + type + ">";
        var read = new StringBuilder();
        var value = "1";
        if (summary.Kind == ColumnSummaryKind.Count)
        {
            read.Append("                    if (!IsCounted<").Append(summary.RowType).AppendLine(">(item)) continue;");
        }
        else EmitRowRead(read, summary, out value);

        var result = "total.Value";
        if (summary.Kind == ColumnSummaryKind.Sum && summary.Format is not null &&
            (type == "long" || type == "decimal" && summary.UnwrappedValueType is not ("decimal" or "global::System.Decimal")))
        {
            // D and X need an integer, and negative X values depend on the original bit width.
            // Keep a wider total when narrowing it back to the row type would overflow.
            var integer = summary.UnwrappedValueType;
            result = $"total.Value >= {integer}.MinValue && total.Value <= {integer}.MaxValue " +
                $"? (object)({integer})total.Value : total.Value";
        }
        var render = "FormatValue(" + result + ", " + format + ", culture)";
        var retry = string.Empty;
        string merge;
        switch (summary.Kind)
        {
            case ColumnSummaryKind.Count:
                merge = "return new Part<int>(left.Value + right.Value, 1);";
                render = "total.Value.ToString(culture)";
                break;
            case ColumnSummaryKind.Sum when type == "decimal":
                // Keep an overflow local to this block so a subsequent correction can recover.
                merge = """
                    if (left.Count < 0 || right.Count < 0) return new Part<decimal>(0m, -1);
                    try { return new Part<decimal>(left.Value + right.Value, 1); }
                    catch (global::System.OverflowException) { return new Part<decimal>(0m, -1); }
                    """;
                retry = """
                    // A partial sum may overflow before it cancels an earlier block's negative balance.
                    if (total.Count < 0)
                    {
                        total = default(Part<decimal>);
                        foreach (var block in blocks) total = Read(block, total);
                    }
                    """;
                render = "total.Count < 0 ? string.Empty : " + render;
                break;
            case ColumnSummaryKind.Sum:
                merge = "return new " + part + "(left.Value + right.Value, 1);";
                break;
            case ColumnSummaryKind.Avg:
                // A running decimal mean can drift across a currency rounding boundary.
                // Keep an exact sum until overflow, then use a negative count to mark
                // that this partial result contains a mean instead of a sum.
                var decimalAverage = type == "decimal";
                var inputs = decimalAverage ? """
                    if (left.Count > 0 && right.Count > 0)
                    {
                        try { return new Part<decimal>(left.Value + right.Value, left.Count + right.Count); }
                        catch (global::System.OverflowException) { }
                    }
                    int leftCount = global::System.Math.Abs(left.Count);
                    int rightCount = global::System.Math.Abs(right.Count);
                    var a = left.Count < 0 ? left.Value : left.Value / leftCount;
                    var b = right.Count < 0 ? right.Value : right.Value / rightCount;
                    """ : """
                    int leftCount = left.Count;
                    int rightCount = right.Count;
                    var a = left.Value;
                    var b = right.Value;
                    """;
                // Opposite signs can overflow a difference even when the mean is zero.
                merge = $$"""
                    {{inputs}}
                    int count = leftCount + rightCount;
                    {{type}} mean;
                    if ((a < 0) != (b < 0) &&
                        (global::System.Math.Abs(a) >= {{type}}.MaxValue / 2 || global::System.Math.Abs(b) >= {{type}}.MaxValue / 2))
                        mean = a * (({{type}})leftCount / count) + b * (({{type}})rightCount / count);
                    else
                        mean = a + (b - a) / count * rightCount;
                    return new {{part}}(mean, {{(decimalAverage ? "-count" : "count")}});
                    """;
                if (decimalAverage)
                    render = "FormatValue(total.Count < 0 ? total.Value : total.Value / total.Count, " + format + ", culture)";
                render = "total.Count == 0 ? string.Empty : " + render;
                break;
            default:
                if (type is "float" or "global::System.Single" or "double" or "global::System.Double")
                    read.Append("                    if (").Append(type).Append(".IsNaN(").Append(value).AppendLine(")) continue;");
                var compare = type is "string" or "global::System.String"
                    ? "string.Compare(right.Value, left.Value, culture, global::System.Globalization.CompareOptions.None)"
                    : "global::System.Collections.Generic.Comparer<" + type + ">.Default.Compare(right.Value, left.Value)";
                merge = "return " + compare + (summary.Kind == ColumnSummaryKind.Min ? " < 0" : " > 0") + " ? right : left;";
                render = "total.Count == 0 ? string.Empty : " + render;
                break;
        }

        cases.AppendLine($$"""
                        case {{slot}}:
                        {
                            {{part}} Merge({{part}} left, {{part}} right)
                            {
                                if (left.Count == 0) return right;
                                if (right.Count == 0) return left;
                                {{merge}}
                            }

                            {{part}} Read(Block block, {{part}} partial)
                            {
                                foreach (var item in block.Rows)
                                {
            {{read}}                        partial = Merge(partial, new {{part}}({{value}}, 1));
                                }
                                return partial;
                            }

                            var total = default({{part}});
                            foreach (var block in blocks)
                            {
                                if (block.NeedsRead(slot)) block.Results[slot] = Read(block, default({{part}}));
                                total = Merge(total, ({{part}})block.Results[slot]);
                            }
                            {{retry}}
                            return {{render}};
                        }
            """);
    }

    private static bool HasNestedReceiver(ColumnSummary summary) =>
        summary.Expression is { } expression ? expression.OwnerCount > 0
            : summary.Segments.Take(summary.Segments.Length - 1).Any(segment => segment.IsReference);

    // A row or nested receiver may have changed before the getter failed.
    // Revisit the surviving receivers only on failure, without evaluating any
    // leaf or storing a receiver map for every row in the hot path.
    private static string EmitNestedRecovery(IEnumerable<ColumnSummary> observed)
    {
        var cases = new StringBuilder();
        foreach (var summary in observed)
        {
            if (!HasNestedReceiver(summary)) continue;
            cases.Append("                                case ").Append(summary.Slot.ToString(CultureInfo.InvariantCulture)).AppendLine(":");
            cases.AppendLine("                                {");
            EmitRowRead(cases, summary, out _, ownersOnly: true);
            cases.AppendLine("                                    break;");
            cases.AppendLine("                                }");
        }
        if (cases.Length == 0) return string.Empty;
        return $$"""


                    internal void RecoverNested(Block block)
                    {
                        foreach (var column in grid.Columns)
                        {
                            int slot = GetSlot(column);
                            foreach (var item in block.Rows)
                            {
                                try
                                {
                                    switch (slot)
                                    {
            {{cases}}                        }
                                }
                                // A second failing receiver must not mask the original getter or skip later rows.
                                catch (global::System.Exception error) when (!(error is global::System.OperationCanceledException ||
                                    error is global::System.OutOfMemoryException || error is global::System.StackOverflowException ||
                                    error is global::System.AccessViolationException)) { }
                            }
                        }
                    }
            """;
    }

    private static void EmitRowRead(StringBuilder cases, ColumnSummary summary, out string valueExpr, bool ownersOnly = false)
    {
        valueExpr = string.Empty;
        cases.AppendLine("                    if (item == null || global::System.Object.ReferenceEquals(item, global::System.Windows.Data.CollectionView.NewItemPlaceholder)) continue;");
        if (summary.Expression is { } expression)
        {
            cases.Append("                    if (!(item is ").Append(summary.RowType).AppendLine(" __context)) continue;");
            cases.AppendLine("                    block.Watch(__context);");
            if (!ownersOnly)
            {
                cases.Append("                    ").Append(expression.ResultType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).AppendLine(" v;");
                cases.AppendLine("                    try");
                cases.AppendLine("                    {");
            }
            EmitExpressionOwners(cases, expression.Prefixes, summary: true);
            if (ownersOnly) return;
            cases.Append("                        v = (").Append(expression.Code).AppendLine(");");
            cases.AppendLine("                    }");
            // Match a missing or invalid WPF expression result, not a zero. Preserve
            // the subscriptions above so a subsequent edit can repair the formula.
            cases.AppendLine("                    catch (global::System.Exception error) when (error is global::System.NullReferenceException ||");
            cases.AppendLine("                        error is global::System.DivideByZeroException || error is global::System.OverflowException ||");
            cases.AppendLine("                        error is global::System.InvalidCastException || error is global::System.FormatException ||");
            cases.AppendLine("                        error.GetType().FullName == \"System.Runtime.CompilerServices.SwitchExpressionException\") { continue; }");
            if (summary.LeafIsNullableValue)
                cases.AppendLine("                    if (!v.HasValue) continue;");
            valueExpr = summary.LeafIsNullableValue ? "v.Value" : "v";
            return;
        }
        cases.Append("                    if (!(item is ").Append(summary.RowType).AppendLine(" row)) continue;");
        cases.AppendLine("                    block.Watch(row);");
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
                cases.Append("                    block.Watch(").Append(varName).AppendLine(", nested: true);");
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
        if (ownersOnly) return;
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
}
