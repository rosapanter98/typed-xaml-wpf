using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Emission;

namespace XamlToCSharpGenerator.WPF.Binding;

/// <summary>
/// Resolves XAML root base types before binding cross-file uses of their classes.
/// The temporary partial declarations belong only to the semantic compilation;
/// the normal WPF emitter supplies the real partial declarations to the build.
/// </summary>
internal static class WpfXamlCompilationAugmenter
{
    internal static Compilation Prepare(Compilation compilation, ImmutableArray<XamlDocumentModel> documents,
        CancellationToken cancellationToken)
    {
        if (compilation is not CSharpCompilation) return compilation;

        var xmlns = XmlnsDefinitionCache.GetOrBuildXmlnsDefinitionMap(compilation);
        var declarations = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var document in documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!document.IsValid || document.ClassFullName is null) continue;
            var classSymbol = compilation.GetTypeByMetadataName(document.ClassFullName);
            if (classSymbol is not null)
            {
                // Preserve explicit C# inheritance; an ancestor's XAML declaration
                // is sufficient to complete an existing C# subclass chain.
                if (classSymbol.ContainingType is not null || classSymbol.TypeKind != TypeKind.Class ||
                    classSymbol.TypeParameters.Length != 0 ||
                    classSymbol.BaseType is { SpecialType: not SpecialType.System_Object }) continue;
            }

            var context = new BindingContext(document, compilation, xmlns,
                ImmutableArray.CreateBuilder<DiagnosticInfo>(), false, false, false);
            var root = document.RootObject;
            var baseType = TypeResolver.ResolveTypeSymbol(root.XmlNamespace, root.XmlTypeName, root.TypeArguments, context);
            if (baseType is null || SymbolEqualityComparer.Default.Equals(baseType, classSymbol)) continue;

            var source = new StringBuilder();
            var namespaceName = classSymbol?.ContainingNamespace.ToDisplayString() ?? document.ClassNamespace;
            if (!string.IsNullOrEmpty(namespaceName)) source.Append("namespace ").Append(namespaceName).Append(" { ");
            source.Append("partial class ").Append(CodeGenUtilities.EscapeIdentifier(classSymbol?.Name ?? document.ClassName))
                .Append(" : ").Append(baseType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Append(" { }");
            if (!string.IsNullOrEmpty(namespaceName)) source.Append(" }");
            declarations[document.ClassFullName] = source.ToString();
        }
        if (declarations.Count == 0) return compilation;

        CSharpParseOptions? parseOptions = null;
        foreach (var tree in compilation.SyntaxTrees)
        {
            parseOptions = tree.Options as CSharpParseOptions;
            if (parseOptions is not null) break;
        }
        var text = string.Join("\n", declarations.Values);
        var syntaxTree = CSharpSyntaxTree.ParseText(text, parseOptions,
            path: "__WXSG_SemanticBaseTypes.g.cs", cancellationToken: cancellationToken);
        return compilation.AddSyntaxTrees(syntaxTree);
    }
}
