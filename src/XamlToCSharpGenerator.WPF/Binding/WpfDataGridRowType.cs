using System.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>Native-only row contracts for canonical DataGrid column binding members.</summary>
internal static class WpfDataGridRowType
{
    internal const string XmlNamespace = "urn:wxsg";
    internal const string DeclarationName = "RowType";

    internal static bool IsDeclaration(XamlPropertyAssignment assignment) =>
        assignment.XmlNamespace == XmlNamespace && assignment.PropertyName == DeclarationName;

    internal static INamedTypeSymbol? ResolveDeclaredType(XamlObjectNode node, INamedTypeSymbol? nodeType,
        BindingContext context, bool reportDiagnostics)
    {
        var declaration = node.PropertyAssignments.FirstOrDefault(IsDeclaration);
        if (declaration is null) return null;
        context = context.WithXmlNamespaces(node.XmlNamespaces);
        if (!context.Document.IsClassBacked || !IsSameOrDerived(nodeType, FrameworkType("DataGrid", context)))
        {
            Report("WXSG0218", "wx:RowType is supported only on DataGrid objects in class-backed native views.");
            return null;
        }
        if (declaration.Condition is not null)
        {
            Report("WXSG0218", "Conditional wx:RowType declarations are not supported.");
            return null;
        }
        var rowType = TypeResolver.ResolveTypeToken(declaration.Value, context) as INamedTypeSymbol;
        if (rowType is null || rowType.TypeKind == TypeKind.Error)
        {
            Report("WXSG0200", "Cannot resolve wx:RowType '" + declaration.Value + "'.");
            return null;
        }
        return rowType;

        void Report(string id, string message)
        {
            if (reportDiagnostics)
                context.Diagnostics.Add(new DiagnosticInfo(id, message, context.Document.FilePath,
                    declaration.Line, declaration.Column, true));
        }
    }

    internal static bool IsColumnsProperty(XamlPropertyElement property, string objectXmlNamespace,
        INamedTypeSymbol? gridType, BindingContext context) =>
        IsSameOrDerived(gridType, FrameworkType("DataGrid", context)) &&
        IsCanonicalProperty(ResolveProperty(property.PropertyName, property.XmlNamespace,
            objectXmlNamespace, gridType, context), "DataGrid", "Columns", context);

    internal static bool IsRowBindingProperty(string name, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? columnType, BindingContext context)
    {
        if (!IsDataGridColumn(columnType, context)) return false;
        var property = ResolveProperty(name, propertyXmlNamespace, objectXmlNamespace, columnType, context);
        return property?.Name switch
        {
            "Binding" => IsCanonicalProperty(property, "DataGridBoundColumn", "Binding", context),
            "ClipboardContentBinding" => IsCanonicalProperty(property, "DataGridColumn", "ClipboardContentBinding", context),
            "ContentBinding" => IsCanonicalProperty(property, "DataGridHyperlinkColumn", "ContentBinding", context),
            "TextBinding" => IsCanonicalProperty(property, "DataGridComboBoxColumn", "TextBinding", context),
            "SelectedItemBinding" => IsCanonicalProperty(property, "DataGridComboBoxColumn", "SelectedItemBinding", context),
            "SelectedValueBinding" => IsCanonicalProperty(property, "DataGridComboBoxColumn", "SelectedValueBinding", context),
            _ => false
        };
    }

    internal static bool IsClipboardContentBindingProperty(string name, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? columnType, BindingContext context) =>
        IsDataGridColumn(columnType, context) &&
        IsCanonicalProperty(ResolveProperty(name, propertyXmlNamespace, objectXmlNamespace, columnType, context),
            "DataGridColumn", "ClipboardContentBinding", context);

    internal static string? GetPrimaryBindingMember(string name, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? columnType, BindingContext context)
    {
        if (IsBoundColumnBindingProperty(name, propertyXmlNamespace, objectXmlNamespace, columnType, context,
                "DataGridTextColumn") ||
            IsBoundColumnBindingProperty(name, propertyXmlNamespace, objectXmlNamespace, columnType, context,
                "DataGridCheckBoxColumn") ||
            IsBoundColumnBindingProperty(name, propertyXmlNamespace, objectXmlNamespace, columnType, context,
                "DataGridHyperlinkColumn"))
            return "Binding";

        return GetComboBoxBindingMember(name, propertyXmlNamespace, objectXmlNamespace, columnType, context);
    }

    internal static bool IsHyperlinkContentBindingProperty(string name, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? columnType, BindingContext context) =>
        IsSameOrDerived(columnType, FrameworkType("DataGridHyperlinkColumn", context)) &&
        IsCanonicalProperty(ResolveProperty(name, propertyXmlNamespace, objectXmlNamespace, columnType, context),
            "DataGridHyperlinkColumn", "ContentBinding", context);

