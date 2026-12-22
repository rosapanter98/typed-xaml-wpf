using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Execution;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

// Each edit gets an independent build lifetime and intermediate-directory lease.
// Keep one in-process node, just as a long-running MSBuild host can.
public sealed class BuildEdit : Task
{
    [Required] public string View { get; set; } = "";
    [Required] public int Pairs { get; set; }

    public override bool Execute()
    {
        var source = Path.GetDirectoryName(Path.GetFullPath(BuildEngine.ProjectFileOfTaskNode))!;
        var project = Path.Combine(source, "NativeBuildBenchmark", "NativeBuildBenchmark.csproj");
        var globals = ((IBuildEngine6)BuildEngine).GetGlobalProperties()
            .ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase);
        var assembly = Path.Combine(globals["ArtifactsPath"], "bin", "NativeBuildBenchmark", "release", "NativeBuildBenchmark.dll");
        using var manager = new BuildManager();
        var continuous = globals.TryGetValue("BenchContinuous", out var mode) && bool.TryParse(mode, out var enabled) && enabled;
        var requests = 0;
        for (var pair = 0; pair <= Pairs; pair++)
        {
            // Each mode must produce both versions of the same assembly.
            foreach (var tag in new[] { "left", "right" })
            {
                var reuse = continuous || (pair % 2 == 0) == (tag == "right");
                if (reuse && globals.TryGetValue("BenchAutomatic", out var automatic) &&
                    string.Equals(automatic, "true", StringComparison.OrdinalIgnoreCase))
                    globals.Remove("TypedXamlReuseCompilerProcess");
                else
                    globals["TypedXamlReuseCompilerProcess"] = reuse.ToString();
                File.Copy(Path.Combine(source, tag + ".txt"), Path.Combine(source, "NativeBuildBenchmark", View), true);
                using var projects = new ProjectCollection();
                var logger = new TimingLogger();
                var parameters = new BuildParameters(projects)
                {
                    MaxNodeCount = 1,
                    EnableNodeReuse = false,
                    Loggers = new ILogger[] { logger }
                };
                var request = new BuildRequestData(project, globals, null, new[] { "Build" }, null);
                var watch = Stopwatch.StartNew();
                var result = manager.Build(parameters, request);
                watch.Stop();
                if (result.OverallResult != BuildResultCode.Success || logger.Duration <= 0 ||
                    logger.Reused != (reuse && requests != 0) || logger.Markers != (reuse ? 1 : 0) ||
                    (reuse && (!uint.TryParse(logger.Worker, out var pid) || pid == 0)))
                {
                    Log.LogError($"Unexpected build or worker state for {pair}-{tag}: {logger.Worker}, reused={logger.Reused}");
                    return false;
                }
                // Sample between requests, outside the timer. A fresh process has already exited.
                long privateBytes = 0;
                // The node closes its job immediately after request 32.
                if (reuse) requests = (requests + 1) % 32;
                if (reuse && requests != 0)
                {
                    using var worker = Process.GetProcessById(int.Parse(logger.Worker, System.Globalization.CultureInfo.InvariantCulture));
                    privateBytes = worker.PrivateMemorySize64;
                }
                using var sha = SHA256.Create();
                using var output = File.OpenRead(assembly);
                var digest = BitConverter.ToString(sha.ComputeHash(output)).Replace("-", "");
                Log.LogMessage(MessageImportance.High, FormattableString.Invariant(
                    $"Sample {pair} {tag} {reuse} {logger.Duration} {watch.Elapsed.Ticks} {(reuse ? logger.Worker : "-")} {digest} {privateBytes} {logger.MarkupTicks} {logger.CscTicks}"));
            }
        }
        return true;
    }

    private sealed class TimingLogger : Logger
    {
        private const string Prepare = "_WxsgPrepareNativeXamlCSharp";
        private const string Prefix = "Native compiler worker pid=";
        public int Markers { get; private set; }
        public string Worker { get; private set; } = "";
        public bool Reused { get; private set; }
        public long Duration { get; private set; }
        public long MarkupTicks { get; private set; }
        public long CscTicks { get; private set; }

        public override void Initialize(IEventSource events)
        {
            var start = DateTime.MinValue;
            events.TargetStarted += (_, e) => { if (e.TargetName == Prepare) start = e.Timestamp; };
            events.TargetFinished += (_, e) =>
            {
                if (e.TargetName == Prepare && start != DateTime.MinValue) Duration = (e.Timestamp - start).Ticks;
            };
            // Both WPF passes can invoke the C# compiler, including in a temporary
            // project. Count task time across projects, avoiding nested target totals.
            var starts = new Dictionary<(int Project, int Task), DateTime>();
            events.TaskStarted += (_, e) =>
            {
                if (e.TaskName is "MarkupCompilePass1" or "MarkupCompilePass2" or "Csc")
                    starts[(e.BuildEventContext.ProjectContextId, e.BuildEventContext.TaskId)] = e.Timestamp;
            };
            events.TaskFinished += (_, e) =>
            {
                var key = (e.BuildEventContext.ProjectContextId, e.BuildEventContext.TaskId);
                if (!starts.TryGetValue(key, out var began)) return;
                starts.Remove(key);
                long ticks = (e.Timestamp - began).Ticks;
                if (e.TaskName == "Csc") CscTicks += ticks;
                else MarkupTicks += ticks;
            };
            events.WarningRaised += (_, e) => Console.Error.WriteLine($"{e.File} warning {e.Code}: {e.Message}");
            events.ErrorRaised += (_, e) => Console.Error.WriteLine($"{e.File} {e.Code} {e.Message}");
            events.MessageRaised += (_, e) =>
            {
                if (e.Message?.StartsWith(Prefix, StringComparison.Ordinal) != true) return;
                Markers++;
                var parts = e.Message.Substring(Prefix.Length).Split(' ');
                if (parts.Length != 2 || parts[1] is not ("reused=true" or "reused=false")) return;
                Worker = parts[0];
                Reused = parts[1] == "reused=true";
            };
        }
    }
}
