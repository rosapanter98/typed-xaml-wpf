using System;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Parsing;

// Only the physical companion file can supply a view. Never guess a CLR namespace
// from folders, the assembly name, or an unrelated type with the same short name.
internal static class WpfCompactViewClass
{
    private static readonly ConditionalWeakTable<Compilation, ILookup<string, SyntaxTree>> CodeBehind = new();

    internal static void AddParserDiagnostics(ImmutableArray<DiagnosticInfo>.Builder diagnostics,
        ImmutableArray<DiagnosticInfo> parsed, XamlDocumentModel? document)
    {
        // The shared parser diagnoses missing x:Class before framework enrichers run.
        // The Native class check below owns this diagnostic for compact view roots.
        foreach (var diagnostic in parsed)
            if (diagnostic.Id != "AXSG0002" || document is null || !Supports(document.RootObject))
                diagnostics.Add(diagnostic);
    }

    internal static DiagnosticInfo MissingClass(XamlDocumentModel document) =>
        new("TX0236", "Cannot infer x:Class. Declare it explicitly or provide one matching partial view in " +
            System.IO.Path.GetFileName(document.FilePath) + ".cs.", document.FilePath,
            document.RootObject.Line, document.RootObject.Column, true);

    internal static bool Supports(XamlObjectNode root) =>
        root.XmlNamespace == WpfXmlNamespaces.Presentation && root.XmlTypeName is "Window" or "UserControl" or "Page";

    private static ILookup<string, SyntaxTree> Companions(Compilation compilation) =>
        CodeBehind.GetValue(compilation, static c => c.SyntaxTrees
            .Where(t => t.FilePath.EndsWith(".xaml.cs", StringComparison.OrdinalIgnoreCase))
            .ToLookup(t => t.FilePath.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase));

    internal static bool HasCompanion(Compilation compilation, string path) =>
        Companions(compilation).Contains(path.Replace('\\', '/') + ".cs");

    internal static INamedTypeSymbol? Find(Compilation compilation, XamlDocumentModel document)
    {
        var lookup = Companions(compilation);
        var name = document.RootObject.XmlTypeName;
        var expected = compilation.GetTypeByMetadataName((name == "Window" ? "System.Windows." : "System.Windows.Controls.") + name);
        if (expected is null) return null;

        INamedTypeSymbol? result = null;
        foreach (var tree in lookup[document.FilePath.Replace('\\', '/') + ".cs"])
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var declaration in tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (!declaration.Modifiers.Any(SyntaxKind.PartialKeyword) || declaration.Modifiers.Any(SyntaxKind.FileKeyword) ||
                    model.GetDeclaredSymbol(declaration) is not INamedTypeSymbol
                        { ContainingType: null, Arity: 0, IsStatic: false, IsAbstract: false } type ||
                    !SymbolEqualityComparer.Default.Equals(expected, type.BaseType) ||
                    type.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal)) continue;
                if (result is not null && !SymbolEqualityComparer.Default.Equals(result, type)) return null;
                result = type;
            }
        }
        return result;
    }
}
