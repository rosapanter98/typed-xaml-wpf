using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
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

/// <summary>Compiles eligible literal-setter DataTriggers and MultiDataTriggers in typed DataTemplates.</summary>
internal sealed class WpfNativeDirectDataTriggers
{
    private static readonly XNamespace Xaml = WpfXmlNamespaces.Xaml;
    private static readonly XNamespace Presentation = WpfXmlNamespaces.Presentation;

    private readonly IReadOnlyDictionary<(int Line, int Column), XElement> elementsByLocation;
    private readonly HashSet<XElement>? dataContextBoundaries;
    private readonly HashSet<XElement> claimedElements = new();
    private readonly HashSet<XamlPropertyElement> claimedTriggers = new();
    private readonly List<Entry> entries = new();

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

    private sealed record Test(TriggerCondition Condition, XAttribute BindingAttribute, IPropertySymbol Property);

    private sealed record TriggerSpec(XElement Element, ImmutableArray<Test> Conditions);

    private sealed record Target(XElement Element, INamedTypeSymbol Type, INamedTypeSymbol RowType);

    private sealed record Entry(Target Source, string? SourceName, ImmutableArray<TriggerSpec> Triggers)
    {
        // A style can move to a control that already hosts a template trigger.
        internal string Scope => SourceName is null ? "Style" : "";
    }

    private readonly Dictionary<(XElement Template, string Name), Target?> namedTargets = new();
    private readonly List<(XAttribute BindingAttribute, IPropertySymbol Property, ImmutableArray<string> TargetProperties)> directBindings = new();

    internal bool HasEntries => entries.Count > 0;
    internal int TotalBindingCount => directBindings.Count;

    internal IEnumerable<(XAttribute BindingAttribute, IPropertySymbol Property, ImmutableArray<string> TargetProperties)> DirectTriggers =>
        directBindings;

    internal static string ClassName(string identity) => "__WXSG_DirectTriggers_" + identity;

    internal WpfNativeDirectDataTriggers(IReadOnlyDictionary<(int Line, int Column), XElement> elementsByLocation,
        HashSet<XElement>? dataContextBoundaries)
    {
        this.elementsByLocation = elementsByLocation;
        this.dataContextBoundaries = dataContextBoundaries;
    }

    internal bool IsClaimedTriggers(XamlPropertyElement property) => claimedTriggers.Contains(property);

    internal void TryCollect(
        XamlObjectNode hostNode,
        INamedTypeSymbol? hostType,
        XamlPropertyElement styleProperty,
        BindingContext context)
    {
        if (hostType is null || context.DataType is not { TypeKind: not TypeKind.Error } rowType)
            return;
        if (styleProperty.Condition is not null || styleProperty.ObjectValues.Length != 1)
            return;
        if (!WpfNativeMarkupRewriter.IsInlineStyleProperty(styleProperty.PropertyName, styleProperty.XmlNamespace,
                hostNode.XmlNamespace, hostType, context))
            return;
        if (!InheritsFrom(hostType, "System.Windows.FrameworkElement"))
            return;
        if (!elementsByLocation.TryGetValue((hostNode.Line, hostNode.Column), out var targetElement) ||
            targetElement.Parent is null || claimedElements.Contains(targetElement))
            return;

        var templateRoot = FindEnclosingDataTemplateRoot(targetElement);
        if (templateRoot is null || !SharesTemplateDataContext(targetElement, templateRoot))
            return;

        var styleNode = styleProperty.ObjectValues[0];
        if (styleNode.Condition is not null || styleNode.Key is not null || styleNode.FactoryMethod is not null ||
            !styleNode.ConstructorArguments.IsDefaultOrEmpty ||
            styleNode.XmlNamespace != WpfXmlNamespaces.Presentation || styleNode.XmlTypeName != "Style")
            return;
        if (!elementsByLocation.TryGetValue((styleNode.Line, styleNode.Column), out var styleElement) ||
            styleElement.Parent is not { } stylePropertyElement ||
            stylePropertyElement.Parent != targetElement)
            return;

        // Only allow TargetType (and optional matching x:DataType / tx:DataType) on the inline Style.
        // Reject BasedOn, x:Key, x:Shared, or any other Style attribute.
        foreach (var attr in styleElement.Attributes())
        {
            if (attr.IsNamespaceDeclaration) continue;
            if (attr.Name == "TargetType") continue;
            if (attr.Name == Xaml + "DataType" || WpfNativeTypeScopeEnricher.IsDataType(attr.Name)) continue;
            return;
        }

        var styleContext = context.WithXmlNamespaces(styleProperty.XmlNamespaces).WithXmlNamespaces(styleNode.XmlNamespaces);
        if (!string.IsNullOrWhiteSpace(styleNode.DataType))
        {
            if (TypeResolver.ResolveTypeToken(styleNode.DataType!, styleContext) is not INamedTypeSymbol styleDataType ||
                !SymbolEqualityComparer.Default.Equals(styleDataType, rowType))
                return;
        }

        if (WpfKnownTypeResolver.TryResolve("System.Windows", "Style", context.Compilation, out var styleSymbol) &&
            styleSymbol is not null &&
            styleNode.PropertyAssignments.Any(a => a.PropertyName is "TargetType" or "Style.TargetType"))
        {
            var resolvedTarget = WpfNativeMarkupRewriter.ResolveTargetType(styleNode, styleSymbol, styleContext,
                "System.Windows", "Style", null);
            if (resolvedTarget is null || !TypeMemberFinder.IsSameOrDerivedFrom(hostType, resolvedTarget))
                return;
        }

        XamlPropertyElement? triggersProperty = null;
        var baseSetterNodes = new List<XamlObjectNode>(styleNode.ChildObjects);
        foreach (var prop in styleNode.PropertyElements)
        {
            if (prop.Condition is not null) return;
            var propLocal = AfterDot(prop.PropertyName);
            if (propLocal == "Triggers" && prop.XmlNamespace == WpfXmlNamespaces.Presentation)
            {
                if (triggersProperty is not null) return;
                triggersProperty = prop;
            }
            else if (propLocal == "Setters" && prop.XmlNamespace == WpfXmlNamespaces.Presentation)
            {
                baseSetterNodes.AddRange(prop.ObjectValues);
            }
            else
            {
                // Reject Style.Resources, Style.BasedOn, or any other property element.
                return;
            }
        }

        if (triggersProperty is null || triggersProperty.ObjectValues.Length == 0 || triggersProperty.ObjectValues.Length > 30)
            return;

        var xmlTriggersElements = styleElement.Elements(Presentation + "Style.Triggers").ToArray();
        if (xmlTriggersElements.Length != 1)
            return;
        var triggersElement = xmlTriggersElements[0];

        // Validate all base Style setters target supported literal properties (no DynamicResource, EventSetter, etc.).
        foreach (var setterNode in baseSetterNodes)
        {
            if (!TryParseSetter(setterNode, hostType, styleContext, out _))
                return;
        }

        TryCollectGroup(triggersProperty, triggersElement, rowType, styleContext,
            templateRoot, new Target(targetElement, hostType, rowType));
    }

