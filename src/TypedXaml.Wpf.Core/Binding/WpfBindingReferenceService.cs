using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;

namespace TypedXaml.Wpf.Core.Binding;

/// <summary>A property declaration in the caller's compilation and its exact token in the authored XAML.</summary>
public sealed record WpfBindingPropertyReference(TextSpan Span, IPropertySymbol Property)
{
    internal bool IsEscaped { get; init; }
    internal bool IsLiteral { get; init; }
}

// Handler methods participate in navigation and Quick Info, never property rename edits.
internal readonly record struct WpfFormHandlerReference(TextSpan ValueSpan, TextSpan MethodSpan, IMethodSymbol Method);

internal readonly record struct WpfNamedElementReference(TextSpan Usage, TextSpan Declaration, string Name);

// Keep the authored generic control separate from the generated subclass used by BAML.
internal readonly record struct WpfGenericTypeReference(TextSpan Directive, TextSpan Argument,
    INamedTypeSymbol Control, ITypeSymbol Type, bool Inferred);

/// <summary>Resolves property references in Native typed binding paths and reactive expressions.</summary>
public static class WpfBindingReferenceService
{
    /// <summary>Returns verified source property references in this XAML snapshot, in document order.</summary>
    public static ImmutableArray<WpfBindingPropertyReference> FindPropertyReferences(XamlFileInput input,
        Compilation compilation, GeneratorOptions options, CancellationToken cancellationToken) =>
        FindPropertyReferences(input, compilation, options, cancellationToken, directOnly: false);

    /// <summary>Returns references in an editor snapshot using the project's markup extension setting.</summary>
    public static ImmutableArray<WpfBindingPropertyReference> FindPropertyReferences(XamlFileInput input,
        Compilation compilation, GeneratorOptions options, bool implicitExtensions, CancellationToken cancellationToken) =>
        FindPropertyReferences(input, compilation, options, cancellationToken, directOnly: false, implicitExtensions);

    /// <summary>Returns verified {tx:Loc}/{Loc} localization references in this XAML snapshot, in document order.</summary>
    public static ImmutableArray<WpfLocalizationReference> FindLocalizationReferences(XamlFileInput input,
        Compilation compilation, GeneratorOptions options, bool implicitExtensions = false,
        CancellationToken cancellationToken = default)
    {
        var localizations = ImmutableArray.CreateBuilder<WpfLocalizationReference>();
        _ = FindPropertyReferences(input, compilation, options, cancellationToken, directOnly: false,
            implicitExtensions: implicitExtensions, localizations: localizations);
        return localizations.Distinct().OrderBy(item => item.KeySpan.Start).ToImmutableArray();
    }

    internal static ImmutableArray<WpfBindingPropertyReference> FindPropertyReferences(XamlFileInput input,
        Compilation compilation, GeneratorOptions options, CancellationToken cancellationToken, bool directOnly,
        bool implicitExtensions = false, bool includeProjectReferences = false, bool implicitProperties = false,
        bool includeDeferredImages = false, ImmutableArray<WpfBindingExplanation>.Builder? explanations = null,
        bool directTwoWayBindings = false, ImmutableArray<WpfLocalizationReference>.Builder? localizations = null,
        bool supportsEditor36 = true, bool supportsGrid37 = true, bool supportsEditor37 = true, bool supportsEditor38 = true,
        bool supportsGrid39 = true, bool supportsEditor39 = true, ImmutableArray<WpfFormHandlerReference>.Builder? handlers = null,
        ImmutableArray<WpfNotificationCorrection>.Builder? notifications = null, bool supportsEditor310 = true,
        ImmutableArray<WpfGenericTypeReference>.Builder? genericTypes = null, bool supportsEditor311 = true,
        ImmutableArray<WpfNamedElementReference>.Builder? namedElements = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (compilation.Language != LanguageNames.CSharp || input.SourceItemGroup is not ("Page" or "ApplicationDefinition"))
            return ImmutableArray<WpfBindingPropertyReference>.Empty;

        var settings = WpfFrameworkProfile.Instance.BuildParserSettings(compilation, options);
        if (WpfBindingMigrationEdits.TryRead(input.Text, settings.GlobalXmlnsPrefixes) is not { } authored)
            return ImmutableArray<WpfBindingPropertyReference>.Empty;

        var dictionary = !directOnly && authored.Root.Name == XName.Get("ResourceDictionary", WpfXmlNamespaces.Presentation) &&
            authored.Root.Attribute(XName.Get("Class", WpfXmlNamespaces.Xaml)) is null;
        var references = ImmutableArray.CreateBuilder<WpfBindingPropertyReference>();
        var models = new Dictionary<SyntaxTree, SemanticModel>();
        var query = new WpfNativePathQuery
        {
            Explanations = explanations,
            SupportsEditor36 = supportsEditor36,
            SupportsGrid37 = supportsGrid37,
            SupportsEditor37 = supportsEditor36 && supportsEditor37,
            SupportsEditor38 = supportsEditor38,
            SupportsGrid39 = supportsGrid39,
            SupportsEditor39 = supportsEditor39,
            SupportsEditor310 = supportsEditor310,
            SupportsEditor311 = supportsEditor311,
            DirectTwoWayBindings = directTwoWayBindings,
            RecordPathProperty = RecordPath,
            RecordNamedElement = !supportsEditor311 || namedElements is null ? null : (assignment, name) =>
            {
                if (authored.FindElementNameSpan(assignment, name.Name) is { } usage &&
                    authored.FindAttributeValueSpan(name.Line, name.Column) is { } declaration)
                    namedElements.Add(new WpfNamedElementReference(usage, declaration, name.Name));
            },
            // Keep WPF paths out of typed rename edits. Stock Binding has its own rename checks.
            RecordImageProperty = includeDeferredImages ? RecordImage : null,
            RecordExpressionProperty = directOnly ? null : RecordExpression,
            RecordLiteralProperty = directOnly ? null : RecordLiteral,
            RecordLocalization = supportsEditor36 && localizations is not null ? RecordLocalization : null,
            RecordHandler = supportsEditor39 && handlers is not null ? RecordHandler : null,
            RecordGenericType = !supportsEditor310 || genericTypes is null ? null : (line, column, control) =>
                authored.RecordGenericType(line, column, control, genericTypes),
            RecordMissingNotification = !supportsEditor310 || notifications is null ? null : (line, column, source, computed) =>
            {
                if (authored.FindAttributeValueSpan(line, column) is { } value)
                    notifications.Add(new WpfNotificationCorrection(value, source, computed));
            }
        };
        WpfNativeBindingCompiler.CollectPathMembers(input, compilation, options, dictionary, query, cancellationToken,
            implicitProperties: implicitProperties, implicitExtensions: implicitExtensions);
        return references.Distinct().OrderBy(reference => reference.Span.Start).ToImmutableArray();

        void RecordHandler(XamlPropertyAssignment assignment, string rawToken, IMethodSymbol method)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (authored.FindAttributeValueSpan(assignment, new TextSpan(0, assignment.Value.Length)) is { } value &&
                authored.FindSingleMarkupArgumentSpan(assignment, rawToken, trimKey: true) is { } name)
                handlers!.Add(new WpfFormHandlerReference(value, name, method));
        }

