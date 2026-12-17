using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;

namespace XamlToCSharpGenerator.WPF.Native;

// An editor query runs during a single non-batched binding pass. The syntax tree supplies
// candidate keys only. The compiler must prove which declaration actually wins at this use.
internal sealed class WpfNativeTemplateQuery(WpfBindingMigrationEdits xml, TextSpan selection, CancellationToken token)
{
    internal sealed record Declaration(string FilePath, string TargetPath, int Line, int Column, string Model);
    internal sealed record Result(TextSpan Span, string Key, string SuppliedModel, Declaration? Definition,
        ImmutableArray<string> CompatibleKeys);

    internal bool CompleteResources { get; init; }
    internal Result? Match { get; private set; }

    internal bool TrySelect(XamlPropertyAssignment assignment, string argument, out TextSpan span)
    {
        span = default;
        if (xml.FindSingleMarkupArgumentSpan(assignment, argument) is not { } key || !key.Contains(selection)) return false;
        span = key;
        return true;
    }

    internal void Record(WpfNativeResourceLookup lookup, XamlObjectNode consumer, XamlPropertyAssignment assignment,
        XamlDocumentModel page, IReadOnlyList<XamlDocumentModel> documents, string key, TextSpan span,
        ITypeSymbol actual, CSharpCompilation compilation)
    {
        var compatible = ImmutableSortedSet.CreateBuilder<string>(StringComparer.Ordinal);
        var resolved = new Dictionary<string, XamlObjectNode?>(StringComparer.Ordinal);
        Declaration? definition = null;
        VisitKeys(page, documents, Visit);
        Match = new Result(span, key, actual.ToDisplayString(), definition, compatible.ToImmutableArray());

        void Visit(XamlDocumentModel document, XamlObjectNode node)
        {
            if (node is { XmlTypeName: "DataTemplate", Key: { Length: > 0 } candidate } &&
                !candidate.StartsWith("{", StringComparison.Ordinal))
            {
                if (!resolved.TryGetValue(candidate, out var winner))
                    resolved.Add(candidate, winner = lookup.FindStableStaticResource(consumer, candidate, assignment));
                if (ReferenceEquals(node, winner) && lookup.TemplateModel(node) is { } expected)
                {
                    if (candidate == key)
                        definition = new Declaration(document.FilePath, document.TargetPath, node.Line, node.Column,
                            expected.ToDisplayString());

                    // TX0234 tolerates possible downcasts. A completion or repair must be safe
                    // for every supplied instance, with no cast or user-defined conversion.
                    var conversion = compilation.ClassifyConversion(actual, expected);
                    if ((conversion.IsIdentity || conversion.IsImplicit && (conversion.IsReference || conversion.IsBoxing)) &&
                        candidate.All(IsKeyCharacter))
                        compatible.Add(candidate);
                }
            }
        }
    }

    internal void RecordResources(XamlDocumentModel page, IReadOnlyList<XamlDocumentModel> documents,
        IReadOnlyList<WpfNativeReferencedResourceDictionary> referenced, TextSpan span, string key,
        Func<string, bool> accepts)
    {
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        VisitKeys(page, documents, Collect);
        foreach (var dictionary in referenced)
            VisitKeys(dictionary.Document, Array.Empty<XamlDocumentModel>(), Collect);
        var compatible = ImmutableArray.CreateBuilder<string>();
        foreach (var candidate in keys)
        {
            token.ThrowIfCancellationRequested();
            if (accepts(candidate)) compatible.Add(candidate);
        }
        Match = new Result(span, key, "", null, compatible.ToImmutable());

        void Collect(XamlDocumentModel _, XamlObjectNode node)
        {
            if (node.Key is { Length: > 0 } candidate && candidate.All(IsKeyCharacter)) keys.Add(candidate);
        }
    }

    private void VisitKeys(XamlDocumentModel page, IReadOnlyList<XamlDocumentModel> documents,
        Action<XamlDocumentModel, XamlObjectNode> collect)
    {
        Visit(page, page.RootObject);
        foreach (var document in documents)
            if (document.IsValid && !string.Equals(page.FilePath, document.FilePath, StringComparison.OrdinalIgnoreCase))
                Visit(document, document.RootObject);

        void Visit(XamlDocumentModel document, XamlObjectNode node)
        {
            token.ThrowIfCancellationRequested();
            if (node.Key is not null) collect(document, node);
            foreach (var child in node.ChildObjects) Visit(document, child);
            foreach (var property in node.PropertyElements)
                foreach (var child in property.ObjectValues) Visit(document, child);
        }
    }

    // Insert only literal tokens that need neither XML nor markup-extension escaping.
    internal static bool IsKeyCharacter(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '-';
}
