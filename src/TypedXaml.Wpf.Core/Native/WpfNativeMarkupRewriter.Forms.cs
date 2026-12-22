using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    private sealed class Field
    {
        internal XAttribute? Label;
        internal XAttribute? Validation;
        internal XAttribute? Required;
        internal bool Left;
    }

    private Dictionary<XElement, Field>? fields;

    private void QueueField(XamlPropertyAssignment assignment, BindingContext context)
    {
        if (!attributes.TryGetValue((assignment.Line, assignment.Column), out var matches) || matches.Length != 1 ||
            matches[0].Parent is not { Parent: not null } box || box.Attribute(XName.Get("Key", WpfXmlNamespaces.Xaml)) is not null)
        {
            Report(context, assignment.Line, assignment.Column, "Use field options on a TextBox, ComboBox or DatePicker in the visual tree.");
            return;
        }

        fields ??= new();
        if (!fields.TryGetValue(box, out var field)) fields.Add(box, field = new Field());
        var option = assignment.PropertyName.Substring(assignment.PropertyName.IndexOf('.') + 1);
        switch (option)
        {
            case "Label" when field.Label is null: field.Label = matches[0]; break;
            case "ShowValidation" when field.Validation is null: field.Validation = matches[0]; break;
            case "Required" when field.Required is null: field.Required = matches[0]; break;
            default: Report(context, assignment.Line, assignment.Column, "Specify " + assignment.PropertyName + " only once."); break;
        }
    }

    internal bool AlignFieldLabels(IEnumerable<XElement> children)
    {
        if (fields is null) return false;
        var any = false;
        foreach (var child in children)
        {
            if (!fields.TryGetValue(child, out var field) || field.Label is null) continue;
            field.Left = true;
            any = true;
        }
        return any;
    }

    // Wrap after Grid and StackPanel lowering. Keep the authored input and its
    // source coordinates intact, including its name, validation and focus behavior.
    internal void ApplyFormFields(BindingContext context)
    {
        if (fields is null) return;
        XNamespace wpf = WpfXmlNamespaces.Presentation;
        XNamespace x = WpfXmlNamespaces.Xaml;
        var names = new HashSet<string>(root.DescendantsAndSelf().Attributes()
            .Where(a => a.Name == x + "Name" || a.Name == "Name").Select(a => a.Value), StringComparer.Ordinal);
        var view = context.Compilation.GetTypeByMetadataName(context.Document.ClassFullName!);
        var serial = 0;
        foreach (var pair in fields)
        {
            var box = pair.Key;
            var field = pair.Value;
            var show = field.Validation is not null && bool.Parse(field.Validation.Value);
            var required = field.Required is not null && bool.Parse(field.Required.Value);
            if (required && field.Label is null)
            {
                var location = Location(field.Required!);
                Report(context, location.Line, location.Column, "Required=True requires a Label on the same field.");
                continue;
            }
            field.Required?.Remove();
            field.Validation?.Remove();
            field.Label?.Remove();
            if (field.Label is null && !show) continue;
            var name = (string?)box.Attribute(x + "Name") ?? (string?)box.Attribute("Name");
            if (name is null)
            {
                do name = "__txField" + (++serial).ToString(CultureInfo.InvariantCulture);
                while (!names.Add(name) || view?.GetMembers(name).Length > 0);
                box.SetAttributeValue("Name", name);
            }

            var prefix = box.GetDefaultNamespace() == wpf ? "" : Qualify(wpf.NamespaceName) + ":";
            string FromField(string path) => "{" + prefix + "Binding ElementName=" + name +
                (path.Length == 0 ? "" : ", Path=" + path) + "}";
            var attached = prefix.Length == 0 ? XNamespace.None : wpf;
            const string requiredProperty = "AutomationProperties.IsRequiredForForm";
            if (required && box.Attribute(requiredProperty) is null && box.Attribute(wpf + requiredProperty) is null &&
                box.Element(wpf + requiredProperty) is null)
                box.SetAttributeValue(attached + requiredProperty, true);
            var panel = new XElement(wpf + (field.Left ? "Grid" : "StackPanel"), new XAttribute("Visibility", FromField("Visibility")));
            // Keep locally declared resource prefixes in scope for both the label and the input.
            foreach (var declaration in box.Attributes().Where(a => a.IsNamespaceDeclaration).ToArray())
            {
                declaration.Remove();
                panel.Add(declaration);
            }

            static bool IsPlacement(XName property) =>
                (property.Namespace == XNamespace.None || property.NamespaceName == WpfXmlNamespaces.Presentation) &&
                property.LocalName is "Grid.Row" or "Grid.Column" or "Grid.RowSpan" or "Grid.ColumnSpan"
                    or "DockPanel.Dock" or "Panel.ZIndex" or "Canvas.Left" or "Canvas.Top" or "Canvas.Right" or "Canvas.Bottom";

            // Bindings must keep their original DataContext and RelativeSource Self.
            // Forward the resolved attached value, leaving a bound Margin on the input.
            void ForwardPlacement(XName property)
            {
                var target = attached + property.LocalName;
                panel.SetAttributeValue(target, FromField("(" + prefix + property.LocalName + ")"));
            }

            foreach (var a in box.Attributes().Where(a => a.Name == "Margin" || IsPlacement(a.Name)).ToArray())
            {
                if (WpfMarkupExtensionSemantics.IsMarkupAttribute(a.Value))
                {
                    if (IsPlacement(a.Name)) ForwardPlacement(a.Name);
                    continue;
                }
                a.Remove();
                panel.Add(a);
            }
            foreach (var p in box.Elements().Where(p => IsPlacement(p.Name) ||
                p.Name == wpf + (box.Name.LocalName + ".Margin") || p.Name == wpf + "FrameworkElement.Margin").ToArray())
            {
                if (p.HasElements)
                {
                    if (IsPlacement(p.Name)) ForwardPlacement(p.Name);
                    continue;
                }
                p.Remove();
                if (!IsPlacement(p.Name)) p.Name = wpf + (panel.Name.LocalName + ".Margin");
                panel.Add(p);
            }
            box.ReplaceWith(panel);
            if (field.Left)
                panel.Add(new XElement(wpf + "Grid.ColumnDefinitions",
                    new XElement(wpf + "ColumnDefinition", new XAttribute("Width", "Auto"), new XAttribute("SharedSizeGroup", "__txLabel")),
                    new XElement(wpf + "ColumnDefinition", new XAttribute("Width", "*"))));
            if (field.Label is { } label)
            {
                var caption = new XElement(wpf + "Label", new XAttribute("Content", label.Value), new XAttribute("Target", FromField("")));
                if (required)
                    caption = new XElement(wpf + "StackPanel", new XAttribute("Orientation", "Horizontal"),
                        new XAttribute("VerticalAlignment", "Top"), caption,
                        new XElement(wpf + "TextBlock", new XAttribute("Text", "*"), new XAttribute("VerticalAlignment", "Center"),
                            new XAttribute("Margin", "0,0,5,0")));
                panel.Add(caption);
            }
            if (field.Left)
            {
                var editor = new XElement(wpf + "StackPanel", new XAttribute(attached + "Grid.Column", 1));
                panel.Add(editor);
                panel = editor;
            }
            panel.Add(box);
            if (!show) continue;

            XElement Setter(string property, string value) =>
                new(wpf + "Setter", new XAttribute("Property", property), new XAttribute("Value", value));
            var validation = prefix + "Validation.";
            var trigger = new XElement(wpf + "DataTrigger",
                new XAttribute("Binding", FromField("(" + validation + "HasError)")), new XAttribute("Value", "True"),
                Setter("Visibility", "Visible"), Setter("Text", FromField("(" + validation + "Errors)[0].ErrorContent")));
            var style = new XElement(wpf + "Style", new XAttribute("TargetType", prefix + "TextBlock"),
                Setter("Visibility", "Collapsed"), new XElement(wpf + "Style.Triggers", trigger));
            panel.Add(new XElement(wpf + "TextBlock", new XAttribute("TextWrapping", "Wrap"),
                new XElement(wpf + "TextBlock.Style", style)));
        }
    }

    internal void AttachResponsiveGrid(XElement grid, BindingContext context, double width, double rowGap, double? fitColumnGap)
    {
        // Preview the initial tracks. Designer snapshots have no generated SizeChanged handler.
        if (IsDesignerPreview) return;
        behaviorOwner ??= "__WXSG_Controls_" + WpfNativeBindingCompiler.Identity(context.Document);
        var feature = fitColumnGap.HasValue ? WpfControlBehavior.MinColumnWidth : WpfControlBehavior.StackBelow;
        behaviors |= feature;
        var ns = "clr-namespace:" + context.Document.ClassNamespace;
        Qualify(ns);
        var settings = width.ToString("R", CultureInfo.InvariantCulture) + ";" + rowGap.ToString("R", CultureInfo.InvariantCulture);
        if (fitColumnGap.HasValue) settings += ";" + fitColumnGap.Value.ToString("R", CultureInfo.InvariantCulture);
        grid.SetAttributeValue(XName.Get(behaviorOwner + "." + feature, ns), settings);
    }

    private static bool TryParseShortcut(string value, BindingContext context, out string canonical)
    {
        canonical = string.Empty;
        var tokens = value.Split('+');
        var modifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in tokens.Take(tokens.Length - 1))
        {
            var modifier = token.Trim().ToUpperInvariant();
            if (modifier == "CONTROL") modifier = "CTRL";
            if (modifier is not ("CTRL" or "ALT" or "SHIFT" or "WIN") || !modifiers.Add(modifier)) return false;
        }

        var key = tokens[tokens.Length - 1].Trim().ToUpperInvariant();
        // WPF exposes modifier keys in Key, but rejects gestures such as
        // Ctrl+LeftCtrl when KeyGestureConverter constructs them on Loaded.
        if (key is "" or "NONE" or "SYSTEM" or "IMEPROCESSED" or "DEADCHARPROCESSED" or
            "LEFTCTRL" or "RIGHTCTRL" or "LEFTALT" or "RIGHTALT" or "LWIN" or "RWIN" or
            "LEFTSHIFT" or "RIGHTSHIFT") return false;
        if (key.Length == 1 && key[0] is >= '0' and <= '9') key = "D" + key;
        if (modifiers.Count == 0 || modifiers.Count == 1 && modifiers.Contains("SHIFT"))
            if (key.Length == 1 || (key.Length == 2 && key[0] == 'D' && char.IsDigit(key[1])) ||
                key == "SPACE" || key.StartsWith("OEM", StringComparison.Ordinal) || key.StartsWith("NUMPAD", StringComparison.Ordinal))
                return false;
        var keys = context.Compilation.GetTypeByMetadataName("System.Windows.Input.Key");
        if (keys?.GetMembers().FirstOrDefault(m => m.IsStatic && string.Equals(m.Name, key, StringComparison.OrdinalIgnoreCase))
            is not Microsoft.CodeAnalysis.IFieldSymbol { ConstantValue: int keyValue }) return false;

        // WPF compares the numeric key, so Enter and Return share a gesture.
        canonical = string.Join("+", modifiers.OrderBy(m => m, StringComparer.Ordinal)) + "+" + keyValue.ToString(CultureInfo.InvariantCulture);
        return true;
    }
}