    // Use the visitor's actual scope and symbol, not a name search through nested templates or resources.
    internal void ObserveTarget(XamlObjectNode node, INamedTypeSymbol? type, BindingContext context)
    {
        if (node.Name is not { Length: > 0 } name || type is null ||
            type.TypeKind == TypeKind.Error || context.DataType is not { TypeKind: not TypeKind.Error } row ||
            node.Condition is not null || node.FactoryMethod is not null || !node.ConstructorArguments.IsDefaultOrEmpty ||
            !InheritsFrom(type, "System.Windows.FrameworkElement") ||
            !elementsByLocation.TryGetValue((node.Line, node.Column), out var element) ||
            FindEnclosingDataTemplateRoot(element) is not { Parent: { } template } root ||
            !SharesTemplateDataContext(element, root))
            return;

        var key = (template, name);
        namedTargets[key] = namedTargets.ContainsKey(key) ? null : new Target(element, type, row);
    }

    internal void TryCollectTemplate(XamlObjectNode template, XamlPropertyElement property, BindingContext context)
    {
        if (template.Condition is not null || property.Condition is not null ||
            context.DataType is not { TypeKind: not TypeKind.Error } rowType ||
            !elementsByLocation.TryGetValue((template.Line, template.Column), out var element) ||
            element.Name != Presentation + "DataTemplate" && element.Name != Presentation + "HierarchicalDataTemplate")
            return;

        var collections = element.Elements().Where(e => e.Name == Presentation + "DataTemplate.Triggers" ||
            e.Name == Presentation + "HierarchicalDataTemplate.Triggers").ToArray();
        if (collections.Length == 1)
            TryCollectGroup(property, collections[0], rowType, context, element, null);
    }

    // The compiler evaluates the data conditions. WPF property triggers keep the original
    // setters at their proper precedence, including after a user clears a local binding.
    // A named template needs only one source and one row listener for the entire collection.
    private void TryCollectGroup(XamlPropertyElement property, XElement collection, INamedTypeSymbol rowType,
        BindingContext context, XElement template, Target? inline)
    {
        if (property.ObjectValues.Length is < 1 or > 30 ||
            collection.Attributes().Any(a => !a.IsNamespaceDeclaration) ||
            collection.Elements().Count() != property.ObjectValues.Length)
            return;

        var targets = new Dictionary<Target, HashSet<string>>();
        var triggers = ImmutableArray.CreateBuilder<TriggerSpec>(property.ObjectValues.Length);
        var bindings = new List<(XAttribute, IPropertySymbol, ImmutableArray<string>)>();
        var triggerContext = context.WithXmlNamespaces(property.XmlNamespaces);
        Target? source = inline;
        string? sourceName = null;
        foreach (var node in property.ObjectValues)
        {
            var scope = triggerContext.WithXmlNamespaces(node.XmlNamespaces);
            if (!TryParseTrigger(node, rowType, scope, out var conditions, out var setters) ||
                !elementsByLocation.TryGetValue((node.Line, node.Column), out var trigger) || trigger.Parent != collection)
                return;

            var names = ImmutableArray.CreateBuilder<string>();
            foreach (var setter in setters)
            {
                var target = inline;
                if (target is null)
                {
                    if (!elementsByLocation.TryGetValue((setter.Line, setter.Column), out var element) ||
                        (string?)element.Attribute("TargetName") is not { Length: > 0 } name ||
                        !namedTargets.TryGetValue((template, name), out target) || target is null ||
                        !SymbolEqualityComparer.Default.Equals(target.RowType, rowType))
                        return;
                    if (source is null && !claimedElements.Contains(target.Element))
                    {
                        source = target;
                        sourceName = name;
                    }
                }
                if (!TryParseSetter(setter, target.Type, scope, out var member, named: inline is null))
                    return;
                if (!targets.TryGetValue(target, out var props))
                    targets.Add(target, props = new(StringComparer.Ordinal));
                props.Add(member);
                if (!names.Contains(member))
                    names.Add(member);
            }
            triggers.Add(new TriggerSpec(trigger, conditions));
            var properties = names.ToImmutable();
            foreach (var test in conditions)
                bindings.Add((test.BindingAttribute, test.Property, properties));
        }

        if (source is null || targets.Any(pair => HasLocalValueForAny(pair.Key.Element, pair.Value, named: inline is null) ||
                inline is not null && HasEnclosingTemplateTriggers(template, pair.Key.Element, pair.Value)))
            return;
        entries.Add(new Entry(source, sourceName, triggers.MoveToImmutable()));
        claimedElements.Add(source.Element);
        directBindings.AddRange(bindings);
        claimedTriggers.Add(property);
    }

