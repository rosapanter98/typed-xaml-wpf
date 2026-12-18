using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.Build.Tasks;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

// Expand only explicit control-flow elements. Bind the resulting stock templates
// with the ordinary compiler so item inference, name scopes and diagnostics agree.
internal sealed class WpfNativeControlFlow
{
    private static readonly XNamespace Tx = WpfXmlNamespaces.TypedXaml;
    private static readonly XNamespace Wpf = WpfXmlNamespaces.Presentation;
    private readonly List<XAttribute> collections = new();
    private readonly List<(XElement Host, XElement EmptyContainer, XElement EmptyTemplate)> emptyCollections = new();
    private readonly List<(XElement Host, XElement Template, XElement? ElseTemplate)> conditionals = new();
    private readonly List<(XElement Host, List<XElement> Templates)> switches = new();
    private readonly HashSet<(int, int)> inheritedTemplates = new();

    internal sealed record Conditional(XAttribute Guard, int Line, int Column, XElement? ElseContainer = null);
    internal sealed record SwitchCase(string Value, XElement Container, XAttribute IsAttribute);
    internal sealed record SwitchPlan(XAttribute Selector, int Line, int Column, List<SwitchCase> Cases, XElement? DefaultContainer);

    internal bool InheritsSource(XamlObjectNode node) => inheritedTemplates.Contains((node.Line, node.Column));

    internal static bool IsDeclaration(XamlObjectNode node)
    {
        if (WpfXmlNamespaces.IsTypedXaml(node.XmlNamespace) && node.XmlTypeName is "If" or "For" or "Switch") return true;
        if (node.XmlNamespace == WpfXmlNamespaces.Presentation && node.XmlTypeName == "ContentControl") return false;
        foreach (var assignment in node.PropertyAssignments)
            if (assignment.PropertyName == "Load" && WpfXmlNamespaces.IsTypedXaml(assignment.XmlNamespace)) return true;
        return false;
    }

