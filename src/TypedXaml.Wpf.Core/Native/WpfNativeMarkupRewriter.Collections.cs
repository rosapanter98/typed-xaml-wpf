using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;

namespace TypedXaml.Wpf.Core.Native;

internal enum WpfNativeColumnFilterKind
{
    StringContains,
    StringExact,
    ValueExact,
    ValueMinimum,
    ValueMaximum
}

internal sealed record WpfNativeColumnFilter(string Member, string Read, WpfNativeColumnFilterKind Kind,
    string ValueType, bool RowIsNullable, int HeaderSlot = -1);

internal sealed record WpfNativeSearchMember(string Member, string Read, int LookupId = -1,
    string? LookupType = null, string? KeyType = null);

internal sealed record WpfNativeCollectionPlan(int Id, string RowType, IReadOnlyList<WpfNativeSearchMember> SearchMembers,
    IReadOnlyList<WpfNativeColumnFilter> ColumnFilters,
    string? Filter, IReadOnlyList<(string Name, bool Descending)> SortBy, IReadOnlyList<string> GroupBy,
    bool LiveSorting, bool LiveGrouping, bool LiveFiltering, bool DeferFilterRefresh, int FilterHeaderDelay,
    bool Find = false);

internal sealed partial class WpfNativeMarkupRewriter
{
    private List<WpfNativeCollectionPlan>? collectionPlans;

    internal static bool IsCollectionQuery(string name) =>
        name is "Items.Search" or "Items.SearchMembers" or "Items.Filter" or "Items.SortBy" or "Items.GroupBy"
            or "Items.LiveSorting" or "Items.LiveGrouping" or "Items.LiveFiltering"
            or "DataGrid.SearchMode"
            or "DataGrid.FilterHeaders" or "DataGrid.FilterHeaderDelay" or "DataGrid.DeferFilterRefresh";

