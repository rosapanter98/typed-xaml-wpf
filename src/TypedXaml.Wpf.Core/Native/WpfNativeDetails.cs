using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.Build.Tasks;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Parsing;

namespace TypedXaml.Wpf.Core.Native;

// Introduce the DataTemplate before name indexing so generated fields and
// ElementName lookups observe the same template boundary as WPF.
internal sealed class WpfNativeDetails
{
    private static readonly XNamespace Wpf = WpfXmlNamespaces.Presentation;
    private static readonly XNamespace Tx = WpfXmlNamespaces.TypedXaml;
    private const string Property = "ContentControl.ContentTemplate";
    private sealed record Detail(XAttribute Source, XAttribute? Empty, XElement Template);
    private readonly Dictionary<(int, int), Detail> declarations = new();
    private readonly Dictionary<string, INamedTypeSymbol> rows = new(StringComparer.Ordinal);
    private readonly List<(Detail Detail, XamlObjectNode Template, BindingContext Context)> pending = new();

    internal bool HasDetails => declarations.Count > 0;
    internal bool HasDeclarationAt(int line) => declarations.Keys.Any(p => p.Item1 == line);

    internal XamlDocumentModel Normalize(XamlDocumentModel document, XElement root, ImmutableHashSet<string> ignored,
        bool implicitProperties, ImmutableArray<DiagnosticInfo>.Builder diagnostics, CancellationToken token)
    {
        var hosts = root.DescendantsAndSelf().Where(e => e.Attributes().Any(a =>
            (a.Name == Tx + "ContentControl.DetailOf" || a.Name == Tx + "ContentControl.EmptyText" ||
             implicitProperties && e.Name == Wpf + "ContentControl" && (a.Name == "DetailOf" || a.Name == "EmptyText")) &&
            !WpfNativeTypeScopeEnricher.IsInIgnoredElement(a, ignored))).ToDictionary(WpfBindingMigrationEdits.Position);
        if (hosts.Count == 0) return document;
        return document with { RootObject = Visit(document.RootObject) };

        XamlObjectNode Visit(XamlObjectNode node)
        {
            token.ThrowIfCancellationRequested();
            node = node with
            {
                ChildObjects = node.ChildObjects.Select(Visit).ToImmutableArray(),
                PropertyElements = node.PropertyElements.Select(p => p with
                {
                    ObjectValues = p.ObjectValues.Select(Visit).ToImmutableArray()
                }).ToImmutableArray()
            };
            if (!hosts.TryGetValue((node.Line, node.Column), out var host)) return node;
            var source = host.Attribute(Tx + "ContentControl.DetailOf") ?? (implicitProperties ? host.Attribute("DetailOf") : null);
            var empty = host.Attribute(Tx + "ContentControl.EmptyText") ?? (implicitProperties ? host.Attribute("EmptyText") : null);
            if (source is null || string.IsNullOrWhiteSpace(source.Value) ||
                implicitProperties && (host.Attribute("DetailOf") is not null && host.Attribute(Tx + "ContentControl.DetailOf") is not null ||
                    host.Attribute("EmptyText") is not null && host.Attribute(Tx + "ContentControl.EmptyText") is not null))
                return Fail("Specify DetailOf once with a named list and at most one EmptyText.");
            if (!document.IsClassBacked || host == root || host.Name != Wpf + "ContentControl" ||
                node.Condition is not null || node.Key is not null || node.FactoryMethod is not null)
                return Fail("DetailOf requires an inline stock ContentControl in a class-backed view.");
            if (node.ChildObjects.Length != 1 || host.Elements().Count(e => !e.Name.LocalName.Contains(".")) != 1 ||
                host.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
                return Fail("DetailOf requires one visual child. Wrap multiple children in a panel.");
            if (host.Attributes().Any(a => !a.IsNamespaceDeclaration && Conflicts(a.Name)) ||
                host.Elements().Any(e => Conflicts(e.Name) || e.Name.LocalName.EndsWith(".Style", StringComparison.Ordinal)))
                return Fail("DetailOf supplies Content and ContentTemplate. Remove conflicting properties or use an explicit WPF template.");
            if (empty is not null && empty.Value.TrimStart().StartsWith("{", StringComparison.Ordinal))
                return Fail("DetailOf EmptyText requires a literal message.");

            var (line, column) = WpfBindingMigrationEdits.Position(source);
            var visual = host.Elements().Single(e => !e.Name.LocalName.Contains("."));
            visual.Remove();
            var template = new XElement(Wpf + "DataTemplate", visual);
            host.Add(new XElement(Wpf + Property, template));
            declarations.Add((line, column), new Detail(source, empty, template));
            var model = new XamlObjectNode(WpfXmlNamespaces.Presentation, "DataTemplate", null, null, null, null,
                null, null, ImmutableArray<string>.Empty, null, ImmutableArray<XamlObjectNode>.Empty, null,
                ImmutableArray<XamlPropertyAssignment>.Empty, node.ChildObjects,
                ImmutableArray<XamlPropertyElement>.Empty, line, column) { XmlNamespaces = node.XmlNamespaces };
            return node with
            {
                ChildObjects = ImmutableArray<XamlObjectNode>.Empty,
                PropertyAssignments = node.PropertyAssignments.Where(a => (a.Line, a.Column) != (line, column) &&
                    (empty is null || (a.Line, a.Column) != WpfBindingMigrationEdits.Position(empty))).ToImmutableArray(),
                PropertyElements = node.PropertyElements.Add(new XamlPropertyElement(Property, WpfXmlNamespaces.Presentation,
                    ImmutableArray.Create(model), line, column))
            };

            static bool Conflicts(XName name) => name.LocalName is "Content" or "ContentTemplate" or
                "ContentTemplateSelector" or "ContentStringFormat" or "ContentControl.Load" or
                "ContentControl.Content" or Property or "ContentControl.ContentTemplateSelector" or "ContentControl.ContentStringFormat";

            XamlObjectNode Fail(string message)
            {
                var position = WpfBindingMigrationEdits.Position(source ?? empty!);
                diagnostics.Add(new DiagnosticInfo("TX0218", message, document.FilePath, position.Item1, position.Item2, true));
                return node;
            }
        }
    }

    internal void RecordMaster(XamlObjectNode node, INamedTypeSymbol? type, BindingContext context, INamedTypeSymbol? row)
    {
        if (!HasDetails || row is null || !context.NativeElementNamesAllowed || type is null ||
            !(type.Name == "DataGrid" ? WpfDataGridRowType.IsStockGrid(type, context) :
              type.Name is "ListBox" or "ListView" or "ComboBox" &&
              WpfKnownTypeResolver.TryResolve("System.Windows.Controls", type.Name, context.Compilation, out var stock) &&
              SymbolEqualityComparer.Default.Equals(type, stock))) return;

        if (WpfRuntimeNameSemantics.Resolve(node, type, context).Name is { } name &&
            SymbolEqualityComparer.Default.Equals(WpfElementSource.Resolve(name, context, out var exact, out _), type) && exact)
            rows[name] = row;
    }

    internal bool Defer(XamlPropertyElement property, BindingContext context, bool deferred)
    {
        if (!declarations.TryGetValue((property.Line, property.Column), out var detail)) return false;
        if (deferred || !context.NativeElementNamesAllowed)
            Report(detail, context, "DetailOf requires the same page namescope as the list.");
        else pending.Add((detail, property.ObjectValues[0], context));
        return true;
    }

    // The list may appear after the detail and depend on a compiled ItemsSource.
    internal void Bind(Action<XamlObjectNode, BindingContext, INamedTypeSymbol> visit)
    {
        foreach (var (detail, template, context) in pending)
        {
            var name = detail.Source.Value.Trim();
            if (context.NativePathQuery is { ProbeMember: { } marker, Members: { } members } query && name == marker)
            {
                foreach (var candidate in rows.Keys)
                    if (candidate.StartsWith(query.Prefix, StringComparison.OrdinalIgnoreCase)) members.Add(candidate);
            }
            else if (rows.TryGetValue(name, out var row)) visit(template, context, row);
            else Report(detail, context, "DetailOf '" + name + "' must identify a unique named ListBox, ListView, ComboBox or DataGrid with an inferable ItemsSource item type.");
        }
    }

    internal void Apply(BindingContext context)
    {
        foreach (var detail in declarations.Values)
        {
            var host = detail.Source.Parent!;
            var wpfPrefix = host.GetPrefixOfNamespace(Wpf);
            var bindingExt = string.IsNullOrEmpty(wpfPrefix) ? "Binding" : wpfPrefix + ":Binding";
            var binding = new XAttribute("Content", "{" + bindingExt + " SelectedItem, ElementName=" + detail.Source.Value.Trim() + ", Mode=OneWay}");
            NativeXamlSourceMap.CopyOrigin(detail.Source, binding);
            detail.Source.Remove();
            detail.Empty?.Remove();
            host.Add(binding);
            var property = detail.Template.Parent!;
            detail.Template.Remove();
            property.Remove();
            var style = WpfNativeCompactStyles.CreateInlineStyle(host, context);
            style.Add(TemplateSetter(detail.Template));
            var prefix = host.GetPrefixOfNamespace(WpfXmlNamespaces.Xaml);
            if (string.IsNullOrEmpty(prefix))
            {
                prefix = "detailXaml";
                for (var suffix = 1; host.GetNamespaceOfPrefix(prefix) is not null; suffix++)
                    prefix = "detailXaml" + suffix;
                style.Add(new XAttribute(XNamespace.Xmlns + prefix, WpfXmlNamespaces.Xaml));
            }
            var empty = detail.Empty is null ? new XElement(Wpf + "Grid") :
                new XElement(Wpf + "TextBlock", new XAttribute("Text", detail.Empty.Value));
            style.Add(new XElement(Wpf + "Style.Triggers",
                new XElement(Wpf + "Trigger", new XAttribute("Property", "Content"), new XAttribute("Value", "{" + prefix + ":Null}"),
                    TemplateSetter(new XElement(Wpf + "DataTemplate", empty)))));
        }

        static XElement TemplateSetter(XElement template) => new(Wpf + "Setter", new XAttribute("Property", "ContentTemplate"),
            new XElement(Wpf + "Setter.Value", template));
    }

    private static void Report(Detail detail, BindingContext context, string message)
    {
        var (line, column) = WpfBindingMigrationEdits.Position(detail.Source);
        context.Diagnostics.Add(new DiagnosticInfo("TX0218", message, context.Document.FilePath, line, column, true));
    }
}