    private static bool IsBoundColumnBindingProperty(string name, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? columnType, BindingContext context, string columnName) =>
        IsSameOrDerived(columnType, FrameworkType(columnName, context)) &&
        IsCanonicalProperty(ResolveProperty(name, propertyXmlNamespace, objectXmlNamespace, columnType, context),
            "DataGridBoundColumn", "Binding", context);

    internal static string? GetComboBoxBindingMember(string name, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? columnType, BindingContext context)
    {
        if (!IsSameOrDerived(columnType, FrameworkType("DataGridComboBoxColumn", context))) return null;
        var property = ResolveProperty(name, propertyXmlNamespace, objectXmlNamespace, columnType, context);
        if (property is not { Name: "SelectedItemBinding" or "SelectedValueBinding" or "TextBinding" }) return null;
        return IsCanonicalProperty(property, "DataGridComboBoxColumn", property.Name, context) ? property.Name : null;
    }

    internal static bool IsExactComboBoxColumn(INamedTypeSymbol? columnType, BindingContext context) =>
        columnType is not null && SymbolEqualityComparer.Default.Equals(columnType, FrameworkType("DataGridComboBoxColumn", context));

    internal static bool IsSortMemberPathProperty(string name, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? columnType, BindingContext context) =>
        IsDataGridColumn(columnType, context) &&
        IsCanonicalProperty(ResolveProperty(name, propertyXmlNamespace, objectXmlNamespace, columnType, context),
            "DataGridColumn", "SortMemberPath", context);

    internal static bool HasCanonicalSortRegistration(INamedTypeSymbol? columnType, BindingContext context)
    {
        if (columnType is null) return false;
        foreach (var owner in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(columnType))
        {
            var members = owner.GetMembers("SortMemberPathProperty");
            if (members.IsEmpty) continue;
            // Do not skip a hiding declaration to find a more convenient base field.
            return members.Length == 1 && members[0] is IFieldSymbol field &&
                WpfDependencyPropertyRegistrationResolver.HasCanonicalColumnSortIdentity(field, context);
        }
        return false;
    }

    internal static bool IsDataGridColumn(INamedTypeSymbol? type, BindingContext context) =>
        IsSameOrDerived(type, FrameworkType("DataGridColumn", context));

    private static IPropertySymbol? ResolveProperty(string name, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? receiverType, BindingContext context)
    {
        if (receiverType is null) return null;
        var owner = receiverType;
        if (XamlPropertyTokenSemantics.TrySplitOwnerQualifiedProperty(name, out var ownerToken, out var localName))
        {
            // An explicit XML namespace must resolve its own owner, without falling
            // back to a same-spelled owner in the default presentation namespace.
            owner = string.IsNullOrEmpty(propertyXmlNamespace)
                ? TypeResolver.ResolveOwnerQualifiedTypeSymbol(ownerToken, propertyXmlNamespace, objectXmlNamespace, context)
                : TypeResolver.ResolveTypeSymbol(propertyXmlNamespace, ownerToken,
                    System.Collections.Immutable.ImmutableArray<string>.Empty, context);
            if (!IsSameOrDerived(receiverType, owner)) return null;
            name = localName;
        }
        else if (!string.IsNullOrEmpty(propertyXmlNamespace)) return null;
        return TypeMemberFinder.FindProperty(owner, name);
    }

    private static bool IsCanonicalProperty(IPropertySymbol? property, string ownerName, string memberName,
        BindingContext context)
    {
        var owner = FrameworkType(ownerName, context);
        var expected = owner?.GetMembers(memberName).OfType<IPropertySymbol>().FirstOrDefault();
        if (expected is null || expected.IsStatic) return false;
        for (var current = property; current is not null; current = current.OverriddenProperty)
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, expected.OriginalDefinition)) return true;
        return false;
    }

    private static INamedTypeSymbol? FrameworkType(string name, BindingContext context)
    {
        // DataGrid and its column classes are outside BAML's fixed known-type table.
        if (!WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement", context.Compilation,
                out var frameworkElement) || frameworkElement is null) return null;
        var assembly = frameworkElement.ContainingAssembly;
        var metadataName = "System.Windows.Controls." + name;
        return assembly.GetTypeByMetadataName(metadataName) ?? assembly.ResolveForwardedType(metadataName);
    }

    private static bool IsSameOrDerived(INamedTypeSymbol? type, INamedTypeSymbol? expected) =>
        type is not null && expected is not null && TypeMemberFinder.IsSameOrDerivedFrom(type, expected);
}