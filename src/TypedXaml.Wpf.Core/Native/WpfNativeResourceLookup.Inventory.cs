using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.Core.Parsing;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeResourceLookup
{
    internal sealed record ResourceDeclaration(string Key, string File, int Line, int Column);

    // Serialized into the optional migration scan coverage record, one per target framework.
    internal sealed class ResourceInventory
    {
        public List<ResourceDeclaration> Declarations { get; } = new();
        public SortedSet<string> References { get; } = new(StringComparer.Ordinal);
        public bool HasUnresolvedReferences { get; set; }
    }

    internal static void CollectInventory(XamlDocumentModel document, Compilation compilation, ResourceInventory inventory,
        CancellationToken cancellationToken)
    {
        var context = new BindingContext(document, compilation, XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation),
            ImmutableArray.CreateBuilder<DiagnosticInfo>(), strictMode: false, csharpExpressionsEnabled: false,
            implicitCSharpExpressionsEnabled: false);
        var lookup = new WpfNativeResourceLookup(context, Array.Empty<XamlDocumentModel>(),
            Array.Empty<WpfNativeReferencedResourceDictionary>());
        Visit(document.RootObject, dictionaryEntry: false);

        void Visit(XamlObjectNode node, bool dictionaryEntry)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var scoped = context.WithXmlNamespaces(node.XmlNamespaces);
            if (dictionaryEntry && node.Key is { } raw && lookup.ReadStringKey(raw, node.XmlNamespaces, null).Text is { } key)
                inventory.Declarations.Add(new ResourceDeclaration(key, document.FilePath, node.Line, node.Column));

            var type = lookup.ResolveType(node);
            if (type is null && node.XmlTypeName is "StaticResource" or "DynamicResource")
                type = WpfMarkupExtensionSemantics.ResolveObjectExtension(node, scoped);
            if (lookup.IsWpfType(type, "StaticResourceExtension") || lookup.IsWpfType(type, "DynamicResourceExtension"))
            {
                var keyProperty = node.PropertyAssignments.FirstOrDefault(a => a.PropertyName == "ResourceKey" &&
                    a.XmlNamespace.Length == 0 && !a.IsAttached && a.Condition is null);
                if (keyProperty is not null) ReadKey(keyProperty.Value, scoped);
                else ReadObjectKey(node, type!);
            }
            foreach (var assignment in node.PropertyAssignments) ReadMarkup(assignment.Value, scoped);
            foreach (var child in node.ConstructorArguments) Visit(child, dictionaryEntry: false);
            var dictionary = lookup.GetDictionaryKind(type) == DictionaryKind.Stock;
            foreach (var child in node.ChildObjects) Visit(child, dictionary);
            foreach (var property in node.PropertyElements)
            {
                var propertyScope = context.WithXmlNamespaces(property.XmlNamespaces ?? node.XmlNamespaces);
                if (!property.Attributes.IsDefaultOrEmpty)
                    foreach (var attribute in property.Attributes) ReadMarkup(attribute.Value, propertyScope);
                var resources = lookup.IsResources(node, type, property.PropertyName, property.XmlNamespace, property.XmlNamespaces);
                foreach (var child in property.ObjectValues)
                {
                    // WPF assigns a sole dictionary to Resources even when the element has x:Key.
                    var suppliesDictionary = resources && property.ObjectValues.Length == 1 &&
                        lookup.GetDictionaryKind(lookup.ResolveType(child)) != DictionaryKind.None;
                    Visit(child, resources && !suppliesDictionary);
                }
            }
        }

        void ReadObjectKey(XamlObjectNode extension, INamedTypeSymbol extensionType)
        {
            var property = extension.PropertyElements.FirstOrDefault(p => p.Condition is null &&
                WpfNativeMarkupRewriter.IsCanonicalProperty(p.PropertyName, p.XmlNamespace, extension.XmlNamespace,
                    extensionType, context.WithXmlNamespaces(p.XmlNamespaces ?? extension.XmlNamespaces),
                    "System.Windows", extensionType.Name, "ResourceKey", respectExplicitOwner: true));
            if (property is not null && property.ObjectValues.IsEmpty && (property.RawTextContent ?? property.TextContent) is { } text &&
                !text.Any(char.IsWhiteSpace))
            {
                inventory.References.Add(text);
                return;
            }
            var values = property?.ObjectValues ?? extension.ConstructorArguments;
            if (values.Length == 1)
            {
                var key = values[0];
                if (lookup.ResolveType(key)?.SpecialType == SpecialType.System_String && (key.RawTextContent ?? key.TextContent) is { } literal &&
                    !literal.Any(char.IsWhiteSpace))
                {
                    inventory.References.Add(literal);
                    return;
                }
                if (key.XmlNamespace == WpfXmlNamespaces.Xaml && key.XmlTypeName == "Type") return;
            }
            inventory.HasUnresolvedReferences = true;
        }

        void ReadMarkup(string raw, BindingContext scoped)
        {
            if (!WpfMarkupExtensionSemantics.IsMarkupAttribute(raw)) return;
            if (!lookup.parser.TryParseMarkupExtension(raw, out var markup))
            {
                if (raw.IndexOf("Resource", StringComparison.Ordinal) >= 0) inventory.HasUnresolvedReferences = true;
                return;
            }

            var typed = IsResourceHead(raw, scoped);
            var kind = WpfMarkupExtensionSemantics.Classify(markup.Name, scoped);
            if (typed || kind is XamlMarkupExtensionKind.StaticResource or XamlMarkupExtensionKind.DynamicResource)
            {
                if (markup.Arguments.Length == 1 && (!markup.Arguments[0].IsNamed ||
                    markup.Arguments[0].Name == (typed ? "Key" : "ResourceKey")))
                {
                    var argument = markup.Arguments[0];
                    var token = argument.RawValue ?? argument.Value;
                    // WPF unescapes delimiters in a literal markup argument. Keep the original
                    // spelling for nested extensions, whose own parser consumes their escapes.
                    if (!XamlQuotedValueSemantics.TrimAndUnquote(token).StartsWith("{", StringComparison.Ordinal))
                        inventory.References.Add(XamlQuotedValueSemantics.TrimAndUnquote(argument.Value));
                    else ReadKey(XamlQuotedValueSemantics.TrimAndUnquote(token), scoped);
                }
                else inventory.HasUnresolvedReferences = true;
            }
            foreach (var argument in markup.Arguments)
            {
                var rawArg = (argument.RawValue ?? argument.Value).Trim();
                if (!XamlQuotedValueSemantics.IsWrapped(rawArg))
                    ReadMarkup(rawArg, scoped);
            }
        }

        void ReadKey(string raw, BindingContext scoped)
        {
            var (value, unresolved) = lookup.ReadStringKey(raw, scoped.XmlNamespaces, null);
            if (value is not null) inventory.References.Add(value);
            inventory.HasUnresolvedReferences |= unresolved;
        }
    }
}
