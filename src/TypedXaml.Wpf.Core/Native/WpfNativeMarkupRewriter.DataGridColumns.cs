using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    // Several independent cell bindings originate at one authored attribute.
    // Keep each destination separate without fabricating source coordinates.
    private Dictionary<ResolvedPropertyAssignment, XAttribute>? columnTargets;
    private List<(XAttribute Source, XElement Columns, bool SetAutoGenerate)>? columnLists;

    internal static bool IsColumnList(string xmlNamespace, string name) =>
        name == "DataGrid.Columns" && WpfXmlNamespaces.IsTypedXaml(xmlNamespace);

    internal XAttribute BindingTarget(ResolvedPropertyAssignment binding, XAttribute original) =>
        columnTargets is not null && columnTargets.TryGetValue(binding, out var target) ? target : original;

    private void RegisterColumn(XamlPropertyAssignment list, string expression, XAttribute target,
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings, bool editable = false)
    {
        var binding = new ResolvedPropertyAssignment("Binding", expression, null, null, list.Line, list.Column,
            ValueKind: ResolvedValueKind.Binding, PreserveBindingValue: true,
            FrameworkPayload: new ResolvedFrameworkPropertyPayload(FrameworkId: "WPF", PropertyOwnerTypeName: null,
                PropertyFieldName: null, BindingKind: editable ? WpfCompiledBinding.TwoWayBindingKind : WpfCompiledBinding.BindingKind));
        (columnTargets ??= new()).Add(binding, target);
        bindings.Add(binding);
    }

    internal void ApplyColumnLists()
    {
        ApplyCompactColumns();
        ApplyGridValidation();
        if (columnLists is null) return;
        foreach (var (source, columns, setAutoGenerate) in columnLists)
        {
            var grid = source.Parent!;
            source.Remove();
            if (setAutoGenerate) grid.SetAttributeValue("AutoGenerateColumns", "False");
            grid.AddFirst(columns);
        }
    }

    internal void QueueColumnList(XamlObjectNode node, INamedTypeSymbol? gridType, XamlPropertyAssignment list,
        INamedTypeSymbol? rowType, BindingContext context, ImmutableArray<ResolvedPropertyAssignment>.Builder bindings, bool pagedRows)
    {
        if (list.Condition is not null || !context.Document.IsClassBacked ||
            !WpfDataGridRowType.IsStockGrid(gridType, context))
        {
            Fail("requires a stock DataGrid in a class-backed view.");
            return;
        }
        if (rowType is null)
        {
            Fail("requires an inferable ItemsSource or tx:DataGrid.RowType.");
            return;
        }
        if (!attributes.TryGetValue((list.Line, list.Column), out var matches) || matches.Length != 1 ||
            matches[0].Parent is not { } element || PreservesXmlSpace(element))
        {
            Fail("requires an original attribute outside xml:space='preserve'.");
            return;
        }

        bool Member(string name, string ns, string member) =>
            WpfDataGridRowType.IsGridMember(name, ns, node.XmlNamespace, gridType, member, context);
        if (node.PropertyElements.Any(p => Member(p.PropertyName, p.XmlNamespace, "Columns")) ||
            node.PropertyAssignments.Any(p => p != list && Member(p.PropertyName, p.XmlNamespace, "Columns")))
        {
            Fail("cannot be combined with explicitly declared columns.");
            return;
        }
        var auto = node.PropertyAssignments.FirstOrDefault(p => Member(p.PropertyName, p.XmlNamespace, "AutoGenerateColumns"));
        if (auto is not null && (!bool.TryParse(auto.Value, out var enabled) || enabled) ||
            node.PropertyElements.Any(p => Member(p.PropertyName, p.XmlNamespace, "AutoGenerateColumns")))
        {
            Fail("requires AutoGenerateColumns to be omitted or set to False.");
            return;
        }

        XNamespace wpf = WpfXmlNamespaces.Presentation;
        var columns = new XElement(wpf + "DataGrid.Columns");
        var names = new HashSet<string>(StringComparer.Ordinal);
        var row = context.WithDataType(rowType);
        var offset = 0;
        foreach (var part in list.Value.Split(','))
        {
            var name = part.Trim();
            var span = new TextSpan(offset + part.Length - part.TrimStart().Length, name.Length);
            offset += part.Length + 1;
            if (!SyntaxFacts.IsValidIdentifier(name) || name.StartsWith("@", StringComparison.Ordinal) || !names.Add(name))
            {
                Fail("requires distinct, comma-separated property names.", span);
                return;
            }

            ITypeSymbol type;
            string expression;
            var path = WpfNativePaging.ColumnPath(name, pagedRows, rowType, context);
            try
            {
                if (!WpfCompiledBinding.TryBindColumn(list, path, span, row, WpfCompiledBinding.ColumnEdit.None,
                    out type, out expression, implicitPagedValue: path != name)) continue;
            }
            catch (WpfPendingBindingValidationException pending) when (
                ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
            {
                // Discover all paths in this batch before the compiler replays the view.
                continue;
            }

            var nullableBool = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable &&
                nullable.TypeArguments[0].SpecialType == SpecialType.System_Boolean;
            var check = type.SpecialType == SpecialType.System_Boolean || nullableBool;
            var target = new XAttribute("Binding", "");
            columns.Add(new XElement(wpf + (check ? "DataGridCheckBoxColumn" : "DataGridTextColumn"),
                new XAttribute("Header", name), new XAttribute("SortMemberPath", path),
                new XAttribute("IsReadOnly", "True"), nullableBool ? new XAttribute("IsThreeState", "True") : null, target,
                ColumnAlignment.Display(check)));
            RegisterColumn(list, expression, target, bindings);
        }
        (columnLists ??= new()).Add((matches[0], columns, auto is null));

        void Fail(string message, TextSpan? span = null)
        {
            var diagnostic = new DiagnosticInfo("TX0218", "tx:DataGrid.Columns " + message, context.Document.FilePath,
                list.Line, list.Column, true);
            context.Diagnostics.Add(diagnostic);
            if (span is { Length: > 0 } member) context.RecordAttributeValueSpan?.Invoke(diagnostic, list, member);
        }
    }
}
