using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace XamlToCSharpGenerator.Build.Tasks;

// The compiler, build task, migration tool and recovery harness share this file.
// Bound concurrent disk access per project and preserve the first failure in input order.
internal static class NativeFileBatch
{
    internal static bool CanParallelize(int count) => count >= 128 && Environment.ProcessorCount > 1;

    internal static int WorkerLimit(int count)
    {
        // Reserve capacity for other projects and inner builds.
        var processors = Environment.ProcessorCount;
        return count >= 256 && processors >= 16 ? 8 : Math.Min(4, processors);
    }

    internal static IEnumerable<TResult> Process<T, TResult>(IReadOnlyList<T> items, Func<T, TResult> process,
        bool allowParallel = true)
    {
        if (!allowParallel || !CanParallelize(items.Count))
        {
            foreach (var item in items) yield return process(item);
            yield break;
        }

        var results = new (TResult Value, ExceptionDispatchInfo? Error)[items.Count];
        var options = new ParallelOptions { MaxDegreeOfParallelism = WorkerLimit(items.Count) };
        Parallel.For(0, items.Count, options, (index, loop) =>
        {
            try { results[index].Value = process(items[index]); }
            catch (Exception error)
            {
                results[index].Error = ExceptionDispatchInfo.Capture(error);
                loop.Break();
            }
        });
        foreach (var result in results)
        {
            result.Error?.Throw();
            yield return result.Value;
        }
    }

    internal static string Hash(Stream stream)
    {
#if NET8_0_OR_GREATER
        return Convert.ToHexString(SHA256.HashData(stream));
#else
        using var hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", string.Empty);
#endif
    }
}
