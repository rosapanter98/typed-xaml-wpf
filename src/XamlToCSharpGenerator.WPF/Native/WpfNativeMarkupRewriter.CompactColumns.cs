using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    private List<(XElement Column, XAttribute Source, XAttribute Binding, bool Check, bool ThreeState, bool Direct, bool SetAutoGenerate)>? compactColumns;

    internal bool IsCompactColumn(XamlObjectNode node, BindingContext context) =>
        node.XmlTypeName == "Column" && (WpfXmlNamespaces.IsTypedXaml(node.XmlNamespace) ||
            ImplicitProperties is not null && node.XmlNamespace == WpfXmlNamespaces.Presentation &&
            TypeResolver.ResolveTypeSymbol(node.XmlNamespace, node.XmlTypeName, node.TypeArguments,
                context.WithXmlNamespaces(node.XmlNamespaces)) is null);

    internal void QueueCompactColumn(XamlObjectNode grid, INamedTypeSymbol? gridType, XamlObjectNode column,
        XamlPropertyElement? container, INamedTypeSymbol? rowType, BindingContext context,
        ImmutableArray<ResolvedPropertyAssignment>.Builder bindings)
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
        var bind = column.PropertyAssignments.FirstOrDefault(p => p.PropertyName == "Bind" && p.XmlNamespace.Length == 0);
        if (bind is null || bind.Condition is not null ||
            !attributes.TryGetValue((bind.Line, bind.Column), out var matches) || matches.Length != 1 ||
            matches[0].Parent is not { } element || PreservesXmlSpace(element) ||
            element.Elements().Any() || !string.IsNullOrWhiteSpace(element.Value) ||
            element.Attributes().Any(a => !a.IsNamespaceDeclaration &&
                (a.Name.NamespaceName.Length != 0 || a.Name.LocalName is not ("Bind" or "Header" or "Width" or "MinWidth" or "MaxWidth"))))
        {
            Fail("needs Bind and only accepts Header, Width, MinWidth and MaxWidth as optional attributes. Use a native WPF column for editing or templates.");
            return;
        }
        var path = bind.Value.Trim();
        if (path.Split('.').Any(part => !SyntaxFacts.IsValidIdentifier(part) || part.StartsWith("@", StringComparison.Ordinal)))
        {
            Fail("requires a simple or dotted property path in Bind.");
            return;
        }
        var span = new TextSpan(bind.Value.Length - bind.Value.TrimStart().Length, path.Length);
        try
        {
            if (!WpfCompiledBinding.TryReadColumn(bind, path, span, context.WithDataType(rowType), out var type, out var expression))
                return;
            var nullable = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } t &&
                t.TypeArguments[0].SpecialType == SpecialType.System_Boolean;
            var target = new XAttribute("Binding", "{Binding " + path + ", Mode=OneWay}");
            RegisterColumn(bind, expression, target, bindings);
            (compactColumns ??= new()).Add((element, matches[0], target,
                nullable || type.SpecialType == SpecialType.System_Boolean, nullable, container is null, auto is null));
        }
        catch (WpfPendingBindingValidationException pending) when (
            ReferenceEquals(pending.Session, context.ValidationSession) && !pending.Session.Unsupported)
        {
            // The batched compiler replays this view once all paths have been discovered.
        }

        void Fail(string reason) => context.Diagnostics.Add(new DiagnosticInfo("TX0218", "Column " + reason,
            context.Document.FilePath, column.Line, column.Column, true));
    }

    private void ApplyCompactColumns()
    {
        if (compactColumns is null) return;
        XNamespace wpf = WpfXmlNamespaces.Presentation;
        var groups = new Dictionary<XElement, XElement>();
        foreach (var (column, source, target, check, nullable, direct, setAutoGenerate) in compactColumns)
        {
            var grid = direct ? column.Parent! : column.Parent!.Parent!;
            if (setAutoGenerate) grid.SetAttributeValue("AutoGenerateColumns", "False");
            var path = source.Value.Trim();
            source.Remove();
            column.Name = wpf + (check ? "DataGridCheckBoxColumn" : "DataGridTextColumn");
            if (column.Attribute("Header") is null) column.SetAttributeValue("Header", path.Substring(path.LastIndexOf('.') + 1));
            column.Add(new XAttribute("SortMemberPath", path), new XAttribute("IsReadOnly", "True"), target);
            if (nullable) column.SetAttributeValue("IsThreeState", "True");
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
