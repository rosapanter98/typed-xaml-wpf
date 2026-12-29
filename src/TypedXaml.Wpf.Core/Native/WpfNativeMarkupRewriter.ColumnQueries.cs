using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    internal sealed record ColumnQuery(XamlPropertyAssignment Option, XamlPropertyAssignment Bind, XamlObjectNode Column);
    private sealed record ColumnFilterHeader(XElement Column, XName Property, int Slot, bool Text, bool Delayed = false);
    private Dictionary<XElement, ColumnFilterHeader>? columnFilterHeaders;

    // Discover the query before lowering columns. A column's Bind is relative to the row,
    // while its Filter binding, like Search, is relative to the grid's data context.
    internal List<ColumnQuery>? ReadColumnQueries(XamlObjectNode grid, INamedTypeSymbol? host, BindingContext context,
        XamlPropertyAssignment? headerOption)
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
            if (column.XmlTypeName != "Column" || !IsCompactColumn(column, context)) return;
            var bind = column.PropertyAssignments.FirstOrDefault(a => a is { PropertyName: "Bind", XmlNamespace.Length: 0 });
            if (bind is null) return; // The regular column diagnostic points at the missing Bind.
            if (headerOption is not null && bool.TryParse(headerOption.Value, out var auto) && auto &&
                !HasHeaderTemplate(column) &&
                !column.PropertyAssignments.Any(a => a is { XmlNamespace.Length: 0, PropertyName: "FilterHeader" or "Filter" or "FilterMin" or "FilterMax" or "Lookup" }))
                (result ??= new()).Add(new(headerOption, bind, column));
            foreach (var option in column.PropertyAssignments)
            {
                var isProbe = probeMarker is not null && option.XmlNamespace.Length == 0 && option.PropertyName == probeMarker;
                if (!isProbe && (option.XmlNamespace.Length != 0 || option.PropertyName is not
                    ("Sort" or "Searchable" or "Filter" or "FilterMin" or "FilterMax" or "FilterHeader"))) continue;
                if (isProbe)
                {
                    (result ??= new()).Add(new(option, bind, column));
                    continue;
                }
                if (option.PropertyName is not ("Filter" or "FilterMin" or "FilterMax") &&
                    attributes.TryGetValue((option.Line, option.Column), out var matches) && matches.Length == 1)
                    matches[0].Remove();
                if (option.Condition is not null)
                    Report(context, option.Line, option.Column, "Column " + option.PropertyName + " must be unconditional.");
                else if (option.PropertyName is not ("Searchable" or "FilterHeader") || !bool.TryParse(option.Value, out var enabled) || enabled)
                    (result ??= new()).Add(new(option, bind, column));
            }
        }
    }

    private static bool SupportsHeaderFilter(ITypeSymbol type)
    {
        type = WpfExpressionPaths.UnwrapNullable(type);
        return type.TypeKind == TypeKind.Enum || type.SpecialType is SpecialType.System_Boolean or SpecialType.System_String;
    }

    private static bool SupportsRangeFilter(ITypeSymbol type)
    {
        type = WpfExpressionPaths.UnwrapNullable(type);
        return WpfCompiledBinding.IsNumericColumn(type) ||
            type is INamedTypeSymbol { Arity: 0, Name: "DateOnly", ContainingType: null } &&
            WpfCompiledBinding.IsTemporalColumn(type);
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

    private sealed record QueryPath(ITypeSymbol Type, string Read, bool Lifted);

    // The compiled column binder checks the authored path independently (including setters
    // and navigation spans). Build a getter for the same path without creating WPF bindings
    // for every row just to evaluate the filter.
    private static QueryPath? ReadQueryPath(INamedTypeSymbol row, string path)
    {
        ITypeSymbol current = row;
        var read = "row";
        var lifted = false;
        foreach (var part in path.Split('.'))
        {
            if (!SyntaxFacts.IsValidIdentifier(part) || part.StartsWith("@", StringComparison.Ordinal) ||
                WpfExpressionPaths.UnwrapNullable(current) is not INamedTypeSymbol receiver ||
                TypeMemberFinder.FindProperty(receiver, part) is not { CanBeReferencedByName: true } property ||
                !WpfCompiledBinding.IsSupportedPathProperty(property, allowSetterOnly: false) ||
                property.Type.TypeKind == TypeKind.Dynamic)
                return null;
            var optional = read != "row" && (current.IsReferenceType ||
                current.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T);
            lifted |= optional;
            read += (optional ? "?." : ".") + CodeGenUtilities.EscapeIdentifier(part);
            current = property.Type;
        }
        return new QueryPath(current, read, lifted);
    }

    private bool CanSearchLookup(XamlObjectNode column, XamlPropertyAssignment lookup, BindingContext context)
    {
        context = context.WithXmlNamespaces(column.XmlNamespaces);
        if (context.DataType is null || !WpfCompiledBinding.IsDirectMarker(lookup.Value, context) ||
            !parser.TryParseMarkupExtension(lookup.Value.Trim(), out var markup) ||
            column.PropertyAssignments.FirstOrDefault(a => a is { XmlNamespace.Length: 0, PropertyName: "DisplayMemberPath" }) is not { } display)
            return false;
        var path = markup.Arguments.FirstOrDefault(a => !a.IsNamed || a.Name == "Path").Value;
        return !string.IsNullOrWhiteSpace(path) &&
            ReadQueryPath(context.DataType, XamlQuotedValueSemantics.TrimAndUnquote(path).Trim()) is { } source &&
            WpfNativeItemsSourceType.GetItemType(source.Type, context.Compilation) is { } item &&
            ReadQueryPath(item, display.Value)?.Type.SpecialType == SpecialType.System_String;
    }

    private void OfferColumnQueryCompletion(ColumnQuery probe, List<ColumnQuery> columns,
        List<XamlPropertyAssignment> options, INamedTypeSymbol row, BindingContext context)
    {
        var query = context.NativePathQuery!;
        bool Available(string name) => name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) &&
            !probe.Column.PropertyAssignments.Any(p => p.XmlNamespace.Length == 0 && p.PropertyName == name);
        var bind = probe.Bind.Value.Trim();
        // CompactColumns already offers direct string filters on 3.4.
        var nested = bind.Contains('.');
        if ((!nested || query.SupportsGrid37) && ReadQueryPath(row, bind) is { } member)
        {
            var hasRange = probe.Column.PropertyAssignments.Any(a => a is { XmlNamespace.Length: 0, PropertyName: "FilterMin" or "FilterMax" });
            bool HasLookupOrFilter() => probe.Column.PropertyAssignments.Any(a => a is { XmlNamespace.Length: 0, PropertyName: "Lookup" or "Filter" });
            if (query.SupportsGrid38 && !hasRange && Available("FilterHeader") && SupportsHeaderFilter(member.Type) &&
                !HasHeaderTemplate(probe.Column) && !HasLookupOrFilter())
                query.Members!.Add("FilterHeader");
            if (query.SupportsGrid35 && !hasRange && Available("Filter") && IsFilterableScalar(member.Type) && !UsesFilterHeader(probe.Column))
                query.Members!.Add("Filter");
            if (query.SupportsGrid39 && SupportsRangeFilter(member.Type) && !UsesFilterHeader(probe.Column) && !HasLookupOrFilter())
            {
                if (Available("FilterMin")) query.Members!.Add("FilterMin");
                if (Available("FilterMax")) query.Members!.Add("FilterMax");
            }
            if (query.SupportsGrid37 && Available("Searchable") && !options.Any(a => a.PropertyName == "Items.SearchMembers"))
            {
                var lookup = probe.Column.PropertyAssignments.FirstOrDefault(a => a is { PropertyName: "Lookup", XmlNamespace.Length: 0 });
                var keyed = lookup is not null && probe.Column.PropertyAssignments.Any(a => a is { PropertyName: "SelectedValuePath", XmlNamespace.Length: 0 });
                if (keyed ? CanSearchLookup(probe.Column, lookup!, context) : member.Type.SpecialType == SpecialType.System_String)
                    query.Members!.Add("Searchable");
            }
        }
        if (Available("Sort") && !options.Any(a => a.PropertyName == "Items.SortBy"))
        {
            var path = ColumnSortPath(probe.Column, bind);
            if (!HasOtherSort(columns, probe, path) &&
                (ColumnSortType(row, path, context.Compilation) is not { } type || AcceptsSort(type)))
                query.Members!.Add("Sort");
        }
    }

    private static bool UsesFilterHeader(XamlObjectNode column) =>
        column.PropertyAssignments.Any(a => a is { XmlNamespace.Length: 0, PropertyName: "FilterHeader" } &&
            bool.TryParse(a.Value, out var enabled) && enabled);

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

    // Completion can occur before or after the existing declaration of the same sort key.
    private static bool HasOtherSort(List<ColumnQuery> columns, ColumnQuery probe, string path) =>
        columns.Any(other => !ReferenceEquals(other, probe) && other.Option.PropertyName == "Sort" &&
            ColumnSortPath(other.Column, other.Bind.Value.Trim()) == path);

    private static ITypeSymbol? ColumnSortType(INamedTypeSymbol row, string path, Compilation compilation)
    {
        ITypeSymbol? current = row;
        foreach (var part in path.Split('.'))
        {
            if (current is null) return null;
            var unwrapped = WpfExpressionPaths.UnwrapNullable(current);
            if (unwrapped is IArrayTypeSymbol && part == "Length")
                current = compilation.GetSpecialType(SpecialType.System_Int32);
            else if (unwrapped is INamedTypeSymbol type)
                current = TypeMemberFinder.FindProperty(type, part)?.Type;
            else
                return null;
        }
        return current;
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
        List<WpfNativeSearchMember> members, List<WpfNativeColumnFilter> filters,
        List<ColumnFilterHeader> pendingHeaders, XElement grid)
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
                var sortType = ColumnSortType(row, path, context.Compilation);
                if (sortType is not null && !AcceptsSort(sortType))
                    return Error(option, $"cannot order '{path}' of type {sortType.Name}. Use a comparable property or a lookup display path.");
                if (sort.Any(s => s.Name == path))
                    return Error(option, "can sort by a row path only once.");
                var direction = option.Value.Trim();
                if (context.NativePathQuery is { ProbeMember: { } marker, Members: not null } query &&
                    direction == marker)
                {
                    if (!HasOtherSort(columns, column, path))
                        OfferColumnValues(query, "Asc", "Ascending", "Desc", "Descending");
                    continue;
                }
                var descending = direction.Equals("Descending", StringComparison.OrdinalIgnoreCase) ||
                                 direction.Equals("desc", StringComparison.OrdinalIgnoreCase);
                if (!descending && !direction.Equals("Ascending", StringComparison.OrdinalIgnoreCase) &&
                    !direction.Equals("asc", StringComparison.OrdinalIgnoreCase))
                    return Error(option, "requires Ascending or Descending.");
                // The column binder validates this path (including nested properties).
                sort.Add((path, descending));
                continue;
            }

            var lookup =
                column.Column.PropertyAssignments.FirstOrDefault(a => a.PropertyName == "Lookup" && a.XmlNamespace.Length == 0);
            var isKeyLookup = lookup is not null &&
                column.Column.PropertyAssignments.Any(a => a.PropertyName == "SelectedValuePath" && a.XmlNamespace.Length == 0);
            if (context.NativePathQuery is { SupportsGrid37: false, ProbeMember: not null } &&
                (path.Contains('.') || isKeyLookup && option.PropertyName == "Searchable"))
                continue;
            var member = ReadQueryPath(row, path);
            var header = option.PropertyName is "DataGrid.FilterHeaders" or "FilterHeader";
            if (option.PropertyName is "FilterMin" or "FilterMax")
            {
                if (context.NativePathQuery is { SupportsGrid39: false }) continue;
                if (lookup is not null || UsesFilterHeader(column.Column) ||
                    column.Column.PropertyAssignments.Any(a => a is { XmlNamespace.Length: 0, PropertyName: "Filter" }))
                    return Error(option, "cannot be combined with Lookup, Filter or FilterHeader=True on the same column.");
                if (member is null || !SupportsRangeFilter(member.Type))
                    return Error(option, "requires a readable numeric or DateOnly row property or dotted path.");
            }
            if (header)
            {
                if (!bool.TryParse(option.Value, out _)) return Error(option, "requires a literal True or False.");
                if (HasHeaderTemplate(column.Column)) return Error(option, "cannot be combined with HeaderTemplate.");
                if (lookup is not null || column.Column.PropertyAssignments.Any(a => a is { XmlNamespace.Length: 0, PropertyName: "Filter" }))
                    return Error(option, "cannot be combined with Lookup or a bound Filter on the same column.");
                if (member is null || !SupportsHeaderFilter(member.Type))
                {
                    if (option.PropertyName == "DataGrid.FilterHeaders") continue;
                    return Error(option, "requires a readable text, enum or Boolean row property or dotted path.");
                }
            }
            if (option.PropertyName == "Searchable")
            {
                if (!bool.TryParse(option.Value, out _)) return Error(option, "requires True or False.");
                if (options.Any(a => a.PropertyName == "Items.SearchMembers"))
                    return Error(option, "cannot be combined with SearchMembers on its grid.");
                if (!options.Any(a => a.PropertyName == "Items.Search"))
                    return Error(option, "requires Search on its grid.");
                if (members.Any(m => m.Member == path)) return Error(option, "can include a row property only once.");
                if (isKeyLookup)
                {
                    if (member is null || !WpfCompiledBinding.IsDirectMarker(lookup!.Value, context.WithXmlNamespaces(column.Column.XmlNamespaces)) ||
                        !column.Column.PropertyAssignments.Any(a => a is { XmlNamespace.Length: 0, PropertyName: "DisplayMemberPath" }))
                        return Error(option, "requires a bound Lookup with a string DisplayMemberPath to search a stored key by label.");
                    var id = nextLookupId++;
                    (lookupSearchIds ??= new()).Add((lookup.Line, lookup.Column), id);
                    // Display indexes boxed keys. Preserve its equality for custom IDs whose
                    // IEquatable<T> differs from object.Equals, and avoid boxing scalar keys.
                    var type = "object";
                    if (IsFilterableScalar(member.Type))
                    {
                        type = member.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                        if (member.Lifted && member.Type.IsValueType && member.Type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
                            type += "?";
                    }
                    members.Add(new(path, member.Read, id, "__WXSG_Lookup_" + WpfNativeBindingCompiler.Identity(context.Document), type));
                }
                else
                {
                    if (member?.Type.SpecialType != SpecialType.System_String)
                        return Error(option, "requires Bind to name a readable string property or dotted path on the row.");
                    members.Add(new(path, member.Read));
                }
                continue;
            }

            if (member is null || !IsFilterableScalar(member.Type))
                return Error(option, "requires Bind to name a readable string, enum, Boolean, or scalar property or dotted path on the row.");
            if (context.NativePathQuery is { SupportsGrid35: false, ProbeMember: not null } &&
                (isKeyLookup || member.Type.SpecialType != SpecialType.System_String))
                continue;

            WpfNativeColumnFilterKind kind;
            ITypeSymbol expectedType;
            string valueType;
            bool rowIsNullable;
            if (member.Type.SpecialType == SpecialType.System_String)
            {
                kind = isKeyLookup ? WpfNativeColumnFilterKind.StringExact : WpfNativeColumnFilterKind.StringContains;
                expectedType = member.Type;
                valueType = "string";
                rowIsNullable = false;
            }
            else
            {
                kind = option.PropertyName switch
                {
                    "FilterMin" => WpfNativeColumnFilterKind.ValueMinimum,
                    "FilterMax" => WpfNativeColumnFilterKind.ValueMaximum,
                    _ => WpfNativeColumnFilterKind.ValueExact
                };
                expectedType = WpfExpressionPaths.UnwrapNullable(member.Type);
                valueType = expectedType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                rowIsNullable = member.Lifted || member.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
            }

            // A header outlives neither column recycling nor a template change. Its value
            // belongs to the same grid as the bound filters and follows the same query.
            if (header)
            {
                var columnElement = attributes[(column.Bind.Line, column.Bind.Column)].Single().Parent!;
                var owner = "__WXSG_Controls_" + WpfNativeBindingCompiler.Identity(context.Document);
                var slot = (columnFilterHeaders?.Count ?? 0) + pendingHeaders.Count;
                pendingHeaders.Add(new ColumnFilterHeader(columnElement,
                    XName.Get(owner + ".HeaderEditor", "clr-namespace:" + context.Document.ClassNamespace),
                    slot, kind == WpfNativeColumnFilterKind.StringContains));
                filters.Add(new WpfNativeColumnFilter(path, member.Read, kind, valueType, rowIsNullable, slot));
                continue;
            }

            // DataGridColumn is outside the tree. Put each typed filter on the grid,
            // retaining the original attribute location for diagnostics and navigation.
            var property = "__WXSG_Controls_" + WpfNativeBindingCompiler.Identity(context.Document)
                + "." + WpfNativeControlBehaviorEmitter.ColumnFilterName(filters.Count, kind);
            var target = new XAttribute(XName.Get(property, "clr-namespace:" + context.Document.ClassNamespace), "");
            try
            {
                if (!BindSearch(option, host, context.WithXmlNamespaces(column.Column.XmlNamespaces), bindings, target, expectedType))
                {
                    // Completion can still resolve a later column while this filter is incomplete.
                    if (context.NativePathQuery is { ProbeMember: not null, Members: not null }) continue;
                    return false;
                }
            }
            catch (WpfPendingBindingValidationException pending) when (
                ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
            {
                pendingValidation ??= pending;
                continue;
            }
            if (!IsDesignerPreview) grid.Add(target);
            filters.Add(new WpfNativeColumnFilter(path, member.Read, kind, valueType, rowIsNullable));
        }
        if (pendingValidation is not null) throw pendingValidation;
        return true;

        bool Error(XamlPropertyAssignment option, string reason)
        {
            ReportColumnOption(context, option, reason);
            return false;
        }
    }
}