    internal void Apply(XElement root, string localPrefix, string identity)
    {
        if (entries.Count == 0) return;
        var attachNs = root.GetNamespaceOfPrefix(localPrefix);
        if (attachNs is null) return;

        var owner = ClassName(identity);
        for (var slot = 0; slot < entries.Count; slot++)
        {
            var entry = entries[slot];
            var slotText = slot.ToString(CultureInfo.InvariantCulture);
            var property = localPrefix + ":" + owner + "." + entry.Scope;
            var collection = entry.Triggers[0].Element.Parent!;
            if (entry.SourceName is null)
            {
                // Installing and removing the style must install and remove the
                // listener too. Keep implicit setters together for WPF's parser.
                var style = collection.Parent!;
                var setters = style.Element(Presentation + "Style.Setters") ?? style;
                var slotSetter = new XElement(Presentation + "Setter",
                    new XAttribute("Property", property + "Slot"), new XAttribute("Value", slotText));
                if (setters.Elements(Presentation + "Setter").LastOrDefault() is { } last)
                    last.AddAfterSelf(slotSetter);
                else
                    setters.AddFirst(slotSetter);
            }
            else
                entry.Source.Element.SetAttributeValue(attachNs + (owner + ".Slot"), slotText);
            for (var index = 0; index < entry.Triggers.Length; index++)
            {
                var trigger = entry.Triggers[index].Element;
                var setters = trigger.Element(Presentation + (trigger.Name.LocalName + ".Setters"));
                if (setters is not null)
                    setters.Name = Presentation + "Trigger.Setters";
                trigger.Element(Presentation + "MultiDataTrigger.Conditions")?.Remove();
                trigger.Attributes().Where(a => !a.IsNamespaceDeclaration).Remove();
                trigger.Name = Presentation + "Trigger";
                trigger.SetAttributeValue("SourceName", entry.SourceName);
                trigger.SetAttributeValue("Property", property + "Match" + index.ToString(CultureInfo.InvariantCulture));
                trigger.SetAttributeValue("Value", "True");
            }

            // FrameworkElement suppresses DataContextChanged for DisconnectedSource. A property
            // trigger observes that transition without a BindingExpression or a global
            // descriptor subscription. Named collections observe the presenter, not the child.
            var setter = new XElement(Presentation + "Setter",
                new XAttribute("Property", property + "Disconnected"),
                new XAttribute("Value", "True"));
            setter.SetAttributeValue("TargetName", entry.SourceName);
            collection.Add(new XElement(Presentation + "Trigger",
                collection.GetDefaultNamespace() == Presentation ? null : new XAttribute("xmlns", Presentation.NamespaceName),
                collection.GetNamespaceOfPrefix("x") == Xaml ? null : new XAttribute(XNamespace.Xmlns + "x", Xaml.NamespaceName),
                new XAttribute("Property", "FrameworkElement.DataContext"),
                new XAttribute("Value", "{x:Static BindingOperations.DisconnectedSource}"), setter));
        }
    }

    internal string Emit(XamlDocumentModel document, string identity)
    {
        if (entries.Count == 0 || string.IsNullOrWhiteSpace(document.ClassName))
            return string.Empty;

        var className = ClassName(identity);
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

        // Each source kind has independent attached properties. All slots of
        // that kind share the same properties and the same runtime implementation.
        var scopes = entries.GroupBy(entry => entry.Scope).ToArray();
        foreach (var scope in scopes)
            EmitScope(sb, indent, className, scope.Key, scope.Max(entry => entry.Triggers.Length));

        var plans = entries.Select(entry => new ConditionPlan(entry)).ToArray();
        EmitChangeTracking(sb, indent, plans);
        EmitApplySlot(sb, indent, plans);

        // The trigger helper can also be compiled independently under C# 7.3.
        EmitRuntimeClasses(sb, indent, scopes.Length == 1
            ? scopes[0].Key + "StateProperty"
            : "named ? StateProperty : StyleStateProperty");

        sb.Append(indent).AppendLine("}");
        if (hasNamespace)
            sb.AppendLine("}");
        sb.AppendLine("#nullable restore");
        return sb.ToString();
    }

