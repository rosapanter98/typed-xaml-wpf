using Microsoft.CodeAnalysis;

namespace TypedXaml.Wpf.Core.Native;

// Read the component generator's notification graph from the same Roslyn snapshot as the binding.
internal static class WpfRefreshDetails
{
    internal static string? ForProperty(IPropertySymbol property) =>
        ForProperty(property.ContainingType, property.Name);

    internal static string? ForProperty(INamedTypeSymbol owner, string member)
    {
        foreach (var attribute in owner.GetAttributes())
            if (attribute.AttributeClass is { Name: "GeneratedRefreshAttribute" } type &&
                SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, owner.ContainingAssembly) &&
                type.ToDisplayString() == "TypedXaml.Wpf.GeneratedRefreshAttribute" &&
                attribute.ConstructorArguments.Length == 2 &&
                attribute.ConstructorArguments[0].Value is string name && name == member &&
                attribute.ConstructorArguments[1].Value is string message)
                return message;
        return null;
    }
}
