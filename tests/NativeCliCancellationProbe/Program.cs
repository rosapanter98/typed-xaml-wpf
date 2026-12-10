using System.ComponentModel;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Win32.SafeHandles;

namespace NativeCliCancellationProbe;

internal static class Program
{
    private const string CompilerName = "XamlToCSharpGenerator.Native.WPF.Compiler.dll";
    private const uint WaitTimeout = 258;
    private static int receivedBreaks;
    private static readonly Native.Handler ConsumeSignal = kind =>
    {
        if (kind == 1) Interlocked.Increment(ref receivedBreaks);
        return true;
    };

    private static int Main(string[] args)
    {
        var result = new Result();
        string? resultPath = null;
        nint process = 0;
        bool attached = false, handlerInstalled = false;
        try
        {
            Require(OperatingSystem.IsWindows(), "This probe requires Windows.");
            Require(args.Length == 8, "Pass dotnetExe cliDll manifest gateSignal resultJson stdout stderr outputRoot.");
            Require(Path.IsPathFullyQualified(args[7]), "The task root must be fully qualified.");
            string taskRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[7]));
            Require(Directory.Exists(taskRoot) && Path.GetDirectoryName(taskRoot) is not null,
                "The task root must be an existing directory beneath a volume root.");
            NoReparse(taskRoot);
            taskRoot += Path.DirectorySeparatorChar;
            string dotnet = ExistingFile(args[0]), compiler = ExistingFile(args[1]);
            Require(Path.GetFileName(dotnet).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase), "Pass the actual dotnet.exe, not a shell.");
            Require(Path.GetFileName(compiler).Equals(CompilerName, StringComparison.OrdinalIgnoreCase), "Pass the installed Native CLI assembly.");
            string manifest = TaskFile(args[2], taskRoot, mustExist: true);
            string signalPath = TaskFile(args[3], taskRoot, mustExist: false);
            resultPath = TaskFile(args[4], taskRoot, mustExist: false);
            string stdout = TaskFile(args[5], taskRoot, mustExist: false), stderr = TaskFile(args[6], taskRoot, mustExist: false);
            var document = XDocument.Load(manifest);
            var root = document.Root ?? throw new InvalidDataException("Manifest root is missing.");
            Require(root.Name == "NativeCompilation", "Expected a NativeCompilation manifest.");
            string projectDirectory = Path.GetFullPath(root.Attribute("ProjectDirectory")!.Value);
            string Resolve(string path) => Path.GetFullPath(Path.IsPathFullyQualified(path) ? path : Path.Combine(projectDirectory, path));
            string request = TaskFile(root.Element("AdditionalFiles")!.Elements("Item")
                .Select(item => Resolve(item.Attribute("Path")!.Value))
                .Single(path => Path.GetFileName(path).Equals("wxsg-interruption.request", StringComparison.Ordinal)), taskRoot, mustExist: true);
            var requestLines = File.ReadAllText(request).Replace("\r", "").TrimEnd('\n').Split('\n');
            Require(requestLines.Length == 3 && !string.IsNullOrWhiteSpace(requestLines[0]), "Expected phase, signal and release in the test request.");
            string requestRoot = Path.GetDirectoryName(request)! + Path.DirectorySeparatorChar;
            Require(SamePath(signalPath, TaskFile(requestLines[1], taskRoot, mustExist: false)), "Signal argument differs from the actual test request.");
            string release = TaskFile(requestLines[2], taskRoot, mustExist: false);
            Require(signalPath.StartsWith(requestRoot, StringComparison.OrdinalIgnoreCase) && release.StartsWith(requestRoot, StringComparison.OrdinalIgnoreCase), "Gate paths must belong to the request directory.");
            Require(!File.Exists(signalPath + ".writing"), "A prior signal write already exists.");
            Require(new[] { manifest, request, signalPath, release, resultPath, stdout, stderr }.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 7, "Inputs and owned output files must be distinct.");
            string generator = ExistingFile(root.Element("Analyzers")!.Elements("Item")
                .Select(item => Resolve(item.Attribute("Path")!.Value))
                .Single(path => Path.GetFileName(path).Equals("Wxsg.NativeInterruptionGenerator.dll", StringComparison.OrdinalIgnoreCase)));
            Guid generatorId;
            using (var image = new PEReader(File.OpenRead(generator)))
            {
                var metadata = image.GetMetadataReader();
                generatorId = metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
            }
            result.CompilerAssembly = compiler; result.CompilerSHA256 = Hash(compiler);
            result.Manifest = manifest; result.Phase = requestLines[0]; result.SignalPath = signalPath; result.ReleasePath = release;
            result.GeneratorModuleVersionId = generatorId.ToString("D");
            result.ForegroundBefore = Native.GetForegroundWindow().ToInt64();
            result.InitialConsoleWindow = Native.GetConsoleWindow().ToInt64();
            var initialMembers = new uint[8];
            uint initialCount = Native.GetConsoleProcessList(initialMembers, (uint)initialMembers.Length);
            result.InitialConsoleMembers = initialMembers.Take((int)Math.Min(initialCount, (uint)initialMembers.Length)).ToArray();
            if (result.InitialConsoleWindow != 0 || initialCount != 0)
            {
                // Some hosts attach children despite CreateNoWindow. Detach only
                // this helper; never signal or change the inherited console.
                Win32(Native.FreeConsole(), "Detach helper from its initial console");
                result.DetachedInitialConsole = true;
            }
            Require(Native.GetConsoleWindow() == 0 && Native.GetConsoleProcessList(new uint[1], 1) == 0,
                "Helper must be detached before creating the isolated child console.");

            // CREATE_NEW_PROCESS_GROUP is ignored with CREATE_NEW_CONSOLE. This dedicated
            // hidden console is verified before broadcasting CTRL_BREAK to its members only.
            var security = new Native.SecurityAttributes { Length = (uint)Marshal.SizeOf<Native.SecurityAttributes>(), InheritHandle = true };
            using (var output = Native.CreateFile(stdout, 0x40000000, 1, ref security, 1, 0x80, 0))
            using (var error = Native.CreateFile(stderr, 0x40000000, 1, ref security, 1, 0x80, 0))
            using (var input = Native.CreateFile("NUL", 0x80000000, 3, ref security, 3, 0x80, 0))
            {
                Win32(!output.IsInvalid && !error.IsInvalid && !input.IsInvalid, "Create owned standard handles");
                var startup = new Native.StartupInfo {
                    Size = (uint)Marshal.SizeOf<Native.StartupInfo>(), Flags = 0x101, ShowWindow = 0,
                    StandardInput = input.DangerousGetHandle(), StandardOutput = output.DangerousGetHandle(), StandardError = error.DangerousGetHandle()
                };
                var command = new StringBuilder(string.Join(" ", new[] { dotnet, compiler, manifest }.Select(Quote)));
                Win32(Native.CreateProcess(dotnet, command, 0, 0, true, 0x10, 0, Path.GetDirectoryName(manifest)!, ref startup, out var child), "Create hidden isolated Native CLI");
                process = child.Process;
                Native.CloseHandle(child.Thread);
                result.ProcessId = child.ProcessId;
            }
            Win32(Native.GetProcessTimes(process, out long creation, out _, out _, out _), "Read owned process start time");
            result.StartTimeUtcTicks = DateTime.FromFileTimeUtc(creation).Ticks;
            var processImage = new StringBuilder(32768); uint imageLength = (uint)processImage.Capacity;
            Win32(Native.QueryFullProcessImageName(process, 0, processImage, ref imageLength), "Read owned process executable");
            Require(SamePath(processImage.ToString(), dotnet), "Created process image is not the supplied dotnet executable.");
            var wait = Stopwatch.StartNew();
            while (!File.Exists(signalPath))
            {
                Require(Native.WaitForSingleObject(process, 0) == WaitTimeout, "Native CLI exited before the interruption gate.");
                Require(wait.Elapsed < TimeSpan.FromSeconds(40), "Interruption gate was not reached within 40 seconds.");
                Thread.Sleep(20);
            }
            result.GateWaitMilliseconds = wait.Elapsed.TotalMilliseconds;
            NoReparse(signalPath);
            using (var signal = JsonDocument.Parse(File.ReadAllText(signalPath)))
            {
                var value = signal.RootElement;
                Require(value.GetProperty("Phase").GetString() == result.Phase, "Signal phase differs from the actual test request.");
                Require(value.GetProperty("ProcessId").GetUInt32() == result.ProcessId, "Signal PID differs from the exact owned child.");
                Require(value.GetProperty("StartTimeUtcTicks").GetInt64() == result.StartTimeUtcTicks, "Signal process start time differs.");
                Require(SamePath(value.GetProperty("CompilerAssembly").GetString()!, compiler), "Signal compiler identity differs.");
                Require(Guid.Parse(value.GetProperty("GeneratorModuleVersionId").GetString()!) == generatorId, "Signal peer identity differs.");
                result.Signal = value.Clone(); result.SignalValidated = true;
            }
            Require(!File.Exists(release), "Release file appeared before cancellation.");
            Require(Native.WaitForSingleObject(process, 0) == WaitTimeout, "Owned child already exited at the gate.");
            Win32(Native.AttachConsole(result.ProcessId), "Attach only to the owned child console"); attached = true;
            // AttachConsole resets handlers, so install this one afterwards.
            Win32(Native.SetConsoleCtrlHandler(ConsumeSignal, true), "Install helper control handler"); handlerInstalled = true;
            nint console = Native.GetConsoleWindow(); result.ConsoleWindow = console.ToInt64();
            result.Hidden = !Native.IsWindowVisible(console);
            Require(result.Hidden, "The isolated console became visible.");
            Require(Native.GetForegroundWindow().ToInt64() == result.ForegroundBefore, "Foreground changed before cancellation.");
            var members = new uint[8]; uint count = Native.GetConsoleProcessList(members, (uint)members.Length);
            result.ConsoleMembers = members.Take((int)Math.Min(count, (uint)members.Length)).ToArray();
            Require(count == 2 && result.ConsoleMembers.Order().SequenceEqual(new[] { result.ProcessId, (uint)Environment.ProcessId }.Order()),
                "Do not broadcast unless the console contains exactly the child and this helper.");
            result.GenerateSucceeded = Native.GenerateConsoleCtrlEvent(1, 0);
            Win32(result.GenerateSucceeded, "Generate CTRL_BREAK_EVENT in the verified isolated console");
            wait.Restart();
            Require(Native.WaitForSingleObject(process, 15000) == 0, "Native CLI did not terminate within 15 seconds after CTRL_BREAK.");
            result.CancellationWaitMilliseconds = wait.Elapsed.TotalMilliseconds;
            result.ChildExited = true;
            Win32(Native.GetExitCodeProcess(process, out uint exit), "Read Native CLI exit code"); result.ExitCode = exit;
            Require(exit == 1, "Cancelled Native CLI must return its handled failure code 1.");
            while (Volatile.Read(ref receivedBreaks) == 0 && wait.Elapsed < TimeSpan.FromSeconds(16)) Thread.Sleep(10);
            Require(Volatile.Read(ref receivedBreaks) > 0, "Helper did not consume the broadcast control signal.");
            Require(!Native.IsWindowVisible(Native.GetConsoleWindow()), "Isolated console became visible after cancellation.");
            Require(!File.Exists(release), "Cancellation must not create or rely on a release file.");
            string diagnosticPrefix = manifest + "(1,1): error TX0306:";
            string legacyDiagnosticPrefix = manifest + "(1,1): error WXSG0306:";
            result.CancellationDiagnostic = (File.ReadAllText(stdout) + "\n" + File.ReadAllText(stderr)).Split('\n')
                .FirstOrDefault(line =>
                    (line.StartsWith(diagnosticPrefix, StringComparison.OrdinalIgnoreCase) ||
                     line.StartsWith(legacyDiagnosticPrefix, StringComparison.OrdinalIgnoreCase)) &&
                    line.Contains("cancel", StringComparison.OrdinalIgnoreCase))?.Trim();
            Require(result.CancellationDiagnostic is not null, "Expected a cancellation diagnostic owned by the actual manifest.");
            Require(Hash(compiler) == result.CompilerSHA256, "Installed compiler changed during the test.");
            result.Passed = true;
        }
        catch (Exception error) { result.Error = error.ToString(); }
        finally
        {
            if (process != 0)
            {
                if (Native.WaitForSingleObject(process, 0) == WaitTimeout)
                {
                    result.Killed = true; result.Passed = false;
                    if (!Native.TerminateProcess(process, 1)) result.CleanupError = new Win32Exception(Marshal.GetLastWin32Error(), "Terminate exact owned process").ToString();
                    result.ChildExited = Native.WaitForSingleObject(process, 5000) == 0;
                }
                Native.CloseHandle(process);
            }
            if (handlerInstalled) Native.SetConsoleCtrlHandler(ConsumeSignal, false);
            if (attached && !Native.FreeConsole()) { result.Passed = false; result.CleanupError = new Win32Exception(Marshal.GetLastWin32Error(), "Detach helper console").ToString(); }
            result.HelperBreakSignals = Volatile.Read(ref receivedBreaks);
            result.ForegroundAfter = OperatingSystem.IsWindows() ? Native.GetForegroundWindow().ToInt64() : 0;
            result.FocusUnchanged = result.ForegroundBefore == result.ForegroundAfter;
            result.Passed &= result.FocusUnchanged && !result.Killed;
            if (resultPath is not null)
            {
                NoReparse(resultPath);
                using var output = new FileStream(resultPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                JsonSerializer.Serialize(output, result, new JsonSerializerOptions { WriteIndented = true });
            }
        }
        return result.Passed ? 0 : 1;
    }

    private static string ExistingFile(string path)
    {
        Require(Path.IsPathFullyQualified(path), "Paths must be fully qualified.");
        var full = Path.GetFullPath(path); Require(File.Exists(full), "Required file missing: " + full); return full;
    }
    private static string TaskFile(string path, string taskRoot, bool mustExist)
    {
        Require(Path.IsPathFullyQualified(path), "Task paths must be fully qualified.");
        var full = Path.GetFullPath(path);
        Require(full.StartsWith(taskRoot, StringComparison.OrdinalIgnoreCase), "Task files must stay beneath the probe output directory.");
        NoReparse(full);
        Require(Directory.Exists(Path.GetDirectoryName(full)), "Task output parent must already exist.");
        Require(mustExist ? File.Exists(full) : !File.Exists(full) && !Directory.Exists(full), "Task file existence does not match its role: " + full);
        return full;
    }
    private static void NoReparse(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
            if (File.Exists(current) || Directory.Exists(current))
                Require((File.GetAttributes(current) & FileAttributes.ReparsePoint) == 0, "Reparse points are not allowed in task paths: " + current);
    }
    private static bool SamePath(string left, string right) =>
        Path.GetFullPath(left).Equals(Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static void Win32(bool value, string operation) { if (!value) throw new Win32Exception(Marshal.GetLastWin32Error(), operation); }
    private static string Quote(string value)
    {
        var output = new StringBuilder("\""); int slashes = 0;
        foreach (char ch in value)
        {
            if (ch == '\\') { slashes++; continue; }
            output.Append('\\', ch == '"' ? slashes * 2 + 1 : slashes).Append(ch); slashes = 0;
        }
        return output.Append('\\', slashes * 2).Append('"').ToString();
    }

    private sealed class Result
    {
        public bool Passed { get; set; }
        public uint ProcessId { get; set; }
        public long StartTimeUtcTicks { get; set; }
        public string? CompilerAssembly { get; set; }
        public string? CompilerSHA256 { get; set; }
        public string? Manifest { get; set; }
        public string? Phase { get; set; }
        public string? SignalPath { get; set; }
        public string? ReleasePath { get; set; }
        public string? GeneratorModuleVersionId { get; set; }
        public JsonElement? Signal { get; set; }
        public bool SignalValidated { get; set; }
        public uint[] ConsoleMembers { get; set; } = [];
        public long InitialConsoleWindow { get; set; }
        public uint[] InitialConsoleMembers { get; set; } = [];
        public bool DetachedInitialConsole { get; set; }
        public long ConsoleWindow { get; set; }
        public bool Hidden { get; set; }
        public bool GenerateSucceeded { get; set; }
        public uint? ExitCode { get; set; }
        public bool ChildExited { get; set; }
        public bool Killed { get; set; }
        public bool NoKill => !Killed;
        public int HelperBreakSignals { get; set; }
        public double GateWaitMilliseconds { get; set; }
        public double CancellationWaitMilliseconds { get; set; }
        public string? CancellationDiagnostic { get; set; }
        public long ForegroundBefore { get; set; }
        public long ForegroundAfter { get; set; }
        public bool FocusUnchanged { get; set; }
        public string? Error { get; set; }
        public string? CleanupError { get; set; }
    }

    private static class Native
    {
        internal delegate bool Handler(uint kind);
        [StructLayout(LayoutKind.Sequential)] internal struct SecurityAttributes
        { internal uint Length; internal nint Descriptor; [MarshalAs(UnmanagedType.Bool)] internal bool InheritHandle; }
        [StructLayout(LayoutKind.Sequential)] internal struct StartupInfo
        {
            internal uint Size; internal nint Reserved, Desktop, Title;
            internal uint X, Y, Width, Height, XChars, YChars, Fill, Flags;
            internal ushort ShowWindow, ReservedBytes; internal nint ReservedData, StandardInput, StandardOutput, StandardError;
        }
        [StructLayout(LayoutKind.Sequential)] internal struct ProcessInformation
        { internal nint Process, Thread; internal uint ProcessId, ThreadId; }
        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern SafeFileHandle CreateFile(string path, uint access, uint share, ref SecurityAttributes security, uint creation, uint attributes, nint template);
        [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool CreateProcess(string application, StringBuilder command, nint processSecurity, nint threadSecurity,
            [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, nint environment, string directory, ref StartupInfo startup, out ProcessInformation process);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetProcessTimes(nint process, out long creation, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool QueryFullProcessImageName(nint process, uint flags, StringBuilder path, ref uint length);
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern uint WaitForSingleObject(nint handle, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetExitCodeProcess(nint process, out uint exit);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool TerminateProcess(nint process, uint exit);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool CloseHandle(nint handle);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool AttachConsole(uint process);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool FreeConsole();
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern nint GetConsoleWindow();
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern uint GetConsoleProcessList([Out] uint[] processes, uint count);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetConsoleCtrlHandler(Handler handler, [MarshalAs(UnmanagedType.Bool)] bool add);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GenerateConsoleCtrlEvent(uint kind, uint group);
        [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsWindowVisible(nint window);
    }
}