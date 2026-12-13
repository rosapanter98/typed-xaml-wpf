using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace XamlToCSharpGenerator.Build.Tasks;

/// <summary>Resolves one child host and compiler payload for cache identity and process launch.</summary>
internal sealed partial class NativeCompilerLaunch
{
    private string? identity;

    private NativeCompilerLaunch(string executable, string compilerAssembly, bool usedReadyToRun, bool deferIdentity)
    {
        Executable = executable;
        CompilerAssembly = compilerAssembly;
        UsedReadyToRun = usedReadyToRun;
        // Preparation captures its input snapshot at resolution time. The mapper also reports
        // the selected payload when no event needs a mapping identity or compiler run.
        if (!deferIdentity) identity = ComputeIdentity();
    }

    internal string Executable { get; }
    internal string CompilerAssembly { get; }
    internal bool UsedReadyToRun { get; }
    internal string Identity => identity ??= ComputeIdentity();

    private string ComputeIdentity() =>
        "native-compiler-launch-v1\n" + Executable + "\n" + (Executable == "dotnet" ? "unresolved" : FileStamp(Executable)) +
        "\n" + CompilerAssembly + "\n" + FileHash(CompilerAssembly);

    internal static NativeCompilerLaunch Resolve(string compilerAssembly, string readyToRunCompilerAssembly,
        string dotNetHostPath, string readyToRun, bool deferIdentity = false) =>
        Resolve(compilerAssembly, readyToRunCompilerAssembly, dotNetHostPath, readyToRun,
            Environment.GetEnvironmentVariable("DOTNET_HOST_PATH"),
            Environment.OSVersion.Platform == PlatformID.Win32NT, deferIdentity);

    internal static NativeCompilerLaunch Resolve(string compilerAssembly, string readyToRunCompilerAssembly,
        string dotNetHostPath, string readyToRun, string? sdkDotNetHostPath, bool isWindows, bool deferIdentity = false)
    {
        var enabled = true;
        if (!string.IsNullOrWhiteSpace(readyToRun) && !bool.TryParse(readyToRun, out enabled))
            throw new ArgumentException("TypedXamlReadyToRun must be true, false, or empty.", nameof(readyToRun));

        string executable;
        if (!string.IsNullOrWhiteSpace(dotNetHostPath))
        {
            if (!IsAbsolutePath(dotNetHostPath) || !File.Exists(dotNetHostPath))
                throw new IOException("Explicit DotNetHostPath must name an existing absolute host file: " + dotNetHostPath);
            executable = Path.GetFullPath(dotNetHostPath);
        }
        else
            executable = !string.IsNullOrWhiteSpace(sdkDotNetHostPath) &&
                IsAbsolutePath(sdkDotNetHostPath!) && File.Exists(sdkDotNetHostPath)
                ? Path.GetFullPath(sdkDotNetHostPath!) : "dotnet";

        var portable = string.IsNullOrEmpty(compilerAssembly) ? "" : Path.GetFullPath(compilerAssembly);
        var native = string.IsNullOrEmpty(readyToRunCompilerAssembly) ? "" : Path.GetFullPath(readyToRunCompilerAssembly);
        var useReadyToRun = enabled && isWindows && executable != "dotnet" &&
            File.Exists(portable) && File.Exists(native) && IsWindowsX64Host(executable);
        return new NativeCompilerLaunch(executable, useReadyToRun ? native : portable, useReadyToRun, deferIdentity);
    }

    internal int RunPreparation(string workingDirectory, int timeoutSeconds, Action throwIfCancelled,
        Action<string, bool> onLine, string input, string candidate) =>
        RunCore(workingDirectory, timeoutSeconds, throwIfCancelled, onLine, true, input, "--candidate", candidate, "--reuse-pages");

    internal int Run(string workingDirectory, int timeoutSeconds, Action throwIfCancelled,
        Action<string> onLine, params string[] arguments) =>
        RunCore(workingDirectory, timeoutSeconds, throwIfCancelled, (line, _) => onLine(line), false, arguments);

