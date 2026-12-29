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
internal sealed partial class WpfNativeControlFlow
{
    private static readonly XNamespace Tx = WpfXmlNamespaces.TypedXaml;
    private static readonly XNamespace Wpf = WpfXmlNamespaces.Presentation;
    private readonly List<XAttribute> collections = new();
    private readonly List<(XElement Host, XElement EmptyContainer, XElement EmptyTemplate)> emptyCollections = new();
    private readonly List<(XElement Host, XElement Template, XElement? ElseTemplate)> conditionals = new();
    private readonly List<(XElement Host, List<XElement> Templates)> switches = new();
    private readonly List<(XElement Host, XAttribute SourceAttr, XElement? LoadingContainer, XElement? LoadingTemplate, XElement? ErrorContainer, XElement? ErrorTemplate)> awaits = new();
    private readonly HashSet<(int, int)> inheritedTemplates = new();

    internal sealed record SyntheticLocation(int Line, int Column);

    // Await lowers Task into both a content binding and a synthetic status binding.
    // The latter uses the host coordinates internally to keep the two targets distinct.
    internal (int Line, int Column)? AwaitTaskLocation(int line, int column)
    {
        foreach (var item in awaits)
            if (WpfBindingMigrationEdits.Position(item.Host) == (line, column))
                return WpfBindingMigrationEdits.Position(item.SourceAttr);
        return null;
    }

    internal sealed record Conditional(XAttribute Guard, int Line, int Column, XElement? ElseContainer = null);
    internal sealed record SwitchCase(string Value, XElement Container, XAttribute IsAttribute);
    internal sealed record SwitchPlan(XAttribute Selector, int Line, int Column, List<SwitchCase> Cases,
        XElement? DefaultContainer, bool Exhaustive);

    internal bool InheritsSource(XamlObjectNode node) => inheritedTemplates.Contains((node.Line, node.Column));

