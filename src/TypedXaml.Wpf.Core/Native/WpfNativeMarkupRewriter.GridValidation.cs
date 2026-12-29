using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    private Dictionary<XElement, bool>? gridValidation;

    private void QueueGridValidation(XamlPropertyAssignment assignment, BindingContext context)
    {
        if (assignment.Condition is not null) return;
        if (!bool.TryParse(assignment.Value, out var enabled) ||
            !attributes.TryGetValue((assignment.Line, assignment.Column), out var source) ||
            source.Length != 1 || source[0].Parent is not { } grid)
        {
            Report(context, assignment.Line, assignment.Column, "tx:DataGrid.ShowValidation requires True or False.");
            return;
        }
        gridValidation ??= new();
        if (gridValidation.ContainsKey(grid))
        {
            Report(context, assignment.Line, assignment.Column, "Specify DataGrid.ShowValidation only once on the same element.");
            return;
        }
        gridValidation.Add(grid, enabled);
        source[0].Remove();
    }

    // WPF owns validation, cancellation and recycling. A trigger creates the two
    // message bindings only while the generated editor actually has an error.
    private void ApplyGridValidation()
    {
        if (gridValidation is null || IsDesignerPreview) return;
        XNamespace wpf = WpfXmlNamespaces.Presentation;
        // Conversion errors stay on the editor. A setter can reject the row after
        // WPF has already discarded that editor, so surface row errors as well.
        foreach (var pair in gridValidation)
        {
            var grid = pair.Key;
            if (!pair.Value) continue;
            // An implicit row style yields to RowStyle/ItemContainerStyle from
            // the grid, including setters in application-defined grid styles.
            var resources = grid.Elements().FirstOrDefault(e =>
                e.Name.Namespace == wpf && e.Name.LocalName.EndsWith(".Resources", System.StringComparison.Ordinal));
            if (resources is null)
            {
                resources = new XElement(wpf + "DataGrid.Resources");
                grid.AddFirst(resources);
            }
            var dictionary = resources.Element(wpf + "ResourceDictionary") ?? resources;
            if (dictionary.Attribute("Source") is not null || dictionary.Elements().Any(element =>
                    element.Name == wpf + "Style" &&
                    (element.Attribute(XName.Get("Key", WpfXmlNamespaces.Xaml)) is not { } keyAttr
                        ? IsDataGridRowTargetType((string?)element.Attribute("TargetType"))
                        : IsDataGridRowTargetType(keyAttr.Value))))
                continue;
            var rowStyle = new XElement(wpf + "Style",
                new XAttribute("xmlns", wpf.NamespaceName), new XAttribute(XNamespace.Xmlns + "x", WpfXmlNamespaces.Xaml),
                new XAttribute("TargetType", "DataGridRow"),
                new XAttribute("BasedOn", "{StaticResource {x:Type DataGridRow}}"));
            AddFeedback(rowStyle);
            dictionary.Add(rowStyle);
        }
        if (compactColumns is null) return;
        foreach (var entry in compactColumns)
        {
            var column = entry.Column;
            if (entry.IsReadOnly || column.Parent?.Parent is not { } grid ||
                !gridValidation.TryGetValue(grid, out var enabled) || !enabled ||
                column.Name == wpf + "DataGridTemplateColumn") continue;

            var style = column.Element(wpf + "DataGridTextColumn.EditingElementStyle")?.Element(wpf + "Style") ??
                column.Element(wpf + "DataGridComboBoxColumn.EditingElementStyle")?.Element(wpf + "Style") ??
                column.Element(wpf + "DataGridCheckBoxColumn.EditingElementStyle")?.Element(wpf + "Style");
            if (style is null)
            {
                var editor = entry.Check ? "CheckBox" : "ComboBox";
                var type = "DataGrid" + editor + "Column";
                style = new XElement(wpf + "Style",
                    new XAttribute("xmlns", wpf.NamespaceName), new XAttribute(XNamespace.Xmlns + "x", WpfXmlNamespaces.Xaml),
                    new XAttribute("TargetType", editor),
                    new XAttribute("BasedOn", "{x:Static " + type + ".DefaultEditingElementStyle}"));
                column.Add(new XElement(wpf + (type + ".EditingElementStyle"), style));
            }
            AddFeedback(style);
        }

        void AddFeedback(XElement style)
        {
            const string message = "{Binding Path=(Validation.Errors)[0].ErrorContent, RelativeSource={RelativeSource Self}}";
            var trigger = new XElement(wpf + "Trigger",
                new XAttribute("Property", "Validation.HasError"), new XAttribute("Value", "True"),
                new XElement(wpf + "Setter", new XAttribute("Property", "ToolTip"), new XAttribute("Value", message)),
                new XElement(wpf + "Setter", new XAttribute("Property", "AutomationProperties.HelpText"), new XAttribute("Value", message)));
            if (style.Element(wpf + "Style.Triggers") is { } existing)
                existing.Add(trigger);
            else
                style.Add(new XElement(wpf + "Style.Triggers", trigger));
        }
        static bool IsDataGridRowTargetType(string? targetType)
        {
            if (string.IsNullOrWhiteSpace(targetType)) return false;
            var trimmed = targetType!.Trim();
            if (trimmed.StartsWith("{", System.StringComparison.Ordinal) && trimmed.EndsWith("}", System.StringComparison.Ordinal))
            {
                var inner = trimmed.Substring(1, trimmed.Length - 2).Trim();
                var ws = 0;
                while (ws < inner.Length && !char.IsWhiteSpace(inner[ws])) ws++;
                if (ws == 0 || ws >= inner.Length) return false;
                trimmed = inner.Substring(ws).Trim();
                if (trimmed.StartsWith("TypeName", System.StringComparison.Ordinal))
                {
                    var eq = trimmed.IndexOf('=');
                    if (eq > 0 && trimmed.Substring(0, eq).Trim() == "TypeName")
                        trimmed = trimmed.Substring(eq + 1).Trim();
                }
                if (trimmed.Length >= 2 && ((trimmed[0] == '\'' && trimmed[trimmed.Length - 1] == '\'') ||
                    (trimmed[0] == '"' && trimmed[trimmed.Length - 1] == '"')))
                    trimmed = trimmed.Substring(1, trimmed.Length - 2).Trim();
            }
            var colon = trimmed.IndexOf(':');
            var local = colon >= 0 ? trimmed.Substring(colon + 1) : trimmed;
            return local == "DataGridRow";
        }
    }
}
