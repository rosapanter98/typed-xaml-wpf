using System.Text.Json;
using System.Text.Json.Serialization;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private sealed record BindingIdentity(string Source, string Target, string Path)
    {
        internal static BindingIdentity? Read(JsonElement result) =>
            ReadCustomProperty(result, "TypedXamlBindingSource") is { } source &&
            ReadCustomProperty(result, "TypedXamlBindingTarget") is { } target &&
            ReadCustomProperty(result, "TypedXamlBindingPath") is { } path
                ? new BindingIdentity(source, target, path) : null;
    }

    private sealed record ScanTarget(string Project, string Framework);
    private sealed record BaselineEntry(ScanTarget Owner, string File, BindingIdentity Binding);
    private sealed record BindingBaseline(int SchemaVersion, string Input, ScanTarget[] Targets, BaselineEntry[] Broken);
    private sealed record NewBreak(BaselineEntry Entry, int Line, int Column);

    private sealed class BaselineOptions
    {
        public string? FileName { get; set; }
        public bool Write { get; set; }
        public bool FailOnNew { get; set; }

        private static readonly JsonSerializerOptions Format = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            WriteIndented = true
        };

        public BindingBaseline? Read()
        {
            if (FileName is null) return null;
            if (Write)
            {
                if (File.Exists(FileName)) throw new IOException($"The baseline already exists at '{FileName}'. Choose a new file.");
                return null;
            }

            using var stream = File.OpenRead(FileName);
            var baseline = JsonSerializer.Deserialize<BindingBaseline>(stream, Format);
            if (baseline is not { SchemaVersion: 1, Targets.Length: > 0, Broken: not null } ||
                !Relative(baseline.Input) ||
                baseline.Targets.Any(t => t is null || !Relative(t.Project) || string.IsNullOrWhiteSpace(t.Framework)))
                throw Invalid();
            var targets = baseline.Targets.ToHashSet();
            if (targets.Count != baseline.Targets.Length ||
                baseline.Broken.Any(b => b is null || !targets.Contains(b.Owner) || !Relative(b.File) ||
                    b.Binding is not { Path: not null } || string.IsNullOrWhiteSpace(b.Binding.Source) ||
                    string.IsNullOrWhiteSpace(b.Binding.Target))) throw Invalid();
            return baseline;

            static bool Relative(string? value) => !string.IsNullOrWhiteSpace(value) &&
                !Path.IsPathRooted(value) && !value.Contains('\\');
            InvalidDataException Invalid() => new($"Invalid or unsupported binding baseline '{FileName}'.");
        }

        public BaselineChanges? CompareOrWrite(string input, IReadOnlyList<ProjectScan> reports, BindingBaseline? previous)
        {
            if (FileName is null) return null;
            var root = Path.GetDirectoryName(input)!;
            string Relative(string path)
            {
                var relative = Path.GetRelativePath(root, path);
                if (Path.IsPathRooted(relative))
                    throw new InvalidDataException($"Baseline paths must be on the same volume as '{input}'.");
                return relative.Replace('\\', '/');
            }

            var targets = new List<ScanTarget>();
            var owners = new HashSet<ScanTarget>();
            var broken = new List<NewBreak>();
            foreach (var scan in reports.OrderBy(r => r.Project, StringComparer.Ordinal).ThenBy(r => r.Framework, StringComparer.Ordinal))
            {
                var owner = new ScanTarget(Relative(scan.Project), scan.Framework);
                if (!owners.Add(owner))
                    throw new InvalidDataException($"Multiple scans for {owner.Project} [{owner.Framework}]. " +
                        "Run baseline analysis on a project or solution with one configuration per target.");
                targets.Add(owner);
                foreach (var finding in scan.Findings.Where(f => f.State == BindingState.Broken)
                    .OrderBy(f => f.File, StringComparer.Ordinal).ThenBy(f => f.Line).ThenBy(f => f.Column))
                {
                    if (finding.Identity is not { } identity)
                        throw new InvalidDataException($"Missing binding identity at {finding.File}({finding.Line},{finding.Column}). " +
                            "Use the 3.8 or newer TypedXaml.Wpf analyzer for baselines.");
                    broken.Add(new NewBreak(new BaselineEntry(owner, Relative(finding.File), identity), finding.Line, finding.Column));
                }
            }

            if (targets.Count == 0) throw new InvalidDataException("No WPF targets to compare.");
            if (Write)
            {
                var snapshot = new BindingBaseline(1, Path.GetFileName(input), targets.ToArray(), broken.Select(b => b.Entry).ToArray());
                using var stream = new FileStream(FileName, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                JsonSerializer.Serialize(stream, snapshot, Format);
                return new BaselineChanges(true, broken.Count, 0, []);
            }
            if (previous is null || previous.Input != Path.GetFileName(input) || !owners.IsSupersetOf(previous.Targets))
                throw new InvalidDataException("The baseline input or project/framework coverage has changed. Verify the scan and create a new baseline.");

            // Identical bindings on unnamed controls are a multiset. Moving lines is harmless,
            // but adding a second occurrence of an existing error must still fail CI.
            var remaining = previous.Broken.GroupBy(b => b).ToDictionary(g => g.Key, g => g.Count());
            var added = new List<NewBreak>();
            foreach (var current in broken)
            {
                if (remaining.TryGetValue(current.Entry, out var count) && count > 0)
                    remaining[current.Entry] = count - 1;
                else
                    added.Add(current);
            }
            return new BaselineChanges(false, broken.Count - added.Count, remaining.Values.Sum(), added);
        }
    }

    private sealed record BaselineChanges(bool Written, int Existing, int Resolved, List<NewBreak> Added)
    {
        public int NewCount => Added.Count;

        public void Print(ReportOutput output)
        {
            Console.WriteLine(Written
                ? $"Wrote baseline with {Existing} broken binding(s) across frameworks."
                : $"Baseline by framework — New: {NewCount}  Existing: {Existing}  Resolved: {Resolved}");
            if (output == ReportOutput.Summary) return;
            foreach (var (entry, line, column) in Added)
                Console.WriteLine($"NEW {entry.File}({line},{column}) [{entry.Owner.Project}, {entry.Owner.Framework}] " +
                    $"{entry.Binding.Source}.{entry.Binding.Path} → {entry.Binding.Target}");
        }

        public object ToReport(ReportOutput output) => new
        {
            written = Written,
            newBroken = NewCount,
            existing = Existing,
            resolved = Resolved,
            newFindings = output == ReportOutput.Summary ? null : Added.Select(b => new
            {
                project = b.Entry.Owner.Project, framework = b.Entry.Owner.Framework, file = b.Entry.File,
                line = b.Line, column = b.Column, source = b.Entry.Binding.Source,
                target = b.Entry.Binding.Target, path = b.Entry.Binding.Path
            })
        };
    }
}
