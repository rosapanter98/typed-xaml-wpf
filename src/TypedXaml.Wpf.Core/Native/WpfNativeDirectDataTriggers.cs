using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Parsing;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>Lowers simple literal-setter DataTriggers inside DataTemplates to zero-allocation direct C# trigger binders.</summary>
internal sealed class WpfNativeDirectDataTriggers
{
    private static readonly XNamespace Xaml = WpfXmlNamespaces.Xaml;
    private static readonly XNamespace Presentation = WpfXmlNamespaces.Presentation;

    private readonly Dictionary<(int Line, int Column), XElement> elementsByLocation = new();
    private readonly HashSet<XElement> dataContextBoundaries = new();
    private readonly HashSet<XElement> claimedElements = new();
    private readonly HashSet<XamlPropertyElement> claimedTriggers = new();
    private readonly List<Entry> entries = new();
    private int totalBindingCount;

    private enum ConditionKind
    {
        BoolTrue,
        BoolFalse,
        Enum,
        String,
        Int32,
        Int64
    }

    private sealed record TriggerCondition(
        string PropertyName,
        ConditionKind Kind,
        string LiteralCode,
        bool IsNullable);

    private sealed record CachedValue(
        string CacheKey,
        string FieldType,
        string InitExpr,
        bool NeedsFrozenBrushHelper,
        bool NeedsFrozenTextDecorationsHelper);

    private sealed record SetterSpec(
        string PropertyName,
        string DpFieldExpr,
        string ValueExpr,
        CachedValue? Cached);

    private sealed record TriggerSpec(
        TriggerCondition Condition,
        ImmutableArray<SetterSpec> Setters,
        XAttribute BindingAttribute,
        IPropertySymbol Property);

    private sealed record Entry(
        XElement TargetElement,
        XElement StylePropertyElement,
        XElement StyleElement,
        XElement TriggersElement,
        INamedTypeSymbol TargetType,
        INamedTypeSymbol RowType,
        ImmutableArray<TriggerSpec> Triggers,
        bool CanRemoveStyleElement);

    internal bool HasEntries => entries.Count > 0;
    internal int TotalBindingCount => totalBindingCount;

    internal IEnumerable<(XAttribute BindingAttribute, IPropertySymbol Property, ImmutableArray<string> TargetProperties)> DirectTriggers =>
        entries.SelectMany(entry => entry.Triggers.Select(trigger => (
            trigger.BindingAttribute,
            trigger.Property,
            trigger.Setters.Select(setter => setter.PropertyName).ToImmutableArray())));

    internal static string ClassName(string identity) => "__WXSG_DirectTriggers_" + identity;

    internal WpfNativeDirectDataTriggers(XElement root)
    {
        foreach (var element in root.DescendantsAndSelf())
        {
            if (element.Parent is { } owner && element.Name.LocalName.EndsWith(".DataContext", StringComparison.Ordinal))
                dataContextBoundaries.Add(owner);
            var loc = Position(element);
            if (!elementsByLocation.ContainsKey(loc))
                elementsByLocation.Add(loc, element);
            foreach (var attr in element.Attributes())
            {
                if (attr.IsNamespaceDeclaration) continue;
                if (attr.Name == "DataContext")
                    dataContextBoundaries.Add(element);
            }
        }
    }

    internal bool IsClaimedTriggers(XamlPropertyElement property) => claimedTriggers.Contains(property);

    internal bool TryCollect(
        XamlObjectNode hostNode,
        INamedTypeSymbol? hostType,
        XamlPropertyElement styleProperty,
        BindingContext context)
    {
        if (hostType is null || context.DataType is not { TypeKind: not TypeKind.Error } rowType)
            return false;
        if (styleProperty.Condition is not null || styleProperty.ObjectValues.Length != 1)
            return false;
        if (!WpfNativeMarkupRewriter.IsInlineStyleProperty(styleProperty.PropertyName, styleProperty.XmlNamespace,
                hostNode.XmlNamespace, hostType, context))
            return false;
        if (!InheritsFrom(hostType, "System.Windows.FrameworkElement"))
            return false;
        if (!elementsByLocation.TryGetValue((hostNode.Line, hostNode.Column), out var targetElement) ||
            targetElement.Parent is null || claimedElements.Contains(targetElement))
            return false;

        var templateRoot = FindEnclosingDataTemplateRoot(targetElement);
        if (templateRoot is null || !SharesTemplateDataContext(targetElement, templateRoot))
            return false;

        var styleNode = styleProperty.ObjectValues[0];
        if (styleNode.Condition is not null || styleNode.Key is not null || styleNode.FactoryMethod is not null ||
            !styleNode.ConstructorArguments.IsDefaultOrEmpty ||
            styleNode.XmlNamespace != WpfXmlNamespaces.Presentation || styleNode.XmlTypeName != "Style")
            return false;
        if (!elementsByLocation.TryGetValue((styleNode.Line, styleNode.Column), out var styleElement) ||
            styleElement.Parent is not { } stylePropertyElement ||
            stylePropertyElement.Parent != targetElement)
            return false;

        // Only allow TargetType (and optional matching x:DataType / tx:DataType) on the inline Style.
        // Reject BasedOn, x:Key, x:Shared, or any other Style attribute.
        foreach (var attr in styleElement.Attributes())
        {
            if (attr.IsNamespaceDeclaration) continue;
            if (attr.Name == "TargetType") continue;
            if (attr.Name == Xaml + "DataType" || WpfNativeTypeScopeEnricher.IsDataType(attr.Name)) continue;
            return false;
        }

        var styleContext = context.WithXmlNamespaces(styleProperty.XmlNamespaces).WithXmlNamespaces(styleNode.XmlNamespaces);
        if (!string.IsNullOrWhiteSpace(styleNode.DataType))
        {
            if (TypeResolver.ResolveTypeToken(styleNode.DataType!, styleContext) is not INamedTypeSymbol styleDataType ||
                !SymbolEqualityComparer.Default.Equals(styleDataType, rowType))
                return false;
        }

        if (WpfKnownTypeResolver.TryResolve("System.Windows", "Style", context.Compilation, out var styleSymbol) &&
            styleSymbol is not null &&
            styleNode.PropertyAssignments.Any(a => a.PropertyName is "TargetType" or "Style.TargetType"))
        {
            var resolvedTarget = WpfNativeMarkupRewriter.ResolveTargetType(styleNode, styleSymbol, styleContext,
                "System.Windows", "Style", null);
            if (resolvedTarget is null || !TypeMemberFinder.IsSameOrDerivedFrom(hostType, resolvedTarget))
                return false;
        }

        XamlPropertyElement? triggersProperty = null;
        var baseSetterNodes = new List<XamlObjectNode>(styleNode.ChildObjects);
        foreach (var prop in styleNode.PropertyElements)
        {
            if (prop.Condition is not null) return false;
            var propLocal = AfterDot(prop.PropertyName);
            if (propLocal == "Triggers" && prop.XmlNamespace == WpfXmlNamespaces.Presentation)
            {
                if (triggersProperty is not null) return false;
                triggersProperty = prop;
            }
            else if (propLocal == "Setters" && prop.XmlNamespace == WpfXmlNamespaces.Presentation)
            {
                baseSetterNodes.AddRange(prop.ObjectValues);
            }
            else
            {
                // Reject Style.Resources, Style.BasedOn, or any other property element.
                return false;
            }
        }

        if (triggersProperty is null || triggersProperty.ObjectValues.Length == 0 || triggersProperty.ObjectValues.Length > 30)
            return false;

        var xmlTriggersElements = styleElement.Elements(Presentation + "Style.Triggers").ToArray();
        if (xmlTriggersElements.Length != 1)
            return false;
        var triggersElement = xmlTriggersElements[0];

        // Validate all base Style setters target supported literal properties (no DynamicResource, EventSetter, etc.).
        foreach (var setterNode in baseSetterNodes)
        {
            if (!TryParseSetter(setterNode, hostType, styleContext, out _))
                return false;
        }

        var triggeredProperties = new HashSet<string>(StringComparer.Ordinal);
        var triggerSpecs = ImmutableArray.CreateBuilder<TriggerSpec>(triggersProperty.ObjectValues.Length);
        var triggerCollectionContext = styleContext.WithXmlNamespaces(triggersProperty.XmlNamespaces);
        foreach (var triggerNode in triggersProperty.ObjectValues)
        {
            if (!TryParseDataTrigger(triggerNode, hostType, rowType, triggerCollectionContext, out var spec))
                return false;
            foreach (var setter in spec.Setters)
                triggeredProperties.Add(setter.PropertyName);
            triggerSpecs.Add(spec);
        }

        // In WPF, a local value on the element beats Style.Triggers, and DataTemplate.Triggers also beat Style.Triggers.
        // Reject if any triggered property already has a local value or if the enclosing template declares Template Triggers.
        if (HasLocalValueForAny(targetElement, triggeredProperties) ||
            HasEnclosingTemplateTriggers(templateRoot, targetElement, triggeredProperties))
            return false;

        var canRemoveStyleElement = baseSetterNodes.Count == 0 &&
            styleElement.Elements().All(child => child == triggersElement) &&
            styleElement.Attributes().All(attr =>
                attr.IsNamespaceDeclaration ||
                attr.Name == "TargetType" ||
                attr.Name == Xaml + "DataType" ||
                WpfNativeTypeScopeEnricher.IsDataType(attr.Name));

        entries.Add(new Entry(
            targetElement,
            stylePropertyElement,
            styleElement,
            triggersElement,
            hostType,
            rowType,
            triggerSpecs.ToImmutable(),
            canRemoveStyleElement));
        claimedElements.Add(targetElement);
        claimedTriggers.Add(triggersProperty);
        totalBindingCount += triggerSpecs.Count;
        return true;
    }

