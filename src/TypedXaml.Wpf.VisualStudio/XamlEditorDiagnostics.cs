using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace TypedXaml.Wpf.VisualStudio;

internal readonly struct XamlEditorDiagnostic
{
    internal XamlEditorDiagnostic(Diagnostic diagnostic, string message)
    {
        Diagnostic = diagnostic;
        Message = message;
    }

    internal Diagnostic Diagnostic { get; }
    internal string Message { get; }
}

internal static class XamlEditorDiagnostics
{
    private const string AnalyzerType = "XamlToCSharpGenerator.Generator.WPF.WpfNativeDesignTimeAnalyzer";
    private const string AnalyzerAssembly = "XamlToCSharpGenerator.Generator.WPF";
    private const string ActiveFrameworkProperty = "build_property.TypedXamlDesignTimeTargetFramework";
    private const string DeclaredFrameworksProperty = "build_property.TypedXamlDesignTimeTargetFrameworks";

    internal static async Task<ImmutableArray<XamlEditorDiagnostic>> AnalyzeAsync(
        IReadOnlyCollection<Project> contexts, IReadOnlyCollection<string> owners,
        string path, SourceText text, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var owned = contexts.Where(project => project.Language == LanguageNames.CSharp)
            .Select(project => (Project: project, Owner: owners.FirstOrDefault(owner => PathsEqual(project.FilePath, owner))))
            .Where(context => context.Owner is not null)
            .ToArray();
        var candidates = new List<(Project Project, string Owner, string Framework, bool IsDeclared)>();
        foreach (var (project, owner) in owned)
        {
            token.ThrowIfCancellationRequested();
            var global = project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions;
            if (!global.TryGetValue(ActiveFrameworkProperty, out var active) || string.IsNullOrWhiteSpace(active))
                continue;
            var framework = active!.Trim();
            var isDeclared = global.TryGetValue(DeclaredFrameworksProperty, out var declared) &&
                (string.IsNullOrWhiteSpace(declared) || declared!.Split(',').Any(item =>
                    string.Equals(item.Trim(), framework, StringComparison.OrdinalIgnoreCase)));
            candidates.Add((project, owner!, framework, isDeclared));
        }

        // Conflicting snapshots of the same owning target cannot prove a finding.
        // Other targets may still have one unambiguous active context.
        var targets = candidates.GroupBy(candidate => candidate.Owner, StringComparer.OrdinalIgnoreCase)
            .SelectMany(owner => owner.GroupBy(candidate => candidate.Framework, StringComparer.OrdinalIgnoreCase))
            .Where(group => group.Count() == 1)
            .Select(group => group.Single())
            .Where(candidate => candidate.IsDeclared)
            .ToArray();
        var findings = new List<(Diagnostic Diagnostic, string Owner, string Framework)>();
        foreach (var (project, owner, framework, _) in targets)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var diagnostics = await AnalyzeProjectAsync(project, path, text, token).ConfigureAwait(false);
                foreach (var diagnostic in diagnostics)
                    findings.Add((diagnostic, owner, framework));
            }
            catch (Exception error) when (IsRecoverable(error))
            {
                Trace.TraceWarning("Typed XAML diagnostics could not analyze {0} ({1}): {2}", owner, framework, error.Message);
            }
        }

        if (findings.Count == 0)
            return ImmutableArray<XamlEditorDiagnostic>.Empty;

        // Complete, consistent framework metadata is only needed to omit a
        // label. An unloaded or stale target does not hide proven findings.
        var complete = XamlBindingQuickFixProvider.HasCompleteFrameworkCoverage(
            owned.Select(context => context.Project).ToArray(), owners);
        return findings.GroupBy(finding => GetKey(finding.Diagnostic))
            .OrderBy(group => group.Key.Span.Start)
            .ThenBy(group => group.Key.Span.Length)
            .ThenByDescending(group => group.Key.Severity)
            .ThenBy(group => group.Key.Id, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Message, StringComparer.Ordinal)
            .Select(group =>
            {
                var reportedBy = group.Select(finding => (finding.Owner, finding.Framework)).Distinct().ToArray();
                var message = group.Key.Message;
                if (!complete || reportedBy.Length != targets.Length)
                    message += " (" + DescribeTargets(reportedBy, owners) + ")";
                return new XamlEditorDiagnostic(group.First().Diagnostic, message);
            }).ToImmutableArray();
    }

    private static string DescribeTargets(IEnumerable<(string Owner, string Framework)> reportedBy,
        IReadOnlyCollection<string> owners)
    {
        if (owners.Count == 1)
            return JoinFrameworks(reportedBy.Select(target => target.Framework));

        var repeatedNames = new HashSet<string>(owners.GroupBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key), StringComparer.OrdinalIgnoreCase);
        var labels = reportedBy.GroupBy(target => target.Owner, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var name = Path.GetFileNameWithoutExtension(group.Key);
                return (repeatedNames.Contains(name) ? group.Key : name) + ": " +
                    JoinFrameworks(group.Select(target => target.Framework));
            });
        return string.Join(" | ", labels);
    }

    private static string JoinFrameworks(IEnumerable<string> frameworks)
        => string.Join(", ", frameworks.OrderBy(framework => framework, StringComparer.OrdinalIgnoreCase));

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeProjectAsync(
        Project project, string path, SourceText text, CancellationToken token)
    {
        var options = project.AnalyzerOptions;
        var candidates = options.AdditionalFiles.Where(file => PathsEqual(file.Path, path)).Take(2).ToArray();
        if (candidates.Length != 1 || candidates[0].GetText(token) is not { } current || !current.ContentEquals(text))
            return ImmutableArray<Diagnostic>.Empty;

        var file = candidates[0];
        var analyzers = project.AnalyzerReferences.SelectMany(reference => reference.GetAnalyzers(LanguageNames.CSharp))
            .Where(analyzer => analyzer.GetType().FullName == AnalyzerType &&
                analyzer.GetType().Assembly.GetName().Name == AnalyzerAssembly)
            .Take(2).ToArray();
        if (analyzers.Length != 1 || await project.GetCompilationAsync(token).ConfigureAwait(false) is not { } compilation)
            return ImmutableArray<Diagnostic>.Empty;

        var analyzer = analyzers[0];
        var runner = compilation.WithAnalyzers(ImmutableArray.Create(analyzer), options);
        var result = await runner.GetAnalysisResultAsync(file, token).ConfigureAwait(false);
        return result.AdditionalFileDiagnostics.TryGetValue(file, out var reports) &&
            reports.TryGetValue(analyzer, out var diagnostics)
                ? diagnostics.Where(diagnostic => diagnostic.Id.StartsWith("TX", StringComparison.Ordinal) &&
                    !diagnostic.IsSuppressed &&
                    diagnostic.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning &&
                    diagnostic.Location != Location.None && diagnostic.Location.SourceSpan.End <= text.Length &&
                    PathsEqual(diagnostic.Location.GetLineSpan().Path, path))
                    .ToImmutableArray()
                : ImmutableArray<Diagnostic>.Empty;
    }

    private static (string Id, DiagnosticSeverity Severity, TextSpan Span, string Message) GetKey(Diagnostic diagnostic)
        => (diagnostic.Id, diagnostic.Severity, diagnostic.Location.SourceSpan, diagnostic.GetMessage());

    internal static bool IsRecoverable(Exception error) => error is COMException or IOException or UnauthorizedAccessException or
        ArgumentException or InvalidOperationException or NotSupportedException or System.Security.SecurityException;

    internal static bool PathsEqual(string? candidate, string path)
        => !string.IsNullOrEmpty(candidate) && Path.IsPathRooted(candidate) &&
           string.Equals(Path.GetFullPath(candidate), path, StringComparison.OrdinalIgnoreCase);
}
