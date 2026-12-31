using System.Diagnostics;

namespace TypedXaml.Wpf.Tool;

// Retain the SDK node, never a project's items, outputs or build lifetime.
// This child is private to the watch session. It only accepts a request id,
// never a path or target from the file watcher.
internal sealed class WatchBuildSession(ProcessStartInfo startup) : IAsyncDisposable
{
    private Process? node;
    private bool unavailable;

    public async Task<bool> TryBuildAsync(CancellationToken token)
    {
        if (unavailable) return false;
        token.ThrowIfCancellationRequested();
        if (node is null)
        {
            startup.RedirectStandardInput = true;
            startup.RedirectStandardOutput = true;
            node = Process.Start(startup) ?? throw new InvalidOperationException("Could not start the watch build session.");
        }
        var request = Guid.NewGuid().ToString("N");
        // ReadLineAsync can be waiting on a synchronous Windows pipe. Closing
        // the child also interrupts a target waiting in an external process.
        using var cancellation = token.Register(Stop);
        try
        {
            await node.StandardInput.WriteLineAsync(request.AsMemory(), token);
            while (await node.StandardOutput.ReadLineAsync(token) is { } line)
            {
                if (line == request + ":Success") return true;
                if (line == request + ":Failure")
                    throw new InvalidDataException("The candidate did not compile. The running evaluator was left intact.");
                if (line.Length > 0) Console.WriteLine(line);
            }
        }
        catch (IOException) { }
        // A broken pipe can precede HasExited. Retire every writer before
        // the fallback SDK invocation reuses the same capture directory.
        Stop();
        await node.WaitForExitAsync();
        token.ThrowIfCancellationRequested();
        unavailable = true;
        Console.WriteLine("The SDK build session closed. Using isolated SDK builds.");
        return false;
    }

    private void Stop()
    {
        try { if (node is { HasExited: false }) node.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (node!.HasExited) { }
        catch (System.ComponentModel.Win32Exception) when (node!.HasExited) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (node == null) return;
        using (node)
        {
            try { node.StandardInput.Close(); }
            catch (IOException) { }
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            try { await node.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException)
            {
                Stop();
                await node.WaitForExitAsync();
            }
        }
    }
}
