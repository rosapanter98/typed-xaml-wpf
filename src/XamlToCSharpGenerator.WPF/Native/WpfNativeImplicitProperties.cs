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
    internal bool HasLabelTarget { get; }

    internal WpfNativeImplicitProperties(XElement root, ImmutableHashSet<string> ignoredNamespaces,
        BindingContext context, CancellationToken cancellationToken)
    {
        foreach (var attribute in root.DescendantsAndSelf().Attributes())
        {
            if (attribute.Name.Namespace != XNamespace.None || attribute.IsNamespaceDeclaration) continue;
            var name = attribute.Name.LocalName;
            var marker = context.NativePathQuery?.ProbeMember == name;
            var canonical = WpfImplicitPropertyAliases.GetCanonicalName(name);
            if ((!marker && canonical is null) || WpfNativeTypeScopeEnricher.IsInIgnoredElement(attribute, ignoredNamespaces)) continue;
            cancellationToken.ThrowIfCancellationRequested();
            if (marker)
            {
                WpfBindingMemberCompletion.CollectImplicitProperties(attribute, context);
                continue;
            }
            if (canonical is null || !AppliesTo(attribute.Parent!, name, context)) continue;
            var info = (IXmlLineInfo)attribute;
            resolved[(info.LineNumber, info.LinePosition)] = XName.Get(canonical,
                name is "Row" or "Column" ? string.Empty : WpfXmlNamespaces.TypedXaml);
            if (name == "For") HasLabelTarget = true;
        }
    }

    internal XName NameOf(XAttribute attribute)
    {
        var info = (IXmlLineInfo)attribute;
        return resolved.TryGetValue((info.LineNumber, info.LinePosition), out var name) ? name : attribute.Name;
    }

    internal XamlPropertyAssignment Resolve(XamlPropertyAssignment assignment) =>
        resolved.TryGetValue((assignment.Line, assignment.Column), out var name)
            ? assignment with { XmlNamespace = name.NamespaceName, PropertyName = name.LocalName, IsAttached = true }
            : assignment;

    internal static bool AppliesTo(XElement element, string name, BindingContext context)
    {
        var owner = WpfImplicitPropertyAliases.GetOwner(name);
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
        if (!WpfImplicitPropertyAliases.MatchesOwner(owner, target.Name.LocalName)) return false;
        if (name == "Virtualize" && target.Name.LocalName is not ("ListBox" or "ListView" or "DataGrid")) return false;
        if (owner == "Items") owner = target.Name.LocalName;
        var stock = ResolveType(target);
        if (stock is null) return false;
        if (owner == "DataGrid")
        {
            if (!WpfDataGridRowType.IsStockGrid(stock, context)) return false;
        }
        else if (!WpfKnownTypeResolver.TryResolve(owner == "Window" ? "System.Windows" : "System.Windows.Controls",
                     owner, context.Compilation, out var expected) ||
                 !SymbolEqualityComparer.Default.Equals(expected, stock)) return false;

        // Grid placement belongs to the parent, but the child may own the name.
        // The root's code-behind class may also introduce its own members.
        var receiver = element.Parent is null && context.Document.ClassFullName is { } rootClass
            ? context.Compilation.GetTypeByMetadataName(rootClass) ?? stock
            : placement ? ResolveType(element) : stock;
        return receiver is not null && TypeMemberFinder.FindProperty(receiver, name) is null &&
            TypeMemberFinder.FindEvent(receiver, name) is null;

        INamedTypeSymbol? ResolveType(XElement node) =>
            TypeResolver.ResolveTypeSymbol(node.Name.NamespaceName, node.Name.LocalName, ImmutableArray<string>.Empty, context);
    }
}