        void RecordLocalization(XamlPropertyAssignment assignment, string rawToken, INamedTypeSymbol sourceType,
            IPropertySymbol property)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (authored.FindAttributeValueSpan(assignment, new TextSpan(0, assignment.Value.Length)) is not { } valueSpan ||
                authored.FindSingleMarkupArgumentSpan(assignment, rawToken, trimKey: true) is not { } keySpan)
                return;
            var defaultValue = WpfNativeLocalization.TryExtractDefaultLiteral(property, cancellationToken);
            localizations!.Add(new WpfLocalizationReference(valueSpan, keySpan, sourceType, property, property.Name, defaultValue));
        }

        void RecordPath(XamlPropertyAssignment assignment, int index, int count, IPropertySymbol property)
        {
            if ((!directOnly || count == 1) && authored.TryGetVerifiedPathMember(assignment.Line, assignment.Column,
                    assignment.Value, index, property.Name, out var span, out _, out var token, allowAsync: !directOnly))
                Record(span, property, token.Text.StartsWith("@", StringComparison.Ordinal));
        }

        void RecordImage(XamlPropertyAssignment source, IPropertySymbol property)
        {
            if (authored.FindOrdinaryPathMemberSpan(source.Line, source.Column, source.Value, 0, property.Name) is { } span)
                Record(span, property, escaped: false);
        }

        void RecordExpression(XamlPropertyAssignment assignment, TextSpan decodedSpan, IPropertySymbol property)
        {
            if (authored.FindAttributeValueSpan(assignment, decodedSpan) is { } span)
                Record(span, property, assignment.Value[decodedSpan.Start] == '@');
        }

        void RecordLiteral(XamlPropertyAssignment assignment, TextSpan decodedSpan, IPropertySymbol property)
        {
            if (authored.FindAttributeValueSpan(assignment, decodedSpan) is { } span)
                Record(span, property, escaped: false, literal: true);
        }

        void Record(TextSpan span, IPropertySymbol property, bool escaped, bool literal = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Linked files can share syntax trees across assemblies. An external property
            // must never be rebound against a local declaration with the same source tree.
            property = property.OriginalDefinition;
            if (!property.ContainingAssembly.Identity.Equals(compilation.Assembly.Identity))
            {
                if (includeProjectReferences && !property.IsStatic && !property.IsIndexer &&
                    property.DeclaringSyntaxReferences.Length == 1 &&
                    compilation.SourceModule.ReferencedAssemblySymbols.Any(assembly =>
                        SymbolEqualityComparer.Default.Equals(assembly, property.ContainingAssembly)))
                    references.Add(new WpfBindingPropertyReference(span, property) { IsEscaped = escaped, IsLiteral = literal });
                return;
            }

            // Strip the compiler's synthetic accessors from local declarations.
            var declarations = property.DeclaringSyntaxReferences;
            if (property.IsStatic || property.IsIndexer || declarations.Length != 1 ||
                !compilation.ContainsSyntaxTree(declarations[0].SyntaxTree) ||
                declarations[0].GetSyntax(cancellationToken) is not PropertyDeclarationSyntax declaration)
                return;

            if (!models.TryGetValue(declaration.SyntaxTree, out var model))
                models.Add(declaration.SyntaxTree, model = compilation.GetSemanticModel(declaration.SyntaxTree));
            if (model.GetDeclaredSymbol(declaration, cancellationToken) is { } sourceProperty)
                references.Add(new WpfBindingPropertyReference(span, sourceProperty) { IsEscaped = escaped, IsLiteral = literal });
        }
    }
}
