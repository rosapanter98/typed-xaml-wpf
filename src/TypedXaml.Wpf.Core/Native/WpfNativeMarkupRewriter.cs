using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.Build.Tasks;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

// Materialize only namespace information unavailable to stock markup pass1.
// WPF still creates ordinary objects/extensions and supplies ProvideValue services.
internal sealed partial class WpfNativeMarkupRewriter
{
    private readonly XElement root;
    private readonly WpfNativeStaticOwnerRewriter staticOwners;
    private readonly MarkupExpressionParser parser = new();
    private readonly HashSet<string> usedPrefixes;
    private readonly Dictionary<string, string> clrPrefixes = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Line, int Column), XAttribute[]> keys;
    private readonly Dictionary<(int Line, int Column), XElement[]> elements;
    private readonly Dictionary<(int Line, int Column), XAttribute[]> attributes;
    private readonly Dictionary<XAttribute, (XName Name, BindingContext Context)> propertyAttributeNames = new();
    private readonly List<(XElement Element, string Value)> textTargetTypes = new();
    private readonly List<(XElement Property, XElement Type, string Value)> typeTargetObjects = new();
    private readonly List<(XElement Column, string Path)> inferredColumnSortPaths = new();
    private readonly List<(XObject Target, string Path)> emptyColumnSortPaths = new();

    internal bool IsDesignerPreview { get; init; }
    internal WpfNativeImplicitProperties? ImplicitProperties { get; init; }
    internal WpfNativeResourceLookup? TypedResources { get; init; }
    internal IReadOnlyDictionary<(int Line, int Column), XAttribute[]> AttributeIndex => attributes;

    internal WpfNativeMarkupRewriter(XElement root, IEnumerable<string> globalPrefixes)
    {
        this.root = root;
        staticOwners = new WpfNativeStaticOwnerRewriter(root, globalPrefixes);
        usedPrefixes = new HashSet<string>(globalPrefixes, StringComparer.Ordinal);
        elements = new();
        attributes = new();
        keys = new();
        var keyName = XName.Get("Key", WpfXmlNamespaces.Xaml);
        foreach (var element in root.DescendantsAndSelf())
        {
            var position = Location(element);
            Index(elements, position, element);
            foreach (var attribute in element.Attributes())
            {
                if (attribute.IsNamespaceDeclaration)
                {
                    usedPrefixes.Add(attribute.Name.LocalName);
                    continue;
                }
                Index(attributes, Location(attribute), attribute);
                if (attribute.Name == keyName) Index(keys, position, attribute);
            }
        }

        // Rewrites require exactly one source match. Preserve ambiguous locations
        // as an empty bucket without collecting every generated node at (1, 1).
        static void Index<T>(Dictionary<(int Line, int Column), T[]> index, (int, int) location, T value)
        {
            index[location] = index.ContainsKey(location) ? Array.Empty<T>() : new[] { value };
        }
    }

    internal bool TryRewriteTypedResource(XamlObjectNode node, INamedTypeSymbol? type, XamlPropertyAssignment assignment,
        BindingContext context, WpfNativeStyleScope? setterScope, out string? replacement)
    {
        replacement = null;
        return TypedResources is { } resources && resources.TryRewrite(root, node, type, assignment, context, setterScope, out replacement);
    }

    internal void QueueColumnSortPath(XamlObjectNode node, INamedTypeSymbol? type,
        XamlPropertyAssignment binding, BindingContext context, string path)
    {
        // A failed/discovery-only binding never publishes a structural rewrite.
        if (path.Length == 0) return;
        if (!WpfDataGridRowType.IsSortMemberPathProperty("SortMemberPath", string.Empty, node.XmlNamespace, type, context) ||
            !WpfDataGridRowType.HasCanonicalSortRegistration(type, context))
        {
            Fail("The selected column must retain the canonical SortMemberPath property; use native Binding for a custom sort contract.");
            return;
        }
        var assignments = node.PropertyAssignments.Where(value => WpfDataGridRowType.IsSortMemberPathProperty(
            value.PropertyName, value.XmlNamespace, node.XmlNamespace, type, context)).ToArray();
        var properties = node.PropertyElements.Where(value => WpfDataGridRowType.IsSortMemberPathProperty(
            value.PropertyName, value.XmlNamespace, node.XmlNamespace, type, context.WithXmlNamespaces(value.XmlNamespaces))).ToArray();
        if (assignments.Length + properties.Length > 1)
        {
            Fail("Specify SortMemberPath once when using a compiled column read binding.");
            return;
        }
        if (assignments.Length == 1)
        {
            var value = assignments[0];
            if (value.Condition is not null || value.Value.StartsWith("{", StringComparison.Ordinal) &&
                !value.Value.StartsWith("{}", StringComparison.Ordinal))
            {
                Fail("Compiled column reads require a literal SortMemberPath; use native Binding for a dynamic sort contract.");
                return;
            }
            var literal = value.Value.StartsWith("{}", StringComparison.Ordinal) ? value.Value.Substring(2) : value.Value;
            if (literal.Length != 0) return;
            if (attributes.TryGetValue((value.Line, value.Column), out var matches) && matches.Length == 1)
                emptyColumnSortPaths.Add((matches[0], path));
            else Fail("Cannot locate the original empty SortMemberPath attribute.");
            return;
        }
        if (properties.Length == 1)
        {
            var value = properties[0];
            if (value.Condition is not null || !value.ObjectValues.IsEmpty)
            {
                Fail("Compiled column reads require a literal SortMemberPath; use native Binding for a dynamic sort contract.");
                return;
            }
            if (!string.IsNullOrEmpty(value.TextContent)) return;
            if (elements.TryGetValue((value.Line, value.Column), out var matches) && matches.Length == 1)
                emptyColumnSortPaths.Add((matches[0], path));
            else Fail("Cannot locate the original empty SortMemberPath property element.");
            return;
        }
        if (elements.TryGetValue((node.Line, node.Column), out var columns) && columns.Length == 1)
            inferredColumnSortPaths.Add((columns[0], path));
        else Fail("Cannot locate the original column for its inferred SortMemberPath.");

        void Fail(string message) => WpfCompiledBinding.Report(context, binding.Line, binding.Column, message);
    }

    internal void ApplyColumnSortPaths()
    {
        foreach (var item in inferredColumnSortPaths) item.Column.SetAttributeValue("SortMemberPath", item.Path);
        foreach (var item in emptyColumnSortPaths)
        {
            if (item.Target is XAttribute attribute) attribute.Value = item.Path;
            else ((XElement)item.Target).Value = item.Path;
        }
    }

    internal void RewriteObject(XamlObjectNode node, INamedTypeSymbol? selected, BindingContext context)
    {
        if (selected is null || node.XmlNamespace == WpfXmlNamespaces.Xaml ||
            node.XmlNamespace == "http://schemas.microsoft.com/winfx/2009/xaml" ||
            node.XmlNamespace == WpfXmlNamespaces.BlendDesign) return;
        if (XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(node.XmlNamespace, out _, out var assembly) &&
            (string.IsNullOrWhiteSpace(assembly) ||
             !string.Equals(assembly, context.Compilation.AssemblyName, StringComparison.OrdinalIgnoreCase))) return;

        var visible = TypeResolver.ResolveTypeSymbolInMap(node.XmlNamespace, node.XmlTypeName, node.TypeArguments,
            context, XmlnsDefinitionCache.GetOrBuildNativeReferenceMap(context.Compilation));
        if (SymbolEqualityComparer.Default.Equals(selected, visible)) return;
        if (!TryBuildClrNamespace(selected, context, node.Line, node.Column, out var clrNamespace, "object")) return;
        // Ordinary object names never use the markup-extension suffix rule.
        var qualified = TypeResolver.ResolveTypeSymbol(clrNamespace, node.XmlTypeName, node.TypeArguments, context);
        if (!SymbolEqualityComparer.Default.Equals(selected, qualified))
        {
            Report(context, node.Line, node.Column, "Cannot qualify object element '" + node.XmlTypeName + "' without changing its selected type.");
            return;
        }
        if (!elements.TryGetValue((node.Line, node.Column), out var matches) || matches.Length != 1 ||
            matches[0].Name.LocalName != node.XmlTypeName || matches[0].Name.NamespaceName != node.XmlNamespace)
        {
            Report(context, node.Line, node.Column, "Cannot identify exactly one original XAML object element for namespace qualification.");
            return;
        }
        Qualify(clrNamespace);
        matches[0].Name = XName.Get(node.XmlTypeName, clrNamespace);
    }

    internal void RewritePropertyAttribute(XamlPropertyAssignment assignment, string objectXmlNamespace, BindingContext context)
    {
        if (assignment.Condition is not null) return;
        if (!TryQualifyPropertyOwner(assignment.PropertyName, assignment.XmlNamespace, objectXmlNamespace,
                context, assignment.Line, assignment.Column, out var name)) return;
        QueuePropertyAttribute(assignment, context, name);
    }

    internal void RewriteControlsAlias(XamlPropertyAssignment assignment, BindingContext context) =>
        QueuePropertyAttribute(assignment, context, XName.Get(assignment.PropertyName, assignment.XmlNamespace));

    private void QueuePropertyAttribute(XamlPropertyAssignment assignment, BindingContext context, XName name)
    {
        if (!attributes.TryGetValue((assignment.Line, assignment.Column), out var matches) || matches.Length != 1 ||
            (ImplicitProperties?.NameOf(matches[0]) ?? matches[0].Name) != XName.Get(assignment.PropertyName, assignment.XmlNamespace))
        {
            Report(context, assignment.Line, assignment.Column, "Cannot identify exactly one original XAML property attribute for namespace qualification.");
            return;
        }
        propertyAttributeNames.Add(matches[0], (name, context));
    }

    internal void RewritePropertyElement(XamlPropertyElement property, string objectXmlNamespace, BindingContext context)
    {
        if (IsControlBehavior(property.XmlNamespace, property.PropertyName) ||
            WpfElementSource.IsLabelTarget(property.XmlNamespace, property.PropertyName))
        {
            var attributeName = property.PropertyName == FormerFormReadOnly ? FormTextReadOnly : property.PropertyName;
            Report(context, property.Line, property.Column, "Use tx:" + attributeName + " as an attribute.");
            return;
        }
        if (property.Condition is not null) return;
        var original = elements.TryGetValue((property.Line, property.Column), out var matches) && matches.Length == 1 &&
            matches[0].Name == XName.Get(property.PropertyName, property.XmlNamespace) ? matches[0] : null;
        if (!TryQualifyPropertyOwner(property.PropertyName, property.XmlNamespace, objectXmlNamespace,
                context, property.Line, property.Column, out var name, original)) return;
        if (original is null)
        {
            Report(context, property.Line, property.Column, "Cannot identify exactly one original XAML property element for namespace qualification.");
            return;
        }
        original.Name = name;
    }

    // XAttribute names are immutable. Delay replacement until both native values
    // and generated binding values have been written to the original attributes.
    internal void ApplyPropertyAttributeNames()
    {
        var groups = propertyAttributeNames.GroupBy(pair => pair.Key.Parent!).ToArray();
        var duplicate = false;
        foreach (var group in groups)
        {
            var names = new Dictionary<XName, XAttribute>();
            foreach (var attribute in group.Key.Attributes())
            {
                var name = propertyAttributeNames.TryGetValue(attribute, out var pending) ? pending.Name : attribute.Name;
                if (names.TryGetValue(name, out var previous))
                {
                    var source = propertyAttributeNames.ContainsKey(attribute) ? attribute : previous;
                    var location = Location(source);
                    var authored = ImplicitProperties?.NameOf(source) ?? source.Name;
                    Report(propertyAttributeNames[source].Context, location.Line, location.Column,
                        IsControlBehavior(authored.NamespaceName, authored.LocalName)
                            ? "Specify " + authored.LocalName + " only once on the same element."
                            : "Namespace qualification would assign property '" + name.LocalName + "' more than once on the same element.");
                    duplicate = true;
                }
                else names.Add(name, attribute);
            }
        }
        if (duplicate) return;
        foreach (var group in groups)
        {
            var replacement = group.Key.Attributes().Select(attribute =>
            {
                if (!propertyAttributeNames.TryGetValue(attribute, out var pending)) return attribute;
                var renamed = new XAttribute(pending.Name, attribute.Value);
                NativeXamlSourceMap.CopyOrigin(attribute, renamed);
                return renamed;
            }).ToArray();
            group.Key.ReplaceAttributes(replacement);
        }
    }

    private bool TryQualifyPropertyOwner(string propertyName, string propertyXmlNamespace, string objectXmlNamespace,
        BindingContext context, int line, int column, out XName name, XElement? propertyElement = null)
    {
        name = null!;
        if (propertyXmlNamespace == WpfXmlNamespaces.Xaml ||
            propertyXmlNamespace == "http://schemas.microsoft.com/winfx/2009/xaml" ||
            propertyXmlNamespace == WpfXmlNamespaces.BlendDesign) return false;
        if (!XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(propertyName, out var ownerToken, out _)) return false;
        var selected = TypeResolver.ResolveOwnerQualifiedTypeSymbolWithNamespace(ownerToken, propertyXmlNamespace,
            objectXmlNamespace, context, out var selectedNamespace, out var localName);
        if (selected is null || selectedNamespace == WpfXmlNamespaces.Xaml ||
            selectedNamespace == "http://schemas.microsoft.com/winfx/2009/xaml" ||
            selectedNamespace == WpfXmlNamespaces.BlendDesign) return false;

        // A successful fallback cannot justify retaining the original QName: it
        // would still name the earlier, unresolved namespace in native markup.
        var originalNamespace = propertyXmlNamespace;
        if (string.IsNullOrWhiteSpace(originalNamespace) &&
            !context.XmlNamespaces.TryGetValue(string.Empty, out originalNamespace))
            originalNamespace = objectXmlNamespace;
        if (string.Equals(selectedNamespace, originalNamespace, StringComparison.Ordinal))
        {
            if (XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(selectedNamespace, out _, out var assembly) &&
                (string.IsNullOrWhiteSpace(assembly) ||
                 !string.Equals(assembly, context.Compilation.AssemblyName, StringComparison.OrdinalIgnoreCase))) return false;
            var visible = TypeResolver.ResolveTypeSymbolInMap(selectedNamespace, localName, ImmutableArray<string>.Empty,
                context, XmlnsDefinitionCache.GetOrBuildNativeReferenceMap(context.Compilation));
            if (SymbolEqualityComparer.Default.Equals(selected, visible)) return false;
        }
        else if (propertyElement is not null && IsIgnorableNamespaceInScope(propertyElement))
        {
            // A fallback must leave the ignored wrapper in its authored namespace.
            return false;
        }
        if (!TryBuildClrNamespace(selected, context, line, column, out var clrNamespace, "property-owner")) return false;
        var qualified = TypeResolver.ResolveTypeSymbol(clrNamespace, localName, ImmutableArray<string>.Empty, context);
        if (!SymbolEqualityComparer.Default.Equals(selected, qualified))
        {
            Report(context, line, column, "Cannot qualify property owner '" + ownerToken + "' without changing its selected type.");
            return false;
        }
        Qualify(clrNamespace);
        name = XName.Get(propertyName, clrNamespace);
        return true;
    }

    private static bool IsIgnorableNamespaceInScope(XElement element) =>
        element.AncestorsAndSelf().Attributes(XName.Get("Ignorable", WpfXmlNamespaces.MarkupCompatibility))
            .Any(declaration => XamlWhitespaceTokenSemantics.SplitTokens(declaration.Value).Any(prefix =>
                declaration.Parent!.GetNamespaceOfPrefix(prefix) == element.Name.Namespace));

    internal string Rewrite(string value, BindingContext context, int line, int column) =>
        RewriteHeads(staticOwners.Rewrite(value, context, line, column), context, line, column);

    internal string RewriteAssignment(XamlObjectNode node, INamedTypeSymbol? objectType,
        XamlPropertyAssignment assignment, BindingContext context)
    {
        var rewritten = assignment.Value;
        if (WpfMarkupExtensionSemantics.IsMarkupAttribute(rewritten))
        {
            rewritten = WpfBindingPathValidator.LowerAncestorMarkup(rewritten, context, assignment.Line, assignment.Column);
            rewritten = Rewrite(rewritten, context, assignment.Line, assignment.Column);
        }
        if (assignment.Condition is not null) return rewritten;
        if (WpfNativeStyleScope.IsSetterProperty(assignment.PropertyName, assignment.XmlNamespace,
                node, objectType, context, "Property"))
            return RewriteSetterPropertyOwner(rewritten, context, assignment.Line, assignment.Column);
        var kind = IsStyleTargetType(assignment.PropertyName, assignment.XmlNamespace, node.XmlNamespace, objectType, context)
            ? "Style.TargetType"
            : IsControlTemplateTargetType(assignment.PropertyName, assignment.XmlNamespace, node.XmlNamespace, objectType, context)
                ? "ControlTemplate.TargetType" : null;
        if (kind is null || !TryGetTypeQualification(assignment.Value, context, assignment.Line, assignment.Column,
                kind, out var clrNamespace, out var localName)) return rewritten;
        // This is a raw XML attribute value: quoting/escapes belong to WPF's
        // converter, unlike the quoted argument envelope inside x:Type markup.
        return Qualify(clrNamespace) + ":" + localName;
    }

    private string RewriteSetterPropertyOwner(string value, BindingContext context, int line, int column)
    {
        var token = value.Trim();
        // The path splitter also accepts parentheses and spaced separators.
        // Keep those native forms intact; transport only a literal owner QName.
        if (token.StartsWith("{", StringComparison.Ordinal) || token.Any(char.IsWhiteSpace) ||
            !XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(token, out var owner, out var member) ||
            token != owner + "." + member ||
            !TryGetTypeQualification(owner, context, line, column, "Setter.Property owner", out var clrNamespace, out var localName))
            return value;
        // Preserve the member spelling and outer whitespace. WPF still resolves
        // the DP and converts its value; no ambient Style target is required.
        var start = value.IndexOf(token, StringComparison.Ordinal);
        return value.Substring(0, start) + Qualify(clrNamespace) + ":" + localName + value.Substring(start + owner.Length);
    }

    internal void QueueTargetTypeText(XamlObjectNode node, INamedTypeSymbol? objectType, BindingContext context,
        bool includeStyleTargets)
    {
        if (node.PropertyElements.IsDefaultOrEmpty || node.Condition is not null) return;
        var isStyle = includeStyleTargets && IsStyleTargetType("TargetType", string.Empty, node.XmlNamespace, objectType, context);
        if (!isStyle && !IsControlTemplateTargetType("TargetType", string.Empty, node.XmlNamespace, objectType, context)) return;
        var targetName = isStyle ? "Style.TargetType" : "ControlTemplate.TargetType";
        bool IsTargetProperty(string name, string xmlNamespace, BindingContext scope) => isStyle
            ? IsStyleTargetType(name, xmlNamespace, node.XmlNamespace, objectType, scope)
            : IsControlTemplateTargetType(name, xmlNamespace, node.XmlNamespace, objectType, scope);
        var declarations = node.PropertyElements.Where(property => IsTargetProperty(property.PropertyName,
            property.XmlNamespace, context.WithXmlNamespaces(property.XmlNamespaces))).ToArray();
        // The object normalizer owns mixed declarations, including duplicate diagnostics.
        if (declarations.Any(property => property.ObjectValues.Any(value =>
                value.XmlNamespace == WpfXmlNamespaces.Xaml && value.XmlTypeName == "Type"))) return;
        foreach (var property in declarations)
        {
            if (property.Condition is not null || !property.ObjectValues.IsDefaultOrEmpty || property.RawTextContent is null) continue;
            if (!elements.TryGetValue((property.Line, property.Column), out var matches) || matches.Length != 1 ||
                matches[0].Name != XName.Get(property.PropertyName, property.XmlNamespace))
            {
                Report(context, property.Line, property.Column, "Cannot identify exactly one original " + targetName + " property element.");
                continue;
            }
            var element = matches[0];
            var nodes = element.Nodes().ToArray();
            var texts = nodes.OfType<XText>().Where(text => !string.IsNullOrWhiteSpace(text.Value)).ToArray();
            // Preserve native forms whose syntax or ordering cannot be lowered losslessly.
            if (texts.Length != 1 || nodes.Any(child => child is not XText && child is not XComment) ||
                element.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration) || PreservesXmlSpace(element) ||
                element.NodesBeforeSelf().Any(sibling => sibling is not XComment &&
                    !(sibling is XText text && string.IsNullOrWhiteSpace(text.Value)))) continue;
            var valueContext = context.WithXmlNamespaces(property.XmlNamespaces);
            var token = texts[0].Value.Trim();
            if (!TryResolveTypeQName(token, valueContext, out _, out var localName, out var selected) || selected is null ||
                selected.ContainingType is not null || selected.Arity != 0 || selected.ContainingNamespace.IsGlobalNamespace) continue;

            var hasAttribute = node.PropertyAssignments.Any(assignment => IsTargetProperty(assignment.PropertyName,
                assignment.XmlNamespace, context) ||
                assignment.PropertyName == "TargetType" && assignment.XmlNamespace != WpfXmlNamespaces.Xaml &&
                assignment.XmlNamespace != "http://schemas.microsoft.com/winfx/2009/xaml" &&
                assignment.XmlNamespace != WpfXmlNamespaces.BlendDesign);
            if (hasAttribute || declarations.Length != 1)
            {
                var duplicate = declarations.Length > 1
                    ? declarations.OrderBy(item => item.Line).ThenBy(item => item.Column).Skip(1).First() : property;
                Report(context, duplicate.Line, duplicate.Column,
                    "Cannot lower " + targetName + " text when the property is declared more than once.");
                return;
            }
            // Its local namespace declarations disappear with the wrapper. A
            // validated root alias pins the selected type at the destination.
            if (!TryValidateTypeQualification(selected, token, localName, valueContext, property.Line, property.Column,
                    targetName + " text", out var clrNamespace)) continue;
            textTargetTypes.Add((element, Qualify(clrNamespace) + ":" + localName));
        }
    }

    // Stock markup compilation can lose an object-form style target or fail to
    // infer template members. Normalize only a lossless canonical x:Type into
    // the same provided Type before stock compilation; reuse that selection for
    // reactive Style setter typing rather than interpreting the object twice.
    internal INamedTypeSymbol? QueueTypeTargetObjects(XamlObjectNode node, INamedTypeSymbol? objectType,
        BindingContext context)
    {
        var styleTarget = QueueTypeTargetObjects(node, objectType, context, "System.Windows", "Style");
        QueueTypeTargetObjects(node, objectType, context, "System.Windows.Controls", "ControlTemplate");
        return styleTarget;
    }

    private INamedTypeSymbol? QueueTypeTargetObjects(XamlObjectNode node, INamedTypeSymbol? objectType,
        BindingContext context, string canonicalNamespace, string ownerName)
    {
        if (node.Condition is not null || node.PropertyElements.IsDefaultOrEmpty) return null;
        var targetName = ownerName + ".TargetType";
        INamedTypeSymbol? resolvedTarget = null;
        var declarations = node.PropertyElements.Where(property => IsTypeTargetProperty(
            property.PropertyName, property.XmlNamespace, node.XmlNamespace, objectType,
            context.WithXmlNamespaces(property.XmlNamespaces), canonicalNamespace, ownerName)).ToArray();
        foreach (var property in declarations)
        {
            if (!elements.TryGetValue((property.Line, property.Column), out var matches) || matches.Length != 1 ||
                matches[0].Name != XName.Get(property.PropertyName, property.XmlNamespace)) continue;
            var element = matches[0];
            var canonicalTypes = element.Elements(XName.Get("Type", WpfXmlNamespaces.Xaml)).ToArray();
            if (canonicalTypes.Length == 0) continue; // Foreign provided values stay native and opaque.
            var hasAttribute = node.PropertyAssignments.Any(assignment => IsTypeTargetProperty(
                assignment.PropertyName, assignment.XmlNamespace, node.XmlNamespace, objectType, context, canonicalNamespace, ownerName));
            if (hasAttribute || declarations.Length != 1)
            {
                var duplicate = declarations.Length > 1
                    ? declarations.OrderBy(item => item.Line).ThenBy(item => item.Column).Skip(1).First() : property;
                Report(context, duplicate.Line, duplicate.Column,
                    "Cannot lower " + targetName + " when the property is declared more than once.");
                return null;
            }
            if (property.Condition is not null) continue;
            if (!IsCanonicalProperty("TargetType", string.Empty, node.XmlNamespace, objectType, context,
                    canonicalNamespace, ownerName, "TargetType"))
            {
                Reject(element, "Cannot lower " + targetName + " when a derived type hides that property; its native member owner must remain explicit.");
                continue;
            }
            var wrapperAttribute = element.Attributes().FirstOrDefault(attribute => !attribute.IsNamespaceDeclaration);
            if (wrapperAttribute is not null)
            {
                Reject(wrapperAttribute, targetName + " lowering cannot discard property-element attributes.");
                continue;
            }
            if (PreservesXmlSpace(element) || canonicalTypes.Length != 1 || element.Elements().Count() != 1 ||
                element.Nodes().Any(child => child is not XElement && child is not XComment &&
                    !(child is XText text && string.IsNullOrWhiteSpace(text.Value))))
            {
                Reject(element, targetName + " lowering requires exactly one canonical x:Type object without significant text.");
                continue;
            }
            var typeElement = canonicalTypes[0];
            var extra = typeElement.Attributes().FirstOrDefault(attribute => !attribute.IsNamespaceDeclaration &&
                attribute.Name != XName.Get("TypeName"));
            if (extra is not null)
            {
                Reject(extra, targetName + " lowering cannot discard x:Type names, keys, directives or other attributes.");
                continue;
            }
            if (typeElement.Nodes().Any(child => child is not XComment &&
                !(child is XText text && string.IsNullOrWhiteSpace(text.Value))))
            {
                Reject(typeElement, targetName + " lowering requires a bare x:Type object without arguments, properties or content.");
                continue;
            }
            var argument = typeElement.Attribute("TypeName");
            if (argument is null)
            {
                Reject(typeElement, targetName + " lowering requires one literal x:Type TypeName argument.");
                continue;
            }
            var token = argument.Value;
            var valueContext = context.WithXmlNamespaces(property.XmlNamespaces);
            if (property.ObjectValues.Length != 1 || property.ObjectValues[0].XmlNamespace != WpfXmlNamespaces.Xaml ||
                property.ObjectValues[0].XmlTypeName != "Type")
            {
                Reject(typeElement, "Cannot identify the original canonical x:Type object for " + targetName + " lowering.");
                continue;
            }
            valueContext = valueContext.WithXmlNamespaces(property.ObjectValues[0].XmlNamespaces);
            if (token.Length == 0 || token.Any(char.IsWhiteSpace) || token.IndexOfAny(new[] { '{', '}' }) >= 0 ||
                !TryResolveTypeQName(token, valueContext, out _, out var localName, out var selected) || selected is null)
            {
                Reject(argument, "Cannot resolve the literal x:Type TypeName '" + token + "' for " + targetName + ".");
                continue;
            }
            var location = Location(argument);
            if (!TryValidateTypeQualification(selected, token, localName, valueContext, location.Line, location.Column,
                    targetName + " x:Type", out var clrNamespace)) continue;
            var typePrefix = Qualify(clrNamespace);
            var languagePrefix = Qualify(WpfXmlNamespaces.Xaml);
            typeTargetObjects.Add((element, typeElement,
                "{" + languagePrefix + ":Type " + typePrefix + ":" + localName + "}"));
            resolvedTarget = selected;
        }
        return resolvedTarget;

        void Reject(XObject source, string message)
        {
            var location = Location(source);
            Report(context, location.Line, location.Column, message);
        }
    }

    internal void ApplyTypeTargetObjects()
    {
        foreach (var pending in typeTargetObjects)
        {
            pending.Property.Parent!.Add(new XAttribute("TargetType", pending.Value));
            var retained = new List<XNode>();
            foreach (var child in pending.Property.Nodes().ToArray())
            {
                if (ReferenceEquals(child, pending.Type))
                {
                    foreach (var nested in pending.Type.Nodes().ToArray())
                    {
                        nested.Remove();
                        retained.Add(nested);
                    }
                }
                else
                {
                    child.Remove();
                    retained.Add(child);
                }
            }
            pending.Property.ReplaceWith(retained);
        }
    }

    private static bool IsTypeTargetProperty(string propertyName, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? objectType, BindingContext context,
        string canonicalNamespace, string ownerName)
    {
        if (IsCanonicalProperty(propertyName, propertyXmlNamespace, objectXmlNamespace, objectType, context,
                canonicalNamespace, ownerName, "TargetType")) return true;
        if (objectType is null || !XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(propertyName, out var ownerToken, out _))
            return false;
        var owner = TypeResolver.ResolveOwnerQualifiedTypeSymbol(ownerToken, propertyXmlNamespace, objectXmlNamespace, context);
        return owner is not null && TypeMemberFinder.IsSameOrDerivedFrom(objectType, owner) &&
            IsCanonicalProperty(propertyName, propertyXmlNamespace, objectXmlNamespace, owner, context,
                canonicalNamespace, ownerName, "TargetType");
    }

    internal void ApplyTargetTypeText()
    {
        foreach (var pending in textTargetTypes)
        {
            var element = pending.Element;
            element.Parent!.Add(new XAttribute("TargetType", pending.Value));
            var retained = new List<XNode>();
            foreach (var child in element.Nodes().ToArray())
            {
                if (child is XText text && !string.IsNullOrWhiteSpace(text.Value))
                {
                    // The semantic scalar becomes attribute data. Preserve its
                    // otherwise insignificant outer whitespace at this position.
                    var raw = text.Value;
                    var start = 0;
                    var end = raw.Length;
                    while (start < end && char.IsWhiteSpace(raw[start])) start++;
                    while (end > start && char.IsWhiteSpace(raw[end - 1])) end--;
                    if (start != 0) retained.Add(new XText(raw.Substring(0, start)));
                    if (end != raw.Length) retained.Add(new XText(raw.Substring(end)));
                }
                else
                {
                    child.Remove();
                    retained.Add(child);
                }
            }
            element.ReplaceWith(retained);
        }
    }

    internal static bool PreservesXmlSpace(XElement element)
    {
        foreach (var ancestor in element.AncestorsAndSelf())
            if (ancestor.Attribute(XNamespace.Xml + "space") is { } space)
                return space.Value == "preserve";
        return false;
    }

    private static bool IsStyleTargetType(string propertyName, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? objectType, BindingContext context) =>
        IsCanonicalProperty(propertyName, propertyXmlNamespace, objectXmlNamespace, objectType, context,
            "System.Windows", "Style", "TargetType");

    private static bool IsControlTemplateTargetType(string propertyName, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? objectType, BindingContext context) =>
        IsCanonicalProperty(propertyName, propertyXmlNamespace, objectXmlNamespace, objectType, context,
            "System.Windows.Controls", "ControlTemplate", "TargetType");

    internal static INamedTypeSymbol? ResolveTargetType(XamlObjectNode node, INamedTypeSymbol objectType,
        BindingContext context, string canonicalNamespace, string ownerName, INamedTypeSymbol? normalizedObjectTarget = null)
    {
        if (node.Condition is not null) return null;

        var attributes = node.PropertyAssignments.Where(value => IsTargetType(value.PropertyName, value.XmlNamespace, context)).ToArray();
        var properties = node.PropertyElements.Where(value => IsTargetType(value.PropertyName, value.XmlNamespace,
            context.WithXmlNamespaces(value.XmlNamespaces))).ToArray();
        if (attributes.Length + properties.Length != 1) return null;
        if (attributes.Length == 1)
            return attributes[0].Condition is null ? ResolveTypeValue(attributes[0].Value, context) : null;

        var property = properties[0];
        if (property.Condition is not null) return null;
        var propertyContext = context.WithXmlNamespaces(property.XmlNamespaces);
        if (property.ObjectValues.IsDefaultOrEmpty && property.RawTextContent is { } text)
            return ResolveTypeValue(text, propertyContext);
        if (property.ObjectValues.Length == 1 &&
            property.Attributes.IsDefaultOrEmpty && !property.PreserveWhitespace &&
            string.IsNullOrWhiteSpace(property.RawTextContent ?? property.TextContent))
            return normalizedObjectTarget ?? ResolveTypeObject(property.ObjectValues[0], propertyContext);
        return null;

        bool IsTargetType(string name, string xmlNamespace, BindingContext memberContext) =>
            IsCanonicalProperty(name, xmlNamespace, node.XmlNamespace, objectType, memberContext,
                canonicalNamespace, ownerName, "TargetType");
    }

    internal static INamedTypeSymbol? ResolveTypeValue(string value, BindingContext context)
    {
        var token = value.Trim();
        var parser = new MarkupExpressionParser();
        if (parser.TryParseMarkupExtension(token, out var markup))
        {
            if (WpfMarkupExtensionSemantics.Classify(markup.Name, context) != XamlMarkupExtensionKind.Type ||
                markup.Arguments.Length != 1) return null;
            var argument = markup.Arguments[0];
            if (argument.IsNamed && argument.Name != "TypeName") return null;
            token = XamlQuotedValueSemantics.TrimAndUnquote(argument.Value).Trim();
        }
        return TryResolveTypeQName(token, context, out _, out _, out var selected) ? selected : null;
    }

    private static INamedTypeSymbol? ResolveTypeObject(XamlObjectNode node, BindingContext context)
    {
        if (!IsBareLanguageObject(node, "Type") || node.PropertyAssignments.Length != 1) return null;
        var argument = node.PropertyAssignments[0];
        if (argument.XmlNamespace.Length != 0 || argument.PropertyName != "TypeName" || argument.Condition is not null)
            return null;
        var token = argument.Value;
        if (token.Length == 0 || token.Any(char.IsWhiteSpace) || token.IndexOfAny(new[] { '{', '}' }) >= 0) return null;
        return TryResolveTypeQName(token, context.WithXmlNamespaces(node.XmlNamespaces),
            out _, out _, out var selected) ? selected : null;
    }

    internal static bool IsBareLanguageObject(XamlObjectNode node, string name) =>
        node.XmlNamespace == WpfXmlNamespaces.Xaml && node.XmlTypeName == name && node.Condition is null &&
        node.Key is null && node.Name is null && node.FieldModifier is null && node.DataType is null &&
        node.CompileBindings is null && node.FactoryMethod is null && node.ArrayItemType is null && node.IsShared is null &&
        node.TypeArguments.IsDefaultOrEmpty && node.ConstructorArguments.IsDefaultOrEmpty &&
        node.ChildObjects.IsDefaultOrEmpty && node.PropertyElements.IsDefaultOrEmpty &&
        string.IsNullOrWhiteSpace(node.RawTextContent ?? node.TextContent);

    internal static bool IsCanonicalProperty(string propertyName, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? objectType, BindingContext context,
        string canonicalNamespace, string canonicalTypeName, string canonicalMemberName, bool respectExplicitOwner = false)
    {
        if (objectType is null || propertyXmlNamespace == WpfXmlNamespaces.Xaml ||
            propertyXmlNamespace == "http://schemas.microsoft.com/winfx/2009/xaml" ||
            propertyXmlNamespace == WpfXmlNamespaces.BlendDesign) return false;
        var member = propertyName;
        if (XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(propertyName, out var ownerToken, out var qualifiedMember))
        {
            member = qualifiedMember;
            if (member != canonicalMemberName) return false;
            var owner = TypeResolver.ResolveOwnerQualifiedTypeSymbolWithNamespace(ownerToken, propertyXmlNamespace,
                objectXmlNamespace, context, out var resolvedNamespace, out _);
            if (owner is null || !TypeMemberFinder.IsSameOrDerivedFrom(objectType, owner)) return false;
            if (respectExplicitOwner)
            {
                if (propertyXmlNamespace.Length != 0 && propertyXmlNamespace != resolvedNamespace) return false;
                objectType = owner;
            }
        }
        else if (member != canonicalMemberName || !string.IsNullOrEmpty(propertyXmlNamespace)) return false;
        if (!WpfKnownTypeResolver.TryResolve(canonicalNamespace, canonicalTypeName, context.Compilation, out var ownerType) ||
            ownerType is null) return false;
        var canonical = TypeMemberFinder.FindProperty(ownerType, canonicalMemberName);
        var actual = TypeMemberFinder.FindProperty(objectType, member);
        return canonical is not null && actual is not null &&
            SymbolEqualityComparer.Default.Equals(canonical.OriginalDefinition, actual.OriginalDefinition);
    }

    internal static bool IsInlineStyleProperty(string propertyName, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? objectType, BindingContext context)
    {
        if (IsCanonicalProperty(propertyName, propertyXmlNamespace, objectXmlNamespace, objectType, context,
                "System.Windows", "FrameworkElement", "Style")) return true;
        if (objectType is null || !XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(propertyName,
                out var ownerToken, out var member) || member != "Style") return false;
        var owner = TypeResolver.ResolveOwnerQualifiedTypeSymbol(ownerToken, propertyXmlNamespace, objectXmlNamespace, context);
        // Preserve the explicitly selected base access owner even when the runtime type
        // hides its CLR wrapper. Unqualified or explicitly hidden Style members stay distinct.
        return owner is not null && TypeMemberFinder.IsSameOrDerivedFrom(objectType, owner) &&
            IsCanonicalProperty(propertyName, propertyXmlNamespace, objectXmlNamespace, owner, context,
                "System.Windows", "FrameworkElement", "Style");
    }

    internal void RewriteKey(XamlObjectNode node, BindingContext context,
        Dictionary<(int Line, int Column), string> values)
    {
        if (node.Key is null || !WpfMarkupExtensionSemantics.IsMarkupAttribute(node.Key)) return;
        if (!keys.TryGetValue((node.Line, node.Column), out var matches) || matches.Length != 1)
        {
            Report(context, node.Line, node.Column, "Cannot identify exactly one original XAML attribute for this native resource key.");
            return;
        }
        var attribute = matches[0];
        var location = Location(attribute);
        var rewritten = Rewrite(attribute.Value, context, location.Line, location.Column);
        if (rewritten != attribute.Value) values[location] = rewritten;
    }

    private string RewriteHeads(string value, BindingContext context, int line, int column)
    {
        if (!parser.TryParseMarkupExtension(value, out var markup)) return value;
        var replacements = new Dictionary<int, string>();
        foreach (var argument in markup.Arguments)
        {
            // Quotes/literal escapes stay opaque; the parser supplies each
            // argument's original envelope rather than a decoded substring.
            var raw = argument.RawValue ?? argument.Value;
            var nested = RewriteHeads(raw, context, line, column);
            if (nested != raw) replacements.Add(argument.Position, nested);
        }
        if (WpfBindingPathValidator.GetRelativeSourceShorthand(markup, context) is { } relativeMode)
            return RewriteRelativeBinding(value, markup, replacements, relativeMode, context, line, column);
        RewriteTypeArgument(markup, context, line, column, replacements);
        var rewritten = MarkupExtensionResolver.RewriteMarkupArguments(value, markup, replacements);
        var prefix = string.Empty;
        var localName = markup.Name;
        if (XamlTokenSplitSemantics.TrySplitAtFirstSeparator(markup.Name, ':', out var explicitPrefix, out var name))
        { prefix = explicitPrefix; localName = name; }
        if (!context.XmlNamespaces.TryGetValue(prefix, out var xmlNamespace) ||
            xmlNamespace == WpfXmlNamespaces.Xaml || xmlNamespace == "http://schemas.microsoft.com/winfx/2009/xaml" ||
            WpfMarkupExtensionSemantics.Classify(markup.Name, context) == XamlMarkupExtensionKind.CSharp)
            return rewritten;
        if (XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(xmlNamespace, out _, out var assembly) &&
            (string.IsNullOrWhiteSpace(assembly) ||
             !string.Equals(assembly, context.Compilation.AssemblyName, StringComparison.OrdinalIgnoreCase)))
            return rewritten;
        // An explicit current-assembly qualifier is unavailable to pass1 too.
        // The source-symbol check below will replace it with a local CLR alias.

        var selected = WpfMarkupExtensionSemantics.ResolveCustom(markup.Name, context);
        if (context.ImplicitExtensions && prefix.Length == 0 && xmlNamespace == WpfXmlNamespaces.Presentation &&
            WpfNativeXamlDiscovery.IsImplicitExtensionName(localName) && selected.Type is not null)
            context.Diagnostics.Add(new DiagnosticInfo("TX0235",
                $"'{localName}' resolves to a custom markup extension. Use 'tx:{localName}' for Typed XAML.",
                context.Document.FilePath, line, column, false));
        var visible = WpfMarkupExtensionSemantics.ResolveCustomInMap(markup.Name, context,
            XmlnsDefinitionCache.GetOrBuildNativeReferenceMap(context.Compilation));
        if (selected.Error is not null)
        {
            if (!string.Equals(selected.Error, visible.Error, StringComparison.Ordinal))
                context.Diagnostics.Add(new DiagnosticInfo("TX0205", selected.Error,
                    context.Document.FilePath, line, column, true));
            return rewritten;
        }
        if (selected.Type is not { } type || SymbolEqualityComparer.Default.Equals(type, visible.Type)) return rewritten;
        if (!TryBuildClrNamespace(type, context, line, column, out var clrNamespace)) return rewritten;

        // Validate the literal spelling, not the selected class's name. Writing
        // FooExtension when Foo selected it would try FooExtensionExtension next.
        var qualified = TypeResolver.ResolveTypeSymbol(clrNamespace, localName + "Extension", ImmutableArray<string>.Empty, context)
            ?? TypeResolver.ResolveTypeSymbol(clrNamespace, localName, ImmutableArray<string>.Empty, context);
        if (!SymbolEqualityComparer.Default.Equals(type, qualified))
        {
            Report(context, line, column, "Cannot qualify markup extension '" + markup.Name + "' without changing its selected type.");
            return rewritten;
        }
        var qualifiedName = Qualify(clrNamespace) + ":" + localName;
        var start = 0;
        while (start < rewritten.Length && char.IsWhiteSpace(rewritten[start])) start++;
        if (start < rewritten.Length && rewritten[start] == '{') start++;
        while (start < rewritten.Length && char.IsWhiteSpace(rewritten[start])) start++;
        if (start + markup.Name.Length > rewritten.Length ||
            !string.Equals(rewritten.Substring(start, markup.Name.Length), markup.Name, StringComparison.Ordinal))
        {
            Report(context, line, column, "Cannot identify the original markup-extension name for namespace qualification.");
            return rewritten;
        }
        return rewritten.Substring(0, start) + qualifiedName + rewritten.Substring(start + markup.Name.Length);
    }

    private string RewriteRelativeBinding(string value, MarkupExtensionInfo markup, Dictionary<int, string> replacements,
        string relativeMode, BindingContext context, int line, int column)
    {
        if (WpfBindingPathValidator.HasRelativeShorthandSourceOption(markup, context))
        {
            context.Diagnostics.Add(new DiagnosticInfo("TX0202",
                markup.Name + " supplies its own source. Use ordinary Binding for an explicit source or source type.",
                context.Document.FilePath, line, column, true));
            return value;
        }

        var prefix = context.XmlNamespaces.TryGetValue(string.Empty, out var defaultNamespace) &&
            defaultNamespace == WpfXmlNamespaces.Presentation ? string.Empty : Qualify(WpfXmlNamespaces.Presentation) + ":";
        var position = markup.Arguments.Length;
        var source = "{" + prefix + "RelativeSource " + relativeMode + "}";
        var binding = markup with
        {
            Name = prefix + "Binding",
            Arguments = markup.Arguments.Add(new MarkupExtensionArgument("RelativeSource", source, IsNamed: true, position))
        };
        replacements.Add(position, source);
        return MarkupExtensionResolver.RewriteMarkupArguments(value, binding, replacements);
    }

    private void RewriteTypeArgument(MarkupExtensionInfo markup, BindingContext context, int line, int column,
        Dictionary<int, string> replacements)
    {
        if (WpfMarkupExtensionSemantics.Classify(markup.Name, context) != XamlMarkupExtensionKind.Type ||
            markup.Arguments.Length != 1) return;
        var headPrefix = string.Empty;
        var headName = markup.Name;
        if (XamlTokenSplitSemantics.TrySplitAtFirstSeparator(headName, ':', out var explicitHeadPrefix, out var localHeadName))
        { headPrefix = explicitHeadPrefix; headName = localHeadName; }
        // Language names are case-sensitive in native XAML. The shared classifier
        // also admits legacy spellings; leave those forms to the native compiler.
        if (context.XmlNamespaces.TryGetValue(headPrefix, out var headNamespace) &&
            (headNamespace == WpfXmlNamespaces.Xaml || headNamespace == "http://schemas.microsoft.com/winfx/2009/xaml") &&
            headName is not ("Type" or "TypeExtension")) return;

        var argument = markup.Arguments[0];
        if (argument.IsNamed && argument.Name != "TypeName") return;
        var token = XamlQuotedValueSemantics.TrimAndUnquote(argument.Value).Trim();
        if (!TryGetTypeQualification(token, context, line, column, "x:Type argument",
                out var clrNamespace, out var localName)) return;

        var raw = argument.RawValue ?? argument.Value;
        if (!string.Equals(XamlQuotedValueSemantics.TrimAndUnquote(raw).Trim(), token, StringComparison.Ordinal))
        {
            Report(context, line, column, "Cannot identify the original x:Type argument token for namespace qualification.");
            return;
        }
        var start = XamlQuotedValueSemantics.IsWrapped(raw) ? 1 : 0;
        var end = raw.Length - start;
        while (start < end && char.IsWhiteSpace(raw[start])) start++;
        while (end > start && char.IsWhiteSpace(raw[end - 1])) end--;
        replacements[argument.Position] = raw.Substring(0, start) + Qualify(clrNamespace) + ":" + localName + raw.Substring(end);
    }

    private static bool TryGetTypeQualification(string token, BindingContext context, int line, int column,
        string kind, out string clrNamespace, out string localName)
    {
        clrNamespace = string.Empty;
        if (!TryResolveTypeQName(token, context, out var xmlNamespace, out localName, out var selected) || selected is null) return false;
        if (XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(xmlNamespace, out _, out var assembly) &&
            (string.IsNullOrWhiteSpace(assembly) ||
             !string.Equals(assembly, context.Compilation.AssemblyName, StringComparison.OrdinalIgnoreCase))) return false;
        var visible = TypeResolver.ResolveTypeSymbolInMap(xmlNamespace, localName, ImmutableArray<string>.Empty,
            context, XmlnsDefinitionCache.GetOrBuildNativeReferenceMap(context.Compilation));
        if (SymbolEqualityComparer.Default.Equals(selected, visible)) return false;
        return TryValidateTypeQualification(selected, token, localName, context, line, column, kind, out clrNamespace);
    }

    internal static bool TryResolveTypeQName(string token, BindingContext context, out string xmlNamespace,
        out string localName, out INamedTypeSymbol? selected)
    {
        xmlNamespace = string.Empty;
        selected = null;
        var prefix = string.Empty;
        localName = token;
        if (XamlTokenSplitSemantics.TrySplitAtFirstSeparator(token, ':', out var explicitPrefix, out var name))
        {
            // The shared splitter trims both sides. Native type lookup retains
            // them, so do not turn a malformed spaced QName into a valid alias.
            if (!string.Equals(token, explicitPrefix + ":" + name, StringComparison.Ordinal)) return false;
            prefix = explicitPrefix;
            localName = name;
        }
        if (string.IsNullOrEmpty(localName) || !context.XmlNamespaces.TryGetValue(prefix, out xmlNamespace!)) return false;
        // Type values use a lexical XAML QName, without global metadata fallback.
        selected = TypeResolver.ResolveTypeSymbol(xmlNamespace, localName, ImmutableArray<string>.Empty, context);
        return selected is not null;
    }

    private static bool TryValidateTypeQualification(INamedTypeSymbol selected, string token, string localName, BindingContext context,
        int line, int column, string kind, out string clrNamespace)
    {
        if (!TryBuildClrNamespace(selected, context, line, column, out clrNamespace, kind)) return false;
        var qualified = TypeResolver.ResolveTypeSymbol(clrNamespace, localName, ImmutableArray<string>.Empty, context);
        if (!SymbolEqualityComparer.Default.Equals(selected, qualified))
        {
            Report(context, line, column, "Cannot qualify " + kind + " '" + token + "' without changing its selected type.");
            return false;
        }

        return true;
    }

    private static bool TryBuildClrNamespace(INamedTypeSymbol type, BindingContext context,
        int line, int column, out string xmlNamespace, string kind = "markup-extension")
    {
        xmlNamespace = string.Empty;
        if (type.ContainingType is not null || type.Arity != 0 || type.ContainingNamespace.IsGlobalNamespace)
        {
            Report(context, line, column, "This " + kind + " type cannot be represented by a native CLR namespace alias.");
            return false;
        }
        xmlNamespace = "clr-namespace:" + NamespaceName(type.ContainingNamespace);
        if (SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, context.Compilation.Assembly)) return true;
        var matches = new HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default);
        foreach (var assembly in XmlnsDefinitionCache.EnumerateAssemblies(context.Compilation))
            if (string.Equals(assembly.Name, type.ContainingAssembly.Name, StringComparison.OrdinalIgnoreCase)) matches.Add(assembly);
        if (matches.Count != 1 || !matches.Contains(type.ContainingAssembly))
        {
            Report(context, line, column, "Cannot uniquely identify the reference assembly for " + kind + " type '" + type.ToDisplayString() + "'.");
            return false;
        }
        xmlNamespace += ";assembly=" + type.ContainingAssembly.Name;
        return true;
    }

    private static string NamespaceName(INamespaceSymbol symbol)
    {
        var parts = new Stack<string>();
        for (var current = symbol; !current.IsGlobalNamespace; current = current.ContainingNamespace)
            parts.Push(current.Name);
        return string.Join(".", parts);
    }

    private string Qualify(string xmlNamespace)
    {
        if (!clrPrefixes.TryGetValue(xmlNamespace, out var prefix))
        {
            prefix = "__wxsgNative";
            for (var suffix = 1; usedPrefixes.Contains(prefix); suffix++) prefix = "__wxsgNative" + suffix;
            usedPrefixes.Add(prefix);
            clrPrefixes.Add(xmlNamespace, prefix);
            root.SetAttributeValue(XNamespace.Xmlns + prefix, xmlNamespace);
        }
        return prefix;
    }

    private static (int Line, int Column) Location(XObject node)
    {
        var info = (IXmlLineInfo)node;
        return (info.HasLineInfo() ? info.LineNumber : 1, info.HasLineInfo() ? info.LinePosition : 1);
    }

    private static void Report(BindingContext context, int line, int column, string message) =>
        context.Diagnostics.Add(new DiagnosticInfo("TX0218", message, context.Document.FilePath, line, column, true));
}
