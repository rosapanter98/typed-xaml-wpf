using Microsoft.Build.Framework;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TypedXaml.Wpf.Tool;

internal sealed record BuildDiagnostic(string Severity, string? DiagnosticId, string? Message, string? Project,
    string? File, int Line, int Column, int EndLine, int EndColumn,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Framework = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Engine = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReasonCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Suggestion = null);

// MSBuild loads this type in the SDK process. Capture events instead of parsing
// localized console text, including Native errors raised before CoreCompile.
public sealed class BuildDiagnosticLogger : ILogger
{
    private readonly List<BuildDiagnostic> diagnostics = [];
    private IEventSource? source;
    public LoggerVerbosity Verbosity { get; set; } = LoggerVerbosity.Minimal;
    public string? Parameters { get; set; }

    public void Initialize(IEventSource eventSource)
    {
        source = eventSource;
        eventSource.ErrorRaised += Error;
        eventSource.WarningRaised += Warning;
    }

    private void Error(object sender, BuildErrorEventArgs args) =>
        Capture("error", args.Code, args.Message, args.ProjectFile, args.File, args.LineNumber, args.ColumnNumber,
            args.EndLineNumber, args.EndColumnNumber);

    private void Warning(object sender, BuildWarningEventArgs args) =>
        Capture("warning", args.Code, args.Message, args.ProjectFile, args.File, args.LineNumber, args.ColumnNumber,
            args.EndLineNumber, args.EndColumnNumber);

    private void Capture(string severity, string? id, string? message, string? project, string? file,
        int line, int column, int endLine, int endColumn)
    {
        if (!string.IsNullOrEmpty(file) && !string.IsNullOrEmpty(project) && Path.IsPathFullyQualified(project) &&
            !Path.IsPathFullyQualified(file) && file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
            file = Path.GetFullPath(file, Path.GetDirectoryName(project)!);
        lock (diagnostics)
            diagnostics.Add(new BuildDiagnostic(severity, id, message, project, file, line, column, endLine, endColumn));
    }

    public void Shutdown()
    {
        if (source is null) return;
        source.ErrorRaised -= Error;
        source.WarningRaised -= Warning;
        source = null;
        // MSBuild can reuse this logger across restore and build submissions.
        if (string.IsNullOrWhiteSpace(Parameters)) return;
        lock (diagnostics)
            File.WriteAllText(Parameters, JsonSerializer.Serialize(diagnostics));
    }
}
