using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Framework;
using XamlToCSharpGenerator.WPF.Native;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>Finds exact source edits for a property rename preview in typed WPF XAML.</summary>
public static class WpfBindingRenameService
{
    /// <summary>Finds direct inline bindings to the selected source property before it is renamed.</summary>
    /// <remarks><paramref name="newName"/> is the logical C# property name, without identifier escaping.
    /// The edits are valid only for the supplied XAML text and do not describe other binding forms.</remarks>
    public static ImmutableArray<WpfBindingMigrationEdit> FindDirectPropertyEdits(XamlFileInput input,
        Compilation compilation, IPropertySymbol property, string newName, GeneratorOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var declarations = property.DeclaringSyntaxReferences;
        if (compilation.Language != LanguageNames.CSharp || input.SourceItemGroup is not ("Page" or "ApplicationDefinition") ||
            property.IsStatic || property.IsIndexer || property.Name == newName || string.IsNullOrEmpty(newName) ||
            declarations.Length != 1 ||
            !compilation.ContainsSyntaxTree(declarations[0].SyntaxTree) ||
            declarations[0].GetSyntax(cancellationToken) is not PropertyDeclarationSyntax propertySyntax ||
            !SymbolEqualityComparer.Default.Equals(property.OriginalDefinition,
                compilation.GetSemanticModel(declarations[0].SyntaxTree).GetDeclaredSymbol(propertySyntax, cancellationToken)))
            return ImmutableArray<WpfBindingMigrationEdit>.Empty;

        var escapedName = "@" + newName;
        var token = SyntaxFactory.ParseToken(escapedName);
        if (!token.IsKind(SyntaxKind.IdentifierToken) || token.ContainsDiagnostics ||
            token.Text != escapedName || token.ValueText != newName)
            return ImmutableArray<WpfBindingMigrationEdit>.Empty;

        var parserSettings = WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options);
        if (WpfBindingMigrationEdits.TryRead(input.Text, parserSettings.GlobalXmlnsPrefixes) is not { } authored)
            return ImmutableArray<WpfBindingMigrationEdit>.Empty;

        var replacement = SyntaxFacts.GetKeywordKind(newName) == SyntaxKind.None ? newName : escapedName;
        var edits = ImmutableArray.CreateBuilder<WpfBindingMigrationEdit>();
        WpfNativeBindingCompiler.CollectPathMembers(input, compilation, options, namespaceOnly: false,
            new WpfNativePathQuery { RecordDirectProperty = RecordDirectProperty }, cancellationToken);
        return edits.Distinct().OrderBy(edit => edit.Start).ToImmutableArray();

        void RecordDirectProperty(XamlPropertyAssignment assignment, Compilation pathCompilation, IPropertySymbol boundProperty)
        {
            if (boundProperty.Name != property.Name || !pathCompilation.ContainsSyntaxTree(declarations[0].SyntaxTree))
                return;

            // Native validation uses a compilation augmented with a synthetic accessor tree.
            // Rebind the selected declaration there before comparing source symbols.
            var target = pathCompilation.GetSemanticModel(declarations[0].SyntaxTree)
                .GetDeclaredSymbol(propertySyntax, cancellationToken);
            if (SymbolEqualityComparer.Default.Equals(boundProperty.OriginalDefinition, target) &&
                authored.PlanTypo(assignment.Line, assignment.Column, assignment.Value, 0, property.Name, replacement) is { } plan)
                edits.AddRange(plan.Edits);
        }
    }
}
