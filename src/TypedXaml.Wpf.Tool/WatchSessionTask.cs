using Microsoft.Build.Evaluation;
using Microsoft.Build.Execution;
using Microsoft.Build.Framework;

namespace TypedXaml.Wpf.Tool;

// Only loaded by the matching SDK via WatchSession.proj. No customer build or UI
// runs in the CLI process. Closing the parent's input stream retires the node.
public sealed class WatchSessionTask : ITask
{
    [Required] public string Project { get; set; } = "";
    [Required] public string Session { get; set; } = "";
    public IBuildEngine BuildEngine { get; set; } = null!;
    public ITaskHost HostObject { get; set; } = null!;

    public bool Execute()
    {
        var globals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Configuration"] = "Debug",
            ["ArtifactsPath"] = Path.Combine(Session, "capture"),
            ["CustomBeforeMicrosoftCommonTargets"] = Path.Combine(Path.GetDirectoryName(typeof(WatchSessionTask).Assembly.Location)!,
                "ExpressionHotReload", "Watch.targets")
        };
        using var manager = new BuildManager();
        while (Console.ReadLine() is { } request)
        {
            if (!Guid.TryParseExact(request, "N", out _)) return false;
            using var projects = new ProjectCollection();
            var parameters = new BuildParameters(projects)
            {
                EnableNodeReuse = false,
                MaxNodeCount = 1,
                Loggers = [new Diagnostics()]
            };
            var build = new BuildRequestData(Project, globals, null, ["_TypedXamlPrepareWatchCandidate"], null);
            var result = manager.Build(parameters, build);
            Console.WriteLine();
            Console.WriteLine(request + ":" + result.OverallResult);
        }
        return true;
    }

    private sealed class Diagnostics : ILogger
    {
        public LoggerVerbosity Verbosity { get; set; }
        public string? Parameters { get; set; }
        public void Initialize(IEventSource events)
        {
            events.ErrorRaised += (_, e) => Console.WriteLine($"{e.File}({e.LineNumber},{e.ColumnNumber}): error {e.Code}: {e.Message}");
            events.WarningRaised += (_, e) => Console.WriteLine($"{e.File}({e.LineNumber},{e.ColumnNumber}): warning {e.Code}: {e.Message}");
        }
        public void Shutdown() { }
    }
}
