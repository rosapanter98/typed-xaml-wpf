using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using EnvDTE;
using EnvDTE80;
using Process = System.Diagnostics.Process;
using SystemException = System.Exception;
using Thread = System.Threading.Thread;

internal static partial class Program
{
    private const string RunVariable = "TYPED_XAML_LIVE_RUN";
    private const string FixtureVariable = "TYPED_XAML_LIVE_FIXTURE";
    private const string TerminalMarker = "PRIMARY_COMPLETE=";
    private const string UnavailableInputDesktop = "[unavailable]";
    private const uint CreateSuspended = 0x00000004;
    private const uint KillOnJobClose = 0x00002000;
    private const uint HandleInherit = 0x00000001;
    private const uint WaitTimeout = 258;
    private const uint CleanupExit = 125;
    private const int DefaultSolutionStartupSeconds = 85;
    // Cold hosted profiles can still be loading Driver Kit or designer packages
    // after three minutes. WaitForSolution returns as soon as the fixture opens.
    private const int HostedSolutionStartupSeconds = 360;
    private static int ObserverSeconds =>
        // The full editor matrix includes per-item Tab commits and buffer restores.
        // WaitForObserver still stops stalled extended runs after 45 seconds of silence.
        Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_MEMBER_COMPLETION") == "1" ? 900 : 150;
    private static readonly JsonSerializerOptions JsonSettings = new() { WriteIndented = true };

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This smoke test requires Windows.");
            if (args is [var mode, var workerDevenv, var workerSolution, var workerRun, var workerSuffix, var workerXaml, var job] && mode is "--worker" or "--designer-worker")
            {
                return RunWorker(Validate(workerDevenv, workerSolution, workerRun, workerSuffix, workerXaml, mode == "--designer-worker"),
                    new IntPtr(long.Parse(job, CultureInfo.InvariantCulture)));
            }
            if (args is [var devenv, var solution, var run, var suffix, var xaml])
                return Launch(Validate(devenv, solution, run, suffix, xaml));
            if (args is ["--designer", var designerDevenv, var designerSolution, var designerRun, var designerSuffix, var designerXaml])
                return Launch(Validate(designerDevenv, designerSolution, designerRun, designerSuffix, designerXaml, designer: true));
            throw new ArgumentException("Use VisualStudioLiveSmoke.Host.exe [--designer] <devenv.exe> <solution.sln> <run-directory> <suffix> <XAML file>.");
        }
        catch (SystemException error)
        {
            Console.Error.WriteLine(error);
            return 2;
        }
    }

    private static Inputs Validate(string devenv, string solution, string run, string suffix, string xaml, bool designer = false)
    {
        if (!Regex.IsMatch(suffix, @"\ATypedXamlLive[0-9a-f]{10}\z", RegexOptions.CultureInvariant))
            throw new ArgumentException("Use a fresh TypedXamlLive profile suffix followed by ten lowercase hexadecimal digits.");
        var executable = RequireFile(devenv, ".exe");
        if (!Path.GetFileName(executable).Equals("devenv.exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select an absolute path to devenv.exe.");
        solution = RequireFile(solution, ".sln");
        xaml = RequireFile(xaml, ".xaml");
        var fixture = Path.GetDirectoryName(solution)!;
        var relative = Path.GetRelativePath(fixture, xaml);
        if (Path.IsPathRooted(relative) || relative.StartsWith(@"..\", StringComparison.Ordinal))
            throw new ArgumentException("The live XAML must belong to the fixture solution directory.");
        if (!Path.IsPathFullyQualified(run))
            throw new ArgumentException("An absolute run directory is required.");
        run = Path.TrimEndingDirectorySeparator(Path.GetFullPath(run));
        if (designer)
        {
            var testCase = Path.GetFileNameWithoutExtension(xaml);
            var expectedRun = Path.GetFullPath(Path.Combine(fixture, "..", "designer", testCase));
            if (testCase is not ("Stock" or "WithData" or "WithoutData" or "Legacy") ||
                !string.Equals(Path.GetDirectoryName(xaml), Path.Combine(fixture, "Designer"), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(run, expectedRun, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("A Designer case must use the matching isolated fixture and receipt directory.");
        }
        return new Inputs(executable, solution, run, suffix, xaml, designer);
    }

    private static string RequireFile(string path, string extension)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"An absolute {extension} file path is required.");
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("The supplied file does not exist.", fullPath);
        return fullPath;
    }

    private static (int Seconds, bool InitializeProfile, bool SkipBrowserLink) StartupPolicy(Inputs inputs)
    {
        var hosted = Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted";
        var version = FileVersionInfo.GetVersionInfo(inputs.Devenv);
        if (version.FileMajorPart == 18)
            return (hosted ? HostedSolutionStartupSeconds : DefaultSolutionStartupSeconds, true, hosted);
        // Each Designer case has a new profile too. First-launch setup can block DTE registration.
        if (hosted && version.FileMajorPart == 17 && version.FileMinorPart == 14)
            return (HostedSolutionStartupSeconds, true, false);
        return (DefaultSolutionStartupSeconds, Environment.GetEnvironmentVariable("TYPED_XAML_LIVE_VS_FLOOR") == "1", false);
    }

    private static string CreateHostedProfile(Inputs inputs)
    {
        // Browser Link can stall hosted VS 2026 during settings import, before DTE registration.
        var source = Path.Combine(Path.GetDirectoryName(inputs.Devenv)!, "Profiles", "General.vssettings");
        var settings = XDocument.Load(source, LoadOptions.PreserveWhitespace);
        settings.Root!.Elements("Category")
            .Where(category => (string?)category.Attribute("PackageName") == "EurekaPackage")
            .Remove();
        var copy = Path.Combine(inputs.Run, "General.vssettings");
        using var stream = File.Open(copy, FileMode.CreateNew, FileAccess.Write);
        settings.Save(stream, SaveOptions.DisableFormatting);
        return copy;
    }

    private static int Launch(Inputs inputs)
    {
        var workerSeconds = StartupPolicy(inputs).Seconds + ObserverSeconds + 30;
        var run = Directory.CreateDirectory(inputs.Run);
        if (run.Attributes.HasFlag(FileAttributes.ReparsePoint) || run.EnumerateFileSystemInfos().Any())
            throw new InvalidOperationException("Use a new or empty run directory that is not a reparse point.");

        var inputBefore = Native.InputDesktopName();
        var foregroundBefore = Native.GetForegroundWindow();
        var inputDesktopAvailable = inputBefore != UnavailableInputDesktop;
        var neverInput = CanUsePrivateDesktop(inputs.Suffix, inputBefore, foregroundBefore);
        if (!neverInput)
            throw new InvalidOperationException("Use a different input desktop or a non-interactive session with no foreground window.");

        var scratch = run.CreateSubdirectory("tmp").FullName;
        Environment.SetEnvironmentVariable(RunVariable, run.FullName);
        Environment.SetEnvironmentVariable(FixtureVariable, inputs.Xaml);
        Environment.SetEnvironmentVariable("TEMP", scratch);
        Environment.SetEnvironmentVariable("TMP", scratch);

        IntPtr desktop = IntPtr.Zero;
        IntPtr job = IntPtr.Zero;
        var worker = default(Native.ProcessInfo);
        var workerAssigned = false;
        var exit = 2;
        string? launcherError = null;
        try
        {
            desktop = Native.CreateDesktop(inputs.Suffix, IntPtr.Zero, IntPtr.Zero, 0, 0x1ff, IntPtr.Zero);
            if (desktop == IntPtr.Zero) throw new Win32Exception();
            job = Native.CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero) throw new Win32Exception();
            var limits = new Native.ExtendedJobLimits();
            limits.Basic.LimitFlags = KillOnJobClose;
            Native.Require(Native.SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<Native.ExtendedJobLimits>()));
            Native.Require(Native.SetHandleInformation(job, HandleInherit, HandleInherit));

            var appHost = Environment.ProcessPath ?? throw new InvalidOperationException("No launcher apphost path.");
            if (!Path.GetFileName(appHost).Equals("VisualStudioLiveSmoke.Host.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Run the built VisualStudioLiveSmoke.Host.exe apphost directly.");

            worker = Native.Start(appHost, run.FullName, inputs.Suffix, true, CreateSuspended,
                inputs.Designer ? "--designer-worker" : "--worker", inputs.Devenv, inputs.Solution, inputs.Run, inputs.Suffix, inputs.Xaml,
                job.ToInt64().ToString(CultureInfo.InvariantCulture));
            Native.Require(Native.SetHandleInformation(job, HandleInherit, 0));
            Native.Require(Native.AssignProcessToJobObject(job, worker.Process));
            workerAssigned = true;
            if (Native.ResumeThread(worker.Thread) == uint.MaxValue) throw new Win32Exception();

            var deadline = Stopwatch.StartNew();
            while (true)
            {
                var wait = Native.WaitForSingleObject(worker.Process, 250);
                var input = Native.InputDesktopName();
                inputDesktopAvailable &= input != UnavailableInputDesktop;
                neverInput &= CanUsePrivateDesktop(inputs.Suffix, input, Native.GetForegroundWindow());
                if (!neverInput)
                    throw new InvalidOperationException("A foreground window or input desktop invalidated private desktop isolation.");
                if (wait == 0)
                {
                    Native.Require(Native.GetExitCodeProcess(worker.Process, out var workerExit));
                    exit = (int)workerExit;
                    break;
                }
                if (wait != WaitTimeout) throw new Win32Exception();
                if (deadline.Elapsed >= TimeSpan.FromSeconds(workerSeconds))
                    throw new TimeoutException($"The private Visual Studio worker exceeded its {workerSeconds}-second deadline.");
            }
        }
        catch (SystemException error)
        {
            launcherError = error.ToString();
            throw;
        }
        finally
        {
            uint? activeJobProcesses = null;
            string? cleanupError = null;
            try { StopOwnedProcesses(job, worker.Process, workerAssigned, out activeJobProcesses); }
            catch (SystemException error)
            {
                exit = 2;
                cleanupError = error.ToString();
            }
            finally
            {
                if (worker.Process != IntPtr.Zero) Native.CloseHandle(worker.Process);
                if (worker.Thread != IntPtr.Zero) Native.CloseHandle(worker.Thread);
                if (job != IntPtr.Zero) Native.CloseHandle(job);
                if (desktop != IntPtr.Zero) Native.CloseDesktop(desktop);
            }

            var inputAfter = Native.InputDesktopName();
            var foregroundAfter = Native.GetForegroundWindow();
            inputDesktopAvailable &= inputAfter != UnavailableInputDesktop;
            neverInput &= CanUsePrivateDesktop(inputs.Suffix, inputAfter, foregroundAfter);
            if (!neverInput)
            {
                exit = 2;
                launcherError ??= "The final input desktop check did not prove isolation.";
            }
            var receipt = new
            {
                Executable = inputs.Devenv, RootSuffix = inputs.Suffix, PrivateDesktop = inputs.Suffix,
                WorkerPid = worker.ProcessId, Exit = exit, Error = launcherError,
                CleanupComplete = cleanupError is null, ActiveJobProcesses = activeJobProcesses, CleanupError = cleanupError,
                ForegroundBefore = foregroundBefore.ToInt64(), ForegroundAfter = foregroundAfter.ToInt64(),
                ForegroundUnchanged = foregroundBefore == foregroundAfter,
                InputDesktopBefore = inputBefore, InputDesktopAfter = inputAfter, InputDesktopAvailable = inputDesktopAvailable,
                ControlledDesktopNeverInput = neverInput
            };
            WriteReceipt(run.FullName, "launcher.json", receipt);
            Console.WriteLine($"Private Visual Studio worker {worker.ProcessId} exited {exit}. Receipts: {run.FullName}");
        }
        return exit;
    }

    private static void StopOwnedProcesses(IntPtr job, IntPtr worker, bool workerAssigned, out uint? activeJobProcesses)
    {
        activeJobProcesses = null;
        // Only this exact suspended worker can exist outside the owned job.
        if (!workerAssigned && worker != IntPtr.Zero)
        {
            if (Native.WaitForSingleObject(worker, 0) == WaitTimeout)
                Native.Require(Native.TerminateProcess(worker, CleanupExit));
            if (Native.WaitForSingleObject(worker, 5000) != 0)
                throw new TimeoutException("The suspended worker did not exit.");
        }

        if (job == IntPtr.Zero)
        {
            activeJobProcesses = 0;
            return;
        }

        Native.Require(Native.TerminateJobObject(job, CleanupExit));
        var timer = Stopwatch.StartNew();
        do
        {
            Native.Require(Native.QueryInformationJobObject(job, 1, out var accounting,
                (uint)Marshal.SizeOf<Native.BasicJobAccounting>(), out _));
            activeJobProcesses = accounting.ActiveProcesses;
            if (activeJobProcesses == 0) return;
            Thread.Sleep(100);
        } while (timer.Elapsed < TimeSpan.FromSeconds(15));

        throw new TimeoutException($"The private Visual Studio job still has {activeJobProcesses} active processes.");
    }

    private static bool CanUsePrivateDesktop(string privateDesktop, string inputDesktop, IntPtr foreground)
        => !inputDesktop.Equals(privateDesktop, StringComparison.OrdinalIgnoreCase) &&
            (inputDesktop != UnavailableInputDesktop || foreground == IntPtr.Zero);

    private static int RunWorker(Inputs inputs, IntPtr job)
    {
        using var log = new StreamWriter(Path.Combine(inputs.Run, "worker.log")) { AutoFlush = true };
        Console.SetOut(log);
        Console.SetError(log);
        var trace = Path.Combine(inputs.Run, inputs.Designer ? "design-events.jsonl" : "diagnostics.log");
        var activityLog = Path.Combine(inputs.Run, "activity.xml");
        var started = default(Native.ProcessInfo);
        DTE2? dte = null;
        EnvDTE.Window? markup = null;
        string? ideVersion = null;
        string? primary = null;
        string? ideExecutable = null;
        string? error = null;
        var observedByOwner = false;
        var observationComplete = false;
        try
        {
            if (Native.HandleName(Native.GetThreadDesktop(Native.GetCurrentThreadId())) != inputs.Suffix ||
                !CanUsePrivateDesktop(inputs.Suffix, Native.InputDesktopName(), Native.GetForegroundWindow()))
                throw new InvalidOperationException("The worker did not start on the private, non-input desktop.");
            Native.Require(Native.SetHandleInformation(job, HandleInherit, 0));
            using var worker = Process.GetCurrentProcess();
            RequireOwned(worker.Handle, job);

            // Initialize this disposable editor profile without showing the first-launch dialog.
            var (startupSeconds, initializeProfile, skipBrowserLink) = StartupPolicy(inputs);
            string[] profileInitialization = initializeProfile
                ? ["/ResetSettings", skipBrowserLink ? CreateHostedProfile(inputs) : "General"]
                : [];
            started = Native.Start(inputs.Devenv, Path.GetDirectoryName(inputs.Solution)!, inputs.Suffix, false, 0,
                [inputs.Solution, "/RootSuffix", inputs.Suffix, .. profileInitialization, "/NoSplash", "/Log", activityLog]);
            RequireOwned(started.Process, job);
            if (!inputs.Designer)
            {
                Native.CloseHandle(job);
                job = IntPtr.Zero;
            }
            Console.WriteLine($"Private VS PID={started.ProcessId}, executable={inputs.Devenv}, solution={inputs.Solution}");

            using var ide = Process.GetProcessById((int)started.ProcessId);
            ideExecutable = Native.ProcessImagePath(started.Process);
            if (!string.Equals(ideExecutable, inputs.Devenv, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The owned IDE process did not load the selected Visual Studio executable.");
            var connected = WaitForSolution(ide, inputs, startupSeconds);
            dte = connected;
            ideVersion = RetryCom(() => connected.Version);
            Console.WriteLine($"Opening {inputs.Xaml} in private Visual Studio {ideVersion}.");
            if (inputs.Designer)
            {
                markup = OpenDesigner(connected, inputs);
                primary = WaitForDesigner(connected, inputs, trace, ide, job);
                observedByOwner = true;
                observationComplete = true;
            }
            else
            {
                markup = RetryCom(() => connected.ItemOperations.OpenFile(inputs.Xaml, EnvDTE.Constants.vsViewKindPrimary));
                var observation = WaitForObserver(trace, ide);
                primary = observation.Terminal;
                observedByOwner = observation.OwnedObserver;
                observationComplete = observedByOwner && observation.Passed;
                if (!observationComplete)
                    throw new InvalidOperationException("The owned Visual Studio editor did not complete the live diagnostics scenario.");
            }
            Console.WriteLine(primary);
        }
        catch (SystemException failure)
        {
            error = failure.ToString();
            Console.WriteLine(error);
        }
        finally
        {
            var ownedWindowTitles = started.ProcessId == 0
                ? Array.Empty<string>()
                : Native.WindowTitlesOnCurrentDesktop(started.ProcessId);
            WriteReceipt(inputs.Run, "result.json", new
            {
                Executable = ideExecutable, ExpectedExecutable = inputs.Devenv,
                FileVersion = ideExecutable is null ? null : FileVersionInfo.GetVersionInfo(ideExecutable).FileVersion,
                IdeVersion = ideVersion,
                IdePid = started.ProcessId, RootSuffix = inputs.Suffix, Desktop = inputs.Suffix, Solution = inputs.Solution, Xaml = inputs.Xaml,
                OwnedObserver = observedByOwner, Primary = primary, ObservationComplete = observationComplete, Error = error, Trace = trace,
                OwnedWindowTitles = ownedWindowTitles
            });
            foreach (var caption in ownedWindowTitles)
                Console.WriteLine($"Owned VS window: {caption}");
            if (markup is not null)
            {
                try { RetryCom(() => { markup.Close(vsSaveChanges.vsSaveChangesNo); return true; }); }
                catch (COMException failure) { Console.WriteLine($"Closing the disposable XAML document: {failure.HResult:X8}."); }
            }
            if (dte is not null)
            {
                try { dte.Quit(); }
                catch (COMException failure) { Console.WriteLine($"Quitting the owned Visual Studio process: {failure.HResult:X8}."); }
            }
            if (started.Thread != IntPtr.Zero) Native.CloseHandle(started.Thread);
            if (started.Process != IntPtr.Zero) Native.CloseHandle(started.Process);
            if (job != IntPtr.Zero) Native.CloseHandle(job);
        }
        return observationComplete ? 0 : 3;
    }

    private static (string Terminal, bool OwnedObserver, bool Passed) WaitForObserver(string trace, Process ide)
    {
        var timer = Stopwatch.StartNew();
        var pid = "PID=" + ide.Id.ToString(CultureInfo.InvariantCulture);
        // The expanded editor suite can outlive the original aggregate budget even
        // when each scenario passes on time. Bound both inactivity and total runtime.
        var limit = TimeSpan.FromSeconds(ObserverSeconds);
        var lastProgress = TimeSpan.Zero;
        long previousLength = 0;
        while (timer.Elapsed < limit)
        {
            try
            {
                if (File.Exists(trace))
                {
                    using var input = new StreamReader(new FileStream(trace, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                    if (input.BaseStream.Length > previousLength)
                    {
                        previousLength = input.BaseStream.Length;
                        lastProgress = timer.Elapsed;
                    }
                    while (input.ReadLine() is { } line)
                    {
                        var markerAt = line.IndexOf(TerminalMarker, StringComparison.Ordinal);
                        if (markerAt < 0) continue;
                        var fields = line[(markerAt + TerminalMarker.Length)..].Split(';', 3);
                        if (fields.Length != 3 || !bool.TryParse(fields[0].Trim(), out var passed)) continue;
                        if (!fields[1].Trim().Equals(pid, StringComparison.Ordinal))
                            throw new InvalidOperationException("The terminal observer PID does not match the owned Visual Studio process.");
                        return (line, true, passed);
                    }
                }
            }
            catch (IOException) { /* The observer can be appending diagnostics. */ }
            if (ide.HasExited) break;
            if (timer.Elapsed > TimeSpan.FromSeconds(150) && timer.Elapsed - lastProgress > TimeSpan.FromSeconds(45))
                throw new TimeoutException("The extended editor checks stopped reporting progress for 45 seconds.");
            Thread.Sleep(160);
        }
        throw new TimeoutException($"The private editor did not reach {TerminalMarker}; Visual Studio exited={ide.HasExited}.");
    }

    private sealed class DteStartup
    {
        public bool OwnedMonikerSeen;
        public bool DteBound;
        public string Stage = "waiting for the owned process";
        public string? LastFailureStage;
        public int? LastComHResult;
        public int? LastUnreadableMonikerHResult;

        public void RecordFailure(SystemException error)
        {
            LastFailureStage = Stage;
            LastComHResult = error.HResult;
        }
    }

    private static string FormatHResult(int? value)
        => value is { } status ? "0x" + status.ToString("X8", CultureInfo.InvariantCulture) : "unavailable";

    private static DTE2 WaitForSolution(Process process, Inputs inputs, int startupSeconds)
    {
        var timer = Stopwatch.StartNew();
        var progress = new DteStartup();
        string? lastSolutionPath = null;
        int? lastProjectCount = null;
        var budget = TimeSpan.FromSeconds(startupSeconds);
        while (!process.HasExited && timer.Elapsed < budget)
        {
            try
            {
                if (FindDte(process.Id, progress) is { } dte)
                {
                    progress.DteBound = true;
                    progress.Stage = "checking the owned profile";
                    var registryRoot = dte.RegistryRoot;
                    if (!registryRoot.EndsWith(inputs.Suffix, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The owned IDE did not use its isolated RootSuffix.");
                    progress.Stage = "reading the solution path";
                    var solution = dte.Solution;
                    lastSolutionPath = solution.FullName;
                    lastProjectCount = null;
                    if (string.Equals(lastSolutionPath, inputs.Solution, StringComparison.OrdinalIgnoreCase))
                    {
                        progress.Stage = "reading the fixture project count";
                        lastProjectCount = solution.Projects.Count;
                        if (lastProjectCount > 0)
                            return dte;
                    }
                }
            }
            catch (COMException error) { progress.RecordFailure(error); }
            Thread.Sleep(250);
        }
        throw new TimeoutException($"The owned Visual Studio instance did not open the fixture solution; startup budget={startupSeconds} seconds, " +
            $"exited={process.HasExited}, owned DTE moniker seen={progress.OwnedMonikerSeen}, DTE bound={progress.DteBound}, " +
            $"last stage={progress.Stage}, last COM HRESULT={FormatHResult(progress.LastComHResult)} " +
            $"at {progress.LastFailureStage ?? "unavailable"}, " +
            $"unidentified ROT entry HRESULT={FormatHResult(progress.LastUnreadableMonikerHResult)}, " +
            $"last solution={JsonSerializer.Serialize(lastSolutionPath)}, " +
            $"fixture project count={lastProjectCount?.ToString(CultureInfo.InvariantCulture) ?? "unavailable"}. See activity.xml.");
    }

    private static DTE2? FindDte(int pid, DteStartup progress)
    {
        progress.Stage = "enumerating the Running Object Table";
        Marshal.ThrowExceptionForHR(Native.GetRunningObjectTable(0, out var table));
        try
        {
            Marshal.ThrowExceptionForHR(Native.CreateBindCtx(0, out var context));
            try
            {
                table!.EnumRunning(out var monikers);
                try
                {
                    var entry = new IMoniker[1];
                    var expectedPid = ":" + pid.ToString(CultureInfo.InvariantCulture);
                    int status;
                    while ((status = monikers.Next(1, entry, IntPtr.Zero)) == 0)
                    {
                        var moniker = entry[0];
                        try
                        {
                            string name;
                            try { moniker.GetDisplayName(context!, null, out name); }
                            catch (SystemException error) when (error is COMException or UnauthorizedAccessException)
                            {
                                // Its PID is unknown. Record only HRESULT and keep looking for the owned IDE.
                                progress.LastUnreadableMonikerHResult = error.HResult;
                                continue;
                            }
                            if (!name.StartsWith("!VisualStudio.DTE.", StringComparison.OrdinalIgnoreCase) ||
                                !name.EndsWith(expectedPid, StringComparison.Ordinal)) continue;

                            progress.OwnedMonikerSeen = true;
                            progress.Stage = "binding the owned DTE moniker";
                            try
                            {
                                Marshal.ThrowExceptionForHR(table.GetObject(moniker, out var instance));
                                return (DTE2)instance;
                            }
                            catch (UnauthorizedAccessException error)
                            {
                                progress.RecordFailure(error);
                                return null;
                            }
                        }
                        finally { Marshal.ReleaseComObject(moniker); }
                    }
                    Marshal.ThrowExceptionForHR(status);
                    return null;
                }
                finally { Marshal.ReleaseComObject(monikers); }
            }
            finally { Marshal.ReleaseComObject(context!); }
        }
        finally { Marshal.ReleaseComObject(table!); }
    }

    private static void RequireOwned(IntPtr process, IntPtr job)
    {
        Native.Require(Native.IsProcessInJob(process, job, out var owned));
        if (!owned) throw new InvalidOperationException("A process is outside this test's private job.");
    }

    private static T RetryCom<T>(Func<T> action)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            try { return action(); }
            catch (COMException error) when ((error.HResult is unchecked((int)0x80010001) or unchecked((int)0x8001010A)) &&
                timer.Elapsed < TimeSpan.FromSeconds(6))
            {
                Thread.Sleep(200);
            }
        }
    }

    private static void WriteReceipt(string run, string name, object receipt)
        => File.WriteAllText(Path.Combine(run, name), JsonSerializer.Serialize(receipt, JsonSettings));

    private sealed record Inputs(string Devenv, string Solution, string Run, string Suffix, string Xaml, bool Designer);
}
