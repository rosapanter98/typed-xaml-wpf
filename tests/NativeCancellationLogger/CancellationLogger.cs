using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Build.Execution;
using Microsoft.Build.Framework;

namespace Wxsg.NativeCancellationLogger;

/// <summary>Requests scheduler cancellation only after approval from the isolated test runner.</summary>
public sealed class CancellationLogger : ILogger
{
    private readonly CancellationTokenSource stop = new();
    private Task? watcher;
    private IEventSource? events;
    private Exception? failure;
    private string commandPath = "";

    public LoggerVerbosity Verbosity { get; set; }
    public string? Parameters { get; set; }

    public void Initialize(IEventSource eventSource)
    {
        if (string.IsNullOrWhiteSpace(Parameters) || !Path.IsPathFullyQualified(Parameters))
            throw new LoggerException("Cancellation logger requires an absolute test command path.");
        commandPath = Path.GetFullPath(Parameters);
        using var process = Process.GetCurrentProcess();
        var engine = typeof(BuildManager).Assembly;
        var sameEngine = ReferenceEquals(engine, eventSource.GetType().Assembly);
        WriteReceipt(".initialized.json", new
        {
            ProcessId = Environment.ProcessId,
            StartTimeUtcTicks = process.StartTime.ToUniversalTime().Ticks,
            LoggerModuleVersionId = typeof(CancellationLogger).Assembly.ManifestModule.ModuleVersionId.ToString("D"),
            SameEngineAssemblyReference = sameEngine,
            BuildAssemblyPath = engine.Location,
            BuildAssemblyModuleVersionId = engine.ManifestModule.ModuleVersionId.ToString("D"),
            EventSourceType = eventSource.GetType().FullName,
            BuildAssemblyLoadContext = AssemblyLoadContext.GetLoadContext(engine)?.Name
        });
        if (!sameEngine)
            throw new LoggerException("Test logger and event source do not share the same MSBuild engine assembly.");
        events = eventSource;
        eventSource.TaskStarted += OnTaskStarted;
        eventSource.TaskFinished += OnTaskFinished;
        eventSource.AnyEventRaised += OnEvent;
        watcher = Task.Run(Watch);
    }

    private void OnTaskStarted(object sender, TaskStartedEventArgs args)
    {
        if (args.TaskName is not ("WxsgPrepareNativeXaml" or "XamlToCSharpGenerator.Build.Tasks.WxsgPrepareNativeXaml")) return;
        WriteReceipt(".task-started.json", new
        {
            args.TaskName, ProcessId = Environment.ProcessId,
            TimestampUtcTicks = args.Timestamp.ToUniversalTime().Ticks,
            TaskId = args.BuildEventContext?.TaskId,
            NodeId = args.BuildEventContext?.NodeId,
            ProjectContextId = args.BuildEventContext?.ProjectContextId
        });
    }

    private void OnTaskFinished(object sender, TaskFinishedEventArgs args)
    {
        if (args.TaskName is not ("WxsgPrepareNativeXaml" or "XamlToCSharpGenerator.Build.Tasks.WxsgPrepareNativeXaml")) return;
        WriteReceipt(".task-finished.json", new
        {
            args.TaskName, args.Succeeded, ProcessId = Environment.ProcessId,
            TimestampUtcTicks = args.Timestamp.ToUniversalTime().Ticks,
            TaskId = args.BuildEventContext?.TaskId,
            NodeId = args.BuildEventContext?.NodeId,
            ProjectContextId = args.BuildEventContext?.ProjectContextId
        });
    }

    private void OnEvent(object sender, BuildEventArgs args)
    {
        if (args is not BuildCanceledEventArgs) return;
        WriteReceipt(".engine-canceled.json", new
        {
            EventType = args.GetType().Name, ProcessId = Environment.ProcessId,
            TimestampUtcTicks = args.Timestamp.ToUniversalTime().Ticks, args.Message
        });
    }

