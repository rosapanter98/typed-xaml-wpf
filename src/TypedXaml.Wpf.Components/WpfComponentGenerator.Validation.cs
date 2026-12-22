using System.Text;
using Microsoft.CodeAnalysis;

namespace TypedXaml.Wpf.Components;

public sealed partial class WpfComponentGenerator
{
    private sealed class StateStorage(ISymbol source, ITypeSymbol type, string name)
    {
        public ISymbol Source { get; } = source;
        public ITypeSymbol Type { get; } = type;
        public string Name { get; } = name;
        public bool IsPartial => Source is IPropertySymbol;
    }

    private static bool HasValidationRule(ISymbol symbol, INamedTypeSymbol? validationAttribute) =>
        validationAttribute is not null && symbol.GetAttributes().Any(a =>
            a.AttributeClass is { } type && Inherits(type, validationAttribute));
}
