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
                if (option.XmlNamespace.Length != 0 || option.PropertyName is not ("Sort" or "Searchable" or "Filter")) continue;
                if (!IsCompactColumn(column, context)) return;
                var bind = column.PropertyAssignments.FirstOrDefault(a => a is { PropertyName: "Bind", XmlNamespace.Length: 0 });
                if (bind is null) return; // The regular column diagnostic points at the missing Bind.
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
        List<string> members, List<string> filters, XElement grid)
    {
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

            if (column.Column.PropertyAssignments.Any(a => a.PropertyName == "Lookup" && a.XmlNamespace.Length == 0) &&
                column.Column.PropertyAssignments.Any(a => a.PropertyName == "SelectedValuePath" && a.XmlNamespace.Length == 0))
                return Error(option, "cannot search or filter a key-backed Lookup column; Bind holds the key rather than the displayed label.");
            if (TypeMemberFinder.FindProperty(row, path)?.Type.SpecialType != SpecialType.System_String)
                return Error(option, "requires Bind to name a string property directly on the row.");
            if (option.PropertyName == "Searchable")
            {
                if (!bool.TryParse(option.Value, out _)) return Error(option, "requires True or False.");
                if (options.Any(a => a.PropertyName == "Items.SearchMembers"))
                    return Error(option, "cannot be combined with SearchMembers on its grid.");
                if (!options.Any(a => a.PropertyName == "Items.Search"))
                    return Error(option, "requires Search on its grid.");
                if (members.Contains(path)) return Error(option, "can include a row property only once.");
                members.Add(path);
                continue;
            }

            // DataGridColumn is outside the tree. Put each typed filter on the grid,
            // retaining the original attribute location for diagnostics and navigation.
            var property = "__WXSG_Controls_" + WpfNativeBindingCompiler.Identity(context.Document)
                + ".ColumnFilter" + filters.Count;
            var target = new XAttribute(XName.Get(property, "clr-namespace:" + context.Document.ClassNamespace), "");
            if (!BindSearch(option, host, context.WithXmlNamespaces(column.Column.XmlNamespaces), bindings, target))
                return false;
            if (!IsDesignerPreview) grid.Add(target);
            filters.Add(path);
        }
        return true;

        bool Error(XamlPropertyAssignment option, string reason)
        {
            Report(context, option.Line, option.Column, "Column " + option.PropertyName + " " + reason);
            return false;
        }
    }
}
