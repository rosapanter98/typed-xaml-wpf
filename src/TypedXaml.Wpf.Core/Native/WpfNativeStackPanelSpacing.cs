using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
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

/// <summary>Expands stock StackPanel spacing into local WPF child margins.</summary>
internal sealed class WpfNativeStackPanelSpacing
{
    private static readonly XNamespace Xaml = WpfXmlNamespaces.Xaml;
    private static readonly XNamespace Compatibility = WpfXmlNamespaces.MarkupCompatibility;
    private const string Xaml2009 = "http://schemas.microsoft.com/winfx/2009/xaml";
    private const string Margin = "Margin";
    private readonly BindingContext context;
    private readonly ImmutableHashSet<string> ignoredNamespaces;
    private readonly INamedTypeSymbol? stackPanel;
    private readonly INamedTypeSymbol? wrapPanel;
    private readonly INamedTypeSymbol? frameworkElement;
    private readonly INamedTypeSymbol? uiElement;
    private readonly IPropertySymbol? children;
    private readonly IPropertySymbol? orientation;
    private readonly IPropertySymbol? margin;
    private readonly IPropertySymbol? visibility;
    private readonly List<XAttribute> annotations = new();
    private readonly List<(XElement Child, XAttribute? Margin, string Value)> adjustments = new();

