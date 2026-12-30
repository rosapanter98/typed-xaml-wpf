using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;

namespace TypedXaml.Wpf.Core.Native;

internal static class WpfNativePaging
{
    private const string Controls = "TypedXaml.Wpf.Controls";

    // Ordinary ICollectionViews can supply a completely different row than a generic
    // enumerator advertises. Only the optional Controls view promises these exact slots.
    internal static INamedTypeSymbol? GetRowType(ITypeSymbol? collection)
    {
        if (collection is not INamedTypeSymbol
            {
                Name: "PagedRows", Arity: 2, IsSealed: true, ContainingType: null, DeclaredAccessibility: Accessibility.Public,
                ContainingAssembly.Name: Controls, BaseType: { Name: "CollectionView", ContainingAssembly.Name: "PresentationFramework" } parent
            } source || source.ContainingNamespace.ToDisplayString() != Controls ||
            parent.ContainingNamespace.ToDisplayString() != "System.Windows.Data") return null;
        foreach (var contract in source.AllInterfaces)
        {
            if (contract.OriginalDefinition.SpecialType != SpecialType.System_Collections_Generic_IReadOnlyList_T ||
                contract.TypeArguments[0] is not INamedTypeSymbol item || !IsPagedRow(item) ||
                !SymbolEqualityComparer.Default.Equals(item.ContainingAssembly, source.ContainingAssembly) ||
                !SymbolEqualityComparer.Default.Equals(item.TypeArguments[0], source.TypeArguments[0])) continue;
            if (source.GetMembers().OfType<IPropertySymbol>().Any(p => p.IsIndexer && p.Parameters.Length == 1 &&
                p.Parameters[0].Type.SpecialType == SpecialType.System_Int32 &&
                p.GetMethod?.DeclaredAccessibility == Accessibility.Public && SymbolEqualityComparer.Default.Equals(p.Type, item)))
                return item;
        }
        return null;
    }

    internal static bool IsPagedRows(ITypeSymbol? collection) => GetRowType(collection) is not null;

    // Keep the four slot names addressable. A model member with the same
    // name is always accessible explicitly, e.g. Value.Index.
    internal static bool IsSlotMember(string name) => name is "Value" or "Index" or "IsLoading" or "Error";

    internal static string ColumnPath(string path, bool pagedRows, INamedTypeSymbol row, BindingContext context)
    {
        if (!pagedRows || context.NativePathQuery?.SupportsEditor310 == false || !IsPagedRow(row)) return path;
        var dot = path.IndexOf('.');
        return IsSlotMember(dot < 0 ? path : path.Substring(0, dot)) ? path : "Value." + path;
    }

    internal static bool IsPagedRow(INamedTypeSymbol? row) =>
        row is { Name: "PagedRow", Arity: 1, IsSealed: true, DeclaredAccessibility: Accessibility.Public,
            ContainingType: null, ContainingAssembly.Name: Controls } &&
        row.ContainingNamespace.ToDisplayString() == Controls &&
        TypeMemberFinder.FindProperty(row, "Value") is { IsStatic: false, GetMethod.DeclaredAccessibility: Accessibility.Public } value &&
        SymbolEqualityComparer.Default.Equals(value.Type, row.TypeArguments[0]);

