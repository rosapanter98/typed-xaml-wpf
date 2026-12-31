using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>An exact property token in the supplied XAML snapshot. A null replacement means manual review.</summary>
public sealed record WpfBindingRenameCandidate(TextSpan Span, string OldText, string? NewText,
    string? DiagnosticId, string? Reason, bool IsStock);

/// <summary>Finds exact source edits for a property rename preview in WPF XAML.</summary>
public static class WpfBindingRenameService
{
    /// <summary>Returns a reason to reject the rename, or null for a supported property and identifier.</summary>
    public static string? ValidatePropertyRename(IPropertySymbol property, string newName, Compilation? compilation = null)
    {
        if (property is not { IsStatic: false, IsIndexer: false, DeclaredAccessibility: Accessibility.Public,
                ContainingType.TypeKind: TypeKind.Class } || property.DeclaringSyntaxReferences.Length != 1 ||
            property.DeclaringSyntaxReferences[0].GetSyntax() is not PropertyDeclarationSyntax)
            return "Select a declared public C# instance property.";
        if (string.IsNullOrEmpty(newName) || !SyntaxFacts.IsValidIdentifier(newName) ||
            SyntaxFacts.GetKeywordKind(newName) != SyntaxKind.None || newName[0] == '@')
            return "The rename preview requires a new C# property identifier.";
        if (property.Name != newName)
        {
            for (var type = property.ContainingType; type is not null; type = type.BaseType)
                if (type.Name == newName || type.GetMembers(newName).Length != 0)
                    return "The declared source type already has a member named '" + newName + "'.";

            // A derived receiver may hide the newly named base member, including in a stock Binding.
            if (compilation is not null && !property.ContainingType.IsSealed)
                foreach (var member in compilation.GetSymbolsWithName(newName, SymbolFilter.Member))
                    for (var type = member.ContainingType?.BaseType; type is not null; type = type.BaseType)
                        if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, property.ContainingType.OriginalDefinition))
                            return "A derived type already declares '" + newName + "'.";

        }
        return null;
    }

    // Source-backed project references can supply the model. Require the actual assembly symbol
    // visible to this compilation. Equal names in another solution are insufficient.
    private static bool IsVisible(IPropertySymbol property, Compilation compilation) =>
        SymbolEqualityComparer.Default.Equals(property.ContainingAssembly, compilation.Assembly) ||
        property.DeclaringSyntaxReferences.Length == 1 && compilation.SourceModule.ReferencedAssemblySymbols.Any(
            assembly => SymbolEqualityComparer.Default.Equals(assembly, property.ContainingAssembly));

    /// <summary>Previews typed and ordinary WPF references. Pass the current name to inventory references.</summary>
    public static ImmutableArray<WpfBindingRenameCandidate> PreviewPropertyRename(XamlFileInput input,
        Compilation compilation, IPropertySymbol property, string newName, GeneratorOptions options,
        bool implicitExtensions, CancellationToken cancellationToken) =>
        PreviewPropertyRename(input, compilation, property, newName, options, implicitExtensions,
            cancellationToken, implicitProperties: false);

    internal static ImmutableArray<WpfBindingRenameCandidate> PreviewPropertyRename(XamlFileInput input,
        Compilation compilation, IPropertySymbol property, string newName, GeneratorOptions options,
        bool implicitExtensions, CancellationToken cancellationToken, bool implicitProperties)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (document, diagnostics) = WpfBindingMigrationService.CreateParser(compilation, options).Parse(input);
        if (document is not { IsValid: true } || diagnostics.Any(diagnostic => diagnostic.IsError))
            return ImmutableArray<WpfBindingRenameCandidate>.Empty;

        if (ValidatePropertyRename(property, newName, compilation) is not null)
            return ImmutableArray<WpfBindingRenameCandidate>.Empty;
        return PreviewPropertyRename(input, compilation, property, newName, options, implicitExtensions,
            cancellationToken, document, out _, implicitProperties);
    }

    internal static ImmutableArray<WpfBindingRenameCandidate> PreviewPropertyRename(XamlFileInput input,
        Compilation compilation, IPropertySymbol property, string newName, GeneratorOptions options,
        bool implicitExtensions, CancellationToken cancellationToken, XamlDocumentModel document,
        out ImmutableArray<WpfBindingMigrationFinding> findings, bool implicitProperties = false)
    {
        findings = ImmutableArray<WpfBindingMigrationFinding>.Empty;
        if (compilation.Language != LanguageNames.CSharp || input.SourceItemGroup is not ("Page" or "ApplicationDefinition") ||
            !IsVisible(property, compilation))
            return ImmutableArray<WpfBindingRenameCandidate>.Empty;

        var candidates = ImmutableArray.CreateBuilder<WpfBindingRenameCandidate>();
        foreach (var edit in FindPropertyEdits(input, compilation, property, newName, options, cancellationToken,
                     directOnly: false, implicitExtensions: implicitExtensions, allowSameName: true, implicitProperties: implicitProperties))
            candidates.Add(new WpfBindingRenameCandidate(new TextSpan(edit.Start, edit.OldText.Length),
                edit.OldText, edit.NewText, null, null, IsStock: false));

        var authored = WpfBindingMigrationEdits.TryRead(input.Text, document.XmlNamespaces);
        findings = WpfBindingPathValidator.ClassifyMigrationBindings(document, input.Text, compilation, cancellationToken, Observe);
        return candidates.OrderBy(candidate => candidate.Span.Start).ToImmutableArray();

        void Observe(XamlPropertyAssignment assignment, ITypeSymbol? source, WpfBindingMigrationFinding finding)
        {
            if (authored is null || !WpfBindingPathValidator.TryParseSimplePath(finding.Path, out var segments))
                return;

            for (var index = 0; index < segments.Length; index++)
            {
                if (segments[index].MemberName != property.Name ||
                    authored.FindOrdinaryPathMemberSpan(assignment.Line, assignment.Column, assignment.Value,
                        index, property.Name) is not { } span)
                    continue;

                // The target can be an intermediate segment. Prove the full receiver chain up to that token.
                var prefix = string.Join(".", segments.Take(index + 1).Select(segment => segment.MemberName));
                var resolved = WpfBindingPathValidator.ResolveStableProperty(prefix, source);
                if (resolved is not null &&
                    !SymbolEqualityComparer.Default.Equals(resolved.OriginalDefinition, property.OriginalDefinition))
                    continue;

                var diagnostic = finding.Kind switch
                {
                    WpfBindingMigrationKind.Valid => "TX0701",
                    WpfBindingMigrationKind.Broken => "TX0702",
                    WpfBindingMigrationKind.Convertible => "TX0703",
                    _ => "TX0704"
                };
                var reason = resolved is not null ? null :
                    finding.Kind is WpfBindingMigrationKind.Unverified or WpfBindingMigrationKind.Broken ? finding.Message :
                    "The runtime source could resolve this member to a different property.";
                candidates.Add(new WpfBindingRenameCandidate(span, input.Text.Substring(span.Start, span.Length),
                    resolved is null ? null : newName, diagnostic, reason, IsStock: true));
            }
        }
    }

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
        CancellationToken cancellationToken, bool directOnly, bool implicitExtensions = false, bool allowSameName = false, bool implicitProperties = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (property.IsStatic || property.IsIndexer || !allowSameName && property.Name == newName || string.IsNullOrEmpty(newName) ||
            !IsVisible(property, compilation))
            return ImmutableArray<WpfBindingMigrationEdit>.Empty;

        var escapedName = "@" + newName;
        var token = SyntaxFactory.ParseToken(escapedName);
        if (!token.IsKind(SyntaxKind.IdentifierToken) || token.ContainsDiagnostics ||
            token.Text != escapedName || token.ValueText != newName)
            return ImmutableArray<WpfBindingMigrationEdit>.Empty;

        var replacement = SyntaxFacts.GetKeywordKind(newName) == SyntaxKind.None ? newName : escapedName;
        return WpfBindingReferenceService.FindPropertyReferences(input, compilation, options, cancellationToken,
                directOnly, implicitExtensions, includeProjectReferences:
                    !SymbolEqualityComparer.Default.Equals(property.ContainingAssembly, compilation.Assembly), implicitProperties: implicitProperties)
            .Where(reference => SymbolEqualityComparer.Default.Equals(reference.Property, property.OriginalDefinition))
            .Select(reference => new WpfBindingMigrationEdit(reference.Span.Start,
                input.Text.Substring(reference.Span.Start, reference.Span.Length),
                // DisplayMemberPath uses a CLR name even when C# requires an escaped identifier.
                reference.IsLiteral ? newName : reference.IsEscaped ? escapedName : replacement))
            .ToImmutableArray();
    }
}