    // Keep inference, column checking and template checking on the authored ItemsSource.
    // Redirect its binding to the private view only after WPF has proved the row type.
    internal void RewriteCollectionQuery(XamlObjectNode node, List<XamlPropertyAssignment> options,
        List<ColumnQuery>? columns, INamedTypeSymbol? host, BindingContext context,
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings, INamedTypeSymbol? row, ITypeSymbol? collection)
    {
        var probeMarker = context.NativePathQuery is { ProbeMember: { } marker, Members: not null } ? marker : null;
        ColumnQuery? completionProbe = null;
        if (probeMarker is not null && columns is not null)
        {
            for (var i = columns.Count - 1; i >= 0; i--)
            {
                if (columns[i].Option.PropertyName == probeMarker)
                {
                    completionProbe = columns[i];
                    columns.RemoveAt(i);
                }
            }
        }

        var list = host?.Name is "ListBox" or "ListView" &&
            WpfKnownTypeResolver.TryResolve("System.Windows.Controls", host.Name, context.Compilation, out var listType) &&
            SymbolEqualityComparer.Default.Equals(host, listType);
        var source = node.PropertyAssignments.FirstOrDefault(a => a is { PropertyName: "ItemsSource", XmlNamespace.Length: 0 });
        var hasValidHost = host is not null && context.Document.IsClassBacked && context.CompiledBindingsAllowed &&
            (list || WpfDataGridRowType.IsStockGrid(host, context));
        var hasValidSource = source is not null && WpfCompiledBinding.IsDirectMarker(source.Value, context) &&
            row is not null && collection is not null && !WpfBindingPathValidator.IsRuntimeShaped(row) &&
            !collection.AllInterfaces.Any(i => i.ToDisplayString() is "System.ComponentModel.IBindingList" or
                "System.ComponentModel.IListSource");

        var pagedRows = WpfNativePaging.IsPagedRows(collection);
        if (completionProbe is not null)
        {
            if (!pagedRows && hasValidHost && !list && hasValidSource)
                OfferColumnQueryCompletion(completionProbe, columns!, options, row!, context);
            if (options.Count == 0 && (columns is null || columns.Count == 0))
                return;
        }

        if (pagedRows)
        {
            var local = options.FirstOrDefault(option => option.PropertyName is not
                ("Items.LiveSorting" or "Items.LiveGrouping" or "Items.LiveFiltering" or "DataGrid.FilterHeaders" or
                 "DataGrid.DeferFilterRefresh") || !WpfNativePaging.Disabled(option)) ?? columns?.FirstOrDefault()?.Option;
            if (local is not null)
            {
                WpfNativePaging.Report(context, local, "Use provider-side queries. For a DataGrid, use ui:Paging.Search or ui:Paging.Find and ui:Paging.Enabled for sorting.");
                return;
            }
        }
        var first = options.FirstOrDefault() ?? columns![0].Option;
        if (!hasValidHost)
        {
            Fail(first, "requires a stock ListBox, ListView or DataGrid in a class-backed view.");
            return;
        }

        var search = options.FirstOrDefault(a => a.PropertyName == "Items.Search");
        if (search is not null && !BindSearch(search, host!, context, bindings)) return;

        if (!hasValidSource)
        {
            Fail(first, "requires ItemsSource bound with tx:Bind to a typed collection of CLR rows. Use the original collection instead of a view or binding list.");
            return;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var members = new List<WpfNativeSearchMember>();
        string? filter = null;
        var sort = new List<(string Name, bool Descending)>();
        var group = new List<string>();
        var live = new HashSet<string>(StringComparer.Ordinal);
        var headerDelay = 0;
        var find = false;
        foreach (var option in options)
        {
            if (option.Condition is not null || !names.Add(option.PropertyName))
            {
                Fail(option, "requires one unconditional declaration.");
                return;
            }

            var value = option.Value.Trim();
            switch (option.PropertyName)
            {
                case "Items.SearchMembers":
                case "Items.SortBy":
                case "Items.GroupBy":
                    var offset = 0;
                    var used = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var part in option.Value.Split(','))
                    {
                        var name = part.Trim();
                        var descending = false;
                        if (option.PropertyName == "Items.SortBy")
                        {
                            var terms = name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                            descending = terms.Length == 2 && terms[1].Equals("desc", StringComparison.OrdinalIgnoreCase);
                            if (terms.Length is 0 or > 2 ||
                                terms.Length == 2 && !descending && !terms[1].Equals("asc", StringComparison.OrdinalIgnoreCase))
                            {
                                Fail(option, "expects comma-separated properties, each optionally followed by asc or desc.");
                                return;
                            }
                            name = terms[0];
                        }
                        if (!Member(option, name, offset + part.Length - part.TrimStart().Length, used)) return;
                        if (!used.Add(name))
                        {
                            Fail(option, "contains the same property twice: " + name + ".");
                            return;
                        }
                        if (option.PropertyName == "Items.SortBy") sort.Add((name, descending));
                        else if (option.PropertyName == "Items.GroupBy") group.Add(name);
                        else members.Add(new(name, "row." + CodeGenUtilities.EscapeIdentifier(name)));
                        offset += part.Length + 1;
                    }
                    break;
                case "Items.Filter":
                    if (!Member(option, value, option.Value.Length - option.Value.TrimStart().Length)) return;
                    filter = value;
                    break;
                case "DataGrid.SearchMode":
                    if (list)
                    {
                        Fail(option, "requires a stock DataGrid.");
                        return;
                    }
                    if (search is null)
                    {
                        Fail(option, "requires Search on the same DataGrid.");
                        return;
                    }
                    if (context.NativePathQuery is { SupportsGrid39: true, ProbeMember: { } probe, Members: { } results } modeQuery &&
                        value == probe)
                    {
                        if ("Filter".StartsWith(modeQuery.Prefix, StringComparison.OrdinalIgnoreCase)) results.Add("Filter");
                        if ("Find".StartsWith(modeQuery.Prefix, StringComparison.OrdinalIgnoreCase)) results.Add("Find");
                        break;
                    }
                    find = value.Equals("Find", StringComparison.OrdinalIgnoreCase);
                    if (!find && !value.Equals("Filter", StringComparison.OrdinalIgnoreCase))
                    {
                        Fail(option, "requires a literal Filter or Find.");
                        return;
                    }
                    break;
                case "DataGrid.FilterHeaders":
                case "DataGrid.FilterHeaderDelay":
                case "DataGrid.DeferFilterRefresh":
                    if (list)
                    {
                        Fail(option, "requires a stock DataGrid.");
                        return;
                    }
                    if (option.PropertyName != "DataGrid.FilterHeaderDelay") goto case "Items.LiveFiltering";
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out headerDelay))
                    {
                        Fail(option, "requires a literal whole number of milliseconds from 0 to 2147483647.");
                        return;
                    }
                    if (headerDelay > 0) live.Add(option.PropertyName);
                    break;
                case "Items.LiveSorting":
                case "Items.LiveGrouping":
                case "Items.LiveFiltering":
                    if (!bool.TryParse(value, out var enabled))
                    {
                        Fail(option, "requires a literal True or False.");
                        return;
                    }
                    if (enabled) live.Add(option.PropertyName);
                    break;
            }
        }
        var grid = attributes[(source!.Line, source.Column)].Single().Parent!;
        var filters = new List<WpfNativeColumnFilter>();
        var pendingHeaders = new List<ColumnFilterHeader>();
        if (columns is not null && !AddColumnQueries(columns, options, host!, row!, context, bindings, sort, members, filters, pendingHeaders, grid))
            return;
        var hasHeader = pendingHeaders.Count != 0;
        if (context.NativePathQuery is { FilterHeaderDelayGrid: { } probeGrid, Members: { } delayMembers } &&
            ReferenceEquals(grid, probeGrid) && pendingHeaders.Any(header => header.Text))
            delayMembers.Add("FilterHeaderDelay");

        if ((search is null) != (members.Count == 0))
        {
            Fail(search ?? options.First(a => a.PropertyName == "Items.SearchMembers"),
                "requires Search and either SearchMembers or Searchable columns on the same control.");
            return;
        }

        foreach (var flag in live)
        {
            var missing = flag switch
            {
                "Items.LiveSorting" when sort.Count == 0 => "SortBy",
                "Items.LiveGrouping" when group.Count == 0 => "GroupBy",
                "Items.LiveFiltering" when filter is null && filters.Count == 0 && find => "a row or column filter in Find mode",
                "Items.LiveFiltering" when filter is null && search is null && filters.Count == 0 => "Filter or Search",
                "DataGrid.FilterHeaders" when !hasHeader => "a compact text, enum or Boolean column without Lookup or a bound Filter",
                "DataGrid.FilterHeaderDelay" when !pendingHeaders.Any(header => header.Text) => "a generated text filter header",
                "DataGrid.DeferFilterRefresh" when find && filters.Count == 0 => "a bound column filter or a filter header in Find mode",
                "DataGrid.DeferFilterRefresh" when search is null && filters.Count == 0 => "Search, a bound column Filter or a filter header",
                _ => null
            };
            if (missing is null) continue;
            Fail(options.First(a => a.PropertyName == flag), "requires " + missing + " on the same control.");
            return;
        }

        if (IsDesignerPreview || sort.Count == 0 && group.Count == 0 && filter is null && search is null && filters.Count == 0)
        {
            foreach (var option in options)
                attributes[(option.Line, option.Column)].Single().Remove();
            return;
        }

        collectionPlans ??= new();
        var id = collectionPlans.Count;
        collectionPlans.Add(new WpfNativeCollectionPlan(id, row!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            members, filters, filter, sort, group, live.Contains("Items.LiveSorting"), live.Contains("Items.LiveGrouping"),
            live.Contains("Items.LiveFiltering"), names.Contains("DataGrid.DeferFilterRefresh")
                ? live.Contains("DataGrid.DeferFilterRefresh") : hasHeader, headerDelay, find));
        if (hasHeader)
        {
            columnFilterHeaders ??= new();
            foreach (var header in pendingHeaders)
                columnFilterHeaders.Add(header.Column, header.Text && headerDelay > 0 ? header with { Delayed = true } : header);
        }
        behaviorOwner ??= "__WXSG_Controls_" + WpfNativeBindingCompiler.Identity(context.Document);
        behaviors |= WpfControlBehavior.CollectionQuery;

        XName Property(string name) => XName.Get(behaviorOwner + "." + name, "clr-namespace:" + context.Document.ClassNamespace);
        QueuePropertyAttribute(source, context, Property("QuerySource"));
        bool planWritten = false;
        foreach (var option in options)
        {
            if (option == search)
            {
                QueuePropertyAttribute(option, context, Property("Search"));
                continue;
            }
            // Reuse a literal's source location for the plan selector. No extra XML
            // namespace or generated attribute is needed on unmodified controls.
            var attribute = attributes[(option.Line, option.Column)].Single();
            if (planWritten) attribute.Remove();
            else
            {
                attribute.Value = id.ToString(CultureInfo.InvariantCulture);
                QueuePropertyAttribute(option, context, Property("QueryPlan"));
                planWritten = true;
            }
        }

        if (!planWritten)
            grid.Add(new XAttribute(Property("QueryPlan"), id.ToString(CultureInfo.InvariantCulture)));

        bool Member(XamlPropertyAssignment option, string name, int start, HashSet<string>? used = null)
        {
            bool Eligible(IPropertySymbol? property) =>
                property is { IsStatic: false, IsIndexer: false, CanBeReferencedByName: true,
                    GetMethod.DeclaredAccessibility: Accessibility.Public, Type.IsRefLikeType: false } &&
                property.Type.TypeKind is not (TypeKind.Dynamic or TypeKind.Pointer or TypeKind.FunctionPointer) &&
                (option.PropertyName switch
                {
                    "Items.SearchMembers" => property.Type.SpecialType == SpecialType.System_String,
                    "Items.Filter" => property.Type.SpecialType == SpecialType.System_Boolean,
                    "Items.SortBy" => list || AcceptsSort(property.Type) || !HasBoundLookup(node, host!, context, property.Name),
                    _ => true
                });

            if (context.NativePathQuery is { ProbeMember: { } probe, Members: { } results } query && name == probe)
            {
                foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(row!))
                foreach (var property in type.GetMembers().OfType<IPropertySymbol>())
                    if (property.Name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) &&
                        used?.Contains(property.Name) != true && Eligible(TypeMemberFinder.FindProperty(row!, property.Name)))
                        results.Add(property.Name);
                return false;
            }
            var symbol = SyntaxFacts.IsValidIdentifier(name) && !name.StartsWith("@", StringComparison.Ordinal)
                ? TypeMemberFinder.FindProperty(row!, name) : null;
            var span = new TextSpan(start, name.Length);
            if (!Eligible(symbol))
            {
                var kind = option.PropertyName switch
                {
                    "Items.SearchMembers" => "string ",
                    "Items.Filter" => "Boolean ",
                    "Items.SortBy" when symbol is not null && !list && !AcceptsSort(symbol.Type) => "comparable ",
                    _ => ""
                };
                var error = new DiagnosticInfo("TX0218", $"tx:{option.PropertyName} expects a readable {kind}property on {row!.Name}. Check '{name}'.",
                    context.Document.FilePath, option.Line, option.Column, true);
                context.Diagnostics.Add(error);
                if (span.Length > 0) context.RecordAttributeValueSpan?.Invoke(error, option, span);
                return false;
            }
            context.NativePathQuery?.RecordExpressionProperty?.Invoke(option, span, symbol!);
            return true;
        }

        void Fail(XamlPropertyAssignment option, string reason) =>
            Report(context, option.Line, option.Column, "tx:" + option.PropertyName + " " + reason);
    }

    private bool BindSearch(XamlPropertyAssignment search, INamedTypeSymbol host, BindingContext context,
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings, XAttribute? columnTarget = null,
        ITypeSymbol? expectedType = null)
    {
        WpfCompiledBinding.BoundValueType? source = null;
        if (WpfCompiledBinding.IsDirectMarker(search.Value, context) &&
            parser.TryParseMarkupExtension(search.Value.Trim(), out var markup) &&
            markup.NamedArguments.Keys.All(k => k is "Path" or "Mode"))
        {
            var diagnosticsBefore = context.Diagnostics.Count;
            // Suggest only properties the same query can bind. Roslyn resolves
            // source-defined enums in the validation snapshot for each path.
            bool AcceptsSource(WpfCompiledBinding.BoundValueType value) =>
                AcceptsFilterSourceType(value, expectedType, context.Compilation);
            WpfCompiledBinding.BindControlTarget(markup, search, host, "Search", context,
                out var expression, out var bindingKind, result => source = result, acceptsLeaf: AcceptsSource);
            if (source is { } bound && AcceptsSource(bound))
            {
                if (!IsDesignerPreview)
                {
                    var binding = new ResolvedPropertyAssignment("Search", expression, null, null, search.Line, search.Column,
                        ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
                        FrameworkPayload: new ResolvedFrameworkPropertyPayload("WPF", null, null, BindingKind: bindingKind));
                    if (columnTarget is not null) (columnTargets ??= new()).Add(binding, columnTarget);
                    bindings.Add(binding);
                }
                return true;
            }
            if (source is null && context.Diagnostics.Count > diagnosticsBefore)
                return false;
        }
        if (columnTarget is null)
            Report(context, search.Line, search.Column, "tx:Items.Search requires tx:Bind to a string property on the view model.");
        else
        {
            var expected = expectedType is null || expectedType.SpecialType == SpecialType.System_String
                ? "string"
                : $"{expectedType.ToDisplayString()} or {expectedType.ToDisplayString()}?";
            var actual = source is { } supplied ? $" The bound property has type '{supplied.Type.ToDisplayString()}'." : "";
            ReportColumnOption(context, search, $"requires tx:Bind to a view model property of type {expected}.{actual}");
        }
        return false;
    }

    private static bool AcceptsFilterSourceType(WpfCompiledBinding.BoundValueType source, ITypeSymbol? expectedType,
        Compilation compilation)
    {
        if (expectedType is null || expectedType.SpecialType == SpecialType.System_String)
            return source.Type.SpecialType == SpecialType.System_String;
        if (!WpfValidationTargetTypes.TryMap(WpfExpressionPaths.UnwrapNullable(source.Type), source.Compilation,
                compilation, out var mapped))
            return false;
        return SymbolEqualityComparer.Default.Equals(mapped, expectedType);
    }
}
