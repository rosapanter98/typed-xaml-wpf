using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace TypedXaml.Wpf.Build.Tasks;

internal sealed partial class NativeCompilerLaunch
{
    // Private pipes, one slot per MSBuild node. Never queue another build behind a busy compiler.
    private static readonly SemaphoreSlim WorkerSlot = new(1, 1);
    private static Worker? worker;
    private static Timer? expiry;
    // A diagnostic description, guarded by WorkerSlot. Never log the worker key
    // or any of the environment, paths or generator data that contributed to it.
    private static string nextWorker = "worker started (first request)";

    internal int RunReusablePreparation(string workingDirectory, int timeoutSeconds, Action throwIfCancelled,
        Action<string, bool> onLine, string input, string candidate, Action<string> trace, string? automaticScope = null,
        Action<string>? profile = null)
    {
        throwIfCancelled();
#if NETFRAMEWORK
        if (Environment.OSVersion.Platform != PlatformID.Win32NT)
#else
        if (!OperatingSystem.IsWindows())
#endif
        {
            profile?.Invoke("standalone (worker requires Windows)");
            return RunPreparation(workingDirectory, timeoutSeconds, throwIfCancelled, onLine, input, candidate);
        }
        if (!WorkerSlot.Wait(0))
        {
            profile?.Invoke("standalone (worker busy)");
            return RunPreparation(workingDirectory, timeoutSeconds, throwIfCancelled, onLine, input, candidate);
        }

        bool requestLimitReached = false;
        try
        {
            expiry?.Dispose();
            expiry = null;
            var key = (automaticScope is null ? "explicit:" : "auto:" + automaticScope + ":") +
                WorkerIdentity(workingDirectory);
            var reused = worker is not null && worker.CanReuse(key);
            profile?.Invoke(reused ? "worker reused" : worker is null ? nextWorker :
                worker.SameIdentity(key) ? "worker restarted (process unavailable)" : "worker restarted (identity changed)");
            if (!reused)
            {
                RetireWorker();
                worker = new Worker(this, key, workingDirectory);
            }
            trace("Native compiler worker pid=" + worker!.Id.ToString(CultureInfo.InvariantCulture) +
                " reused=" + (reused ? "true" : "false"));
            var result = worker.Run(timeoutSeconds, throwIfCancelled, onLine, input, candidate);
            requestLimitReached = result == 0 && worker.Requests >= 32;
            if (result == 0 && !requestLimitReached)
            {
                // A previous timer callback may already be queued. Only its own lease may expire.
                Timer? lease = null;
                expiry = lease = new Timer(_ =>
                {
                    if (!WorkerSlot.Wait(0)) return;
                    try
                    {
                        if (expiry != lease) return;
                        expiry?.Dispose();
                        expiry = null;
                        nextWorker = "worker restarted (idle timeout)";
                        RetireWorker();
                    }
                    finally { WorkerSlot.Release(); }
                }, null, 60_000, Timeout.Infinite);
            }
            return result;
        }
        finally
        {
            // Never replay a submitted request. On any failure close the entire job.
            try
            {
                if (expiry is null)
                {
                    nextWorker = requestLimitReached ? "worker restarted (request limit)" :
                        "worker restarted (previous request failed)";
                    RetireWorker();
                }
            }
            finally { WorkerSlot.Release(); }
        }
    }

    private static void RetireWorker()
    {
        var previous = worker;
        worker = null;
        previous?.Dispose();
    }

