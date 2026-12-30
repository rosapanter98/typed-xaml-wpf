using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using ColumnEdit = TypedXaml.Wpf.Core.Binding.WpfCompiledBinding.ColumnEdit;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Emission;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    private List<(XElement Column, XAttribute Source, XAttribute Binding, bool IsReadOnly,
        bool Check, bool ThreeState, bool Direct, bool SetAutoGenerate, bool IsCompiledClipboard, bool IsExpression)>? compactColumns;

    // Only offer a snapshot for a DataGrid whose columns actually passed the compact binder.
    internal bool HasPreviewColumnsAt(int line) => compactColumns?.Any(item =>
        (item.Direct ? item.Column.Parent : item.Column.Parent?.Parent) is System.Xml.IXmlLineInfo grid &&
        grid.LineNumber == line) == true;

    internal bool IsCompactColumn(XamlObjectNode node, BindingContext context) =>
        node.XmlTypeName == "Column" && (WpfXmlNamespaces.IsTypedXaml(node.XmlNamespace) ||
            ImplicitProperties is not null && WpfNativeImplicitProperties.CanUseColumn(node, node.XmlNamespace, context));

    private static void ReportColumnOption(BindingContext context, XamlPropertyAssignment option, string reason)
    {
        var diagnostic = new DiagnosticInfo("TX0218", $"Column {option.PropertyName} {reason}",
            context.Document.FilePath, option.Line, option.Column, true);
        context.Diagnostics.Add(diagnostic);
        if (option.Value.Length > 0)
            context.RecordAttributeValueSpan?.Invoke(diagnostic, option, new TextSpan(0, option.Value.Length));
    }

    private static void OfferColumnValues(WpfNativePathQuery query, params string[] values)
    {
        foreach (var value in values)
            if (value.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase))
                query.Members!.Add(value);
    }

    internal void QueueCompactColumn(XamlObjectNode grid, INamedTypeSymbol? gridType, XamlObjectNode column,
        XamlPropertyElement? container, INamedTypeSymbol? rowType, BindingContext context,
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings, bool pagedRows)
    {
        if (!context.Document.IsClassBacked || !WpfDataGridRowType.IsStockGrid(gridType, context) ||
            container is not null && !WpfDataGridRowType.IsColumnsProperty(container, grid.XmlNamespace, gridType, context))
        {
            Fail("belongs directly in a stock DataGrid or its DataGrid.Columns collection.");
            return;
        }
        if (rowType is null)
        {
            Fail("requires an inferable ItemsSource or tx:DataGrid.RowType.");
            return;
        }
        bool Member(string name, string ns, string member) =>
            WpfDataGridRowType.IsGridMember(name, ns, grid.XmlNamespace, gridType, member, context);
        if (grid.PropertyAssignments.Any(p => IsColumnList(p.XmlNamespace, p.PropertyName) ||
                Member(p.PropertyName, p.XmlNamespace, "Columns")) ||
            container is null && (grid.ChildObjects.Any(child => !IsCompactColumn(child, context)) ||
                grid.PropertyElements.Any(p => WpfDataGridRowType.IsColumnsProperty(p, grid.XmlNamespace, gridType, context))))
        {
            Fail("cannot mix direct columns with items, another collection or tx:DataGrid.Columns.");
            return;
        }
        var auto = grid.PropertyAssignments.FirstOrDefault(p => Member(p.PropertyName, p.XmlNamespace, "AutoGenerateColumns"));
        if (auto is not null && (!bool.TryParse(auto.Value, out var enabled) || enabled) ||
            grid.PropertyElements.Any(p => Member(p.PropertyName, p.XmlNamespace, "AutoGenerateColumns")))
        {
            Fail("requires AutoGenerateColumns to be omitted or False.");
            return;
        }
        bool Has(string name) => column.PropertyAssignments.Any(p => p.XmlNamespace.Length == 0 && p.PropertyName == name);
        var lookup = Has("Lookup");
        var editor = Has("Editor");
        var readOnly = column.PropertyAssignments.FirstOrDefault(p => p.PropertyName == "IsReadOnly" && p.XmlNamespace.Length == 0);
        var editable = column.PropertyAssignments.FirstOrDefault(p => p.PropertyName == "Editable" && p.XmlNamespace.Length == 0);
        if (readOnly is not null && editable is not null)
        {
            Fail("cannot combine Editable and IsReadOnly.");
            return;
        }
        var isReadOnly = !lookup && !editor;
        var flag = editable ?? readOnly;
        if (flag is not null)
        {
            if (flag.Condition is not null || !bool.TryParse(flag.Value, out var value))
            {
                ReportColumnOption(context, flag, "requires a literal True or False.");
                return;
            }
            isReadOnly = editable is null ? value : !value;
        }
        if (pagedRows && !isReadOnly)
        {
            WpfNativePaging.Report(context, flag ?? column.PropertyAssignments.First(p =>
                p.XmlNamespace.Length == 0 && p.PropertyName is "Lookup" or "Editor"),
                "Use a read-only column and edit the selected record outside the grid.");
            return;
        }
        if (pagedRows && column.PropertyAssignments.FirstOrDefault(p =>
                p is { XmlNamespace.Length: 0, PropertyName: "Summary" }) is { } summary)
        {
            WpfNativePaging.Report(context, summary, "Request the aggregate from the provider instead of scanning every page.");
            return;
        }
        if (pagedRows && column.PropertyAssignments.FirstOrDefault(p =>
                p is { XmlNamespace.Length: 0, PropertyName: "SortMemberPath" }) is { } sortPath)
            WpfNativePaging.ValidateSortPath(sortPath, rowType, context);
        string? formatProbe = null;
        if (context.NativePathQuery is { ProbeMember: { } marker, Members: { } members } query &&
            column.PropertyAssignments.Any(p => p.PropertyName == marker && p.XmlNamespace.Length == 0))
        {
            if ("AutoHeader".StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase) &&
                !column.PropertyAssignments.Any(p => p.PropertyName is "Header" or "AutoHeader"))
                members.Add("AutoHeader");
            void Offer(string name)
            {
                if (!Has(name) && name.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase))
                    members.Add(name);
            }
            var hasRange = Has("FilterMin") || Has("FilterMax");
            if (!pagedRows && !HasHeaderTemplate(column) && (query.SupportsGrid37 ||
                !column.PropertyAssignments.Any(p => p is { XmlNamespace.Length: 0, PropertyName: "Bind" } &&
                    TryExtractColumnExpression(p, context.WithXmlNamespaces(column.XmlNamespaces), out _))))
                Offer("Summary");
            // Column queries require a private view of the original typed source.
            // Only direct string members participate in the text predicates.
            if (!pagedRows && grid.PropertyAssignments.Any(p => p is { XmlNamespace.Length: 0, PropertyName: "ItemsSource" } &&
                    WpfCompiledBinding.IsDirectMarker(p.Value, context)))
            {
                var pathOption = column.PropertyAssignments.FirstOrDefault(p => p is { XmlNamespace.Length: 0, PropertyName: "Bind" });
                var member = pathOption is null ? null : TypeMemberFinder.FindProperty(rowType, pathOption.Value.Trim());
                if (member?.Type.SpecialType == SpecialType.System_String && !(lookup && Has("SelectedValuePath")))
                {
                    if (!grid.PropertyAssignments.Any(p => p.PropertyName is "Items.SearchMembers" or "SearchMembers"))
                        Offer("Searchable");
                    if (!hasRange && !UsesFilterHeader(column)) Offer("Filter");
                }
            }
            if (lookup)
            {
                Offer("DisplayMemberPath");
                Offer("SelectedValuePath");
            }
            if (lookup || editor) return;
            if (Has("Format"))
            {
                if (pagedRows || flag is not null || !"Editable".StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase)) return;
            }
            else
            {
                if (!pagedRows)
                {
                    if (flag is null) Offer("Editable");
                    if (!hasRange && !UsesFilterHeader(column)) Offer("Lookup");
                    if (flag is null || !isReadOnly) Offer("Editor");
                }
                if (!"Format".StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase)) return;
            }
            formatProbe = marker;
        }
        if (!TryParseColumnSummary(column, context, out var summaryKind, out var summaryAssignment))
            return;
        var bind = column.PropertyAssignments.FirstOrDefault(p => p.PropertyName == "Bind" && p.XmlNamespace.Length == 0);
        if (bind is null || bind.Condition is not null ||
            !attributes.TryGetValue((bind.Line, bind.Column), out var matches) || matches.Length != 1 ||
            matches[0].Parent is not { } element || PreservesXmlSpace(element) ||
            element.Elements().Any() || !string.IsNullOrWhiteSpace(element.Value) ||
            element.Attributes().Any(a => !a.IsNamespaceDeclaration &&
                (a.Name.NamespaceName.Length != 0 || a.Name.LocalName != formatProbe &&
                 a.Name.LocalName is not ("Bind" or "Header" or "AutoHeader" or "Format" or "Width" or "MinWidth" or "MaxWidth" or "Editable" or "IsReadOnly" or
                    "Lookup" or "DisplayMemberPath" or "SelectedValuePath" or "Editor" or "Filter" or "FilterMin" or "FilterMax" or
                    "ClipboardContentBinding" or "Summary" or "SortMemberPath"))))
        {
            Fail("needs Bind and accepts Header, AutoHeader, Format, Width, MinWidth, MaxWidth, Editable, IsReadOnly, Lookup, DisplayMemberPath, SelectedValuePath, Editor, Sort, SortMemberPath, Searchable, Filter, FilterMin, FilterMax, FilterHeader, ClipboardContentBinding and Summary.");
            return;
        }
        if (element.Attribute("AutoHeader") is { } autoHeader &&
            (!bool.TryParse(autoHeader.Value, out var splitHeader) || splitHeader && element.Attribute("Header") is not null))
        {
            Fail("requires AutoHeader=True or False. Omit Header when AutoHeader is enabled.");
            return;
        }
        if (editor && (lookup || isReadOnly))
        {
            Fail("Editor requires an editable column without Lookup.");
            return;
        }
        var formatOption = column.PropertyAssignments.FirstOrDefault(p => p.PropertyName == "Format" && p.XmlNamespace.Length == 0);
        if ((lookup || editor) && formatOption is not null)
        {
            ReportColumnOption(context, formatOption, "cannot be combined with Lookup or Editor.");
            return;
        }
        if (editor)
        {
            var value = element.Attribute("Editor")!.Value.Trim();
            if (!parser.TryParseMarkupExtension(value, out var markup) ||
                WpfMarkupExtensionSemantics.Classify(markup.Name, context) != XamlMarkupExtensionKind.StaticResource ||
                markup.Arguments.Length != 1 || markup.Arguments[0] is { IsNamed: true, Name: not "ResourceKey" } ||
                string.IsNullOrWhiteSpace(markup.Arguments[0].Value))
            {
                Fail("Editor requires a StaticResource referencing a DataTemplate for the edited row.");
                return;
            }
        }
        if (!lookup && (Has("DisplayMemberPath") || Has("SelectedValuePath")))
        {
            Fail("DisplayMemberPath and SelectedValuePath require Lookup.");
            return;
        }

        var format = element.Attribute("Format")?.Value;
        if (format is not null && (string.IsNullOrWhiteSpace(format) || format.IndexOfAny(['{', '}']) >= 0))
        {
            ReportColumnOption(context, formatOption!, "requires a literal .NET format such as N2 or yyyy-MM-dd without braces.");
            return;
        }
        var path = bind.Value.Trim();
        var span = new TextSpan(bind.Value.Length - bind.Value.TrimStart().Length, path.Length);
        var columnContext = context.WithXmlNamespaces(column.XmlNamespaces);
        if (isReadOnly && !lookup && !editor && TryExtractColumnExpression(bind, columnContext, out var exprAssignment))
        {
            var offerSummary = context.NativePathQuery is { ProbeMember: { } summaryMarker, Members: not null } &&
                summaryAssignment?.Value.Trim() == summaryMarker;
            if (offerSummary && !context.NativePathQuery!.SupportsGrid37) return;
            try
            {
                var rowContext = columnContext.WithDataType(rowType);
                var savedDiagnostics = context.Diagnostics.Count;
                WpfCompiledBinding.BoundValueType? capturedType = null;
                var bound = WpfExpressionBinding.TryBind(
                    exprAssignment,
                    context.Compilation.GetSpecialType(SpecialType.System_Object),
                    rowContext,
                    out var expression,
                    captureBoxedResult: result => capturedType = result);
                if (!bound || context.Diagnostics.Count > savedDiagnostics)
                    return;
                if (formatProbe is not null)
                {
                    if (format is null && capturedType is { } resolved)
                    {
                        var mapped = ReferenceEquals(resolved.Compilation, context.Compilation)
                            ? resolved.Type
                            : WpfValidationTargetTypes.TryMap(resolved.Type, resolved.Compilation, context.Compilation, out var mappedType)
                                ? mappedType
                                : resolved.Type;
                        if (IsDirectColumnFormattable(WpfExpressionPaths.UnwrapNullable(mapped)))
                            context.NativePathQuery!.Members!.Add("Format");
                    }
                    return;
                }
                ColumnExpression? plan = null;
                if (offerSummary || summaryKind is not (null or ColumnSummaryKind.Count) ||
                    DirectBindings && !IsDesignerPreview)
                    TryPlanColumnExpression(bind, exprAssignment, rowType, rowContext, out plan);
                if (offerSummary)
                {
                    if (plan is { CanSummarize: true }) OfferSummaryValues(context.NativePathQuery!, plan.ResultType);
                    else OfferColumnValues(context.NativePathQuery!, "Count");
                    return;
                }
                if (summaryKind is { } resolvedSummary &&
                    !TryPrepareExpressionSummary(element, rowType, plan, resolvedSummary, summaryAssignment!, format, context))
                    return;
                if (!TryBindCompactColumnClipboard(column, element, rowType, context, bindings, Fail, out _, out var isCompiledClipboard))
                    return;
                if (format is not null && !IsDesignerPreview)
                    expression = ApplyExpressionColumnFormat(expression, format);
                if (plan is not null)
                    TryPrepareDirectExpressionColumn(element, bind, rowType, format, rowContext, plan);
                var target = new XAttribute("Binding", "");
                RegisterExpressionColumn(bind, expression, target, bindings);
                (compactColumns ??= new()).Add((element, matches[0], target, true,
                    false, false, container is null, auto is null, isCompiledClipboard, true));
            }
            catch (WpfPendingBindingValidationException pending) when (
                ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
            {
                // The batched compiler replays this view once all paths have been discovered.
            }
            return;
        }
        static bool IsMember(string member) =>
            SyntaxFacts.IsValidIdentifier(member) && !member.StartsWith("@", StringComparison.Ordinal);
        if (!path.Split('.').All(IsMember))
        {
            if (isReadOnly) Fail("requires a simple or dotted property path in Bind.");
            else
            {
                var diagnostic = WpfCompiledBinding.Report(context, bind.Line, bind.Column,
                    "Editable columns require a simple or dotted property path in Bind.");
                context.RecordAttributeValueSpan?.Invoke(diagnostic, bind, span);
            }
            return;
        }
        try
        {
            // Suggest Editable on a formatted property only when it has a usable setter.
            var edit = formatProbe is not null && format is not null ? ColumnEdit.Standard :
                isReadOnly ? ColumnEdit.None : lookup ? ColumnEdit.Lookup :
                editor ? ColumnEdit.Template : ColumnEdit.Standard;
            var authoredPath = path;
            path = WpfNativePaging.ColumnPath(path, pagedRows, rowType, context);
            var bound = WpfCompiledBinding.TryBindColumn(bind, path, span, context.WithDataType(rowType),
                edit, out var type, out var expression, format, implicitPagedValue: path != authoredPath);
            if (context.NativePathQuery is { ProbeMember: { } summaryMarker, Members: not null } summaryQuery &&
                summaryAssignment?.Value.Trim() == summaryMarker)
            {
                OfferSummaryValues(summaryQuery, bound ? type : null);
                return;
            }
            if (!bound) return;
            if (lookup && !TryPrepareLookupColumn(column, element, type, context, bindings, Fail)) return;
            var value = WpfExpressionPaths.UnwrapNullable(type);
            var check = value.SpecialType == SpecialType.System_Boolean;
            var nullable = check && type.SpecialType != SpecialType.System_Boolean;
            var temporal = WpfCompiledBinding.IsTemporalColumn(value);
            var numeric = WpfCompiledBinding.IsNumericColumn(value);
            if (formatProbe is not null)
            {
                var canEditFormatted = temporal || (numeric && context.NativePathQuery!.SupportsGrid35);
                if (format is not null)
                {
                    if (canEditFormatted) context.NativePathQuery!.Members!.Add("Editable");
                }
                else if (!check && (isReadOnly || canEditFormatted)) context.NativePathQuery!.Members!.Add("Format");
                return;
            }
            if (check && format is not null)
            {
                ReportColumnOption(context, formatOption!, "cannot be used with a Boolean checkbox column.");
                return;
            }
            if (!isReadOnly && !temporal && !numeric && format is not null)
            {
                ReportColumnOption(context, formatOption!, $"requires a read-only text column or an editable number, date or time. Remove Format to edit '{path}' ({type.ToDisplayString()}).");
                return;
            }
            if (summaryKind is { } resolvedSummary &&
                !TryPrepareColumnSummary(element, rowType, path, type, resolvedSummary, summaryAssignment!, format, context))
                return;
            if (!TryBindCompactColumnClipboard(column, element, rowType, context, bindings, Fail, out var clipboard, out var isCompiledClipboard))
                return;
            if (format is not null && clipboard is null && !IsDesignerPreview &&
                expression.EndsWith(" }", StringComparison.Ordinal))
            {
                var converter = EnsureFormatConverter(context);
                var formatLiteral = CodeGenUtilities.EscapeStringLiteral("{0:" + format + "}");
                expression = expression.Substring(0, expression.Length - 2) +
                    ", Converter = " + converter + ".Instance, ConverterParameter = " + formatLiteral + " }";
            }
            var nonFlagsEnum = value.TypeKind == TypeKind.Enum &&
                !value.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute");
            var automatic = edit == ColumnEdit.Standard && !IsDesignerPreview &&
                (temporal || nonFlagsEnum || numeric && format is not null);
            if (automatic) PrepareColumnEditor(element, type, context);
            else if (!lookup && !editor && !check && !IsDesignerPreview)
                TryPrepareDirectColumn(element, bind, rowType, path, type, format, context);
            var targetName = editor ? "Text" : automatic && nonFlagsEnum ? "SelectedItemBinding" :
                !lookup ? "Binding" : Has("SelectedValuePath") ? "SelectedValueBinding" : "SelectedItemBinding";
            var writes = edit is ColumnEdit.Lookup or ColumnEdit.Standard;
            if (writes && !IsDesignerPreview && path.IndexOf('.') >= 0)
                GuardNestedEdit(element, container is null ? element.Parent! : element.Parent!.Parent!, context);
            var target = new XAttribute(targetName, "{Binding " + path + ", Mode=" + (writes ? "TwoWay" : "OneWay") + "}");
            if (path != authoredPath && element.Attribute("SortMemberPath") is null)
                element.SetAttributeValue("SortMemberPath", path);
            RegisterColumn(bind, expression, target, bindings, editable: writes);
            (compactColumns ??= new()).Add((element, matches[0], target, isReadOnly,
                check && !lookup && !editor, nullable && !lookup && !editor, container is null, auto is null, isCompiledClipboard, false));
        }
        catch (WpfPendingBindingValidationException pending) when (
            ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
        {
            // The batched compiler replays this view once all paths have been discovered.
        }

        void Fail(string reason) => context.Diagnostics.Add(new DiagnosticInfo("TX0218", "Column " + reason,
            context.Document.FilePath, column.Line, column.Column, true));
    }

    private static bool TryExtractColumnExpression(XamlPropertyAssignment bind, BindingContext context,
        out XamlPropertyAssignment normalized)
    {
        normalized = bind;
        var raw = bind.Value.Trim();
        if (raw.Length < 3 || raw[0] != '{' || raw[raw.Length - 1] != '}' ||
            raw.StartsWith("{}", StringComparison.Ordinal))
            return false;

        if (WpfExpressionOptions.IsMarker(raw, context))
            return true;

        var inner = raw.Substring(1, raw.Length - 2).Trim();
        if (inner.StartsWith("=", StringComparison.Ordinal))
            return true;

        var space = inner.IndexOfAny([' ', '\t', '\r', '\n']);
        if (space <= 0) return false;
        var head = inner.Substring(0, space);
        var isBindHead = head == "Bind";
        if (!isBindHead &&
            XamlTokenSplitSemantics.TrySplitAtFirstSeparator(head, ':', out var prefix, out var local) &&
            local == "Bind" &&
            context.XmlNamespaces.TryGetValue(prefix, out var uri) &&
            WpfXmlNamespaces.IsTypedXaml(uri))
        {
            isBindHead = true;
        }
        if (!isBindHead) return false;

        var rest = inner.Substring(space).Trim();
        if (!rest.StartsWith("=", StringComparison.Ordinal)) return false;

        normalized = new XamlPropertyAssignment(
            bind.PropertyName,
            bind.XmlNamespace,
            "{= " + rest.Substring(1).Trim() + "}",
            bind.IsAttached,
            bind.Line,
            bind.Column,
            bind.Condition);
        return true;
    }

    private static string ApplyExpressionColumnFormat(string expression, string format)
    {
        const string prefix = "new global::System.Windows.Data.MultiBinding { ";
        const string bindingsMarker = "), Bindings = { ";
        if (!expression.StartsWith(prefix, StringComparison.Ordinal) ||
            expression.IndexOf("StringFormat = ", StringComparison.Ordinal) >= 0)
            return expression;
        var formatLiteral = CodeGenUtilities.EscapeStringLiteral("{0:" + format + "}");
        var updated = expression.Insert(prefix.Length, "StringFormat = " + formatLiteral + ", ");
        var markerIndex = updated.LastIndexOf(bindingsMarker, StringComparison.Ordinal);
        if (markerIndex >= 0 && updated.IndexOf("preserveResult:", StringComparison.Ordinal) < 0)
            updated = updated.Insert(markerIndex, ", preserveResult: true");
        return updated;
    }

    private void RegisterExpressionColumn(XamlPropertyAssignment list, string expression, XAttribute target,
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings)
    {
        var binding = new ResolvedPropertyAssignment("Binding", expression, null, null, list.Line, list.Column,
            ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
            FrameworkPayload: new ResolvedFrameworkPropertyPayload(FrameworkId: "WPF", PropertyOwnerTypeName: null,
                PropertyFieldName: null, BindingKind: "ReactiveExpression"));
        (columnTargets ??= new()).Add(binding, target);
        bindings.Add(binding);
    }

    private bool TryBindCompactColumnClipboard(XamlObjectNode column, XElement element, INamedTypeSymbol rowType,
        BindingContext context, ImmutableArray<ResolvedPropertyAssignment>.Builder bindings, Action<string> fail,
        out XamlPropertyAssignment? clipboard, out bool isCompiledClipboard)
    {
        clipboard = column.PropertyAssignments.FirstOrDefault(p =>
            p.PropertyName == "ClipboardContentBinding" && p.XmlNamespace.Length == 0);
        isCompiledClipboard = false;
        if (clipboard is null) return true;

        if (clipboard.Condition is not null)
        {
            ReportColumnOption(context, clipboard, "cannot be conditional.");
            return false;
        }
        var clipboardContext = context.WithXmlNamespaces(column.XmlNamespaces);
        if (WpfCompiledBinding.IsDirectMarker(clipboard.Value, clipboardContext))
        {
            isCompiledClipboard = true;
            var columnType = WpfKnownTypeResolver.TryResolve("System.Windows", "FrameworkElement",
                    context.Compilation, out var frameworkElement) && frameworkElement is not null
                ? frameworkElement.ContainingAssembly.GetTypeByMetadataName("System.Windows.Controls.DataGridColumn") ??
                  frameworkElement.ContainingAssembly.ResolveForwardedType("System.Windows.Controls.DataGridColumn")
                : null;
            if (columnType is null)
            {
                fail("ClipboardContentBinding requires System.Windows.Controls.DataGridColumn.");
                return false;
            }
            if (!WpfCompiledBinding.TryBindNativeColumn(clipboard, column, columnType,
                    clipboardContext.WithDataType(rowType), out var clipboardExpression, out _, out var clipboardKind))
                return false;
            if (!IsDesignerPreview)
            {
                if (context.NativeBindingArguments is { } nativeArgs &&
                    nativeArgs.TryGetValue((clipboard.Line, clipboard.Column), out var args))
                {
                    ImmutableArray<(string Name, string Value)>.Builder? updated = null;
                    for (var argIndex = 0; argIndex < args.Length; argIndex++)
                    {
                        var rewritten = Rewrite(args[argIndex].Value, clipboardContext, clipboard.Line, clipboard.Column);
                        if (!string.Equals(rewritten, args[argIndex].Value, StringComparison.Ordinal))
                        {
                            updated ??= args.ToBuilder();
                            updated[argIndex] = (args[argIndex].Name, rewritten);
                        }
                    }
                    if (updated is not null)
                        nativeArgs[(clipboard.Line, clipboard.Column)] = updated.MoveToImmutable();
                }
                if (element.Attribute("ClipboardContentBinding") is { } clipboardAttribute)
                    RegisterColumn(clipboard, clipboardExpression, clipboardAttribute, bindings,
                        editable: clipboardKind == WpfCompiledBinding.TwoWayBindingKind);
            }
        }
        else
        {
            var valueText = clipboard.Value.TrimStart();
            if (!valueText.StartsWith("{", StringComparison.Ordinal) ||
                valueText.StartsWith("{}", StringComparison.Ordinal) ||
                WpfExpressionOptions.ContainsMarker(clipboard.Value, clipboardContext))
            {
                ReportColumnOption(context, clipboard, "requires a binding. Use {tx:Bind Name} or {Binding Name} to copy a row property.");
                return false;
            }
            if (!IsDesignerPreview && element.Attribute("ClipboardContentBinding") is { } clipboardAttribute)
                clipboardAttribute.Value = Rewrite(clipboard.Value, clipboardContext, clipboard.Line, clipboard.Column);
        }
        return true;
    }

    // Split at word boundaries while keeping acronyms such as "URL" together.
    private static string SplitHeader(string member)
    {
        var text = new System.Text.StringBuilder(member.Length);
        for (int i = 0; i < member.Length; i++)
        {
            if (i > 0 && char.IsUpper(member[i]) &&
                (char.IsLower(member[i - 1]) || char.IsDigit(member[i - 1]) ||
                 char.IsUpper(member[i - 1]) && i + 1 < member.Length && char.IsLower(member[i + 1])))
                text.Append(' ');
            text.Append(member[i]);
        }
        return text.ToString();
    }

    // Keep the cell, selection border and editor hit area at full row height.
    // Only the generated single-line content needs vertical alignment.
    private static class ColumnAlignment
    {
        private static readonly XElement Text = Center("DataGridTextColumn", "TextBlock", "ElementStyle");
        private static readonly XElement Check = Center("DataGridCheckBoxColumn", "CheckBox", "ElementStyle");
        private static readonly XElement EditCheck = Center("DataGridCheckBoxColumn", "CheckBox", "EditingElementStyle");

        // Base each mode on WPF's own style so a display checkbox remains inert
        // while the editor is focusable and clickable. Leave the cell full-height.
        private static XElement Center(string column, string element, string property)
        {
            XNamespace wpf = WpfXmlNamespaces.Presentation;
            return new XElement(wpf + (column + "." + property),
                new XElement(wpf + "Style", new XAttribute("xmlns", wpf.NamespaceName),
                    new XAttribute(XNamespace.Xmlns + "x", WpfXmlNamespaces.Xaml),
                    new XAttribute("TargetType", element),
                    new XAttribute("BasedOn", "{x:Static " + column + ".Default" + property + "}"),
                    new XElement(wpf + "Setter", new XAttribute("Property", "VerticalAlignment"),
                        new XAttribute("Value", "Center"))));
        }

        internal static XElement Display(bool check) => new(check ? Check : Text);
        internal static XElement CheckEditor() => new(EditCheck);
    }

    private static void CenterChoiceContent(XElement column, string property)
    {
        XNamespace wpf = WpfXmlNamespaces.Presentation;
        var styleProperty = wpf + ("DataGridComboBoxColumn." + property);
        var style = column.Element(styleProperty)?.Element(wpf + "Style");
        if (style is null)
        {
            style = new XElement(wpf + "Style", new XAttribute("xmlns", wpf.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "x", WpfXmlNamespaces.Xaml),
                new XAttribute("TargetType", "ComboBox"),
                new XAttribute("BasedOn", "{x:Static DataGridComboBoxColumn.Default" + property + "}"));
            column.Add(new XElement(styleProperty, style));
        }
        style.Add(new XElement(wpf + "Setter", new XAttribute("Property", "VerticalContentAlignment"),
            new XAttribute("Value", "Center")));
    }

    // A single-line text editor needs horizontal scrolling, but neither scrollbar.
    // Set deferred scrolling explicitly so WPF skips binding a thumb-drag option with no thumb.
    // Keep WPF's TextBox, theme, focus and validation. Only simplify its scrolling host.
    private static class TextEditor
    {
        internal static readonly XElement Style = XElement.Parse("""
            <Style TargetType="TextBox" BasedOn="{x:Static DataGridTextColumn.DefaultEditingElementStyle}"
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Style.Resources>
                    <Style TargetType="ScrollViewer" BasedOn="{StaticResource {x:Type ScrollViewer}}">
                        <Style.Triggers>
                            <MultiTrigger>
                                <MultiTrigger.Conditions>
                                    <Condition Property="Name" Value="PART_ContentHost" />
                                    <Condition Property="HorizontalScrollBarVisibility" Value="Hidden" />
                                    <Condition Property="VerticalScrollBarVisibility" Value="Hidden" />
                                </MultiTrigger.Conditions>
                                <Setter Property="IsDeferredScrollingEnabled" Value="False" />
                                <Setter Property="Template">
                                    <Setter.Value>
                                        <ControlTemplate TargetType="ScrollViewer">
                                            <ScrollContentPresenter x:Name="PART_ScrollContentPresenter"
                                                CanContentScroll="{TemplateBinding CanContentScroll}"
                                                Margin="{TemplateBinding Padding}" />
                                        </ControlTemplate>
                                    </Setter.Value>
                                </Setter>
                            </MultiTrigger>
                        </Style.Triggers>
                    </Style>
                </Style.Resources>
                <Setter Property="VerticalContentAlignment" Value="Center"/>
            </Style>
            """);
    }

    private void ApplyCompactColumns()
    {
        if (compactColumns is null) return;
        XNamespace wpf = WpfXmlNamespaces.Presentation;
        var groups = new Dictionary<XElement, XElement>();
        foreach (var (column, source, target, isReadOnly, check, nullable, direct, setAutoGenerate, isCompiledClipboard, isExpression) in compactColumns)
        {
            var grid = direct ? column.Parent! : column.Parent!.Parent!;
            if (setAutoGenerate) grid.SetAttributeValue("AutoGenerateColumns", "False");
            var path = source.Value.Trim();
            source.Remove();
            var lookup = column.Attribute("Lookup");
            var editor = column.Attribute("Editor");
            column.Name = wpf + (lookup is not null ? "DataGridComboBoxColumn" : editor is not null ? "DataGridTemplateColumn" :
                check ? "DataGridCheckBoxColumn" : "DataGridTextColumn");
            var autoHeader = column.Attribute("AutoHeader");
            autoHeader?.Remove();
            if (!isExpression)
            {
                if (column.Attribute("Header") is null)
                {
                    var member = path.Substring(path.LastIndexOf('.') + 1);
                    column.SetAttributeValue("Header", bool.TryParse(autoHeader?.Value, out var split) && split
                        ? SplitHeader(member) : member);
                }
                if (column.Attribute("SortMemberPath") is null) column.SetAttributeValue("SortMemberPath", path);
            }
            column.Attribute("Editable")?.Remove();
            column.Attribute("Filter")?.Remove();
            column.Attribute("FilterMin")?.Remove();
            column.Attribute("FilterMax")?.Remove();
            if (column.Attribute("IsReadOnly") is null)
                column.SetAttributeValue("IsReadOnly", isReadOnly ? "True" : "False");
            var format = column.Attribute("Format");
            format?.Remove();
            if (IsDesignerPreview && isCompiledClipboard && column.Attribute("ClipboardContentBinding") is { } previewClipboard)
                previewClipboard.Remove();
            if (lookup is not null) ApplyLookupColumn(column, lookup, target);
            else if (editor is not null)
            {
                editor.Remove();
                column.SetAttributeValue("CellEditingTemplate", editor.Value);
                column.Add(new XElement(wpf + "DataGridTemplateColumn.CellTemplate",
                    new XElement(wpf + "DataTemplate", new XElement(wpf + "TextBlock",
                        new XAttribute("VerticalAlignment", "Center"), target))));
            }
            else if (IsDesignerPreview && isExpression)
            {
                // Expression bindings cannot evaluate against a design-time snapshot.
            }
            else if (IsDesignerPreview && format is not null)
            {
                // Keep custom literals (including commas and quotes) out of markup extension syntax.
                column.Add(new XElement(wpf + "DataGridTextColumn.Binding",
                    new XElement(wpf + "Binding", new XAttribute("Path", path), new XAttribute("Mode", "OneWay"),
                        new XAttribute("StringFormat", "{}{0:" + format.Value + "}"))));
            }
            else
            {
                column.Add(target);
                if (!ApplyDirectColumn(column) && !isReadOnly && !check && !IsDesignerPreview && !ApplyColumnEditor(column))
                    column.Add(new XElement(wpf + "DataGridTextColumn.EditingElementStyle", new XElement(TextEditor.Style)));
                else if (directColumns is not null && directColumns.ContainsKey(column) && !isReadOnly)
                    column.Add(new XElement(wpf + "DataGridTextColumn.EditingElementStyle", new XElement(TextEditor.Style)));
            }
            if (column.Name == wpf + "DataGridTextColumn" ||
                (directColumns is not null && directColumns.ContainsKey(column)) ||
                columnEditors is not null && columnEditors.TryGetValue(column, out var generated) && generated.Choices is null)
                column.Add(ColumnAlignment.Display(check: false));
            else if (column.Name == wpf + "DataGridCheckBoxColumn")
            {
                column.Add(ColumnAlignment.Display(check: true));
                if (!isReadOnly) column.Add(ColumnAlignment.CheckEditor());
            }
            else if (!check && editor is null)
            {
                // Resource lookups use the stock combo even in display mode.
                // Bound lookups and enums have their own lightweight display label.
                if (column.Name == wpf + "DataGridComboBoxColumn") CenterChoiceContent(column, "ElementStyle");
                if (!isReadOnly) CenterChoiceContent(column, "EditingElementStyle");
            }
            if (nullable) column.SetAttributeValue("IsThreeState", "True");
            ApplyColumnHeader(column, grid);
            if (!direct) continue;
            if (!groups.TryGetValue(grid, out var group))
            {
                groups.Add(grid, group = new XElement(wpf + "DataGrid.Columns"));
                column.AddBeforeSelf(group);
            }
            column.Remove();
            group.Add(column);
        }
    }
}
