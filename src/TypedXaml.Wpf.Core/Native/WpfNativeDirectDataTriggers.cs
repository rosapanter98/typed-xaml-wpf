using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
    private readonly HashSet<(XElement Element, bool Inline)> claimedElements = new();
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

    private sealed class TriggerCondition : IEquatable<TriggerCondition>
    {
        internal string? PropertyName { get; }
        internal string? ExpressionCode { get; }
        internal ConditionKind Kind { get; }
        internal string LiteralCode { get; }
        internal bool IsNullable { get; }
        internal ImmutableArray<ImmutableArray<IPropertySymbol>> ObservedPaths { get; }

        internal bool IsExpression => ExpressionCode is not null;

        internal TriggerCondition(
            string? propertyName,
            string? expressionCode,
            ConditionKind kind,
            string literalCode,
            bool isNullable,
            ImmutableArray<ImmutableArray<IPropertySymbol>> observedPaths)
        {
            PropertyName = propertyName;
            ExpressionCode = expressionCode;
            Kind = kind;
            LiteralCode = literalCode;
            IsNullable = isNullable;
            ObservedPaths = observedPaths;
        }

        public bool Equals(TriggerCondition? other) =>
            other is not null &&
            Kind == other.Kind &&
            IsNullable == other.IsNullable &&
            string.Equals(PropertyName, other.PropertyName, StringComparison.Ordinal) &&
            string.Equals(ExpressionCode, other.ExpressionCode, StringComparison.Ordinal) &&
            string.Equals(LiteralCode, other.LiteralCode, StringComparison.Ordinal);

        public override bool Equals(object? obj) => Equals(obj as TriggerCondition);

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = (int)Kind;
                hash = (hash * 397) ^ (IsNullable ? 1 : 0);
                hash = (hash * 397) ^ (PropertyName is null ? 0 : StringComparer.Ordinal.GetHashCode(PropertyName));
                hash = (hash * 397) ^ (ExpressionCode is null ? 0 : StringComparer.Ordinal.GetHashCode(ExpressionCode));
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(LiteralCode);
                return hash;
            }
        }
    }

    private sealed record Test(TriggerCondition Condition, XAttribute BindingAttribute, IPropertySymbol Property);

    private sealed record TriggerSpec(XElement Element, ImmutableArray<Test> Conditions, ImmutableArray<string> Targets)
    {
        internal string? ProfileSite { get; set; }
        internal string? ProfileTarget { get; init; }
    }

    private sealed record Target(XElement Element, INamedTypeSymbol Type, INamedTypeSymbol RowType);

    private sealed record Entry(Target Source, string? SourceName, ImmutableArray<TriggerSpec> Triggers)
    {
        // A style can move to a control that already hosts a template trigger.
        internal string Scope => SourceName is null ? "Style" : "";
    }

    private readonly Dictionary<(XElement Template, string Name), Target?> namedTargets = new();
    private readonly List<(XAttribute BindingAttribute, IPropertySymbol Property, ImmutableArray<string> TargetProperties)> directBindings = new();

    internal bool HasEntries => entries.Count > 0;
    internal bool ActiveBranches { get; set; }
    internal bool ProfileTargets { get; set; }
    internal int TotalBindingCount => directBindings.Count;

    internal IEnumerable<(XAttribute BindingAttribute, IPropertySymbol Property, ImmutableArray<string> TargetProperties)> DirectTriggers =>
        directBindings;

    internal void DescribeProfiles(WpfBindingProfileEmitter profile)
    {
        foreach (var entry in entries)
        foreach (var trigger in entry.Triggers)
        {
            var (line, column) = WpfBindingMigrationEdits.Position(trigger.Element);
            var members = trigger.Conditions.Select(test => test.Condition.PropertyName ?? "expression");
            trigger.ProfileSite = profile.Add(line, column, string.Join(", ", members.Distinct(StringComparer.Ordinal)),
                trigger.Element.Name.LocalName + "." + string.Join(",", trigger.Targets), "direct-trigger");
        }
    }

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
            targetElement.Parent is null || claimedElements.Contains((targetElement, true)))
            return;

        var templateRoot = context.SnapshotSource
            ? WpfNativeSnapshotScope.DirectRoot(targetElement) : FindEnclosingDataTemplateRoot(targetElement);
        if (templateRoot is null || !context.SnapshotSource && !SharesTemplateDataContext(targetElement, templateRoot))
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
            if (!TryParseSetter(setterNode, hostType, styleContext, out _, out _))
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
            var matches = ProfileTargets ? new List<string>() : null;
            foreach (var setter in setters)
            {
                var target = inline;
                string? targetName = null;
                if (target is null)
                {
                    if (!elementsByLocation.TryGetValue((setter.Line, setter.Column), out var element) ||
                        (string?)element.Attribute("TargetName") is not { Length: > 0 } name ||
                        !namedTargets.TryGetValue((template, name), out target) || target is null ||
                        !SymbolEqualityComparer.Default.Equals(target.RowType, rowType))
                        return;
                    targetName = name;
                    if (source is null && !claimedElements.Contains((target.Element, false)))
                    {
                        source = target;
                        sourceName = name;
                    }
                }
                if (!TryParseSetter(setter, target.Type, scope, out var member, out var owner, named: inline is null))
                    return;
                if (matches is not null)
                {
                    var check = targetName is null ? "" : target == source
                        ? "global::System.Object.ReferenceEquals(origin, target) && "
                        : "global::TypedXaml.Wpf.Diagnostics.BindingProfiler.IsTemplateTarget(origin, target, " +
                            SymbolDisplay.FormatLiteral(targetName, true) + ") && ";
                    matches.Add("(" + check + "dp == " + owner.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) +
                        "." + member + "Property)");
                }
                if (!targets.TryGetValue(target, out var props))
                    targets.Add(target, props = new(StringComparer.Ordinal));
                props.Add(member);
                if (!names.Contains(member))
                    names.Add(member);
            }
            var properties = names.ToImmutable();
            triggers.Add(new TriggerSpec(trigger, conditions, properties)
            {
                ProfileTarget = matches is null ? null : "static (origin, target, dp) => " + string.Join(" || ", matches)
            });
            foreach (var test in conditions)
                bindings.Add((test.BindingAttribute, test.Property, properties));
        }

        if (source is null || targets.Any(pair => HasLocalValueForAny(pair.Key.Element, pair.Value, named: inline is null) ||
                inline is not null && HasEnclosingTemplateTriggers(template, pair.Key.Element, pair.Value)))
            return;
        entries.Add(new Entry(source, sourceName, triggers.MoveToImmutable()));
        claimedElements.Add((source.Element, inline is not null));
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

    internal string Emit(XamlDocumentModel document, string identity, string? targetQueue)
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

        var plans = entries.Select(entry => new ConditionPlan(entry, ActiveBranches)).ToArray();
        var hasAnyHops = plans.Any(plan => plan.HasHops);
        var hasNestedHops = plans.Any(plan => plan.Hops.Any(hop => hop.ParentHop >= 0));
        var hasGuards = plans.Any(plan => plan.SignalGuards?.Any(guard => guard is not null) == true);
        EmitChangeTracking(sb, indent, plans, hasAnyHops, hasGuards);
        EmitApplySlot(sb, indent, plans, hasAnyHops);

        // The trigger helper can also be compiled independently under C# 7.3.
        EmitRuntimeClasses(sb, indent, scopes.Length == 1
            ? scopes[0].Key + "StateProperty"
            : "named ? StateProperty : StyleStateProperty", hasAnyHops, hasNestedHops, targetQueue,
            plans[0].Profiling, hasGuards);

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

    private readonly struct SignalKey : IEquatable<SignalKey>
    {
        internal int OwnerHop { get; }
        internal string PropertyName { get; }

        internal SignalKey(int ownerHop, string propertyName)
        {
            OwnerHop = ownerHop;
            PropertyName = propertyName;
        }

        public bool Equals(SignalKey other) =>
            OwnerHop == other.OwnerHop &&
            string.Equals(PropertyName, other.PropertyName, StringComparison.OrdinalIgnoreCase);

        public override bool Equals(object? obj) => obj is SignalKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return (OwnerHop * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(PropertyName);
            }
        }
    }

    private sealed class HopSpec
    {
        internal int Index { get; }
        internal int ParentHop { get; }
        internal ImmutableArray<IPropertySymbol> Steps { get; }
        internal ITypeSymbol OwnerType { get; }
        internal int TriggerSignalIndex { get; }

        internal HopSpec(int index, int parentHop, ImmutableArray<IPropertySymbol> steps, ITypeSymbol ownerType, int triggerSignalIndex)
        {
            Index = index;
            ParentHop = parentHop;
            Steps = steps;
            OwnerType = ownerType;
            TriggerSignalIndex = triggerSignalIndex;
        }
    }

    // The same getter can participate in several triggers and comparisons. Listen for
    // its name once, then read each distinct CLR getter once per invalidation. A simple
    // one-property slot has no partial updates, so its results can live in locals.
    private sealed class ConditionPlan
    {
        internal ImmutableArray<TriggerSpec> Triggers { get; }
        internal bool Profiling => Triggers[0].ProfileSite is not null;
        internal SignalKey[] Signals { get; }
        internal HopSpec[] Hops { get; }
        internal TriggerCondition[] Conditions { get; }
        internal Dictionary<TriggerCondition, string> Results { get; } = new();
        internal Dictionary<TriggerCondition, int[]> ConditionSignals { get; } = new();
        internal string?[]? Guards { get; }
        internal string?[]? SignalGuards { get; }
        internal bool Incremental => Signals.Length > 1;
        internal bool HasHops => Hops.Length > 0;

        internal ConditionPlan(Entry entry, bool activeBranches)
        {
            Triggers = entry.Triggers;
            Conditions = entry.Triggers.SelectMany(trigger => trigger.Conditions)
                .Select(test => test.Condition).Distinct().ToArray();

            var signalList = new List<SignalKey>();
            var signalMap = new Dictionary<SignalKey, int>();
            var hopList = new List<HopSpec>();
            var hopMap = new Dictionary<(int ParentHop, string StepKey), int>();

            int AddSignal(int ownerHop, string propertyName)
            {
                var key = new SignalKey(ownerHop, propertyName);
                if (!signalMap.TryGetValue(key, out var idx))
                {
                    idx = signalList.Count;
                    signalList.Add(key);
                    signalMap.Add(key, idx);
                }
                return idx;
            }

            foreach (var condition in Conditions)
            {
                var deps = new List<int>();
                foreach (var path in condition.ObservedPaths)
                {
                    var currentOwnerHop = -1;
                    var pendingSteps = new List<IPropertySymbol>();
                    for (var i = 0; i < path.Length; i++)
                    {
                        var step = path[i];
                        var isLast = i == path.Length - 1;
                        if (pendingSteps.Count == 0)
                        {
                            var sig = AddSignal(currentOwnerHop, step.Name);
                            if (!deps.Contains(sig)) deps.Add(sig);
                        }
                        if (isLast)
                            break;

                        pendingSteps.Add(step);
                        if (CanNotify(step.Type))
                        {
                            var stepKey = string.Join(".", pendingSteps.Select(s => s.Name));
                            var hopKey = (currentOwnerHop, stepKey);
                            if (!hopMap.TryGetValue(hopKey, out var hopIndex))
                            {
                                var triggerSignal = AddSignal(currentOwnerHop, pendingSteps[0].Name);
                                hopIndex = hopList.Count;
                                hopList.Add(new HopSpec(hopIndex, currentOwnerHop, pendingSteps.ToImmutableArray(), step.Type, triggerSignal));
                                hopMap.Add(hopKey, hopIndex);
                            }
                            currentOwnerHop = hopIndex;
                            pendingSteps.Clear();
                        }
                    }
                }
                deps.Sort();
                ConditionSignals.Add(condition, deps.ToArray());
            }

            Signals = signalList.ToArray();
            Hops = hopList.ToArray();
            for (var i = 0; i < Conditions.Length; i++)
                Results.Add(Conditions[i], (Incremental ? "values.C" : "m") + i.ToString(CultureInfo.InvariantCulture));

            if ((!activeBranches && !Profiling) || !Incremental || HasHops ||
                !Triggers.Any(trigger => trigger.Conditions.Length > 1)) return;

            // A signal can be skipped only when every use has the same earlier
            // prerequisite. This includes other rules, comparisons and getters
            // whose names differ only by case. Earlier signals are read first,
            // so conflicting order across rules cannot introduce a cycle.
            var guards = SignalGuards = new string?[Signals.Length];
            if (activeBranches) Guards = guards;
            var seen = new bool[Signals.Length];
            foreach (var trigger in Triggers)
            {
                TriggerCondition? previous = null;
                foreach (var test in trigger.Conditions)
                {
                    // Expression groups run after simple comparisons. Keep every
                    // input they observe live, including names used by another
                    // rule, and never gate a simple test on an old expression.
                    if (test.Condition.IsExpression)
                    {
                        foreach (var input in ConditionSignals[test.Condition])
                        {
                            seen[input] = true;
                            guards[input] = null;
                        }
                        previous = null;
                        continue;
                    }
                    var signal = ConditionSignals[test.Condition][0];
                    var guard = previous is not null && ConditionSignals[previous][0] < signal ? Results[previous] : null;
                    if (!seen[signal]) guards[signal] = guard;
                    else if (guards[signal] != guard) guards[signal] = null;
                    seen[signal] = true;
                    previous = test.Condition;
                }
            }
        }

        internal string Affects(TriggerSpec trigger) =>
            "dirty.All" + string.Concat(trigger.Conditions.SelectMany(test => ConditionSignals[test.Condition])
                .Distinct().Select(signal => " || dirty.P" + signal.ToString(CultureInfo.InvariantCulture) +
                    (Guards?[signal] is { } guard ? " && " + guard : "")));
    }

    private static void EmitChangeTracking(StringBuilder sb, string indent, ConditionPlan[] plans, bool hasAnyHops, bool hasGuards)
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

        if (hasAnyHops)
        {
            sb.Append(indent).AppendLine("    private static int HopCount(int slot)");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).AppendLine("        switch (slot)");
            sb.Append(indent).AppendLine("        {");
            for (var i = 0; i < plans.Length; i++)
            {
                if (plans[i].HasHops)
                    sb.Append(indent).Append("            case ").Append(i.ToString(CultureInfo.InvariantCulture))
                        .Append(": return ").Append(plans[i].Hops.Length.ToString(CultureInfo.InvariantCulture)).AppendLine(";");
            }
            sb.Append(indent).AppendLine("            default: return 0;");
            sb.Append(indent).AppendLine("        }");
            sb.Append(indent).AppendLine("    }");
            sb.AppendLine();
        }

        // Only the UI thread, outside a reentrant refresh, has a stable view
        // of the cached tests. Workers always record the full set of changes.
        var activeState = hasGuards ? ", TriggerState active = null" : "";
        void EmitFlatSignals(ConditionPlan plan)
        {
            var signals = plan.Signals;
            for (var p = 0; p < signals.Length; p++)
            {
                sb.Append(indent).Append(signals.Length == 1 ? "                return " : "                if (")
                    .Append("string.Equals(name, ").Append(CodeGenUtilities.EscapeStringLiteral(signals[p].PropertyName))
                    .Append(", global::System.StringComparison.OrdinalIgnoreCase)");
                if (signals.Length == 1) sb.AppendLine(";");
                else
                {
                    sb.Append(") {");
                    if (plan.SignalGuards?[p] is { } guard)
                    {
                        // Worker signals and reentrant reads have no stable
                        // state here. Only measure decisions we can prove now.
                        if (plan.Profiling)
                        {
                            sb.Append(" if (active != null) { bool skip = !active.").Append(guard).Append(";");
                            foreach (var trigger in plan.Triggers)
                                if (trigger.Conditions.Any(t => plan.ConditionSignals[t.Condition].Contains(p)))
                                    sb.Append(' ').Append(trigger.ProfileSite).Append(".ObserveBranch(")
                                        .Append(plan.Guards is null ? "false" : "true").Append(", skip);");
                            if (plan.Guards is not null) sb.Append(" if (skip) return false;");
                            sb.Append(" }");
                        }
                        else sb.Append(" if (active != null && !active.").Append(guard).Append(") return false;");
                    }
                    sb.Append(" changes.P").Append(p.ToString(CultureInfo.InvariantCulture)).AppendLine(" = true; return true; }");
                }
            }
            if (signals.Length > 1)
                sb.Append(indent).AppendLine("                return false;");
        }

        // While profiling, continue matching the sender and name after a queued
        // wildcard. Unrelated worker events must not count as dispatcher arrivals.
        if (!hasAnyHops)
        {
            sb.Append(indent).Append("    private static bool RecordChange(int slot, string name, ref Changes changes")
                .Append(activeState).AppendLine(")");
            sb.Append(indent).AppendLine("    {");
            if (!plans[0].Profiling) sb.Append(indent).AppendLine("        if (changes.All) return true;");
            sb.Append(indent).AppendLine("        if (string.IsNullOrEmpty(name)) { changes.All = true; return true; }");
            sb.Append(indent).AppendLine("        switch (slot)");
            sb.Append(indent).AppendLine("        {");
            for (var i = 0; i < plans.Length; i++)
            {
                sb.Append(indent).Append("            case ").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(":");
                EmitFlatSignals(plans[i]);
            }
            sb.Append(indent).AppendLine("            default:");
            sb.Append(indent).AppendLine("                return false;");
            sb.Append(indent).AppendLine("        }");
            sb.Append(indent).AppendLine("    }");
            sb.AppendLine();
            return;
        }

        sb.Append(indent).Append("    private static bool RecordChange(int slot, object source, object[] hopOwners, object sender, string name, ref Changes changes")
            .Append(activeState).AppendLine(")");
        sb.Append(indent).AppendLine("    {");
        if (!plans[0].Profiling) sb.Append(indent).AppendLine("        if (changes.All) return true;");
        sb.Append(indent).AppendLine("        switch (slot)");
        sb.Append(indent).AppendLine("        {");
        for (var i = 0; i < plans.Length; i++)
        {
            var plan = plans[i];
            var signals = plan.Signals;
            sb.Append(indent).Append("            case ").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(":");
            sb.Append(indent).AppendLine("            {");
            if (!plan.HasHops)
            {
                sb.Append(indent).AppendLine("                if (!global::System.Object.ReferenceEquals(sender, source)) return false;");
                sb.Append(indent).AppendLine("                if (string.IsNullOrEmpty(name)) { changes.All = true; return true; }");
                EmitFlatSignals(plan);
            }
            else
            {
                sb.Append(indent).AppendLine("                bool matched = false;");
                sb.Append(indent).AppendLine("                if (global::System.Object.ReferenceEquals(sender, source))");
                sb.Append(indent).AppendLine("                {");
                sb.Append(indent).AppendLine("                    if (string.IsNullOrEmpty(name)) { changes.All = true; return true; }");
                for (var p = 0; p < signals.Length; p++)
                {
                    if (signals[p].OwnerHop != -1) continue;
                    sb.Append(indent).Append("                    if (string.Equals(name, ")
                        .Append(CodeGenUtilities.EscapeStringLiteral(signals[p].PropertyName))
                        .Append(", global::System.StringComparison.OrdinalIgnoreCase)) { changes.P")
                        .Append(p.ToString(CultureInfo.InvariantCulture)).AppendLine(" = true; matched = true; }");
                }
                sb.Append(indent).AppendLine("                }");
                sb.Append(indent).AppendLine("                if (hopOwners != null)");
                sb.Append(indent).AppendLine("                {");
                for (var h = 0; h < plan.Hops.Length; h++)
                {
                    var hopSignals = Enumerable.Range(0, signals.Length).Where(p => signals[p].OwnerHop == h).ToArray();
                    if (hopSignals.Length == 0) continue;
                    sb.Append(indent).Append("                    if (global::System.Object.ReferenceEquals(sender, global::System.Threading.Volatile.Read(ref hopOwners[")
                        .Append(h.ToString(CultureInfo.InvariantCulture)).AppendLine("])))");
                    sb.Append(indent).AppendLine("                    {");
                    sb.Append(indent).Append("                        if (string.IsNullOrEmpty(name)) {");
                    foreach (var p in hopSignals)
                        sb.Append(" changes.P").Append(p.ToString(CultureInfo.InvariantCulture)).Append(" = true;");
                    sb.AppendLine(" matched = true; }");
                    sb.Append(indent).AppendLine("                        else");
                    sb.Append(indent).AppendLine("                        {");
                    foreach (var p in hopSignals)
                    {
                        sb.Append(indent).Append("                            if (string.Equals(name, ")
                            .Append(CodeGenUtilities.EscapeStringLiteral(signals[p].PropertyName))
                            .Append(", global::System.StringComparison.OrdinalIgnoreCase)) { changes.P")
                            .Append(p.ToString(CultureInfo.InvariantCulture)).AppendLine(" = true; matched = true; }");
                    }
                    sb.Append(indent).AppendLine("                        }");
                    sb.Append(indent).AppendLine("                    }");
                }
                sb.Append(indent).AppendLine("                }");
                sb.Append(indent).AppendLine("                return matched;");
            }
            sb.Append(indent).AppendLine("            }");
        }
        sb.Append(indent).AppendLine("            default:");
        sb.Append(indent).AppendLine("                return false;");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();
    }

    // Conditions and reads are shared across rules. Sample the evaluation once
    // per affected rule, including the time spent on the shared work.
    private static void EmitBeginSamples(StringBuilder sb, string indent, ConditionPlan plan, string rowType, bool named)
    {
        sb.Append(indent).Append("var typedRow = rowObj is ").Append(rowType).AppendLine(";");
        for (var t = 0; t < plan.Triggers.Length; t++)
        {
            var index = t.ToString(CultureInfo.InvariantCulture);
            var trigger = plan.Triggers[t];
            sb.Append(indent).Append("var evaluating").Append(index).Append(" = typedRow");
            if (plan.Incremental)
                sb.Append(" && (").Append(plan.Affects(trigger)).Append(")");
            sb.AppendLine(";");
            // Binding a row establishes its baseline. Subsequent refreshes deliver
            // one source notification per affected rule after worker coalescing.
            sb.Append(indent).Append("if (compareMatch && evaluating").Append(index).Append(") ")
                .Append(trigger.ProfileSite).AppendLine(".Notify();");
            sb.Append(indent).Append("var sample").Append(index).Append(" = evaluating").Append(index)
                .Append(" ? ").Append(trigger.ProfileSite).Append(".Begin(element, null, ").Append(trigger.ProfileTarget)
                .Append(named ? ", true" : "").AppendLine(") : default;");
        }
        sb.Append(indent).AppendLine("try");
        sb.Append(indent).AppendLine("{");
    }

    private static void EmitEndSamples(StringBuilder sb, string indent, ConditionPlan plan)
    {
        sb.Append(indent).AppendLine("}");
        sb.Append(indent).AppendLine("finally");
        sb.Append(indent).AppendLine("{");
        for (var t = 0; t < plan.Triggers.Length; t++)
        {
            var index = t.ToString(CultureInfo.InvariantCulture);
            sb.Append(indent).Append("    if (evaluating").Append(index).Append(") sample").Append(index).AppendLine(".End();");
        }
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitSampleFailures(StringBuilder sb, ConditionPlan plan, Func<TriggerCondition, bool> affected)
    {
        for (var t = 0; t < plan.Triggers.Length; t++)
            if (plan.Triggers[t].Conditions.Any(test => affected(test.Condition)))
                sb.Append(" sample").Append(t.ToString(CultureInfo.InvariantCulture)).Append(".Failed = true;");
    }

    private void EmitApplySlot(StringBuilder sb, string indent, ConditionPlan[] plans, bool hasAnyHops)
    {
        sb.Append(indent).Append("    private static void ApplySlot(int slot, ")
            .Append(hasAnyHops ? "TriggerState state, " : "")
            .Append(plans[0].Profiling ? "bool compareMatch, " : "")
            .AppendLine("global::System.Windows.FrameworkElement element, object rowObj, Changes dirty, ref ConditionValues values, ref int lastMask, ref bool invalidated)");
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
            var outer = indent;
            if (plan.Profiling)
            {
                EmitBeginSamples(sb, indent + "                ", plan, rowTypeName, entry.SourceName is not null);
                indent += "    ";
            }
            if (!plan.Incremental)
                for (var m = 0; m < plan.Results.Count; m++)
                    sb.Append(indent).Append("                bool m").Append(m.ToString(CultureInfo.InvariantCulture)).AppendLine(" = false;");
            sb.Append(indent).Append("                if (rowObj is ").Append(rowTypeName).AppendLine(" row)");
            sb.Append(indent).AppendLine("                {");
            if (plan.HasHops)
                EmitHopRefreshes(sb, indent + "                    ", plan);
            EmitReads(sb, indent + "                    ", plan);
            sb.Append(indent).AppendLine("                }");
            if (plan.HasHops && plan.Incremental)
            {
                sb.Append(indent).AppendLine("                else");
                sb.Append(indent).AppendLine("                {");
                sb.Append(indent).AppendLine("                    state.DetachAllHops();");
                sb.Append(indent).AppendLine("                    values = default;");
                sb.Append(indent).AppendLine("                }");
            }
            else if (plan.HasHops)
            {
                sb.Append(indent).AppendLine("                else state.DetachAllHops();");
            }
            else if (plan.Incremental)
            {
                sb.Append(indent).AppendLine("                else values = default;");
            }
            sb.Append(indent).Append("                int mask = ");
            for (var t = 0; t < entry.Triggers.Length; t++)
            {
                if (t > 0) sb.Append(" | ");
                sb.Append("(").Append(string.Join(" && ", entry.Triggers[t].Conditions.Select(test => plan.Results[test.Condition]))).Append(" ? ")
                    .Append((1 << t).ToString(CultureInfo.InvariantCulture)).Append(" : 0)");
            }
            sb.AppendLine(";");
            if (plan.Profiling)
                for (var t = 0; t < entry.Triggers.Length; t++)
                    sb.Append(indent).Append("                sample").Append(t.ToString(CultureInfo.InvariantCulture))
                        .Append(".Branch = (mask & ").Append((1 << t).ToString(CultureInfo.InvariantCulture)).AppendLine(") != 0;");
            sb.Append(indent).AppendLine("                int changes = mask ^ lastMask;");
            sb.Append(indent).AppendLine("                if (invalidated || changes == 0) return;");

            for (var t = 0; t < entry.Triggers.Length; t++)
            {
                var index = t.ToString(CultureInfo.InvariantCulture);
                var bit = (1 << t).ToString(CultureInfo.InvariantCulture);
                sb.Append(indent).Append("                if ((changes & ").Append(bit).AppendLine(") != 0)");
                sb.Append(indent).AppendLine("                {");
                sb.Append(indent).Append("                    lastMask ^= ").Append(bit).AppendLine(";");
                sb.Append(indent).Append("                    ").Append(plan.Profiling ? "try { " : "")
                    .Append("element.SetValue(").Append(entry.Scope).Append("Match").Append(index)
                    .Append("Property, (mask & ").Append(bit).AppendLine(") != 0 ? BoxedTrue : BoxedFalse);");
                if (plan.Profiling)
                {
                    sb.Append(indent).Append("                    } catch { sample").Append(index).AppendLine(".Failed = true; throw; }");
                    sb.Append(indent).Append("                    sample").Append(index).AppendLine(".Wrote = true;");
                    sb.Append(indent).Append("                    sample").Append(index).AppendLine(".Transitioned = compareMatch;");
                }
                if (t + 1 < entry.Triggers.Length)
                    sb.Append(indent).AppendLine("                    if (invalidated) return;");
                sb.Append(indent).AppendLine("                }");
            }
            if (plan.Profiling)
            {
                indent = outer;
                EmitEndSamples(sb, indent + "                ", plan);
            }
            sb.Append(indent).AppendLine("                break;");
            sb.Append(indent).AppendLine("            }");
        }
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("    }");
        sb.AppendLine();
    }

    private static void EmitHopRefreshes(StringBuilder sb, string indent, ConditionPlan plan)
    {
        for (var h = 0; h < plan.Hops.Length; h++)
        {
            var hop = plan.Hops[h];
            var idx = h.ToString(CultureInfo.InvariantCulture);
            var hopType = hop.OwnerType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var parentGuard = hop.ParentHop < 0
                ? "dirty.All"
                : "refreshHop" + hop.ParentHop.ToString(CultureInfo.InvariantCulture);
            sb.Append(indent).Append("bool refreshHop").Append(idx).Append(" = ").Append(parentGuard)
                .Append(" || dirty.P").Append(hop.TriggerSignalIndex.ToString(CultureInfo.InvariantCulture)).AppendLine(";");
            sb.Append(indent).Append("if (refreshHop").Append(idx).AppendLine(")");
            sb.Append(indent).AppendLine("{");
            sb.Append(indent).Append("    ").Append(hopType).Append(" hop").Append(idx).AppendLine(" = null;");
            sb.Append(indent).Append("    bool hop").Append(idx).AppendLine("Ok = false;");
            if (hop.ParentHop < 0)
            {
                sb.Append(indent).AppendLine("    try");
                sb.Append(indent).AppendLine("    {");
                sb.Append(indent).Append("        hop").Append(idx).Append(" = ")
                    .Append(EmitHopAccess("row", hop.Steps)).AppendLine(";");
                sb.Append(indent).Append("        hop").Append(idx).AppendLine("Ok = true;");
                sb.Append(indent).AppendLine("    }");
                EmitHopFailure(sb, indent + "    ", plan, hop);
            }
            else
            {
                var parentHop = plan.Hops[hop.ParentHop];
                var parentType = parentHop.OwnerType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                var parentVar = "parent" + idx;
                sb.Append(indent).Append("    var ").Append(parentVar).Append(" = state.GetHopOwner(")
                    .Append(hop.ParentHop.ToString(CultureInfo.InvariantCulture)).Append(") as ").Append(parentType).AppendLine(";");
                sb.Append(indent).Append("    if (!(").Append(parentVar).AppendLine(" is null))");
                sb.Append(indent).AppendLine("    {");
                sb.Append(indent).AppendLine("        try");
                sb.Append(indent).AppendLine("        {");
                sb.Append(indent).Append("            hop").Append(idx).Append(" = ")
                    .Append(EmitHopAccess(parentVar, hop.Steps)).AppendLine(";");
                sb.Append(indent).Append("            hop").Append(idx).AppendLine("Ok = true;");
                sb.Append(indent).AppendLine("        }");
                EmitHopFailure(sb, indent + "        ", plan, hop);
                sb.Append(indent).AppendLine("    }");
            }
            sb.Append(indent).Append("    if (hop").Append(idx).Append("Ok) state.ObserveHop(")
                .Append(idx).Append(", hop").Append(idx).AppendLine(");");
            sb.Append(indent).Append("    else state.DetachHop(").Append(idx).AppendLine(");");
            sb.Append(indent).AppendLine("    if (invalidated) return;");
            sb.Append(indent).AppendLine("}");
        }
    }

    private static void EmitHopFailure(StringBuilder sb, string indent, ConditionPlan plan, HopSpec hop)
    {
        sb.Append(indent).Append("catch (global::System.Exception error) when (CanRecover(error)) {");
        if (plan.Profiling)
            EmitSampleFailures(sb, plan, condition =>
                plan.ConditionSignals[condition].Any(signal => plan.Signals[signal].OwnerHop == hop.Index));
        sb.AppendLine(" }");
    }

    private static string EmitHopAccess(string parentVar, ImmutableArray<IPropertySymbol> steps)
    {
        var sb = new StringBuilder(parentVar);
        for (var i = 0; i < steps.Length; i++)
        {
            if (i > 0)
            {
                // An earlier ?. already short-circuits the rest of this chain. A
                // struct receiver still needs ordinary access, e.g. route?.Point.X.
                var prevType = steps[i - 1].Type;
                var nullablePrev = !prevType.IsValueType ||
                    prevType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
                sb.Append(nullablePrev ? "?." : ".");
            }
            else
            {
                sb.Append('.');
            }
            sb.Append(CodeGenUtilities.EscapeIdentifier(steps[i].Name));
        }
        return sb.ToString();
    }

    private static void EmitReads(StringBuilder sb, string indent, ConditionPlan plan)
    {
        // Snapshot before updating any comparisons. A newly enabled branch
        // must read the latest value even when its notification was skipped.
        if (plan.Guards is { } guards)
            for (var i = 0; i < guards.Length; i++)
                if (guards[i] is { } guard)
                    sb.Append(indent).Append("bool wasActive").Append(i.ToString(CultureInfo.InvariantCulture))
                        .Append(" = ").Append(guard).AppendLine(";");
        var simpleBySignal = plan.Conditions
            .Where(c => !c.IsExpression)
            .GroupBy(c => plan.ConditionSignals[c][0]);
        foreach (var sigGroup in simpleBySignal)
        {
            var signal = sigGroup.Key;
            if (plan.Incremental)
            {
                var index = signal.ToString(CultureInfo.InvariantCulture);
                sb.Append(indent);
                if (plan.Guards?[signal] is { } guard)
                {
                    // Unset every comparison, even Value="False". A later
                    // condition may itself depend on one of these results.
                    sb.Append("if (!").Append(guard).Append(") {");
                    foreach (var test in sigGroup) sb.Append(' ').Append(plan.Results[test]).Append(" = false;");
                    sb.AppendLine(" }");
                    sb.Append(indent).Append("else if (!wasActive").Append(index).Append(" || ");
                }
                else sb.Append("if (");
                sb.Append("dirty.All || dirty.P").Append(index).AppendLine(")");
                sb.Append(indent).AppendLine("{");
            }
            var pad = plan.Incremental ? indent + "    " : indent;
            // WPF listens case-insensitively, but C# can expose two distinct getters.
            foreach (var group in sigGroup.GroupBy(test => test.PropertyName!, StringComparer.Ordinal))
            {
                sb.Append(pad).AppendLine("try");
                sb.Append(pad).AppendLine("{");
                sb.Append(pad).Append("    var value = row.").Append(CodeGenUtilities.EscapeIdentifier(group.Key)).AppendLine(";");
                foreach (var test in group)
                    sb.Append(pad).Append("    ").Append(plan.Results[test]).Append(" = ").Append(EmitCondition(test)).AppendLine(";");
                sb.Append(pad).AppendLine("}");
                // A failed getter unsets only its own comparisons. New locals start false.
                sb.Append(pad).Append("catch (global::System.Exception error) when (CanRecover(error)) {");
                if (plan.Profiling)
                    EmitSampleFailures(sb, plan, group.Contains);
                if (plan.Incremental)
                    foreach (var test in group)
                        sb.Append(" ").Append(plan.Results[test]).Append(" = false;");
                sb.AppendLine(" }");
            }
            if (plan.Incremental)
                sb.Append(indent).AppendLine("}");
        }

        var exprGroups = plan.Conditions
            .Where(c => c.IsExpression)
            .GroupBy(c => c.ExpressionCode!, StringComparer.Ordinal);
        foreach (var group in exprGroups)
        {
            var deps = plan.ConditionSignals[group.First()];
            if (plan.Incremental)
            {
                sb.Append(indent).Append("if (dirty.All");
                foreach (var dep in deps)
                    sb.Append(" || dirty.P").Append(dep.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine(")");
                sb.Append(indent).AppendLine("{");
            }
            var pad = plan.Incremental ? indent + "    " : indent;
            sb.Append(pad).AppendLine("try");
            sb.Append(pad).AppendLine("{");
            sb.Append(pad).AppendLine("    var __context = row;");
            sb.Append(pad).Append("    var value = (").Append(group.Key).AppendLine(");");
            foreach (var test in group)
                sb.Append(pad).Append("    ").Append(plan.Results[test]).Append(" = ").Append(EmitCondition(test)).AppendLine(";");
            sb.Append(pad).AppendLine("}");
            sb.Append(pad).Append("catch (global::System.Exception error) when (CanRecover(error)) {");
            if (plan.Profiling)
                EmitSampleFailures(sb, plan, group.Contains);
            if (plan.Incremental)
                foreach (var test in group)
                    sb.Append(" ").Append(plan.Results[test]).Append(" = false;");
            sb.AppendLine(" }");
            if (plan.Incremental)
                sb.Append(indent).AppendLine("}");
        }
    }

    private void EmitRuntimeClasses(StringBuilder sb, string indent, string stateProperty, bool hasAnyHops,
        bool hasNestedHops, string? targetQueue, bool profiling, bool hasGuards)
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
        if (hasAnyHops)
            sb.Append(indent).AppendLine("        private readonly object[] hopOwners;");
        sb.Append(indent).AppendLine("        private global::System.Windows.FrameworkElement contextOwner;");
        sb.Append(indent).AppendLine("        private bool connected;");
        sb.Append(indent).AppendLine("        private volatile global::System.ComponentModel.INotifyPropertyChanged source;");
        if (hasAnyHops)
        {
            sb.Append(indent).AppendLine("        private object observedRow;");
            sb.Append(indent).AppendLine("        private global::System.WeakReference<TriggerState> weakSelf;");
            sb.Append(indent).AppendLine("        private PropertyLink[] hopLinks;");
        }
        sb.Append(indent).AppendLine("        private PropertyLink listener;");
        sb.Append(indent).AppendLine("        private object currentRow;");
        sb.Append(indent).AppendLine("        private int lastMask;");
        if (profiling)
            sb.Append(indent).AppendLine("        private bool profiledRow;");
        sb.Append(indent).AppendLine("        private bool refreshing;");
        sb.Append(indent).AppendLine("        private bool invalidated;");
        sb.Append(indent).Append("        ").Append(hasGuards ? "internal" : "private").AppendLine(" ConditionValues values;");
        sb.Append(indent).AppendLine("        private volatile int rowGeneration;");
        sb.Append(indent).AppendLine("        private int queuedGeneration;");
        sb.Append(indent).AppendLine("        private int reservation;");
        sb.Append(indent).AppendLine("        private Changes queued;");
        sb.Append(indent).AppendLine("        private bool pending;");
        const string dispatchProfile = WpfNativeDirectBindingEmitter.DispatchProfiler;
        var arrival = profiling ? ", arrival" : "";
        var stamp = profiling ? ", long arrival" : "";
        var merge = profiling ? "{ " + dispatchProfile + ".Merge(arrival); return; }" : "return;";
        var cancel = profiling ? "{ " + dispatchProfile + ".Finish(arrival, false); return; }" : "return;";
        const string queueGuard = "#if " + WpfNativeDirectBindingEmitter.SharedDispatcherQueueSymbol + " && !" + WpfNativeDirectBindingEmitter.TemporarySymbol;
        const string localGuard = "#if !" + WpfNativeDirectBindingEmitter.SharedDispatcherQueueSymbol + " || " + WpfNativeDirectBindingEmitter.TemporarySymbol;
        var pad = indent + "        ";
        if (targetQueue != null)
        {
            sb.AppendLine($$"""
                {{queueGuard}}
                {{pad}}private TriggerDispatch dispatch;
                {{pad}}private sealed class TriggerDispatch : {{targetQueue}}.QueueTarget
                {{pad}}{
                {{pad}}    private readonly global::System.WeakReference<TriggerState> weak;

                {{pad}}    internal TriggerDispatch(TriggerState state) : base(state.element.Dispatcher) =>
                {{pad}}        weak = new global::System.WeakReference<TriggerState>(state);

                {{pad}}    internal override void Complete(int token, bool deliver{{stamp}})
                {{pad}}    {
                {{pad}}        if (weak.TryGetTarget(out var state)) state.Complete(token, deliver{{arrival}});
                {{pad}}        {{(profiling ? "else " + dispatchProfile + ".Finish(arrival, false);" : "")}}
                {{pad}}    }
                {{pad}}}
                #else
                """);
        }
        if (!profiling)
        {
            // Cache a pair of callbacks only once BeginInvoke returned successfully.
            // A row swap or a hook throwing mid-post must leave the old callbacks
            // bound to their original reservation, even if WPF delivers them later.
            sb.AppendLine($$"""
                {{pad}}private TriggerPost post;
                {{pad}}private sealed class TriggerPost
                {{pad}}{
                {{pad}}    private readonly TriggerState owner;
                {{pad}}    private readonly int token;
                {{pad}}    private readonly global::System.Action flush;
                {{pad}}    private readonly global::System.EventHandler abort;
                {{pad}}    internal volatile bool Registered;
                {{pad}}    internal TriggerPost(TriggerState owner, int token)
                {{pad}}    {
                {{pad}}        this.owner = owner;
                {{pad}}        this.token = token;
                {{pad}}        flush = OnFlush;
                {{pad}}        abort = OnAbort;
                {{pad}}    }
                {{pad}}    private void OnFlush() => owner.Complete(token, true);
                {{pad}}    private void OnAbort(object sender, global::System.EventArgs e) => owner.Complete(token, false);
                {{pad}}    internal void Schedule()
                {{pad}}    {
                {{pad}}        global::System.Windows.Threading.DispatcherOperation op;
                {{pad}}        try
                {{pad}}        {
                {{pad}}            op = owner.element.Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Normal, flush);
                {{pad}}        }
                {{pad}}        catch { owner.Complete(token, false); throw; }
                {{pad}}        op.Aborted += abort;
                {{pad}}        if (op.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)
                {{pad}}            owner.Complete(token, false);
                {{pad}}        else Registered = true;
                {{pad}}    }
                {{pad}}}
                """);
        }
        if (targetQueue != null) sb.AppendLine("#endif");
        sb.AppendLine();
        sb.Append(indent).AppendLine("        internal TriggerState(global::System.Windows.FrameworkElement element, int slot, bool named)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            this.element = element;");
        sb.Append(indent).AppendLine("            this.slot = slot;");
        sb.Append(indent).AppendLine("            this.named = named;");
        sb.Append(indent).AppendLine("            contextChanged = OnDataContextChanged;");
        if (hasAnyHops)
        {
            sb.Append(indent).AppendLine("            var hopCount = HopCount(slot);");
            sb.Append(indent).AppendLine("            if (hopCount > 0) hopOwners = new object[hopCount];");
        }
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
        if (profiling) sb.Append(indent).AppendLine("            ForgetProfiles();");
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
        if (profiling)
        {
            sb.Append(indent).AppendLine("            ForgetProfiles();");
            sb.Append(indent).AppendLine("            profiledRow = false;");
        }
        sb.Append(indent).AppendLine("            Refresh(new Changes { All = true });");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        if (hasAnyHops)
        {
            sb.Append(indent).AppendLine("        private PropertyLink CreateLink()");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            if (weakSelf == null) weakSelf = new global::System.WeakReference<TriggerState>(this);");
            sb.Append(indent).AppendLine("            return new PropertyLink(weakSelf);");
            sb.Append(indent).AppendLine("        }");
            sb.AppendLine();
            if (hasNestedHops)
            {
                sb.Append(indent).AppendLine("        internal object GetHopOwner(int index) => hopOwners[index];");
                sb.AppendLine();
            }
            sb.Append(indent).AppendLine("        internal void ObserveHop(int index, object owner)");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            if (invalidated) return;");
            sb.Append(indent).AppendLine("            if (global::System.Object.ReferenceEquals(hopOwners[index], owner)) return;");
            sb.Append(indent).AppendLine("            DetachHop(index);");
            sb.Append(indent).AppendLine("            if (invalidated || owner == null) return;");
            sb.Append(indent).AppendLine("            global::System.Threading.Volatile.Write(ref hopOwners[index], owner);");
            sb.Append(indent).AppendLine("            if (owner is global::System.ComponentModel.INotifyPropertyChanged notifier)");
            sb.Append(indent).AppendLine("            {");
            sb.Append(indent).AppendLine("                if (hopLinks == null) hopLinks = new PropertyLink[hopOwners.Length];");
            sb.Append(indent).AppendLine("                if (hopLinks[index] == null) hopLinks[index] = CreateLink();");
            sb.Append(indent).AppendLine("                hopLinks[index].Attach(notifier);");
            sb.Append(indent).AppendLine("            }");
            sb.Append(indent).AppendLine("        }");
            sb.AppendLine();
            sb.Append(indent).AppendLine("        internal void DetachHop(int index)");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            global::System.Threading.Volatile.Write(ref hopOwners[index], null);");
            sb.Append(indent).AppendLine("            if (hopLinks != null) hopLinks[index]?.Detach();");
            sb.Append(indent).AppendLine("        }");
            sb.AppendLine();
            sb.Append(indent).AppendLine("        internal void DetachAllHops()");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            if (hopOwners == null) return;");
            sb.Append(indent).AppendLine("            for (var i = hopOwners.Length - 1; i >= 0; i--)");
            sb.Append(indent).AppendLine("                DetachHop(i);");
            sb.Append(indent).AppendLine("        }");
            sb.AppendLine();
            sb.Append(indent).AppendLine("        private void SyncSource()");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            var notifier = currentRow as global::System.ComponentModel.INotifyPropertyChanged;");
            sb.Append(indent).AppendLine("            if (global::System.Object.ReferenceEquals(observedRow, currentRow) &&");
            sb.Append(indent).AppendLine("                global::System.Object.ReferenceEquals(source, notifier)) return;");
            sb.Append(indent).AppendLine("            DetachSource();");
            sb.Append(indent).AppendLine("            if (invalidated) return;");
            sb.Append(indent).AppendLine("            observedRow = currentRow;");
            sb.Append(indent).AppendLine("            if (notifier == null) return;");
            sb.Append(indent).AppendLine("            source = notifier;");
            sb.Append(indent).AppendLine("            if (listener == null) listener = CreateLink();");
            sb.Append(indent).AppendLine("            listener.Attach(notifier);");
            sb.Append(indent).AppendLine("        }");
            sb.AppendLine();
            sb.Append(indent).AppendLine("        private void DetachSource()");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            observedRow = null;");
            sb.Append(indent).AppendLine("            source = null;");
            sb.Append(indent).AppendLine("            unchecked { rowGeneration++; }");
            sb.Append(indent).AppendLine("            listener?.Detach();");
            sb.Append(indent).AppendLine("            DetachAllHops();");
            sb.Append(indent).AppendLine("        }");
        }
        else
        {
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
        }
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
        if (profiling) sb.Append(indent).AppendLine("            ForgetProfiles();");
        sb.Append(indent).AppendLine("            connected = false;");
        sb.Append(indent).AppendLine("            contextOwner.DataContextChanged -= contextChanged;");
        sb.Append(indent).AppendLine("            invalidated = true;");
        sb.Append(indent).AppendLine("            currentRow = null;");
        sb.Append(indent).AppendLine("            DetachSource();");
        sb.Append(indent).AppendLine("        }");
        sb.AppendLine();
        if (profiling)
        {
            sb.Append(indent).AppendLine("        private void ForgetProfiles()");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            switch (slot)");
            sb.Append(indent).AppendLine("            {");
            for (var i = 0; i < entries.Count; i++)
            {
                sb.Append(indent).Append("                case ").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(":");
                foreach (var trigger in entries[i].Triggers)
                    sb.Append(indent).Append("                    ").Append(trigger.ProfileSite).AppendLine(".Forget(contextOwner);");
                sb.Append(indent).AppendLine("                    break;");
            }
            sb.Append(indent).AppendLine("            }");
            sb.Append(indent).AppendLine("        }");
        }
        sb.Append(indent).AppendLine("        internal void OnSourcePropertyChanged(object sender, global::System.ComponentModel.PropertyChangedEventArgs args)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            var generation = rowGeneration;");
        if (hasAnyHops)
            sb.Append(indent).AppendLine("            if (sender == null) return;");
        else
            sb.Append(indent).AppendLine("            if (sender == null || !global::System.Object.ReferenceEquals(sender, source)) return;");
        sb.Append(indent).AppendLine("            var name = args?.PropertyName;");
        sb.Append(indent).AppendLine("            if (element.Dispatcher.CheckAccess())");
        sb.Append(indent).AppendLine("            {");
        // PropertyName can be overridden and replace the row before returning.
        sb.Append(indent).AppendLine("                if (generation != rowGeneration) return;");
        sb.Append(indent).AppendLine("                Changes changes = default;");
        sb.Append(indent).Append("                if (RecordChange(slot, ")
            .Append(hasAnyHops ? "source, hopOwners, sender, " : "").Append("name, ref changes")
            .Append(hasGuards ? ", refreshing ? null : this" : "").AppendLine(")) Refresh(changes);");
        sb.Append(indent).AppendLine("                return;");
        sb.Append(indent).AppendLine("            }");
        // A recycled presenter must not consume a previous row's flags or worker context.
        if (profiling)
        {
            sb.Append(indent).AppendLine("            long arrival;");
            sb.Append(indent).AppendLine("            int token;");
        }
        else
        {
            if (targetQueue != null)
            {
                sb.AppendLine(queueGuard);
                sb.Append(indent).AppendLine("            int token;");
                sb.AppendLine("#else");
            }
            sb.Append(indent).AppendLine("            TriggerPost request;");
            if (targetQueue != null) sb.AppendLine("#endif");
        }
        sb.Append(indent).AppendLine("            lock (this)");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).AppendLine("                if (generation != rowGeneration) return;");
        sb.Append(indent).AppendLine("                if (generation != queuedGeneration) queued = default;");
        sb.Append(indent).AppendLine(hasAnyHops
            ? "                if (!RecordChange(slot, source, hopOwners, sender, name, ref queued)) return;"
            : "                if (!RecordChange(slot, name, ref queued)) return;");
        if (profiling) sb.Append(indent).Append("                arrival = ").Append(dispatchProfile).AppendLine(".Arrive();");
        sb.Append(indent).Append("                if (pending && generation == queuedGeneration) ").AppendLine(merge);
        if (profiling) sb.Append(indent).AppendLine("                token = unchecked(++reservation);");
        if (targetQueue != null)
        {
            sb.AppendLine(queueGuard);
            sb.Append(indent).AppendLine("                if (dispatch == null) dispatch = new TriggerDispatch(this);");
            if (!profiling)
            {
                sb.Append(indent).AppendLine("                token = unchecked(++reservation);");
                sb.AppendLine("#else");
            }
        }
        if (!profiling)
        {
            sb.Append(indent).AppendLine("                if (pending || post == null || !post.Registered)");
            sb.Append(indent).AppendLine("                    post = new TriggerPost(this, unchecked(++reservation));");
            sb.Append(indent).AppendLine("                request = post;");
            sb.Append(indent).AppendLine("                request.Registered = false;");
        }
        if (targetQueue != null) sb.AppendLine("#endif");
        sb.Append(indent).AppendLine("                queuedGeneration = generation;");
        sb.Append(indent).AppendLine("                pending = true;");
        sb.Append(indent).AppendLine("            }");
        if (targetQueue != null)
        {
            sb.AppendLine(queueGuard);
            sb.Append(indent).Append("            try { dispatch.Post(element.Dispatcher, token").Append(arrival).AppendLine("); }");
            // SharedQueue owns the timestamp once posted, including terminal aborts.
            sb.Append(indent).Append("            catch { Complete(token, false").Append(profiling ? ", 0" : "").AppendLine("); throw; }");
            sb.AppendLine("#else");
        }
        if (profiling) sb.Append(indent).AppendLine("            PostProfiled(token, arrival);");
        else sb.Append(indent).AppendLine("            request.Schedule();");
        if (targetQueue != null) sb.AppendLine("#endif");
        sb.Append(indent).AppendLine("        }");
        if (profiling)
        {
            if (targetQueue != null) sb.AppendLine(localGuard);
            sb.AppendLine();
            sb.Append(indent).AppendLine("        private void PostProfiled(int token, long arrival) =>");
            sb.Append(indent).Append("            ").Append(dispatchProfile).AppendLine(".Schedule(element.Dispatcher, deliver => Complete(token, deliver, arrival));");
            if (targetQueue != null) sb.AppendLine("#endif");
        }
        sb.AppendLine();
        sb.Append(indent).Append("        private void Complete(int token, bool deliver").Append(stamp).AppendLine(")");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            Changes changes;");
        sb.Append(indent).AppendLine("            lock (this)");
        sb.Append(indent).AppendLine("            {");
        sb.Append(indent).Append("                if (!pending || token != reservation) ").AppendLine(cancel);
        if (!profiling)
        {
            if (targetQueue != null) sb.AppendLine(localGuard);
            sb.Append(indent).AppendLine("                if (!deliver) post = null;");
            if (targetQueue != null) sb.AppendLine("#endif");
        }
        sb.Append(indent).AppendLine("                pending = false;");
        sb.Append(indent).AppendLine("                changes = queued;");
        sb.Append(indent).AppendLine("                queued = default;");
        sb.Append(indent).Append("                if (!deliver || rowGeneration != queuedGeneration) ").AppendLine(cancel);
        sb.Append(indent).AppendLine("            }");
        if (profiling) sb.Append(indent).Append("            ").Append(dispatchProfile).AppendLine(".Finish(arrival, connected);");
        sb.Append(indent).AppendLine("            Refresh(changes);");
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
        sb.Append(indent).Append("                    ApplySlot(slot, ").Append(hasAnyHops ? "this, " : "")
            .Append(profiling ? "profiledRow, " : "")
            .AppendLine("element, currentRow, changes, ref values, ref lastMask, ref invalidated);");
        if (profiling)
            sb.Append(indent).AppendLine("                    if (!invalidated) profiledRow = true;");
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

        if (binding is null || value is null)
            return false;

        if (TryParseSimpleBindProperty(binding.Value, context, out var propName))
        {
            if (!TryResolveTriggerCondition(rowType, propName, value, context.Compilation, out var condition, out var property))
                return false;
            test = new Test(condition, binding, property);
            return true;
        }

        if (TryParseExpressionBinding(binding.Value, context, out var rawExpr) &&
            TryResolveExpressionTriggerCondition(rowType, rawExpr, value, context, out var exprCondition, out var primaryProperty))
        {
            test = new Test(exprCondition, binding, primaryProperty);
            return true;
        }

        return false;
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

    private static bool TryParseExpressionBinding(string raw, BindingContext context, out string expressionCode)
    {
        expressionCode = string.Empty;
        if (!context.CSharpExpressionsEnabled || !WpfMarkupExtensionSemantics.IsMarkupAttribute(raw))
            return false;
        var trimmed = raw.Trim();
        if (trimmed.Length < 4 || trimmed[0] != '{' || trimmed[trimmed.Length - 1] != '}' ||
            trimmed.StartsWith("{cs:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("{csharp:", StringComparison.OrdinalIgnoreCase))
            return false;

        var inner = trimmed.Substring(1, trimmed.Length - 2).Trim();
        if (inner.Length == 0)
            return false;

        string candidate;
        if (inner[0] == '=')
        {
            candidate = inner.Substring(1).Trim();
        }
        else
        {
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

            var rest = inner.Substring(space).Trim();
            if (rest.Length == 0 || rest[0] != '=')
                return false;
            candidate = rest.Substring(1).Trim();
        }

        if (candidate.Length == 0)
            return false;

        expressionCode = candidate;
        return true;
    }

    private static bool TryResolveExpressionTriggerCondition(
        INamedTypeSymbol rowType,
        string rawExpr,
        string rawValue,
        BindingContext context,
        out TriggerCondition condition,
        out IPropertySymbol primaryProperty)
    {
        condition = null!;
        primaryProperty = null!;
        if (context.Compilation.Language != LanguageNames.CSharp || !context.Document.IsClassBacked)
            return false;
        if (!WpfCompiledBinding.IsReadSource(rowType, requiresNotifications: false, explicitSource: false))
            return false;
        if (rawValue.Trim().StartsWith("{", StringComparison.Ordinal))
            return false;

        var exprContext = context.WithDataType(rowType).WithoutElementNames();
        var normalized = WpfExpressionText.Normalize(rawExpr, exprContext);
        if (string.IsNullOrWhiteSpace(normalized))
            return false;

        var parseOptions = context.Compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions;
        var syntax = SyntaxFactory.ParseExpression(normalized, options: parseOptions);
        if (syntax.ContainsDiagnostics)
            return false;

        var rewritten = WpfExpressionBinding.RewriteCallExpression(syntax, exprContext, eventOperands: false, out var rewriteError);
        if (rewritten is null || rewriteError is not null)
            return false;

        var modelName = rowType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var validation = WpfBindingValidationContext.GetSnapshot(exprContext, "__WXSG_ValidateDirectTriggerExpr",
            modelName + " __context", "(object)(" + rewritten + ")");
        if (validation.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return false;

        var resultSyntax = ((CastExpressionSyntax)validation.Tree.GetRoot().DescendantNodes()
            .OfType<ArrowExpressionClauseSyntax>().Single().Expression).Expression;
        var semanticModel = validation.Model;
        var resultType = semanticModel.GetTypeInfo(resultSyntax).Type;
        if (resultType is null || resultType.TypeKind is TypeKind.Error or TypeKind.Dynamic or TypeKind.TypeParameter)
            return false;

        // Reject method calls (including string.Format), language-sensitive interpolations,
        // or references to types nested directly inside the view class (the generated trigger
        // helper is emitted as a sibling class in the view's namespace).
        foreach (var node in resultSyntax.DescendantNodesAndSelf())
        {
            if (node is InvocationExpressionSyntax)
                return false;
            if (node is InterpolatedStringExpressionSyntax interpolated)
            {
                foreach (var hole in interpolated.Contents.OfType<InterpolationSyntax>())
                {
                    var holeType = semanticModel.GetTypeInfo(hole.Expression).Type;
                    var unwrappedHole = holeType is null ? null : WpfExpressionPaths.UnwrapNullable(holeType);
                    if (hole.FormatClause is not null || WpfExpressionBinding.IsLanguageSensitiveType(unwrappedHole))
                        return false;
                }
            }
            if (node is IdentifierNameSyntax or QualifiedNameSyntax)
            {
                if (semanticModel.GetSymbolInfo(node).Symbol is INamedTypeSymbol { ContainingType: { } container } &&
                    container.ToDisplayString() == context.Document.ClassFullName)
                    return false;
            }
        }

        if (!WpfValidationTargetTypes.TryMap(resultType, validation.Compilation, context.Compilation, out var mappedResultType))
            return false;

        if (!TryResolveComparison(mappedResultType, rawValue, out var kind, out var literalCode, out var isNullable))
            return false;

        if (!WpfExpressionPaths.TryCollect(resultSyntax, semanticModel, static (_, _) => false,
                out var observedPaths, out var pathError) ||
            pathError is not null || observedPaths.Count == 0)
            return false;

        var resolvedPaths = ImmutableArray.CreateBuilder<ImmutableArray<IPropertySymbol>>(observedPaths.Count);
        foreach (var path in observedPaths)
        {
            if (!TryResolveObservedPath(rowType, path, context.Compilation, out var steps))
                return false;
            resolvedPaths.Add(steps);
        }

        primaryProperty = resolvedPaths[0][0];
        condition = new TriggerCondition(
            propertyName: null,
            expressionCode: rewritten.ToString().Trim(),
            kind: kind,
            literalCode: literalCode,
            isNullable: isNullable,
            observedPaths: resolvedPaths.MoveToImmutable());
        return true;
    }

    private static bool TryResolveObservedPath(
        INamedTypeSymbol rowType,
        WpfExpressionPaths.ObservedPath validationPath,
        Compilation compilation,
        out ImmutableArray<IPropertySymbol> resolvedSteps)
    {
        resolvedSteps = default;
        if (validationPath.Root != "__context" || validationPath.Properties.Count == 0)
            return false;

        var builder = ImmutableArray.CreateBuilder<IPropertySymbol>(validationPath.Properties.Count);
        ITypeSymbol currentType = rowType;
        for (var i = 0; i < validationPath.Properties.Count; i++)
        {
            var stepName = validationPath.Properties[i].Name;
            var receiver = WpfExpressionPaths.UnwrapNullable(currentType) as INamedTypeSymbol;
            if (receiver is null)
                return false;
            if (i == 0 && !WpfCompiledBinding.IsReadSource(receiver, requiresNotifications: false, explicitSource: false))
                return false;
            if (i > 0 && CanNotify(receiver) &&
                !WpfCompiledBinding.IsReadSource(receiver, requiresNotifications: false, explicitSource: false))
                return false;

            var membersByName = TypeMemberFinder.EnumerateInstanceMemberLookupTypes(receiver)
                .Select(type => type.GetMembers(stepName)).FirstOrDefault(members => !members.IsEmpty);
            var prop = membersByName.IsDefaultOrEmpty ? null : membersByName.OfType<IPropertySymbol>().FirstOrDefault();
            if (prop is null || !WpfCompiledBinding.IsSupportedPathProperty(prop, allowSetterOnly: false) ||
                IsObsoleteError(prop) || IsObsoleteError(prop.GetMethod!) ||
                receiver.TypeKind == TypeKind.Interface && receiver.GetMembers(stepName).IsEmpty &&
                    receiver.AllInterfaces.Count(type => !type.GetMembers(stepName).IsEmpty) > 1)
                return false;

            if (WpfCompiledBinding.HasNativeSignal(receiver, prop, compilation))
                return false;

            if (prop.Name == "Count" && prop.Type.SpecialType == SpecialType.System_Int32 &&
                IsCollectionType(receiver, compilation))
                return false;

            builder.Add(prop);
            currentType = prop.Type;
        }
        resolvedSteps = builder.MoveToImmutable();
        return true;
    }

    private static bool CanNotify(ITypeSymbol type)
    {
        if (type.IsValueType) return false;
        if (type is INamedTypeSymbol named && named.IsSealed)
            return named.AllInterfaces.Any(i => i.ToDisplayString() == "System.ComponentModel.INotifyPropertyChanged");
        return true;
    }

    private static bool IsCollectionType(INamedTypeSymbol receiver, Compilation compilation)
    {
        var notifying = compilation.GetTypeByMetadataName("System.Collections.Specialized.INotifyCollectionChanged");
        return IsCollection(receiver) || receiver.AllInterfaces.Any(IsCollection);

        bool IsCollection(INamedTypeSymbol candidate) =>
            candidate.SpecialType == SpecialType.System_Collections_IEnumerable ||
            (notifying is not null && SymbolEqualityComparer.Default.Equals(candidate, notifying));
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

        if (!TryResolveComparison(prop.Type, rawValue, out var kind, out var literalCode, out var isNullable))
            return false;

        condition = new TriggerCondition(
            propertyName: prop.Name,
            expressionCode: null,
            kind: kind,
            literalCode: literalCode,
            isNullable: isNullable,
            observedPaths: ImmutableArray.Create(ImmutableArray.Create(prop)));
        return true;
    }

    private static bool TryResolveComparison(
        ITypeSymbol valueType,
        string rawValue,
        out ConditionKind kind,
        out string literalCode,
        out bool isNullable)
    {
        kind = default;
        literalCode = string.Empty;
        isNullable = false;
        var propType = valueType;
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
                kind = boolVal ? ConditionKind.BoolTrue : ConditionKind.BoolFalse;
                literalCode = boolVal ? "true" : "false";
                return true;

            case SpecialType.System_String:
                if (rawValue.StartsWith("{", StringComparison.Ordinal)) return false;
                kind = ConditionKind.String;
                literalCode = CodeGenUtilities.EscapeStringLiteral(rawValue);
                isNullable = false;
                return true;

            case SpecialType.System_Int32:
                if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal)) return false;
                kind = ConditionKind.Int32;
                literalCode = intVal.ToString(CultureInfo.InvariantCulture);
                return true;

            case SpecialType.System_Int64:
                if (!long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var longVal)) return false;
                kind = ConditionKind.Int64;
                literalCode = longVal.ToString(CultureInfo.InvariantCulture) + "L";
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
            kind = ConditionKind.Enum;
            literalCode = propType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." +
                CodeGenUtilities.EscapeIdentifier(member.Name);
            return true;
        }

        return false;
    }

    private bool TryParseSetter(
        XamlObjectNode setterNode,
        INamedTypeSymbol hostType,
        BindingContext context,
        out string property, out INamedTypeSymbol dependencyOwner, bool named = false)
    {
        property = null!;
        dependencyOwner = null!;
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
        if (FindDependencyPropertyOwner(propertyOwner, memberName) is not { } owner)
            return false;
        dependencyOwner = owner;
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