    internal static bool IsDeclaration(XamlObjectNode node)
    {
        if (WpfXmlNamespaces.IsTypedXaml(node.XmlNamespace) && node.XmlTypeName is "If" or "For" or "Switch" or "Await" or "Match") return true;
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
            .Where(e => e.Name == Tx + "If" || e.Name == Tx + "For" || e.Name == Tx + "Switch" || e.Name == Tx + "Await" || e.Name == Tx + "Match" ||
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

            var isAwait = element.Name == Tx + "Await";
            var isSwitch = element.Name == Tx + "Switch";
            var isMatch = element.Name == Tx + "Match";
            var repeat = element.Name == Tx + "For";
            var wrap = !repeat && !isSwitch && !isMatch && !isAwait && element.Name != Tx + "If";
            var directive = wrap ? Tx + "Load" : XName.Get(repeat ? "Each" : isSwitch || isMatch ? "Value" : isAwait ? "Task" : "When");
            if (!document.IsClassBacked || element == root || node.Key is not null || node.Condition is not null ||
                !node.ConstructorArguments.IsDefaultOrEmpty || node.FactoryMethod is not null)
                return Fail("Control flow requires an inline child of a class-backed WPF view.");
            if (element.Attribute(directive) is not { } source ||
                (!isAwait && (!source.Value.StartsWith("{", StringComparison.Ordinal) || source.Value.StartsWith("{}", StringComparison.Ordinal))) ||
                (isAwait && string.IsNullOrWhiteSpace(source.Value)))
                return Fail("Supply a binding for " + directive.LocalName + ".");

            var (line, column) = WpfBindingMigrationEdits.Position(source);
            if (isMatch)
                return NormalizeMatch(document, node, element, source, line, column, implicitProperties, diagnostics);
            if (isAwait)
            {
                if (!TryExtractAwaitTaskPath(element, source.Value, out var taskPath))
                    return Fail("tx:Await Task requires a Task<T> property path or {tx:Bind TaskProperty} without other options.");
                if (!node.PropertyElements.IsEmpty || element.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
                    return Fail("tx:Await accepts only tx:Loaded and optional tx:Loading / tx:Error children.");
                if (element.Attributes().Any(a => !a.IsNamespaceDeclaration && a != source &&
                    (WpfNativeDeferredLoad.IsDeclaration(a.Name.NamespaceName, a.Name.LocalName) ||
                     WpfNativeInlineStateSetters.IsDeclaration(a.Name.NamespaceName, a.Name.LocalName, implicitProperties) ||
                     HostPropertyName(a) is "Template" or "Style" or "Visibility" or "Content" or "ContentTemplate" or "ContentTemplateSelector" or "ContentStringFormat" or "Tag")))
                    return Fail("Remove conflicting host properties or use an explicit WPF control.");

                XElement? loadingContainer = null, errorContainer = null, loadedContainer = null;
                XamlObjectNode? loadingNode = null, errorNode = null, loadedNode = null;
                foreach (var child in element.Elements())
                {
                    var childPos = WpfBindingMigrationEdits.Position(child);
                    var childNode = node.ChildObjects.FirstOrDefault(c => (c.Line, c.Column) == childPos);
                    if (child.Attributes().Any(a => !a.IsNamespaceDeclaration) ||
                        child.Elements().Count() != 1 ||
                        child.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)) ||
                        childNode is null || childNode.ChildObjects.Length != 1 || !childNode.PropertyElements.IsEmpty)
                        return Fail("tx:" + child.Name.LocalName + " requires exactly one visual child and no attributes.");

                    if (child.Name == Tx + "Loaded")
                    {
                        if (loadedContainer is not null) return Fail("Specify tx:Loaded only once.");
                        loadedContainer = child; loadedNode = childNode;
                    }
                    else if (child.Name == Tx + "Loading")
                    {
                        if (loadingContainer is not null) return Fail("Specify at most one tx:Loading branch.");
                        loadingContainer = child; loadingNode = childNode;
                    }
                    else if (child.Name == Tx + "Error")
                    {
                        if (errorContainer is not null) return Fail("Specify at most one tx:Error branch.");
                        errorContainer = child; errorNode = childNode;
                    }
                    else
                    {
                        return Fail("tx:Await accepts only tx:Loaded and optional tx:Loading / tx:Error children.");
                    }
                }
                if (loadedContainer is null || loadedNode is null)
                    return Fail("tx:Await requires a tx:Loaded branch.");

                var txPrefix = element.GetPrefixOfNamespace(Tx);
                if (string.IsNullOrEmpty(txPrefix))
                {
                    txPrefix = FindUnusedPrefix(element, "tx");
                    element.SetAttributeValue(XNamespace.Xmlns + txPrefix, Tx.NamespaceName);
                }
                var asyncContentMarkup = "{" + txPrefix + ":Async " + taskPath + "}";
                var asyncStatusMarkup = "{" + txPrefix + ":Async " + taskPath + ", Status=True}";

                var loadedVisual = loadedContainer.Elements().Single();
                PreserveNamespaces(loadedContainer, loadedVisual);
                loadedVisual.Remove();
                loadedContainer.Remove();
                var loadedDataTemplate = new XElement(Wpf + "DataTemplate", loadedVisual);

                XElement? loadingTemplate = null;
                if (loadingContainer is not null)
                {
                    var v = loadingContainer.Elements().Single();
                    PreserveNamespaces(loadingContainer, v);
                    v.Remove();
                    loadingTemplate = new XElement(Wpf + "ControlTemplate", v);
                    loadingContainer.Add(loadingTemplate);
                }
                XElement? errorTemplate = null;
                if (errorContainer is not null)
                {
                    var v = errorContainer.Elements().Single();
                    PreserveNamespaces(errorContainer, v);
                    v.Remove();
                    errorTemplate = new XElement(Wpf + "ControlTemplate", v);
                    errorContainer.Add(errorTemplate);
                }

                element.Name = Wpf + "ContentControl";
                source.Value = asyncContentMarkup;
                var tagAttr = new XAttribute("Tag", asyncStatusMarkup);
                tagAttr.AddAnnotation(new SyntheticLocation(node.Line, node.Column));
                NativeXamlSourceMap.CopyOrigin(element, tagAttr);
                element.Add(tagAttr);
                element.Add(new XElement(Wpf + "ContentControl.ContentTemplate", loadedDataTemplate));
                awaits.Add((element, source, loadingContainer, loadingTemplate, errorContainer, errorTemplate));

                var propElementsList = ImmutableArray.CreateBuilder<XamlPropertyElement>();
                propElementsList.Add(new XamlPropertyElement("ContentControl.ContentTemplate", WpfXmlNamespaces.Presentation,
                    ImmutableArray.Create(Synthetic("DataTemplate") with { ChildObjects = ImmutableArray.Create(loadedNode.ChildObjects[0]) }),
                    line, column));
                var outerTemplates = ImmutableArray.CreateBuilder<XamlObjectNode>();
                if (loadingNode is not null)
                    outerTemplates.Add(Synthetic("ControlTemplate") with { ChildObjects = ImmutableArray.Create(loadingNode.ChildObjects[0]) });
                if (errorNode is not null)
                    outerTemplates.Add(Synthetic("ControlTemplate") with { ChildObjects = ImmutableArray.Create(errorNode.ChildObjects[0]) });
                if (outerTemplates.Count > 0)
                {
                    inheritedTemplates.Add((line, column));
                    propElementsList.Add(new XamlPropertyElement("ContentControl.Template", WpfXmlNamespaces.Presentation,
                        outerTemplates.ToImmutable(), line, column));
                }

                var updatedAssignments = node.PropertyAssignments
                    .Where(p => p.Line != line || p.Column != column)
                    .ToImmutableArray()
                    .Add(new XamlPropertyAssignment("Content", string.Empty, asyncContentMarkup, false, line, column))
                    .Add(new XamlPropertyAssignment("Tag", string.Empty, asyncStatusMarkup, false, node.Line, node.Column));
                return node with
                {
                    XmlTypeName = "ContentControl",
                    XmlNamespace = WpfXmlNamespaces.Presentation,
                    XmlNamespaces = (node.XmlNamespaces ?? ImmutableDictionary<string, string>.Empty).SetItem(txPrefix, Tx.NamespaceName),
                    ChildObjects = ImmutableArray<XamlObjectNode>.Empty,
                    PropertyAssignments = updatedAssignments,
                    PropertyElements = propElementsList.ToImmutable()
                };
            }
            if (isSwitch)
            {
                var exhaustive = false;
                var check = element.Attribute("Exhaustive");
                if (check is not null && !bool.TryParse(check.Value, out exhaustive))
                    return Fail("tx:Switch Exhaustive must be True or False.");
                if (!node.PropertyElements.IsEmpty || element.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
                    return Fail("tx:Switch accepts only tx:Case and optional tx:Default children.");
                if (element.Attributes().Any(a => !a.IsNamespaceDeclaration && a != source &&
                    (WpfNativeDeferredLoad.IsDeclaration(a.Name.NamespaceName, a.Name.LocalName) ||
                     WpfNativeInlineStateSetters.IsDeclaration(a.Name.NamespaceName, a.Name.LocalName, implicitProperties) ||
                     HostPropertyName(a) is "Template" or "Style" or "Visibility" or "Content" or "ContentTemplate")))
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
                        PreserveNamespaces(child, caseVisual);
                        caseVisual.Remove();
                        var caseTemplate = new XElement(Wpf + "ControlTemplate", caseVisual);
                        child.Add(caseTemplate);
                        templateElements.Add(caseTemplate);
                        caseList.Add(new SwitchCase(isAttr.Value, child, isAttr));
                        templateNodes.Add(Synthetic("ControlTemplate") with { XmlNamespaces = childNode.XmlNamespaces, ChildObjects = ImmutableArray.Create(childNode.ChildObjects[0]) });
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
                        PreserveNamespaces(child, defaultVisual);
                        defaultVisual.Remove();
                        var defaultTemplate = new XElement(Wpf + "ControlTemplate", defaultVisual);
                        child.Add(defaultTemplate);
                        templateElements.Add(defaultTemplate);
                        defaultContainer = child;
                        templateNodes.Add(Synthetic("ControlTemplate") with { XmlNamespaces = childNode.XmlNamespaces, ChildObjects = ImmutableArray.Create(childNode.ChildObjects[0]) });
                    }
                    else
                    {
                        return Fail("tx:Switch accepts only tx:Case and optional tx:Default children.");
                    }
                }
                if (caseList.Count == 0 && !exhaustive)
                    return Fail("tx:Switch requires at least one tx:Case branch.");

                check?.Remove();
                element.Name = Wpf + "ContentControl";
                inheritedTemplates.Add((line, column));
                element.AddAnnotation(new SwitchPlan(source, node.Line, node.Column, caseList, defaultContainer, exhaustive));
                switches.Add((element, templateElements));
                var switchHostNode = node with
                {
                    XmlTypeName = "ContentControl",
                    XmlNamespace = WpfXmlNamespaces.Presentation,
                    ChildObjects = ImmutableArray<XamlObjectNode>.Empty,
                    PropertyAssignments = node.PropertyAssignments
                        .Where(p => p.Line != line || p.Column != column)
                        .Where(p => check is null || p.PropertyName != "Exhaustive" || p.XmlNamespace.Length != 0)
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
                    if (element.Attributes().Any(a =>
                        HostPropertyName(a) is "Style" or "Template" ||
                        WpfNativeInlineStateSetters.IsDeclaration(a.Name.NamespaceName, a.Name.LocalName, implicitProperties)))
                        return Fail("tx:Empty cannot be combined with an explicit Style, Template, or inline state setters on tx:For.");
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
                 (!repeat && WpfNativeInlineStateSetters.IsDeclaration(a.Name.NamespaceName, a.Name.LocalName, implicitProperties)) ||
                 (repeat
                     ? HostPropertyName(a) is "ItemsSource" or "Items" or "ItemTemplate" or "ItemTemplateSelector" or "DisplayMemberPath"
                     : HostPropertyName(a) is "Template" or "Style" or "Visibility" or "Content" or "ContentTemplate"))))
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
                PreserveNamespaces(elseElement, elseVisual);
                elseVisual.Remove();
                elseTemplate = new XElement(Wpf + templateName, elseVisual);
                elseElement.Add(elseTemplate);
            }
            XElement? emptyTemplate = null;
            if (emptyElement is not null)
            {
                var emptyVisual = emptyElement.Elements().Single();
                PreserveNamespaces(emptyElement, emptyVisual);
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

    private const string ErrorTemplateKey = "__tx_await_error";

    internal void Apply(XamlDocumentModel? document = null, int? previewLine = null)
    {
        ApplyMatches(document, previewLine);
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
            var wpfPrefix = string.IsNullOrEmpty(prefix) ? "" : prefix + ":";
            var targetType = wpfPrefix + "ItemsControl";
            emptyTemplate.SetAttributeValue("TargetType", targetType);
            emptyTemplate.Remove();
            emptyContainer.Remove();
            var trigger = new XElement(Wpf + "DataTrigger",
                new XAttribute("Binding", "{" + wpfPrefix + "Binding HasItems, RelativeSource={" + wpfPrefix + "RelativeSource Self}}"),
                new XAttribute("Value", "False"),
                new XElement(Wpf + "Setter", new XAttribute("Property", "Template"),
                    new XElement(Wpf + "Setter.Value", emptyTemplate)));
            var style = new XElement(Wpf + "Style", new XAttribute("TargetType", targetType),
                new XElement(Wpf + "Style.Triggers", trigger));
            host.AddFirst(new XElement(Wpf + "ItemsControl.Style", style));
        }
        foreach (var (host, sourceAttr, loadingContainer, loadingTemplate, errorContainer, errorTemplate) in awaits)
        {
            var contentAttr = new XAttribute("Content", sourceAttr.Value);
            NativeXamlSourceMap.CopyOrigin(sourceAttr, contentAttr);
            host.Add(contentAttr);
            sourceAttr.Remove();

            var prefix = host.GetPrefixOfNamespace(Wpf);
            var wpfPrefix = string.IsNullOrEmpty(prefix) ? "" : prefix + ":";
            var targetType = wpfPrefix + "ContentControl";
            if (host.Attribute("Focusable") is null) host.SetAttributeValue("Focusable", "False");

            var baseTemplateSetter = new XElement(Wpf + "Setter", new XAttribute("Property", "Template"));
            if (loadingTemplate is not null)
            {
                loadingTemplate.SetAttributeValue("TargetType", targetType);
                loadingTemplate.Remove();
                loadingContainer!.Remove();
                baseTemplateSetter.Add(new XElement(Wpf + "Setter.Value", loadingTemplate));
            }
            else
            {
                baseTemplateSetter.Add(new XElement(Wpf + "Setter.Value", new XElement(XNamespace.Get(WpfXmlNamespaces.Xaml) + "Null")));
            }

            var style = new XElement(Wpf + "Style", new XAttribute("TargetType", targetType), baseTemplateSetter);
            if (loadingTemplate is null)
                style.Add(new XElement(Wpf + "Setter", new XAttribute("Property", "Visibility"), new XAttribute("Value", "Collapsed")));

            var triggers = new XElement(Wpf + "Style.Triggers");
            var loadedTrigger = new XElement(Wpf + "DataTrigger",
                new XAttribute("Binding", "{" + wpfPrefix + "Binding Tag, RelativeSource={" + wpfPrefix + "RelativeSource Self}}"),
                new XAttribute("Value", "RanToCompletion"));
            if (loadingTemplate is null)
                loadedTrigger.Add(new XElement(Wpf + "Setter", new XAttribute("Property", "Visibility"), new XAttribute("Value", "Visible")));
            loadedTrigger.Add(new XElement(Wpf + "Setter", new XAttribute("Property", "Template"),
                new XElement(Wpf + "Setter.Value",
                    new XElement(Wpf + "ControlTemplate", new XAttribute("TargetType", targetType),
                        new XElement(Wpf + "ContentPresenter")))));
            triggers.Add(loadedTrigger);

            if (errorTemplate is not null)
            {
                errorTemplate.SetAttributeValue("TargetType", targetType);
                errorTemplate.Remove();
                errorContainer!.Remove();
            }
            // A cancelled task never completes, so it must leave the loading view too.
            foreach (var status in new[] { "Faulted", "Canceled" })
            {
                if (errorTemplate is null && loadingTemplate is null) break;
                var failed = new XElement(Wpf + "DataTrigger",
                    new XAttribute("Binding", "{" + wpfPrefix + "Binding Tag, RelativeSource={" + wpfPrefix + "RelativeSource Self}}"),
                    new XAttribute("Value", status));
                if (errorTemplate is null || loadingTemplate is null)
                    failed.Add(new XElement(Wpf + "Setter", new XAttribute("Property", "Visibility"),
                        new XAttribute("Value", errorTemplate is null ? "Collapsed" : "Visible")));
                if (errorTemplate is not null)
                    failed.Add(new XElement(Wpf + "Setter", new XAttribute("Property", "Template"),
                        new XAttribute("Value", "{" + wpfPrefix + "StaticResource " + ErrorTemplateKey + "}")));
                else if (loadingTemplate is not null)
                    failed.Add(new XElement(Wpf + "Setter", new XAttribute("Property", "Template"),
                        new XElement(Wpf + "Setter.Value", new XElement(XNamespace.Get(WpfXmlNamespaces.Xaml) + "Null"))));
                triggers.Add(failed);
            }

            style.Add(triggers);
            host.AddFirst(new XElement(Wpf + "ContentControl.Style", style));
            if (errorTemplate is not null)
            {
                // Both triggers share one template. Later passes still edit its original elements.
                errorTemplate.SetAttributeValue(XNamespace.Get(WpfXmlNamespaces.Xaml) + "Key", ErrorTemplateKey);
                if (host.Element(Wpf + "ContentControl.Resources") is { } resources)
                {
                    resources.Remove();
                    host.AddFirst(resources);
                    var dictionary = resources.Element(Wpf + "ResourceDictionary") ?? resources;
                    dictionary.Add(errorTemplate);
                }
                else
                    host.AddFirst(new XElement(Wpf + "ContentControl.Resources", errorTemplate));
            }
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

    private static void PreserveNamespaces(XElement container, XElement target)
    {
        foreach (var ns in container.Attributes().Where(a => a.IsNamespaceDeclaration))
            if (target.Attribute(ns.Name) is null)
                target.Add(new XAttribute(ns.Name, ns.Value));
    }

    private static string? HostPropertyName(XAttribute attribute)
    {
        if (attribute.Name.Namespace != XNamespace.None) return null;
        var name = attribute.Name.LocalName;
        var dot = name.IndexOf('.');
        if (dot < 0) return name;
        var owner = name.Substring(0, dot);
        return owner is "UIElement" or "FrameworkElement" or "Control" or "ContentControl" or "ItemsControl"
            ? name.Substring(dot + 1)
            : null;
    }

    private static bool TryExtractAwaitTaskPath(XElement element, string raw, out string path)
    {
        path = string.Empty;
        var text = raw.Trim();
        if (text.Length == 0) return false;
        if (text[0] == '{')
        {
            if (text.Length < 4 || text[text.Length - 1] != '}') return false;
            var inner = text.Substring(1, text.Length - 2).Trim();
            var space = inner.IndexOfAny([' ', '\t', '\r', '\n']);
            if (space <= 0) return false;
            var head = inner.Substring(0, space);
            var colon = head.IndexOf(':');
            if (colon >= 0)
            {
                var prefix = head.Substring(0, colon);
                var ns = element.GetNamespaceOfPrefix(prefix);
                if (ns is null || !WpfXmlNamespaces.IsTypedXaml(ns.NamespaceName)) return false;
            }
            var ext = colon >= 0 ? head.Substring(colon + 1) : head;
            if (ext is not ("Bind" or "Async")) return false;
            var body = inner.Substring(space).Trim();
            string? candidate = null;
            foreach (var segment in SplitMarkupArguments(body))
            {
                var part = segment.Trim();
                if (part.Length == 0) continue;
                var eq = IndexOfTopLevelEquals(part);
                if (eq < 0)
                {
                    if (candidate is not null) return false;
                    candidate = part;
                }
                else
                {
                    var key = part.Substring(0, eq).Trim();
                    var option = part.Substring(eq + 1).Trim();
                    if (key == "Path" && candidate is null) candidate = option;
                    // The generated binding is one-way already. It cannot carry any other option.
                    else if (key != "Mode" || option != "OneWay") return false;
                }
            }
            if (candidate is null) return false;
            candidate = candidate.Trim('\'', '"');
            if (candidate.Length == 0 || candidate.IndexOfAny([',', '=', '{', '}']) >= 0) return false;
            path = candidate;
            return true;
        }
        if (text.IndexOfAny([',', '=', '{', '}', ' ', '\t', '\r', '\n']) >= 0) return false;
        path = text;
        return true;
    }

    private static string FindUnusedPrefix(XElement element, string basePrefix)
    {
        if (element.GetNamespaceOfPrefix(basePrefix) is null) return basePrefix;
        for (var i = 1; ; i++)
        {
            var candidate = basePrefix + i;
            if (element.GetNamespaceOfPrefix(candidate) is null) return candidate;
        }
    }

    private static IEnumerable<string> SplitMarkupArguments(string body)
    {
        var depth = 0;
        char quote = '\0';
        var start = 0;
        for (var i = 0; i < body.Length; i++)
        {
            var ch = body[i];
            if (quote != '\0')
            {
                if (ch == '\\') { i++; continue; }
                if (ch == quote) quote = '\0';
            }
            else if (ch is '\'' or '"')
            {
                quote = ch;
            }
            else if (ch == '{') depth++;
            else if (ch == '}' && depth > 0) depth--;
            else if (ch == ',' && depth == 0)
            {
                yield return body.Substring(start, i - start);
                start = i + 1;
            }
        }
        yield return body.Substring(start);
    }

    private static int IndexOfTopLevelEquals(string segment)
    {
        var depth = 0;
        char quote = '\0';
        for (var i = 0; i < segment.Length; i++)
        {
            var ch = segment[i];
            if (quote != '\0')
            {
                if (ch == '\\') { i++; continue; }
                if (ch == quote) quote = '\0';
            }
            else if (ch is '\'' or '"') quote = ch;
            else if (ch == '{') depth++;
            else if (ch == '}' && depth > 0) depth--;
            else if (ch == '=' && depth == 0) return i;
        }
        return -1;
    }
}