    internal static void ValidateGrid(XamlObjectNode node, INamedTypeSymbol? grid, INamedTypeSymbol? actual,
        INamedTypeSymbol? effective, BindingContext context)
    {
        const string paste = "Paged rows are read-only. Remove the grid paste handler and fill-down behavior.";
        const string readOnly = "Use IsReadOnly=\"True\" and edit the selected record outside the grid.";
        const string virtualization = "Keep row virtualization enabled to avoid fetching the entire data set.";
        const string controls = WpfNativeImplicitProperties.ControlsNamespace;
        const string disabled = "Remove the search and find options or enable ui:Paging.Enabled.";
        const string scan = "SelectedValue with a path scans unloaded rows. Use LoadByKeyAsync and assign SelectedItem.";
        var disabledPaging = IsDisabled(node);
        bool Selector(string name, string ns, string member) => name.EndsWith(member, StringComparison.Ordinal) &&
            WpfDataGridRowType.IsSelectorMember(name, ns, node.XmlNamespace, grid, member, context);
        // WPF also searches for the current (possibly null) value when Items
        // changes. Even a OneWayToSource binding can trigger that full scan.
        var scans = node.PropertyAssignments.Any(p => Selector(p.PropertyName, p.XmlNamespace, "SelectedValuePath") &&
                !string.IsNullOrEmpty(p.Value) && !IsNullPath(p.Value, context)) ||
            node.PropertyElements.Any(p => Selector(p.PropertyName, p.XmlNamespace, "SelectedValuePath") &&
                (!string.IsNullOrWhiteSpace(p.TextContent) || p.ObjectValues.Length > 0 &&
                    !(p.ObjectValues.Length == 1 && p.ObjectValues[0] is { XmlNamespace: WpfXmlNamespaces.Xaml, XmlTypeName: "Null" })));

        string? InvalidFlag(string name, string ns, string? text)
        {
            if (disabledPaging && ns == controls && name is "Paging.Search" or "Paging.Find") return disabled;
            if (!bool.TryParse(text, out var enabled)) return null;
            bool Member(string property) => WpfDataGridRowType.IsGridMember(name, ns, node.XmlNamespace, grid, property, context);
            if (enabled ? Member("CanUserAddRows") || Member("CanUserDeleteRows") : Member("IsReadOnly"))
                return readOnly;
            if (!enabled && (Member("EnableRowVirtualization") ||
                (ns is "" or WpfXmlNamespaces.Presentation) && (name is "VirtualizingPanel.IsVirtualizing" or
                    "VirtualizingStackPanel.IsVirtualizing" or "ScrollViewer.CanContentScroll")))
                return virtualization;
            return null;
        }

        foreach (var option in node.PropertyAssignments)
        {
            if (WpfDataGridRowType.IsDeclaration(option) && actual is not null && effective is not null &&
                !SymbolEqualityComparer.Default.Equals(actual, effective))
                Report(context, option, "Omit RowType. Use Name or Value.Name in a compact column.");
            if (option.XmlNamespace == WpfNativeImplicitProperties.ControlsNamespace &&
                (option.PropertyName == "GridPaste.Handler" && !IsNullPath(option.Value, context) ||
                 option.PropertyName == "GridPaste.FillDown" && !Disabled(option)))
                Report(context, option, paste);
            if (InvalidFlag(option.PropertyName, option.XmlNamespace, option.Value) is { } reason)
                Report(context, option, reason);
            if (scans && Selector(option.PropertyName, option.XmlNamespace, "SelectedValue"))
                Report(context, option, scan);
        }
        foreach (var property in node.PropertyElements)
        {
            if (property.XmlNamespace == WpfNativeImplicitProperties.ControlsNamespace &&
                (property.PropertyName == "GridPaste.Handler" &&
                    !(property.TextContent is { } handlerText && IsNullPath(handlerText, context)) &&
                    !(property.ObjectValues.Length == 1 && property.ObjectValues[0] is { XmlNamespace: WpfXmlNamespaces.Xaml, XmlTypeName: "Null" }) ||
                 property.PropertyName == "GridPaste.FillDown" && !(bool.TryParse(property.TextContent, out var enabled) && !enabled)))
                Report(context, property, paste);
            if (InvalidFlag(property.PropertyName, property.XmlNamespace, property.TextContent) is { } reason)
                Report(context, property, reason);
            if (scans && Selector(property.PropertyName, property.XmlNamespace, "SelectedValue"))
                Report(context, property, scan);
            if (!WpfDataGridRowType.IsColumnsProperty(property, node.XmlNamespace, grid, context)) continue;
            foreach (var column in property.ObjectValues)
            {
                if (column.XmlTypeName == "Column") continue;
                var scoped = context.WithXmlNamespaces(column.XmlNamespaces);
                var columnType = TypeResolver.ResolveTypeSymbol(column.XmlNamespace, column.XmlTypeName, column.TypeArguments, scoped);
                if (columnType is { ContainingAssembly.Name: "PresentationFramework" } &&
                    WpfDataGridRowType.IsDataGridColumn(columnType, scoped)) ValidateStockColumn(column, columnType, actual, scoped);
            }
        }
    }

