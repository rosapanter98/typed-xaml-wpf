using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    internal sealed record ColumnQuery(XamlPropertyAssignment Option, XamlPropertyAssignment Bind, XamlObjectNode Column);

    // Discover the query before lowering columns. A column's Bind is relative to the row,
    // while its Filter binding, like Search, is relative to the grid's data context.
    internal List<ColumnQuery>? ReadColumnQueries(XamlObjectNode grid, INamedTypeSymbol? host, BindingContext context)
    {
        if (grid.XmlTypeName != "DataGrid" || !WpfDataGridRowType.IsStockGrid(host, context)) return null;
        var probeMarker = context.NativePathQuery is { ProbeMember: { } marker, Members: not null } ? marker : null;
        List<ColumnQuery>? result = null;
        foreach (var child in grid.ChildObjects) Read(child);
        foreach (var property in grid.PropertyElements)
            if (WpfDataGridRowType.IsColumnsProperty(property, grid.XmlNamespace, host, context))
                foreach (var column in property.ObjectValues) Read(column);
        return result;

        void Read(XamlObjectNode column)
        {
            if (column.XmlTypeName != "Column") return;
            foreach (var option in column.PropertyAssignments)
            {
                var isProbe = probeMarker is not null && option.XmlNamespace.Length == 0 && option.PropertyName == probeMarker;
                if (!isProbe && (option.XmlNamespace.Length != 0 || option.PropertyName is not ("Sort" or "Searchable" or "Filter"))) continue;
                if (!IsCompactColumn(column, context)) return;
                var bind = column.PropertyAssignments.FirstOrDefault(a => a is { PropertyName: "Bind", XmlNamespace.Length: 0 });
                if (bind is null) return; // The regular column diagnostic points at the missing Bind.
                if (isProbe)
                {
                    (result ??= new()).Add(new(option, bind, column));
                    continue;
                }
                if (option.PropertyName != "Filter" &&
                    attributes.TryGetValue((option.Line, option.Column), out var matches) && matches.Length == 1)
                    matches[0].Remove();
                if (option.Condition is not null)
                    Report(context, option.Line, option.Column, "Column " + option.PropertyName + " must be unconditional.");
                else if (option.PropertyName != "Searchable" || !bool.TryParse(option.Value, out var enabled) || enabled)
                    (result ??= new()).Add(new(option, bind, column));
            }
        }
    }

    private static bool IsFilterableScalar(ITypeSymbol type)
    {
        var unwrapped = WpfExpressionPaths.UnwrapNullable(type);
        if (unwrapped.TypeKind == TypeKind.Enum) return true;
        switch (unwrapped.SpecialType)
        {
            case SpecialType.System_String:
            case SpecialType.System_Boolean:
            case SpecialType.System_Char:
            case SpecialType.System_SByte:
            case SpecialType.System_Byte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Decimal:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_DateTime:
                return true;
        }
        return unwrapped is INamedTypeSymbol { Arity: 0, Name: "Guid" or "DateTimeOffset" or "TimeSpan" or "DateOnly" or "TimeOnly" } named &&
            named.ContainingNamespace.ToDisplayString() == "System";
    }

    private static IPropertySymbol? FindFilterableProperty(INamedTypeSymbol row, string path)
    {
        var property = TypeMemberFinder.FindProperty(row, path);
        if (property is not { IsStatic: false, IsIndexer: false, CanBeReferencedByName: true,
                GetMethod.DeclaredAccessibility: Accessibility.Public, Type.IsRefLikeType: false })
            return null;
        return IsFilterableScalar(property.Type) ? property : null;
    }

    private static void OfferColumnFilterCompletion(ColumnQuery probe, INamedTypeSymbol row, WpfNativePathQuery query)
    {
        if (!"Filter".StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) ||
            probe.Column.PropertyAssignments.Any(p => p.XmlNamespace.Length == 0 && p.PropertyName == "Filter"))
            return;
        if (FindFilterableProperty(row, probe.Bind.Value.Trim()) is not null)
            query.Members!.Add("Filter");
    }

    // WPF sorts against the row. A whole lookup object usually has no ordering,
    // but its displayed property does. Key-backed lookups sort by the stored key.
    private static string ColumnSortPath(XamlObjectNode column, string path)
    {
        string? display = null;
        var lookup = false;
        foreach (var option in column.PropertyAssignments)
        {
            if (option.XmlNamespace.Length != 0) continue;
            if (option.PropertyName == "SelectedValuePath") return path;
            if (option.PropertyName == "Lookup") lookup = true;
            if (option.PropertyName == "DisplayMemberPath") display = option.Value;
        }
        return lookup && display is not null ? path + "." + display : path;
    }

    private static bool AcceptsSort(ITypeSymbol type)
    {
        type = WpfExpressionPaths.UnwrapNullable(type);
        // ListCollectionView compares boxed sort keys. Inheriting from a class
        // does not guarantee ordering, and IComparable<T> alone isn't enough.
        return type.TypeKind == TypeKind.Enum || Comparable(type) || type.AllInterfaces.Any(Comparable);

        static bool Comparable(ITypeSymbol candidate) =>
            candidate is INamedTypeSymbol { Name: "IComparable", Arity: 0 } &&
            candidate.ContainingNamespace.ToDisplayString() == "System";
    }

    // A grid-level SortBy uses the row value itself, never the lookup label.
    // Leave legacy views with runtime-shaped sort keys alone.
    private bool HasBoundLookup(XamlObjectNode grid, INamedTypeSymbol host, BindingContext context, string path)
    {
        bool Matches(XamlObjectNode column) => column.XmlTypeName == "Column" &&
            column.PropertyAssignments.Any(p => p is { XmlNamespace.Length: 0, PropertyName: "Bind" } && p.Value.Trim() == path) &&
            column.PropertyAssignments.Any(p => p is { XmlNamespace.Length: 0, PropertyName: "Lookup" } &&
                WpfCompiledBinding.IsDirectMarker(p.Value, context.WithXmlNamespaces(column.XmlNamespaces))) &&
            IsCompactColumn(column, context);

        return grid.ChildObjects.Any(Matches) || grid.PropertyElements.Any(p =>
            WpfDataGridRowType.IsColumnsProperty(p, grid.XmlNamespace, host, context) && p.ObjectValues.Any(Matches));
    }

    private bool AddColumnQueries(List<ColumnQuery> columns, List<XamlPropertyAssignment> options,
        INamedTypeSymbol host, INamedTypeSymbol row, BindingContext context,
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings, List<(string Name, bool Descending)> sort,
        List<string> members, List<WpfNativeColumnFilter> filters, XElement grid)
    {
        WpfPendingBindingValidationException? pendingValidation = null;
        foreach (var column in columns)
        {
            var option = column.Option;
            var path = column.Bind.Value.Trim();
            if (option.PropertyName == "Sort")
            {
                if (options.Any(a => a.PropertyName == "Items.SortBy"))
                    return Error(option, "cannot be combined with SortBy on its grid.");
                path = ColumnSortPath(column.Column, path);
                ITypeSymbol? sortType = row;
                foreach (var part in path.Split('.'))
                {
                    if (sortType is null) break;
                    var unwrapped = WpfExpressionPaths.UnwrapNullable(sortType);
                    if (unwrapped is IArrayTypeSymbol && part == "Length")
                    {
                        sortType = context.Compilation.GetSpecialType(SpecialType.System_Int32);
                        continue;
                    }
                    if (unwrapped is not INamedTypeSymbol type)
                    {
                        sortType = null;
                        break;
                    }
                    sortType = TypeMemberFinder.FindProperty(type, part)?.Type;
                }
                if (sortType is not null && !AcceptsSort(sortType))
                    return Error(option, $"cannot order '{path}' of type {sortType.Name}. Use a comparable property or a lookup display path.");
                if (sort.Any(s => s.Name == path))
                    return Error(option, "can sort by a row path only once.");
                var direction = option.Value.Trim();
                var descending = direction.Equals("Descending", StringComparison.OrdinalIgnoreCase) ||
                                 direction.Equals("desc", StringComparison.OrdinalIgnoreCase);
                if (!descending && !direction.Equals("Ascending", StringComparison.OrdinalIgnoreCase) &&
                    !direction.Equals("asc", StringComparison.OrdinalIgnoreCase))
                    return Error(option, "requires Ascending or Descending.");
                // The column binder validates this path (including nested properties).
                sort.Add((path, descending));
                continue;
            }

            var hasLookup =
                column.Column.PropertyAssignments.Any(a => a.PropertyName == "Lookup" && a.XmlNamespace.Length == 0);
            var isKeyLookup = hasLookup &&
                column.Column.PropertyAssignments.Any(a => a.PropertyName == "SelectedValuePath" && a.XmlNamespace.Length == 0);
            if (option.PropertyName == "Searchable")
            {
                if (isKeyLookup)
                    return Error(option, "cannot search a key-backed Lookup column; Bind holds the key rather than the displayed label.");
                var searchableProp = TypeMemberFinder.FindProperty(row, path);
                if (searchableProp is not { IsStatic: false, IsIndexer: false, CanBeReferencedByName: true,
                        GetMethod.DeclaredAccessibility: Accessibility.Public, Type.SpecialType: SpecialType.System_String })
                    return Error(option, "requires Bind to name a string property directly on the row.");
                if (!bool.TryParse(option.Value, out _)) return Error(option, "requires True or False.");
                if (options.Any(a => a.PropertyName == "Items.SearchMembers"))
                    return Error(option, "cannot be combined with SearchMembers on its grid.");
                if (!options.Any(a => a.PropertyName == "Items.Search"))
                    return Error(option, "requires Search on its grid.");
                if (members.Contains(path)) return Error(option, "can include a row property only once.");
                members.Add(path);
                continue;
            }

            var filterProp = FindFilterableProperty(row, path);
            if (filterProp is null)
                return Error(option, "requires Bind to name a readable string, enum, Boolean, or scalar property directly on the row.");

            WpfNativeColumnFilterKind kind;
            ITypeSymbol expectedType;
            string valueType;
            bool rowIsNullable;
            if (filterProp.Type.SpecialType == SpecialType.System_String)
            {
                kind = hasLookup ? WpfNativeColumnFilterKind.StringExact : WpfNativeColumnFilterKind.StringContains;
                expectedType = filterProp.Type;
                valueType = "string";
                rowIsNullable = false;
            }
            else
            {
                kind = WpfNativeColumnFilterKind.ValueExact;
                expectedType = WpfExpressionPaths.UnwrapNullable(filterProp.Type);
                valueType = expectedType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                rowIsNullable = filterProp.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
            }

            // DataGridColumn is outside the tree. Put each typed filter on the grid,
            // retaining the original attribute location for diagnostics and navigation.
            var property = "__WXSG_Controls_" + WpfNativeBindingCompiler.Identity(context.Document)
                + ".ColumnFilter" + filters.Count;
            var target = new XAttribute(XName.Get(property, "clr-namespace:" + context.Document.ClassNamespace), "");
            try
            {
                if (!BindSearch(option, host, context.WithXmlNamespaces(column.Column.XmlNamespaces), bindings, target, expectedType))
                    return false;
            }
            catch (WpfPendingBindingValidationException pending) when (
                ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
            {
                pendingValidation ??= pending;
                continue;
            }
            if (!IsDesignerPreview) grid.Add(target);
            filters.Add(new WpfNativeColumnFilter(path, kind, valueType, rowIsNullable));
        }
        if (pendingValidation is not null) throw pendingValidation;
        return true;

        bool Error(XamlPropertyAssignment option, string reason)
        {
            Report(context, option.Line, option.Column, "Column " + option.PropertyName + " " + reason);
            return false;
        }
    }
}
