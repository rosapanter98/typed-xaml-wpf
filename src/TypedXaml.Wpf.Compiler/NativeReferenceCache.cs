using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.Build.Tasks;

namespace TypedXaml.Wpf.Compiler;

// One worker handles one request at a time. Keep only the previous request's
// single-module images. Roslyn can reuse their parsed metadata across compilations.
internal sealed class NativeReferenceCache
{
    private const int MaxFiles = 1024;
    private const int MaxBytes = 32 * 1024 * 1024;
    private sealed record Entry(PortableExecutableReference Reference, string Hash, int Length);
    private Entry?[] previous = [];

    internal ImmutableArray<PortableExecutableReference> Read<T>(IReadOnlyList<T> items,
        Func<T, (string Path, MetadataReferenceProperties Properties)> describe, CancellationToken cancellationToken)
    {
        // Preserve duplicate references, their order and each instance's aliases.
        var next = new Entry?[Math.Min(MaxFiles, items.Count)];
        long remaining = MaxBytes;
        var indices = Enumerable.Range(0, items.Count).ToArray();
        var result = NativeFileBatch.Process(indices, ReadOne).ToImmutableArray();
        previous = next;
        return result;

        PortableExecutableReference ReadOne(int index)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (path, properties) = describe(items[index]);
            if (index >= next.Length) return MetadataReference.CreateFromFile(path, properties);
            using var stream = NativeInputFile.OpenRead(path);
            var size = stream.Length;
            if (size > MaxBytes || Interlocked.Add(ref remaining, -size) < 0)
                return MetadataReference.CreateFromFile(path, properties);

            if (index < previous.Length && previous[index] is { } prior && prior.Length == size &&
                prior.Reference.FilePath == path && prior.Reference.Properties.Equals(properties) &&
                NativeFileBatch.Hash(stream) == prior.Hash)
            {
                next[index] = prior;
                return prior.Reference;
            }

            // Parse exactly the bytes whose digest will be checked next time.
            // Do not retain a stream or rely on a file length/timestamp pair.
            stream.Position = 0;
            var bytes = new byte[(int)size];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) return MetadataReference.CreateFromFile(path, properties);
            var image = ImmutableCollectionsMarshal.AsImmutableArray(bytes);
            if (!IsSingleModule(image)) return MetadataReference.CreateFromFile(path, properties);
            var reference = MetadataReference.CreateFromImage(image, properties, filePath: path);
            next[index] = new Entry(reference, Convert.ToHexString(SHA256.HashData(bytes)), bytes.Length);
            return reference;
        }
    }

    private static bool IsSingleModule(ImmutableArray<byte> image)
    {
        // File-based Roslyn references can resolve additional modules relative to
        // the manifest. Leave those and malformed inputs on the original route.
        try
        {
            using var reader = new PEReader(image);
            return reader.HasMetadata && reader.GetMetadataReader() is { IsAssembly: true, AssemblyFiles.Count: 0 };
        }
        catch (BadImageFormatException) { return false; }
    }
}
