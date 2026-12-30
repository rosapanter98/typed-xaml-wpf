using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Parsing;

namespace TypedXaml.Wpf.Core.Native;

/// <summary>
/// Compiles eligible pure-WPF DataTemplates into a generated Decorator host that instantiates
/// the visual tree directly in C#, hoists &amp; freezes literal visual resources into static
/// readonly singletons, and binds TextBlock.Text properties directly without BAML or BindingExpression.
/// </summary>
internal sealed class WpfNativeCompiledTemplates
{
    private static readonly XNamespace Xaml = WpfXmlNamespaces.Xaml;
    private static readonly XNamespace Presentation = WpfXmlNamespaces.Presentation;
    private const string BatchGuard = WpfNativeDirectBindingEmitter.SharedDispatcherQueueSymbol +
        " && !" + WpfNativeDirectBindingEmitter.TemporarySymbol;

    private static readonly string[] VisibilityValues = { "Visible", "Hidden", "Collapsed" };
    private static readonly string[] HorizontalAlignmentValues = { "Left", "Center", "Right", "Stretch" };
    private static readonly string[] VerticalAlignmentValues = { "Top", "Center", "Bottom", "Stretch" };
    private static readonly string[] DockValues = { "Left", "Top", "Right", "Bottom" };
    private static readonly string[] OrientationValues = { "Horizontal", "Vertical" };
    private static readonly string[] TextAlignmentValues = { "Left", "Right", "Center", "Justify" };
    private static readonly string[] TextWrappingValues = { "WrapWithOverflow", "NoWrap", "Wrap" };
    private static readonly string[] TextTrimmingValues = { "None", "CharacterEllipsis", "WordEllipsis" };

    private readonly IReadOnlyDictionary<(int Line, int Column), XElement> elementsByLocation;
    private readonly List<TemplateEntry> entries = new();

    private Dictionary<string, string>? brushNames;
    private Dictionary<string, string>? fontWeightNames;
    private Dictionary<string, string>? fontStyleNames;
    private INamedTypeSymbol? dataTemplateType;
    private INamedTypeSymbol? inotifyDataErrorInfoType;
    private bool symbolsInitialized;

    internal WpfNativeCompiledTemplates(IReadOnlyDictionary<(int Line, int Column), XElement> elementsByLocation) =>
        this.elementsByLocation = elementsByLocation;

    internal static string ClassName(string identity) => "__WXSG_Template_" + identity;
    internal bool HasEntries => entries.Count > 0;
    internal bool HasLiveEntries => entries.Any(e => e.HasLiveBindings);
    internal int TotalBindingCount { get; private set; }

    private enum ElementKind
    {
        Border,
        Grid,
        StackPanel,
        DockPanel,
        Path,
        TextBlock
    }

    private enum ResourceKind
    {
        None,
        NamedBrush,
        HexBrush,
        Geometry,
        Thickness,
        CornerRadius,
        FontWeight,
        FontStyle
    }

    private sealed class PropertyAssign
    {
        internal string PropertyName { get; }
        internal string? AttachedOwner { get; }
        internal string DirectExpr { get; }
        internal ResourceKind ResourceKind { get; }
        internal string? ResourceKey { get; }
        internal string? ResourceInit { get; }

        internal PropertyAssign(
            string propertyName,
            string? attachedOwner,
            string directExpr,
            ResourceKind resourceKind = ResourceKind.None,
            string? resourceKey = null,
            string? resourceInit = null)
        {
            PropertyName = propertyName;
            AttachedOwner = attachedOwner;
            DirectExpr = directExpr;
            ResourceKind = resourceKind;
            ResourceKey = resourceKey;
            ResourceInit = resourceInit;
        }
    }

    private sealed class GridTrack
    {
        internal string? LengthExpr { get; }
        internal string? MinExpr { get; }
        internal string? MaxExpr { get; }

        internal GridTrack(string? lengthExpr, string? minExpr, string? maxExpr)
        {
            LengthExpr = lengthExpr;
            MinExpr = minExpr;
            MaxExpr = maxExpr;
        }
    }

    private sealed class TextBinding
    {
        internal int Index { get; }
        internal XAttribute Attribute { get; }
        internal XamlPropertyAssignment Assignment { get; }
        internal IPropertySymbol Property { get; }
        internal ITypeSymbol PropertyType { get; }
        internal bool OneTime { get; }
        internal bool CultureSensitive { get; }

        internal TextBinding(
            int index,
            XAttribute attribute,
            XamlPropertyAssignment assignment,
            IPropertySymbol property,
            ITypeSymbol propertyType,
            bool oneTime,
            bool cultureSensitive)
        {
            Index = index;
            Attribute = attribute;
            Assignment = assignment;
            Property = property;
            PropertyType = propertyType;
            OneTime = oneTime;
            CultureSensitive = cultureSensitive;
        }
    }

    private sealed class VisualNode
    {
        internal ElementKind Kind { get; }
        internal List<PropertyAssign> Properties { get; } = new();
        internal List<GridTrack>? RowDefinitions { get; set; }
        internal List<GridTrack>? ColumnDefinitions { get; set; }
        internal List<VisualNode> Children { get; } = new();
        internal TextBinding? BoundText { get; set; }

        internal VisualNode(ElementKind kind) => Kind = kind;
    }

    private sealed class TemplateEntry
    {
        internal XElement TemplateElement { get; }
        internal INamedTypeSymbol RowType { get; }
        internal VisualNode Root { get; }
        internal List<TextBinding> Bindings { get; }
        internal bool UsesCulture { get; }
        internal bool HasLiveBindings { get; }

        internal TemplateEntry(XElement templateElement, INamedTypeSymbol rowType, VisualNode root, List<TextBinding> bindings)
        {
            TemplateElement = templateElement;
            RowType = rowType;
            Root = root;
            Bindings = bindings;
            UsesCulture = bindings.Any(b => b.CultureSensitive);
            HasLiveBindings = bindings.Any(b => !b.OneTime);
        }
    }

    private void EnsureSymbols(Compilation compilation)
    {
        if (symbolsInitialized) return;
        symbolsInitialized = true;
        dataTemplateType = compilation.GetTypeByMetadataName("System.Windows.DataTemplate");
        inotifyDataErrorInfoType = compilation.GetTypeByMetadataName("System.ComponentModel.INotifyDataErrorInfo");
    }

