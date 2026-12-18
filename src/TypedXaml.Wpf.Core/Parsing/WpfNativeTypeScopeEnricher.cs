using System;
using System.Collections.Immutable;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Abstractions;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Parsing;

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

    private readonly Compilation? compactCompilation;
    private readonly Compilation? componentCompilation;

    internal WpfNativeTypeScopeEnricher(Compilation? compactCompilation = null, Compilation? componentCompilation = null)
    {
        this.compactCompilation = compactCompilation;
        this.componentCompilation = componentCompilation ?? compactCompilation;
    }

    internal static bool HasDataTypeMember(XamlDocumentModel document, Compilation compilation) =>
        document.ClassFullName is { } rootName &&
        compilation.GetTypeByMetadataName(rootName) is { } rootClass &&
        (TypeMemberFinder.FindProperty(rootClass, DataTypeName) is not null ||
         TypeMemberFinder.FindEvent(rootClass, DataTypeName) is not null);

    internal static INamedTypeSymbol[] FindCompactTypes(Compilation compilation, string token) =>
        compilation.GetSymbolsWithName(token, SymbolFilter.Type).OfType<INamedTypeSymbol>()
            .Where(symbol => symbol.ContainingType is null && symbol.Arity == 0 &&
                SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, compilation.Assembly))
            .Take(2).ToArray();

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
        var rootElement = parseContext.RootElement;
        if (compactCompilation is not null && !document.IsClassBacked &&
            WpfCompactViewClass.Supports(document.RootObject) &&
            rootElement.Attribute(XName.Get("Class", WpfXmlNamespaces.Xaml)) is null &&
            WpfCompactViewClass.Find(compactCompilation, document) is { } inferred)
        {
            var fullName = inferred.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
            var modifier = document.ClassModifier ?? (inferred.DeclaredAccessibility == Accessibility.Internal ? "internal" : null);
            document = document with { ClassFullName = fullName, ClassModifier = modifier };
        }
        var compactType = compactCompilation is not null && document.IsClassBacked &&
            rootElement.Name.NamespaceName == WpfXmlNamespaces.Presentation &&
            rootElement.Name.LocalName is "Window" or "Page" or "UserControl"
            ? rootElement.Attribute(DataTypeName) : null;
        if (compactType is not null && HasDataTypeMember(document, compactCompilation!))
            compactType = null;

        var declarations = rootElement.DescendantsAndSelf().Attributes()
            .Where(attribute => (attribute == compactType || IsDataType(attribute.Name)) &&
                !IsInIgnoredElement(attribute, parseContext.IgnoredNamespaces))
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
        var inferredComponentDataType = InferComponentDataType(document, componentCompilation);
        if (declarations.Count == 0)
        {
            if (inferredComponentDataType is not null)
                document = document with { RootObject = document.RootObject with { DataType = inferredComponentDataType } };
            return (document, ImmutableArray<DiagnosticInfo>.Empty);
        }

        var diagnostics = ImmutableArray.CreateBuilder<DiagnosticInfo>();
        var root = Apply(document.RootObject);
        // Keep WPF DataTemplate.DataType and every custom control property untouched.
        compactType?.Remove();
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
                    type = declaration == compactType ? ResolveCompactType(declaration) : declaration.Value;

                assignments = assignments.Where(assignment =>
                    !IsDataType(assignment.XmlNamespace, assignment.PropertyName) &&
                    !(ReferenceEquals(node, document.RootObject) && compactType is not null &&
                      assignment.PropertyName == DataTypeName && assignment.XmlNamespace.Length == 0)).ToImmutableArray();
            }
            else if (ReferenceEquals(node, document.RootObject) && type is null && inferredComponentDataType is not null)
            {
                type = inferredComponentDataType;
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

        string ResolveCompactType(XAttribute attribute)
        {
            var token = attribute.Value.Trim();
            // Qualified CLR names and XML prefixes follow the ordinary resolver.
            if (token.IndexOf(':') >= 0 || token.IndexOf('.') >= 0) return token;
            var compilation = compactCompilation!;
            var matches = FindCompactTypes(compilation, token);
            if (matches.Length != 1)
            {
                Report(attribute, matches.Length == 0
                    ? $"Cannot find a project type named '{token}'. Use a qualified name or XML prefix."
                    : $"More than one project type is named '{token}'. Use a qualified name or XML prefix.");
                return token;
            }
            var type = matches[0];
            return type.ContainingNamespace.IsGlobalNamespace
                ? type.Name : type.ContainingNamespace.ToDisplayString() + "." + type.Name;
        }

        void Report(XAttribute attribute, string message)
        {
            var (line, column) = Position(attribute);
            diagnostics.Add(new DiagnosticInfo("TX0218", message, document.FilePath, line, column, true));
        }
    }

    private static string? InferComponentDataType(XamlDocumentModel document, Compilation? compilation)
    {
        if (compilation is null || document.RootObject.DataType is not null ||
            document.ClassFullName is not { Length: > 0 } className)
            return null;
        var symbol = compilation.GetTypeByMetadataName(className);
        if (symbol is null)
            return null;
        return symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "TypedXaml.Wpf.ComponentAttribute")
            ? className
            : null;
    }

    internal static bool IsInIgnoredElement(XAttribute attribute, ImmutableHashSet<string> ignoredNamespaces)
        => attribute.Parent!.AncestorsAndSelf().Any(element => ignoredNamespaces.Contains(element.Name.NamespaceName));

    private static (int Line, int Column) Position(XObject node)
    {
        var info = (IXmlLineInfo)node;
        return (info.LineNumber, info.LinePosition);
    }
}