    private static bool IsNullPath(string value, BindingContext context) =>
        WpfMarkupExtensionSemantics.IsMarkupAttribute(value) &&
        new MarkupExpressionParser().TryParseMarkupExtension(value, out var markup) && markup.Arguments.IsEmpty &&
        WpfMarkupExtensionSemantics.Classify(markup.Name, context) == XamlMarkupExtensionKind.Null;

    internal static bool IsDisabled(XamlObjectNode node) =>
        node.PropertyAssignments.Any(p => p.XmlNamespace == WpfNativeImplicitProperties.ControlsNamespace &&
            p.PropertyName == "Paging.Enabled" && Disabled(p)) ||
        node.PropertyElements.Any(p => p.XmlNamespace == WpfNativeImplicitProperties.ControlsNamespace &&
            p.PropertyName == "Paging.Enabled" && bool.TryParse(p.TextContent, out var enabled) && !enabled);

    // Only a proven concrete, non-view collection can rule out PagedRows.
    // Leave interface-typed and stock WPF bindings to the application's runtime.
    internal static void ValidateLocalSource(XamlObjectNode node, BindingContext context)
    {
        static bool Active(string name, string ns, string? text) =>
            ns == WpfNativeImplicitProperties.ControlsNamespace &&
            (name == "Paging.Enabled" && bool.TryParse(text, out var enabled) && enabled ||
             name is "Paging.Search" or "Paging.Find" && text?.Trim() != "{x:Null}");
        if (!node.PropertyAssignments.Any(p => Active(p.PropertyName, p.XmlNamespace, p.Value)) &&
            !node.PropertyElements.Any(p => Active(p.PropertyName, p.XmlNamespace, p.TextContent))) return;
        if (node.PropertyAssignments.FirstOrDefault(p => p is { XmlNamespace.Length: 0, PropertyName: "ItemsSource" }) is { } source &&
            WpfCompiledBinding.IsDirectMarker(source.Value, context))
            AddDiagnostic(context, source, "ui:Paging requires PagedRows as ItemsSource. Use local grid operations for this collection.");
    }

    // A provider may support its own opaque sort tokens. The explicit Value.
    // prefix, however, names a real model path, and the slot has no provider key.
    internal static void ValidateSortPath(XamlPropertyAssignment option, INamedTypeSymbol? row, BindingContext context)
    {
        var path = option.Value.Trim();
        var dot = path.IndexOf('.');
        var root = dot < 0 ? path : path.Substring(0, dot);
        if (!IsSlotMember(root)) return;
        if (root != "Value" || dot < 0)
        {
            Report(context, option, "Slot state cannot be sorted. Use Value.Name for a model property or a provider sort key.");
            return;
        }
        if (!IsPagedRow(row)) return;
        ITypeSymbol receiver = row!.TypeArguments[0];
        foreach (var segment in path.Substring(dot + 1).Split('.'))
        {
            if (receiver is not INamedTypeSymbol named || named.TypeKind == TypeKind.Error) return;
            if (TypeMemberFinder.FindProperty(named, segment) is not { } property ||
                !WpfCompiledBinding.IsSupportedPathProperty(property, allowSetterOnly: false))
            {
                Report(context, option, $"'{path}' must name a readable property on the loaded row. Use an unprefixed key for a custom provider sort.");
                return;
            }
            receiver = property.Type;
        }
    }