    internal void Apply(XElement root, string localPrefix, string identity)
    {
        if (entries.Count == 0) return;
        var attachNs = root.GetNamespaceOfPrefix(localPrefix);
        if (attachNs is null) return;

        var slotAttr = attachNs + (ClassName(identity) + ".Slot");
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.TargetElement.Parent is null) continue;
            if (entry.TriggersElement.Parent is not null)
                entry.TriggersElement.Remove();
            if (entry.CanRemoveStyleElement && entry.StylePropertyElement.Parent is not null)
                entry.StylePropertyElement.Remove();
            entry.TargetElement.SetAttributeValue(slotAttr, i.ToString(CultureInfo.InvariantCulture));
        }
    }

    internal string Emit(XamlDocumentModel document, string identity)
    {
        if (entries.Count == 0 || string.IsNullOrWhiteSpace(document.ClassName))
            return string.Empty;

        var className = ClassName(identity);
        var cachedFields = new Dictionary<string, (string FieldName, CachedValue Value)>(StringComparer.Ordinal);
        var orderedCached = new List<(string FieldName, CachedValue Value)>();
        var needsFrozenBrushHelper = false;
        var needsFrozenTextDecorationsHelper = false;

        string ResolveSetterValue(SetterSpec setter)
        {
            if (setter.Cached is null) return setter.ValueExpr;
            if (!cachedFields.TryGetValue(setter.Cached.CacheKey, out var existing))
            {
                var fieldName = "_c" + orderedCached.Count.ToString(CultureInfo.InvariantCulture);
                existing = (fieldName, setter.Cached);
                cachedFields.Add(setter.Cached.CacheKey, existing);
                orderedCached.Add(existing);
                needsFrozenBrushHelper |= setter.Cached.NeedsFrozenBrushHelper;
                needsFrozenTextDecorationsHelper |= setter.Cached.NeedsFrozenTextDecorationsHelper;
            }
            return existing.FieldName;
        }

        // Pre-resolve cached fields so declarations appear at the top of the class.
        var resolvedEntries = new List<(Entry Entry, List<List<(SetterSpec Spec, string ValueCode)>> TriggerSetters)>(entries.Count);
        foreach (var entry in entries)
        {
            var perTrigger = new List<List<(SetterSpec, string)>>(entry.Triggers.Length);
            foreach (var trigger in entry.Triggers)
            {
                var list = new List<(SetterSpec, string)>(trigger.Setters.Length);
                foreach (var setter in trigger.Setters)
                    list.Add((setter, ResolveSetterValue(setter)));
                perTrigger.Add(list);
            }
            resolvedEntries.Add((entry, perTrigger));
        }

        var sb = new StringBuilder(2048);
        sb.AppendLine();
        sb.AppendLine("#nullable disable");
        var hasNamespace = !string.IsNullOrWhiteSpace(document.ClassNamespace);
        if (hasNamespace)
        {
            var escapedNamespace = string.Join(".", document.ClassNamespace.Split('.').Select(CodeGenUtilities.EscapeIdentifier));
            sb.Append("namespace ").AppendLine(escapedNamespace);
            sb.AppendLine("{");
        }
        var indent = hasNamespace ? "    " : "";

        sb.Append(indent).Append("internal static class ").AppendLine(className);
        sb.Append(indent).AppendLine("{");

        // Attached Slot property
        sb.Append(indent).AppendLine("    public static readonly global::System.Windows.DependencyProperty SlotProperty =");
        sb.Append(indent).AppendLine("        global::System.Windows.DependencyProperty.RegisterAttached(");
        sb.Append(indent).AppendLine("            \"Slot\",");
        sb.Append(indent).AppendLine("            typeof(int),");
        sb.Append(indent).Append("            typeof(").Append(className).AppendLine("),");
        sb.Append(indent).AppendLine("            new global::System.Windows.PropertyMetadata(-1, OnSlotChanged));");
        sb.AppendLine();
        sb.Append(indent).AppendLine("    public static int GetSlot(global::System.Windows.DependencyObject obj)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        return (int)obj.GetValue(SlotProperty);");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("    public static void SetSlot(global::System.Windows.DependencyObject obj, int value)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        obj.SetValue(SlotProperty, value);");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();

        // Private attached State property
        sb.Append(indent).AppendLine("    private static readonly global::System.Windows.DependencyProperty StateProperty =");
        sb.Append(indent).AppendLine("        global::System.Windows.DependencyProperty.RegisterAttached(");
        sb.Append(indent).AppendLine("            \"State\",");
        sb.Append(indent).AppendLine("            typeof(TriggerState),");
        sb.Append(indent).Append("            typeof(").Append(className).AppendLine("));");
        sb.AppendLine();

        if (needsFrozenBrushHelper)
        {
            sb.Append(indent).AppendLine("    private static global::System.Windows.Media.SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).AppendLine("        var brush = new global::System.Windows.Media.SolidColorBrush(global::System.Windows.Media.Color.FromArgb(a, r, g, b));");
            sb.Append(indent).AppendLine("        brush.Freeze();");
            sb.Append(indent).AppendLine("        return brush;");
            sb.Append(indent).AppendLine("    }");
            sb.AppendLine();
        }

        if (needsFrozenTextDecorationsHelper)
        {
            sb.Append(indent).AppendLine("    private static global::System.Windows.TextDecorationCollection CreateFrozenTextDecorations(params global::System.Windows.TextDecorationCollection[] parts)");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).AppendLine("        var collection = new global::System.Windows.TextDecorationCollection();");
            sb.Append(indent).AppendLine("        for (int i = 0; i < parts.Length; i++)");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            var part = parts[i];");
            sb.Append(indent).AppendLine("            for (int j = 0; j < part.Count; j++)");
            sb.Append(indent).AppendLine("                collection.Add(part[j]);");
            sb.Append(indent).AppendLine("        }");
            sb.Append(indent).AppendLine("        collection.Freeze();");
            sb.Append(indent).AppendLine("        return collection;");
            sb.Append(indent).AppendLine("    }");
            sb.AppendLine();
        }

        foreach (var (fieldName, cached) in orderedCached)
        {
            sb.Append(indent).Append("    private static readonly ").Append(cached.FieldType)
                .Append(' ').Append(fieldName).Append(" = ").Append(cached.InitExpr).AppendLine(";");
        }
        if (orderedCached.Count > 0) sb.AppendLine();

        // OnSlotChanged
        sb.Append(indent).AppendLine("    private static void OnSlotChanged(global::System.Windows.DependencyObject d, global::System.Windows.DependencyPropertyChangedEventArgs e)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        int slot = (int)e.NewValue;");
        sb.Append(indent).AppendLine("        if (slot < 0) return;");
        sb.Append(indent).AppendLine("        var element = d as global::System.Windows.FrameworkElement;");
        sb.Append(indent).AppendLine("        if (element == null || element.GetValue(StateProperty) != null) return;");
        sb.Append(indent).AppendLine("        var state = new TriggerState(element, slot);");
        sb.Append(indent).AppendLine("        element.SetValue(StateProperty, state);");
        sb.Append(indent).AppendLine("        state.BindRow(element.DataContext);");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();

        // Matches(int slot, string name)
        sb.Append(indent).AppendLine("    private static bool Matches(int slot, string name)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        if (string.IsNullOrEmpty(name)) return true;");
        sb.Append(indent).AppendLine("        switch (slot)");
        sb.Append(indent).AppendLine("        {");
        for (var i = 0; i < resolvedEntries.Count; i++)
        {
            var entry = resolvedEntries[i].Entry;
            var props = entry.Triggers.Select(t => t.Condition.PropertyName).Distinct(StringComparer.Ordinal).ToArray();
            sb.Append(indent).Append("            case ").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(":");
            sb.Append(indent).Append("                return ");
            for (var p = 0; p < props.Length; p++)
            {
                if (p > 0) sb.Append(" || ");
                sb.Append("string.Equals(name, ").Append(CodeGenUtilities.EscapeStringLiteral(props[p]))
                    .Append(", global::System.StringComparison.Ordinal)");
            }
            sb.AppendLine(";");
        }
        sb.Append(indent).AppendLine("            default:");
        sb.Append(indent).AppendLine("                return false;");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();

        // ApplySlot(int slot, FrameworkElement element, object rowObj, ref int lastMask)
        sb.Append(indent).AppendLine("    private static void ApplySlot(int slot, global::System.Windows.FrameworkElement element, object rowObj, ref int lastMask)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        switch (slot)");
        sb.Append(indent).AppendLine("        {");
        for (var i = 0; i < resolvedEntries.Count; i++)
        {
            var (entry, perTrigger) = resolvedEntries[i];
            var targetTypeName = entry.TargetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var rowTypeName = entry.RowType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

            sb.Append(indent).Append("            case ").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(":");
            sb.Append(indent).AppendLine("            {");
            sb.Append(indent).Append("                var el = element as ").Append(targetTypeName).AppendLine(";");
            sb.Append(indent).AppendLine("                if (el == null) return;");
            for (var t = 0; t < entry.Triggers.Length; t++)
                sb.Append(indent).Append("                bool m").Append(t.ToString(CultureInfo.InvariantCulture)).AppendLine(" = false;");
            sb.Append(indent).Append("                if (rowObj is ").Append(rowTypeName).AppendLine(" row)");
            sb.Append(indent).AppendLine("                {");
            for (var t = 0; t < entry.Triggers.Length; t++)
            {
                var cond = entry.Triggers[t].Condition;
                sb.Append(indent).Append("                    m").Append(t.ToString(CultureInfo.InvariantCulture))
                    .Append(" = ").Append(EmitCondition(cond)).AppendLine(";");
            }
            sb.Append(indent).AppendLine("                }");
            sb.Append(indent).Append("                int mask = ");
            for (var t = 0; t < entry.Triggers.Length; t++)
            {
                if (t > 0) sb.Append(" | ");
                sb.Append("(m").Append(t.ToString(CultureInfo.InvariantCulture)).Append(" ? ")
                    .Append((1 << t).ToString(CultureInfo.InvariantCulture)).Append(" : 0)");
            }
            sb.AppendLine(";");
            sb.Append(indent).AppendLine("                int prevMask = lastMask;");
            sb.Append(indent).AppendLine("                if (mask == prevMask) return;");
            sb.Append(indent).AppendLine("                lastMask = mask;");

            // Collect ordered distinct properties touched by any trigger in this slot.
            var touchedProperties = new List<(string PropName, string DpFieldExpr)>();
            var seenProps = new HashSet<string>(StringComparer.Ordinal);
            foreach (var list in perTrigger)
            {
                foreach (var (spec, _) in list)
                {
                    if (seenProps.Add(spec.PropertyName))
                        touchedProperties.Add((spec.PropertyName, spec.DpFieldExpr));
                }
            }

            foreach (var (propName, dpFieldExpr) in touchedProperties)
            {
                // WPF Style.Triggers precedence: later trigger wins over earlier trigger.
                var writers = new List<(int TriggerIndex, string ValueCode)>();
                var propBitMask = 0;
                for (var t = perTrigger.Count - 1; t >= 0; t--)
                {
                    foreach (var (spec, valueCode) in perTrigger[t])
                    {
                        if (spec.PropertyName == propName)
                        {
                            writers.Add((t, valueCode));
                            propBitMask |= 1 << t;
                            break;
                        }
                    }
                }

                for (var w = 0; w < writers.Count; w++)
                {
                    var (triggerIndex, valueCode) = writers[w];
                    sb.Append(indent).Append(w == 0 ? "                if (m" : "                else if (m")
                        .Append(triggerIndex.ToString(CultureInfo.InvariantCulture))
                        .Append(") el.").Append(propName).Append(" = ").Append(valueCode).AppendLine(";");
                }
                sb.Append(indent).Append("                else if ((prevMask & ")
                    .Append(propBitMask.ToString(CultureInfo.InvariantCulture))
                    .Append(") != 0) el.ClearValue(").Append(dpFieldExpr).AppendLine(");");
            }

            sb.Append(indent).AppendLine("                break;");
            sb.Append(indent).AppendLine("            }");
        }
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();

        // WeakListener + TriggerState (100% C# 7.3 compatible)
        EmitRuntimeClasses(sb, indent);

        sb.Append(indent).AppendLine("}");
        if (hasNamespace)
            sb.AppendLine("}");
        sb.AppendLine("#nullable restore");
        return sb.ToString();
    }

    private static void EmitRuntimeClasses(StringBuilder sb, string indent)
    {
        sb.Append(indent).AppendLine("    private sealed class WeakListener");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        private readonly global::System.WeakReference<TriggerState> target;");
        sb.Append(indent).AppendLine("        internal readonly global::System.ComponentModel.PropertyChangedEventHandler Handler;");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        internal WeakListener(TriggerState owner)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            target = new global::System.WeakReference<TriggerState>(owner);");
        sb.Append(indent).AppendLine("            Handler = OnPropertyChanged;");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void OnPropertyChanged(object sender, global::System.ComponentModel.PropertyChangedEventArgs args)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            TriggerState owner;");
        sb.Append(indent).AppendLine("            if (target.TryGetTarget(out owner))");
        sb.Append(indent).AppendLine("                owner.OnSourcePropertyChanged(sender, args);");
        sb.Append(indent).AppendLine("            else if (sender is global::System.ComponentModel.INotifyPropertyChanged notifier)");
        sb.Append(indent).AppendLine("                notifier.PropertyChanged -= Handler;");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("    private sealed class TriggerState");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        private readonly global::System.Windows.FrameworkElement element;");
        sb.Append(indent).AppendLine("        private readonly int slot;");
        sb.Append(indent).AppendLine("        private volatile global::System.ComponentModel.INotifyPropertyChanged source;");
        sb.Append(indent).AppendLine("        private WeakListener listener;");
        sb.Append(indent).AppendLine("        private object currentRow;");
        sb.Append(indent).AppendLine("        private int lastMask;");
        sb.Append(indent).AppendLine("        private int pending;");
        sb.Append(indent).AppendLine("        private global::System.Action flushCallback;");
        sb.Append(indent).AppendLine("        private global::System.EventHandler abortCallback;");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        internal TriggerState(global::System.Windows.FrameworkElement element, int slot)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            this.element = element;");
        sb.Append(indent).AppendLine("            this.slot = slot;");
        sb.Append(indent).AppendLine("            element.DataContextChanged += OnDataContextChanged;");
        sb.Append(indent).AppendLine("            element.Unloaded += OnUnloaded;");
        sb.Append(indent).AppendLine("            element.Loaded += OnLoaded;");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void OnDataContextChanged(object sender, global::System.Windows.DependencyPropertyChangedEventArgs e)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            BindRow(e.NewValue);");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        internal void BindRow(object row)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            if (global::System.Object.ReferenceEquals(row, global::System.Windows.Data.BindingOperations.DisconnectedSource))");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                DetachSource();");
        sb.Append(indent).AppendLine("                currentRow = null;");
        sb.Append(indent).AppendLine("                return;");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("            if (global::System.Object.ReferenceEquals(currentRow, row))");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                Refresh();");
        sb.Append(indent).AppendLine("                return;");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("            DetachSource();");
        sb.Append(indent).AppendLine("            currentRow = row;");
        sb.Append(indent).AppendLine("            AttachSource(row);");
        sb.Append(indent).AppendLine("            Refresh();");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void AttachSource(object row)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            var notifier = row as global::System.ComponentModel.INotifyPropertyChanged;");
        sb.Append(indent).AppendLine("            if (notifier != null)");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                source = notifier;");
        sb.Append(indent).AppendLine("                if (listener == null) listener = new WeakListener(this);");
        sb.Append(indent).AppendLine("                notifier.PropertyChanged += listener.Handler;");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void DetachSource()");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            var current = source;");
        sb.Append(indent).AppendLine("            source = null;");
        sb.Append(indent).AppendLine("            if (current != null && listener != null)");
        sb.Append(indent).AppendLine("                current.PropertyChanged -= listener.Handler;");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void OnLoaded(object sender, global::System.Windows.RoutedEventArgs args)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            var row = element.DataContext;");
        sb.Append(indent).AppendLine("            if (!global::System.Object.ReferenceEquals(currentRow, row))");
        sb.Append(indent).AppendLine("                BindRow(row);");
        sb.Append(indent).AppendLine("            else if (source == null && row is global::System.ComponentModel.INotifyPropertyChanged)");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                AttachSource(row);");
        sb.Append(indent).AppendLine("                Refresh();");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void OnUnloaded(object sender, global::System.Windows.RoutedEventArgs args)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            DetachSource();");
        sb.Append(indent).AppendLine("            global::System.Threading.Interlocked.Exchange(ref pending, 0);");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        internal void OnSourcePropertyChanged(object sender, global::System.ComponentModel.PropertyChangedEventArgs args)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            if (!global::System.Object.ReferenceEquals(sender, source)) return;");
        sb.Append(indent).AppendLine("            if (args != null && !Matches(slot, args.PropertyName)) return;");
        sb.Append(indent).AppendLine("            if (element.Dispatcher.CheckAccess())");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                Refresh();");
        sb.Append(indent).AppendLine("                return;");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("            if (global::System.Threading.Interlocked.Exchange(ref pending, 1) != 0) return;");
        sb.Append(indent).AppendLine("            var cb = flushCallback;");
        sb.Append(indent).AppendLine("            if (cb == null)");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                cb = OnFlush;");
        sb.Append(indent).AppendLine("                flushCallback = cb;");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("            var ab = abortCallback;");
        sb.Append(indent).AppendLine("            if (ab == null)");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                ab = OnAborted;");
        sb.Append(indent).AppendLine("                abortCallback = ab;");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("            global::System.Windows.Threading.DispatcherOperation op;");
        sb.Append(indent).AppendLine("            try");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                op = element.Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Normal, cb);");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("            catch");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                global::System.Threading.Interlocked.Exchange(ref pending, 0);");
        sb.Append(indent).AppendLine("                throw;");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("            op.Aborted += ab;");
        sb.Append(indent).AppendLine("            if (op.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)");
        sb.Append(indent).AppendLine("                global::System.Threading.Interlocked.Exchange(ref pending, 0);");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void OnFlush()");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            global::System.Threading.Interlocked.Exchange(ref pending, 0);");
        sb.Append(indent).AppendLine("            Refresh();");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void OnAborted(object sender, global::System.EventArgs e)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            global::System.Threading.Interlocked.Exchange(ref pending, 0);");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        internal void Refresh()");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            ApplySlot(slot, element, currentRow, ref lastMask);");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("    }");
    }

    private static string EmitCondition(TriggerCondition condition)
    {
        var prop = "row." + CodeGenUtilities.EscapeIdentifier(condition.PropertyName);
        return condition.Kind switch
        {
            ConditionKind.BoolTrue => condition.IsNullable ? prop + " == true" : prop,
            ConditionKind.BoolFalse => condition.IsNullable ? prop + " == false" : "!" + prop,
            ConditionKind.Enum => prop + " == " + condition.LiteralCode,
            ConditionKind.String => "string.Equals(" + prop + ", " + condition.LiteralCode + ", global::System.StringComparison.Ordinal)",
            ConditionKind.Int32 => prop + " == " + condition.LiteralCode,
            ConditionKind.Int64 => prop + " == " + condition.LiteralCode,
            _ => "false"
        };
    }

    private bool TryParseDataTrigger(
        XamlObjectNode triggerNode,
        INamedTypeSymbol hostType,
        INamedTypeSymbol rowType,
        BindingContext context,
        out TriggerSpec spec)
    {
        spec = null!;
        if (triggerNode.Condition is not null || triggerNode.Key is not null || triggerNode.FactoryMethod is not null ||
            !triggerNode.ConstructorArguments.IsDefaultOrEmpty ||
            triggerNode.XmlNamespace != WpfXmlNamespaces.Presentation || triggerNode.XmlTypeName != "DataTrigger")
            return false;
        if (!elementsByLocation.TryGetValue((triggerNode.Line, triggerNode.Column), out var triggerElement) ||
            triggerElement.Name != Presentation + "DataTrigger")
            return false;

        // Reject EnterActions, ExitActions, DataTrigger.Binding, DataTrigger.Value, or any property element besides Setters.
        var setterNodes = new List<XamlObjectNode>(triggerNode.ChildObjects);
        foreach (var prop in triggerNode.PropertyElements)
        {
            if (prop.Condition is not null) return false;
            if (AfterDot(prop.PropertyName) == "Setters" && prop.XmlNamespace == WpfXmlNamespaces.Presentation)
                setterNodes.AddRange(prop.ObjectValues);
            else
                return false;
        }
        // Extra safety on XML children (e.g., DataTrigger.EnterActions / ExitActions).
        foreach (var child in triggerElement.Elements())
        {
            if (child.Name != Presentation + "Setter" && child.Name != Presentation + "DataTrigger.Setters")
                return false;
        }

        if (setterNodes.Count == 0)
            return false;

        XAttribute? bindingAttr = null;
        string? valueAttr = null;
        foreach (var attr in triggerElement.Attributes())
        {
            if (attr.IsNamespaceDeclaration) continue;
            if (attr.Name == "Binding" || attr.Name == "DataTrigger.Binding")
            {
                if (bindingAttr is not null) return false;
                bindingAttr = attr;
            }
            else if (attr.Name == "Value" || attr.Name == "DataTrigger.Value")
            {
                if (valueAttr is not null) return false;
                valueAttr = attr.Value;
            }
            else
            {
                return false;
            }
        }
        if (bindingAttr is null || valueAttr is null)
            return false;

        var triggerContext = context.WithXmlNamespaces(triggerNode.XmlNamespaces);
        if (!TryParseSimpleBindProperty(bindingAttr.Value, triggerContext, out var propName))
            return false;
        if (!TryResolveTriggerCondition(rowType, propName, valueAttr, context.Compilation, out var condition, out var conditionProperty))
            return false;

        var settersByProp = new Dictionary<string, SetterSpec>(StringComparer.Ordinal);
        var setterOrder = new List<string>();
        foreach (var setterNode in setterNodes)
        {
            if (!TryParseSetter(setterNode, hostType, triggerContext, out var setterSpec))
                return false;
            if (!settersByProp.ContainsKey(setterSpec.PropertyName))
                setterOrder.Add(setterSpec.PropertyName);
            settersByProp[setterSpec.PropertyName] = setterSpec;
        }

        var orderedSetters = ImmutableArray.CreateBuilder<SetterSpec>(setterOrder.Count);
        foreach (var key in setterOrder)
            orderedSetters.Add(settersByProp[key]);

        spec = new TriggerSpec(condition, orderedSetters.ToImmutable(), bindingAttr, conditionProperty);
        return true;
    }

    private static bool HasEnclosingTemplateTriggers(XElement templateRoot, XElement targetElement, HashSet<string> triggeredProperties)
    {
        var templateElement = templateRoot.Parent;
        if (templateElement is null) return false;
        var triggersElem = templateElement.Element(Presentation + "DataTemplate.Triggers")
            ?? templateElement.Element(Presentation + "HierarchicalDataTemplate.Triggers");
        if (triggersElem is null) return false;

        var elementName = (string?)targetElement.Attribute(Xaml + "Name") ?? (string?)targetElement.Attribute("Name");
        foreach (var setter in triggersElem.Descendants(Presentation + "Setter"))
        {
            var prop = ((string?)setter.Attribute("Property"))?.Trim();
            if (string.IsNullOrEmpty(prop)) return true;
            var dot = prop!.LastIndexOf('.');
            var shortProp = dot >= 0 ? prop.Substring(dot + 1) : prop;
            if (!triggeredProperties.Contains(shortProp)) continue;

            var targetName = (string?)setter.Attribute("TargetName");
            if (string.IsNullOrEmpty(targetName))
            {
                if (ReferenceEquals(targetElement, templateRoot)) return true;
            }
            else if (string.Equals(targetName, elementName, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static bool TryParseSimpleBindProperty(string raw, BindingContext context, out string propertyName)
    {
        propertyName = string.Empty;
        if (!WpfMarkupExtensionSemantics.IsMarkupAttribute(raw))
            return false;
        var trimmed = raw.Trim();
        if (trimmed.Length < 4 || trimmed[0] != '{' || trimmed[trimmed.Length - 1] != '}')
            return false;

        var inner = trimmed.Substring(1, trimmed.Length - 2).Trim();
        var space = inner.IndexOfAny([' ', '\t', '\r', '\n']);
        if (space <= 0) return false;

        var head = inner.Substring(0, space);
        var colon = head.IndexOf(':');
        if (colon >= 0)
        {
            var prefix = head.Substring(0, colon);
            var ext = head.Substring(colon + 1);
            if (ext != "Bind") return false;
            if (!context.XmlNamespaces.TryGetValue(prefix, out var ns) || !WpfXmlNamespaces.IsTypedXaml(ns))
                return false;
        }
        else
        {
            if (head != "Bind" || !WpfMarkupExtensionSemantics.IsImplicitExtension(head, raw, context))
                return false;
        }

        var argsText = inner.Substring(space).Trim();
        if (argsText.Length == 0 || argsText.IndexOfAny(['\\', ',', '{', '}']) >= 0)
            return false;

        var eq = argsText.IndexOf('=');
        string candidate;
        if (eq >= 0)
        {
            var key = argsText.Substring(0, eq).Trim();
            if (key != "Path") return false;
            candidate = argsText.Substring(eq + 1).Trim();
        }
        else
        {
            candidate = argsText;
        }

        if (candidate.Length >= 2 &&
            ((candidate[0] == '\'' && candidate[candidate.Length - 1] == '\'') ||
             (candidate[0] == '"' && candidate[candidate.Length - 1] == '"')))
            candidate = candidate.Substring(1, candidate.Length - 2).Trim();

        if (candidate.Length == 0 || !SyntaxFacts.IsValidIdentifier(candidate))
            return false;

        propertyName = candidate;
        return true;
    }

    private static bool TryResolveTriggerCondition(
        INamedTypeSymbol rowType,
        string propName,
        string rawValue,
        Compilation compilation,
        out TriggerCondition condition,
        out IPropertySymbol property)
    {
        condition = null!;
        property = null!;
        var membersByName = TypeMemberFinder.EnumerateInstanceMemberLookupTypes(rowType)
            .Select(type => type.GetMembers(propName)).FirstOrDefault(members => !members.IsEmpty);
        var prop = membersByName.IsDefaultOrEmpty ? null : membersByName.OfType<IPropertySymbol>().FirstOrDefault();
        if (prop is null || !WpfCompiledBinding.IsSupportedPathProperty(prop, allowSetterOnly: false) ||
            IsObsoleteError(prop) || IsObsoleteError(prop.GetMethod!) ||
            rowType.TypeKind == TypeKind.Interface && rowType.GetMembers(propName).IsEmpty &&
                rowType.AllInterfaces.Count(type => !type.GetMembers(propName).IsEmpty) > 1)
            return false;
        property = prop;

        var inpc = compilation.GetTypeByMetadataName("System.ComponentModel.INotifyPropertyChanged");
        var notifies = inpc is not null && Implements(rowType, inpc);
        if (!notifies && WpfCompiledBinding.HasNativeSignal(rowType, prop, compilation))
            return false;

        var isNullable = false;
        var propType = prop.Type;
        if (propType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            isNullable = true;
            propType = nullable.TypeArguments[0];
        }

        var trimmed = rawValue.Trim();
        if (trimmed.StartsWith("{", StringComparison.Ordinal))
            return false;

        switch (propType.SpecialType)
        {
            case SpecialType.System_Boolean:
                if (!bool.TryParse(trimmed, out var boolVal)) return false;
                condition = new TriggerCondition(prop.Name, boolVal ? ConditionKind.BoolTrue : ConditionKind.BoolFalse,
                    boolVal ? "true" : "false", isNullable);
                return true;

            case SpecialType.System_String:
                if (rawValue.StartsWith("{", StringComparison.Ordinal)) return false;
                condition = new TriggerCondition(prop.Name, ConditionKind.String,
                    CodeGenUtilities.EscapeStringLiteral(rawValue), IsNullable: false);
                return true;

            case SpecialType.System_Int32:
                if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal)) return false;
                condition = new TriggerCondition(prop.Name, ConditionKind.Int32,
                    intVal.ToString(CultureInfo.InvariantCulture), isNullable);
                return true;

            case SpecialType.System_Int64:
                if (!long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var longVal)) return false;
                condition = new TriggerCondition(prop.Name, ConditionKind.Int64,
                    longVal.ToString(CultureInfo.InvariantCulture) + "L", isNullable);
                return true;
        }

        if (propType.TypeKind == TypeKind.Enum)
        {
            if (HasTypeConverterAttribute(propType)) return false;
            var member = propType.GetMembers().OfType<IFieldSymbol>()
                .FirstOrDefault(f => f.HasConstantValue && string.Equals(f.Name, trimmed, StringComparison.OrdinalIgnoreCase));
            if (member is null) return false;
            var enumExpr = propType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." +
                CodeGenUtilities.EscapeIdentifier(member.Name);
            condition = new TriggerCondition(prop.Name, ConditionKind.Enum, enumExpr, isNullable);
            return true;
        }

        return false;
    }

    private bool TryParseSetter(
        XamlObjectNode setterNode,
        INamedTypeSymbol hostType,
        BindingContext context,
        out SetterSpec spec)
    {
        spec = null!;
        if (setterNode.Condition is not null || setterNode.Key is not null || setterNode.FactoryMethod is not null ||
            !setterNode.ConstructorArguments.IsDefaultOrEmpty ||
            !setterNode.ChildObjects.IsDefaultOrEmpty ||
            !setterNode.PropertyElements.IsDefaultOrEmpty ||
            setterNode.XmlNamespace != WpfXmlNamespaces.Presentation || setterNode.XmlTypeName != "Setter")
            return false;
        if (!elementsByLocation.TryGetValue((setterNode.Line, setterNode.Column), out var setterElement) ||
            setterElement.Name != Presentation + "Setter" || setterElement.HasElements)
            return false;

        string? rawProp = null;
        string? rawValue = null;
        foreach (var attr in setterElement.Attributes())
        {
            if (attr.IsNamespaceDeclaration) continue;
            if (attr.Name == "Property")
            {
                if (rawProp is not null) return false;
                rawProp = attr.Value;
            }
            else if (attr.Name == "Value")
            {
                if (rawValue is not null) return false;
                rawValue = attr.Value;
            }
            else
            {
                // Reject TargetName, BindsDirectlyToSource, etc.
                return false;
            }
        }
        if (rawProp is null || string.IsNullOrWhiteSpace(rawProp) || rawValue is null)
            return false;
        if (rawValue.TrimStart().StartsWith("{", StringComparison.Ordinal))
            return false;

        var propToken = rawProp.Trim();
        var memberName = propToken;
        if (XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(propToken, out var ownerToken, out var qualifiedMember))
        {
            if (!WpfNativeMarkupRewriter.TryResolveTypeQName(ownerToken, context.WithXmlNamespaces(setterNode.XmlNamespaces),
                    out _, out _, out var ownerSymbol) || ownerSymbol is null)
                return false;
            if (!TypeMemberFinder.IsSameOrDerivedFrom(hostType, ownerSymbol))
                return false;
            memberName = qualifiedMember;
        }

        if (memberName is not ("Foreground" or "Background" or "Opacity" or "Visibility" or
                "FontWeight" or "FontStyle" or "TextDecorations" or "IsEnabled"))
            return false;

        var clrProp = TypeMemberFinder.FindProperty(hostType, memberName);
        if (clrProp is null || clrProp.IsStatic ||
            clrProp.SetMethod is not { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false })
            return false;

        var dpOwner = FindDependencyPropertyOwner(clrProp.ContainingType, memberName);
        if (dpOwner is null)
            return false;
        var dpFieldExpr = dpOwner.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." + memberName + "Property";

        var trimmedValue = rawValue.Trim();
        switch (memberName)
        {
            case "Foreground":
            case "Background":
                if (clrProp.Type.ToDisplayString() != "System.Windows.Media.Brush")
                    return false;
                if (!TryParseBrushLiteral(trimmedValue, context.Compilation, out var brushCached))
                    return false;
                spec = new SetterSpec(memberName, dpFieldExpr, string.Empty, brushCached);
                return true;

            case "Opacity":
                if (clrProp.Type.SpecialType != SpecialType.System_Double)
                    return false;
                if (!double.TryParse(trimmedValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var opacity) ||
                    double.IsNaN(opacity) || double.IsInfinity(opacity))
                    return false;
                spec = new SetterSpec(memberName, dpFieldExpr, opacity.ToString("R", CultureInfo.InvariantCulture) + "d", null);
                return true;

            case "Visibility":
                if (clrProp.Type.ToDisplayString() != "System.Windows.Visibility")
                    return false;
                var visMember = trimmedValue.ToLowerInvariant() switch
                {
                    "visible" => "Visible",
                    "hidden" => "Hidden",
                    "collapsed" => "Collapsed",
                    _ => null
                };
                if (visMember is null) return false;
                spec = new SetterSpec(memberName, dpFieldExpr, "global::System.Windows.Visibility." + visMember, null);
                return true;

            case "FontWeight":
                if (clrProp.Type.ToDisplayString() != "System.Windows.FontWeight")
                    return false;
                if (!TryParseFontWeightLiteral(trimmedValue, context.Compilation, out var fwCached))
                    return false;
                spec = new SetterSpec(memberName, dpFieldExpr, string.Empty, fwCached);
                return true;

            case "FontStyle":
                if (clrProp.Type.ToDisplayString() != "System.Windows.FontStyle")
                    return false;
                if (!TryParseFontStyleLiteral(trimmedValue, context.Compilation, out var fsCached))
                    return false;
                spec = new SetterSpec(memberName, dpFieldExpr, string.Empty, fsCached);
                return true;

            case "TextDecorations":
                if (clrProp.Type.ToDisplayString() != "System.Windows.TextDecorationCollection")
                    return false;
                if (!TryParseTextDecorationsLiteral(trimmedValue, out var tdCached))
                    return false;
                spec = new SetterSpec(memberName, dpFieldExpr, string.Empty, tdCached);
                return true;

            case "IsEnabled":
                if (clrProp.Type.SpecialType != SpecialType.System_Boolean)
                    return false;
                if (!bool.TryParse(trimmedValue, out var enabled))
                    return false;
                spec = new SetterSpec(memberName, dpFieldExpr, enabled ? "true" : "false", null);
                return true;

            default:
                return false;
        }
    }

    private static bool TryParseBrushLiteral(string trimmed, Compilation compilation, out CachedValue cached)
    {
        cached = null!;
        if (trimmed.Length == 0) return false;

        if (trimmed[0] == '#')
        {
            if (!TryParseHexColor(trimmed, out var a, out var r, out var g, out var b))
                return false;
            var key = $"Brush:Hex:{a:X2}{r:X2}{g:X2}{b:X2}";
            var init = $"CreateFrozenBrush({a.ToString(CultureInfo.InvariantCulture)}, {r.ToString(CultureInfo.InvariantCulture)}, {g.ToString(CultureInfo.InvariantCulture)}, {b.ToString(CultureInfo.InvariantCulture)})";
            cached = new CachedValue(key, "global::System.Windows.Media.SolidColorBrush", init,
                NeedsFrozenBrushHelper: true, NeedsFrozenTextDecorationsHelper: false);
            return true;
        }

        var brushesType = compilation.GetTypeByMetadataName("System.Windows.Media.Brushes");
        var namedBrush = brushesType?.GetMembers().OfType<IPropertySymbol>()
            .FirstOrDefault(p => p.IsStatic && p.DeclaredAccessibility == Accessibility.Public &&
                string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (namedBrush is null)
            return false;

        cached = new CachedValue(
            "Brush:Named:" + namedBrush.Name,
            "global::System.Windows.Media.SolidColorBrush",
            "global::System.Windows.Media.Brushes." + namedBrush.Name,
            NeedsFrozenBrushHelper: false,
            NeedsFrozenTextDecorationsHelper: false);
        return true;
    }

    private static bool TryParseHexColor(string text, out byte a, out byte r, out byte g, out byte b)
    {
        a = 255; r = 0; g = 0; b = 0;
        var hex = text.Substring(1);
        if (hex.Length == 3)
        {
            if (!TryHexDigit(hex[0], out var hr) || !TryHexDigit(hex[1], out var hg) || !TryHexDigit(hex[2], out var hb))
                return false;
            r = (byte)(hr * 17);
            g = (byte)(hg * 17);
            b = (byte)(hb * 17);
            return true;
        }
        if (hex.Length == 4)
        {
            if (!TryHexDigit(hex[0], out var ha) || !TryHexDigit(hex[1], out var hr) ||
                !TryHexDigit(hex[2], out var hg) || !TryHexDigit(hex[3], out var hb))
                return false;
            a = (byte)(ha * 17);
            r = (byte)(hr * 17);
            g = (byte)(hg * 17);
            b = (byte)(hb * 17);
            return true;
        }
        if (hex.Length == 6)
        {
            return TryHexByte(hex, 0, out r) && TryHexByte(hex, 2, out g) && TryHexByte(hex, 4, out b);
        }
        if (hex.Length == 8)
        {
            return TryHexByte(hex, 0, out a) && TryHexByte(hex, 2, out r) && TryHexByte(hex, 4, out g) && TryHexByte(hex, 6, out b);
        }
        return false;
    }

    private static bool TryHexDigit(char c, out int value)
    {
        if (c >= '0' && c <= '9') { value = c - '0'; return true; }
        if (c >= 'a' && c <= 'f') { value = c - 'a' + 10; return true; }
        if (c >= 'A' && c <= 'F') { value = c - 'A' + 10; return true; }
        value = 0;
        return false;
    }

    private static bool TryHexByte(string hex, int offset, out byte value)
    {
        value = 0;
        if (!TryHexDigit(hex[offset], out var hi) || !TryHexDigit(hex[offset + 1], out var lo))
            return false;
        value = (byte)((hi << 4) | lo);
        return true;
    }

    private static bool TryParseFontWeightLiteral(string trimmed, Compilation compilation, out CachedValue cached)
    {
        cached = null!;
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericWeight) &&
            numericWeight >= 1 && numericWeight <= 999)
        {
            var weightStr = numericWeight.ToString(CultureInfo.InvariantCulture);
            cached = new CachedValue(
                "FontWeight:Num:" + weightStr,
                "global::System.Windows.FontWeight",
                "global::System.Windows.FontWeight.FromOpenTypeWeight(" + weightStr + ")",
                NeedsFrozenBrushHelper: false,
                NeedsFrozenTextDecorationsHelper: false);
            return true;
        }

        var fontWeightsType = compilation.GetTypeByMetadataName("System.Windows.FontWeights");
        var member = fontWeightsType?.GetMembers().OfType<IPropertySymbol>()
            .FirstOrDefault(p => p.IsStatic && p.DeclaredAccessibility == Accessibility.Public &&
                string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (member is null) return false;

        cached = new CachedValue(
            "FontWeight:Named:" + member.Name,
            "global::System.Windows.FontWeight",
            "global::System.Windows.FontWeights." + member.Name,
            NeedsFrozenBrushHelper: false,
            NeedsFrozenTextDecorationsHelper: false);
        return true;
    }

    private static bool TryParseFontStyleLiteral(string trimmed, Compilation compilation, out CachedValue cached)
    {
        cached = null!;
        var fontStylesType = compilation.GetTypeByMetadataName("System.Windows.FontStyles");
        var member = fontStylesType?.GetMembers().OfType<IPropertySymbol>()
            .FirstOrDefault(p => p.IsStatic && p.DeclaredAccessibility == Accessibility.Public &&
                string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (member is null) return false;

        cached = new CachedValue(
            "FontStyle:Named:" + member.Name,
            "global::System.Windows.FontStyle",
            "global::System.Windows.FontStyles." + member.Name,
            NeedsFrozenBrushHelper: false,
            NeedsFrozenTextDecorationsHelper: false);
        return true;
    }

    private static bool TryParseTextDecorationsLiteral(string trimmed, out CachedValue cached)
    {
        cached = null!;
        if (trimmed.Length == 0) return false;
        if (string.Equals(trimmed, "None", StringComparison.OrdinalIgnoreCase))
        {
            cached = new CachedValue(
                "TextDecorations:None",
                "global::System.Windows.TextDecorationCollection",
                "CreateFrozenTextDecorations()",
                NeedsFrozenBrushHelper: false,
                NeedsFrozenTextDecorationsHelper: true);
            return true;
        }

        var parts = trimmed.Split(',');
        var canonical = new List<string>(parts.Length);
        foreach (var rawPart in parts)
        {
            var token = rawPart.Trim().ToLowerInvariant() switch
            {
                "underline" => "Underline",
                "strikethrough" => "Strikethrough",
                "overline" => "OverLine",
                "baseline" => "Baseline",
                _ => null
            };
            if (token is null) return false;
            if (!canonical.Contains(token))
                canonical.Add(token);
        }
        if (canonical.Count == 0) return false;

        if (canonical.Count == 1)
        {
            cached = new CachedValue(
                "TextDecorations:" + canonical[0],
                "global::System.Windows.TextDecorationCollection",
                "global::System.Windows.TextDecorations." + canonical[0],
                NeedsFrozenBrushHelper: false,
                NeedsFrozenTextDecorationsHelper: false);
            return true;
        }

        var args = string.Join(", ", canonical.Select(c => "global::System.Windows.TextDecorations." + c));
        cached = new CachedValue(
            "TextDecorations:" + string.Join("+", canonical),
            "global::System.Windows.TextDecorationCollection",
            "CreateFrozenTextDecorations(" + args + ")",
            NeedsFrozenBrushHelper: false,
            NeedsFrozenTextDecorationsHelper: true);
        return true;
    }

    private static bool HasLocalValueForAny(XElement targetElement, HashSet<string> triggeredProperties)
    {
        foreach (var attr in targetElement.Attributes())
        {
            if (attr.IsNamespaceDeclaration) continue;
            if (triggeredProperties.Contains(AfterDot(attr.Name.LocalName)))
                return true;
        }
        foreach (var child in targetElement.Elements())
        {
            var local = child.Name.LocalName;
            var dot = local.LastIndexOf('.');
            if (dot > 0 && triggeredProperties.Contains(local.Substring(dot + 1)))
                return true;
        }
        return false;
    }

    private bool SharesTemplateDataContext(XElement element, XElement templateRoot)
    {
        for (var current = element; current is not null; current = current.Parent)
        {
            if (dataContextBoundaries.Contains(current))
                return false;
            if (current == templateRoot)
                break;
        }
        return true;
    }

    private static XElement? FindEnclosingDataTemplateRoot(XElement element)
    {
        var current = element;
        while (current.Parent is { } parent)
        {
            if (parent.Name == Presentation + "DataTemplate" || parent.Name == Presentation + "HierarchicalDataTemplate")
                return current;
            if (parent.Name == Presentation + "ControlTemplate" || parent.Name == Presentation + "Style")
                return null;
            current = parent;
        }
        return null;
    }

    private static INamedTypeSymbol? FindDependencyPropertyOwner(INamedTypeSymbol startingType, string propertyName)
    {
        var fieldName = propertyName + "Property";
        for (var current = startingType; current is not null; current = current.BaseType)
        {
            var field = current.GetMembers(fieldName).OfType<IFieldSymbol>().FirstOrDefault(f =>
                f.IsStatic && f.DeclaredAccessibility == Accessibility.Public &&
                f.Type.ToDisplayString() == "System.Windows.DependencyProperty");
            if (field is not null)
                return current;
        }
        return null;
    }

    private static bool InheritsFrom(INamedTypeSymbol type, string fullName)
    {
        for (var current = type; current is not null; current = current.BaseType)
            if (current.ToDisplayString() == fullName) return true;
        return false;
    }

    private static bool Implements(ITypeSymbol type, INamedTypeSymbol iface) =>
        SymbolEqualityComparer.Default.Equals(type, iface) ||
        type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, iface));

    private static bool HasTypeConverterAttribute(ITypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
            if (current.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.ComponentModel.TypeConverterAttribute"))
                return true;
        return false;
    }

    private static bool IsObsoleteError(ISymbol member) =>
        member.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute" &&
            a.ConstructorArguments.Length == 2 && a.ConstructorArguments[1].Value is true);

    private static string AfterDot(string name) => name.Substring(name.LastIndexOf('.') + 1);

    private static (int Line, int Column) Position(XObject value)
    {
        var info = (IXmlLineInfo)value;
        return info.HasLineInfo() ? (info.LineNumber, info.LinePosition) : (1, 1);
    }
}