    internal WpfNativeStackPanelSpacing(XElement root, ImmutableHashSet<string> ignoredNamespaces, BindingContext context,
        CancellationToken cancellationToken, WpfNativeImplicitProperties? aliases)
    {
        this.context = context;
        this.ignoredNamespaces = ignoredNamespaces;
        var elements = root.DescendantsAndSelf();
        var spacingAttributes = elements.Attributes().Where(attribute =>
        {
            var name = aliases?.NameOf(attribute) ?? attribute.Name;
            return IsDeclaration(name.NamespaceName, name.LocalName) &&
                !WpfNativeTypeScopeEnricher.IsInIgnoredElement(attribute, ignoredNamespaces);
        }).ToArray();
        foreach (var property in elements.Where(element => element.Name.LocalName is "StackPanel.Spacing" or "WrapPanel.Spacing" &&
                     WpfXmlNamespaces.IsTypedXaml(element.Name.NamespaceName) && !IsIgnored(element)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ownerName = property.Name.LocalName.StartsWith("WrapPanel.", StringComparison.Ordinal) ? "WrapPanel" : "StackPanel";
            Report(property, $"Use tx:{ownerName}.Spacing as an attribute on a WPF {ownerName}.");
        }
        if (spacingAttributes.Length == 0) return;

        WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "StackPanel", context.Compilation, out stackPanel);
        WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "WrapPanel", context.Compilation, out wrapPanel);
        WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", context.Compilation, out frameworkElement);
        WpfKnownTypeResolver.TryResolve("System.Windows", "UIElement", context.Compilation, out uiElement);
        children = TypeMemberFinder.FindProperty(stackPanel, "Children");
        orientation = TypeMemberFinder.FindProperty(stackPanel, "Orientation");
        margin = TypeMemberFinder.FindProperty(frameworkElement, Margin);
        visibility = TypeMemberFinder.FindProperty(uiElement, "Visibility");
        foreach (var group in spacingAttributes.GroupBy(attribute => attribute.Parent!))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var attribute = group.First();
            if (group.Skip(1).Any())
            {
                Report(attribute, "Specify StackPanel spacing only once.");
                continue;
            }
            Queue(attribute, cancellationToken);
        }
    }

    internal void Apply()
    {
        foreach (var (child, attribute, value) in adjustments)
        {
            if (attribute is null) child.Add(new XAttribute(Margin, value));
            else attribute.Value = value;
        }
        foreach (var annotation in annotations) annotation.Remove();
    }

    private void Queue(XAttribute attribute, CancellationToken cancellationToken)
    {
        var panel = attribute.Parent!;
        var panelType = ResolveObjectType(panel);
        var isWrap = wrapPanel is not null && SymbolEqualityComparer.Default.Equals(panelType, wrapPanel) &&
            attribute.Name.LocalName != "StackPanel.Spacing";
        var isStack = stackPanel is not null && SymbolEqualityComparer.Default.Equals(panelType, stackPanel) &&
            attribute.Name.LocalName != "WrapPanel.Spacing";
        if (!isStack && !isWrap)
        {
            Report(attribute, attribute.Name.LocalName == "WrapPanel.Spacing"
                ? "tx:WrapPanel.Spacing is supported on the stock WPF WrapPanel."
                : "tx:StackPanel.Spacing is supported on the stock WPF StackPanel.");
            return;
        }
        if (!WpfLayoutLength.TryParse(attribute.Value, out var spacing) || spacing < 0)
        {
            Report(attribute, "tx:StackPanel.Spacing requires a finite nonnegative length.");
            return;
        }
        annotations.Add(attribute);
        if (spacing == 0) return;

        var horizontal = false;
        if (isStack)
        {
            var orientations = FindAssignments(panel, stackPanel!, orientation).ToArray();
            var orientationText = orientations.Length == 0 ? "Vertical" : LiteralText(orientations[0]);
            horizontal = string.Equals(orientationText, "Horizontal", StringComparison.OrdinalIgnoreCase);
            if (orientations.Length > 1 || !horizontal &&
                !string.Equals(orientationText, "Vertical", StringComparison.OrdinalIgnoreCase))
            {
                Report(orientations[0], "tx:StackPanel.Spacing requires a literal Horizontal or Vertical StackPanel Orientation.");
                return;
            }
        }

        var hasPreviousChild = false;
        var panelChildren = LayoutElements(panel).SelectMany(element => IsProperty(element, panel, panelType!, children)
            ? LayoutElements(element)
            : element.Name.LocalName.Contains(".") ? Enumerable.Empty<XElement>() : new[] { element });
        foreach (var child in panelChildren)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var childType = ResolveObjectType(child);
            if (childType is null || uiElement is null || !TypeMemberFinder.IsSameOrDerivedFrom(childType, uiElement))
            {
                Report(child, "tx:StackPanel.Spacing requires StackPanel children that resolve to WPF UIElement objects.");
                continue;
            }

            var visibilities = FindAssignments(child, childType, visibility).ToArray();
            if (visibilities.Length == 1 &&
                string.Equals(LiteralText(visibilities[0]), "Collapsed", StringComparison.OrdinalIgnoreCase))
                continue;
            if (isStack && !hasPreviousChild)
            {
                hasPreviousChild = true;
                continue;
            }

            var marginProperty = TypeMemberFinder.FindProperty(childType, Margin);
            if (margin is null || !SymbolEqualityComparer.Default.Equals(marginProperty, margin))
            {
                Report(child, "tx:StackPanel.Spacing requires a child with the stock FrameworkElement.Margin property.");
                continue;
            }
            var localMargins = FindAssignments(child, childType, margin, reportUnresolvedOwner: true).ToArray();
            var authoredMargin = localMargins.FirstOrDefault();
            var lengths = new double[4];
            if (localMargins.Length > 1 || authoredMargin is not null &&
                (authoredMargin is not XAttribute literal || !TryThickness(literal.Value, lengths)))
            {
                Report(authoredMargin!, "tx:StackPanel.Spacing requires a literal Margin attribute on each child receiving spacing.");
                continue;
            }

            if (isWrap)
            {
                lengths[2] += spacing;
                lengths[3] += spacing;
                if (double.IsInfinity(lengths[2]) || double.IsInfinity(lengths[3]))
                {
                    Report(authoredMargin ?? attribute, "tx:WrapPanel.Spacing and Margin together must produce a finite length.");
                    continue;
                }
            }
            else
            {
                var leadingEdge = horizontal ? 0 : 1;
                lengths[leadingEdge] += spacing;
                if (double.IsInfinity(lengths[leadingEdge]))
                {
                    Report(authoredMargin ?? attribute, "tx:StackPanel.Spacing and Margin together must produce a finite length.");
                    continue;
                }
            }
            adjustments.Add((child, (XAttribute?)authoredMargin,
                string.Join(",", lengths.Select(length => length.ToString("R", CultureInfo.InvariantCulture)))));
        }
    }

    private IEnumerable<XObject> FindAssignments(XElement element, INamedTypeSymbol type, IPropertySymbol? property,
        bool reportUnresolvedOwner = false)
    {
        if (property is null) yield break;
        foreach (var attribute in element.Attributes())
        {
            var unqualified = attribute.Name.LocalName == property.Name &&
                (attribute.Name.Namespace == XNamespace.None || attribute.Name.Namespace == element.Name.Namespace);
            if (unqualified
                ? SymbolEqualityComparer.Default.Equals(TypeMemberFinder.FindProperty(type, property.Name), property)
                : IsProperty(attribute, element, type, property, reportUnresolvedOwner))
                yield return attribute;
        }
        foreach (var child in element.Elements())
            if (!IsIgnored(child) && IsProperty(child, element, type, property, reportUnresolvedOwner)) yield return child;
    }

    private bool IsProperty(XObject candidate, XElement element, INamedTypeSymbol type, IPropertySymbol? property,
        bool reportUnresolvedOwner = false)
    {
        if (property is null) return false;
        var name = candidate is XElement propertyElement ? propertyElement.Name : ((XAttribute)candidate).Name;
        if (!XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(name.LocalName, out var ownerName, out var localName) ||
            localName != property.Name || ignoredNamespaces.Contains(name.NamespaceName) ||
            candidate is XAttribute && WpfNativeInlineStateSetters.IsDeclaration(name.NamespaceName, name.LocalName)) return false;
        var scope = GetScope(candidate as XElement ?? element);
        var owner = TypeResolver.ResolveOwnerQualifiedTypeSymbolWithNamespace(ownerName, name.NamespaceName,
            element.Name.NamespaceName, scope, out var ownerNamespace, out _);
        if (owner is null || !MatchesClrNamespace(owner, ownerNamespace, scope.Compilation))
        {
            if (reportUnresolvedOwner)
                Report(candidate, "tx:StackPanel.Spacing could not resolve the owner of this Margin assignment.");
            return false;
        }
        return TypeMemberFinder.IsSameOrDerivedFrom(type, owner) &&
            SymbolEqualityComparer.Default.Equals(TypeMemberFinder.FindProperty(owner, localName), property);
    }

    private INamedTypeSymbol? ResolveObjectType(XElement element)
    {
        if (element.Name.NamespaceName is WpfXmlNamespaces.Xaml or Xaml2009 or WpfXmlNamespaces.MarkupCompatibility)
            return null;
        var typeArguments = XamlTypeArgumentListSemantics.Parse((string?)element.Attribute(Xaml + "TypeArguments") ??
            (string?)element.Attribute(XName.Get("TypeArguments", Xaml2009)));
        var type = TypeResolver.ResolveTypeSymbol(element.Name.NamespaceName, element.Name.LocalName, typeArguments,
            typeArguments.IsDefaultOrEmpty ? context : GetScope(element));
        return type is not null && MatchesClrNamespace(type, element.Name.NamespaceName, context.Compilation) ? type : null;
    }

    private BindingContext GetScope(XElement element)
    {
        var namespaces = context.XmlNamespaces.ToBuilder();
        foreach (var node in element.AncestorsAndSelf().Reverse())
            foreach (var declaration in node.Attributes().Where(attribute => attribute.IsNamespaceDeclaration))
                namespaces[declaration.Name.Namespace == XNamespace.Xmlns ? declaration.Name.LocalName : ""] = declaration.Value;
        return context.WithXmlNamespaces(namespaces.ToImmutable());
    }

    private static bool MatchesClrNamespace(INamedTypeSymbol type, string xmlNamespace, Compilation compilation) =>
        !XamlXmlNamespaceSemantics.TryExtractClrNamespaceReference(xmlNamespace, out _, out var assembly) ||
        string.Equals(type.ContainingAssembly.Name,
            string.IsNullOrWhiteSpace(assembly) ? compilation.AssemblyName : assembly, StringComparison.OrdinalIgnoreCase);

    private IEnumerable<XElement> LayoutElements(XElement parent)
    {
        foreach (var child in parent.Elements())
        {
            if (!IsIgnored(child))
            {
                yield return child;
                continue;
            }
            if (child.Name == Compatibility + "AlternateContent" || ProcessesIgnoredContent(child))
                Report(child, "tx:StackPanel.Spacing requires direct authored children without markup compatibility content promotion.");
        }
    }

    private static bool ProcessesIgnoredContent(XElement child)
    {
        foreach (var declaration in child.AncestorsAndSelf().Attributes(Compatibility + "ProcessContent"))
        {
            foreach (var token in declaration.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = token.IndexOf(':');
                if (separator > 0 && declaration.Parent!.GetNamespaceOfPrefix(token.Substring(0, separator)) == child.Name.Namespace &&
                    (token.Substring(separator + 1) == child.Name.LocalName || token.Substring(separator + 1) == "*"))
                    return true;
            }
        }
        return false;
    }

    private bool IsIgnored(XElement element) =>
        element.AncestorsAndSelf().Any(node => ignoredNamespaces.Contains(node.Name.NamespaceName));

    internal static bool IsDeclaration(string xmlNamespace, string name) =>
        WpfXmlNamespaces.IsTypedXaml(xmlNamespace) && name is "Spacing" or "StackPanel.Spacing" or "WrapPanel.Spacing";

    private static string? LiteralText(XObject assignment) => assignment switch
    {
        XAttribute attribute => attribute.Value.Trim(),
        XElement element when !element.HasElements => element.Value.Trim(),
        _ => null
    };

    private static bool TryThickness(string text, double[] lengths)
    {
        var count = 0;
        foreach (var part in text.Split(','))
        {
            var tokens = part.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) return false;
            foreach (var token in tokens)
            {
                if (count == lengths.Length || !WpfLayoutLength.TryParse(token, out lengths[count])) return false;
                count++;
            }
        }
        if (count == 1) lengths[1] = lengths[2] = lengths[3] = lengths[0];
        if (count == 2)
        {
            lengths[2] = lengths[0];
            lengths[3] = lengths[1];
        }
        return count is 1 or 2 or 4;
    }

    private void Report(XObject source, string message)
    {
        var line = (IXmlLineInfo)source;
        context.Diagnostics.Add(new DiagnosticInfo("TX0226", message, context.Document.FilePath,
            line.HasLineInfo() ? line.LineNumber : 1, line.HasLineInfo() ? line.LinePosition : 1, true));
    }
}
