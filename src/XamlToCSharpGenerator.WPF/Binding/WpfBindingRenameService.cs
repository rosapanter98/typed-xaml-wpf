using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>Finds exact source edits for a property rename preview in typed WPF XAML.</summary>
public static class WpfBindingRenameService
{
    /// <summary>Finds direct inline bindings to the selected source property before it is renamed.</summary>
    /// <remarks><paramref name="newName"/> is the logical C# property name, without identifier escaping.
    /// The edits are valid only for the supplied XAML text and do not describe other binding forms.</remarks>
    public static ImmutableArray<WpfBindingMigrationEdit> FindDirectPropertyEdits(XamlFileInput input,
        Compilation compilation, IPropertySymbol property, string newName, GeneratorOptions options,
        CancellationToken cancellationToken) =>
        FindPropertyEdits(input, compilation, property, newName, options, cancellationToken, directOnly: true);

    /// <summary>Finds references to the selected property in inline typed paths and reactive expressions.</summary>
    public static ImmutableArray<WpfBindingMigrationEdit> FindPropertyEdits(XamlFileInput input,
        Compilation compilation, IPropertySymbol property, string newName, GeneratorOptions options,
        CancellationToken cancellationToken) =>
        FindPropertyEdits(input, compilation, property, newName, options, cancellationToken, directOnly: false);

    internal static ImmutableArray<WpfBindingMigrationEdit> FindPropertyEdits(XamlFileInput input,
        Compilation compilation, IPropertySymbol property, string newName, GeneratorOptions options,
        CancellationToken cancellationToken, bool directOnly, bool implicitExtensions = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (property.IsStatic || property.IsIndexer || property.Name == newName || string.IsNullOrEmpty(newName) ||
            !SymbolEqualityComparer.Default.Equals(property.ContainingAssembly, compilation.Assembly))
            return ImmutableArray<WpfBindingMigrationEdit>.Empty;

        var escapedName = "@" + newName;
        var token = SyntaxFactory.ParseToken(escapedName);
        if (!token.IsKind(SyntaxKind.IdentifierToken) || token.ContainsDiagnostics ||
            token.Text != escapedName || token.ValueText != newName)
            return ImmutableArray<WpfBindingMigrationEdit>.Empty;

        var replacement = SyntaxFacts.GetKeywordKind(newName) == SyntaxKind.None ? newName : escapedName;
        return WpfBindingReferenceService.FindPropertyReferences(input, compilation, options, cancellationToken,
                directOnly, implicitExtensions)
            .Where(reference => SymbolEqualityComparer.Default.Equals(reference.Property, property.OriginalDefinition))
            .Select(reference => new WpfBindingMigrationEdit(reference.Span.Start,
                input.Text.Substring(reference.Span.Start, reference.Span.Length),
                reference.IsEscaped ? escapedName : replacement))
            .ToImmutableArray();
    }
}
