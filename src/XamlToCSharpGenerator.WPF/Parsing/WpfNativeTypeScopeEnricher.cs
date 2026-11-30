using System;
using System.Collections.Immutable;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using XamlToCSharpGenerator.Core.Abstractions;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;

namespace XamlToCSharpGenerator.WPF.Parsing;

// The XML parser drops attributes in mc:Ignorable namespaces from the model.
// Native WXSG reads this one compiler directive from the original XML.
internal sealed class WpfNativeTypeScopeEnricher : IXamlDocumentEnricher
{
    internal const string Namespace = "urn:wxsg:scope";
    internal static readonly XName DataType = XName.Get("DataType", Namespace);
    internal static WpfNativeTypeScopeEnricher Instance { get; } = new();

    private WpfNativeTypeScopeEnricher() { }

    public (XamlDocumentModel Document, ImmutableArray<DiagnosticInfo> Diagnostics) Enrich(
        XamlDocumentModel document, XamlDocumentParseContext parseContext)
    {
        var declarations = parseContext.RootElement.DescendantsAndSelf()
            .Attributes(DataType)
            .Where(attribute => !IsInIgnoredElement(attribute, parseContext.IgnoredNamespaces))
            .ToDictionary(attribute => Position(attribute.Parent!), attribute => attribute);
        if (declarations.Count == 0)
            return (document, ImmutableArray<DiagnosticInfo>.Empty);

        var diagnostics = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        var root = Apply(document.RootObject);
        foreach (var declaration in declarations.Values)
            Report(declaration, "The Native type annotation requires an object element.");

        return (document with { RootObject = root }, diagnostics.ToImmutable());

        XamlObjectNode Apply(XamlObjectNode node)
        {
            var type = node.DataType;
            var assignments = node.PropertyAssignments;
            if (declarations.TryGetValue((node.Line, node.Column), out var declaration))
            {
                declarations.Remove((node.Line, node.Column));
                if (declaration.Parent!.Attributes().Any(attribute => attribute.Name.LocalName == "DataType" &&
                    attribute.Name.NamespaceName is "http://schemas.microsoft.com/winfx/2006/xaml" or
                        "http://schemas.microsoft.com/winfx/2009/xaml"))
                    Report(declaration, "Declare the source type once using either x:DataType or the Native type annotation.");
                else
                    type = declaration.Value;

                assignments = assignments.Where(assignment =>
                    assignment.PropertyName != DataType.LocalName || assignment.XmlNamespace != Namespace).ToImmutableArray();
            }

            return node with
            {
                DataType = type,
                PropertyAssignments = assignments,
                ConstructorArguments = node.ConstructorArguments.Select(Apply).ToImmutableArray(),
                ChildObjects = node.ChildObjects.Select(Apply).ToImmutableArray(),
                PropertyElements = node.PropertyElements.Select(property => property with
                {
                    ObjectValues = property.ObjectValues.Select(Apply).ToImmutableArray()
                }).ToImmutableArray()
            };
        }

        void Report(XAttribute attribute, string message)
        {
            var (line, column) = Position(attribute);
            diagnostics.Add(new DiagnosticInfo("WXSG0218", message, document.FilePath, line, column, true));
        }
    }

    internal static bool IsInIgnoredElement(XAttribute attribute, ImmutableHashSet<string> ignoredNamespaces)
        => attribute.Parent!.AncestorsAndSelf().Any(element => ignoredNamespaces.Contains(element.Name.NamespaceName));

    private static (int Line, int Column) Position(XObject node)
    {
        var info = (IXmlLineInfo)node;
        return (info.LineNumber, info.LinePosition);
    }
}
