using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace XamlToCSharpGenerator.WPF.Binding;

// AddSyntaxTrees creates new source symbols. Conversion operands must belong to
// that same snapshot, while referenced types must retain their original identity.
internal static class WpfValidationTargetTypes
{
    internal static bool TryMap(ITypeSymbol type, Compilation original, Compilation validation, out ITypeSymbol mapped)
    {
        mapped = type;
        try { return Map(type, out mapped); }
        catch (ArgumentException) { mapped = type; return false; }

        bool Map(ITypeSymbol current, out ITypeSymbol result, bool decorateTuple = true)
        {
            result = current;
            if (current.TypeKind is TypeKind.Error or TypeKind.Pointer or TypeKind.FunctionPointer) return false;
            if (current is ITypeParameterSymbol parameter)
            {
                if (!Owned(parameter)) return true;
                if (Declaration(parameter) is not ITypeParameterSymbol rebound) return false;
                result = rebound.WithNullableAnnotation(parameter.NullableAnnotation);
                return true;
            }
            if (current is IArrayTypeSymbol array)
            {
                if (!Map(array.ElementType, out var element)) return false;
                if (ReferenceEquals(element, array.ElementType)) return true;
                // Public Roslyn creation APIs do not preserve these CLR shapes.
                if (array.Rank == 1 && !array.IsSZArray || !array.Sizes.IsDefaultOrEmpty ||
                    !array.LowerBounds.IsDefaultOrEmpty || !array.CustomModifiers.IsDefaultOrEmpty) return false;
                result = validation.CreateArrayTypeSymbol(element, array.Rank, array.ElementNullableAnnotation)
                    .WithNullableAnnotation(array.NullableAnnotation);
                return true;
            }
            if (current is not INamedTypeSymbol named) return true;
            if (named.IsUnboundGenericType) return false;
            if (named.IsTupleType && decorateTuple)
            {
                var underlying = named.TupleUnderlyingType;
                if (underlying is null || !Map(underlying, out var rebound, decorateTuple: false) ||
                    rebound is not INamedTypeSymbol namedUnderlying) return false;
                if (ReferenceEquals(underlying, namedUnderlying)) return true;
                // Preserve the original ValueTuple definition as well as source
                // arguments: element-only creation can select a same-name shadow.
                var names = named.TupleElements.Select(field => field.IsExplicitlyNamedTupleElement ? field.Name : null).ToImmutableArray();
                var locations = named.TupleElements.Select(field => field.Locations.FirstOrDefault()).ToImmutableArray();
                var annotations = named.TupleElements.Select(field => field.NullableAnnotation).ToImmutableArray();
                result = validation.CreateTupleTypeSymbol(namedUnderlying, names, locations, annotations)
                    .WithNullableAnnotation(named.NullableAnnotation);
                return true;
            }

            var definition = named.OriginalDefinition;
            var mappedDefinition = definition;
            var needsReconstruction = false;
            if (!Owned(definition) && named.ContainingType is null && named.TypeArguments.IsDefaultOrEmpty) return true;
            if (Owned(definition))
            {
                if (Declaration(definition) is not INamedTypeSymbol rebound) return false;
                mappedDefinition = rebound.OriginalDefinition;
                needsReconstruction = true;
            }
            INamedTypeSymbol? containing = null;
            if (named.ContainingType is { } originalContaining)
            {
                if (!Map(originalContaining, out var rebound) || rebound is not INamedTypeSymbol namedContaining) return false;
                containing = namedContaining;
                needsReconstruction |= !ReferenceEquals(containing, originalContaining);
            }
            var arguments = ImmutableArray.CreateBuilder<ITypeSymbol>(named.TypeArguments.Length);
            foreach (var argument in named.TypeArguments)
            {
                if (!Map(argument, out var rebound)) return false;
                needsReconstruction |= !ReferenceEquals(rebound, argument);
                arguments.Add(rebound);
            }
            if (!needsReconstruction) return true;

            var selected = mappedDefinition;
            if (containing is not null)
            {
                var candidates = containing.GetTypeMembers(definition.Name, definition.Arity)
                    .Where(candidate => SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, mappedDefinition)).ToArray();
                if (candidates.Length != 1) return false;
                selected = candidates[0];
            }
            if (selected.Arity != arguments.Count) return false;
            result = (arguments.Count == 0 ? selected : selected.ConstructedFrom.Construct(
                arguments.ToImmutable(), named.TypeArgumentNullableAnnotations)).WithNullableAnnotation(named.NullableAnnotation);
            return true;
        }

        bool Owned(ISymbol symbol) => SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, original.Assembly);

        ISymbol? Declaration(ISymbol symbol)
        {
            foreach (var reference in symbol.DeclaringSyntaxReferences)
            {
                // Paths/names are not identity: use the exact unchanged declaration tree.
                if (!original.SyntaxTrees.Any(tree => ReferenceEquals(tree, reference.SyntaxTree)) ||
                    !validation.SyntaxTrees.Any(tree => ReferenceEquals(tree, reference.SyntaxTree))) continue;
                return validation.GetSemanticModel(reference.SyntaxTree).GetDeclaredSymbol(reference.GetSyntax());
            }
            return null;
        }
    }
}
