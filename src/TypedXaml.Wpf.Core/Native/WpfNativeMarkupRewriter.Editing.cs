using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    private Dictionary<string, int>? shortcuts;

    private XName ResolvedName(XAttribute attribute) => ImplicitProperties?.NameOf(attribute) ?? attribute.Name;

    // Apply before binding any property, independent of the attribute order.
    internal BindingContext ApplyLiveEditing(XamlObjectNode node, BindingContext context)
    {
        bool seen = false;
        foreach (var assignment in node.PropertyAssignments)
        {
            if (assignment.PropertyName is not ("LiveEditing" or "Grid.LiveEditing" or "Scope.LiveEditing")) continue;
            if (!attributes.TryGetValue((assignment.Line, assignment.Column), out var matches) || matches.Length != 1)
                continue;
            var attribute = matches[0];
            var name = ResolvedName(attribute);
            if (!WpfXmlNamespaces.IsTypedXaml(name.NamespaceName) ||
                name.LocalName is not ("Grid.LiveEditing" or "Scope.LiveEditing")) continue;
            var grid = name.LocalName == "Grid.LiveEditing";
            var owner = attribute.Parent!;
            if (!context.Document.IsClassBacked || assignment.Condition is not null ||
                (grid ? owner.Name != XName.Get("Grid", WpfXmlNamespaces.Presentation) : owner != root))
                Report(context, assignment.Line, assignment.Column, grid
                    ? "Use tx:Grid.LiveEditing on a Grid in a class-backed view."
                    : "Use tx:Scope.LiveEditing on a class-backed view root.");
            else if (seen || owner == root && context.NativeBindingDefaults.UpdateSourceTrigger is not null)
                Report(context, assignment.Line, assignment.Column, "Choose one LiveEditing or DefaultUpdateSourceTrigger setting for this element.");
            else if (!bool.TryParse(attribute.Value, out var enabled))
                Report(context, assignment.Line, assignment.Column, "LiveEditing requires True or False.");
            else
                context = context.WithLiveEditing(enabled);
            seen = true;
            attribute.Remove();
        }
        return context;
    }

    private void ShowShortcut(XamlPropertyAssignment assignment, BindingContext context)
    {
        if (!attributes.TryGetValue((assignment.Line, assignment.Column), out var matches) ||
            matches.Length != 1 || matches[0].Parent is not { } button ||
            !bool.TryParse(assignment.Value, out var enabled))
        {
            Report(context, assignment.Line, assignment.Column, "Button.ShowShortcut requires True or False.");
            return;
        }

        var attribute = matches[0];
        if (!enabled)
        {
            attribute.Remove();
            return;
        }
        var shortcut = button.Attributes().FirstOrDefault(a =>
            ResolvedName(a) == XName.Get("Button.Shortcut", WpfXmlNamespaces.TypedXaml));
        if (shortcut is null || button.Attributes().Any(a => a.Name.LocalName is "ToolTip" or "ToolTipService.ToolTip" or "FrameworkElement.ToolTip" or "Button.ToolTip" or "ButtonBase.ToolTip") ||
            button.Elements().Any(e => e.Name.LocalName.EndsWith(".ToolTip", StringComparison.Ordinal)))
        {
            Report(context, assignment.Line, assignment.Column, "ShowShortcut requires Shortcut and cannot replace a local ToolTip.");
            return;
        }
        attribute.Value = shortcut.Value.Trim();
        QueuePropertyAttribute(assignment, context, XName.Get("ToolTip"));
    }

    private void CheckShortcut(XamlPropertyAssignment assignment, string gesture, BindingContext context)
    {
        if (!attributes.TryGetValue((assignment.Line, assignment.Column), out var matches) || matches.Length != 1 ||
            matches[0].Parent!.Ancestors().Any(e => e.Name.LocalName is "ControlTemplate" or "DataTemplate" or
                "HierarchicalDataTemplate" or "Template" or "ResourceDictionary" or "ContextMenu" or "Popup" ||
                e.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal))) return;

        var keys = gesture.Split('+').Select(part => part.Trim().ToUpperInvariant()).ToArray();
        for (int i = 0; i < keys.Length - 1; i++)
            if (keys[i] == "CONTROL") keys[i] = "CTRL";
        Array.Sort(keys, 0, keys.Length - 1, StringComparer.Ordinal);
        var key = keys[keys.Length - 1];
        if (key.Length == 1 && char.IsDigit(key[0])) keys[keys.Length - 1] = "D" + key;
        var canonical = string.Join("+", keys);
        shortcuts ??= new(StringComparer.Ordinal);
        if (shortcuts.TryGetValue(canonical, out var firstLine))
            context.Diagnostics.Add(new DiagnosticInfo("TX0237",
                $"Shortcut '{gesture}' is also assigned to a button on line {firstLine}. Use distinct shortcuts when both buttons can be active.",
                context.Document.FilePath, assignment.Line, assignment.Column, false));
        else shortcuts.Add(canonical, assignment.Line);
    }
}