    internal XamlDocumentModel Normalize(XamlDocumentModel document, XElement root, ImmutableHashSet<string> ignored,
        Compilation compilation, bool implicitProperties, ImmutableArray<DiagnosticInfo>.Builder diagnostics,
        CancellationToken cancellationToken)
    {
        var declarations = root.DescendantsAndSelf()
            .Where(e => e.Name == Tx + "If" || e.Name == Tx + "For" || e.Name == Tx + "Switch" ||
                e.Name != Wpf + "ContentControl" && e.Attribute(Tx + "Load") is not null)
            .Where(e => !e.AncestorsAndSelf().Any(a => a.Name.NamespaceName == WpfXmlNamespaces.BlendDesign ||
                ignored.Contains(a.Name.NamespaceName)))
            .ToDictionary(WpfBindingMigrationEdits.Position);
        if (declarations.Count == 0) return document;
        BindingContext? aliasContext = null;
        return document with { RootObject = Visit(document.RootObject) };

        XamlObjectNode Visit(XamlObjectNode node)
        {
            cancellationToken.ThrowIfCancellationRequested();
            node = node with
            {
                ChildObjects = node.ChildObjects.Select(Visit).ToImmutableArray(),
                PropertyElements = node.PropertyElements.Select(p => p with
                {
                    ObjectValues = p.ObjectValues.Select(Visit).ToImmutableArray()
                }).ToImmutableArray()
            };
            if (!declarations.TryGetValue((node.Line, node.Column), out var element)) return node;

            var isSwitch = element.Name == Tx + "Switch";
            var repeat = element.Name == Tx + "For";
            var wrap = !repeat && !isSwitch && element.Name != Tx + "If";
            var directive = wrap ? Tx + "Load" : XName.Get(repeat ? "Each" : isSwitch ? "Value" : "When");
            if (!document.IsClassBacked || element == root || node.Key is not null || node.Condition is not null ||
                !node.ConstructorArguments.IsDefaultOrEmpty || node.FactoryMethod is not null)
                return Fail("Control flow requires an inline child of a class-backed WPF view.");
            if (element.Attribute(directive) is not { } source || !source.Value.StartsWith("{", StringComparison.Ordinal) ||
                source.Value.StartsWith("{}", StringComparison.Ordinal))
                return Fail("Supply a binding for " + directive.LocalName + ".");

            var (line, column) = WpfBindingMigrationEdits.Position(source);
            if (isSwitch)
            {
                if (!node.PropertyElements.IsEmpty || element.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
                    return Fail("tx:Switch accepts only tx:Case and optional tx:Default children.");
                if (element.Attributes().Any(a => !a.IsNamespaceDeclaration && a != source &&
                    (WpfNativeDeferredLoad.IsDeclaration(a.Name.NamespaceName, a.Name.LocalName) ||
                     (a.Name.Namespace == XNamespace.None &&
                      a.Name.LocalName is "Template" or "Style" or "Visibility" or "Content" or "ContentTemplate"))))
                    return Fail("Remove conflicting host properties or use an explicit WPF control.");

                var caseList = new List<SwitchCase>();
                XElement? defaultContainer = null;
                var templateNodes = ImmutableArray.CreateBuilder<XamlObjectNode>();
                var templateElements = new List<XElement>();
                foreach (var child in element.Elements())
                {
                    var childPos = WpfBindingMigrationEdits.Position(child);
                    var childNode = node.ChildObjects.FirstOrDefault(c => (c.Line, c.Column) == childPos);
                    if (child.Name == Tx + "Case")
                    {
                        var isAttr = child.Attribute("Is");
                        if (isAttr is null || string.IsNullOrEmpty(isAttr.Value) ||
                            child.Attributes().Any(a => !a.IsNamespaceDeclaration && a != isAttr) ||
                            child.Elements().Count() != 1 ||
                            child.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)) ||
                            childNode is null || childNode.ChildObjects.Length != 1 || !childNode.PropertyElements.IsEmpty)
                            return Fail("tx:Case requires an Is attribute and exactly one visual child.");
                        var caseVisual = child.Elements().Single();
                        caseVisual.Remove();
                        var caseTemplate = new XElement(Wpf + "ControlTemplate", caseVisual);
                        child.Add(caseTemplate);
                        templateElements.Add(caseTemplate);
                        caseList.Add(new SwitchCase(isAttr.Value, child, isAttr));
                        templateNodes.Add(Synthetic("ControlTemplate") with { ChildObjects = ImmutableArray.Create(childNode.ChildObjects[0]) });
                    }
                    else if (child.Name == Tx + "Default")
                    {
                        if (defaultContainer is not null)
                            return Fail("Specify at most one tx:Default branch.");
                        if (child.Attributes().Any(a => !a.IsNamespaceDeclaration) ||
                            child.Elements().Count() != 1 ||
                            child.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)) ||
                            childNode is null || childNode.ChildObjects.Length != 1 || !childNode.PropertyElements.IsEmpty)
                            return Fail("tx:Default requires exactly one visual child and no attributes.");
                        var defaultVisual = child.Elements().Single();
                        defaultVisual.Remove();
                        var defaultTemplate = new XElement(Wpf + "ControlTemplate", defaultVisual);
                        child.Add(defaultTemplate);
                        templateElements.Add(defaultTemplate);
                        defaultContainer = child;
                        templateNodes.Add(Synthetic("ControlTemplate") with { ChildObjects = ImmutableArray.Create(childNode.ChildObjects[0]) });
                    }
                    else
                    {
                        return Fail("tx:Switch accepts only tx:Case and optional tx:Default children.");
                    }
                }
                if (caseList.Count == 0)
                    return Fail("tx:Switch requires at least one tx:Case branch.");

