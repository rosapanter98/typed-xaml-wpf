using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Parsing;

namespace XamlToCSharpGenerator.WPF.Native;

// The layout passes read XML and the binding visitor reads the parsed model.
// Resolve once per authored attribute and keep both sets of source coordinates intact.
internal sealed class WpfNativeImplicitProperties
{
    private readonly Dictionary<(int Line, int Column), XName> resolved = new();
    internal const string ControlsNamespace = "clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls";

    internal bool HasLabelTarget { get; }

    internal WpfNativeImplicitProperties(XElement root, ImmutableHashSet<string> ignoredNamespaces,
        BindingContext context, CancellationToken cancellationToken)
    {
        foreach (var attribute in root.DescendantsAndSelf().Attributes())
        {
            if (attribute.Name.Namespace != XNamespace.None || attribute.IsNamespaceDeclaration) continue;
            var name = attribute.Name.LocalName;
            var marker = context.NativePathQuery?.ProbeMember == name;
            // Only views importing the optional controls can opt into their shorthands.
            // Never reinterpret members on third-party controls or on derived roots.
            if (!marker && WpfImplicitPropertyAliases.OptionalControlProperty(name, attribute.Parent!.Name.LocalName) is { } attached &&
                attribute.Parent.Name.NamespaceName == WpfXmlNamespaces.Presentation &&
                attribute.Parent.GetPrefixOfNamespace(ControlsNamespace) is { Length: > 0 } &&
                !WpfNativeTypeScopeEnricher.IsInIgnoredElement(attribute, ignoredNamespaces) &&
                SupportsOptionalMember(attribute.Parent, name, attached, context))
            {
                var origin = (IXmlLineInfo)attribute;
                resolved[(origin.LineNumber, origin.LinePosition)] = XName.Get(attached, ControlsNamespace);
                continue;
            }
            var canonical = WpfImplicitPropertyAliases.GetCanonicalName(name, attribute.Parent!.Name.LocalName);
            if ((!marker && canonical is null) || WpfNativeTypeScopeEnricher.IsInIgnoredElement(attribute, ignoredNamespaces)) continue;
            cancellationToken.ThrowIfCancellationRequested();
            if (marker)
            {
                WpfBindingMemberCompletion.CollectImplicitProperties(attribute, context);
                continue;
            }
            if (canonical is null) continue;
            var info = (IXmlLineInfo)attribute;
            if (!AppliesTo(attribute.Parent!, name, context, out var shadowed))
            {
                if (shadowed)
                {
                    var qualified = name is "Row" or "Column" ? canonical : "tx:" + canonical;
                    context.Diagnostics.Add(new DiagnosticInfo("TX0235",
                        $"'{name}' resolves to the control's own member. Use '{qualified}' for the attached property.",
                        context.Document.FilePath, info.LineNumber, info.LinePosition, false));
                }
                continue;
            }
            resolved[(info.LineNumber, info.LinePosition)] = XName.Get(canonical,
                name is "Row" or "Column" ? string.Empty : WpfXmlNamespaces.TypedXaml);
            if (name is "For" or "ValidationSummary" or "FocusFirstError") HasLabelTarget = true;
        }
    }

    internal static bool SupportsOptionalMember(XElement element, string name, string attached, BindingContext context)
    {
        var type = TypeResolver.ResolveTypeSymbol(element.Name.NamespaceName, element.Name.LocalName, ImmutableArray<string>.Empty, context);
        if (type?.ContainingAssembly.Name != "PresentationFramework") return false;
        if (name == "HideBelow" && (context.Compilation.GetTypeByMetadataName("System.Windows.FrameworkElement") is not { } elementType ||
            !context.Compilation.ClassifyCommonConversion(type, elementType).IsImplicit)) return false;
        var owner = element.Parent is null && context.Document.ClassFullName is { } rootClass
            ? context.Compilation.GetTypeByMetadataName(rootClass) ?? type : type;
        return TypeMemberFinder.FindProperty(owner, name) is null && TypeMemberFinder.FindEvent(owner, name) is null &&
            context.Compilation.GetTypeByMetadataName("TypedXaml.Wpf.Controls." + attached.Substring(0, attached.IndexOf('.')))
                ?.ContainingAssembly.Name == "TypedXaml.Wpf.Controls";
    }

    internal XName NameOf(XAttribute attribute)
    {
        var info = (IXmlLineInfo)attribute;
        return resolved.TryGetValue((info.LineNumber, info.LinePosition), out var name) ? name : attribute.Name;
    }

