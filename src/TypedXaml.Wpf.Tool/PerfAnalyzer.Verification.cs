using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using TypedXaml.Wpf.Build.Tasks;
using TypedXaml.Wpf.Compiler;

namespace TypedXaml.Wpf.Tool;

internal static partial class PerfAnalyzer
{
    private sealed class TriggerVerification
    {
        private readonly record struct BindingSpan(int Line, int Column, int EndLine, int EndColumn);
        private sealed record Trigger(PerfFinding Finding, string Hash, BindingSpan[] Conditions)
        {
            public string? Failure { get; set; }
            public int VerifiedTargets { get; set; }
        }

        private readonly List<Trigger> triggers = [];
        public HashSet<string> SharedPages { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Capture(XDocument document, string source, List<PerfFinding> findings)
        {
            var candidates = findings.Where(f => f.RuleId == Perf002.Id).ToArray();
            if (candidates.Length == 0) return;
            var elements = document.Descendants().Where(e => WpfName(e) is "DataTrigger" or "MultiDataTrigger")
                .ToLookup(e => GetLineInfo(e));
            var hash = Hash(source);
            var lines = BuildLineStarts(source);
            foreach (var finding in candidates)
            {
                var elementsHere = elements[(finding.Line, finding.Column)].ToArray();
                var spans = elementsHere is [var element] ? ReadConditions(element) : [];
                var entry = new Trigger(finding, hash, spans);
                if (!OperatingSystem.IsWindows())
                    entry.Failure = "Compiler verification requires Windows WPF build targets.";
                else if (!Path.GetExtension(finding.Project).Equals(".csproj", StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(finding.Project))
                    entry.Failure = "Pass a project or solution to verify compiler decisions.";
                else if (SharedPages.Contains(finding.File) ||
                    !IsLocalFile(Path.GetDirectoryName(finding.Project)!, finding.File))
                    entry.Failure = "A linked or shared page has no unique local owner.";
                else if (spans.Length == 0)
                    entry.Failure = "Every trigger condition needs a typed Bind attribute for direct compilation.";
                triggers.Add(entry);
            }

            BindingSpan[] ReadConditions(XElement trigger)
            {
                XElement[] bindings;
                if (WpfName(trigger) == "DataTrigger") bindings = [trigger];
                else
                {
                    if (trigger.Elements().Where(e => WpfName(e) == "MultiDataTrigger.Conditions").ToArray() is not [var conditions])
                        return [];
                    bindings = conditions.Elements().ToArray();
                    if (bindings.Length < 2 || bindings.Any(e => WpfName(e) != "Condition")) return [];
                }
                var spans = new List<BindingSpan>();
                foreach (var binding in bindings)
                {
                    if (FindAttribute(binding, "Binding") is not { } attribute ||
                        ParseMarkupExtension(attribute.Value) is not { } markup ||
                        ExtensionName(binding, markup) is not ("Bind" or "BindExtension")) return [];
                    var (line, column) = GetLineInfo(attribute);
                    if (!TryGetOffset(lines, source.Length, line, column, out var offset) ||
                        !TryLocateAttributeValue(source, offset, out var start, out var end)) return [];
                    var first = LineOf(start);
                    var last = LineOf(end);
                    spans.Add(new BindingSpan(first + 1, start - lines[first] + 1, last + 1, end - lines[last] + 1));
                }
                return spans.Distinct().Count() == bindings.Length ? spans.ToArray() : [];
            }

            int LineOf(int offset)
            {
                var index = Array.BinarySearch(lines, offset);
                return index >= 0 ? index : ~index - 1;
            }
        }

        public async Task<PerfReport> VerifyAsync(PerfReport report, string scratch, CancellationToken token)
        {
            if (triggers.Count == 0) return report;
            foreach (var project in triggers.Where(t => t.Failure is null).GroupBy(t => t.Finding.Project, StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                var pages = project.ToLookup(t => t.Finding.File, StringComparer.OrdinalIgnoreCase);
                try
                {
                    await Program.VerifyPerformanceAsync(report.Input, project.Key, pages.Select(p => p.Key).ToArray(), scratch,
                        (file, target, proof, reason) => CheckPage(pages[file], target, proof, reason), token);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
                    InvalidOperationException or ArgumentException or JsonException or KeyNotFoundException or System.ComponentModel.Win32Exception)
                {
                    foreach (var trigger in project) trigger.Failure ??= "Verification failed. " + error.Message;
                }
            }

            // Recheck the input after all builds, including projects that ran later in this solution.
            foreach (var page in triggers.Where(t => t.Failure is null).GroupBy(t => t.Finding.File, StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (Hash(NativeInputFile.ReadAllText(page.Key)) == page.First().Hash) continue;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                foreach (var trigger in page) trigger.Failure = "The source changed or became unavailable during verification.";
            }

            var byFinding = triggers.ToDictionary<Trigger, PerfFinding>(t => t.Finding, ReferenceEqualityComparer.Instance);
            var findings = report.Findings.Select(f =>
            {
                if (!byFinding.TryGetValue(f, out var trigger)) return f;
                if (trigger.Failure is not null || trigger.VerifiedTargets == 0)
                    return f with { Message = f.Message + " " + (trigger.Failure ?? "No compiler evidence was available.") };
                return f with
                {
                    Severity = PerfSeverity.Info,
                    Message = $"Verified direct trigger in all {trigger.VerifiedTargets} configuration/framework combinations.",
                    Suggestion = "Keep the compiled trigger. No binding rewrite is needed."
                };
            }).ToArray();
            return report with { Files = SummarizeFiles(findings), Findings = findings };
        }

        private static string Hash(string source) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));

        private static void CheckPage(IEnumerable<Trigger> triggers, string target, BindingRepairPage? proof, string? reason)
        {
            var decisions = proof?.Decisions?.ToLookup(d => new BindingSpan(d.Line, d.Column, d.EndLine, d.EndColumn));
            foreach (var trigger in triggers)
            {
                if (trigger.Failure is not null) continue;
                if (proof is null || proof.SourceHash != trigger.Hash)
                {
                    trigger.Failure = reason ?? $"Missing or stale compiler evidence [{target}].";
                    continue;
                }
                foreach (var condition in trigger.Conditions)
                {
                    if (decisions?[condition].ToArray() is not [var decision])
                    {
                        trigger.Failure = $"Missing or ambiguous compiler decision for a trigger condition [{target}].";
                        break;
                    }
                    if (decision is not { Engine: "Direct", ReasonCode: "direct-data-trigger" })
                    {
                        trigger.Failure = $"Trigger condition uses {decision.Engine ?? "an unknown engine"} ({decision.ReasonCode ?? "unverified"}) [{target}].";
                        break;
                    }
                }
                if (trigger.Failure is null) trigger.VerifiedTargets++;
            }
        }
    }
}

internal static partial class Program
{
    internal static async Task VerifyPerformanceAsync(string input, string project, string[] files, string scratch,
        Action<string, string, BindingRepairPage?, string?> observe, CancellationToken token)
    {
        var configurations = await new ProjectHookChecks(project).ReadPerformanceConfigurationsAsync(input, token);
        var graphs = new List<ProjectHookChecks>();
        var candidates = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var configuration in configurations)
        {
            var graph = new ProjectHookChecks(project, configuration, configurations);
            await graph.CheckGraphAsync(token);
            var frameworks = graph.EvaluatedFrameworks(project).ToArray();
            var owners = graph.KnownSources.ToLookup(p => p.File, StringComparer.OrdinalIgnoreCase);
            foreach (var file in candidates.ToArray())
            {
                var sources = owners[file].ToArray();
                if (graph.VerificationFailure is null && frameworks.Length != 0 && sources.Length == frameworks.Length &&
                    sources.All(p => string.Equals(p.Project, project, StringComparison.OrdinalIgnoreCase)) &&
                    frameworks.All(f => sources.Count(p => p.Framework == f) == 1)) continue;
                observe(file, configuration, null, graph.VerificationFailure ??
                    $"Page ownership is missing or ambiguous across target frameworks [{configuration}].");
                candidates.Remove(file);
            }
            if (candidates.Count == 0) return;
            graphs.Add(graph);
        }

        // Each isolated invocation builds all TFMs in one configuration. Never enable
        // the direct engine here. Only request explanations for the project's choices.
        foreach (var graph in graphs)
        {
            var scan = await ScanRepairsAsync(project, scratch, json: true, token, graph);
            var configuration = graph.PerformanceConfiguration!;
            var expected = graph.EvaluatedFrameworks(project).Order(StringComparer.Ordinal);
            if (!scan.Build.Succeeded || !expected.SequenceEqual(scan.Reports.Select(r => r.Framework)))
            {
                var failure = scan.Build.Succeeded ? "Missing or ambiguous compiler reports" : "Verification build failed";
                foreach (var file in candidates) observe(file, configuration, null, $"{failure} [{configuration}].");
                return;
            }
            foreach (var report in scan.Reports)
            {
                var target = $"{configuration}, {report.Framework}";
                var pages = report.Pages.ToLookup(p => p.File, StringComparer.OrdinalIgnoreCase);
                foreach (var file in candidates)
                {
                    if (pages[file].ToArray() is [var page]) observe(file, target, page, null);
                    else observe(file, target, null, $"Missing or ambiguous compiler evidence for this page [{target}].");
                }
            }
        }
    }
}