    private void Watch()
    {
        try
        {
            var elapsed = Stopwatch.StartNew();
            while (!File.Exists(commandPath))
            {
                if (stop.Token.WaitHandle.WaitOne(25)) return;
                if (elapsed.Elapsed > TimeSpan.FromSeconds(120))
                    throw new TimeoutException("No approved cancellation command arrived within 120 seconds.");
            }
            stop.Token.ThrowIfCancellationRequested();
            var command = JsonSerializer.Deserialize<CancelCommand>(File.ReadAllText(commandPath))
                ?? throw new InvalidDataException("Empty cancellation command.");
            using var process = Process.GetCurrentProcess();
            if (command.SchemaVersion != 1 || string.IsNullOrWhiteSpace(command.Phase)
                || command.BuildProcessId != Environment.ProcessId
                || command.BuildStartTimeUtcTicks != process.StartTime.ToUniversalTime().Ticks)
                throw new InvalidDataException("Cancellation command is not for this exact build process.");

            var signalPath = Path.GetFullPath(command.SignalPath);
            var gateRoot = Path.GetDirectoryName(commandPath)! + Path.DirectorySeparatorChar;
            if (!Path.IsPathFullyQualified(command.SignalPath)
                || !signalPath.StartsWith(gateRoot, StringComparison.OrdinalIgnoreCase)
                || Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(signalPath))) != command.SignalSHA256)
                throw new InvalidDataException("Approved Native signal differs from the observed test signal.");
            var signal = JsonSerializer.Deserialize<PauseSignal>(File.ReadAllText(signalPath))
                ?? throw new InvalidDataException("Empty Native signal.");
            if (signal.Phase != command.Phase || signal.ProcessId != command.NativeProcessId
                || signal.StartTimeUtcTicks != command.NativeStartTimeUtcTicks
                || !string.Equals(signal.CompilerAssembly, command.CompilerAssembly, StringComparison.OrdinalIgnoreCase)
                || signal.GeneratorModuleVersionId != command.GeneratorModuleVersionId)
                throw new InvalidDataException("Approved Native process identity differs from its signal.");
            if (!Path.IsPathFullyQualified(command.StagedRequestPath) || !File.Exists(command.StagedRequestPath))
                throw new InvalidDataException("The observed Native request stage is no longer present.");
            using var native = Process.GetProcessById(command.NativeProcessId);
            if (native.HasExited || native.StartTime.ToUniversalTime().Ticks != command.NativeStartTimeUtcTicks)
                throw new InvalidDataException("Approved Native process is no longer live.");

            var requested = DateTime.UtcNow.Ticks;
            WriteReceipt(".requested.json", new
            {
                command.Phase, ProcessId = Environment.ProcessId,
                StartTimeUtcTicks = command.BuildStartTimeUtcTicks,
                command.NativeProcessId, command.NativeStartTimeUtcTicks,
                RequestedUtcTicks = requested, Stage = "requested"
            });
            // Same public scheduler API used by MSBuild's cancellation handling.
            // No console input, native process kill, or generator release occurs here.
            BuildManager.DefaultBuildManager.CancelAllSubmissions();
            WriteReceipt(".completed.json", new
            {
                command.Phase, ProcessId = Environment.ProcessId,
                StartTimeUtcTicks = command.BuildStartTimeUtcTicks,
                command.NativeProcessId, command.NativeStartTimeUtcTicks,
                RequestedUtcTicks = requested, CompletedUtcTicks = DateTime.UtcNow.Ticks,
                Stage = "completed"
            });
        }
        catch (Exception error)
        {
            failure = error;
            try { WriteReceipt(".error.json", new { Exception = error.ToString() }); }
            catch (Exception receiptError) { failure = new AggregateException(error, receiptError); }
        }
    }

    public void Shutdown()
    {
        stop.Cancel();
        if (watcher is not null && !watcher.Wait(TimeSpan.FromSeconds(5)))
            throw new LoggerException("Cancellation logger did not stop within five seconds.");
        if (events is not null)
        {
            events.TaskStarted -= OnTaskStarted;
            events.TaskFinished -= OnTaskFinished;
            events.AnyEventRaised -= OnEvent;
        }
        stop.Dispose();
        if (failure is not null)
            throw new LoggerException("Cancellation test logger failed: " + failure);
    }

    private void WriteReceipt(string suffix, object value)
    {
        var destination = commandPath + suffix;
        var pending = destination + ".writing";
        using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(stream, value);
        File.Move(pending, destination);
    }

    private sealed record CancelCommand(int SchemaVersion, string Phase, int BuildProcessId,
        long BuildStartTimeUtcTicks, int NativeProcessId, long NativeStartTimeUtcTicks,
        string SignalPath, string SignalSHA256, string StagedRequestPath,
        string CompilerAssembly, string GeneratorModuleVersionId);

    private sealed record PauseSignal(string Phase, int ProcessId, long StartTimeUtcTicks,
        string CompilerAssembly, string GeneratorModuleVersionId);
}
