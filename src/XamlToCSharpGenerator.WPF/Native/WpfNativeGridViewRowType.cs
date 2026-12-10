using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Binding;

namespace XamlToCSharpGenerator.WPF.Native;

internal static class WpfNativeGridViewRowType
{
    private const string Controls = "System.Windows.Controls";

    internal static bool IsInlineView(XamlPropertyElement property, XamlObjectNode list, INamedTypeSymbol? type,
        BindingContext context)
    {
        if (!IsStockType(type, "ListView", context) || property.Condition is not null || property.ObjectValues.Length != 1 ||
            !property.Attributes.IsDefaultOrEmpty || !string.IsNullOrWhiteSpace(property.TextContent) ||
            !IsStockProperty(property.PropertyName, property.XmlNamespace, list.XmlNamespace, type, "ListView", "View", context))
            return false;

        var view = property.ObjectValues[0];
        return IsUnsharedObject(view) &&
            IsStockType(TypeResolver.ResolveTypeSymbol(view.XmlNamespace, view.XmlTypeName, view.TypeArguments,
                context.WithXmlNamespaces(view.XmlNamespaces)), "GridView", context) &&
            !list.PropertyAssignments.Any(assignment => IsStockProperty(assignment.PropertyName, assignment.XmlNamespace,
                list.XmlNamespace, type, "ListView", "View", context)) &&
            list.PropertyElements.Count(value => IsStockProperty(value.PropertyName, value.XmlNamespace, list.XmlNamespace,
                type, "ListView", "View", context.WithXmlNamespaces(value.XmlNamespaces))) == 1;
    }

    internal static bool HasDirectColumns(XamlObjectNode view, INamedTypeSymbol? type, BindingContext context) =>
        IsStockType(type, "GridView", context) && !HasColumnsAttribute(view, type, context) &&
        !view.PropertyElements.Any(property => IsColumnsSlot(property, view, type, context.WithXmlNamespaces(property.XmlNamespaces)));

    internal static bool IsColumnsProperty(XamlPropertyElement property, XamlObjectNode view, INamedTypeSymbol? type,
        BindingContext context) =>
        property.Condition is null && property.Attributes.IsDefaultOrEmpty && string.IsNullOrWhiteSpace(property.TextContent) &&
        IsStockType(type, "GridView", context) && view.ChildObjects.IsDefaultOrEmpty && !HasColumnsAttribute(view, type, context) &&
        IsColumnsSlot(property, view, type, context) &&
        view.PropertyElements.Count(value => IsColumnsSlot(value, view, type, context.WithXmlNamespaces(value.XmlNamespaces))) == 1;

    private static bool HasColumnsAttribute(XamlObjectNode view, INamedTypeSymbol? type, BindingContext context) =>
        view.PropertyAssignments.Any(assignment => IsStockProperty(assignment.PropertyName, assignment.XmlNamespace,
            view.XmlNamespace, type, "GridView", "Columns", context));

    private static bool IsColumnsSlot(XamlPropertyElement property, XamlObjectNode view, INamedTypeSymbol? type,
        BindingContext context) =>
        IsStockProperty(property.PropertyName, property.XmlNamespace, view.XmlNamespace, type, "GridView", "Columns", context);

    internal static INamedTypeSymbol? GetColumnRowType(XamlObjectNode column, INamedTypeSymbol? type,
        INamedTypeSymbol? ownerRowType, BindingContext context) =>
        ownerRowType is not null && IsUnsharedObject(column) && IsStockType(type, "GridViewColumn", context) ? ownerRowType : null;

    internal static bool IsDisplayMemberBinding(string propertyName, string xmlNamespace, XamlObjectNode column,
        INamedTypeSymbol? type, BindingContext context) =>
        IsStockProperty(propertyName, xmlNamespace, column.XmlNamespace, type, "GridViewColumn", "DisplayMemberBinding", context);

    internal static BindingContext WithDisplayBindingRow(BindingContext context, XamlObjectNode column,
        INamedTypeSymbol? inferredRowType)
    {
        if (!string.IsNullOrWhiteSpace(column.DataType)) return context;
        var rowType = column.DataType is null ? inferredRowType : null;
        return context.WithDataType(rowType, rowType is null ? MissingDataTypeReason.ScopeBoundary : MissingDataTypeReason.None);
    }

    internal static INamedTypeSymbol? InferInlineCellTemplate(XamlPropertyElement property, XamlObjectNode column,
        INamedTypeSymbol? type, BindingContext context, INamedTypeSymbol? columnRowType) =>
        columnRowType is not null && IsStockProperty(property.PropertyName, property.XmlNamespace, column.XmlNamespace,
            type, "GridViewColumn", "CellTemplate", context) && WpfNativeTemplateSourceType.IsDirectStockTemplateValue(property, context)
            ? WithDisplayBindingRow(context, column, columnRowType).DataType
            : null;

    private static bool IsUnsharedObject(XamlObjectNode node) =>
        node is { Key: null, IsShared: null, Condition: null, FactoryMethod: null } && node.ConstructorArguments.IsDefaultOrEmpty;

    private static bool IsStockType(INamedTypeSymbol? type, string name, BindingContext context) =>
        type is not null && WpfKnownTypeResolver.TryResolve(Controls, name, context.Compilation, out var stock) &&
        SymbolEqualityComparer.Default.Equals(type, stock);

    private static bool IsStockProperty(string propertyName, string xmlNamespace, string objectXmlNamespace,
        INamedTypeSymbol? type, string ownerName, string member, BindingContext context)
    {
        // Namespace-qualified properties must prove their authored owner without lexical fallback.
        if (xmlNamespace.Length != 0 &&
            (!XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(propertyName, out var owner, out _) ||
             TypeResolver.ResolveTypeSymbol(xmlNamespace, owner, ImmutableArray<string>.Empty, context) is not { } declaredOwner ||
             type is null || !TypeMemberFinder.IsSameOrDerivedFrom(type, declaredOwner)))
            return false;

        return WpfNativeMarkupRewriter.IsCanonicalProperty(propertyName, xmlNamespace, objectXmlNamespace,
            type, context, Controls, ownerName, member);
    }
}
