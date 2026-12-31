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
        var globals = ((IBuildEngine6)BuildEngine).GetGlobalProperties()
            .ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase);
        using var manager = new BuildManager();
        var continuous = globals.TryGetValue("BenchContinuous", out var mode) && bool.TryParse(mode, out var enabled) && enabled;
        var withWarning = globals.TryGetValue("BenchPageWarning", out var pageWarning) && pageWarning == "true";
        var compareStock = globals.TryGetValue("BenchAgainstStock", out var stock) && stock == "true";
        // 3.10 and earlier start a fresh compiler for C# edits even with automatic reuse.
        // Keep that default when comparing the published baseline with stock WPF.
        var expectStandalone = globals.TryGetValue("BenchStandalone", out var standalone) && standalone == "true";
        var requests = 0;
        for (var pair = compareStock ? -1 : 0; pair <= Pairs; pair++)
        {
            // In the stock comparison both applications receive the same edit.
            // Balance run order and edited value independently over each four pairs.
            for (var position = 0; position < 2; position++)
            {
                var isStock = compareStock && ((pair & 3) is 1 or 2) == (position == 1);
                var tag = (compareStock ? pair % 2 == 0 : position == 0) ? "left" : "right";
                var name = isStock ? "StockBuildBenchmark" : "NativeBuildBenchmark";
                var project = Path.Combine(source, name, name + ".csproj");
                var assembly = Path.Combine(globals["ArtifactsPath"], "bin", name, "release", name + ".dll");
                var reuse = compareStock ? !isStock : continuous || (pair % 2 == 0) == (tag == "right");
                if (isStock || (reuse && globals.TryGetValue("BenchAutomatic", out var automatic) &&
                    string.Equals(automatic, "true", StringComparison.OrdinalIgnoreCase)))
                    globals.Remove("TypedXamlReuseCompilerProcess");
                else
                    globals["TypedXamlReuseCompilerProcess"] = reuse.ToString();
                var expectWorker = reuse && !expectStandalone;
                var edit = Path.Combine(source, (isStock ? "stock-" : "") + tag + ".txt");
                var target = Path.Combine(source, name, View);
                if (compareStock || View.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    File.WriteAllBytes(target, File.ReadAllBytes(edit));
                else File.Copy(edit, target, true);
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
                if (withWarning && logger.PageWarnings != 1)
                {
                    Log.LogError($"Expected one TX0246 on View0001.xaml for {pair}-{tag}, saw {logger.PageWarnings}.");
                    return false;
                }
                if (result.OverallResult != BuildResultCode.Success || (isStock ? logger.Duration != 0 : logger.Duration <= 0) ||
                    (compareStock && (logger.MarkupTicks <= 0 || logger.CscTicks <= 0)) ||
                    logger.Reused != (expectWorker && requests != 0) || logger.Markers != (expectWorker ? 1 : 0) ||
                    (expectWorker && (!uint.TryParse(logger.Worker, out var pid) || pid == 0)))
                {
                    Log.LogError($"Unexpected build or worker state for {pair}-{tag}: {logger.Worker}, reused={logger.Reused}");
                    return false;
                }
                // Sample between requests, outside the timer. A fresh process has already exited.
                long privateBytes = 0;
                // The node closes its job immediately after request 32.
                if (expectWorker) requests = (requests + 1) % 32;
                if (expectWorker && requests != 0)
                {
                    using var worker = Process.GetProcessById(int.Parse(logger.Worker, System.Globalization.CultureInfo.InvariantCulture));
                    privateBytes = worker.PrivateMemorySize64;
                }
                using var sha = SHA256.Create();
                using var output = File.OpenRead(assembly);
                var digest = BitConverter.ToString(sha.ComputeHash(output)).Replace("-", "");
                Log.LogMessage(MessageImportance.High, FormattableString.Invariant(
                    $"Sample {pair} {tag} {(isStock ? "stock" : expectWorker.ToString())} {logger.Duration} {watch.Elapsed.Ticks} {(expectWorker ? logger.Worker : "-")} {digest} {privateBytes} {logger.MarkupTicks} {logger.CscTicks} {logger.TemporaryCscTicks} {logger.FinalCscTicks} {logger.ReusedMarkupPages}"));
            }
        }
        return true;
    }

    private sealed class TimingLogger : Logger
    {
        private const string Prepare = "_WxsgPrepareNativeXamlCSharp";
        private const string Prefix = "Native compiler worker pid=";
        public int Markers { get; private set; }
        public int PageWarnings { get; private set; }
        public string Worker { get; private set; } = "";
        public bool Reused { get; private set; }
        public long Duration { get; private set; }
        public long MarkupTicks { get; private set; }
        public int ReusedMarkupPages { get; private set; }
        public long TemporaryCscTicks { get; private set; }
        public long FinalCscTicks { get; private set; }
        public long CscTicks => TemporaryCscTicks + FinalCscTicks;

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
                if (e.TaskName != "Csc") MarkupTicks += ticks;
                else if (Path.GetFileNameWithoutExtension(e.ProjectFile)?.EndsWith("_wpftmp", StringComparison.OrdinalIgnoreCase) == true)
                    TemporaryCscTicks += ticks;
                else FinalCscTicks += ticks;
            };
            events.WarningRaised += (_, e) =>
            {
                if (e.Code == "TX0246" && Path.GetFileName(e.File) == "View0001.xaml") PageWarnings++;
                Console.Error.WriteLine($"{e.File} warning {e.Code}: {e.Message}");
            };
            events.ErrorRaised += (_, e) => Console.Error.WriteLine($"{e.File} {e.Code} {e.Message}");
            events.MessageRaised += (_, e) =>
            {
                const string markup = "Typed XAML WPF markup | ";
                if (e.Message?.StartsWith(markup, StringComparison.Ordinal) == true &&
                    int.TryParse(e.Message.Substring(markup.Length).Split(' ')[0], out var pages))
                    ReusedMarkupPages += pages;
                if (e.Message?.StartsWith("Typed XAML build | ", StringComparison.Ordinal) == true)
                    Console.WriteLine(e.Message);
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
