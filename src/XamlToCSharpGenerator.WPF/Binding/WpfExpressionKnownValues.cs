using System.Linq;
using Microsoft.CodeAnalysis;

namespace XamlToCSharpGenerator.WPF.Binding;

// Fixed WPF values only: arbitrary static getters have no observation contract.
internal static class WpfExpressionKnownValues
{
    internal static string? ProviderName(string qualifier) => qualifier switch
    {
        "FontWeights" or "System.Windows.FontWeights" or "global::System.Windows.FontWeights" => "FontWeights",
        "FontStyles" or "System.Windows.FontStyles" or "global::System.Windows.FontStyles" => "FontStyles",
        "Brushes" or "System.Windows.Media.Brushes" or "global::System.Windows.Media.Brushes" => "Brushes",
        _ => null
    };

    internal static IPropertySymbol? ResolveMember(Compilation compilation, string providerName, string name)
    {
        var (valueNamespace, valueTypeName) = providerName switch
        {
            "FontWeights" => ("System.Windows", "FontWeight"),
            "FontStyles" => ("System.Windows", "FontStyle"),
            "Brushes" => ("System.Windows.Media", "SolidColorBrush"),
            _ => (null, null)
        };
        if (valueNamespace is null || valueTypeName is null ||
            !WpfKnownTypeResolver.TryResolve(valueNamespace, valueTypeName, compilation, out var valueType) || valueType is null)
            return null;
        // Providers are anchored in the canonical value assembly, not selected
        // from same-name application types or added to the known-type catalog.
        var metadataName = valueNamespace + "." + providerName;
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
