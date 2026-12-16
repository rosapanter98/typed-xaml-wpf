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
    private readonly List<(XAttribute Attribute, int Offset, int[] Indices)> placements = new();
    private readonly List<(XAttribute Attribute, bool Rows, double Gap)> spacing = new();
    private readonly List<(XElement Grid, XAttribute Attribute, double Threshold, bool Fit)> automatic = new();
    private readonly List<(XAttribute Attribute, bool Left)> labelPositions = new();
    private readonly ImmutableHashSet<string> ignoredNamespaces;
    private readonly BindingContext context;
    private readonly INamedTypeSymbol? gridType;

    internal WpfNativeGridShorthand(XElement root, ImmutableHashSet<string> ignoredNamespaces, BindingContext context,
        CancellationToken cancellationToken, WpfNativeImplicitProperties? aliases)
    {
        string? PropertyOf(XAttribute attribute)
        {
            var name = aliases?.NameOf(attribute) ?? attribute.Name;
            if (name != attribute.Name && attribute.Name.LocalName is "Row" or "Column") return attribute.Name.LocalName;
            return GetProperty(name.NamespaceName, name.LocalName);
        }

        this.context = context;
        this.ignoredNamespaces = ignoredNamespaces;
        WpfKnownTypeResolver.TryResolve("System.Windows.Controls", "Grid", context.Compilation, out gridType);
        foreach (var element in root.DescendantsAndSelf())
        {
            if (IsDeclaration(element.Name.NamespaceName, element.Name.LocalName) &&
                !element.AncestorsAndSelf().Any(node => ignoredNamespaces.Contains(node.Name.NamespaceName)))
                Report(element, "Use tx:" + element.Name.LocalName + " as a Grid layout attribute.");

            foreach (var attribute in element.Attributes())
            {
                var property = PropertyOf(attribute);
                if (property is null || WpfNativeTypeScopeEnricher.IsInIgnoredElement(attribute, ignoredNamespaces)) continue;
                cancellationToken.ThrowIfCancellationRequested();
                if (!WpfImplicitPropertyAliases.IsGridPlacement(property) && !IsGrid(element))
                {
                    if (attribute.Name.Namespace != XNamespace.None)
                        Report(attribute, "tx:" + attribute.Name.LocalName + " requires a WPF Grid.");
                    continue;
                }
                if (element.Attributes().TakeWhile(other => other != attribute)
                    .Any(other => PropertyOf(other) == property))
                {
                    Report(attribute, "Specify Grid." + property + " only once.");
                    continue;
                }

                if (WpfImplicitPropertyAliases.IsGridPlacement(property))
                {
                    if (property != "Cell" && element.Attributes().Any(other => PropertyOf(other) == "Cell"))
                        Report(attribute, "Cell and " + property + " assign the same property. Specify it only once.");
                    else QueuePlacement(attribute, property);
                }
                else if (property == "LabelPosition")
                {
                    var value = attribute.Value.Trim();
                    var left = value.Equals("Left", StringComparison.OrdinalIgnoreCase);
                    if (!left && !value.Equals("Top", StringComparison.OrdinalIgnoreCase))
                        Report(attribute, "Grid.LabelPosition requires Top or Left.");
                    else labelPositions.Add((attribute, left));
                }
                else if (property is "AutoRows" or "StackBelow" or "MinColumnWidth")
                {
                    var threshold = 0d;
                    if (property == "AutoRows" && !attribute.Value.Trim().Equals("Auto", StringComparison.OrdinalIgnoreCase))
                        Report(attribute, "Grid.AutoRows requires Auto.");
                    else if (property == "MinColumnWidth" && element.Attributes().Any(other => PropertyOf(other) == "StackBelow"))
                        Report(attribute, "Choose Grid.MinColumnWidth or Grid.StackBelow.");
                    else if (property != "AutoRows" && (!context.Document.IsClassBacked ||
                        !WpfLayoutLength.TryParse(attribute.Value, out threshold) || threshold <= 0))
                        Report(attribute, "Grid." + property + " requires a positive width in a class-backed view.");
                    else automatic.Add((element, attribute, threshold, property == "MinColumnWidth"));
                }
                else if (property == "Spacing")
                {
                    if (element.Attributes().Any(other => PropertyOf(other) is "RowSpacing" or "ColumnSpacing"))
                        Report(attribute, "Choose Grid.Spacing or separate RowSpacing and ColumnSpacing.");
                    else if (WpfLayoutLength.TryParse(attribute.Value, out var gap) && gap >= 0)
                        spacing.Add((attribute, true, gap));
                    else Report(attribute, "Grid.Spacing requires a finite nonnegative length.");
                }
                else if (property is "RowSpacing" or "ColumnSpacing")
                {
                    if (WpfLayoutLength.TryParse(attribute.Value, out var gap) && gap >= 0)
                        spacing.Add((attribute, property == "RowSpacing", gap));
                    else
                        Report(attribute, "tx:Grid." + property + " requires a finite nonnegative length.");
                }
                else QueueDefinitions(attribute, property);
            }
        }
    }

    // A placement also makes its owning Grid compact even if the tracks use stock XAML.
    internal bool HasDeclarationAt(int line)
    {
        bool AtLine(XElement? grid) => grid is IXmlLineInfo info && info.LineNumber == line;
        return definitions.Any(item => AtLine(item.Attribute.Parent)) ||
            spacing.Any(item => AtLine(item.Attribute.Parent)) ||
            automatic.Any(item => AtLine(item.Grid)) ||
            labelPositions.Any(item => AtLine(item.Attribute.Parent)) ||
            placements.Any(item =>
            {
                var parent = item.Attribute.Parent!.Parent!;
                return AtLine(IsGrid(parent) ? parent : parent.Parent);
            });
    }

    internal void Apply(WpfNativeMarkupRewriter markup)
    {
        foreach (var grid in definitions.GroupBy(item => item.Attribute.Parent!))
        {
            // Keep the authored children and their whitespace exactly where they
            // are. The generated property elements have no authored coordinates.
            grid.Key.AddFirst(grid.Select(item => item.Property));
            foreach (var item in grid) item.Attribute.Remove();
        }

        foreach (var (attribute, offset, indices) in placements)
        {
            var owner = attribute.Parent!;
            var propertyNamespace = owner.GetDefaultNamespace() == Wpf ? XNamespace.None : Wpf;
            for (var index = 0; index < indices.Length; index++)
                owner.Add(new XAttribute(propertyNamespace + ("Grid." + PlacementProperties[index + offset]),
                    indices[index].ToString(CultureInfo.InvariantCulture)));
            attribute.Remove();
        }

        foreach (var (attribute, left) in labelPositions)
        {
            var grid = attribute.Parent!;
            if (left && markup.AlignFieldLabels(Children(grid)))
            {
                var scope = grid.Attributes().FirstOrDefault(a => IsGridProperty(a.Name, "IsSharedSizeScope"));
                var property = grid.Elements().FirstOrDefault(e => IsGridProperty(e.Name, "IsSharedSizeScope"));
                if (scope is null && property is null)
                    grid.SetAttributeValue((grid.GetDefaultNamespace() == Wpf ? XNamespace.None : Wpf) + "Grid.IsSharedSizeScope", true);
                else if (!bool.TryParse(scope?.Value ?? property!.Value, out var enabled) || !enabled)
                    Report(attribute, "Grid.LabelPosition Left requires Grid.IsSharedSizeScope to be True.");
            }
            attribute.Remove();
        }

        foreach (var group in automatic.GroupBy(item => item.Grid))
        {
            var directive = group.OrderByDescending(item => item.Threshold).First();
            PlaceChildren(group.Key, directive.Attribute, directive.Threshold, directive.Fit, markup);
            foreach (var item in group) item.Attribute.Remove();
        }

        foreach (var (attribute, rows, gap) in spacing)
        {
            if (gap > 0)
            {
                ApplySpacing(attribute, rows, gap);
                if (attribute.Name.LocalName is "Spacing" or "Grid.Spacing") ApplySpacing(attribute, false, gap);
            }
            attribute.Remove();
        }
    }

    private bool Track(XElement e) => !ignoredNamespaces.Contains(e.Name.NamespaceName) &&
        e.Name.NamespaceName is not (WpfXmlNamespaces.BlendDesign or WpfXmlNamespaces.Xaml);

    private IEnumerable<XElement> Children(XElement grid) => grid.Elements().Where(Track).SelectMany(e =>
        IsGridProperty(e.Name, "Children") ? e.Elements().Where(Track) :
        e.Name.LocalName.Contains(".") ? Enumerable.Empty<XElement>() : new[] { e });

    private void PlaceChildren(XElement grid, XAttribute directive, double threshold, bool fit, WpfNativeMarkupRewriter markup)
    {
        var definitions = grid.Elements().FirstOrDefault(e => IsGridProperty(e.Name, "ColumnDefinitions"));
        if (fit && definitions is not null)
        {
            Report(directive, "Grid.MinColumnWidth determines the columns. Omit explicit column definitions.");
            return;
        }
        var columns = definitions?.Elements().Count(Track) ?? 1;
        if (columns == 0 || threshold > 0 && !fit && columns < 2 ||
            grid.Elements().Any(e => IsGridProperty(e.Name, "RowDefinitions")) ||
            WpfNativeMarkupRewriter.PreservesXmlSpace(grid))
        {
            Report(directive, "Automatic Grid placement requires implicit rows and normal whitespace. StackBelow needs at least two columns.");
            return;
        }
        var children = Children(grid).ToArray();
        var rows = new XElement(Wpf + "Grid.RowDefinitions");
        for (var i = 0; i < children.Length; i++)
        {
            var item = children[i];
            if (item.Name.LocalName == "GridSplitter" ||
                PlacementProperties.Any(p => item.Attributes().Any(a => IsGridProperty(a.Name, p)) ||
                                              item.Elements().Any(e => IsGridProperty(e.Name, p))))
            {
                Report(item, "Automatic Grid placement cannot be combined with explicit positions, spans or GridSplitter.");
                return;
            }
            if (i % columns == 0)
                rows.Add(new XElement(Wpf + "RowDefinition", new XAttribute("Height", "Auto")));
            var ns = item.GetDefaultNamespace() == Wpf ? XNamespace.None : Wpf;
            item.SetAttributeValue(ns + "Grid.Row", i / columns);
            item.SetAttributeValue(ns + "Grid.Column", i % columns);
        }
        if (children.Length > 0) grid.AddFirst(rows);
        if (threshold > 0)
        {
            var rowGap = spacing.FirstOrDefault(s => s.Attribute.Parent == grid && s.Rows).Gap;
            var columnGap = spacing.FirstOrDefault(s => s.Attribute.Parent == grid &&
                (!s.Rows || s.Attribute.Name.LocalName is "Spacing" or "Grid.Spacing")).Gap;
            markup.AttachResponsiveGrid(grid, context, threshold, rowGap, fit ? columnGap : null);
        }
    }

    // Use fixed tracks so WPF still measures Auto, star, spanning children and
    // arbitrary margins itself. At this point compact and stock syntax agree.
    private void ApplySpacing(XAttribute directive, bool rows, double gap)
    {
        var grid = directive.Parent!;
        var axis = rows ? "Row" : "Column";
        var definitionsElement = grid.Elements().FirstOrDefault(child => IsGridProperty(child.Name, axis + "Definitions"));
        if (definitionsElement is null) return;

        var tracks = definitionsElement.Elements().Where(child => !Ignored(child)).ToArray();
        if (tracks.Length < 2) return;
        var length = gap.ToString("R", CultureInfo.InvariantCulture);
        foreach (var track in tracks.Skip(1))
            track.AddBeforeSelf(new XElement(Wpf + (axis + "Definition"), new XAttribute(rows ? "Height" : "Width", length)));

        foreach (var child in grid.Elements())
        {
            if (Ignored(child)) continue;
            if (IsGridProperty(child.Name, "Children"))
            {
                foreach (var item in child.Elements().Where(item => !Ignored(item)))
                    Remap(item);
            }
            else if (!child.Name.LocalName.Contains(".")) Remap(child);
        }

        bool Ignored(XElement element) => ignoredNamespaces.Contains(element.Name.NamespaceName) ||
            element.Name.NamespaceName is WpfXmlNamespaces.BlendDesign or WpfXmlNamespaces.Xaml;

        void Remap(XElement item)
        {
            // GridSplitter chooses adjacent *physical* definitions at runtime.
            // With Auto the direction can depend on the actual arranged size.
            if (item.Name.LocalName == "GridSplitter" && IsGridNamespace(item.Name.Namespace) &&
                (string?)item.Attribute("ResizeDirection") != (rows ? "Columns" : "Rows"))
            {
                Report(directive, "A GridSplitter could resize the generated " + axis +
                    " gap. Use explicit spacer definitions or set ResizeDirection to the unspaced axis.");
                return;
            }
            foreach (var attribute in item.Attributes())
            {
                if (TryMap(attribute, attribute.Name, attribute.Value, out var mapped))
                    attribute.Value = mapped;
            }
            foreach (var property in item.Elements())
            {
                if (property.Name.LocalName.StartsWith("Grid.", StringComparison.Ordinal) &&
                    TryMap(property, property.Name, property.HasElements ? "" : property.Value, out var mapped))
                    property.Value = mapped;
            }
        }

        bool TryMap(XObject source, XName name, string value, out string mapped)
        {
            mapped = "";
            var span = IsGridProperty(name, axis + "Span");
            if (!span && !IsGridProperty(name, axis)) return false;
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) ||
                index < (span ? 1 : 0))
            {
                Report(source, "tx:Grid." + axis + "Spacing requires literal " + name.LocalName +
                    " values. Use explicit spacer definitions for dynamic placement.");
                return false;
            }
            // WPF clamps oversized positions and spans to the available tracks.
            mapped = (2 * Math.Min(index, span ? tracks.Length : tracks.Length - 1) - (span ? 1 : 0))
                .ToString(CultureInfo.InvariantCulture);
            return true;
        }
    }

    private void QueueDefinitions(XAttribute attribute, string property)
    {
        var element = attribute.Parent!;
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

    private void QueuePlacement(XAttribute attribute, string placement)
    {
        var element = attribute.Parent!;
        var parent = element.Parent;
        var name = attribute.Name.Namespace == XNamespace.None ? attribute.Name.LocalName : "tx:" + attribute.Name.LocalName;
        if (element.Name.LocalName.Contains(".") || element.Name.NamespaceName is WpfXmlNamespaces.Xaml or
            "http://schemas.microsoft.com/winfx/2009/xaml" ||
            !(IsGrid(parent) || parent is not null && IsGridProperty(parent.Name, "Children") && IsGrid(parent.Parent)))
        {
            Report(attribute, name + " placement is supported on object children of a WPF Grid.");
            return;
        }

        var tokens = attribute.Value.Split(',');
        var offset = placement == "Column" ? 1 : 0;
        if (placement != "Cell" && tokens.Length != 1)
        {
            Report(attribute, name + " requires a single nonnegative index.");
            return;
        }
        if (placement == "Cell" && tokens.Length is not (2 or 4))
        {
            Report(attribute, name + " requires row,column or row,column,rowSpan,columnSpan.");
            return;
        }

        var values = new int[tokens.Length];
        for (var index = 0; index < tokens.Length; index++)
        {
            if (!int.TryParse(tokens[index].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out values[index]) ||
                index >= 2 && values[index] < 1)
            {
                Report(attribute, name + " requires nonnegative row and column indices and positive spans.");
                return;
            }

            var property = PlacementProperties[index + offset];
            if (element.Attributes().Any(other => IsGridProperty(other.Name, property)) ||
                element.Elements().Any(child => IsGridProperty(child.Name, property)))
            {
                Report(attribute, name + " and Grid." + property + " assign the same property. Specify it only once.");
                return;
            }
        }
        placements.Add((attribute, offset, values));
    }

    private bool IsGrid(XElement? element) =>
        element is not null && element.Name.LocalName == "Grid" && IsGridNamespace(element.Name.Namespace);

    private bool IsGridProperty(XName name, string property) =>
        name.LocalName == "Grid." + property && (name.Namespace == XNamespace.None || IsGridNamespace(name.Namespace));

    private bool IsGridNamespace(XNamespace xmlNamespace) =>
        xmlNamespace == Wpf || gridType is not null && SymbolEqualityComparer.Default.Equals(gridType,
            TypeResolver.ResolveTypeSymbol(xmlNamespace.NamespaceName, "Grid", ImmutableArray<string>.Empty, context));

    internal static bool IsDeclaration(string xmlNamespace, string name) =>
        WpfXmlNamespaces.IsTypedXaml(xmlNamespace) && GetProperty(xmlNamespace, name) is not null;

    private static string? GetProperty(string xmlNamespace, string name) => (xmlNamespace, name) switch
    {
        ("", "RowDefinitions") or (WpfXmlNamespaces.TypedXaml, "Grid.Rows") => "RowDefinitions",
        ("", "ColumnDefinitions") or (WpfXmlNamespaces.TypedXaml, "Grid.Columns") => "ColumnDefinitions",
        (WpfXmlNamespaces.TypedXaml, "Grid" or "Grid.Cell") => "Cell",
        (WpfXmlNamespaces.TypedXaml, "Grid.AutoRows") => "AutoRows",
        (WpfXmlNamespaces.TypedXaml, "Grid.StackBelow") => "StackBelow",
        (WpfXmlNamespaces.TypedXaml, "Grid.MinColumnWidth") => "MinColumnWidth",
        (WpfXmlNamespaces.TypedXaml, "Grid.LabelPosition") => "LabelPosition",
        (WpfXmlNamespaces.TypedXaml, "Grid.Spacing") => "Spacing",
        (WpfXmlNamespaces.TypedXaml, "Grid.RowSpacing") => "RowSpacing",
        (WpfXmlNamespaces.TypedXaml, "Grid.ColumnSpacing") => "ColumnSpacing",
        _ => null
    };

    private void Report(XObject declaration, string message)
    {
        var line = (IXmlLineInfo)declaration;
        context.Diagnostics.Add(new DiagnosticInfo("TX0218", message, context.Document.FilePath,
            line.HasLineInfo() ? line.LineNumber : 1, line.HasLineInfo() ? line.LinePosition : 1, true));
    }
}