    private int RunCore(string workingDirectory, int timeoutSeconds, Action throwIfCancelled,
        Action<string, bool> onLine, bool cooperativeCancellation, params string[] arguments)
    {
        throwIfCancelled();
#if NETFRAMEWORK
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
#else
        if (OperatingSystem.IsWindows())
#endif
            return RunWindows(workingDirectory, timeoutSeconds, throwIfCancelled, onLine, arguments, cooperativeCancellation);

        var start = new ProcessStartInfo(Executable)
        {
            WorkingDirectory = workingDirectory, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
#if NETFRAMEWORK
        var commandLine = new StringBuilder(QuoteWindowsArgument(CompilerAssembly));
        foreach (var argument in arguments) commandLine.Append(' ').Append(QuoteWindowsArgument(argument));
        start.Arguments = commandLine.ToString();
#else
        start.ArgumentList.Add(CompilerAssembly);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
#endif

        using var running = new Process { StartInfo = start };
        var output = new CompilerOutput();
        // Leave task logging on its caller thread. A late callback after
        // timeout or cancellation can only touch this local queue.
        DataReceivedEventHandler readOutput = (_, args) => output.AddLine(args.Data, isError: false);
        DataReceivedEventHandler readError = (_, args) => output.AddLine(args.Data, isError: true);
        running.OutputDataReceived += readOutput;
        running.ErrorDataReceived += readError;

        if (!running.Start()) throw new InvalidOperationException("Could not start the Native compiler.");
        var started = Stopwatch.StartNew();
        var completed = false;
        try
        {
            running.BeginOutputReadLine();
            running.BeginErrorReadLine();
            DrainOutput(output, started, timeoutSeconds, throwIfCancelled, onLine, running.WaitForExit);
            completed = true;
            return running.ExitCode;
        }
        finally
        {
            running.OutputDataReceived -= readOutput;
            running.ErrorDataReceived -= readError;
            if (!completed) Stop(running);
        }
    }

#if !NETFRAMEWORK
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
#endif
    private int RunWindows(string workingDirectory, int timeoutSeconds, Action throwIfCancelled, Action<string, bool> onLine,
        string[] arguments, bool cooperativeCancellation)
    {
        var eventName = cooperativeCancellation ? @"Local\TypedXaml.NativeCancel." + Guid.NewGuid().ToString("N") : null;
        using var cancellationSignal = eventName is null ? null : new EventWaitHandle(false, EventResetMode.ManualReset, eventName);
        var outputEncoding = Console.OutputEncoding;
        using var stdout = WindowsProcess.OpenPipe(out var childStdout);
        using var stdoutHandle = childStdout;
        using var stderr = WindowsProcess.OpenPipe(out var childStderr);
        using var stderrHandle = childStderr;
        using var stdinHandle = WindowsProcess.OpenInput();
        // The job outlives the direct child. Closing it terminates only this
        // launch and its descendants, even when one of them still holds a pipe.
        using var job = WindowsProcess.CreateKillOnCloseJob();
        var commandLine = new StringBuilder(QuoteWindowsArgument(Executable)).Append(' ')
            .Append(QuoteWindowsArgument(CompilerAssembly));
        foreach (var argument in arguments) commandLine.Append(' ').Append(QuoteWindowsArgument(argument));
        if (eventName is not null)
            commandLine.Append(" --cancel-event ").Append(QuoteWindowsArgument(eventName));

        throwIfCancelled();
        using var process = WindowsProcess.Start(Executable, commandLine, workingDirectory, job, stdinHandle, stdoutHandle, stderrHandle);
        var started = Stopwatch.StartNew();
        stdoutHandle.Dispose();
        stderrHandle.Dispose();
        stdinHandle.Dispose();

        var output = new CompilerOutput();
        _ = Task.Run(() => output.Read(stdout, outputEncoding, isError: false));
        _ = Task.Run(() => output.Read(stderr, outputEncoding, isError: true));
        try
        {
            DrainOutput(output, started, timeoutSeconds, throwIfCancelled, onLine, wait => WindowsProcess.WaitForExit(process, wait));
            return WindowsProcess.GetExitCode(process);
        }
        catch (OperationCanceledException) when (cancellationSignal is not null)
        {
            cancellationSignal.Set();
            // Let responsive peer generators unwind. Job disposal still bounds
            // cancellation when the compiler or a descendant ignores the signal.
            WindowsProcess.WaitForExit(process, 2_000);
            throw;
        }
    }

    private static void DrainOutput(CompilerOutput output, Stopwatch started, int timeoutSeconds, Action throwIfCancelled,
        Action<string, bool> onLine, Func<int, bool> waitForExit)
    {
        var timeout = TimeSpan.FromSeconds(timeoutSeconds);
        var exited = false;
        // Keep the same deadline after the direct child has exited. Inherited
        // pipe handles can otherwise block detection of the end of a stream.
        while (!exited || !output.Complete)
        {
            throwIfCancelled();
            output.ThrowIfReadFailed();
            var remaining = timeout - started.Elapsed;
            if (remaining <= TimeSpan.Zero)
                throw new TimeoutException("The Native compiler did not finish within " +
                    timeoutSeconds.ToString(CultureInfo.InvariantCulture) + " seconds.");
            if (output.Lines.TryTake(out var line))
            {
                onLine(line.Text, line.IsError);
                continue;
            }
            var wait = (int)Math.Min(100, Math.Ceiling(remaining.TotalMilliseconds));
            if (exited) Thread.Sleep(wait);
            else exited = waitForExit(wait);
        }

        throwIfCancelled();
        output.ThrowIfReadFailed();
    }

    private sealed class CompilerOutput
    {
        private int streamsPending = 2;
        private Exception? error;

        internal BlockingCollection<(string Text, bool IsError)> Lines { get; } = new();
        internal bool Complete => Lines.IsCompleted;

        internal void AddLine(string? line, bool isError)
        {
            if (line is null)
            {
                if (Interlocked.Decrement(ref streamsPending) == 0) Lines.CompleteAdding();
            }
            else Lines.Add((line, isError));
        }

        internal void Read(SafeFileHandle pipe, Encoding encoding, bool isError)
        {
            try
            {
                using var stream = new FileStream(pipe, FileAccess.Read);
                using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true);
                while (reader.ReadLine() is { } line) AddLine(line, isError);
            }
            catch (Exception readError) when (readError is IOException or ObjectDisposedException or ArgumentException)
            {
                Interlocked.CompareExchange(ref error, readError, null);
            }
            finally
            {
                AddLine(null, isError);
            }
        }

        internal void ThrowIfReadFailed()
        {
            if (Volatile.Read(ref error) is { } readError)
                throw new IOException("Could not read output from the Native compiler.", readError);
        }
    }