                element.Name = Wpf + "ContentControl";
                inheritedTemplates.Add((line, column));
                element.AddAnnotation(new SwitchPlan(source, node.Line, node.Column, caseList, defaultContainer));
                switches.Add((element, templateElements));
                var switchHostNode = node with
                {
                    XmlTypeName = "ContentControl",
                    XmlNamespace = WpfXmlNamespaces.Presentation,
                    ChildObjects = ImmutableArray<XamlObjectNode>.Empty,
                    PropertyAssignments = node.PropertyAssignments
                        .Where(p => p.Line != line || p.Column != column)
                        .ToImmutableArray(),
                    PropertyElements = ImmutableArray.Create(new XamlPropertyElement("ContentControl.Template",
                        WpfXmlNamespaces.Presentation, templateNodes.ToImmutable(), line, column))
                };
                return switchHostNode;
            }

            XElement? elseElement = null;
            XamlObjectNode? elseNode = null;
            XElement? emptyElement = null;
            XamlObjectNode? emptyNode = null;
            if (!wrap && !repeat)
            {
                var elseElements = element.Elements(Tx + "Else").ToArray();
                if (elseElements.Length > 1)
                    return Fail("Specify at most one tx:Else branch.");
                if (elseElements.Length == 1)
                {
                    elseElement = elseElements[0];
                    if (elseElement.Attributes().Any(a => !a.IsNamespaceDeclaration) ||
                        elseElement.Elements().Count() != 1 ||
                        elseElement.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
                        return Fail("tx:Else requires exactly one visual child and no attributes.");
                    var elsePos = WpfBindingMigrationEdits.Position(elseElement);
                    elseNode = node.ChildObjects.FirstOrDefault(c => (c.Line, c.Column) == elsePos);
                    if (elseNode is null || elseNode.ChildObjects.Length != 1 || !elseNode.PropertyElements.IsEmpty)
                        return Fail("tx:Else requires exactly one visual child.");
                }
            }
            else if (repeat)
            {
                var emptyElements = element.Elements(Tx + "Empty").ToArray();
                if (emptyElements.Length > 1)
                    return Fail("Specify at most one tx:Empty branch.");
                if (emptyElements.Length == 1)
                {
                    emptyElement = emptyElements[0];
                    if (emptyElement.Attributes().Any(a => !a.IsNamespaceDeclaration) ||
                        emptyElement.Elements().Count() != 1 ||
                        emptyElement.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
                        return Fail("tx:Empty requires exactly one visual child and no attributes.");
                    var emptyPos = WpfBindingMigrationEdits.Position(emptyElement);
                    emptyNode = node.ChildObjects.FirstOrDefault(c => (c.Line, c.Column) == emptyPos);
                    if (emptyNode is null || emptyNode.ChildObjects.Length != 1 || !emptyNode.PropertyElements.IsEmpty)
                        return Fail("tx:Empty requires exactly one visual child.");
                    if (element.Attributes().Any(a => a.Name.Namespace == XNamespace.None && a.Name.LocalName == "Style"))
                        return Fail("tx:Empty cannot be combined with an explicit Style on tx:For.");
                }
            }

            var extraBranch = elseElement ?? emptyElement;
            var extraBranchNode = elseNode ?? emptyNode;
            var expectedChildren = extraBranch is null ? 1 : 2;
            if (!wrap && (node.ChildObjects.Length != expectedChildren || !node.PropertyElements.IsEmpty ||
                element.Elements().Count() != expectedChildren || element.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))))
                return Fail("Supply exactly one visual child. Wrap multiple children in a panel.");
            if (!wrap && element.Attributes().Any(a => !a.IsNamespaceDeclaration && a != source &&
                (WpfNativeDeferredLoad.IsDeclaration(a.Name.NamespaceName, a.Name.LocalName) ||
                 (a.Name.Namespace == XNamespace.None && (repeat
                     ? a.Name.LocalName is "ItemsSource" or "Items" or "ItemTemplate" or "ItemTemplateSelector" or "DisplayMemberPath"
                     : a.Name.LocalName is "Template" or "Style" or "Visibility" or "Content" or "ContentTemplate")))))
                return Fail("Remove conflicting host properties or use an explicit WPF control.");

            var hostName = repeat ? "ItemsControl" : "ContentControl";
            var templateName = repeat ? "DataTemplate" : "ControlTemplate";
            var property = hostName + (repeat ? ".ItemTemplate" : ".Template");
            var body = wrap ? node : node.ChildObjects.First(c => !ReferenceEquals(c, extraBranchNode));
            var visual = wrap ? element : element.Elements().First(e => e != extraBranch);
            var host = element;
            var hostNode = node;
            XElement? elseTemplate = null;
            if (elseElement is not null)
            {
                var elseVisual = elseElement.Elements().Single();
                elseVisual.Remove();
                elseTemplate = new XElement(Wpf + templateName, elseVisual);
                elseElement.Add(elseTemplate);
            }
            XElement? emptyTemplate = null;
            if (emptyElement is not null)
            {
                var emptyVisual = emptyElement.Elements().Single();
                emptyVisual.Remove();
                emptyTemplate = new XElement(Wpf + "ControlTemplate", emptyVisual);
                emptyElement.Add(emptyTemplate);
            }
            if (wrap)
            {
                host = new XElement(Wpf + hostName);
                NativeXamlSourceMap.CopyOrigin(element, host);
                // Resolve layout on the original child. A custom Row or Cell member
                // must not become a placement just because we introduced a host.
                var positions = new HashSet<(int, int)>();
                foreach (var placement in element.Attributes().Where(a => IsPlacement(a.Name)).ToArray())
                {
                    positions.Add(WpfBindingMigrationEdits.Position(placement));
                    placement.Remove();
                    host.Add(placement);
                }
                element.ReplaceWith(host);
                source.Remove();
                host.Add(source);
                hostNode = Synthetic(hostName) with
                {
                    PropertyAssignments = node.PropertyAssignments.Where(p =>
                        positions.Contains((p.Line, p.Column))).ToImmutableArray()
                };
                body = node with
                {
                    PropertyAssignments = node.PropertyAssignments.Where(p =>
                        !positions.Contains((p.Line, p.Column)) &&
                        !(p.Line == line && p.Column == column)).ToImmutableArray()
                };
            }
            else
            {
                visual.Remove();
                host.Name = Wpf + hostName;
                hostNode = node with
                {
                    XmlTypeName = hostName,
                    XmlNamespace = WpfXmlNamespaces.Presentation,
                    ChildObjects = ImmutableArray<XamlObjectNode>.Empty,
                    PropertyAssignments = node.PropertyAssignments
                        .Where(p => repeat || p.Line != line || p.Column != column)
                        .Select(p => p.Line == line && p.Column == column ? p with { PropertyName = "ItemsSource" } : p)
                        .ToImmutableArray()
                };
            }
            var template = new XElement(Wpf + templateName, visual);
            if (repeat)
            {
                collections.Add(source);
                if (emptyElement is not null && emptyTemplate is not null)
                {
                    inheritedTemplates.Add((line, column));
                    emptyCollections.Add((host, emptyElement, emptyTemplate));
                }
            }
            else
            {
                inheritedTemplates.Add((line, column));
                host.AddAnnotation(new Conditional(source, hostNode.Line, hostNode.Column, elseElement));
                conditionals.Add((host, template, elseTemplate));
            }
            host.Add(new XElement(Wpf + property, template));
            var model = Synthetic(templateName) with { ChildObjects = ImmutableArray.Create(body) };
            var propElements = ImmutableArray.CreateBuilder<XamlPropertyElement>();
            var templates = elseNode is not null
                ? ImmutableArray.Create(model, Synthetic(templateName) with { ChildObjects = ImmutableArray.Create(elseNode.ChildObjects[0]) })
                : ImmutableArray.Create(model);
            propElements.Add(new XamlPropertyElement(property, WpfXmlNamespaces.Presentation, templates, line, column));
            if (emptyNode is not null)
            {
                var emptyModel = Synthetic("ControlTemplate") with { ChildObjects = ImmutableArray.Create(emptyNode.ChildObjects[0]) };
                propElements.Add(new XamlPropertyElement("ItemsControl.Template", WpfXmlNamespaces.Presentation,
                    ImmutableArray.Create(emptyModel), line, column));
            }
            return hostNode with
            {
                PropertyElements = propElements.ToImmutable()
            };

            bool IsPlacement(XName name)
            {
                if (name.Namespace == Tx) return name.LocalName is "Grid" or "Grid.Cell";
                if (name.Namespace != XNamespace.None) return false;
                if (!WpfImplicitPropertyAliases.IsGridPlacement(name.LocalName))
                    return name.LocalName is "Grid.Row" or "Grid.Column" or "Grid.RowSpan" or "Grid.ColumnSpan" or
                        "Canvas.Left" or "Canvas.Top" or "Canvas.Right" or "Canvas.Bottom" or "DockPanel.Dock" or "Panel.ZIndex";
                return implicitProperties && WpfNativeImplicitProperties.AppliesTo(element, name.LocalName,
                    aliasContext ??= new BindingContext(document, compilation, XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation),
                        diagnostics, strictMode: false, csharpExpressionsEnabled: false, implicitCSharpExpressionsEnabled: false));
            }

            XamlObjectNode Synthetic(string name) => new(WpfXmlNamespaces.Presentation, name, null, null, null, null,
                null, null, ImmutableArray<string>.Empty, null, ImmutableArray<XamlObjectNode>.Empty, null,
                ImmutableArray<XamlPropertyAssignment>.Empty, ImmutableArray<XamlObjectNode>.Empty,
                ImmutableArray<XamlPropertyElement>.Empty, line, column) { XmlNamespaces = node.XmlNamespaces };

            XamlObjectNode Fail(string reason)
            {
                diagnostics.Add(new DiagnosticInfo("TX0218", (wrap ? "tx:Load" : "tx:" + node.XmlTypeName) + " " + reason,
                    document.FilePath, node.Line, node.Column, true));
                return node;
            }
        }
    }

    internal void Apply()
    {
        // Synthetic attributes have no authored line number. Add them only after
        // source mapping and diagnostics have consumed the original locations.
        foreach (var (host, template, elseTemplate) in conditionals)
        {
            var prefix = host.GetPrefixOfNamespace(Wpf);
            var targetType = string.IsNullOrEmpty(prefix) ? "ContentControl" : prefix + ":ContentControl";
            template.SetAttributeValue("TargetType", targetType);
            elseTemplate?.SetAttributeValue("TargetType", targetType);
            if (host.Attribute("Focusable") is null) host.SetAttributeValue("Focusable", "False");
        }
        foreach (var (host, templateList) in switches)
        {
            var prefix = host.GetPrefixOfNamespace(Wpf);
            var targetType = string.IsNullOrEmpty(prefix) ? "ContentControl" : prefix + ":ContentControl";
            foreach (var tmpl in templateList)
                tmpl.SetAttributeValue("TargetType", targetType);
            if (host.Attribute("Focusable") is null) host.SetAttributeValue("Focusable", "False");
        }
        foreach (var (host, emptyContainer, emptyTemplate) in emptyCollections)
        {
            var prefix = host.GetPrefixOfNamespace(Wpf);
            var targetType = string.IsNullOrEmpty(prefix) ? "ItemsControl" : prefix + ":ItemsControl";
            emptyTemplate.SetAttributeValue("TargetType", targetType);
            emptyTemplate.Remove();
            emptyContainer.Remove();
            var trigger = new XElement(Wpf + "DataTrigger",
                new XAttribute("Binding", "{Binding HasItems, RelativeSource={RelativeSource Self}}"),
                new XAttribute("Value", "False"),
                new XElement(Wpf + "Setter", new XAttribute("Property", "Template"),
                    new XElement(Wpf + "Setter.Value", emptyTemplate)));
            var style = new XElement(Wpf + "Style", new XAttribute("TargetType", targetType),
                new XElement(Wpf + "Style.Triggers", trigger));
            host.AddFirst(new XElement(Wpf + "ItemsControl.Style", style));
        }
        // Preserve the original Each attribute coordinates until its binding is emitted.
        foreach (var source in collections)
        {
            var items = new XAttribute("ItemsSource", source.Value);
            NativeXamlSourceMap.CopyOrigin(source, items);
            source.Parent!.Add(items);
            source.Remove();
        }
    }
}