    private static void ValidateStockColumn(XamlObjectNode column, INamedTypeSymbol columnType, INamedTypeSymbol? row, BindingContext context)
    {
        const string message = "Use a read-only column with a one-way binding to the paged row.";
        foreach (var option in column.PropertyAssignments)
        {
            if (WpfDataGridRowType.IsSortMemberPathProperty(option.PropertyName, option.XmlNamespace,
                    column.XmlNamespace, columnType, context))
                ValidateSortPath(option, row, context);
            if (Disabled(option) && IsReadOnly(option.PropertyName, option.XmlNamespace))
                Report(context, option, message);
            if (!WpfDataGridRowType.IsRowBindingProperty(option.PropertyName, option.XmlNamespace,
                    column.XmlNamespace, columnType, context)) continue;
            if (!WpfCompiledBinding.IsDirectMarker(option.Value, context, out var markup) &&
                (string.IsNullOrEmpty(markup.Name) || WpfMarkupExtensionSemantics.Classify(markup.Name, context) != XamlMarkupExtensionKind.Binding))
                continue;
            if (markup.NamedArguments.TryGetValue("Mode", out var mode) &&
                XamlQuotedValueSemantics.TrimAndUnquote(mode).Trim() is "TwoWay" or "OneWayToSource")
                Report(context, option, message);
        }
        foreach (var property in column.PropertyElements)
        {
            if (property.TextContent is { } path && WpfDataGridRowType.IsSortMemberPathProperty(property.PropertyName,
                    property.XmlNamespace, column.XmlNamespace, columnType, context))
                ValidateSortPath(new XamlPropertyAssignment(property.PropertyName, property.XmlNamespace, path, false,
                    property.Line, property.Column), row, context);
            if (bool.TryParse(property.TextContent, out var value) && !value && IsReadOnly(property.PropertyName, property.XmlNamespace))
                Report(context, property, message);
            if (!WpfDataGridRowType.IsRowBindingProperty(property.PropertyName, property.XmlNamespace,
                    column.XmlNamespace, columnType, context)) continue;
            foreach (var binding in property.ObjectValues)
            {
                if (!(binding.XmlNamespace == WpfXmlNamespaces.Presentation && binding.XmlTypeName is "Binding" or "MultiBinding") &&
                    !(WpfXmlNamespaces.IsTypedXaml(binding.XmlNamespace) && binding.XmlTypeName == "Bind")) continue;
                foreach (var option in binding.PropertyAssignments)
                    if (option is { XmlNamespace.Length: 0, PropertyName: "Mode" } &&
                        option.Value.Trim() is "TwoWay" or "OneWayToSource") Report(context, option, message);
            }
        }

        bool IsReadOnly(string name, string xmlNamespace) => WpfDataGridRowType.IsColumnReadOnlyProperty(
            name, xmlNamespace, column.XmlNamespace, columnType, context);
    }

    internal static bool Disabled(XamlPropertyAssignment option) =>
        bool.TryParse(option.Value, out var enabled) && !enabled;

    private static void Report(BindingContext context, XamlPropertyElement property, string reason) =>
        Report(context, new XamlPropertyAssignment(property.PropertyName, property.XmlNamespace, string.Empty, false,
            property.Line, property.Column), reason);

    internal static void Report(BindingContext context, XamlPropertyAssignment option, string reason) =>
        AddDiagnostic(context, option, $"'{option.PropertyName}' is unsupported on PagedRows. {reason}");

    private static void AddDiagnostic(BindingContext context, XamlPropertyAssignment option, string message)
    {
        var diagnostic = new DiagnosticInfo("TX0250", message, context.Document.FilePath, option.Line, option.Column, IsError: true);
        context.Diagnostics.Add(diagnostic);
        if (option.Value.Length != 0)
            context.RecordAttributeValueSpan?.Invoke(diagnostic, option, new TextSpan(0, option.Value.Length));
    }
}