    internal XamlPropertyAssignment Resolve(XamlPropertyAssignment assignment, XamlObjectNode node,
        INamedTypeSymbol? host, BindingContext context)
    {
        if (resolved.TryGetValue((assignment.Line, assignment.Column), out var name))
            return assignment with { XmlNamespace = name.NamespaceName, PropertyName = name.LocalName, IsAttached = true };

        // WPF's SelectedItems is read-only. Only an explicit typed binding on the
        // exact stock control requests synchronization. Ordinary WPF keeps ownership.
        if (assignment is not { XmlNamespace.Length: 0, PropertyName: "SelectedItems" } ||
            !IsSelectionHost(node.XmlTypeName, WpfSemanticBinder.ResolveMemberReceiverType(node, host, context), context) ||
            !WpfCompiledBinding.IsDirectMarker(assignment.Value, context)) return assignment;

        var property = node.XmlTypeName + ".SelectedItems";
        foreach (var other in node.PropertyAssignments)
            if (WpfXmlNamespaces.IsTypedXaml(other.XmlNamespace) && other.PropertyName == property)
            {
                context.Diagnostics.Add(new DiagnosticInfo("TX0218", "Declare synchronized SelectedItems only once.",
                    context.Document.FilePath, assignment.Line, assignment.Column, true));
                return assignment;
            }
        resolved[(assignment.Line, assignment.Column)] = XName.Get(property, WpfXmlNamespaces.TypedXaml);
        return assignment with { XmlNamespace = WpfXmlNamespaces.TypedXaml, PropertyName = property, IsAttached = true };
    }

    internal static bool IsSelectionHost(string name, INamedTypeSymbol? host, BindingContext context) =>
        host is not null && (name == "DataGrid" ? WpfDataGridRowType.IsStockGrid(host, context) :
            name == "ListBox" && WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "ListBox",
                context.Compilation, out var stock) && SymbolEqualityComparer.Default.Equals(stock, host));

    // A real control mapped to the presentation namespace takes precedence over Column.
    internal static bool CanUseColumn(XamlObjectNode node, string? xmlNamespace, BindingContext context) =>
        xmlNamespace == WpfXmlNamespaces.Presentation &&
        TypeResolver.ResolveTypeSymbol(xmlNamespace, "Column", node.TypeArguments,
            context.WithXmlNamespaces(node.XmlNamespaces)) is null;

    internal static bool AppliesTo(XElement element, string name, BindingContext context) =>
        AppliesTo(element, name, context, out _);

    private static bool AppliesTo(XElement element, string name, BindingContext context, out bool shadowed)
    {
        shadowed = false;
        var owner = WpfImplicitPropertyAliases.GetOwner(name, element.Name.LocalName);
        if (owner is null || element.Name.LocalName.Contains(".")) return false;
        var target = element;
        var placement = WpfImplicitPropertyAliases.IsGridPlacement(name);
        if (placement)
        {
            var parent = element.Parent;
            if (parent?.Name.LocalName == "Grid.Children" &&
                parent.Name.Namespace == parent.Parent?.Name.Namespace) parent = parent.Parent;
            if (parent is null) return false;
            target = parent;
        }
        if (!WpfImplicitPropertyAliases.MatchesOwner(name, owner, target.Name.LocalName)) return false;
        if (owner == "Scope" && target.Parent is not null) return false;
        if (owner is "Items" or "Form" or "Scope") owner = target.Name.LocalName;
        var stock = ResolveType(target);
        if (stock is null) return false;
        if (owner == "DataGrid")
        {
            if (!WpfDataGridRowType.IsStockGrid(stock, context)) return false;
        }
        else if (!WpfKnownTypeResolver.TryResolveControl(owner == "Window" ? "System.Windows" : "System.Windows.Controls",
                     owner, context.Compilation, out var expected) ||
                 !SymbolEqualityComparer.Default.Equals(expected, stock)) return false;

        // Grid placement belongs to the parent, but the child may own the name.
        // The root's code-behind class may also introduce its own members.
        var receiver = element.Parent is null && context.Document.ClassFullName is { } rootClass
            ? context.Compilation.GetTypeByMetadataName(rootClass) ?? stock
            : placement ? ResolveType(element) : stock;
        if (receiver is null) return false;
        shadowed = TypeMemberFinder.FindProperty(receiver, name) is not null ||
            TypeMemberFinder.FindEvent(receiver, name) is not null;
        return !shadowed;

        INamedTypeSymbol? ResolveType(XElement node) =>
            TypeResolver.ResolveTypeSymbol(node.Name.NamespaceName, node.Name.LocalName, ImmutableArray<string>.Empty, context);
    }
}