    private static Dictionary<string, string> CollectStaticPropertyNames(Compilation compilation, string ownerMetadataName, string propertyTypeName)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var owner = compilation.GetTypeByMetadataName(ownerMetadataName);
        var propertyType = compilation.GetTypeByMetadataName(propertyTypeName);
        if (owner is null || propertyType is null) return map;
        foreach (var member in owner.GetMembers())
        {
            if (member is IPropertySymbol prop &&
                prop.IsStatic &&
                prop.DeclaredAccessibility == Accessibility.Public &&
                prop.GetMethod is not null &&
                SymbolEqualityComparer.Default.Equals(prop.Type, propertyType) &&
                !map.ContainsKey(prop.Name))
            {
                map.Add(prop.Name, prop.Name);
            }
        }
        return map;
    }

    internal bool TryCollect(XamlObjectNode templateNode, INamedTypeSymbol? resolvedTemplateType, BindingContext context)
    {
        if (!context.CompiledBindingsAllowed || context.SnapshotSource ||
            templateNode.Condition is not null ||
            templateNode.FactoryMethod is not null ||
            !templateNode.ConstructorArguments.IsDefaultOrEmpty)
            return false;

        if (templateNode.XmlNamespace != WpfXmlNamespaces.Presentation ||
            templateNode.XmlTypeName != "DataTemplate")
            return false;

        EnsureSymbols(context.Compilation);
        if (dataTemplateType is null || resolvedTemplateType is null ||
            !SymbolEqualityComparer.Default.Equals(resolvedTemplateType, dataTemplateType))
            return false;

        if (context.DataType is not { } rowType ||
            rowType.IsRefLikeType ||
            rowType.TypeKind is TypeKind.Error or TypeKind.TypeParameter or TypeKind.Dynamic or TypeKind.Pointer or TypeKind.FunctionPointer ||
            !IsAccessibleFromAssembly(rowType, context.Compilation.Assembly))
            return false;

        if (Implements(rowType, inotifyDataErrorInfoType))
            return false;

        var defaultMode = context.NativeBindingDefaults.Mode;
        if (defaultMode is not (null or "" or "Default" or "OneWay" or "OneTime"))
            return false;

        if (!elementsByLocation.TryGetValue((templateNode.Line, templateNode.Column), out var templateElement) ||
            templateElement.Document is null ||
            templateElement.Name != Presentation + "DataTemplate")
            return false;

        if (!templateNode.PropertyElements.IsDefaultOrEmpty ||
            templateNode.ChildObjects.Length != 1)
            return false;

        // Reject any attribute on DataTemplate other than DataType / x:DataType / tx:DataType / x:Key.
        foreach (var attr in templateElement.Attributes())
        {
            if (attr.IsNamespaceDeclaration) continue;
            if (attr.Name == "DataType" ||
                attr.Name == Xaml + "DataType" ||
                WpfNativeTypeScopeEnricher.IsDataType(attr.Name) ||
                attr.Name == Xaml + "Key")
                continue;
            return false;
        }

        if (HasNonWhitespaceText(templateElement))
            return false;

        var xmlChildren = templateElement.Elements().ToList();
        if (xmlChildren.Count != 1)
            return false;

        var rootNode = templateNode.ChildObjects[0];
        var rootElement = xmlChildren[0];
        var bindings = new List<TextBinding>();
        var elementCount = 0;
        var hoistedResourceCount = 0;

        if (!TryBuildVisual(rootNode, rootElement, rowType, context, bindings, ref elementCount, ref hoistedResourceCount, out var rootVisual))
            return false;

        // Must have at least 1 bound TextBlock.Text, and either hoisted visual resources or a
        // multi-binding / multi-element visual tree where bypassing BAML + wrapping in a
        // Decorator host is profitable (leaving bare 1-2 element unstyled templates to existing direct binders).
        if (bindings.Count == 0 || (hoistedResourceCount == 0 && bindings.Count < 2 && elementCount < 3))
            return false;

        if (context.Notifications is { } notifications)
        {
            foreach (var binding in bindings)
            {
                if (!binding.OneTime)
                    notifications.Observe(binding.Assignment, binding.Property, rowType);
            }
        }

        entries.Add(new TemplateEntry(templateElement, rowType, rootVisual!, bindings));
        TotalBindingCount += bindings.Count;
        return true;
    }

    private bool TryBuildVisual(
        XamlObjectNode node,
        XElement element,
        INamedTypeSymbol rowType,
        BindingContext context,
        List<TextBinding> bindings,
        ref int elementCount,
        ref int hoistedResourceCount,
        out VisualNode? visual)
    {
        visual = null;
        if (node.Condition is not null ||
            node.Key is not null ||
            node.FactoryMethod is not null ||
            !node.ConstructorArguments.IsDefaultOrEmpty ||
            !string.IsNullOrEmpty(node.Name))
            return false;

        if (node.XmlNamespace != WpfXmlNamespaces.Presentation ||
            element.Name.Namespace != Presentation ||
            element.Name.LocalName != node.XmlTypeName)
            return false;

        var elementPos = WpfBindingMigrationEdits.Position(element);
        if (elementPos != (node.Line, node.Column))
            return false;

        if (element.Attribute(Xaml + "Name") is not null || element.Attribute("Name") is not null)
            return false;

        ElementKind kind;
        switch (node.XmlTypeName)
        {
            case "Border": kind = ElementKind.Border; break;
            case "Grid": kind = ElementKind.Grid; break;
            case "StackPanel": kind = ElementKind.StackPanel; break;
            case "DockPanel": kind = ElementKind.DockPanel; break;
            case "Path": kind = ElementKind.Path; break;
            case "TextBlock": kind = ElementKind.TextBlock; break;
            default: return false;
        }

        elementCount++;
        var result = new VisualNode(kind);
        var nodeContext = context.WithXmlNamespaces(node.XmlNamespaces);
        var hasTextAttribute = false;

        foreach (var attr in element.Attributes())
        {
            if (attr.IsNamespaceDeclaration) continue;
            if (attr.Name.Namespace != XNamespace.None && attr.Name.Namespace != Presentation)
                return false;

            var local = attr.Name.LocalName;
            if (!TryParseElementAttribute(kind, local, attr, node, rowType, nodeContext, result, bindings,
                    ref hoistedResourceCount, ref hasTextAttribute))
                return false;
        }

        if (kind == ElementKind.TextBlock)
        {
            if (!node.ChildObjects.IsDefaultOrEmpty || !node.PropertyElements.IsDefaultOrEmpty || element.HasElements)
                return false;

            if (HasNonWhitespaceText(element))
            {
                if (hasTextAttribute) return false;
                var innerText = string.Concat(element.Nodes().OfType<XText>().Select(t => t.Value));
                if (innerText.Length == 0 ||
                    innerText != innerText.Trim() ||
                    innerText.IndexOf('\n') >= 0 ||
                    innerText.IndexOf('\r') >= 0 ||
                    innerText.IndexOf('\t') >= 0 ||
                    innerText.IndexOf("  ", StringComparison.Ordinal) >= 0 ||
                    innerText[0] == '{')
                    return false;
                result.Properties.Add(new PropertyAssign("Text", null, CodeGenUtilities.EscapeStringLiteral(innerText)));
            }

            visual = result;
            return true;
        }

        if (HasNonWhitespaceText(element))
            return false;

        if (kind == ElementKind.Path)
        {
            if (!node.ChildObjects.IsDefaultOrEmpty || !node.PropertyElements.IsDefaultOrEmpty || element.HasElements ||
                !result.Properties.Any(p => p.ResourceKind == ResourceKind.Geometry))
                return false;
            visual = result;
            return true;
        }

        if (kind == ElementKind.Grid)
        {
            XamlPropertyElement? rowDefsProp = null;
            XamlPropertyElement? colDefsProp = null;
            foreach (var prop in node.PropertyElements)
            {
                if (prop.Condition is not null || prop.XmlNamespace != WpfXmlNamespaces.Presentation)
                    return false;
                var propLocal = AfterDot(prop.PropertyName);
                if (propLocal == "RowDefinitions" && rowDefsProp is null)
                    rowDefsProp = prop;
                else if (propLocal == "ColumnDefinitions" && colDefsProp is null)
                    colDefsProp = prop;
                else
                    return false;
            }

            var visualXmlChildren = new List<XElement>();
            XElement? rowDefsXml = null;
            XElement? colDefsXml = null;
            foreach (var childXml in element.Elements())
            {
                if (childXml.Name == Presentation + "Grid.RowDefinitions")
                {
                    if (rowDefsXml is not null) return false;
                    rowDefsXml = childXml;
                }
                else if (childXml.Name == Presentation + "Grid.ColumnDefinitions")
                {
                    if (colDefsXml is not null) return false;
                    colDefsXml = childXml;
                }
                else if (childXml.Name.LocalName.IndexOf('.') >= 0)
                {
                    return false;
                }
                else
                {
                    visualXmlChildren.Add(childXml);
                }
            }

            if ((rowDefsProp is null) != (rowDefsXml is null) ||
                (colDefsProp is null) != (colDefsXml is null))
                return false;

            if (rowDefsProp is not null && rowDefsXml is not null)
            {
                if (!TryParseGridTracks(rowDefsProp, rowDefsXml, isRow: true, out var rows))
                    return false;
                result.RowDefinitions = rows;
            }

            if (colDefsProp is not null && colDefsXml is not null)
            {
                if (!TryParseGridTracks(colDefsProp, colDefsXml, isRow: false, out var cols))
                    return false;
                result.ColumnDefinitions = cols;
            }

            if (visualXmlChildren.Count != node.ChildObjects.Length)
                return false;

            for (var i = 0; i < node.ChildObjects.Length; i++)
            {
                if (!TryBuildVisual(node.ChildObjects[i], visualXmlChildren[i], rowType, nodeContext, bindings,
                        ref elementCount, ref hoistedResourceCount, out var childVisual))
                    return false;
                result.Children.Add(childVisual!);
            }

            visual = result;
            return true;
        }

        // Border, StackPanel, DockPanel: no property elements allowed.
        if (!node.PropertyElements.IsDefaultOrEmpty)
            return false;

        var childElements = element.Elements().ToList();
        if (childElements.Count != node.ChildObjects.Length)
            return false;

        if (kind == ElementKind.Border && node.ChildObjects.Length > 1)
            return false;

        for (var i = 0; i < node.ChildObjects.Length; i++)
        {
            if (!TryBuildVisual(node.ChildObjects[i], childElements[i], rowType, nodeContext, bindings,
                    ref elementCount, ref hoistedResourceCount, out var childVisual))
                return false;
            result.Children.Add(childVisual!);
        }

        visual = result;
        return true;
    }

    private bool TryParseElementAttribute(
        ElementKind kind,
        string localName,
        XAttribute attr,
        XamlObjectNode node,
        INamedTypeSymbol rowType,
        BindingContext context,
        VisualNode target,
        List<TextBinding> bindings,
        ref int hoistedResourceCount,
        ref bool hasTextAttribute)
    {
        var raw = attr.Value;

        // TextBlock.Text may be a compiled binding or literal string.
        if (kind == ElementKind.TextBlock && localName == "Text")
        {
            hasTextAttribute = true;
            if (WpfMarkupExtensionSemantics.IsMarkupAttribute(raw))
            {
                var attrPos = WpfBindingMigrationEdits.Position(attr);
                var assignment = node.PropertyAssignments.FirstOrDefault(a => a.Line == attrPos.Line && a.Column == attrPos.Column)
                    ?? node.PropertyAssignments.FirstOrDefault(a => a.PropertyName == "Text" && a.XmlNamespace.Length == 0);
                if (assignment is null || assignment.Condition is not null)
                    return false;

                if (!TryParseSimpleBind(raw, context, out var propName, out var oneTime))
                    return false;

                if (!WpfNativeDirectBindingPlanner.TryResolveSteps(rowType, propName, context.Compilation, out var steps) ||
                    steps.Length != 1)
                    return false;

                var step = steps[0];
                if (Implements(step.PropertyType, inotifyDataErrorInfoType))
                    return false;

                if (!TryClassifyBoundTextType(step.PropertyType, out var cultureSensitive))
                    return false;

                // The notification mask reserves the sign bit for a complete rebind.
                // Never let an update to one member refresh an unrelated OneTime member.
                if (bindings.Count >= 31)
                    return false;
                var binding = new TextBinding(bindings.Count, attr, assignment, step.Property, step.PropertyType, oneTime, cultureSensitive);
                bindings.Add(binding);
                target.BoundText = binding;
                return true;
            }

            var literalText = raw.StartsWith("{}", StringComparison.Ordinal) ? raw.Substring(2) : raw;
            target.Properties.Add(new PropertyAssign("Text", null, CodeGenUtilities.EscapeStringLiteral(literalText)));
            return true;
        }

        // All other attributes must be pure literals (reject markup extensions like {StaticResource}, {DynamicResource}, etc.).
        if (WpfMarkupExtensionSemantics.IsMarkupAttribute(raw))
            return false;

        // Common FrameworkElement attributes.
        switch (localName)
        {
            case "Margin":
                if (!TryParseThickness(raw, allowNegative: true, out var marginKey, out var marginInit))
                    return false;
                hoistedResourceCount++;
                target.Properties.Add(new PropertyAssign("Margin", null, string.Empty, ResourceKind.Thickness, marginKey, marginInit));
                return true;
            case "Width":
            case "Height":
                if (!TryParseDimension(raw, allowAuto: true, allowInfinity: false, out var dimExpr))
                    return false;
                target.Properties.Add(new PropertyAssign(localName, null, dimExpr));
                return true;
            case "MinWidth":
            case "MinHeight":
                if (!TryParseDimension(raw, allowAuto: false, allowInfinity: false, out var minExpr))
                    return false;
                target.Properties.Add(new PropertyAssign(localName, null, minExpr));
                return true;
            case "MaxWidth":
            case "MaxHeight":
                if (!TryParseDimension(raw, allowAuto: false, allowInfinity: true, out var maxExpr))
                    return false;
                target.Properties.Add(new PropertyAssign(localName, null, maxExpr));
                return true;
            case "Opacity":
                if (!TryParseFiniteDouble(raw, out var opacity))
                    return false;
                target.Properties.Add(new PropertyAssign("Opacity", null, FormatDouble(opacity)));
                return true;
            case "Visibility":
                if (!TryParseEnum("global::System.Windows.Visibility", raw, VisibilityValues, out var visExpr))
                    return false;
                target.Properties.Add(new PropertyAssign("Visibility", null, visExpr));
                return true;
            case "HorizontalAlignment":
                if (!TryParseEnum("global::System.Windows.HorizontalAlignment", raw, HorizontalAlignmentValues, out var hAlignExpr))
                    return false;
                target.Properties.Add(new PropertyAssign("HorizontalAlignment", null, hAlignExpr));
                return true;
            case "VerticalAlignment":
                if (!TryParseEnum("global::System.Windows.VerticalAlignment", raw, VerticalAlignmentValues, out var vAlignExpr))
                    return false;
                target.Properties.Add(new PropertyAssign("VerticalAlignment", null, vAlignExpr));
                return true;
            case "Grid.Row":
                if (!TryParseInt(raw, minValue: 0, out var row))
                    return false;
                target.Properties.Add(new PropertyAssign("Row", "global::System.Windows.Controls.Grid", row.ToString(CultureInfo.InvariantCulture)));
                return true;
            case "Grid.Column":
                if (!TryParseInt(raw, minValue: 0, out var col))
                    return false;
                target.Properties.Add(new PropertyAssign("Column", "global::System.Windows.Controls.Grid", col.ToString(CultureInfo.InvariantCulture)));
                return true;
            case "Grid.RowSpan":
                if (!TryParseInt(raw, minValue: 1, out var rowSpan))
                    return false;
                target.Properties.Add(new PropertyAssign("RowSpan", "global::System.Windows.Controls.Grid", rowSpan.ToString(CultureInfo.InvariantCulture)));
                return true;
            case "Grid.ColumnSpan":
                if (!TryParseInt(raw, minValue: 1, out var colSpan))
                    return false;
                target.Properties.Add(new PropertyAssign("ColumnSpan", "global::System.Windows.Controls.Grid", colSpan.ToString(CultureInfo.InvariantCulture)));
                return true;
            case "DockPanel.Dock":
                if (!TryParseEnum("global::System.Windows.Controls.Dock", raw, DockValues, out var dockExpr))
                    return false;
                target.Properties.Add(new PropertyAssign("Dock", "global::System.Windows.Controls.DockPanel", dockExpr));
                return true;
        }

        if ((localName == "Background" && kind != ElementKind.Path) ||
            (localName == "BorderBrush" && kind == ElementKind.Border) ||
            (localName == "Foreground" && kind == ElementKind.TextBlock) ||
            (localName is "Fill" or "Stroke" && kind == ElementKind.Path))
        {
            if (!TryParseBrush(raw, context.Compilation, out var brushKind, out var brushKey, out var brushInit))
                return false;
            hoistedResourceCount++;
            target.Properties.Add(new PropertyAssign(localName, null, string.Empty, brushKind, brushKey, brushInit));
            return true;
        }

        // Kind-specific attributes.
        switch (kind)
        {
            case ElementKind.Path:
                if (localName != "Data" || !IsLineGeometry(raw))
                    return false;
                hoistedResourceCount++;
                target.Properties.Add(new PropertyAssign("Data", null, string.Empty, ResourceKind.Geometry, raw,
                    "CreateFrozenGeometry(" + CodeGenUtilities.EscapeStringLiteral(raw) + ")"));
                return true;

            case ElementKind.Border:
                switch (localName)
                {
                    case "BorderThickness":
                    case "Padding":
                        if (!TryParseThickness(raw, allowNegative: false, out var tKey, out var tInit))
                            return false;
                        hoistedResourceCount++;
                        target.Properties.Add(new PropertyAssign(localName, null, string.Empty, ResourceKind.Thickness, tKey, tInit));
                        return true;
                    case "CornerRadius":
                        if (!TryParseCornerRadius(raw, out var crKey, out var crInit))
                            return false;
                        hoistedResourceCount++;
                        target.Properties.Add(new PropertyAssign("CornerRadius", null, string.Empty, ResourceKind.CornerRadius, crKey, crInit));
                        return true;
                }
                return false;

            case ElementKind.StackPanel:
                switch (localName)
                {
                    case "Orientation":
                        if (!TryParseEnum("global::System.Windows.Controls.Orientation", raw, OrientationValues, out var orientExpr))
                            return false;
                        target.Properties.Add(new PropertyAssign("Orientation", null, orientExpr));
                        return true;
                }
                return false;

            case ElementKind.DockPanel:
                switch (localName)
                {
                    case "LastChildFill":
                        if (!bool.TryParse(raw.Trim(), out var fill))
                            return false;
                        target.Properties.Add(new PropertyAssign("LastChildFill", null, fill ? "true" : "false"));
                        return true;
                }
                return false;

            case ElementKind.TextBlock:
                switch (localName)
                {
                    case "Padding":
                        if (!TryParseThickness(raw, allowNegative: false, out var padKey, out var padInit))
                            return false;
                        hoistedResourceCount++;
                        target.Properties.Add(new PropertyAssign("Padding", null, string.Empty, ResourceKind.Thickness, padKey, padInit));
                        return true;
                    case "FontSize":
                        if (!WpfLayoutLength.TryParse(raw, out var fontSize) || fontSize <= 0d)
                            return false;
                        target.Properties.Add(new PropertyAssign("FontSize", null, FormatDouble(fontSize)));
                        return true;
                    case "FontWeight":
                        fontWeightNames ??= CollectStaticPropertyNames(context.Compilation, "System.Windows.FontWeights", "System.Windows.FontWeight");
                        if (!fontWeightNames.TryGetValue(raw.Trim(), out var fwName))
                            return false;
                        hoistedResourceCount++;
                        target.Properties.Add(new PropertyAssign("FontWeight", null, string.Empty, ResourceKind.FontWeight,
                            fwName, "global::System.Windows.FontWeights." + fwName));
                        return true;
                    case "FontStyle":
                        fontStyleNames ??= CollectStaticPropertyNames(context.Compilation, "System.Windows.FontStyles", "System.Windows.FontStyle");
                        if (!fontStyleNames.TryGetValue(raw.Trim(), out var fsName))
                            return false;
                        hoistedResourceCount++;
                        target.Properties.Add(new PropertyAssign("FontStyle", null, string.Empty, ResourceKind.FontStyle,
                            fsName, "global::System.Windows.FontStyles." + fsName));
                        return true;
                    case "TextAlignment":
                        if (!TryParseEnum("global::System.Windows.TextAlignment", raw, TextAlignmentValues, out var taExpr))
                            return false;
                        target.Properties.Add(new PropertyAssign("TextAlignment", null, taExpr));
                        return true;
                    case "TextWrapping":
                        if (!TryParseEnum("global::System.Windows.TextWrapping", raw, TextWrappingValues, out var twExpr))
                            return false;
                        target.Properties.Add(new PropertyAssign("TextWrapping", null, twExpr));
                        return true;
                    case "TextTrimming":
                        if (!TryParseEnum("global::System.Windows.TextTrimming", raw, TextTrimmingValues, out var ttExpr))
                            return false;
                        target.Properties.Add(new PropertyAssign("TextTrimming", null, ttExpr));
                        return true;
                }
                return false;
        }

        return false;
    }

    private static bool TryParseGridTracks(XamlPropertyElement property, XElement propertyXml, bool isRow, out List<GridTrack> tracks)
    {
        tracks = new List<GridTrack>();
        if (propertyXml.Attributes().Any(a => !a.IsNamespaceDeclaration) || HasNonWhitespaceText(propertyXml))
            return false;

        var expectedName = isRow ? "RowDefinition" : "ColumnDefinition";
        var lengthAttr = isRow ? "Height" : "Width";
        var minAttr = isRow ? "MinHeight" : "MinWidth";
        var maxAttr = isRow ? "MaxHeight" : "MaxWidth";

        var xmlDefs = propertyXml.Elements().ToList();
        if (xmlDefs.Count != property.ObjectValues.Length)
            return false;

        for (var i = 0; i < property.ObjectValues.Length; i++)
        {
            var defNode = property.ObjectValues[i];
            var defXml = xmlDefs[i];
            if (defNode.Condition is not null ||
                defNode.Key is not null ||
                defNode.FactoryMethod is not null ||
                !defNode.ConstructorArguments.IsDefaultOrEmpty ||
                !defNode.ChildObjects.IsDefaultOrEmpty ||
                !defNode.PropertyElements.IsDefaultOrEmpty ||
                !string.IsNullOrEmpty(defNode.Name) ||
                defNode.XmlNamespace != WpfXmlNamespaces.Presentation ||
                defNode.XmlTypeName != expectedName ||
                defXml.Name != Presentation + expectedName ||
                defXml.HasElements ||
                HasNonWhitespaceText(defXml))
                return false;

            string? lengthExpr = null;
            string? minExpr = null;
            string? maxExpr = null;
            foreach (var attr in defXml.Attributes())
            {
                if (attr.IsNamespaceDeclaration) continue;
                if (attr.Name.Namespace != XNamespace.None && attr.Name.Namespace != Presentation)
                    return false;
                if (WpfMarkupExtensionSemantics.IsMarkupAttribute(attr.Value))
                    return false;
                var local = attr.Name.LocalName;
                if (local == lengthAttr)
                {
                    if (!TryParseGridLength(attr.Value, out lengthExpr))
                        return false;
                }
                else if (local == minAttr)
                {
                    if (!TryParseDimension(attr.Value, allowAuto: false, allowInfinity: false, out minExpr))
                        return false;
                }
                else if (local == maxAttr)
                {
                    if (!TryParseDimension(attr.Value, allowAuto: false, allowInfinity: true, out maxExpr))
                        return false;
                }
                else
                {
                    return false;
                }
            }

            tracks.Add(new GridTrack(lengthExpr, minExpr, maxExpr));
        }

        return true;
    }

    private static bool TryParseSimpleBind(string raw, BindingContext context, out string propertyName, out bool oneTime)
    {
        propertyName = string.Empty;
        oneTime = string.Equals(context.NativeBindingDefaults.Mode, "OneTime", StringComparison.Ordinal);

        if (!WpfMarkupExtensionSemantics.IsMarkupAttribute(raw))
            return false;

        var trimmed = raw.Trim();
        if (trimmed.Length < 4 || trimmed[0] != '{' || trimmed[trimmed.Length - 1] != '}')
            return false;

        var inner = trimmed.Substring(1, trimmed.Length - 2).Trim();
        var space = inner.IndexOfAny(new[] { ' ', '\t', '\r', '\n' });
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
        if (argsText.Length == 0 || argsText.IndexOfAny(new[] { '\\', '{', '}' }) >= 0)
            return false;

        var parts = argsText.Split(',');
        var seenPath = false;
        var seenMode = false;
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i].Trim();
            if (part.Length == 0) return false;
            var eq = part.IndexOf('=');
            if (eq < 0)
            {
                if (i != 0 || seenPath) return false;
                propertyName = Unquote(part);
                seenPath = true;
                continue;
            }

            var key = part.Substring(0, eq).Trim();
            var val = Unquote(part.Substring(eq + 1).Trim());
            if (key == "Path")
            {
                if (seenPath) return false;
                propertyName = val;
                seenPath = true;
            }
            else if (key == "Mode")
            {
                if (seenMode) return false;
                seenMode = true;
                if (val == "OneWay" || val == "Default")
                    oneTime = val == "Default" && string.Equals(context.NativeBindingDefaults.Mode, "OneTime", StringComparison.Ordinal);
                else if (val == "OneTime")
                    oneTime = true;
                else
                    return false;
            }
            else
            {
                return false;
            }
        }

        return seenPath && propertyName.Length > 0 && SyntaxFacts.IsValidIdentifier(propertyName);
    }

    private static bool TryClassifyBoundTextType(ITypeSymbol type, out bool cultureSensitive)
    {
        cultureSensitive = false;
        var unwrapped = WpfExpressionPaths.UnwrapNullable(type);
        if (unwrapped.SpecialType is SpecialType.System_String or SpecialType.System_Boolean)
            return true;

        if (unwrapped.TypeKind == TypeKind.Enum)
            return !HasCustomTypeConverter(unwrapped);

        if (unwrapped.SpecialType is >= SpecialType.System_SByte and <= SpecialType.System_Double)
        {
            cultureSensitive = unwrapped.SpecialType is SpecialType.System_SByte or SpecialType.System_Int16 or
                SpecialType.System_Int32 or SpecialType.System_Int64 or
                SpecialType.System_Decimal or SpecialType.System_Single or SpecialType.System_Double;
            return true;
        }

        return false;
    }

    // Recognize only a small, bounded subset of literal line icons. WPF parses the
    // original string. Curves, relative paths and unusual numeric syntax stay in XAML.
    private static bool IsLineGeometry(string data)
    {
        const string number = @"-?[0-9]{1,9}(?:\.[0-9]{1,9})?";
        const string point = @" *" + number + @" *, *" + number;
        const string line = @"\AM" + point + @"(?: *L" + point + @")+ *Z?\z";
        return data.Length <= 512 && Regex.IsMatch(data, line, RegexOptions.CultureInvariant);
    }

    private bool TryParseBrush(string raw, Compilation compilation, out ResourceKind kind, out string key, out string initExpr)
    {
        kind = ResourceKind.None;
        key = string.Empty;
        initExpr = string.Empty;
        var trimmed = raw.Trim();
        if (trimmed.Length == 0) return false;

        if (trimmed[0] == '#')
        {
            if (!TryParseHexColor(trimmed, out var a, out var r, out var g, out var b))
                return false;
            kind = ResourceKind.HexBrush;
            key = string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}{3:X2}", a, r, g, b);
            initExpr = string.Format(CultureInfo.InvariantCulture, "CreateFrozenBrush(0x{0:X2}, 0x{1:X2}, 0x{2:X2}, 0x{3:X2})", a, r, g, b);
            return true;
        }

        brushNames ??= CollectStaticPropertyNames(compilation, "System.Windows.Media.Brushes", "System.Windows.Media.SolidColorBrush");
        if (brushNames.TryGetValue(trimmed, out var canonical))
        {
            kind = ResourceKind.NamedBrush;
            key = "N:" + canonical;
            initExpr = "global::System.Windows.Media.Brushes." + canonical;
            return true;
        }

        return false;
    }

    private static bool TryParseHexColor(string text, out byte a, out byte r, out byte g, out byte b)
    {
        a = r = g = b = 0;
        if (text.Length == 4)
        {
            if (!TryHexNibble(text[1], out var n0) || !TryHexNibble(text[2], out var n1) || !TryHexNibble(text[3], out var n2))
                return false;
            a = 0xFF;
            r = (byte)(n0 * 17);
            g = (byte)(n1 * 17);
            b = (byte)(n2 * 17);
            return true;
        }
        if (text.Length == 5)
        {
            if (!TryHexNibble(text[1], out var n0) || !TryHexNibble(text[2], out var n1) ||
                !TryHexNibble(text[3], out var n2) || !TryHexNibble(text[4], out var n3))
                return false;
            a = (byte)(n0 * 17);
            r = (byte)(n1 * 17);
            g = (byte)(n2 * 17);
            b = (byte)(n3 * 17);
            return true;
        }
        if (text.Length == 7)
        {
            if (!TryHexByte(text[1], text[2], out r) || !TryHexByte(text[3], text[4], out g) || !TryHexByte(text[5], text[6], out b))
                return false;
            a = 0xFF;
            return true;
        }
        if (text.Length == 9)
        {
            return TryHexByte(text[1], text[2], out a) &&
                TryHexByte(text[3], text[4], out r) &&
                TryHexByte(text[5], text[6], out g) &&
                TryHexByte(text[7], text[8], out b);
        }
        return false;
    }

    private static bool TryHexByte(char hi, char lo, out byte value)
    {
        value = 0;
        if (!TryHexNibble(hi, out var h) || !TryHexNibble(lo, out var l))
            return false;
        value = (byte)((h << 4) | l);
        return true;
    }

    private static bool TryHexNibble(char ch, out int value)
    {
        if (ch >= '0' && ch <= '9') { value = ch - '0'; return true; }
        if (ch >= 'a' && ch <= 'f') { value = ch - 'a' + 10; return true; }
        if (ch >= 'A' && ch <= 'F') { value = ch - 'A' + 10; return true; }
        value = 0;
        return false;
    }

    private static bool TryParseThickness(string raw, bool allowNegative, out string key, out string initExpr)
    {
        key = string.Empty;
        initExpr = string.Empty;
        if (!TrySplitNumericList(raw, out var tokens))
            return false;
        if (tokens.Count != 1 && tokens.Count != 2 && tokens.Count != 4)
            return false;

        var values = new double[tokens.Count];
        for (var i = 0; i < tokens.Count; i++)
        {
            if (!WpfLayoutLength.TryParse(tokens[i], out var v))
                return false;
            if (!allowNegative && v < 0d)
                return false;
            values[i] = v;
        }

        double l, t, r, b;
        if (values.Length == 1) { l = t = r = b = values[0]; }
        else if (values.Length == 2) { l = r = values[0]; t = b = values[1]; }
        else { l = values[0]; t = values[1]; r = values[2]; b = values[3]; }

        key = string.Format(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R},{3:R}", l, t, r, b);
        initExpr = l == t && t == r && r == b
            ? "new global::System.Windows.Thickness(" + FormatDouble(l) + ")"
            : "new global::System.Windows.Thickness(" + FormatDouble(l) + ", " + FormatDouble(t) + ", " + FormatDouble(r) + ", " + FormatDouble(b) + ")";
        return true;
    }

    private static bool TryParseCornerRadius(string raw, out string key, out string initExpr)
    {
        key = string.Empty;
        initExpr = string.Empty;
        if (!TrySplitNumericList(raw, out var tokens))
            return false;
        if (tokens.Count != 1 && tokens.Count != 4)
            return false;

        var values = new double[tokens.Count];
        for (var i = 0; i < tokens.Count; i++)
        {
            if (!double.TryParse(tokens[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ||
                double.IsNaN(v) || double.IsInfinity(v) || v < 0d)
                return false;
            values[i] = v;
        }

        double tl, tr, br, bl;
        if (values.Length == 1) { tl = tr = br = bl = values[0]; }
        else { tl = values[0]; tr = values[1]; br = values[2]; bl = values[3]; }

        key = string.Format(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R},{3:R}", tl, tr, br, bl);
        initExpr = tl == tr && tr == br && br == bl
            ? "new global::System.Windows.CornerRadius(" + FormatDouble(tl) + ")"
            : "new global::System.Windows.CornerRadius(" + FormatDouble(tl) + ", " + FormatDouble(tr) + ", " + FormatDouble(br) + ", " + FormatDouble(bl) + ")";
        return true;
    }

    private static bool TryParseGridLength(string raw, out string expr)
    {
        expr = string.Empty;
        var trimmed = raw.Trim();
        if (trimmed.Length == 0) return false;
        if (string.Equals(trimmed, "Auto", StringComparison.OrdinalIgnoreCase))
        {
            expr = "global::System.Windows.GridLength.Auto";
            return true;
        }
        if (trimmed == "*")
        {
            expr = "new global::System.Windows.GridLength(1d, global::System.Windows.GridUnitType.Star)";
            return true;
        }
        if (trimmed[trimmed.Length - 1] == '*')
        {
            var numberPart = trimmed.Substring(0, trimmed.Length - 1).Trim();
            if (!double.TryParse(numberPart, NumberStyles.Float, CultureInfo.InvariantCulture, out var weight) ||
                double.IsNaN(weight) || double.IsInfinity(weight) || weight < 0d)
                return false;
            expr = "new global::System.Windows.GridLength(" + FormatDouble(weight) + ", global::System.Windows.GridUnitType.Star)";
            return true;
        }
        if (!WpfLayoutLength.TryParse(trimmed, out var px) || px < 0d)
            return false;
        expr = "new global::System.Windows.GridLength(" + FormatDouble(px) + ", global::System.Windows.GridUnitType.Pixel)";
        return true;
    }

    private static bool TryParseDimension(string raw, bool allowAuto, bool allowInfinity, out string expr)
    {
        expr = string.Empty;
        var trimmed = raw.Trim();
        if (trimmed.Length == 0) return false;
        if (allowAuto && (string.Equals(trimmed, "Auto", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(trimmed, "NaN", StringComparison.OrdinalIgnoreCase)))
        {
            expr = "double.NaN";
            return true;
        }
        if (allowInfinity && string.Equals(trimmed, "Infinity", StringComparison.OrdinalIgnoreCase))
        {
            expr = "double.PositiveInfinity";
            return true;
        }
        if (!WpfLayoutLength.TryParse(trimmed, out var value) || value < 0d)
            return false;
        expr = FormatDouble(value);
        return true;
    }

    private static bool TryParseFiniteDouble(string raw, out double value)
    {
        if (!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return false;
        return !double.IsNaN(value) && !double.IsInfinity(value);
    }

    private static bool TryParseInt(string raw, int minValue, out int value) =>
        int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= minValue;

    private static bool TryParseEnum(string enumTypeFullName, string raw, string[] allowedMembers, out string expr)
    {
        expr = string.Empty;
        var trimmed = raw.Trim();
        for (var i = 0; i < allowedMembers.Length; i++)
        {
            if (string.Equals(trimmed, allowedMembers[i], StringComparison.OrdinalIgnoreCase))
            {
                expr = enumTypeFullName + "." + allowedMembers[i];
                return true;
            }
        }
        return false;
    }

    private static bool TrySplitNumericList(string raw, out List<string> tokens)
    {
        tokens = new List<string>();
        var trimmed = raw.Trim();
        if (trimmed.Length == 0) return false;

        var i = 0;
        var expectValue = true;
        while (i < trimmed.Length)
        {
            while (i < trimmed.Length && char.IsWhiteSpace(trimmed[i])) i++;
            if (i >= trimmed.Length) break;
            if (trimmed[i] == ',') return false; // Leading or consecutive comma

            var start = i;
            while (i < trimmed.Length && trimmed[i] != ',' && !char.IsWhiteSpace(trimmed[i])) i++;
            tokens.Add(trimmed.Substring(start, i - start));
            expectValue = false;

            while (i < trimmed.Length && char.IsWhiteSpace(trimmed[i])) i++;
            if (i < trimmed.Length && trimmed[i] == ',')
            {
                i++;
                expectValue = true;
            }
        }

        return !expectValue && tokens.Count > 0;
    }

    private static string FormatDouble(double value)
    {
        if (double.IsNaN(value)) return "double.NaN";
        if (double.IsPositiveInfinity(value)) return "double.PositiveInfinity";
        if (double.IsNegativeInfinity(value)) return "double.NegativeInfinity";
        return value.ToString("R", CultureInfo.InvariantCulture) + "d";
    }

    private static bool HasNonWhitespaceText(XElement element) =>
        element.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value));

    private static bool HasCustomTypeConverter(ITypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
            if (current.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.ComponentModel.TypeConverterAttribute"))
                return true;
        return false;
    }

    private static bool Implements(ITypeSymbol type, INamedTypeSymbol? iface) =>
        iface is not null && (SymbolEqualityComparer.Default.Equals(type, iface) ||
            type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, iface)));

    private static bool IsAccessibleFromAssembly(ITypeSymbol type, IAssemblySymbol compilationAssembly)
    {
        if (type is IArrayTypeSymbol arrayType)
            return IsAccessibleFromAssembly(arrayType.ElementType, compilationAssembly);

        if (type is not INamedTypeSymbol named)
            return type.SpecialType != SpecialType.None;

        for (INamedTypeSymbol? current = named; current is not null; current = current.ContainingType)
        {
            if (current.IsFileLocal)
                return false;

            switch (current.DeclaredAccessibility)
            {
                case Accessibility.Public:
                    break;
                case Accessibility.Internal:
                case Accessibility.ProtectedOrInternal:
                    if (current.ContainingAssembly is null ||
                        (!SymbolEqualityComparer.Default.Equals(current.ContainingAssembly, compilationAssembly) &&
                         !current.ContainingAssembly.GivesAccessTo(compilationAssembly)))
                        return false;
                    break;
                default:
                    return false;
            }

            foreach (var typeArg in current.TypeArguments)
            {
                if (!IsAccessibleFromAssembly(typeArg, compilationAssembly))
                    return false;
            }
        }

        return true;
    }

    private static string AfterDot(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot >= 0 ? name.Substring(dot + 1) : name;
    }

    private static string Unquote(string value) =>
        value.Length >= 2 &&
        ((value[0] == '\'' && value[value.Length - 1] == '\'') || (value[0] == '"' && value[value.Length - 1] == '"'))
            ? value.Substring(1, value.Length - 2).Trim()
            : value;

    internal void Apply(XElement root, string localPrefix, string identity)
    {
        if (entries.Count == 0) return;
        var templateNs = root.GetNamespaceOfPrefix(localPrefix);
        if (templateNs is null) return;

        var hostName = templateNs + ClassName(identity);
        for (var slot = 0; slot < entries.Count; slot++)
        {
            var template = entries[slot].TemplateElement;
            template.RemoveNodes();
            var host = new XElement(hostName);
            if (entries.Count > 1)
                host.Add(new XAttribute("Slot", slot.ToString(CultureInfo.InvariantCulture)));
            template.Add(host);
        }
    }

    internal ImmutableArray<WpfBindingExplanation> DescribeExplanations(string text)
    {
        if (entries.Count == 0) return ImmutableArray<WpfBindingExplanation>.Empty;
        var source = SourceText.From(text);
        var builder = ImmutableArray.CreateBuilder<WpfBindingExplanation>(TotalBindingCount);
        foreach (var entry in entries)
        {
            foreach (var binding in entry.Bindings)
            {
                var (line, column) = WpfBindingMigrationEdits.Position(binding.Attribute);
                if (line < 1 || line > source.Lines.Count) continue;
                var offset = source.Lines[line - 1].Start + Math.Max(0, column - 1);
                var span = WpfBindingMigrationEdits.TryGetValueSpan(text, offset, out var start, out var end)
                    ? TextSpan.FromBounds(start, end)
                    : new TextSpan(offset, 0);
                var description = $"Generated C# instantiates the DataTemplate visual tree directly and reads {binding.Property.Name} without BAML or BindingExpression.";
                if (!binding.OneTime && WpfRefreshDetails.ForProperty(binding.Property) is { } refresh)
                    description += " " + refresh;
                var message = $"[compiled-template] Direct Text binding. {description}";
                builder.Add(new WpfBindingExplanation(span, source.Lines.GetLinePositionSpan(span), "Direct", "compiled-template", message, null));
            }
        }
        return builder.ToImmutable();
    }

    // Keep declaration order independent of dictionary iteration. Box immutable value
    // types here, so SetValue reuses the same object in every visual instance.
    private sealed class HoistedPool
    {
        private readonly Dictionary<(ResourceKind Kind, string Key), string> fields = new();
        internal List<(string Type, string Field, string Init)> Declarations { get; } = new();
        internal bool UsesCreateFrozenBrush { get; private set; }
        internal bool UsesCreateFrozenGeometry { get; private set; }

        internal void Scan(VisualNode node)
        {
            foreach (var prop in node.Properties)
            {
                if (prop.ResourceKind == ResourceKind.None) continue;
                var key = (prop.ResourceKind, prop.ResourceKey!);
                if (fields.ContainsKey(key)) continue;
                var field = "__resource" + Declarations.Count.ToString(CultureInfo.InvariantCulture);
                var type = prop.ResourceKind switch
                {
                    ResourceKind.NamedBrush or ResourceKind.HexBrush => "global::System.Windows.Media.SolidColorBrush",
                    ResourceKind.Geometry => "global::System.Windows.Media.Geometry",
                    _ => "object"
                };
                fields.Add(key, field);
                Declarations.Add((type, field, prop.ResourceInit!));
                UsesCreateFrozenBrush |= prop.ResourceKind == ResourceKind.HexBrush;
                UsesCreateFrozenGeometry |= prop.ResourceKind == ResourceKind.Geometry;
            }
            foreach (var child in node.Children)
                Scan(child);
        }

        internal string Resolve(PropertyAssign prop) => prop.ResourceKind == ResourceKind.None
            ? prop.DirectExpr
            : fields[(prop.ResourceKind, prop.ResourceKey!)];
    }

    internal string Emit(XamlDocumentModel document, string identity, string? targetQueue)
    {
        if (entries.Count == 0 || string.IsNullOrWhiteSpace(document.ClassName))
            return string.Empty;

        var pool = new HoistedPool();
        foreach (var entry in entries)
            pool.Scan(entry.Root);

        var className = ClassName(identity);
        var hasNamespace = !string.IsNullOrWhiteSpace(document.ClassNamespace);
        var controlsAlias = "__WXSG_Controls_" + identity;
        var controlsPrefix = hasNamespace ? controlsAlias + "." : "global::System.Windows.Controls.";
        var anyCulture = entries.Any(e => e.UsesCulture);
        var anyLive = HasLiveEntries;
        var keepOneTime = anyLive && entries.Any(e => e.Bindings.Any(b => b.OneTime));
        if (!anyLive) targetQueue = null;
        var allLive = entries.All(e => e.HasLiveBindings);
        var maxBindings = entries.Max(e => e.Bindings.Count);
        var singleSlot = entries.Count == 1;

        var sb = new StringBuilder(4096);
        sb.AppendLine();
        sb.AppendLine("#nullable disable");
        if (hasNamespace)
        {
            var escapedNamespace = string.Join(".", document.ClassNamespace.Split('.').Select(CodeGenUtilities.EscapeIdentifier));
            sb.Append("namespace ").AppendLine(escapedNamespace);
            sb.AppendLine("{");
            sb.Append("    using ").Append(controlsAlias).AppendLine(" = global::System.Windows.Controls;");
            sb.AppendLine();
        }

        var indent = hasNamespace ? "    " : "";
        var pad = indent + "    ";
        sb.Append(indent).Append("public sealed class ").Append(className).AppendLine(" : global::System.Windows.Controls.Decorator");
        if (targetQueue is not null)
        {
            sb.AppendLine("#if " + BatchGuard);
            sb.Append(pad).Append(", ").Append(targetQueue).AppendLine(".IUiBatchTarget");
            sb.AppendLine("#endif");
        }
        sb.Append(indent).AppendLine("{");
        sb.AppendLine("#if " + WpfNativeDirectBindingEmitter.TemporarySymbol);
        if (!singleSlot)
            sb.Append(pad).AppendLine("public int Slot { get; set; }");
        sb.AppendLine("#else");

        if (pool.UsesCreateFrozenBrush)
        {
            sb.Append(pad).AppendLine("private static global::System.Windows.Media.SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)");
            sb.Append(pad).AppendLine("{");
            sb.Append(pad).AppendLine("    var brush = new global::System.Windows.Media.SolidColorBrush(global::System.Windows.Media.Color.FromArgb(a, r, g, b));");
            sb.Append(pad).AppendLine("    brush.Freeze();");
            sb.Append(pad).AppendLine("    return brush;");
            sb.Append(pad).AppendLine("}");
            sb.AppendLine();
        }

        if (pool.UsesCreateFrozenGeometry)
        {
            sb.Append(pad).AppendLine("private static global::System.Windows.Media.Geometry CreateFrozenGeometry(string data)");
            sb.Append(pad).AppendLine("{");
            sb.Append(pad).AppendLine("    var geometry = global::System.Windows.Media.Geometry.Parse(data);");
            sb.Append(pad).AppendLine("    if (!geometry.IsFrozen) geometry.Freeze();");
            sb.Append(pad).AppendLine("    return geometry;");
            sb.Append(pad).AppendLine("}");
            sb.AppendLine();
        }

        foreach (var (type, field, init) in pool.Declarations)
            sb.Append(pad).Append("private static readonly ").Append(type).Append(' ').Append(field).Append(" = ").Append(init).AppendLine(";");
        if (pool.Declarations.Count != 0)
            sb.AppendLine();

        sb.Append(pad).Append("static ").Append(className).AppendLine("()");
        sb.Append(pad).AppendLine("{");
        sb.Append(pad).Append("    DataContextProperty.OverrideMetadata(typeof(").Append(className).AppendLine("),");
        sb.Append(pad).AppendLine("        new global::System.Windows.FrameworkPropertyMetadata(OnDataContextChanged));");
        sb.Append(pad).AppendLine("}");
        sb.AppendLine();

        if (anyLive)
        {
            sb.AppendLine(WpfPropertyLinkEmitter.Emit(pad, className));
            sb.AppendLine();
        }

        if (!singleSlot)
            sb.Append(pad).AppendLine("private volatile int slot = -1;");
        else if (anyLive)
            sb.Append(pad).AppendLine("private const int slot = 0;");
        for (var i = 0; i < maxBindings; i++)
            sb.Append(pad).Append("private ").Append(controlsPrefix).Append("TextBlock tb").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(";");
        sb.Append(pad).AppendLine("private object currentRow;");
        sb.Append(pad).AppendLine("private bool hasText;");
        sb.Append(pad).AppendLine("private bool refreshing;");
        sb.Append(pad).AppendLine("private bool rebind;");
        if (anyLive)
        {
            sb.Append(pad).AppendLine("private readonly object sync = new object();");
            sb.Append(pad).AppendLine("private volatile global::System.ComponentModel.INotifyPropertyChanged source;");
            sb.Append(pad).AppendLine("private volatile int rowGeneration;");
            sb.Append(pad).AppendLine("private PropertyLink rowLink;");
            sb.Append(pad).AppendLine("private bool suspended;");
            if (keepOneTime) sb.Append(pad).AppendLine("private int resumeMask = -1;");
            sb.Append(pad).AppendLine("private int pendingUiMask;");
            sb.Append(pad).AppendLine("private int queuedGeneration;");
            sb.Append(pad).AppendLine("private int queuedMask;");
            sb.Append(pad).AppendLine("private int reservation;");
            sb.Append(pad).AppendLine("private bool pending;");
        }
        sb.AppendLine();

        sb.Append(pad).Append("public ").Append(className).AppendLine("()");
        sb.Append(pad).AppendLine("{");
        if (singleSlot)
            sb.Append(pad).AppendLine("    Build0();");
        if (anyLive)
        {
            // Non-capturing handlers let Roslyn cache both delegates across all realized rows.
            sb.Append(pad).Append("    Unloaded += (sender, e) => ((").Append(className).AppendLine(")sender).OnUnloaded();");
            sb.Append(pad).Append("    Loaded += (sender, e) => ((").Append(className).AppendLine(")sender).OnLoaded();");
        }
        sb.Append(pad).AppendLine("}");
        sb.AppendLine();

        if (!singleSlot)
        {
            sb.Append(pad).AppendLine("public int Slot");
            sb.Append(pad).AppendLine("{");
            sb.Append(pad).AppendLine("    get { return slot; }");
            sb.Append(pad).AppendLine("    set");
            sb.Append(pad).AppendLine("    {");
            sb.Append(pad).AppendLine("        if (slot == value) return;");
            sb.Append(pad).AppendLine("        slot = value;");
            if (keepOneTime) sb.Append(pad).AppendLine("        resumeMask = -1;");
            if (anyLive)
            {
                sb.Append(pad).AppendLine("        DetachSource();");
                sb.Append(pad).AppendLine("        pendingUiMask = 0;");
            }
            sb.Append(pad).AppendLine("        currentRow = null;");
            sb.Append(pad).AppendLine("        hasText = false;");
            for (var i = 0; i < maxBindings; i++)
                sb.Append(pad).Append("        tb").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(" = null;");
            sb.Append(pad).AppendLine("        switch (value)");
            sb.Append(pad).AppendLine("        {");
            for (var s = 0; s < entries.Count; s++)
            {
                var idx = s.ToString(CultureInfo.InvariantCulture);
                sb.Append(pad).Append("            case ").Append(idx).Append(": Build").Append(idx).AppendLine("(); break;");
            }
            sb.Append(pad).AppendLine("            default: Child = null; break;");
            sb.Append(pad).AppendLine("        }");
            sb.Append(pad).Append("        if (IsInitialized").Append(anyLive ? " && !suspended" : "").AppendLine(") BindRow();");
            sb.Append(pad).AppendLine("    }");
            sb.Append(pad).AppendLine("}");
            sb.AppendLine();
        }

        for (var s = 0; s < entries.Count; s++)
            EmitBuildMethod(sb, pad, s, entries[s], pool, controlsPrefix, singleSlot);

        sb.Append(pad).AppendLine("protected override void OnInitialized(global::System.EventArgs e)");
        sb.Append(pad).AppendLine("{");
        sb.Append(pad).AppendLine("    BindRow();");
        sb.Append(pad).AppendLine("    base.OnInitialized(e);");
        sb.Append(pad).AppendLine("}");
        sb.AppendLine();

        sb.Append(pad).AppendLine("private static void OnDataContextChanged(global::System.Windows.DependencyObject d,");
        sb.Append(pad).AppendLine("    global::System.Windows.DependencyPropertyChangedEventArgs e)");
        sb.Append(pad).AppendLine("{");
        sb.Append(pad).Append("    var host = (").Append(className).AppendLine(")d;");
        if (keepOneTime) sb.Append(pad).AppendLine("    host.resumeMask = -1;");
        sb.Append(pad).Append("    if (host.IsInitialized").Append(anyLive ? " && !host.suspended" : "").AppendLine(") host.BindRow();");
        sb.Append(pad).AppendLine("}");
        sb.AppendLine();

        if (anyCulture)
            EmitNumberTextBlock(sb, pad, className, controlsPrefix, anyLive, keepOneTime);

        if (anyLive)
        {
            sb.Append(pad).AppendLine("private void OnUnloaded()");
            sb.Append(pad).AppendLine("{");
            // Merely leaving the visual tree does not change a OneTime source. Keep
            // the rendered text, without retaining a row after its context changes.
            if (keepOneTime)
                sb.Append(pad).AppendLine("    if (!suspended) resumeMask = hasText && currentRow != null ? PropertyMask(slot, null) : -1;");
            sb.Append(pad).AppendLine("    suspended = true;");
            sb.Append(pad).AppendLine("    DetachSource();");
            sb.Append(pad).AppendLine("    currentRow = null;");
            sb.Append(pad).AppendLine("    pendingUiMask = 0;");
            sb.Append(pad).AppendLine("}");
            sb.AppendLine();

            sb.Append(pad).AppendLine("private void OnLoaded()");
            sb.Append(pad).AppendLine("{");
            sb.Append(pad).AppendLine("    if (suspended)");
            sb.Append(pad).AppendLine("    {");
            sb.Append(pad).AppendLine("        suspended = false;");
            sb.Append(pad).AppendLine("        BindRow();");
            sb.Append(pad).AppendLine("    }");
            sb.Append(pad).AppendLine("    else if (currentRow == null && DataContext != null)");
            sb.Append(pad).AppendLine("    {");
            sb.Append(pad).AppendLine("        BindRow();");
            sb.Append(pad).AppendLine("    }");
            sb.Append(pad).AppendLine("}");
            sb.AppendLine();

            if (!allLive)
            {
                sb.Append(pad).AppendLine("private static bool HasLiveBindings(int index)");
                sb.Append(pad).AppendLine("{");
                sb.Append(pad).AppendLine("    switch (index)");
                sb.Append(pad).AppendLine("    {");
                for (var s = 0; s < entries.Count; s++)
                {
                    if (entries[s].HasLiveBindings)
                        sb.Append(pad).Append("        case ").Append(s.ToString(CultureInfo.InvariantCulture)).AppendLine(": return true;");
                }
                sb.Append(pad).AppendLine("        default: return false;");
                sb.Append(pad).AppendLine("    }");
                sb.Append(pad).AppendLine("}");
                sb.AppendLine();
            }

            sb.Append(pad).AppendLine("private void DetachSource()");
            sb.Append(pad).AppendLine("{");
            sb.Append(pad).AppendLine("    source = null;");
            sb.Append(pad).AppendLine("    unchecked { rowGeneration++; }");
            if (targetQueue is not null)
            {
                sb.AppendLine("#if " + BatchGuard);
                sb.Append(pad).AppendLine("    batchMask = 0;");
                sb.AppendLine("#endif");
            }
            sb.Append(pad).AppendLine("    if (rowLink != null) rowLink.Detach();");
            sb.Append(pad).AppendLine("}");
            sb.AppendLine();
        }

        sb.Append(pad).AppendLine("private void BindRow()");
        sb.Append(pad).AppendLine("{");
        sb.Append(pad).AppendLine("    rebind = true;");
        sb.Append(pad).AppendLine("    Refresh(-1);");
        sb.Append(pad).AppendLine("}");
        sb.AppendLine();

        EmitRefreshMethod(sb, pad, className, anyLive, allLive, keepOneTime, entries.Count);
        EmitClearTexts(sb, pad, maxBindings);
        EmitCanRecover(sb, pad);
        EmitApplyMethod(sb, pad, singleSlot);

        if (anyLive)
        {
            EmitPropertyMask(sb, pad, singleSlot);
            EmitOnSourcePropertyChanged(sb, pad, targetQueue);
        }

        sb.AppendLine("#endif");
        sb.Append(indent).AppendLine("}");
        if (hasNamespace)
            sb.AppendLine("}");
        sb.AppendLine("#nullable restore");
        return sb.ToString();
    }

    private static void EmitBuildMethod(StringBuilder sb, string pad, int slot, TemplateEntry entry, HoistedPool pool, string controlsPrefix, bool singleSlot)
    {
        sb.Append(pad).Append("private void Build").Append(slot.ToString(CultureInfo.InvariantCulture)).AppendLine("()");
        sb.Append(pad).AppendLine("{");
        var counter = 0;
        var rootVar = EmitVisualCreation(sb, pad + "    ", entry.Root, pool, controlsPrefix, ref counter,
            parent: singleSlot ? "this" : null, decorator: true);
        // A slot can change while the host is displayed. Publish that tree only once complete.
        if (!singleSlot)
            sb.Append(pad).Append("    Child = ").Append(rootVar).AppendLine(";");
        sb.Append(pad).AppendLine("}");
        sb.AppendLine();
    }

    private static string EmitVisualCreation(StringBuilder sb, string pad, VisualNode node, HoistedPool pool,
        string controlsPrefix, ref int counter, string? parent, bool decorator)
    {
        var varName = "e" + (counter++).ToString(CultureInfo.InvariantCulture);
        var controlType = node.Kind switch
        {
            ElementKind.Path => "global::System.Windows.Shapes.Path",
            ElementKind.TextBlock when node.BoundText is { CultureSensitive: true } => "NumberTextBlock",
            _ => controlsPrefix + node.Kind
        };

        sb.Append(pad).Append("var ").Append(varName).Append(" = new ").Append(controlType).AppendLine("();");

        foreach (var prop in node.Properties)
        {
            var expr = pool.Resolve(prop);
            if (prop.AttachedOwner is not null)
            {
                sb.Append(pad).Append(prop.AttachedOwner).Append(".Set").Append(prop.PropertyName)
                    .Append('(').Append(varName).Append(", ").Append(expr).AppendLine(");");
            }
            else if (prop.ResourceKind is ResourceKind.Thickness or ResourceKind.CornerRadius or ResourceKind.FontWeight or ResourceKind.FontStyle)
            {
                sb.Append(pad).Append(varName).Append(".SetValue(").Append(controlType)
                    .Append('.').Append(prop.PropertyName).Append("Property, ").Append(expr).AppendLine(");");
            }
            else
            {
                sb.Append(pad).Append(varName).Append('.').Append(prop.PropertyName)
                    .Append(" = ").Append(expr).AppendLine(";");
            }
        }

        if (node.BoundText is { } bound)
        {
            sb.Append(pad).Append("tb").Append(bound.Index.ToString(CultureInfo.InvariantCulture))
                .Append(" = ").Append(varName).AppendLine(";");
        }

        if (node.RowDefinitions is { Count: > 0 } rows)
        {
            for (var i = 0; i < rows.Count; i++)
            {
                var track = rows[i];
                if (track.LengthExpr is null && track.MinExpr is null && track.MaxExpr is null)
                {
                    sb.Append(pad).Append(varName).Append(".RowDefinitions.Add(new ").Append(controlsPrefix).AppendLine("RowDefinition());");
                }
                else
                {
                    var rVar = "r" + (counter++).ToString(CultureInfo.InvariantCulture);
                    sb.Append(pad).Append("var ").Append(rVar).Append(" = new ").Append(controlsPrefix).AppendLine("RowDefinition();");
                    if (track.LengthExpr is not null)
                        sb.Append(pad).Append(rVar).Append(".Height = ").Append(track.LengthExpr).AppendLine(";");
                    if (track.MinExpr is not null)
                        sb.Append(pad).Append(rVar).Append(".MinHeight = ").Append(track.MinExpr).AppendLine(";");
                    if (track.MaxExpr is not null)
                        sb.Append(pad).Append(rVar).Append(".MaxHeight = ").Append(track.MaxExpr).AppendLine(";");
                    sb.Append(pad).Append(varName).Append(".RowDefinitions.Add(").Append(rVar).AppendLine(");");
                }
            }
        }

        if (node.ColumnDefinitions is { Count: > 0 } cols)
        {
            for (var i = 0; i < cols.Count; i++)
            {
                var track = cols[i];
                if (track.LengthExpr is null && track.MinExpr is null && track.MaxExpr is null)
                {
                    sb.Append(pad).Append(varName).Append(".ColumnDefinitions.Add(new ").Append(controlsPrefix).AppendLine("ColumnDefinition());");
                }
                else
                {
                    var cVar = "c" + (counter++).ToString(CultureInfo.InvariantCulture);
                    sb.Append(pad).Append("var ").Append(cVar).Append(" = new ").Append(controlsPrefix).AppendLine("ColumnDefinition();");
                    if (track.LengthExpr is not null)
                        sb.Append(pad).Append(cVar).Append(".Width = ").Append(track.LengthExpr).AppendLine(";");
                    if (track.MinExpr is not null)
                        sb.Append(pad).Append(cVar).Append(".MinWidth = ").Append(track.MinExpr).AppendLine(";");
                    if (track.MaxExpr is not null)
                        sb.Append(pad).Append(cVar).Append(".MaxWidth = ").Append(track.MaxExpr).AppendLine(";");
                    sb.Append(pad).Append(varName).Append(".ColumnDefinitions.Add(").Append(cVar).AppendLine(");");
                }
            }
        }

        // Attach parents first. Adding a completed subtree makes WPF revisit every
        // descendant for inherited values and styles each time an ancestor is added.
        if (parent is not null)
        {
            if (decorator)
                sb.Append(pad).Append(parent).Append(".Child = ").Append(varName).AppendLine(";");
            else
                sb.Append(pad).Append(parent).Append(".Children.Add(").Append(varName).AppendLine(");");
        }
        foreach (var child in node.Children)
            EmitVisualCreation(sb, pad, child, pool, controlsPrefix, ref counter, varName, node.Kind == ElementKind.Border);

        return varName;
    }

    private static void EmitRefreshMethod(StringBuilder sb, string pad, string className, bool anyLive, bool allLive, bool keepOneTime, int slotCount)
    {
        sb.Append(pad).AppendLine("private void Refresh(int mask)");
        sb.Append(pad).AppendLine("{");
        sb.Append(pad).AppendLine("    if (refreshing)");
        sb.Append(pad).AppendLine("    {");
        if (anyLive)
            sb.Append(pad).AppendLine("        pendingUiMask |= mask;");
        sb.Append(pad).AppendLine("        return;");
        sb.Append(pad).AppendLine("    }");
        sb.Append(pad).AppendLine("    refreshing = true;");
        sb.Append(pad).AppendLine("    try");
        sb.Append(pad).AppendLine("    {");
        sb.Append(pad).AppendLine("        var currentMask = mask;");
        sb.Append(pad).AppendLine("        while (true)");
        sb.Append(pad).AppendLine("        {");
        sb.Append(pad).AppendLine("            if (rebind)");
        sb.Append(pad).AppendLine("            {");
        sb.Append(pad).AppendLine("                rebind = false;");
        // A rebind consumes the queued refresh. Replaying an older mask after a
        // getter replaces DataContext can otherwise read a OneTime value twice.
        if (anyLive) sb.Append(pad).AppendLine("                pendingUiMask = 0;");
        if (keepOneTime)
        {
            sb.Append(pad).AppendLine("                currentMask = resumeMask;");
            sb.Append(pad).AppendLine("                resumeMask = -1;");
        }
        else
            sb.Append(pad).AppendLine("                currentMask = -1;");
        sb.Append(pad).Append("                var row = ").Append(anyLive ? "suspended ? null : DataContext" : "DataContext").AppendLine(";");
        sb.Append(pad).AppendLine("                if (global::System.Object.ReferenceEquals(row, global::System.Windows.Data.BindingOperations.DisconnectedSource))");
        sb.Append(pad).AppendLine("                {");
        if (anyLive) sb.Append(pad).AppendLine("                    DetachSource();");
        sb.Append(pad).AppendLine("                    currentRow = null;");
        if (anyLive) sb.Append(pad).AppendLine("                    pendingUiMask = 0;");
        sb.Append(pad).AppendLine("                    if (!rebind) return;");
        sb.Append(pad).AppendLine("                    continue;");
        sb.Append(pad).AppendLine("                }");
        sb.Append(pad).AppendLine("                if (!global::System.Object.ReferenceEquals(currentRow, row))");
        sb.Append(pad).AppendLine("                {");
        if (anyLive) sb.Append(pad).AppendLine("                    DetachSource();");
        sb.Append(pad).AppendLine("                    currentRow = row;");
        sb.Append(pad).AppendLine("                    if (row == null)");
        sb.Append(pad).AppendLine("                    {");
        sb.Append(pad).AppendLine("                        ClearTexts();");
        if (anyLive) sb.Append(pad).AppendLine("                        pendingUiMask = 0;");
        sb.Append(pad).AppendLine("                        if (!rebind) return;");
        sb.Append(pad).AppendLine("                        continue;");
        sb.Append(pad).AppendLine("                    }");
        if (anyLive)
        {
            var liveCheck = slotCount == 1
                ? ""
                : allLive
                    ? "slot >= 0 && slot < " + slotCount.ToString(CultureInfo.InvariantCulture) + " && "
                    : "HasLiveBindings(slot) && ";
            sb.Append(pad).Append("                    if (").Append(liveCheck)
                .AppendLine("row is global::System.ComponentModel.INotifyPropertyChanged notifier)");
            sb.Append(pad).AppendLine("                    {");
            sb.Append(pad).AppendLine("                        if (rowLink == null)");
            sb.Append(pad).Append("                            rowLink = new PropertyLink(new global::System.WeakReference<")
                .Append(className).AppendLine(">(this));");
            sb.Append(pad).AppendLine("                        try");
            sb.Append(pad).AppendLine("                        {");
            sb.Append(pad).AppendLine("                            rowLink.Attach(notifier);");
            sb.Append(pad).AppendLine("                            if (!suspended) source = notifier;");
            sb.Append(pad).AppendLine("                        }");
            sb.Append(pad).AppendLine("                        catch (global::System.Exception error) when (CanRecover(error))");
            sb.Append(pad).AppendLine("                        {");
            sb.Append(pad).AppendLine("                            source = null;");
            sb.Append(pad).AppendLine("                            currentRow = null;");
            sb.Append(pad).AppendLine("                            pendingUiMask = 0;");
            sb.Append(pad).AppendLine("                            ClearTexts();");
            sb.Append(pad).AppendLine("                            if (!rebind) return;");
            sb.Append(pad).AppendLine("                            continue;");
            sb.Append(pad).AppendLine("                        }");
            sb.Append(pad).AppendLine("                    }");
        }
        sb.Append(pad).AppendLine("                    if (rebind) continue;");
        sb.Append(pad).AppendLine("                }");
        sb.Append(pad).AppendLine("                else if (row == null)");
        sb.Append(pad).AppendLine("                {");
        sb.Append(pad).AppendLine("                    if (hasText) ClearTexts();");
        if (anyLive) sb.Append(pad).AppendLine("                    pendingUiMask = 0;");
        sb.Append(pad).AppendLine("                    if (!rebind) return;");
        sb.Append(pad).AppendLine("                    continue;");
        sb.Append(pad).AppendLine("                }");
        sb.Append(pad).AppendLine("            }");
        sb.Append(pad).Append("            if (").Append(anyLive ? "!suspended && " : "").AppendLine("currentRow != null && currentMask != 0)");
        sb.Append(pad).AppendLine("                Apply(currentRow, currentMask);");
        sb.Append(pad).AppendLine("            if (rebind) continue;");
        if (anyLive)
        {
            sb.Append(pad).AppendLine("            currentMask = pendingUiMask;");
            sb.Append(pad).AppendLine("            pendingUiMask = 0;");
            sb.Append(pad).AppendLine("            if (currentMask == 0) break;");
        }
        else
        {
            sb.Append(pad).AppendLine("            break;");
        }
        sb.Append(pad).AppendLine("        }");
        sb.Append(pad).AppendLine("    }");
        sb.Append(pad).AppendLine("    finally");
        sb.Append(pad).AppendLine("    {");
        sb.Append(pad).AppendLine("        refreshing = false;");
        sb.Append(pad).AppendLine("    }");
        sb.Append(pad).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitClearTexts(StringBuilder sb, string pad, int maxBindings)
    {
        sb.Append(pad).AppendLine("private void ClearTexts()");
        sb.Append(pad).AppendLine("{");
        sb.Append(pad).AppendLine("    hasText = false;");
        for (var i = 0; i < maxBindings; i++)
        {
            var idx = i.ToString(CultureInfo.InvariantCulture);
            sb.Append(pad).Append("    if (tb").Append(idx).Append(" != null) tb").Append(idx).AppendLine(".Text = string.Empty;");
        }
        sb.Append(pad).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitCanRecover(StringBuilder sb, string pad)
    {
        sb.Append(pad).AppendLine("private static bool CanRecover(global::System.Exception error)");
        sb.Append(pad).AppendLine("{");
        sb.Append(pad).AppendLine("    return !(error is global::System.OutOfMemoryException || error is global::System.StackOverflowException ||");
        sb.Append(pad).AppendLine("        error is global::System.AccessViolationException || error is global::System.OperationCanceledException);");
        sb.Append(pad).AppendLine("}");
        sb.AppendLine();
    }

    private void EmitApplyMethod(StringBuilder sb, string pad, bool singleSlot)
    {
        sb.Append(pad).AppendLine("private void Apply(object rowObj, int mask)");
        sb.Append(pad).AppendLine("{");
        if (singleSlot)
        {
            EmitApplyEntry(sb, pad + "    ", entries[0]);
        }
        else
        {
            sb.Append(pad).AppendLine("    switch (slot)");
            sb.Append(pad).AppendLine("    {");
            for (var s = 0; s < entries.Count; s++)
            {
                sb.Append(pad).Append("        case ").Append(s.ToString(CultureInfo.InvariantCulture)).AppendLine(":");
                sb.Append(pad).AppendLine("        {");
                EmitApplyEntry(sb, pad + "            ", entries[s]);
                sb.Append(pad).AppendLine("            break;");
                sb.Append(pad).AppendLine("        }");
            }
            sb.Append(pad).AppendLine("    }");
        }
        sb.Append(pad).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitApplyEntry(StringBuilder sb, string pad, TemplateEntry entry)
    {
        var rowTypeName = entry.RowType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        sb.Append(pad).Append("if (rowObj is ").Append(rowTypeName).AppendLine(" row)");
        sb.Append(pad).AppendLine("{");
        foreach (var binding in entry.Bindings)
        {
            var bit = BindingBit(binding.Index);
            var idx = binding.Index.ToString(CultureInfo.InvariantCulture);
            var member = CodeGenUtilities.EscapeIdentifier(binding.Property.Name);
            var formatExpr = EmitFormatValue("v", binding.PropertyType);
            sb.Append(pad).Append("    if ((mask & ").Append(bit.ToString(CultureInfo.InvariantCulture)).Append(") != 0 && tb").Append(idx).AppendLine(" != null)");
            sb.Append(pad).AppendLine("    {");
            // Implicit styles can change Language independently on each TextBlock.
            if (binding.CultureSensitive)
                sb.Append(pad).Append("        var culture = tb").Append(idx).AppendLine(".Language.GetSpecificCulture();");
            sb.Append(pad).AppendLine("        try");
            sb.Append(pad).AppendLine("        {");
            sb.Append(pad).Append("            var v = row.").Append(member).AppendLine(";");
            sb.Append(pad).Append("            var t = ").Append(formatExpr).AppendLine(";");
            sb.Append(pad).AppendLine("            if (rebind || !global::System.Object.ReferenceEquals(currentRow, rowObj)) return;");
            sb.Append(pad).Append("            if (!hasText || !string.Equals(tb").Append(idx).AppendLine(".Text, t, global::System.StringComparison.Ordinal))");
            sb.Append(pad).Append("                tb").Append(idx).AppendLine(".Text = t;");
            sb.Append(pad).AppendLine("        }");
            sb.Append(pad).AppendLine("        catch (global::System.Exception error) when (CanRecover(error))");
            sb.Append(pad).AppendLine("        {");
            sb.Append(pad).AppendLine("            if (rebind || !global::System.Object.ReferenceEquals(currentRow, rowObj)) return;");
            sb.Append(pad).Append("            tb").Append(idx).AppendLine(".Text = string.Empty;");
            sb.Append(pad).AppendLine("        }");
            sb.Append(pad).AppendLine("    }");
        }
        sb.Append(pad).AppendLine("    hasText = true;");
        sb.Append(pad).AppendLine("}");
        sb.Append(pad).AppendLine("else");
        sb.Append(pad).AppendLine("{");
        sb.Append(pad).AppendLine("    ClearTexts();");
        sb.Append(pad).AppendLine("}");
    }

    private static string EmitFormatValue(string varName, ITypeSymbol type)
    {
        var isNullableValue = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        var unwrapped = WpfExpressionPaths.UnwrapNullable(type);

        if (unwrapped.SpecialType == SpecialType.System_String)
            return varName + " ?? string.Empty";

        if (unwrapped.SpecialType == SpecialType.System_Boolean)
            return isNullableValue
                ? varName + ".HasValue ? (" + varName + ".Value ? \"True\" : \"False\") : string.Empty"
                : varName + " ? \"True\" : \"False\"";

        if (unwrapped.TypeKind == TypeKind.Enum)
            return isNullableValue
                ? varName + ".HasValue ? " + varName + ".Value.ToString() : string.Empty"
                : varName + ".ToString()";

        var cultureArg = unwrapped.SpecialType is SpecialType.System_Byte or SpecialType.System_UInt16 or
            SpecialType.System_UInt32 or SpecialType.System_UInt64
            ? "global::System.Globalization.CultureInfo.InvariantCulture"
            : "culture";

        return isNullableValue
            ? varName + ".HasValue ? " + varName + ".Value.ToString(" + cultureArg + ") : string.Empty"
            : varName + ".ToString(" + cultureArg + ")";
    }

    private void EmitNumberTextBlock(StringBuilder sb, string pad, string className, string controlsPrefix,
        bool anyLive, bool keepOneTime)
    {
        // Only culture-sensitive text needs a Language callback. A property descriptor
        // roots detached rows, and listening at the host misses an implicit child style.
        // Use the ordinary TextBlock style key so resource changes still reach this type.
        sb.Append(pad).Append("private sealed class NumberTextBlock : ").Append(controlsPrefix).AppendLine("TextBlock");
        sb.Append(pad).AppendLine("{");
        sb.Append(pad).AppendLine("    static NumberTextBlock()");
        sb.Append(pad).AppendLine("    {");
        sb.Append(pad).AppendLine("        LanguageProperty.OverrideMetadata(typeof(NumberTextBlock),");
        sb.Append(pad).AppendLine("            new global::System.Windows.FrameworkPropertyMetadata(OnLanguageChanged));");
        sb.Append(pad).AppendLine("    }");
        sb.Append(pad).AppendLine("    internal NumberTextBlock()");
        sb.Append(pad).AppendLine("    {");
        sb.Append(pad).Append("        SetResourceReference(StyleProperty, typeof(").Append(controlsPrefix).AppendLine("TextBlock));");
        sb.Append(pad).AppendLine("    }");
        sb.Append(pad).AppendLine("    private static void OnLanguageChanged(global::System.Windows.DependencyObject d,");
        sb.Append(pad).AppendLine("        global::System.Windows.DependencyPropertyChangedEventArgs e)");
        sb.Append(pad).AppendLine("    {");
        sb.Append(pad).AppendLine("        var node = ((NumberTextBlock)d).Parent as global::System.Windows.FrameworkElement;");
        sb.Append(pad).AppendLine("        while (node != null)");
        sb.Append(pad).AppendLine("        {");
        sb.Append(pad).Append("            if (node is ").Append(className).AppendLine(" host)");
        sb.Append(pad).AppendLine("            {");
        sb.Append(pad).AppendLine("                if (!host.IsInitialized) return;");
        sb.Append(pad).AppendLine("                int mask;");
        var first = true;
        foreach (var index in entries.SelectMany(entry => entry.Bindings).Where(b => b.CultureSensitive)
                     .Select(b => b.Index).Distinct().OrderBy(i => i))
        {
            sb.Append(pad).Append(first ? "                if" : "                else if")
                .Append(" (global::System.Object.ReferenceEquals(d, host.tb").Append(index.ToString(CultureInfo.InvariantCulture))
                .Append(")) mask = ").Append(BindingBit(index).ToString(CultureInfo.InvariantCulture)).AppendLine(";");
            first = false;
        }
        sb.Append(pad).AppendLine("                else return;");
        if (keepOneTime)
            sb.Append(pad).AppendLine("                if (host.suspended) host.resumeMask |= mask;");
        sb.Append(pad).Append("                if (").Append(anyLive ? "!host.suspended && " : "").AppendLine("host.currentRow != null) host.Refresh(mask);");
        sb.Append(pad).AppendLine("                return;");
        sb.Append(pad).AppendLine("            }");
        sb.Append(pad).AppendLine("            node = node.Parent as global::System.Windows.FrameworkElement;");
        sb.Append(pad).AppendLine("        }");
        sb.Append(pad).AppendLine("    }");
        sb.Append(pad).AppendLine("}");
        sb.AppendLine();
    }

    private void EmitPropertyMask(StringBuilder sb, string pad, bool singleSlot)
    {
        sb.Append(pad).AppendLine("private static int PropertyMask(int index, string name)");
        sb.Append(pad).AppendLine("{");
        if (singleSlot)
        {
            sb.Append(pad).AppendLine("    if (index != 0) return 0;");
            EmitSlotPropertyMask(sb, pad + "    ", entries[0]);
        }
        else
        {
            sb.Append(pad).AppendLine("    switch (index)");
            sb.Append(pad).AppendLine("    {");
            for (var s = 0; s < entries.Count; s++)
            {
                if (!entries[s].HasLiveBindings) continue;
                sb.Append(pad).Append("        case ").Append(s.ToString(CultureInfo.InvariantCulture)).AppendLine(":");
                EmitSlotPropertyMask(sb, pad + "            ", entries[s]);
            }
            sb.Append(pad).AppendLine("        default: return 0;");
            sb.Append(pad).AppendLine("    }");
        }
        sb.Append(pad).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitSlotPropertyMask(StringBuilder sb, string pad, TemplateEntry entry)
    {
        var liveMask = 0;
        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var b in entry.Bindings)
        {
            if (b.OneTime) continue;
            var bit = BindingBit(b.Index);
            liveMask |= bit;
            if (byName.TryGetValue(b.Property.Name, out var existing))
                byName[b.Property.Name] = existing | bit;
            else
            {
                byName.Add(b.Property.Name, bit);
                order.Add(b.Property.Name);
            }
        }

        sb.Append(pad).Append("if (string.IsNullOrEmpty(name)) return ")
            .Append(liveMask.ToString(CultureInfo.InvariantCulture)).AppendLine(";");
        foreach (var name in order)
        {
            sb.Append(pad).Append("if (string.Equals(name, ")
                .Append(CodeGenUtilities.EscapeStringLiteral(name))
                .Append(", global::System.StringComparison.OrdinalIgnoreCase)) return ")
                .Append(byName[name].ToString(CultureInfo.InvariantCulture)).AppendLine(";");
        }
        sb.Append(pad).AppendLine("return 0;");
    }

    private static void EmitOnSourcePropertyChanged(StringBuilder sb, string pad, string? targetQueue)
    {
        if (targetQueue is not null)
        {
            sb.AppendLine("#if " + BatchGuard);
            sb.Append(pad).AppendLine("private int batchMask;");
            sb.Append(pad).Append("void ").Append(targetQueue).AppendLine(".IUiBatchTarget.CompleteBatch(int token, bool deliver)");
            sb.Append(pad).AppendLine("{");
            sb.Append(pad).AppendLine("    if (token != rowGeneration) return;");
            sb.Append(pad).AppendLine("    int mask = batchMask;");
            sb.Append(pad).AppendLine("    batchMask = 0;");
            sb.Append(pad).AppendLine("    if (deliver && mask != 0 && source != null && !suspended) Refresh(mask);");
            sb.Append(pad).AppendLine("}");
            sb.AppendLine("#endif");
        }
        sb.Append(pad).AppendLine("internal void OnSourcePropertyChanged(object sender, global::System.ComponentModel.PropertyChangedEventArgs args)");
        sb.Append(pad).AppendLine("{");
        sb.Append(pad).AppendLine("    var generation = rowGeneration;");
        sb.Append(pad).AppendLine("    if (sender == null || !global::System.Object.ReferenceEquals(sender, source)) return;");
        sb.Append(pad).AppendLine("    var name = args != null ? args.PropertyName : null;");
        sb.Append(pad).AppendLine("    var mask = PropertyMask(slot, name);");
        sb.Append(pad).AppendLine("    if (mask == 0) return;");
        sb.Append(pad).AppendLine("    if (Dispatcher.CheckAccess())");
        sb.Append(pad).AppendLine("    {");
        sb.Append(pad).AppendLine("        if (generation != rowGeneration) return;");
        if (targetQueue is not null)
        {
            sb.AppendLine("#if " + BatchGuard);
            sb.Append(pad).Append("        if (").Append(targetQueue).AppendLine(".SharedQueue.IsBatchActive)");
            sb.Append(pad).AppendLine("        {");
            sb.Append(pad).Append("            if (batchMask == 0) ").Append(targetQueue).AppendLine(".SharedQueue.EnqueueUiTarget(this, generation);");
            sb.Append(pad).AppendLine("            batchMask |= mask;");
            sb.Append(pad).AppendLine("            return;");
            sb.Append(pad).AppendLine("        }");
            sb.AppendLine("#endif");
        }
        sb.Append(pad).AppendLine("        Refresh(mask);");
        sb.Append(pad).AppendLine("        return;");
        sb.Append(pad).AppendLine("    }");
        sb.Append(pad).AppendLine("    int token;");
        sb.Append(pad).AppendLine("    lock (sync)");
        sb.Append(pad).AppendLine("    {");
        sb.Append(pad).AppendLine("        if (generation != rowGeneration) return;");
        sb.Append(pad).AppendLine("        if (generation != queuedGeneration) queuedMask = 0;");
        sb.Append(pad).AppendLine("        queuedMask |= mask;");
        sb.Append(pad).AppendLine("        if (pending && generation == queuedGeneration) return;");
        sb.Append(pad).AppendLine("        queuedGeneration = generation;");
        sb.Append(pad).AppendLine("        pending = true;");
        sb.Append(pad).AppendLine("        token = unchecked(++reservation);");
        sb.Append(pad).AppendLine("    }");
        sb.Append(pad).AppendLine("    global::System.Windows.Threading.DispatcherOperation op;");
        sb.Append(pad).AppendLine("    try");
        sb.Append(pad).AppendLine("    {");
        sb.Append(pad).AppendLine("        op = Dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Normal,");
        sb.Append(pad).AppendLine("            new global::System.Action(delegate { Complete(token, true); }));");
        sb.Append(pad).AppendLine("    }");
        sb.Append(pad).AppendLine("    catch");
        sb.Append(pad).AppendLine("    {");
        sb.Append(pad).AppendLine("        Complete(token, false);");
        sb.Append(pad).AppendLine("        throw;");
        sb.Append(pad).AppendLine("    }");
        sb.Append(pad).AppendLine("    op.Aborted += delegate { Complete(token, false); };");
        sb.Append(pad).AppendLine("    if (op.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted)");
        sb.Append(pad).AppendLine("        Complete(token, false);");
        sb.Append(pad).AppendLine("}");
        sb.AppendLine();

        sb.Append(pad).AppendLine("private void Complete(int token, bool deliver)");
        sb.Append(pad).AppendLine("{");
        sb.Append(pad).AppendLine("    int mask;");
        sb.Append(pad).AppendLine("    lock (sync)");
        sb.Append(pad).AppendLine("    {");
        sb.Append(pad).AppendLine("        if (token != reservation) return;");
        sb.Append(pad).AppendLine("        pending = false;");
        sb.Append(pad).AppendLine("        if (!deliver || queuedGeneration != rowGeneration)");
        sb.Append(pad).AppendLine("        {");
        sb.Append(pad).AppendLine("            queuedMask = 0;");
        sb.Append(pad).AppendLine("            return;");
        sb.Append(pad).AppendLine("        }");
        sb.Append(pad).AppendLine("        mask = queuedMask;");
        sb.Append(pad).AppendLine("        queuedMask = 0;");
        sb.Append(pad).AppendLine("    }");
        sb.Append(pad).AppendLine("    if (!suspended && currentRow != null && mask != 0)");
        sb.Append(pad).AppendLine("        Refresh(mask);");
        sb.Append(pad).AppendLine("}");
        sb.AppendLine();
    }

    private static int BindingBit(int index) => 1 << index;
}
