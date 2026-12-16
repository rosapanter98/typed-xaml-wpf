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
using XamlToCSharpGenerator.WPF.Binding;

namespace XamlToCSharpGenerator.WPF.Native;

internal sealed record WpfNativeCollectionPlan(int Id, string RowType, IReadOnlyList<string> SearchMembers,
    string? Filter, string? SortBy, bool Descending, string? GroupBy);

internal sealed partial class WpfNativeMarkupRewriter
{
    private List<WpfNativeCollectionPlan>? collectionPlans;

    internal static bool IsCollectionQuery(string name) =>
        name is "Items.Search" or "Items.SearchMembers" or "Items.Filter" or "Items.SortBy" or "Items.GroupBy";

    // Keep inference, column checking and template checking on the authored ItemsSource.
    // Redirect its binding to the private view only after WPF has proved the row type.
    internal void RewriteCollectionQuery(XamlObjectNode node, List<XamlPropertyAssignment> options,
        INamedTypeSymbol? host, BindingContext context, ImmutableArray<ResolvedPropertyAssignment>.Builder bindings,
        INamedTypeSymbol? row, ITypeSymbol? collection)
    {
        var list = host?.Name is "ListBox" or "ListView" &&
            WpfKnownTypeResolver.TryResolve("System.Windows.Controls", host.Name, context.Compilation, out var listType) &&
            SymbolEqualityComparer.Default.Equals(host, listType);
        if (host is null || !context.Document.IsClassBacked || !context.CompiledBindingsAllowed ||
            !list && !WpfDataGridRowType.IsStockGrid(host, context))
        {
            Fail(options[0], "requires a stock ListBox, ListView or DataGrid in a class-backed view.");
            return;
        }

        var search = options.FirstOrDefault(a => a.PropertyName == "Items.Search");
        if (search is not null && !BindSearch(search, host, context, bindings)) return;

        var source = node.PropertyAssignments.FirstOrDefault(a => a is { PropertyName: "ItemsSource", XmlNamespace.Length: 0 });
        if (source is null || !WpfCompiledBinding.IsDirectMarker(source.Value, context) ||
            row is null || collection is null || WpfBindingPathValidator.IsRuntimeShaped(row) ||
            collection.AllInterfaces.Any(i => i.ToDisplayString() is "System.ComponentModel.IBindingList" or
                "System.ComponentModel.IListSource"))
        {
            Fail(options[0], "requires ItemsSource bound with tx:Bind to a typed collection of CLR rows. Use the original collection instead of a view or binding list.");
            return;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var members = new List<string>();
        string? filter = null, sort = null, group = null;
        bool descending = false;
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
                    var offset = 0;
                    foreach (var part in option.Value.Split(','))
                    {
                        var name = part.Trim();
                        if (!Member(option, name, offset + part.Length - part.TrimStart().Length)) return;
                        if (members.Contains(name))
                        {
                            Fail(option, "contains the same property twice: " + name + ".");
                            return;
                        }
                        members.Add(name);
                        offset += part.Length + 1;
                    }
                    break;
                case "Items.SortBy":
                    var terms = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    descending = terms.Length == 2 && terms[1].Equals("desc", StringComparison.OrdinalIgnoreCase);
                    if (terms.Length is 0 or > 2 ||
                        terms.Length == 2 && !descending && !terms[1].Equals("asc", StringComparison.OrdinalIgnoreCase))
                    {
                        Fail(option, "expects one property and optional asc or desc.");
                        return;
                    }
                    sort = terms[0];
                    if (!Member(option, sort, option.Value.Length - option.Value.TrimStart().Length)) return;
                    break;
                case "Items.Filter":
                case "Items.GroupBy":
                    if (!Member(option, value, option.Value.Length - option.Value.TrimStart().Length)) return;
                    if (option.PropertyName == "Items.Filter") filter = value;
                    else group = value;
                    break;
            }
        }
        if ((search is null) != (members.Count == 0))
        {
            Fail(search ?? options.First(a => a.PropertyName == "Items.SearchMembers"),
                "requires both Search and SearchMembers on the same control.");
            return;
        }

        if (IsDesignerPreview)
        {
            foreach (var option in options)
                attributes[(option.Line, option.Column)].Single().Remove();
            return;
        }

        collectionPlans ??= new();
        var id = collectionPlans.Count;
        collectionPlans.Add(new WpfNativeCollectionPlan(id, row.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            members, filter, sort, descending, group));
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

        bool Member(XamlPropertyAssignment option, string name, int start)
        {
            bool Eligible(IPropertySymbol? property) =>
                property is { IsStatic: false, IsIndexer: false, CanBeReferencedByName: true,
                    GetMethod.DeclaredAccessibility: Accessibility.Public, Type.IsRefLikeType: false } &&
                property.Type.TypeKind is not (TypeKind.Dynamic or TypeKind.Pointer or TypeKind.FunctionPointer) &&
                (option.PropertyName switch
                {
                    "Items.SearchMembers" => property.Type.SpecialType == SpecialType.System_String,
                    "Items.Filter" => property.Type.SpecialType == SpecialType.System_Boolean,
                    _ => true
                });

            if (context.NativePathQuery is { ProbeMember: { } probe, Members: { } results } query && name == probe)
            {
                foreach (var type in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(row))
                foreach (var property in type.GetMembers().OfType<IPropertySymbol>())
                    if (property.Name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) &&
                        !members.Contains(property.Name) && Eligible(TypeMemberFinder.FindProperty(row, property.Name)))
                        results.Add(property.Name);
                return false;
            }
            var symbol = SyntaxFacts.IsValidIdentifier(name) && !name.StartsWith("@", StringComparison.Ordinal)
                ? TypeMemberFinder.FindProperty(row, name) : null;
            var span = new TextSpan(start, name.Length);
            if (!Eligible(symbol))
            {
                var kind = option.PropertyName switch
                {
                    "Items.SearchMembers" => "string ",
                    "Items.Filter" => "Boolean ",
                    _ => ""
                };
                var error = new DiagnosticInfo("TX0218", $"tx:{option.PropertyName} expects a readable {kind}property on {row.Name}. Check '{name}'.",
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
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings)
    {
        if (WpfCompiledBinding.IsDirectMarker(search.Value, context) &&
            parser.TryParseMarkupExtension(search.Value.Trim(), out var markup) &&
            markup.NamedArguments.Keys.All(k => k is "Path" or "Mode"))
        {
            WpfCompiledBinding.BoundValueType? source = null;
            WpfCompiledBinding.BindControlTarget(markup, search, host, "Search", context,
                out var expression, out var bindingKind, result => source = result);
            if (source?.Type.SpecialType == SpecialType.System_String)
            {
                if (!IsDesignerPreview)
                    bindings.Add(new ResolvedPropertyAssignment("Search", expression, null, null, search.Line, search.Column,
                        ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
                        FrameworkPayload: new ResolvedFrameworkPropertyPayload("WPF", null, null, BindingKind: bindingKind)));
                return true;
            }
        }
        Report(context, search.Line, search.Column, "tx:Items.Search requires tx:Bind to a string property on the view model.");
        return false;
    }
}
