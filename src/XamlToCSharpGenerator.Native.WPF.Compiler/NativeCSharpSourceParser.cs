using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace XamlToCSharpGenerator.Native.WPF.Compiler;

internal static class NativeCSharpSourceParser
{
    internal static ImmutableArray<SyntaxTree> Parse(IEnumerable<string> paths, Func<string, SourceText> read,
        CSharpParseOptions options, int maxDegreeOfParallelism, CancellationToken cancellationToken)
    {
        var sources = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (sources.Length < 8 || maxDegreeOfParallelism <= 1)
            return sources.Select(path =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return CSharpSyntaxTree.ParseText(read(path), options, path, cancellationToken);
            }).ToImmutableArray();

        // Keep reads and their failures in source order. Only immutable-text parsing is parallel.
        var texts = new SourceText[sources.Length];
        for (var index = 0; index < sources.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            texts[index] = read(sources[index]);
        }

        var trees = new SyntaxTree[sources.Length];
        Parallel.For(0, sources.Length, new ParallelOptions
        {
            MaxDegreeOfParallelism = maxDegreeOfParallelism,
            CancellationToken = cancellationToken
        }, index => trees[index] = CSharpSyntaxTree.ParseText(texts[index], options, sources[index], cancellationToken));
        return trees.ToImmutableArray();
    }
}
