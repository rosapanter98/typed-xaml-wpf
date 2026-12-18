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
    private readonly List<(XElement Host, XElement Template, XElement? ElseTemplate)> conditionals = new();
    private readonly HashSet<(int, int)> inheritedTemplates = new();

    internal sealed record Conditional(XAttribute Guard, int Line, int Column, XElement? ElseContainer = null);

    internal bool InheritsSource(XamlObjectNode node) => inheritedTemplates.Contains((node.Line, node.Column));

    internal static bool IsDeclaration(XamlObjectNode node)
    {
        if (WpfXmlNamespaces.IsTypedXaml(node.XmlNamespace) && node.XmlTypeName is "If" or "For") return true;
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
            .Where(e => e.Name == Tx + "If" || e.Name == Tx + "For" ||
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

            var repeat = element.Name == Tx + "For";
            var wrap = !repeat && element.Name != Tx + "If";
            var directive = wrap ? Tx + "Load" : XName.Get(repeat ? "Each" : "When");
            if (!document.IsClassBacked || element == root || node.Key is not null || node.Condition is not null ||
                !node.ConstructorArguments.IsDefaultOrEmpty || node.FactoryMethod is not null)
                return Fail("Control flow requires an inline child of a class-backed WPF view.");
            if (element.Attribute(directive) is not { } source || !source.Value.StartsWith("{", StringComparison.Ordinal) ||
                source.Value.StartsWith("{}", StringComparison.Ordinal))
                return Fail("Supply a binding for " + directive.LocalName + ".");
            XElement? elseElement = null;
            XamlObjectNode? elseNode = null;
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

            var expectedChildren = elseElement is null ? 1 : 2;
            if (!wrap && (node.ChildObjects.Length != expectedChildren || !node.PropertyElements.IsEmpty ||
                element.Elements().Count() != expectedChildren || element.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))))
                return Fail("Supply exactly one visual child. Wrap multiple children in a panel.");
            if (!wrap && element.Attributes().Any(a => !a.IsNamespaceDeclaration && a != source &&
                (WpfNativeDeferredLoad.IsDeclaration(a.Name.NamespaceName, a.Name.LocalName) ||
                 (a.Name.Namespace == XNamespace.None && (repeat
                     ? a.Name.LocalName is "ItemsSource" or "Items" or "ItemTemplate" or "ItemTemplateSelector" or "DisplayMemberPath"
                     : a.Name.LocalName is "Template" or "Style" or "Visibility" or "Content" or "ContentTemplate")))))
                return Fail("Remove conflicting host properties or use an explicit WPF control.");

            var (line, column) = WpfBindingMigrationEdits.Position(source);
            var hostName = repeat ? "ItemsControl" : "ContentControl";
            var templateName = repeat ? "DataTemplate" : "ControlTemplate";
            var property = hostName + (repeat ? ".ItemTemplate" : ".Template");
            var body = wrap ? node : node.ChildObjects.First(c => !ReferenceEquals(c, elseNode));
            var visual = wrap ? element : element.Elements().First(e => e != elseElement);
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
            if (repeat) collections.Add(source);
            else
            {
                inheritedTemplates.Add((line, column));
                host.AddAnnotation(new Conditional(source, hostNode.Line, hostNode.Column, elseElement));
                conditionals.Add((host, template, elseTemplate));
            }
            host.Add(new XElement(Wpf + property, template));
            var model = Synthetic(templateName) with { ChildObjects = ImmutableArray.Create(body) };
            var templates = elseNode is not null
                ? ImmutableArray.Create(model, Synthetic(templateName) with { ChildObjects = ImmutableArray.Create(elseNode.ChildObjects[0]) })
                : ImmutableArray.Create(model);
            return hostNode with
            {
                PropertyElements = ImmutableArray.Create(new XamlPropertyElement(property, WpfXmlNamespaces.Presentation,
                    templates, line, column))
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