    private static void EmitScope(StringBuilder sb, string indent, string owner, string scope, int count)
    {
        var named = scope.Length == 0 ? "true" : "false";
        var pad = indent + "    ";
        sb.AppendLine($$"""
            {{pad}}public static readonly global::System.Windows.DependencyProperty {{scope}}SlotProperty =
            {{pad}}    global::System.Windows.DependencyProperty.RegisterAttached("{{scope}}Slot", typeof(int), typeof({{owner}}),
            {{pad}}        new global::System.Windows.PropertyMetadata(-1, On{{scope}}SlotChanged));
            {{pad}}public static int Get{{scope}}Slot(global::System.Windows.DependencyObject obj) => (int)obj.GetValue({{scope}}SlotProperty);
            {{pad}}public static void Set{{scope}}Slot(global::System.Windows.DependencyObject obj, int value) => obj.SetValue({{scope}}SlotProperty, value);

            {{pad}}private static readonly global::System.Windows.DependencyProperty {{scope}}StateProperty =
            {{pad}}    global::System.Windows.DependencyProperty.RegisterAttached("{{scope}}State", typeof(TriggerState), typeof({{owner}}));

            {{pad}}public static readonly global::System.Windows.DependencyProperty {{scope}}DisconnectedProperty =
            {{pad}}    global::System.Windows.DependencyProperty.RegisterAttached("{{scope}}Disconnected", typeof(bool), typeof({{owner}}),
            {{pad}}        new global::System.Windows.PropertyMetadata(false, On{{scope}}Disconnected));
            {{pad}}public static bool Get{{scope}}Disconnected(global::System.Windows.DependencyObject obj) => (bool)obj.GetValue({{scope}}DisconnectedProperty);
            {{pad}}public static void Set{{scope}}Disconnected(global::System.Windows.DependencyObject obj, bool value) => obj.SetValue({{scope}}DisconnectedProperty, value);
            {{pad}}private static void On{{scope}}Disconnected(global::System.Windows.DependencyObject obj, global::System.Windows.DependencyPropertyChangedEventArgs args)
            {{pad}}{
            {{pad}}    if ((bool)args.NewValue && obj.GetValue({{scope}}StateProperty) is TriggerState state) state.SuspendRow();
            {{pad}}}
            """);
        for (var i = 0; i < count; i++)
        {
            var name = scope + "Match" + i.ToString(CultureInfo.InvariantCulture);
            sb.AppendLine($$"""
                {{pad}}public static readonly global::System.Windows.DependencyProperty {{name}}Property =
                {{pad}}    global::System.Windows.DependencyProperty.RegisterAttached("{{name}}", typeof(bool), typeof({{owner}}), new global::System.Windows.PropertyMetadata(false));
                {{pad}}public static bool Get{{name}}(global::System.Windows.DependencyObject obj) => (bool)obj.GetValue({{name}}Property);
                {{pad}}public static void Set{{name}}(global::System.Windows.DependencyObject obj, bool value) => obj.SetValue({{name}}Property, value);
                """);
        }

        // A detached presenter may replace its template or style without Unloaded.
        sb.AppendLine($$"""
            {{pad}}private static void On{{scope}}SlotChanged(global::System.Windows.DependencyObject d, global::System.Windows.DependencyPropertyChangedEventArgs e)
            {{pad}}{
            {{pad}}    if (!(d is global::System.Windows.FrameworkElement element)) return;
            {{pad}}    if (element.GetValue({{scope}}StateProperty) is TriggerState old)
            {{pad}}    {
            {{pad}}        element.ClearValue({{scope}}StateProperty);
            {{pad}}        old.Retire();
            """);
        for (var i = 0; i < count; i++)
            sb.Append(pad).Append("        element.ClearValue(").Append(scope).Append("Match")
                .Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine("Property);");
        sb.AppendLine($$"""
            {{pad}}    }
            {{pad}}    int slot = (int)e.NewValue;
            {{pad}}    if (slot < 0) return;
            {{pad}}    var state = new TriggerState(element, slot, {{named}});
            {{pad}}    element.SetValue({{scope}}StateProperty, state);
            {{pad}}    state.Connect();
            {{pad}}}

            """);
    }

    // The same getter can participate in several triggers and comparisons. Listen for
    // its name once, then read each distinct CLR getter once per invalidation. A simple
    // one-property slot has no partial updates, so its results can live in locals.
    private sealed class ConditionPlan
    {
        internal IGrouping<string, TriggerCondition>[] Signals { get; }
        internal Dictionary<TriggerCondition, string> Results { get; } = new();
        internal bool Incremental => Signals.Length > 1;

