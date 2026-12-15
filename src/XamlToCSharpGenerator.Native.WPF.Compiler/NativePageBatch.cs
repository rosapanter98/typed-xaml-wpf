using System.Runtime.ExceptionServices;
using XamlToCSharpGenerator.Build.Tasks;

namespace XamlToCSharpGenerator.Native.WPF.Compiler;

// Each page is independent. Only the caller consumes results and failures in manifest order.
// Small batches run inline as consumed, unless the whole phase must finish before publication.
internal readonly struct NativePageBatch<T>
{
    private readonly Func<int, T>? inline;
    private readonly (T Value, ExceptionDispatchInfo? Error)[] buffered;
    private readonly CancellationToken cancellationToken;

    internal NativePageBatch(int count, Func<int, T> process, CancellationToken cancellationToken,
        bool bufferSequential = false)
    {
        this.cancellationToken = cancellationToken;
        var workers = NativeFileBatch.WorkerLimit(count);
        var parallel = count >= 3 && workers > 1;
        if (!parallel && !bufferSequential)
        {
            inline = process;
            buffered = [];
            return;
        }

        var results = new (T Value, ExceptionDispatchInfo? Error)[count];
        void Compute(int index)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { results[index].Value = process(index); }
            catch (Exception error)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results[index].Error = ExceptionDispatchInfo.Capture(error);
            }
        }

        if (parallel)
            Parallel.For(0, count, new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = workers
            }, Compute);
        else
            for (var index = 0; index < count; index++) Compute(index);
        buffered = results;
    }

    internal T GetResult(int index)
    {
        if (inline is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return inline(index); }
            catch
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw;
            }
        }
        ref readonly var result = ref buffered[index];
        result.Error?.Throw();
        return result.Value;
    }
}
