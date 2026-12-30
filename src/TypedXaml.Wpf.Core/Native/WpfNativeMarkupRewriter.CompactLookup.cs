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
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    private sealed record LookupColumn(XName Name, XAttribute Choices, int Id, string? ReadKey, string? ReadLabel,
        string? SortPath, string? RenameProperty = null);
    private Dictionary<XElement, LookupColumn>? lookupColumns;
    // A grid's query is lowered before its child columns. Reserve the same identity for
    // each searched lookup so the runtime does not depend on display index or header text.
    private Dictionary<(int Line, int Column), int>? lookupSearchIds;
    private int nextLookupId;
    private string? formatConverterName;

    private string EnsureFormatConverter(BindingContext context)
    {
        if (formatConverterName is null)
        {
            var id = WpfNativeBindingCompiler.Identity(context.Document);
            formatConverterName = "__WXSG_Format_" + id;
            if (lookupColumns is null)
            {
                var name = XName.Get("__WXSG_Lookup_" + id, "clr-namespace:" + context.Document.ClassNamespace);
                lookupColumns = new()
                {
                    [root] = new LookupColumn(name, new XAttribute("ChoicesBinding", ""), -1, null, null, null)
                };
            }
        }
        var qualified = string.IsNullOrEmpty(context.Document.ClassNamespace)
            ? formatConverterName
            : string.Join(".", context.Document.ClassNamespace.Split('.').Select(CodeGenUtilities.EscapeIdentifier)) + "." + formatConverterName;
        return CodeGenUtilities.QualifyType(qualified);
    }

    private bool TryPrepareLookupColumn(XamlObjectNode column, XElement element, ITypeSymbol rowValue,
        BindingContext context, ImmutableArray<ResolvedPropertyAssignment>.Builder bindings, Action<string> fail)
    {
        context = context.WithXmlNamespaces(column.XmlNamespaces);
        XamlPropertyAssignment? Option(string name) =>
            column.PropertyAssignments.FirstOrDefault(p => p.XmlNamespace.Length == 0 && p.PropertyName == name);
        var lookup = Option("Lookup")!;
        var display = Option("DisplayMemberPath");
        var key = Option("SelectedValuePath");
        if (lookup.Condition is not null || !parser.TryParseMarkupExtension(lookup.Value.Trim(), out var markup))
            return InvalidSource();

        INamedTypeSymbol? item;
        string? expression = null;
        var sourceSpan = new TextSpan(0, lookup.Value.Length);
        if (WpfMarkupExtensionSemantics.Classify(markup.Name, context) == XamlMarkupExtensionKind.StaticResource)
        {
            if (markup.Arguments.Length != 1 || markup.Arguments[0] is { IsNamed: true, Name: not "ResourceKey" } ||
                string.IsNullOrWhiteSpace(markup.Arguments[0].Value)) return InvalidSource();
            var resource = XamlQuotedValueSemantics.TrimAndUnquote(markup.Arguments[0].Value);
            item = TypedResources?.FindLookupItemType(column, resource, lookup);
        }
        else
        {
            if (!WpfCompiledBinding.IsDirectMarker(lookup.Value, context) ||
                markup.Arguments.Length is < 1 or > 2)
                return InvalidSource();
            var pathArg = markup.Arguments.FirstOrDefault(a => !a.IsNamed || a.Name == "Path");
            if (string.IsNullOrWhiteSpace(pathArg.Value) ||
                markup.Arguments.Length == 2 && !markup.Arguments.Any(a => a is { IsNamed: true, Name: "Mode", Value: "OneWay" }))
                return InvalidSource();
            if (context.DataType is null || !context.CompiledBindingsAllowed)
                return Error(lookup, "requires a typed DataContext on the grid. Declare x:DataType on the view or template.");
            var argument = pathArg;
            var path = XamlQuotedValueSemantics.TrimAndUnquote(argument.Value).Trim();
            var start = argument.IsNamed
                ? lookup.Value.IndexOf('=', lookup.Value.IndexOf("Path", StringComparison.Ordinal)) + 1
                : lookup.Value.IndexOf(markup.Name, StringComparison.Ordinal) + markup.Name.Length;
            var offset = lookup.Value.IndexOf(path, start, StringComparison.Ordinal);
            if (offset < 0 || !path.Split('.').All(IsMember)) return InvalidSource();
            sourceSpan = new TextSpan(offset, path.Length);
            // Bind belongs to the row. Lookup belongs to the grid's enclosing view model.
            if (!WpfCompiledBinding.TryBindColumn(lookup, path, sourceSpan, context, WpfCompiledBinding.ColumnEdit.None,
                    out var collection, out expression)) return false;
            if (WpfNativePaging.IsPagedRows(collection))
            {
                WpfNativePaging.Report(context, lookup, "Bind Lookup to a local collection so resolving a choice cannot fetch every page.");
                return false;
            }
            item = WpfNativeItemsSourceType.GetItemType(collection, context.Compilation);
            if (item is null)
                return Error(lookup, "requires a collection with a known item type, such as ObservableCollection<Department>.", sourceSpan);
        }

        ITypeSymbol? displayType = null;
        string? readLabel = null;
        if (display is not null && !ReadPath(display, out displayType, out readLabel)) return false;
        var lookupId = -1;
        if (lookupSearchIds != null && lookupSearchIds.TryGetValue((lookup.Line, lookup.Column), out var searchId))
        {
            if (displayType?.SpecialType != SpecialType.System_String)
                return Error(Option("Searchable")!, "requires DisplayMemberPath to name a string property on the lookup item.");
            lookupId = searchId;
        }
        ITypeSymbol? selected = item;
        string? readKey = null;
        if (key is not null && !ReadPath(key, out selected, out readKey)) return false;
        if (selected is not null)
        {
            var conversion = context.Compilation.ClassifyCommonConversion(
                WpfExpressionPaths.UnwrapNullable(selected), WpfExpressionPaths.UnwrapNullable(rowValue));
            if (!conversion.IsImplicit || conversion.IsNumeric || conversion.IsUserDefined)
                return Error(key ?? lookup, $"supplies '{selected.ToDisplayString()}' but Bind expects '{rowValue.ToDisplayString()}'.",
                    key is null ? sourceSpan : new TextSpan(key.Value.LastIndexOf('.') + 1, key.Value.Split('.').Last().Length));
        }
        var sortPath = ColumnSortPath(column, Option("Bind")!.Value.Trim());
        var sortType = key is null && displayType is not null ? displayType : rowValue;
        if (key is null && displayType is not null && !AcceptsSort(displayType) && Option("Sort") is { } sort)
            return Error(sort, $"cannot order '{sortPath}'. Use a comparable display property.");
        if (expression is null)
        {
            if (AcceptsSort(sortType)) element.SetAttributeValue("SortMemberPath", sortPath);
            else element.SetAttributeValue("CanUserSort", "False");
            return true;
        }

        var choices = new XAttribute("ChoicesBinding", "");
        var name = XName.Get("__WXSG_Lookup_" + WpfNativeBindingCompiler.Identity(context.Document),
            "clr-namespace:" + context.Document.ClassNamespace);
        // A direct string rename cannot change the subscriptions. Nested paths, item keys,
        // mutable keys and implicit ToString labels still require the full choice walk.
        var renameProperty = item is { IsReferenceType: true } && key is not null && display is not null &&
            IsMember(key.Value) && IsMember(display.Value) && key.Value != display.Value &&
            selected is not null && IsFilterableScalar(selected) && displayType?.SpecialType == SpecialType.System_String
            ? display.Value : null;
        lookupColumns ??= new();
        lookupColumns.Add(element, new LookupColumn(name, choices, lookupId >= 0 ? lookupId : nextLookupId++, readKey, readLabel,
            AcceptsSort(sortType) ? sortPath : null, renameProperty));
        if (!IsDesignerPreview) RegisterColumn(lookup, expression, choices, bindings);
        return true;

        static bool IsMember(string segment) =>
            SyntaxFacts.IsValidIdentifier(segment) && !segment.StartsWith("@", StringComparison.Ordinal);

        bool ReadPath(XamlPropertyAssignment option, out ITypeSymbol? result, out string? accessor)
        {
            result = item;
            accessor = null;
            if (option.Condition is not null || !option.Value.Split('.').All(IsMember))
                return Error(option, "requires a literal property path on the lookup item.");
            if (item is null) return true;
            var read = "value";
            var lifted = false;
            var start = 0;
            foreach (var member in option.Value.Split('.'))
            {
                var receiver = WpfExpressionPaths.UnwrapNullable(result!) as INamedTypeSymbol;
                var span = new TextSpan(start, member.Length);
                bool Eligible(IPropertySymbol? property) => property is { CanBeReferencedByName: true } &&
                    WpfCompiledBinding.IsSupportedPathProperty(property, allowSetterOnly: false) &&
                    WpfCompiledBinding.HasUnambiguousPropertyIdentity(receiver!, property);
                if (receiver is not null && context.NativePathQuery is { ProbeMember: { } probe, Members: { } members } query &&
                    member == probe)
                {
                    foreach (var t in TypeMemberFinder.EnumerateInstanceMemberLookupTypes(receiver))
                    foreach (var candidate in t.GetMembers().OfType<IPropertySymbol>())
                        if (candidate.Name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) &&
                            Eligible(TypeMemberFinder.FindProperty(receiver, candidate.Name))) members.Add(candidate.Name);
                    return false;
                }
                var property = TypeMemberFinder.FindProperty(receiver, member);
                if (!Eligible(property))
                    return Error(option, $"requires a public readable property. Check '{member}' on '{result!.ToDisplayString()}'.", span);
                context.NativePathQuery?.RecordExpressionProperty?.Invoke(option, span, property!);
                if (expression is not null)
                {
                    lifted |= start != 0 && (result!.IsReferenceType ||
                        result.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T);
                    read = "Watch(" + read + ", \"" + member + "\")" + (lifted ? "?.@" : ".@") + member;
                }
                result = property!.Type;
                start += member.Length + 1;
            }
            if (expression is not null)
                accessor = "item is " + WpfExpressionPaths.UnwrapNullable(item).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) +
                    " value ? (object)" + read + " : null";
            return true;
        }

        bool InvalidSource() => Error(lookup, "requires {tx:Bind Departments} or {StaticResource Departments}.");

        bool Error(XamlPropertyAssignment option, string message, TextSpan? span = null)
        {
            if (option.Value.Length == 0) fail(option.PropertyName + " " + message);
            else
            {
                var diagnostic = new DiagnosticInfo("TX0218", "Column " + option.PropertyName + " " + message,
                    context.Document.FilePath, option.Line, option.Column, true);
                context.Diagnostics.Add(diagnostic);
                context.RecordAttributeValueSpan?.Invoke(diagnostic, option, span ?? new TextSpan(0, option.Value.Length));
            }
            return false;
        }
    }

    private void ApplyLookupColumn(XElement column, XAttribute lookup, XAttribute target)
    {
        lookup.Remove();
        if (lookupColumns is null || !lookupColumns.TryGetValue(column, out var plan))
            column.SetAttributeValue("ItemsSource", lookup.Value);
        else if (IsDesignerPreview)
        {
            // The designer snapshot must load without the generated column or a disconnected ItemsSource.
            column.Name = XName.Get("DataGridTextColumn", WpfXmlNamespaces.Presentation);
            column.Attribute("DisplayMemberPath")?.Remove();
            column.Attribute("SelectedValuePath")?.Remove();
            column.SetAttributeValue("Binding", target.Value);
            return;
        }
        else
        {
            column.Name = plan.Name;
            if (plan.SortPath is null) column.SetAttributeValue("CanUserSort", "False");
            else column.SetAttributeValue("SortMemberPath", plan.SortPath);
            if (plan.ReadKey is not null || plan.ReadLabel is not null)
                column.SetAttributeValue("LookupId", plan.Id.ToString(CultureInfo.InvariantCulture));
            column.Add(plan.Choices);
        }
        column.Add(target);
    }
}
