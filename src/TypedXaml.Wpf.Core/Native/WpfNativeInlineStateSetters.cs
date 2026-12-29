using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Parsing;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>Expands inline state attributes (Hover.*, Focus.*, Pressed.*, Disabled.*, Checked.*, Selected.*) into native WPF Style triggers.</summary>
internal sealed class WpfNativeInlineStateSetters
{
    private static readonly XNamespace Presentation = WpfXmlNamespaces.Presentation;

    private readonly BindingContext context;
    private readonly List<ElementPlan> plans = new();

    private sealed record StateEntry(XAttribute Attribute, string TriggerProperty, string TriggerValue, string TargetProperty);
    private sealed record ElementPlan(XElement Element, string TargetTypeMarkup, XAttribute? ExistingStyleAttr,
        XAttribute? TransitionAttr, string? TransitionDuration, List<StateEntry> Entries);

    internal WpfNativeInlineStateSetters(XElement root, ImmutableHashSet<string> ignoredNamespaces,
        BindingContext context, bool implicitProperties, CancellationToken cancellationToken)
    {
        this.context = context;
        foreach (var element in root.DescendantsAndSelf())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (element.AncestorsAndSelf().Any(node => ignoredNamespaces.Contains(node.Name.NamespaceName)))
                continue;

            var targetType = TypeResolver.ResolveTypeSymbol(element.Name.NamespaceName, element.Name.LocalName,
                ImmutableArray<string>.Empty, context);

            List<StateEntry>? entries = null;
            foreach (var attribute in element.Attributes())
            {
                if (!TryParseStateAttribute(attribute.Name.NamespaceName, attribute.Name.LocalName, implicitProperties,
                        out var stateName, out var triggerProp, out var triggerVal, out var targetProp))
                    continue;
                if (context.NativePathQuery is { Members: { } members, ProbeMember: { } marker } query &&
                    targetProp == marker)
                {
                    CollectStateProperties(element, attribute.Name.Namespace, stateName, context, query, members);
                    continue;
                }
                if (IsTypedMarkupValue(element, attribute.Value))
                {
                    Report(attribute, "Inline state setter values must be literals or WPF resource references; use <tx:When> for bound state triggers.");
                    continue;
                }
                if (targetType is not null && triggerProp is "IsPressed" or "IsChecked" or "IsSelected" &&
                    TypeMemberFinder.FindProperty(targetType, triggerProp) is null)
                {
                    Report(attribute, $"State '{stateName}' requires a target with an '{triggerProp}' property.");
                    continue;
                }
                if (targetType is not null && !CanTarget(targetType, targetProp))
                {
                    Report(attribute, $"Cannot set '{targetProp}' on {targetType.Name}. Use a writable dependency property.");
                    continue;
                }
                entries ??= new List<StateEntry>();
                entries.Add(new StateEntry(attribute, triggerProp, triggerVal, targetProp));
            }
            if (entries is null) continue;

            // WPF ranks local values above Style triggers. A base value that cannot move into the
            // generated Style would silently disable its state setter, or fail when the view loads.
            if (FindUnsupportedBase(element, entries) is { } unsupported)
            {
                Report(unsupported.Source, unsupported.Message);
                continue;
            }

            if (WpfXmlNamespaces.IsTypedXaml(element.Name.NamespaceName) &&
                (element.Name.LocalName is "If" or "Switch" or "Await" ||
                 (element.Name.LocalName == "For" && element.Elements().Any(c => WpfXmlNamespaces.IsTypedXaml(c.Name.NamespaceName) && c.Name.LocalName == "Empty"))))
            {
                Report(entries[0].Attribute, "Inline state setters cannot be placed directly on control-flow elements that synthesize a host Style.");
                continue;
            }

            if (element.Elements().Any(child => child.Name.LocalName.EndsWith(".Style", StringComparison.Ordinal)))
            {
                Report(entries[0].Attribute, "Inline state setters cannot be combined with an explicit Style property element.");
                continue;
            }

            var prefix = element.GetPrefixOfNamespace(element.Name.Namespace);
            var xamlPrefix = element.GetPrefixOfNamespace(WpfXmlNamespaces.Xaml);
            var targetTypeMarkup = string.IsNullOrEmpty(prefix)
                ? element.Name.LocalName
                : string.IsNullOrEmpty(xamlPrefix)
                    ? prefix + ":" + element.Name.LocalName
                    : "{" + xamlPrefix + ":Type " + prefix + ":" + element.Name.LocalName + "}";

            var existingStyle = FindBase(element, "Style");
            if (existingStyle is not null && !IsValidBasedOnStyle(existingStyle.Value, context))
            {
                Report(existingStyle, "Inline state setters can only extend a StaticResource or x:Null Style; move DynamicResource or bound styles into an explicit Style.");
                continue;
            }

            var transitionAttr = element.Attributes().FirstOrDefault(a =>
                (WpfXmlNamespaces.IsTypedXaml(a.Name.NamespaceName) || (implicitProperties && a.Name.Namespace == XNamespace.None)) &&
                a.Name.LocalName == "Transition");
            string? transitionDuration = null;
            if (transitionAttr is not null)
            {
                if (!TryParseDuration(transitionAttr.Value, out transitionDuration))
                {
                    Report(transitionAttr, "Transition must be a positive duration such as 150ms, 0.2s, or 0:0:0.15.");
                    continue;
                }
            }

            plans.Add(new ElementPlan(element, targetTypeMarkup, existingStyle, transitionAttr, transitionDuration, entries));
        }
    }

    private (XObject Source, string Message)? FindUnsupportedBase(XElement element, List<StateEntry> entries)
    {
        foreach (var name in entries.Select(entry => entry.TargetProperty).Distinct(StringComparer.Ordinal))
        {
            if (element.Elements().FirstOrDefault(child => IsBaseProperty(child.Name.LocalName, name, element)) is { } value)
                return (value, $"Set {name} as an attribute when it also has an inline state setter. A property element would override the state.");
            if (FindBase(element, name) is { } attribute)
            {
                if (IsTypedMarkupValue(element, attribute.Value))
                    return (attribute, $"Typed bindings and expressions cannot be the base value of {name} beside an inline state setter. Move the trigger into an explicit Style.");
                if (attribute.Value.TrimStart().StartsWith("{", StringComparison.Ordinal) &&
                    MarkupParser.TryParseMarkupExtension(attribute.Value.Trim(), out var markup) &&
                    markup.Name.Substring(markup.Name.IndexOf(':') + 1) is "TemplateBinding" or "TemplateBindingExtension")
                    return (attribute, $"TemplateBinding cannot be the base value of {name} beside an inline state setter. Use a ControlTemplate trigger instead.");
            }
        }
        return null;
    }

    private XAttribute? FindBase(XElement element, string property) => element.Attributes().FirstOrDefault(attribute =>
        attribute.Name.Namespace == XNamespace.None &&
        (attribute.Name.LocalName == property || IsBaseProperty(attribute.Name.LocalName, property, element)));

    private bool IsBaseProperty(string name, string property, XElement element)
    {
        if (!name.EndsWith("." + property, StringComparison.Ordinal)) return false;
        var owner = name.Substring(0, name.Length - property.Length - 1);
        if (owner == element.Name.LocalName) return true;
        // Control.Background on a CheckBox sets the same property. The text properties also share theirs with TextElement/TextBlock.
        if (owner is "TextElement" or "TextBlock" && property is ("Foreground" or "FontFamily" or "FontSize" or "FontStretch" or "FontStyle" or "FontWeight"))
            return true;
        var defaultNs = element.GetDefaultNamespace().NamespaceName;
        return TypeResolver.ResolveTypeSymbol(element.Name.NamespaceName, element.Name.LocalName, ImmutableArray<string>.Empty, context) is { } type &&
            (TypeResolver.ResolveTypeSymbol(element.Name.NamespaceName, owner, ImmutableArray<string>.Empty, context) ??
             (defaultNs == WpfXmlNamespaces.Presentation
                ? TypeResolver.ResolveTypeSymbol(WpfXmlNamespaces.Presentation, owner, ImmutableArray<string>.Empty, context) : null)) is { } declaring &&
            TypeMemberFinder.IsSameOrDerivedFrom(type, declaring);
    }

    private bool CanTarget(INamedTypeSymbol type, string property)
    {
        if (WpfNativeCompactStyles.CanSet(type, property, context)) return true;
        // A generator can still add the field behind a property that is declared in this project.
        return property is not ("Name" or "Style") && TypeMemberFinder.FindProperty(type, property) is
            { SetMethod.DeclaredAccessibility: Accessibility.Public } member &&
            SymbolEqualityComparer.Default.Equals(member.ContainingAssembly, context.Compilation.Assembly);
    }

    internal static bool MayContainDeclaration(string text) =>
        text.IndexOf("Hover.", StringComparison.Ordinal) >= 0 ||
        text.IndexOf("Focus.", StringComparison.Ordinal) >= 0 ||
        text.IndexOf("Pressed.", StringComparison.Ordinal) >= 0 ||
        text.IndexOf("Disabled.", StringComparison.Ordinal) >= 0 ||
        text.IndexOf("Checked.", StringComparison.Ordinal) >= 0 ||
        text.IndexOf("Selected.", StringComparison.Ordinal) >= 0;

    internal static bool IsDeclaration(string xmlNamespace, string propertyName, bool implicitProperties = true) =>
        TryParseStateAttribute(xmlNamespace, propertyName, implicitProperties, out _, out _, out _, out _);

    internal static bool IsStatePrefix(string stateName) =>
        stateName is "Hover" or "Focus" or "Pressed" or "Disabled" or "Checked" or "Selected";

    private static bool IsTypedMarkupValue(XElement element, string raw)
    {
        var trimmed = raw.TrimStart();
        if (trimmed.Length < 3 || trimmed[0] != '{' || trimmed[1] == '}') return false;
        var i = 1;
        while (i < trimmed.Length && char.IsWhiteSpace(trimmed[i])) i++;
        var start = i;
        while (i < trimmed.Length && !char.IsWhiteSpace(trimmed[i]) && trimmed[i] != '}' && trimmed[i] != ',') i++;
        if (i <= start) return false;
        var head = trimmed.Substring(start, i - start);
        if (head.StartsWith("=", StringComparison.Ordinal))
            return true;
        var colon = head.IndexOf(':');
        if (colon > 0)
        {
            var nsPrefix = head.Substring(0, colon);
            return element.GetNamespaceOfPrefix(nsPrefix) is { } ns
                ? WpfXmlNamespaces.IsTypedXaml(ns.NamespaceName)
                : nsPrefix is "tx" or "wx";
        }
        if (head.EndsWith("Extension", StringComparison.Ordinal))
            head = head.Substring(0, head.Length - "Extension".Length);
        return head is "Bind" or "Expression" or "Visible" or "Not" or "Call" or "Handler" or "Format" or "Async" or "Resource" or "TemplateBind" or "Control" or "Error";
    }

    internal static bool TryParseStateAttribute(string xmlNamespace, string localName, bool implicitProperties,
        out string stateName, out string triggerProperty, out string triggerValue, out string targetProperty)
    {
        stateName = string.Empty;
        triggerProperty = string.Empty;
        triggerValue = string.Empty;
        targetProperty = string.Empty;

        var isTypedNs = WpfXmlNamespaces.IsTypedXaml(xmlNamespace);
        var isDefaultOrNone = string.IsNullOrEmpty(xmlNamespace) || xmlNamespace == WpfXmlNamespaces.Presentation;
        if (!isTypedNs && !(implicitProperties && isDefaultOrNone))
            return false;

        var dot = localName.IndexOf('.');
        if (dot <= 0 || dot >= localName.Length - 1)
            return false;

        var state = localName.Substring(0, dot);
        var prop = localName.Substring(dot + 1);
        if (prop.IndexOf('.') >= 0)
            return false;

        switch (state)
        {
            case "Hover":
                triggerProperty = "IsMouseOver";
                triggerValue = "True";
                break;
            case "Focus":
                if (prop == "When") return false;
                triggerProperty = "IsKeyboardFocusWithin";
                triggerValue = "True";
                break;
            case "Pressed":
                triggerProperty = "IsPressed";
                triggerValue = "True";
                break;
            case "Disabled":
                triggerProperty = "IsEnabled";
                triggerValue = "False";
                break;
            case "Checked":
                triggerProperty = "IsChecked";
                triggerValue = "True";
                break;
            case "Selected":
                triggerProperty = "IsSelected";
                triggerValue = "True";
                break;
            default:
                return false;
        }

        stateName = state;
        targetProperty = prop;
        return true;
    }

    private static void CollectStateProperties(XElement element, XNamespace attributeNamespace, string stateName,
        BindingContext context, WpfNativePathQuery query, ImmutableSortedSet<string>.Builder members)
    {
        var target = TypeResolver.ResolveTypeSymbol(element.Name.NamespaceName, element.Name.LocalName,
            ImmutableArray<string>.Empty, context);
        if (target is null) return;
        foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(target))
        foreach (var property in type.GetMembers().OfType<IPropertySymbol>())
        {
            if (property.IsStatic || !property.CanBeReferencedByName ||
                property.GetMethod?.DeclaredAccessibility != Accessibility.Public ||
                property.Name == "DataContext" ||
                !property.Name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            if (stateName == "Focus" && property.Name == "When") continue;
            var existingName = stateName + "." + property.Name;
            if (element.Attribute(attributeNamespace + existingName) is not null ||
                element.Attribute(existingName) is not null)
                continue;
            if (WpfNativeCompactStyles.CanSet(target, property.Name, context))
                members.Add(property.Name);
        }
    }

    internal void Apply()
    {
        foreach (var plan in plans)
        {
            var element = plan.Element;
            var style = new XElement(Presentation + "Style",
                new XAttribute("TargetType", plan.TargetTypeMarkup));

            if (plan.ExistingStyleAttr is not null)
            {
                style.Add(new XAttribute("BasedOn", plan.ExistingStyleAttr.Value));
                plan.ExistingStyleAttr.Remove();
            }
            else WpfNativeImplicitStyle.Extend(style, element, context);

            // Move any matching local base attributes into base Style Setters so WPF
            // dependency property value precedence lets the Style.Triggers override them.
            var duration = plan.TransitionDuration;
            plan.TransitionAttr?.Remove();

            var targetedProperties = new HashSet<string>(plan.Entries.Select(e => e.TargetProperty), StringComparer.Ordinal);
            var baseFiniteDoubles = new HashSet<string>(StringComparer.Ordinal);
            var mutableBrushProps = new HashSet<string>(StringComparer.Ordinal);
            if (duration is not null)
            {
                foreach (var propName in targetedProperties)
                {
                    var baseAttr = FindBase(element, propName);
                    if (baseAttr is null) continue;
                    if (IsBrushProperty(propName) && IsLiteralColor(baseAttr.Value) &&
                        plan.Entries.Where(e => e.TargetProperty == propName).All(e => IsLiteralColor(e.Attribute.Value)))
                    {
                        mutableBrushProps.Add(propName);
                    }
                    else if (IsDoubleProperty(propName) && IsFiniteDouble(baseAttr.Value))
                    {
                        baseFiniteDoubles.Add(propName);
                    }
                }
            }

            foreach (var propName in targetedProperties)
            {
                var baseAttr = FindBase(element, propName);
                if (baseAttr is not null)
                {
                    if (mutableBrushProps.Contains(propName))
                    {
                        // Keep a local mutable SolidColorBrush on the element (Style.Setter.Value freezes
                        // Freezables on Style.Seal(), which would break ColorAnimation on Background.Color).
                        element.AddFirst(new XElement(element.Name.Namespace + (element.Name.LocalName + "." + propName),
                            new XElement(Presentation + "SolidColorBrush",
                                new XAttribute("Color", baseAttr.Value.Trim()))));
                    }
                    else
                    {
                        style.Add(new XElement(Presentation + "Setter",
                            new XAttribute("Property", propName),
                            new XAttribute("Value", baseAttr.Value)));
                    }
                    baseAttr.Remove();
                }
            }

            var attachedNs = element.GetDefaultNamespace() == Presentation ? XNamespace.None : Presentation;
            var triggersElement = new XElement(Presentation + "Style.Triggers");
            foreach (var group in plan.Entries.GroupBy(e => (e.TriggerProperty, e.TriggerValue)))
            {
                var trigger = new XElement(Presentation + "Trigger",
                    new XAttribute("Property", group.Key.TriggerProperty),
                    new XAttribute("Value", group.Key.TriggerValue));

                List<XElement>? enterAnims = null;
                List<XElement>? exitAnims = null;

                foreach (var entry in group)
                {
                    if (duration is not null && IsDoubleProperty(entry.TargetProperty) &&
                        (!RequiresExplicitBaseDouble(entry.TargetProperty) || baseFiniteDoubles.Contains(entry.TargetProperty)) &&
                        IsFiniteDouble(entry.Attribute.Value))
                    {
                        enterAnims ??= new List<XElement>();
                        exitAnims ??= new List<XElement>();
                        enterAnims.Add(CreateDoubleAnimation(attachedNs, entry.TargetProperty, entry.Attribute.Value.Trim(), duration));
                        exitAnims.Add(CreateDoubleAnimation(attachedNs, entry.TargetProperty, null, duration));
                    }
                    else if (duration is not null && mutableBrushProps.Contains(entry.TargetProperty) &&
                        IsLiteralColor(entry.Attribute.Value))
                    {
                        enterAnims ??= new List<XElement>();
                        exitAnims ??= new List<XElement>();
                        var propPath = entry.TargetProperty + ".Color";
                        enterAnims.Add(CreateColorAnimation(attachedNs, propPath, entry.Attribute.Value.Trim(), duration));
                        exitAnims.Add(CreateColorAnimation(attachedNs, propPath, null, duration));
                    }
                    else
                    {
                        trigger.Add(new XElement(Presentation + "Setter",
                            new XAttribute("Property", entry.TargetProperty),
                            new XAttribute("Value", entry.Attribute.Value)));
                    }
                    entry.Attribute.Remove();
                }

                if (enterAnims is not null && exitAnims is not null)
                {
                    trigger.Add(new XElement(Presentation + "Trigger.EnterActions",
                        new XElement(Presentation + "BeginStoryboard",
                            new XElement(Presentation + "Storyboard", enterAnims))));
                    trigger.Add(new XElement(Presentation + "Trigger.ExitActions",
                        new XElement(Presentation + "BeginStoryboard",
                            new XElement(Presentation + "Storyboard", exitAnims))));
                }
                triggersElement.Add(trigger);
            }
            style.Add(triggersElement);

            var stylePropElement = new XElement(element.Name.Namespace + (element.Name.LocalName + ".Style"), style);
            // Owner resources must precede references from BasedOn or inline setters.
            if (element.Elements().FirstOrDefault(e => e.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal)) is { } resources)
                resources.AddAfterSelf(stylePropElement);
            else
                element.AddFirst(stylePropElement);
        }
    }

    private static XElement CreateDoubleAnimation(XNamespace attachedNs, string propertyPath, string? toValue, string duration)
    {
        var anim = new XElement(Presentation + "DoubleAnimation",
            new XAttribute(attachedNs + "Storyboard.TargetProperty", propertyPath),
            new XAttribute("Duration", duration));
        if (toValue is not null)
            anim.Add(new XAttribute("To", toValue));
        anim.Add(new XElement(Presentation + "DoubleAnimation.EasingFunction",
            new XElement(Presentation + "CubicEase", new XAttribute("EasingMode", "EaseOut"))));
        return anim;
    }

    private static XElement CreateColorAnimation(XNamespace attachedNs, string propertyPath, string? toColor, string duration)
    {
        var anim = new XElement(Presentation + "ColorAnimation",
            new XAttribute(attachedNs + "Storyboard.TargetProperty", propertyPath),
            new XAttribute("Duration", duration));
        // Without To, an exit animates back to the value beneath it. That can be another active state.
        if (toColor is not null)
            anim.Add(new XAttribute("To", toColor));
        anim.Add(new XElement(Presentation + "ColorAnimation.EasingFunction",
            new XElement(Presentation + "CubicEase", new XAttribute("EasingMode", "EaseOut"))));
        return anim;
    }

    private static bool IsDoubleProperty(string name) =>
        name is "Opacity" or "Width" or "Height" or "FontSize" or "MinWidth" or "MinHeight" or "MaxWidth" or "MaxHeight";

    private static bool RequiresExplicitBaseDouble(string name) =>
        name is "Width" or "Height" or "MaxWidth" or "MaxHeight";

    private static bool IsFiniteDouble(string raw) =>
        double.TryParse(raw.Trim(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var value) &&
        !double.IsInfinity(value) && !double.IsNaN(value);

    private static readonly MarkupExpressionParser MarkupParser = new();

    private static bool IsValidBasedOnStyle(string raw, BindingContext context)
    {
        var trimmed = raw.Trim();
        if (trimmed.Length == 0 || trimmed[0] != '{' || trimmed.StartsWith("{}", StringComparison.Ordinal))
            return false;
        if (!MarkupParser.TryParseMarkupExtension(trimmed, out var ext))
            return false;
        var kind = WpfMarkupExtensionSemantics.Classify(ext.Name, context);
        return kind is XamlMarkupExtensionKind.StaticResource or XamlMarkupExtensionKind.Null;
    }

    private static bool IsBrushProperty(string name) =>
        name is "Background" or "Foreground" or "BorderBrush" or "Fill" or "Stroke";

    private static bool IsLiteralColor(string raw)
    {
        var value = raw.Trim();
        if (value.Length == 0 || value[0] == '{') return false;
        if (value[0] == '#')
            return (value.Length is 4 or 5 or 7 or 9) && value.Skip(1).All(Uri.IsHexDigit);
        return value.All(char.IsLetter);
    }

    private static bool TryParseDuration(string raw, out string? wpfDuration)
    {
        wpfDuration = null;
        var text = raw.Trim();
        if (text.Length == 0) return false;
        if (text.EndsWith("ms", StringComparison.OrdinalIgnoreCase))
        {
            if (double.TryParse(text.Substring(0, text.Length - 2).Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var ms) && ms > 0 && ms <= 60_000)
            {
                wpfDuration = TimeSpan.FromMilliseconds(ms).ToString("c", System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
            return false;
        }
        if (text.EndsWith("s", StringComparison.OrdinalIgnoreCase))
        {
            if (double.TryParse(text.Substring(0, text.Length - 1).Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var sec) && sec > 0 && sec <= 60)
            {
                wpfDuration = TimeSpan.FromSeconds(sec).ToString("c", System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
            return false;
        }
        if (TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var ts) && ts > TimeSpan.Zero)
        {
            wpfDuration = ts.ToString("c", System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }
        return false;
    }

    private void Report(XObject source, string message)
    {
        var line = (IXmlLineInfo)source;
        var lineNum = line.HasLineInfo() ? line.LineNumber : 1;
        var colNum = line.HasLineInfo() ? line.LinePosition : 1;
        var diagnostic = new DiagnosticInfo("TX0226", message, context.Document.FilePath, lineNum, colNum, true);
        context.Diagnostics.Add(diagnostic);
        if (source is XAttribute { Value.Length: > 0 } attribute)
            context.RecordAttributeValueSpan?.Invoke(diagnostic, new XamlPropertyAssignment(
                attribute.Name.LocalName, attribute.Name.NamespaceName, attribute.Value, true, lineNum, colNum),
                new Microsoft.CodeAnalysis.Text.TextSpan(0, attribute.Value.Length));
    }
}
