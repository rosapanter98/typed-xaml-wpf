using System.Text.Json;
using Microsoft.Build.Framework;

namespace Wxsg.NativeDiagnosticLogger;

// Capture engine events before console formatting; do not interpret or rewrite messages.
public sealed class DiagnosticLogger : ILogger
{
    private readonly object gate = new();
    private readonly Dictionary<string, string> runningTasks = new();
    private readonly List<object> diagnostics = new();
    private readonly List<object> tasks = new();
    private IEventSource? source;
    private bool? succeeded;
    private int initializations;
    private int shutdowns;
    private string output = "";

    public LoggerVerbosity Verbosity { get; set; } = LoggerVerbosity.Diagnostic;
    public string? Parameters { get; set; }

    public void Initialize(IEventSource eventSource)
    {
        output = Parameters ?? "";
        if (!Path.IsPathFullyQualified(output)) throw new LoggerException("Diagnostic logger requires an absolute output JSON path.");
        Detach();
        initializations++;
        source = eventSource;
        eventSource.TaskStarted += Started;
        eventSource.TaskFinished += Finished;
        eventSource.ErrorRaised += Error;
        eventSource.WarningRaised += Warning;
        eventSource.BuildFinished += BuildFinished;
    }

    private static string Key(BuildEventContext? context)
        => context is null ? "" : $"{context.NodeId}/{context.ProjectContextId}/{context.TaskId}";

    private void Started(object sender, TaskStartedEventArgs args)
    {
        lock (gate) runningTasks[Key(args.BuildEventContext)] = args.TaskName;
    }

    private void Finished(object sender, TaskFinishedEventArgs args)
    {
        lock (gate)
        {
            tasks.Add(new { Name = args.TaskName, args.Succeeded });
            runningTasks.Remove(Key(args.BuildEventContext));
        }
    }

    private void Error(object sender, BuildErrorEventArgs args)
        => Capture("Error", args.Code, args.Message, args.File, args.LineNumber, args.ColumnNumber,
            args.EndLineNumber, args.EndColumnNumber, args.Subcategory, args.HelpKeyword, args.SenderName, args.BuildEventContext, args.ProjectFile, args.HelpLink, args.Timestamp);

    private void Warning(object sender, BuildWarningEventArgs args)
        => Capture("Warning", args.Code, args.Message, args.File, args.LineNumber, args.ColumnNumber,
            args.EndLineNumber, args.EndColumnNumber, args.Subcategory, args.HelpKeyword, args.SenderName, args.BuildEventContext, args.ProjectFile, args.HelpLink, args.Timestamp);

    private void Capture(string severity, string? code, string? message, string? file, int line, int column,
        int endLine, int endColumn, string? subcategory, string? helpKeyword, string? senderName, BuildEventContext? context, string? projectFile, string? helpLink, DateTime timestamp)
    {
        lock (gate)
        {
            runningTasks.TryGetValue(Key(context), out var task);
            diagnostics.Add(new { Severity = severity, Code = code, Message = message, File = file,
                Line = line, Column = column, EndLine = endLine, EndColumn = endColumn,
                Subcategory = subcategory, HelpKeyword = helpKeyword, HelpLink = helpLink, ProjectFile = projectFile,
                SenderName = senderName, TimestampUtcTicks = timestamp.ToUniversalTime().Ticks, Task = task,
                TaskId = context?.TaskId, NodeId = context?.NodeId, ProjectContextId = context?.ProjectContextId });
        }
    }

    private void BuildFinished(object sender, BuildFinishedEventArgs args)
    {
        lock (gate) succeeded = args.Succeeded;
    }

    private void Detach()
    {
        if (source is null) return;
        source.TaskStarted -= Started;
        source.TaskFinished -= Finished;
        source.ErrorRaised -= Error;
        source.WarningRaised -= Warning;
        source.BuildFinished -= BuildFinished;
        source = null;
    }

    public void Shutdown()
    {
        Detach();
        lock (gate)
        {
            // ReusableLogger may end more than one submission in one invocation.
            // Lists remain cumulative; atomically replace only this run's report.
            shutdowns++;
            var pending = output + ".pending." + Guid.NewGuid().ToString("N");
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                JsonSerializer.Serialize(stream, new { Succeeded = succeeded, Initializations = initializations,
                    Shutdowns = shutdowns, Diagnostics = diagnostics, Tasks = tasks },
                    new JsonSerializerOptions { WriteIndented = true });
            File.Move(pending, output, overwrite: true);
        }
    }
}
