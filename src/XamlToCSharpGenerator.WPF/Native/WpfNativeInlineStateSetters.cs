using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Parsing;

namespace XamlToCSharpGenerator.WPF.Native;

/// <summary>Expands inline state attributes (Hover.*, Focus.*, Pressed.*, Disabled.*, Checked.*, Selected.*) into native WPF Style triggers.</summary>
internal sealed class WpfNativeInlineStateSetters
{
    private static readonly XNamespace Presentation = WpfXmlNamespaces.Presentation;

    private readonly BindingContext context;
    private readonly List<ElementPlan> plans = new();

    private sealed record StateEntry(XAttribute Attribute, string TriggerProperty, string TriggerValue, string TargetProperty);
    private sealed record ElementPlan(XElement Element, string TargetTypeMarkup, XAttribute? ExistingStyleAttr, List<StateEntry> Entries);

    internal WpfNativeInlineStateSetters(XElement root, ImmutableHashSet<string> ignoredNamespaces,
        BindingContext context, bool implicitProperties, CancellationToken cancellationToken)
    {
        this.context = context;
        foreach (var element in root.DescendantsAndSelf())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (element.AncestorsAndSelf().Any(node => ignoredNamespaces.Contains(node.Name.NamespaceName)))
                continue;

            List<StateEntry>? entries = null;
            foreach (var attribute in element.Attributes())
            {
                if (!TryParseStateAttribute(attribute.Name.NamespaceName, attribute.Name.LocalName, implicitProperties,
                        out var triggerProp, out var triggerVal, out var targetProp))
                    continue;
                entries ??= new List<StateEntry>();
                entries.Add(new StateEntry(attribute, triggerProp, triggerVal, targetProp));
            }
            if (entries is null) continue;

            var styleElementName = element.Name.LocalName + ".Style";
            if (element.Elements().Any(child => child.Name.LocalName == styleElementName && child.Name.Namespace == element.Name.Namespace))
            {
                Report(entries[0].Attribute, "Inline state setters cannot be combined with an explicit Style property element.");
                continue;
            }

            var prefix = element.Name.Namespace == Presentation
                ? null
                : element.GetPrefixOfNamespace(element.Name.Namespace);
            var targetTypeMarkup = string.IsNullOrEmpty(prefix)
                ? element.Name.LocalName
                : "{x:Type " + prefix + ":" + element.Name.LocalName + "}";

            var existingStyle = element.Attributes()
                .FirstOrDefault(a => a.Name.Namespace == XNamespace.None && a.Name.LocalName == "Style");

            plans.Add(new ElementPlan(element, targetTypeMarkup, existingStyle, entries));
        }
    }

    internal static bool IsDeclaration(string xmlNamespace, string propertyName, bool implicitProperties = true) =>
        TryParseStateAttribute(xmlNamespace, propertyName, implicitProperties, out _, out _, out _);

    private static bool TryParseStateAttribute(string xmlNamespace, string localName, bool implicitProperties,
        out string triggerProperty, out string triggerValue, out string targetProperty)
    {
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

        targetProperty = prop;
        return true;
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

            // Move any matching local base attributes into base Style Setters so WPF
            // dependency property value precedence lets the Style.Triggers override them.
            var targetedProperties = new HashSet<string>(plan.Entries.Select(e => e.TargetProperty), StringComparer.Ordinal);
            foreach (var propName in targetedProperties)
            {
                var baseAttr = element.Attributes()
                    .FirstOrDefault(a => a.Name.Namespace == XNamespace.None && a.Name.LocalName == propName);
                if (baseAttr is not null)
                {
                    style.Add(new XElement(Presentation + "Setter",
                        new XAttribute("Property", propName),
                        new XAttribute("Value", baseAttr.Value)));
                    baseAttr.Remove();
                }
            }

            var triggersElement = new XElement(Presentation + "Style.Triggers");
            foreach (var group in plan.Entries.GroupBy(e => (e.TriggerProperty, e.TriggerValue)))
            {
                var trigger = new XElement(Presentation + "Trigger",
                    new XAttribute("Property", group.Key.TriggerProperty),
                    new XAttribute("Value", group.Key.TriggerValue));
                foreach (var entry in group)
                {
                    trigger.Add(new XElement(Presentation + "Setter",
                        new XAttribute("Property", entry.TargetProperty),
                        new XAttribute("Value", entry.Attribute.Value)));
                    entry.Attribute.Remove();
                }
                triggersElement.Add(trigger);
            }
            style.Add(triggersElement);

            var stylePropElement = new XElement(element.Name.Namespace + (element.Name.LocalName + ".Style"), style);
            element.AddFirst(stylePropElement);
        }
    }

    private void Report(XObject source, string message)
    {
        var line = (IXmlLineInfo)source;
        context.Diagnostics.Add(new DiagnosticInfo("TX0226", message, context.Document.FilePath,
            line.HasLineInfo() ? line.LineNumber : 1, line.HasLineInfo() ? line.LinePosition : 1, true));
    }
}
