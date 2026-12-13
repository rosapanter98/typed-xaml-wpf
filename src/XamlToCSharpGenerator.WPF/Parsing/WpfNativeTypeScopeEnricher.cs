using System;
using System.Collections.Immutable;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using XamlToCSharpGenerator.Core.Abstractions;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Parsing;

// The XML parser drops attributes in mc:Ignorable namespaces from the model.
// Native reads the compiler directive from the original XML.
internal sealed class WpfNativeTypeScopeEnricher : IXamlDocumentEnricher
{
    private const string ScopeNamespace = "urn:typed-xaml:scope";
    private const string LegacyScopeNamespace = "urn:wxsg:scope";
    private const string DataTypeName = "DataType";
    private const string DuplicateAnnotation = "Declare the source type once using x:DataType, tx:Scope.DataType, or a Native type annotation.";

    internal const string DefaultBindModeName = "Scope.DefaultBindMode";
    internal static readonly XName DefaultBindModeAttribute = XName.Get(DefaultBindModeName, WpfXmlNamespaces.TypedXaml);
    internal const string DefaultUpdateSourceTriggerName = "Scope.DefaultUpdateSourceTrigger";
    internal static readonly XName DefaultUpdateSourceTriggerAttribute = XName.Get(DefaultUpdateSourceTriggerName, WpfXmlNamespaces.TypedXaml);

    internal static WpfNativeTypeScopeEnricher Instance { get; } = new();

    private WpfNativeTypeScopeEnricher() { }

    internal static bool IsDataType(XName name) => IsDataType(name.NamespaceName, name.LocalName);

    internal static bool IsPreviewBindings(XName name) => IsPreviewBindings(name.NamespaceName, name.LocalName);

    private static bool IsPreviewBindings(string xmlNamespace, string localName) =>
        localName == "Scope.PreviewBindings" && WpfXmlNamespaces.IsTypedXaml(xmlNamespace);

    private static bool IsDataType(string xmlNamespace, string localName) => localName switch
    {
        DataTypeName => xmlNamespace is ScopeNamespace or LegacyScopeNamespace,
        "Scope.DataType" => WpfXmlNamespaces.IsTypedXaml(xmlNamespace),
        _ => false
    };

    public (XamlDocumentModel Document, ImmutableArray<DiagnosticInfo> Diagnostics) Enrich(
        XamlDocumentModel document, XamlDocumentParseContext parseContext)
    {
        var declarations = parseContext.RootElement.DescendantsAndSelf().Attributes()
            .Where(attribute => IsDataType(attribute.Name) && !IsInIgnoredElement(attribute, parseContext.IgnoredNamespaces))
            .GroupBy(attribute => Position(attribute.Parent!))
            .ToDictionary(group => group.Key);
        if (parseContext.RootElement.Attributes().Any(attribute => IsPreviewBindings(attribute.Name)))
            document = document with
            {
                RootObject = document.RootObject with
                {
                    PropertyAssignments = document.RootObject.PropertyAssignments
                        .Where(assignment => !IsPreviewBindings(assignment.XmlNamespace, assignment.PropertyName)).ToImmutableArray()
                }
            };
        if (declarations.Count == 0)
            return (document, ImmutableArray<DiagnosticInfo>.Empty);

        var diagnostics = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        var root = Apply(document.RootObject);
        foreach (var declaration in declarations.Values.SelectMany(group => group))
            Report(declaration, "The Native type annotation requires an object element.");

        return (document with { RootObject = root }, diagnostics.ToImmutable());

        XamlObjectNode Apply(XamlObjectNode node)
        {
            var type = node.DataType;
            var assignments = node.PropertyAssignments;
            if (declarations.TryGetValue((node.Line, node.Column), out var annotations))
            {
                declarations.Remove((node.Line, node.Column));
                var declaration = annotations.First();
                foreach (var duplicate in annotations.Skip(1))
                    Report(duplicate, DuplicateAnnotation);

                if (declaration.Parent!.Attributes().Any(attribute => attribute.Name.LocalName == DataTypeName &&
                    attribute.Name.NamespaceName is "http://schemas.microsoft.com/winfx/2006/xaml" or
                        "http://schemas.microsoft.com/winfx/2009/xaml"))
                    Report(declaration, DuplicateAnnotation);
                else
                    type = declaration.Value;

                assignments = assignments.Where(assignment =>
                    !IsDataType(assignment.XmlNamespace, assignment.PropertyName)).ToImmutableArray();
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
            diagnostics.Add(new DiagnosticInfo("TX0218", message, document.FilePath, line, column, true));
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
