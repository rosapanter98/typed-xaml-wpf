using System.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;

namespace TypedXaml.Wpf.Core.Native;

internal sealed partial class WpfNativeResourceLookup
{
    // A missing, dynamically supplied or untyped resource keeps WPF's runtime lookup.
    internal INamedTypeSymbol? FindLookupItemType(XamlObjectNode column, string key, XamlPropertyAssignment source)
    {
        var found = FindResource(column, key, context.Document, source, TargetKind.Property, requestingSetterStyle: null);
        if (found.State != LookupState.Found || ApplicationResourcesCanChange(found) || found.Entry is not { } entry)
            return null;
        if (entry is { XmlNamespace: WpfXmlNamespaces.Xaml, XmlTypeName: "Array" } && found.AssemblyName is null &&
            entry.PropertyAssignments.FirstOrDefault(p => p is { PropertyName: "Type", XmlNamespace.Length: 0 }) is { } type)
        {
            var scope = context.WithXmlNamespaces(entry.XmlNamespaces);
            var token = type.Value;
            if (parser.TryParseMarkupExtension(token, out var markup) && markup.Arguments.Length == 1 &&
                WpfMarkupExtensionSemantics.Classify(markup.Name, scope) == XamlToCSharpGenerator.Core.Parsing.XamlMarkupExtensionKind.Type)
                token = XamlToCSharpGenerator.Core.Parsing.XamlQuotedValueSemantics.TrimAndUnquote(markup.Arguments[0].Value);
            var resolved = TypeResolver.ResolveTypeToken(token, scope) as INamedTypeSymbol;
            return resolved is { SpecialType: SpecialType.System_Object } ? null : resolved;
        }

        return TryGetResourceType(entry, found.AssemblyName, out var collection) && collection is not null
            ? WpfNativeItemsSourceType.GetItemType(collection, context.Compilation) : null;
    }
}
