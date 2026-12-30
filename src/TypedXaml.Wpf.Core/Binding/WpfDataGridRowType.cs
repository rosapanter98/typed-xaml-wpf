using System.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>Native-only row contracts for canonical DataGrid column binding members.</summary>
internal static class WpfDataGridRowType
{
    private static readonly MarkupExpressionParser ClipboardBindingParser = new();

    internal static bool IsDeclaration(XamlPropertyAssignment assignment) =>
        IsDeclaration(assignment.XmlNamespace, assignment.PropertyName);

    internal static bool IsDeclaration(string xmlNamespace, string propertyName) =>
        propertyName == "RowType" && WpfXmlNamespaces.IsTypedXaml(xmlNamespace) ||
        propertyName is "DataGrid.RowType" or "Grid.RowType" && xmlNamespace == WpfXmlNamespaces.TypedXaml;

    internal static INamedTypeSymbol? ResolveDeclaredType(XamlObjectNode node, INamedTypeSymbol? nodeType,
        BindingContext context, bool reportDiagnostics)
    {
        var declaration = node.PropertyAssignments.FirstOrDefault(IsDeclaration);
        if (declaration is null) return null;
        context = context.WithXmlNamespaces(node.XmlNamespaces);
        if (!context.Document.IsClassBacked || !IsGrid(nodeType, context))
        {
            Report("TX0218", "tx:DataGrid.RowType is supported only on DataGrid objects in class-backed native views.");
            return null;
        }
        if (declaration.Condition is not null)
        {
            Report("TX0218", "Conditional tx:DataGrid.RowType declarations are not supported.");
            return null;
        }
        var rowType = TypeResolver.ResolveTypeToken(declaration.Value, context) as INamedTypeSymbol;
        if (rowType is null || rowType.TypeKind == TypeKind.Error)
        {
            Report("TX0200", "Cannot resolve tx:DataGrid.RowType '" + declaration.Value + "'.");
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

    internal static INamedTypeSymbol? ResolveEffectiveType(XamlObjectNode node, INamedTypeSymbol? type,
        BindingContext context, INamedTypeSymbol? inferredType)
    {
        if (node.PropertyAssignments.Any(IsDeclaration))
            return ResolveDeclaredType(node, type, context, reportDiagnostics: false);
        if (inferredType is null) return null;
        var grid = FrameworkType("DataGrid", context);
        var hasSupportedOwner = context.Document.IsClassBacked
            ? IsSameOrDerived(type, grid)
            : grid is not null && SymbolEqualityComparer.Default.Equals(type, grid);
        return hasSupportedOwner ? inferredType : null;
    }

    internal static bool IsGrid(INamedTypeSymbol? type, BindingContext context) =>
        IsSameOrDerived(type, FrameworkType("DataGrid", context));

    internal static bool IsStockTemplateColumn(INamedTypeSymbol type, BindingContext context) =>
        SymbolEqualityComparer.Default.Equals(type, FrameworkType("DataGridTemplateColumn", context));

    internal static bool IsStockGrid(INamedTypeSymbol? type, BindingContext context) =>
        type is not null && SymbolEqualityComparer.Default.Equals(type, FrameworkType("DataGrid", context));

    internal static bool IsGridMember(string name, string propertyXmlNamespace, string objectXmlNamespace,
        INamedTypeSymbol? gridType, string member, BindingContext context) =>
        IsCanonicalProperty(ResolveProperty(name, propertyXmlNamespace, objectXmlNamespace, gridType, context),
            "DataGrid", member, context);

    internal static bool IsSelectorMember(string name, string propertyXmlNamespace, string objectXmlNamespace,
        INamedTypeSymbol? gridType, string member, BindingContext context) =>
        IsCanonicalProperty(ResolveProperty(name, propertyXmlNamespace, objectXmlNamespace, gridType, context),
            "Primitives.Selector", member, context);

    internal static bool IsColumnsProperty(XamlPropertyElement property, string objectXmlNamespace,
        INamedTypeSymbol? gridType, BindingContext context) =>
        IsSameOrDerived(gridType, FrameworkType("DataGrid", context)) &&
        IsGridMember(property.PropertyName, property.XmlNamespace, objectXmlNamespace, gridType, "Columns", context);

    internal static INamedTypeSymbol? InferInlineRowDetailsTemplate(XamlPropertyElement property, XamlObjectNode grid,
        INamedTypeSymbol? gridType, BindingContext context, INamedTypeSymbol? rowType)
    {
        if (rowType is null || grid.FactoryMethod is not null || gridType is null ||
            !SymbolEqualityComparer.Default.Equals(gridType, FrameworkType("DataGrid", context))) return null;

        if (!IsCanonicalProperty(ResolveProperty(property.PropertyName, property.XmlNamespace, grid.XmlNamespace,
                gridType, context), "DataGrid", "RowDetailsTemplate", context) ||
            !WpfNativeTemplateSourceType.IsDirectStockTemplateValue(property, context)) return null;

        // When an item is its own DataGridRow container, details display its Item instead.
        if (!grid.PropertyAssignments.Any(IsDeclaration))
        {
            // A class-backed grid can override container preparation and replace the Item.
            if (context.Document.IsClassBacked && ReferenceEquals(grid, context.Document.RootObject)) return null;
            var container = FrameworkType("DataGridRow", context);
            if (rowType.TypeKind == TypeKind.Interface || IsSameOrDerived(rowType, container) ||
                IsSameOrDerived(container, rowType)) return null;
        }
        return rowType;
    }

    internal static INamedTypeSymbol? InferInlineCellTemplate(XamlPropertyElement property, XamlObjectNode column,
        INamedTypeSymbol? columnType, BindingContext context, INamedTypeSymbol? gridRowType)
    {
        if (gridRowType is null || columnType is null || column.FactoryMethod is not null ||
            !SymbolEqualityComparer.Default.Equals(columnType, FrameworkType("DataGridTemplateColumn", context)))
            return null;

        var member = ResolveProperty(property.PropertyName, property.XmlNamespace, column.XmlNamespace, columnType, context);
        if (member?.Name is not ("CellTemplate" or "CellEditingTemplate") ||
            !IsCanonicalProperty(member, "DataGridTemplateColumn", member.Name, context))
            return null;

        return WpfNativeTemplateSourceType.IsDirectStockTemplateValue(property, context)
            ? column.DataType is null ? gridRowType : context.DataType
            : null;
    }

    internal static bool CanUseInferredRowType(string name, string propertyXmlNamespace, string objectXmlNamespace,
        INamedTypeSymbol? columnType, BindingContext context)
    {
        if (context.Document.IsClassBacked)
            return IsRowBindingProperty(name, propertyXmlNamespace, objectXmlNamespace, columnType, context);

        // The classless template can materialize the native primary binding for
        // an owned stock column. Do not open other members or custom columns.
        return columnType is { Name: "DataGridTextColumn" or "DataGridCheckBoxColumn" or
            "DataGridHyperlinkColumn" or "DataGridComboBoxColumn" } &&
            SymbolEqualityComparer.Default.Equals(columnType, FrameworkType(columnType.Name, context)) &&
            GetPrimaryBindingMember(name, propertyXmlNamespace, objectXmlNamespace, columnType, context) is not null;
    }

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
        XamlPropertyTokenSemantics.IsPropertyElementName(name, "ClipboardContentBinding") &&
        IsDataGridColumn(columnType, context) &&
        IsCanonicalProperty(ResolveProperty(name, propertyXmlNamespace, objectXmlNamespace, columnType, context),
            "DataGridColumn", "ClipboardContentBinding", context);

    internal static bool IsColumnReadOnlyProperty(string name, string propertyXmlNamespace,
        string objectXmlNamespace, INamedTypeSymbol? columnType, BindingContext context) =>
        XamlPropertyTokenSemantics.IsPropertyElementName(name, "IsReadOnly") &&
        IsCanonicalProperty(ResolveProperty(name, propertyXmlNamespace, objectXmlNamespace, columnType, context),
            "DataGridColumn", "IsReadOnly", context);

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

    internal static ITypeSymbol? GetCheckBoxCellLiteralTarget(XamlObjectNode node, INamedTypeSymbol? columnType,
        string bindingMember, BindingContext context)
    {
        if (bindingMember != "Binding" || columnType is not { Name: "DataGridCheckBoxColumn" } ||
            !SymbolEqualityComparer.Default.Equals(columnType, FrameworkType("DataGridCheckBoxColumn", context)) ||
            node is not { Condition: null, FactoryMethod: null } || !node.ConstructorArguments.IsDefaultOrEmpty ||
            context.Document.IsClassBacked && ReferenceEquals(node, context.Document.RootObject) ||
            !HasSeparateClipboardBinding(node, columnType, context))
            return null;

        // Stock display and editing cells both use ToggleButton.IsChecked. Without a separate
        // binding, WPF reuses Binding for object-typed clipboard and string-typed automation.
        return WpfKnownTypeResolver.TryResolve("System.Windows.Controls.Primitives", "ToggleButton",
                context.Compilation, out var toggleButton) && toggleButton is not null
            ? WpfBindingLiteral.ResolveTargetType(toggleButton, "IsChecked", context)
            : null;
    }

    private static bool HasSeparateClipboardBinding(XamlObjectNode node, INamedTypeSymbol columnType, BindingContext context)
    {
        context = context.WithXmlNamespaces(node.XmlNamespaces);
        var attributes = node.PropertyAssignments.Where(assignment => IsClipboardContentBindingProperty(
            assignment.PropertyName, assignment.XmlNamespace, node.XmlNamespace, columnType, context)).Take(2).ToArray();
        var properties = node.PropertyElements.Where(property => IsClipboardContentBindingProperty(
            property.PropertyName, property.XmlNamespace, node.XmlNamespace, columnType,
            context.WithXmlNamespaces(property.XmlNamespaces))).Take(2).ToArray();
        if (attributes.Length + properties.Length != 1) return false;

        if (attributes.Length == 1)
        {
            var attribute = attributes[0];
            return attribute.Condition is null && (WpfCompiledBinding.IsDirectMarker(attribute.Value, context) ||
                WpfMarkupExtensionSemantics.IsMarkupAttribute(attribute.Value) &&
                ClipboardBindingParser.TryParseMarkupExtension(attribute.Value, out var markup) &&
                IsStockBindingType(WpfMarkupExtensionSemantics.ResolveCustom(markup.Name, context).Type));
        }

        var property = properties[0];
        if (property.Condition is not null || property.ObjectValues.Length != 1 || !property.Attributes.IsDefaultOrEmpty ||
            !string.IsNullOrWhiteSpace(property.RawTextContent ?? property.TextContent)) return false;
        var value = property.ObjectValues[0];
        return value.Condition is null && value.FactoryMethod is null && value.ConstructorArguments.IsDefaultOrEmpty &&
            IsStockBindingType(TypeResolver.ResolveTypeSymbol(value.XmlNamespace, value.XmlTypeName,
                value.TypeArguments, context.WithXmlNamespaces(property.XmlNamespaces).WithXmlNamespaces(value.XmlNamespaces)));

        bool IsStockBindingType(INamedTypeSymbol? type) => type is { Name: "Binding" or "MultiBinding" or "PriorityBinding" } &&
            WpfKnownTypeResolver.TryResolve("System.Windows.Data", type.Name, context.Compilation, out var stock) &&
            SymbolEqualityComparer.Default.Equals(stock, type);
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