        internal ConditionPlan(Entry entry)
        {
            var tests = entry.Triggers.SelectMany(trigger => trigger.Conditions)
                .Select(test => test.Condition).Distinct().ToArray();
            Signals = tests.GroupBy(test => test.PropertyName, StringComparer.OrdinalIgnoreCase).ToArray();
            for (var i = 0; i < tests.Length; i++)
                Results.Add(tests[i], (Incremental ? "values.C" : "m") + i.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static void EmitChangeTracking(StringBuilder sb, string indent, ConditionPlan[] plans)
    {
        // Slots reuse the same field indices. State belongs to a single target element.
        var maxProperties = plans.Max(plan => plan.Signals.Length);
        sb.Append(indent).AppendLine("    private struct Changes");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        internal bool All;");
        if (maxProperties > 1)
            for (var p = 0; p < maxProperties; p++)
                sb.Append(indent).Append("        internal bool P").Append(p.ToString(CultureInfo.InvariantCulture)).AppendLine(";");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("    private struct ConditionValues");
        sb.Append(indent).AppendLine("    {");
        var cacheCount = plans.Select(plan => plan.Incremental ? plan.Results.Count : 0).Max();
        for (var c = 0; c < cacheCount; c++)
            sb.Append(indent).Append("        internal bool C").Append(c.ToString(CultureInfo.InvariantCulture)).AppendLine(";");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();

        sb.Append(indent).AppendLine("    private static bool RecordChange(int slot, string name, ref Changes changes)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        if (changes.All) return true;");
        sb.Append(indent).AppendLine("        if (string.IsNullOrEmpty(name)) { changes.All = true; return true; }");
        sb.Append(indent).AppendLine("        switch (slot)");
        sb.Append(indent).AppendLine("        {");
        for (var i = 0; i < plans.Length; i++)
        {
            var signals = plans[i].Signals;
            sb.Append(indent).Append("            case ").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(":");
            for (var p = 0; p < signals.Length; p++)
            {
                sb.Append(indent).Append(signals.Length == 1 ? "                return " : "                if (")
                    .Append("string.Equals(name, ").Append(CodeGenUtilities.EscapeStringLiteral(signals[p].Key))
                    .Append(", global::System.StringComparison.OrdinalIgnoreCase)");
                if (signals.Length == 1)
                    sb.AppendLine(";");
                else
                    sb.Append(") { changes.P").Append(p.ToString(CultureInfo.InvariantCulture)).AppendLine(" = true; return true; }");
            }
            if (signals.Length > 1)
                sb.Append(indent).AppendLine("                return false;");
        }
        sb.Append(indent).AppendLine("            default:");
        sb.Append(indent).AppendLine("                return false;");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();
    }

    private void EmitApplySlot(StringBuilder sb, string indent, ConditionPlan[] plans)
    {
        sb.Append(indent).AppendLine("    private static void ApplySlot(int slot, global::System.Windows.FrameworkElement element, object rowObj, Changes dirty, ref ConditionValues values, ref int lastMask, ref bool invalidated)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        switch (slot)");
        sb.Append(indent).AppendLine("        {");
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var rowTypeName = entry.Source.RowType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var plan = plans[i];
            sb.Append(indent).Append("            case ").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(":");
            sb.Append(indent).AppendLine("            {");
            if (!plan.Incremental)
                for (var m = 0; m < plan.Results.Count; m++)
                    sb.Append(indent).Append("                bool m").Append(m.ToString(CultureInfo.InvariantCulture)).AppendLine(" = false;");
            sb.Append(indent).Append("                if (rowObj is ").Append(rowTypeName).AppendLine(" row)");
            sb.Append(indent).AppendLine("                {");
            for (var p = 0; p < plan.Signals.Length; p++)
                EmitReads(sb, indent + "                    ", plan, p);
            sb.Append(indent).AppendLine("                }");
            if (plan.Incremental)
                sb.Append(indent).AppendLine("                else values = default;");
            sb.Append(indent).Append("                int mask = ");
            for (var t = 0; t < entry.Triggers.Length; t++)
            {
                if (t > 0) sb.Append(" | ");
                sb.Append("(").Append(string.Join(" && ", entry.Triggers[t].Conditions.Select(test => plan.Results[test.Condition]))).Append(" ? ")
                    .Append((1 << t).ToString(CultureInfo.InvariantCulture)).Append(" : 0)");
            }
            sb.AppendLine(";");
            sb.Append(indent).AppendLine("                int changes = mask ^ lastMask;");
            sb.Append(indent).AppendLine("                if (invalidated || changes == 0) return;");

            for (var t = 0; t < entry.Triggers.Length; t++)
            {
                var index = t.ToString(CultureInfo.InvariantCulture);
                var bit = (1 << t).ToString(CultureInfo.InvariantCulture);
                sb.Append(indent).Append("                if ((changes & ").Append(bit).AppendLine(") != 0)");
                sb.Append(indent).AppendLine("                {");
                sb.Append(indent).Append("                    lastMask ^= ").Append(bit).AppendLine(";");
                sb.Append(indent).Append("                    element.SetValue(").Append(entry.Scope).Append("Match").Append(index)
                    .Append("Property, (mask & ").Append(bit).AppendLine(") != 0 ? BoxedTrue : BoxedFalse);");
                if (t + 1 < entry.Triggers.Length)
                    sb.Append(indent).AppendLine("                    if (invalidated) return;");
                sb.Append(indent).AppendLine("                }");
            }
            sb.Append(indent).AppendLine("                break;");
            sb.Append(indent).AppendLine("            }");
        }
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();
    }

    private static void EmitReads(StringBuilder sb, string indent, ConditionPlan plan, int signal)
    {
        if (plan.Incremental)
        {
            sb.Append(indent).Append("if (dirty.All || dirty.P")
                .Append(signal.ToString(CultureInfo.InvariantCulture)).AppendLine(")");
            sb.Append(indent).AppendLine("{");
        }
        var pad = plan.Incremental ? indent + "    " : indent;
        // WPF listens case-insensitively, but C# can expose two distinct getters.
        foreach (var group in plan.Signals[signal].GroupBy(test => test.PropertyName, StringComparer.Ordinal))
        {
            sb.Append(pad).AppendLine("try");
            sb.Append(pad).AppendLine("{");
            sb.Append(pad).Append("    var value = row.").Append(CodeGenUtilities.EscapeIdentifier(group.Key)).AppendLine(";");
            foreach (var test in group)
                sb.Append(pad).Append("    ").Append(plan.Results[test]).Append(" = ").Append(EmitCondition(test)).AppendLine(";");
            sb.Append(pad).AppendLine("}");
            // A failed getter unsets only its own comparisons. New locals start false.
            sb.Append(pad).Append("catch (global::System.Exception error) when (CanRecover(error)) {");
            if (plan.Incremental)
                foreach (var test in group)
                    sb.Append(" ").Append(plan.Results[test]).Append(" = false;");
            sb.AppendLine(" }");
        }
        if (plan.Incremental)
            sb.Append(indent).AppendLine("}");
    }

    private static void EmitRuntimeClasses(StringBuilder sb, string indent, string stateProperty)
    {
        sb.Append(indent).AppendLine("    private static readonly object BoxedTrue = true;");
        sb.Append(indent).AppendLine("    private static readonly object BoxedFalse = false;");
        sb.AppendLine();
        sb.Append(indent).AppendLine("    private static bool CanRecover(global::System.Exception error)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        return !(error is global::System.OutOfMemoryException || error is global::System.StackOverflowException ||");
        sb.Append(indent).AppendLine("            error is global::System.AccessViolationException || error is global::System.OperationCanceledException);");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine(WpfPropertyLinkEmitter.Emit(indent + "    ", "TriggerState"));
        sb.AppendLine();
        sb.Append(indent).AppendLine("    private sealed class TriggerState");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        private readonly global::System.Windows.FrameworkElement element;");
        sb.Append(indent).AppendLine("        private readonly int slot;");
        sb.Append(indent).AppendLine("        private readonly bool named;");
        sb.Append(indent).AppendLine("        private readonly global::System.Windows.DependencyPropertyChangedEventHandler contextChanged;");
        sb.Append(indent).AppendLine("        private global::System.Windows.FrameworkElement contextOwner;");
        sb.Append(indent).AppendLine("        private bool connected;");
        sb.Append(indent).AppendLine("        private volatile global::System.ComponentModel.INotifyPropertyChanged source;");
        sb.Append(indent).AppendLine("        private PropertyLink listener;");
        sb.Append(indent).AppendLine("        private object currentRow;");
        sb.Append(indent).AppendLine("        private int lastMask;");
        sb.Append(indent).AppendLine("        private bool refreshing;");
        sb.Append(indent).AppendLine("        private bool invalidated;");
        sb.Append(indent).AppendLine("        private ConditionValues values;");
        sb.Append(indent).AppendLine("        private volatile int rowGeneration;");
        sb.Append(indent).AppendLine("        private int queuedGeneration;");
        sb.Append(indent).AppendLine("        private Changes queued;");
        sb.Append(indent).AppendLine("        private bool pending;");
        sb.Append(indent).AppendLine("        private global::System.Action flushCallback;");
        sb.Append(indent).AppendLine("        private global::System.EventHandler abortCallback;");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        internal TriggerState(global::System.Windows.FrameworkElement element, int slot, bool named)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            this.element = element;");
        sb.Append(indent).AppendLine("            this.slot = slot;");
        sb.Append(indent).AppendLine("            this.named = named;");
        sb.Append(indent).AppendLine("            contextChanged = OnDataContextChanged;");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        // The presenter owns a template trigger. Its first named target may override
        // DataContext or unload independently, e.g. when another tab is selected.
        sb.Append(indent).AppendLine("        internal void Connect()");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).Append("            if (!global::System.Object.ReferenceEquals(this, element.GetValue(").Append(stateProperty).AppendLine("))) return;");
        sb.Append(indent).AppendLine("            var owner = named ? element.TemplatedParent as global::System.Windows.FrameworkElement ?? element : element;");
        sb.Append(indent).AppendLine("            if (!global::System.Object.ReferenceEquals(owner, contextOwner))");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                Retire();");
        sb.Append(indent).AppendLine("                contextOwner = owner;");
        sb.Append(indent).AppendLine("                owner.Loaded += OnLoaded;");
        sb.Append(indent).AppendLine("                owner.Unloaded += OnUnloaded;");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("            if (connected) return;");
        sb.Append(indent).AppendLine("            connected = true;");
        sb.Append(indent).AppendLine("            owner.DataContextChanged += contextChanged;");
        sb.Append(indent).AppendLine("            BindRow(owner.DataContext);");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void OnDataContextChanged(object sender, global::System.Windows.DependencyPropertyChangedEventArgs e)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            if (connected && global::System.Object.ReferenceEquals(sender, contextOwner)) BindRow(contextOwner.DataContext);");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        internal void SuspendRow()");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            invalidated = true;");
        sb.Append(indent).AppendLine("            currentRow = global::System.Windows.Data.BindingOperations.DisconnectedSource;");
        sb.Append(indent).AppendLine("            DetachSource();");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void BindRow(object row)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            if (global::System.Object.ReferenceEquals(row, global::System.Windows.Data.BindingOperations.DisconnectedSource))");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                SuspendRow();");
        sb.Append(indent).AppendLine("                return;");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("            currentRow = row;");
        sb.Append(indent).AppendLine("            Refresh(new Changes { All = true });");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void SyncSource()");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            var notifier = currentRow as global::System.ComponentModel.INotifyPropertyChanged;");
        sb.Append(indent).AppendLine("            if (global::System.Object.ReferenceEquals(source, notifier)) return;");
        sb.Append(indent).AppendLine("            DetachSource();");
        sb.Append(indent).AppendLine("            if (invalidated || notifier == null) return;");
        sb.Append(indent).AppendLine("            source = notifier;");
        sb.Append(indent).AppendLine("            if (listener == null)");
        sb.Append(indent).AppendLine("                listener = new PropertyLink(new global::System.WeakReference<TriggerState>(this));");
        sb.Append(indent).AppendLine("            listener.Attach(notifier);");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void DetachSource()");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            source = null;");
        sb.Append(indent).AppendLine("            unchecked { rowGeneration++; }");
        sb.Append(indent).AppendLine("            listener?.Detach();");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void OnLoaded(object sender, global::System.Windows.RoutedEventArgs args)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            Connect();");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        internal void Retire()");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            if (contextOwner == null) return;");
        sb.Append(indent).AppendLine("            contextOwner.Loaded -= OnLoaded;");
        sb.Append(indent).AppendLine("            contextOwner.Unloaded -= OnUnloaded;");
        sb.Append(indent).AppendLine("            Disconnect();");
        sb.Append(indent).AppendLine("            contextOwner = null;");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void OnUnloaded(object sender, global::System.Windows.RoutedEventArgs args)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            if (global::System.Object.ReferenceEquals(sender, contextOwner)) Disconnect();");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void Disconnect()");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            if (!connected) return;");
        sb.Append(indent).AppendLine("            connected = false;");
        sb.Append(indent).AppendLine("            contextOwner.DataContextChanged -= contextChanged;");
        sb.Append(indent).AppendLine("            invalidated = true;");
        sb.Append(indent).AppendLine("            currentRow = null;");
        sb.Append(indent).AppendLine("            DetachSource();");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        internal void OnSourcePropertyChanged(object sender, global::System.ComponentModel.PropertyChangedEventArgs args)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            var generation = rowGeneration;");
        sb.Append(indent).AppendLine("            if (sender == null || !global::System.Object.ReferenceEquals(sender, source)) return;");
        sb.Append(indent).AppendLine("            var name = args?.PropertyName;");
        sb.Append(indent).AppendLine("            if (element.Dispatcher.CheckAccess())");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                Changes changes = default;");
        sb.Append(indent).AppendLine("                if (RecordChange(slot, name, ref changes)) Refresh(changes);");
        sb.Append(indent).AppendLine("                return;");
        sb.Append(indent).AppendLine("            }");
        // Queue only properties that changed in this row's current subscription. A single
        // dispatch can service a newly attached row but may never replay the old flags.
        sb.Append(indent).AppendLine("            lock (listener)");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                if (generation != rowGeneration) return;");
        sb.Append(indent).AppendLine("                if (generation != queuedGeneration) queued = default;");
        sb.Append(indent).AppendLine("                if (!RecordChange(slot, name, ref queued)) return;");
        sb.Append(indent).AppendLine("                queuedGeneration = generation;");
        sb.Append(indent).AppendLine("                if (pending) return;");
        sb.Append(indent).AppendLine("                pending = true;");
        sb.Append(indent).AppendLine("            }");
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
        sb.Append(indent).AppendLine("                OnAborted(null, null);");
        sb.Append(indent).AppendLine("                throw;");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("            op.Aborted += ab;");
        sb.Append(indent).AppendLine("            if (op.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)");
        sb.Append(indent).AppendLine("                OnAborted(null, null);");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void OnFlush()");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            Changes changes;");
        sb.Append(indent).AppendLine("            lock (listener)");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                pending = false;");
        sb.Append(indent).AppendLine("                changes = queued;");
        sb.Append(indent).AppendLine("                queued = default;");
        sb.Append(indent).AppendLine("                if (rowGeneration != queuedGeneration) return;");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("            Refresh(changes);");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        private void OnAborted(object sender, global::System.EventArgs e)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            lock (listener) { pending = false; queued = default; }");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        // An event accessor, getter or setter can change the row. Finish the current
        // subscription operation before binding again, then evaluate only the latest row.
        sb.Append(indent).AppendLine("        private void Refresh(Changes changes)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            if (!connected) return;");
        sb.Append(indent).AppendLine("            if (refreshing) { invalidated = true; return; }");
        sb.Append(indent).AppendLine("            refreshing = true;");
        sb.Append(indent).AppendLine("            try");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                do");
        sb.Append(indent).AppendLine("                {");
        sb.Append(indent).AppendLine("                    if (global::System.Object.ReferenceEquals(currentRow, global::System.Windows.Data.BindingOperations.DisconnectedSource)) return;");
        sb.Append(indent).AppendLine("                    invalidated = false;");
        sb.Append(indent).AppendLine("                    if (changes.All)");
        sb.Append(indent).AppendLine("                    {");
        sb.Append(indent).AppendLine("                        SyncSource();");
        sb.Append(indent).AppendLine("                        if (invalidated) continue;");
        sb.Append(indent).AppendLine("                    }");
        sb.Append(indent).AppendLine("                    ApplySlot(slot, element, currentRow, changes, ref values, ref lastMask, ref invalidated);");
        sb.Append(indent).AppendLine("                    changes.All = true;");
        sb.Append(indent).AppendLine("                } while (invalidated && connected);");
        sb.Append(indent).AppendLine("            }");
        sb.Append(indent).AppendLine("            finally { refreshing = false; }");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("    }");
    }

    private static string EmitCondition(TriggerCondition condition)
    {
        const string prop = "value";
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

    private bool TryParseTrigger(XamlObjectNode node, INamedTypeSymbol rowType, BindingContext context,
        out ImmutableArray<Test> conditions, out List<XamlObjectNode> setters)
    {
        conditions = default;
        setters = new(node.ChildObjects);
        if (node.Condition is not null || node.Key is not null || node.FactoryMethod is not null ||
            !node.ConstructorArguments.IsDefaultOrEmpty || node.XmlNamespace != WpfXmlNamespaces.Presentation ||
            node.XmlTypeName is not ("DataTrigger" or "MultiDataTrigger") ||
            !elementsByLocation.TryGetValue((node.Line, node.Column), out var element) ||
            element.Name != Presentation + node.XmlTypeName)
            return false;

        var multi = node.XmlTypeName == "MultiDataTrigger";
        XamlPropertyElement? conditionGroup = null;
        foreach (var prop in node.PropertyElements)
        {
            if (prop.Condition is not null || prop.XmlNamespace != WpfXmlNamespaces.Presentation)
                return false;
            if (AfterDot(prop.PropertyName) == "Setters")
                setters.AddRange(prop.ObjectValues);
            else if (multi && AfterDot(prop.PropertyName) == "Conditions" && conditionGroup is null)
                conditionGroup = prop;
            else
                return false;
        }
        if (setters.Count == 0 || element.Elements().Any(child =>
            child.Name != Presentation + "Setter" && child.Name != Presentation + (node.XmlTypeName + ".Setters") &&
            !(multi && child.Name == Presentation + "MultiDataTrigger.Conditions")))
            return false;

        if (!multi)
        {
            if (!TryParseTest(element, rowType, context, out var test)) return false;
            conditions = ImmutableArray.Create(test);
            return true;
        }
        if (conditionGroup is null || conditionGroup.ObjectValues.Length < 2 ||
            element.Attributes().Any(a => !a.IsNamespaceDeclaration))
            return false;

        var container = element.Element(Presentation + "MultiDataTrigger.Conditions");
        if (container is null || container.Attributes().Any(a => !a.IsNamespaceDeclaration) ||
            container.Elements().Count() != conditionGroup.ObjectValues.Length)
            return false;

        var conditionsScope = context.WithXmlNamespaces(conditionGroup.XmlNamespaces);
        var tests = ImmutableArray.CreateBuilder<Test>(conditionGroup.ObjectValues.Length);
        foreach (var child in conditionGroup.ObjectValues)
        {
            if (child.Condition is not null || child.XmlNamespace != WpfXmlNamespaces.Presentation ||
                child.XmlTypeName != "Condition" ||
                !elementsByLocation.TryGetValue((child.Line, child.Column), out var condition) ||
                condition.Name != Presentation + "Condition" || condition.Parent != container || condition.HasElements ||
                !TryParseTest(condition, rowType, conditionsScope.WithXmlNamespaces(child.XmlNamespaces), out var test))
                return false;
            tests.Add(test);
        }
        conditions = tests.MoveToImmutable();
        return true;
    }

    private static bool TryParseTest(XElement element, INamedTypeSymbol rowType, BindingContext context, out Test test)
    {
        test = null!;
        XAttribute? binding = null;
        string? value = null;
        foreach (var attr in element.Attributes())
        {
            if (attr.IsNamespaceDeclaration) continue;
            if (binding is null && (attr.Name == "Binding" || attr.Name == element.Name.LocalName + ".Binding"))
                binding = attr;
            else if (value is null && (attr.Name == "Value" || attr.Name == element.Name.LocalName + ".Value"))
                value = attr.Value;
            else
                return false;
        }

        if (binding is null || value is null ||
            !TryParseSimpleBindProperty(binding.Value, context, out var propName) ||
            !TryResolveTriggerCondition(rowType, propName, value, context.Compilation, out var condition, out var property))
            return false;

        test = new Test(condition, binding, property);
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

        if (!WpfCompiledBinding.IsReadSource(rowType, requiresNotifications: false, explicitSource: false) ||
            WpfCompiledBinding.HasNativeSignal(rowType, prop, compilation))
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
            // WPF's enum converter can choose a different member order than Roslyn.
            // Leave case collisions to the converter, even for an exact spelling.
            var matches = propType.GetMembers().OfType<IFieldSymbol>()
                .Where(f => f.HasConstantValue && string.Equals(f.Name, trimmed, StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
            if (matches.Length != 1 || IsObsoleteError(matches[0]) || IsObsoleteError(propType)) return false;
            var member = matches[0];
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
        out string property, bool named = false)
    {
        property = null!;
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
            if (named && attr.Name == "TargetName") continue;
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
                return false;
            }
        }
        if (rawProp is null || string.IsNullOrWhiteSpace(rawProp) || rawValue is null)
            return false;
        if (rawValue.TrimStart().StartsWith("{", StringComparison.Ordinal))
            return false;

        var propToken = rawProp.Trim();
        var memberName = propToken;
        var propertyOwner = hostType;
        if (XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(propToken, out var ownerToken, out var qualifiedMember))
        {
            if (!WpfNativeMarkupRewriter.TryResolveTypeQName(ownerToken, context.WithXmlNamespaces(setterNode.XmlNamespaces),
                    out _, out _, out var ownerSymbol) || ownerSymbol is null)
                return false;
            if (!TypeMemberFinder.IsSameOrDerivedFrom(hostType, ownerSymbol))
                return false;
            propertyOwner = ownerSymbol;
            memberName = qualifiedMember;
        }

        if (memberName is not ("Foreground" or "Background" or "Opacity" or "Visibility" or
                "FontWeight" or "FontStyle" or "TextDecorations" or "IsEnabled"))
            return false;

        // The original WPF Setter performs literal conversion (including brush freezing).
        // Do not copy framework converters or write through a possibly hidden CLR wrapper.
        if (FindDependencyPropertyOwner(propertyOwner, memberName) is null)
            return false;
        property = memberName;
        return true;
    }

    private static bool HasLocalValueForAny(XElement targetElement, HashSet<string> triggeredProperties, bool named)
    {
        foreach (var attr in targetElement.Attributes())
        {
            if (attr.IsNamespaceDeclaration) continue;
            // In DataTemplate.Triggers WPF gives a named setter precedence over a template
            // literal. A generated local binding can write the property itself.
            if (triggeredProperties.Contains(AfterDot(attr.Name.LocalName)) &&
                (!named || attr.Value.TrimStart().StartsWith("{", StringComparison.Ordinal)))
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
            if (dataContextBoundaries?.Contains(current) == true)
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
}
