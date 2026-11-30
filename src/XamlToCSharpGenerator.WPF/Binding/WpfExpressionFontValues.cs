using System.Linq;
using Microsoft.CodeAnalysis;

namespace XamlToCSharpGenerator.WPF.Binding;

// Fixed WPF values only: arbitrary static getters have no observation contract.
internal static class WpfExpressionFontValues
{
    internal static string? ProviderName(string qualifier) => qualifier switch
    {
        "FontWeights" or "System.Windows.FontWeights" or "global::System.Windows.FontWeights" => "FontWeights",
        "FontStyles" or "System.Windows.FontStyles" or "global::System.Windows.FontStyles" => "FontStyles",
        _ => null
    };

    internal static IPropertySymbol? ResolveMember(Compilation compilation, string providerName, string name)
    {
        var valueTypeName = providerName switch
        {
            "FontWeights" => "FontWeight",
            "FontStyles" => "FontStyle",
            _ => null
        };
        if (valueTypeName is null ||
            !WpfKnownTypeResolver.TryResolve("System.Windows", valueTypeName, compilation, out var valueType) || valueType is null)
            return null;
        // Providers are anchored in the canonical value assembly, not selected
        // from same-name application types or added to the known-type catalog.
        var metadataName = "System.Windows." + providerName;
        var provider = valueType.ContainingAssembly.GetTypeByMetadataName(metadataName) ??
            valueType.ContainingAssembly.ResolveForwardedType(metadataName);
        return provider?.GetMembers(name).OfType<IPropertySymbol>().FirstOrDefault(property =>
            property.IsStatic && !property.IsIndexer && property.SetMethod is null &&
            property.GetMethod?.DeclaredAccessibility == Accessibility.Public &&
            SymbolEqualityComparer.Default.Equals(property.Type, valueType));
    }

    internal static bool IsValue(ISymbol? symbol, Compilation compilation) =>
        symbol is IPropertySymbol property &&
        SymbolEqualityComparer.Default.Equals(property, ResolveMember(compilation, property.ContainingType.Name, property.Name));
}