    private static void Stop(Process running)
    {
        try
        {
            if (running.HasExited) return;
#if NETFRAMEWORK
            running.Kill();
#else
            running.Kill(entireProcessTree: true);
#endif
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or AggregateException)
        {
            // Try the host directly if a descendant prevented tree termination.
            try
            {
                if (!running.HasExited) running.Kill();
            }
            catch (Exception fallback) when (fallback is InvalidOperationException or Win32Exception) { }
        }

        // Both termination paths share the same bounded grace period.
        try { running.WaitForExit(1000); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
    }

    private static class WindowsProcess
    {
        private const uint CreateSuspended = 0x00000004;
        private const uint CreateNoWindow = 0x08000000;
        private const uint ExtendedStartupInfoPresent = 0x00080000;
        private const uint StartfUseStdHandles = 0x00000100;
        private const int ParentProcessAttribute = 0x00020000;
        private const int HandleListAttribute = 0x00020002;
        private const int JobListAttribute = 0x0002000D;
        private const int JobExtendedLimitInformation = 9;
        private const uint JobKillOnClose = 0x00002000;
        private const uint DuplicateCloseSource = 1;
        private const uint DuplicateSameAccess = 2;
        private const int StandardInput = -10;
        private const uint GenericRead = 0x80000000;
        private const uint ShareReadWrite = 3;
        private const uint OpenExisting = 3;
        private const uint WaitTimeout = 258;

        internal static SafeFileHandle CreateKillOnCloseJob()
        {
            var job = CreateJobObject(IntPtr.Zero, null);
            if (!job.IsInvalid)
            {
                var limits = new JobExtendedLimits();
                limits.Basic.LimitFlags = JobKillOnClose;
                if (SetInformationJobObject(job, JobExtendedLimitInformation, ref limits, (uint)Marshal.SizeOf<JobExtendedLimits>()))
                    return job;
            }
            var error = Failure("Could not configure the Native compiler job.");
            job.Dispose();
            throw error;
        }

        internal static SafeFileHandle OpenPipe(out SafeFileHandle writer)
        {
            if (!CreatePipe(out var reader, out writer, IntPtr.Zero, 0))
                throw Failure("Could not open the Native compiler pipe.");
            return reader;
        }

        internal static SafeFileHandle OpenInput()
        {
            var parent = GetCurrentProcess();
            var standardInput = GetStdHandle(StandardInput);
            if (standardInput != IntPtr.Zero && standardInput != new IntPtr(-1) && !GetConsoleMode(standardInput, out _) &&
                DuplicateHandle(parent, standardInput, parent, out var duplicate, 0, false, DuplicateSameAccess))
                return new SafeFileHandle(duplicate, ownsHandle: true);

            // A console input handle cannot be duplicated into another process.
            // The windowless compiler accepts redirected input or end of input.
            var emptyInput = CreateFile("NUL", GenericRead, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (!emptyInput.IsInvalid) return emptyInput;
            var error = Failure("Could not open the Native compiler input.");
            emptyInput.Dispose();
            throw error;
        }

        internal static SafeFileHandle Start(string executable, StringBuilder commandLine, string workingDirectory,
            SafeFileHandle job, SafeFileHandle stdin, SafeFileHandle stdout, SafeFileHandle stderr)
        {
            // Process.Start elsewhere in MSBuild can inherit any inheritable handle.
            // Keep the compiler's inheritable handles in a suspended process in this
            // job. It never executes, and the compiler inherits its job.
            using var parent = StartProcess(new StringBuilder(QuoteWindowsArgument(executable)), workingDirectory,
                CreateSuspended, default, JobListAttribute, new[] { job.DangerousGetHandle() });
            var currentProcess = GetCurrentProcess();
            var childParent = parent.DangerousGetHandle();
            var info = new StartupInfo
            {
                Flags = StartfUseStdHandles,
                Input = DuplicateForChild(stdin),
                Output = DuplicateForChild(stdout),
                Error = DuplicateForChild(stderr)
            };
            var handles = new[] { childParent, info.Input, info.Output, info.Error };
            var process = StartProcess(commandLine, workingDirectory, 0, info, ParentProcessAttribute, handles);
            try
            {
                // Keep the suspended parent in the job for process ancestry, but
                // release its pipe writers before reading the compiler's output.
                for (var i = 1; i < handles.Length; i++)
                    if (!DuplicateHandle(childParent, handles[i], IntPtr.Zero, out _, 0, false, DuplicateCloseSource))
                        throw Failure("Could not close a temporary Native compiler pipe handle.");
                return process;
            }
            catch
            {
                process.Dispose();
                throw;
            }

            IntPtr DuplicateForChild(SafeFileHandle handle)
            {
                if (!DuplicateHandle(currentProcess, handle.DangerousGetHandle(), childParent,
                        out var result, 0, true, DuplicateSameAccess))
                    throw Failure("Could not prepare a Native compiler standard stream.");
                GC.KeepAlive(handle);
                return result;
            }
        }

        private static SafeFileHandle StartProcess(StringBuilder commandLine, string workingDirectory, uint flags,
            StartupInfo info, int primaryAttribute, IntPtr[] handles)
        {
            info.Size = Marshal.SizeOf<StartupInfoEx>();
            var inheritHandles = handles.Length > 1;
            var attributeCount = inheritHandles ? 2 : 1;
            var size = IntPtr.Zero;
            _ = InitializeProcThreadAttributeList(IntPtr.Zero, attributeCount, 0, ref size);
            if (size == IntPtr.Zero)
                throw Failure("Could not size the Native compiler startup attributes.");
            var list = Marshal.AllocHGlobal(size);
            var pinnedHandles = default(GCHandle);
            var initialized = false;
            try
            {
                if (!InitializeProcThreadAttributeList(list, attributeCount, 0, ref size))
                    throw Failure("Could not initialize the Native compiler startup attributes.");
                initialized = true;
                pinnedHandles = GCHandle.Alloc(handles, GCHandleType.Pinned);
                var address = pinnedHandles.AddrOfPinnedObject();
                if (!UpdateProcThreadAttribute(list, 0, new IntPtr(primaryAttribute), address,
                        new IntPtr(IntPtr.Size), IntPtr.Zero, IntPtr.Zero) ||
                    inheritHandles && !UpdateProcThreadAttribute(list, 0, new IntPtr(HandleListAttribute), IntPtr.Add(address, IntPtr.Size),
                        new IntPtr((handles.Length - 1) * IntPtr.Size), IntPtr.Zero, IntPtr.Zero))
                    throw Failure("Could not configure the Native compiler process handles.");

                var startup = new StartupInfoEx { Info = info, AttributeList = list };
                if (!CreateProcess(null, commandLine, IntPtr.Zero, IntPtr.Zero, inheritHandles,
                        flags | ExtendedStartupInfoPresent | CreateNoWindow, IntPtr.Zero,
                        string.IsNullOrEmpty(workingDirectory) ? null : workingDirectory, ref startup, out var process))
                    throw Failure("Could not start the Native compiler in its job.");
                using var primaryThread = new SafeFileHandle(process.Thread, ownsHandle: true);
                return new SafeFileHandle(process.Process, ownsHandle: true);
            }
            finally
            {
                if (initialized) DeleteProcThreadAttributeList(list);
                if (pinnedHandles.IsAllocated) pinnedHandles.Free();
                Marshal.FreeHGlobal(list);
            }
        }

        internal static bool WaitForExit(SafeFileHandle process, int milliseconds)
        {
            var status = WaitForSingleObject(process, (uint)milliseconds);
            if (status == 0) return true;
            if (status == WaitTimeout) return false;
            throw Failure("Could not wait for the Native compiler.");
        }

        [DllImport("kernel32.dll")]
        internal static extern uint GetProcessId(SafeFileHandle process);

        internal static int GetExitCode(SafeFileHandle process)
        {
            if (!GetExitCodeProcess(process, out var result))
                throw Failure("Could not read the Native compiler exit code.");
            return unchecked((int)result);
        }

        private static Win32Exception Failure(string operation)
        {
            var code = Marshal.GetLastWin32Error();
            return new Win32Exception(code, operation + " " + new Win32Exception(code).Message);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo
        {
            internal int Size;
            internal IntPtr Reserved, Desktop, Title;
            internal uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
            internal ushort ShowWindow, ReservedBytes;
            internal IntPtr Reserved2, Input, Output, Error;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfoEx
        {
            internal StartupInfo Info;
            internal IntPtr AttributeList;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo
        {
            internal IntPtr Process, Thread;
            internal uint ProcessId, ThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobBasicLimits
        {
            internal long ProcessUserTimeLimit, JobUserTimeLimit;
            internal uint LimitFlags;
            internal UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            internal uint ActiveProcessLimit;
            internal UIntPtr Affinity;
            internal uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobIoCounters
        {
            internal ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            internal ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobExtendedLimits
        {
            internal JobBasicLimits Basic;
            internal JobIoCounters Io;
            internal UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, ref JobExtendedLimits information, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CreatePipe(out SafeFileHandle reader, out SafeFileHandle writer, IntPtr attributes, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetConsoleMode(IntPtr handle, out uint mode);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int number);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DuplicateHandle(IntPtr sourceProcess, IntPtr sourceHandle, IntPtr targetProcess,
            out IntPtr targetHandle, uint access, bool inherit, uint options);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr attributes,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, uint flags, ref IntPtr size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size,
            IntPtr previous, IntPtr returnSize);

        [DllImport("kernel32.dll")]
        private static extern void DeleteProcThreadAttributeList(IntPtr list);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string? application, StringBuilder commandLine, IntPtr processAttributes,
            IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string? workingDirectory,
            ref StartupInfoEx startup, out ProcessInfo process);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(SafeFileHandle process, out uint result);
    }

    internal static string QuoteWindowsArgument(string value)
    {
        // The Framework Process API uses a single Windows command-line string.
        // Escape quotes and double the backslashes before a quote or end delimiter.
        var quoted = new StringBuilder().Append('"');
        var backslashes = 0;
        foreach (var character in value)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }
            quoted.Append('\\', character == '"' ? 2 * backslashes + 1 : backslashes);
            quoted.Append(character);
            backslashes = 0;
        }
        return quoted.Append('\\', 2 * backslashes).Append('"').ToString();
    }

    private static bool IsAbsolutePath(string path)
    {
        if (!Path.IsPathRooted(path)) return false;
        if (Path.DirectorySeparatorChar != '\\') return true;
        return path.Length >= 2 && path[0] == '\\' && path[1] == '\\' ||
            path.Length >= 3 && path[1] == ':' && (path[2] == '\\' || path[2] == '/');
    }

    private static bool IsWindowsX64Host(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length < 64) return false;
            using var reader = new BinaryReader(stream);
            if (reader.ReadUInt16() != 0x5a4d) return false;
            stream.Position = 0x3c;
            var offset = reader.ReadInt32();
            // Require the PE signature and complete COFF header before reading Machine.
            if (offset < 64 || offset > stream.Length - 24) return false;
            stream.Position = offset;
            return reader.ReadUInt32() == 0x00004550 && reader.ReadUInt16() == 0x8664;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    private static string FileStamp(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? info.Length.ToString(CultureInfo.InvariantCulture) + "|" +
            info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) : "unresolved";
    }

    private static string FileHash(string path)
    {
        if (!File.Exists(path)) return "missing";
        using var stream = File.OpenRead(path);
        using var hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", string.Empty);
    }
}