    private string WorkerIdentity(string workingDirectory)
    {
        // The child inherits process environment, including generator settings. Don't persist
        // the values or print them to the build log. Also retire on compiler dependency updates.
        var key = new StringBuilder(Identity).Append('\0').Append(workingDirectory).Append('\0');
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(CompilerAssembly)!)
                     .Where(path => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                                    path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(path => path, StringComparer.Ordinal))
            key.Append(file).Append('\0').Append(FileStamp(file)).Append('\0');
        foreach (var entry in Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
                     .OrderBy(item => (string)item.Key, StringComparer.Ordinal))
            key.Append(entry.Key).Append('\0').Append(entry.Value).Append('\0');
        using var hash = SHA256.Create();
        return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(key.ToString())));
    }

    private sealed class Worker : IDisposable
    {
        private readonly string key;
        private readonly SafeFileHandle job;
        private readonly SafeFileHandle process;
        private readonly FileStream request;
        private readonly CompilerOutput output = new();

        internal uint Id => WindowsProcess.GetProcessId(process);
        internal int Requests { get; private set; }

        internal Worker(NativeCompilerLaunch launch, string key, string workingDirectory)
        {
            this.key = key;
            job = WindowsProcess.CreateKillOnCloseJob();
            try
            {
                using var stdin = WindowsProcess.OpenPipe(out var writer);
                request = new FileStream(writer, FileAccess.Write, bufferSize: 1);
                var stdout = WindowsProcess.OpenPipe(out var childStdout);
                using var stdoutHandle = childStdout;
                StartReader(stdout, false);
                var stderr = WindowsProcess.OpenPipe(out var childStderr);
                using var stderrHandle = childStderr;
                StartReader(stderr, true);
                var command = new StringBuilder(QuoteWindowsArgument(launch.Executable)).Append(' ')
                    .Append(QuoteWindowsArgument(launch.CompilerAssembly)).Append(" --worker");
                process = WindowsProcess.Start(launch.Executable, command, workingDirectory, job,
                    stdin, stdoutHandle, stderrHandle);
            }
            catch
            {
                job.Dispose();
                request?.Dispose();
                throw;
            }
        }

        private void StartReader(SafeFileHandle pipe, bool isError) =>
            Task.Factory.StartNew(() => output.Read(pipe, Encoding.UTF8, isError),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        internal bool SameIdentity(string identity) => identity == key;
        internal bool CanReuse(string identity) => SameIdentity(identity) && !WindowsProcess.WaitForExit(process, 0) &&
            !output.Complete && output.Lines.Count == 0;

#if !NETFRAMEWORK
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
#endif
        internal int Run(int timeoutSeconds, Action throwIfCancelled, Action<string, bool> onLine,
            string input, string candidate)
        {
            Requests++;
            var eventName = @"Local\TypedXaml.NativeCancel." + Guid.NewGuid().ToString("N");
            using var cancellation = new EventWaitHandle(false, EventResetMode.ManualReset, eventName);
            var nonce = Guid.NewGuid().ToString("N");
            var marker = "TXEND " + nonce + " ";
            static string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
            var data = Encoding.ASCII.GetBytes($"{nonce} {Encode(input)} {Encode(candidate)} {Encode(eventName)}\n");
            var started = System.Diagnostics.Stopwatch.StartNew();
            var timeout = TimeSpan.FromSeconds(timeoutSeconds);
            try
            {
                throwIfCancelled();
                // A long path can exceed the pipe buffer. Include submission in the deadline.
                var send = Task.Run(() => request.Write(data, 0, data.Length));
                _ = send.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                var streams = 0;
                int? exitCode = null;
                while (streams != 3)
                {
                    throwIfCancelled();
                    output.ThrowIfReadFailed();
                    if (send.IsFaulted) send.GetAwaiter().GetResult();
                    var remaining = timeout - started.Elapsed;
                    if (remaining <= TimeSpan.Zero)
                        throw new TimeoutException("The Native compiler did not finish within " +
                            timeoutSeconds.ToString(CultureInfo.InvariantCulture) + " seconds.");
                    if (!output.Lines.TryTake(out var line, (int)Math.Min(100, Math.Ceiling(remaining.TotalMilliseconds))))
                    {
                        if (output.Lines.IsCompleted) throw new IOException("The Native compiler worker exited before replying.");
                        continue;
                    }
                    var stream = line.IsError ? 2 : 1;
                    if ((streams & stream) != 0)
                        throw new InvalidDataException("The Native compiler worker wrote after its reply.");
                    if (!line.Text.StartsWith(marker, StringComparison.Ordinal))
                    {
                        if (line.Text.Length != 0) onLine(line.Text, line.IsError);
                        continue;
                    }
                    if (!int.TryParse(line.Text.Substring(marker.Length), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out var code) || exitCode.HasValue && exitCode.Value != code)
                        throw new InvalidDataException("The Native compiler worker returned inconsistent status.");
                    exitCode = code;
                    streams |= stream;
                }
                send.GetAwaiter().GetResult();
                throwIfCancelled();
                return exitCode!.Value;
            }
            catch (OperationCanceledException)
            {
                cancellation.Set();
                WindowsProcess.WaitForExit(process, 2_000);
                throw;
            }
        }

        public void Dispose()
        {
            job.Dispose();
            process.Dispose();
            request.Dispose();
        }
    }
}
