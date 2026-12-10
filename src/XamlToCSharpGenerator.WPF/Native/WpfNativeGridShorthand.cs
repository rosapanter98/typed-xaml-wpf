using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Parsing;

namespace XamlToCSharpGenerator.WPF.Native;

/// <summary>Lowers Native Grid literals into ordinary WPF markup.</summary>
internal sealed class WpfNativeGridShorthand
{
    private static readonly XNamespace Wpf = WpfXmlNamespaces.Presentation;
    private static readonly string[] PlacementProperties = ["Row", "Column", "RowSpan", "ColumnSpan"];
    private readonly List<(XAttribute Attribute, XElement Property)> definitions = new();
    private readonly List<(XAttribute Attribute, int[] Indices)> placements = new();
    private readonly BindingContext context;
    private readonly INamedTypeSymbol? gridType;

    internal WpfNativeGridShorthand(XElement root, ImmutableHashSet<string> ignoredNamespaces, BindingContext context,
        CancellationToken cancellationToken)
    {
        this.context = context;
        WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "Grid", context.Compilation, out gridType);
        foreach (var attribute in root.DescendantsAndSelf().Attributes())
        {
            if (!IsPlacement(attribute) && (attribute.Parent!.Name.LocalName != "Grid" ||
                attribute.Name.Namespace != XNamespace.None ||
                attribute.Name.LocalName is not ("RowDefinitions" or "ColumnDefinitions"))) continue;
            cancellationToken.ThrowIfCancellationRequested();
            if (WpfNativeTypeScopeEnricher.IsInIgnoredElement(attribute, ignoredNamespaces)) continue;
            if (IsPlacement(attribute)) QueuePlacement(attribute);
            else if (IsGrid(attribute.Parent)) QueueDefinitions(attribute);
        }
    }

    internal void Apply()
    {
        foreach (var grid in definitions.GroupBy(item => item.Attribute.Parent!))
        {
            // Keep the authored children and their whitespace exactly where they
            // are. The generated property elements have no authored coordinates.
            grid.Key.AddFirst(grid.Select(item => item.Property));
            foreach (var item in grid) item.Attribute.Remove();
        }

        foreach (var (attribute, indices) in placements)
        {
            var owner = attribute.Parent!;
            var propertyNamespace = owner.GetDefaultNamespace() == Wpf ? XNamespace.None : Wpf;
            for (var index = 0; index < indices.Length; index++)
                owner.Add(new XAttribute(propertyNamespace + ("Grid." + PlacementProperties[index]),
                    indices[index].ToString(CultureInfo.InvariantCulture)));
            attribute.Remove();
        }
    }

    private void QueueDefinitions(XAttribute attribute)
    {
        var element = attribute.Parent!;
        var property = attribute.Name.LocalName;
        if (element.Elements().Any(child => IsGridProperty(child.Name, property)) ||
            element.Attributes().Any(other => IsGridProperty(other.Name, property)))
        {
            Report(attribute, "Specify Grid." + property + " only once. Use the compact list or the stock WPF property.");
            return;
        }

        if (WpfNativeMarkupRewriter.PreservesXmlSpace(element))
        {
            Report(attribute, "Compact Grid definitions cannot be used under xml:space='preserve'. Use stock WPF property elements.");
            return;
        }

        var row = property == "RowDefinitions";
        var definitionsElement = new XElement(Wpf + ("Grid." + property));
        foreach (var token in attribute.Value.Split(','))
        {
            var length = token.Trim();
            if (length.Equals("Auto", StringComparison.OrdinalIgnoreCase)) length = "Auto";
            else if (length != "*")
            {
                var star = length.EndsWith("*", StringComparison.Ordinal);
                var number = star ? length.Substring(0, length.Length - 1) : length;
                if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) ||
                    double.IsNaN(amount) || double.IsInfinity(amount) || amount < 0)
                {
                    Report(attribute, "Compact Grid " + property +
                        " requires a comma-separated list of Auto, nonnegative pixel lengths, or nonnegative star sizes.");
                    return;
                }
                length = amount.ToString("R", CultureInfo.InvariantCulture) + (star ? "*" : "");
            }

            definitionsElement.Add(new XElement(Wpf + (row ? "RowDefinition" : "ColumnDefinition"),
                new XAttribute(row ? "Height" : "Width", length)));
        }
        definitions.Add((attribute, definitionsElement));
    }

    private void QueuePlacement(XAttribute attribute)
    {
        var element = attribute.Parent!;
        var parent = element.Parent;
        if (element.Name.LocalName.Contains(".") || element.Name.NamespaceName is WpfXmlNamespaces.Xaml or
            "http://schemas.microsoft.com/winfx/2009/xaml" ||
            !(IsGrid(parent) || parent is not null && IsGridProperty(parent.Name, "Children") && IsGrid(parent.Parent)))
        {
            Report(attribute, "tx:Grid placement is supported on object children of a WPF Grid.");
            return;
        }

        var tokens = attribute.Value.Split(',');
        if (tokens.Length is not (2 or 4))
        {
            Report(attribute, "tx:Grid requires row,column or row,column,rowSpan,columnSpan.");
            return;
        }

        var values = new int[tokens.Length];
        for (var index = 0; index < tokens.Length; index++)
        {
            if (!int.TryParse(tokens[index].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out values[index]) ||
                index >= 2 && values[index] < 1)
            {
                Report(attribute, "tx:Grid requires nonnegative row and column indices and positive spans.");
                return;
            }

            var property = PlacementProperties[index];
            if (element.Attributes().Any(other => IsGridProperty(other.Name, property)) ||
                element.Elements().Any(child => IsGridProperty(child.Name, property)))
            {
                Report(attribute, "tx:Grid and Grid." + property + " assign the same property. Specify it only once.");
                return;
            }
        }
        placements.Add((attribute, values));
    }

    private bool IsGrid(XElement? element) =>
        element is not null && element.Name.LocalName == "Grid" && IsGridNamespace(element.Name.Namespace);

    private bool IsGridProperty(XName name, string property) =>
        name.LocalName == "Grid." + property && (name.Namespace == XNamespace.None || IsGridNamespace(name.Namespace));

    private bool IsGridNamespace(XNamespace xmlNamespace) =>
        xmlNamespace == Wpf || gridType is not null && SymbolEqualityComparer.Default.Equals(gridType,
            TypeResolver.ResolveTypeSymbol(xmlNamespace.NamespaceName, "Grid", ImmutableArray<string>.Empty, context));

    private static bool IsPlacement(XAttribute attribute) =>
        attribute.Name.LocalName == "Grid" && WpfXmlNamespaces.IsTypedXaml(attribute.Name.NamespaceName);

    private void Report(XAttribute attribute, string message)
    {
        var line = (IXmlLineInfo)attribute;
        context.Diagnostics.Add(new DiagnosticInfo("TX0218", message, context.Document.FilePath,
            line.HasLineInfo() ? line.LineNumber : 1, line.HasLineInfo() ? line.LinePosition : 1, true));
    }
}
