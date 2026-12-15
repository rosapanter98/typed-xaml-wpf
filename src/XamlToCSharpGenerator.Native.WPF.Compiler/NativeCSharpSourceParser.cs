using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using XamlToCSharpGenerator.Build.Tasks;

namespace XamlToCSharpGenerator.Native.WPF.Compiler;

internal static class NativeCSharpSourceParser
{
    internal static ImmutableArray<SyntaxTree> Parse(IEnumerable<string> paths, Func<string, SourceText> read,
        CSharpParseOptions options, CancellationToken cancellationToken) =>
        ParseCore(paths, path => new Input(read(path), null), options, cancellationToken);

    // Keep only immutable, authored input trees from the last request. No generated
    // trees, generators, semantic models, references or compilations survive here.
    internal sealed class WorkerCache
    {
        private const int MaxFiles = 4096;
        private const int MaxCharacters = 4 * 1024 * 1024;
        private readonly Dictionary<string, (string Hash, SyntaxTree Tree)> previous = new(StringComparer.Ordinal);
        private Encoding? priorEncoding;
        private SourceHashAlgorithm priorChecksum;

        internal ImmutableArray<SyntaxTree> Parse(IEnumerable<string> paths, Func<string, Stream> openVerified,
            Func<string, string> snapshotHash, Encoding? encoding, SourceHashAlgorithm checksum,
            CSharpParseOptions options, CancellationToken cancellationToken)
        {
            var compatible = Equals(priorEncoding, encoding) && priorChecksum == checksum;
            var trees = ParseCore(paths, Read, options, cancellationToken);
            previous.Clear();
            priorEncoding = encoding;
            priorChecksum = checksum;
            var remaining = MaxCharacters;
            foreach (var tree in trees)
            {
                if (previous.Count >= MaxFiles) break;
                var hash = snapshotHash(tree.FilePath);
                if (hash.Length != 64 || tree.Length > remaining) continue;
                remaining -= tree.Length;
                previous.Add(tree.FilePath, (hash, tree));
            }
            return trees;

            Input Read(string path)
            {
                // OpenInput verifies the file against this request's SHA-256 before
                // reuse. A changed or missing file must still fail, even on a hit.
                using var stream = openVerified(path);
                if (compatible && previous.TryGetValue(path, out var entry) &&
                    entry.Hash == snapshotHash(path) && options.Equals(entry.Tree.Options))
                    return new Input(null, entry.Tree);
                return new Input(SourceText.From(stream, encoding, checksum, throwIfBinaryDetected: true), null);
            }
        }
    }

    private readonly record struct Input(SourceText? Text, SyntaxTree? Tree)
    {
        internal SyntaxTree Parse(string path, CSharpParseOptions options, CancellationToken token) =>
            Tree ?? CSharpSyntaxTree.ParseText(Text!, options, path, token);
    }

    private static ImmutableArray<SyntaxTree> ParseCore(IEnumerable<string> paths, Func<string, Input> read,
        CSharpParseOptions options, CancellationToken cancellationToken)
    {
        var sources = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // Large projects can verify and parse independent snapshots together. The batch
        // yields trees and rethrows read failures in the original source order.
        if (sources.Length < 8 || NativeFileBatch.CanParallelize(sources.Length) || Environment.ProcessorCount == 1)
            return NativeFileBatch.Process(sources, path =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return read(path).Parse(path, options, cancellationToken);
            }).ToImmutableArray();

        // For smaller projects keep reads sequential and parallelize just the parsing.
        var inputs = new Input[sources.Length];
        for (var index = 0; index < sources.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            inputs[index] = read(sources[index]);
        }

        var trees = new SyntaxTree[sources.Length];
        Parallel.For(0, sources.Length, new ParallelOptions
        {
            MaxDegreeOfParallelism = NativeFileBatch.WorkerLimit(sources.Length),
            CancellationToken = cancellationToken
        }, index => trees[index] = inputs[index].Parse(sources[index], options, cancellationToken));
        return trees.ToImmutableArray();
    }
}
