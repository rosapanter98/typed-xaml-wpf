using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    // A snapshot is local data. Reading one never loads the application or evaluates a binding.
    private static partial class ProfileReport
    {
        private sealed record Capture(int SchemaVersion, long TimestampFrequency, bool Truncated, Site[] Bindings,
            Dispatch? Dispatcher)
        {
            public decimal? Milliseconds(long? ticks) => 1000m * ticks / TimestampFrequency;

            public Metrics Measure(Site site) => new(site.Notifications, site.Evaluations, site.Writes, site.Failures,
                site.Transitions, Milliseconds(site.ElapsedTicks), site.BranchSignals, site.SkippedSignals);

            public object Row(Site site) => SchemaVersion == 1 ? new
            {
                site.File, site.Line, site.Column, site.Member, site.Target, site.Engine,
                site.Notifications, site.Evaluations, site.Writes, site.Failures, site.ElapsedTicks,
                elapsedMilliseconds = Milliseconds(site.ElapsedTicks)
            } : new
            {
                site.File, site.Line, site.Column, site.Member, site.Target, site.Engine, site.DocumentHash, site.SiteId,
                site.Notifications, site.Evaluations, site.Writes, site.Failures, site.Transitions, site.ElapsedTicks,
                site.BranchSignals, site.SkippedSignals, site.ActiveBranches, site.Recommendation, site.Status,
                elapsedMilliseconds = Milliseconds(site.ElapsedTicks)
            };

            public QueueReport? Queue() => Dispatcher is not { } d ? null : new(
                d.Arrivals, d.Merged, d.Deliveries, d.Canceled, d.Posts, Milliseconds(d.WaitTicks), d.WaitBuckets, d.WaitTicks);
        }

        private sealed record QueueReport(long Arrivals, long Merged, long Deliveries, long Canceled, long Posts,
            decimal? WaitMilliseconds, long[] WaitBuckets, long? WaitTicks);

        private sealed record Metrics(long? Notifications, long? Evaluations, long? Writes, long? Failures,
            long? Transitions, decimal? ElapsedMilliseconds, long? BranchSignals, long? SkippedSignals)
        {
            public decimal? SortKey(string sort) => sort switch
            {
                "source" => 0,
                "notifications" => Notifications,
                "evaluations" => Evaluations,
                "writes" => Writes,
                "failures" => Failures,
                "transitions" => Transitions,
                "skipped" => SkippedSignals,
                _ => ElapsedMilliseconds
            };
        }

        private sealed record Dispatch(long Arrivals, long Merged, long Deliveries, long Canceled, long Posts,
            long WaitTicks, long[] WaitBuckets)
        {
            public void Validate(long frequency)
            {
                // A post can be retried. Arrivals can still be pending when captured.
                if (Arrivals < 0 || Merged < 0 || Merged > Arrivals || Canceled < 0 || Canceled > Arrivals - Merged ||
                    Deliveries < 0 || Deliveries > Arrivals - Merged - Canceled || Posts < 0 || WaitTicks < 0 ||
                    Deliveries == 0 && WaitTicks != 0 || WaitBuckets is not { Length: 5 })
                    throw new InvalidDataException("Invalid dispatcher counters.");
                var remaining = Deliveries;
                foreach (var count in WaitBuckets)
                {
                    if (count < 0 || count > remaining) throw new InvalidDataException("Invalid dispatcher wait buckets.");
                    remaining -= count;
                }
                if (remaining != 0) throw new InvalidDataException("The wait buckets do not cover all deliveries.");

                // Each delay is an integral tick count in a half-open interval.
                // Use wide arithmetic even when both inputs are Int64.MaxValue.
                ReadOnlySpan<int> cutoffs = [1, 4, 16, 50];
                Int128 lower = 0, minimum = 0, maximum = 0;
                for (int i = 0; i < cutoffs.Length; i++)
                {
                    var upper = ((Int128)frequency * cutoffs[i] + 999) / 1000;
                    if (upper == lower && WaitBuckets[i] != 0)
                        throw new InvalidDataException("A wait bucket is empty at this clock frequency.");
                    minimum += lower * WaitBuckets[i];
                    maximum += (upper - 1) * WaitBuckets[i];
                    lower = upper;
                }
                minimum += lower * WaitBuckets[^1];
                if (WaitTicks < minimum || WaitBuckets[^1] == 0 && WaitTicks > maximum)
                    throw new InvalidDataException("The total wait time is inconsistent with the wait buckets.");
            }
        }

        private sealed record Site(string File, int Line, int Column, string Member, string Target, string Engine,
            long? Notifications, long? Evaluations, long? Writes, long? Failures, long? ElapsedTicks,
            string? DocumentHash, string? SiteId, long? Transitions, long? BranchSignals, long? SkippedSignals, bool? ActiveBranches)
        {
            internal string Status => Engine == "wpf" ? "unobserved" : Evaluations == 0 ? "untouched" : "measured";
            // A gap between notifications and writes can have unrelated causes.
            // Only a compiler-confirmed inactive input is evidence for this hint.
            internal string? Recommendation => ActiveBranches == false && SkippedSignals > 0
                ? "try-active-branches" : null;

            public void Validate(int version)
            {
                if (!Label(File) || File.Contains(':') || File.Replace('\\', '/').Split('/').Any(p => p is "" or "." or "..") ||
                    !Label(Member) || !Label(Target) || Line <= 0 || Column <= 0)
                    throw new InvalidDataException("A profile entry has an invalid source location, member or target.");
                if (version >= 2 && (!Hash(DocumentHash) || !Hash(SiteId)))
                    throw new InvalidDataException("A profile entry has an invalid document or site identity.");
                if ((BranchSignals != null || SkippedSignals != null || ActiveBranches != null) &&
                    !(version == 3 && (Engine == "direct-trigger" || Engine == "direct" && Member == "expression") && BranchSignals > 0 &&
                      SkippedSignals >= 0 && SkippedSignals <= BranchSignals && ActiveBranches != null))
                    throw new InvalidDataException("Invalid branch counters.");

                bool valid = Engine switch
                {
                    // A recovered evaluation can both fail and write its fallback.
                    // Each flag is counted at most once when that evaluation ends.
                    "direct" or "direct-grid" or "direct-trigger" => Notifications >= 0 && Evaluations >= 0 &&
                        Writes >= 0 && Writes <= Evaluations && Failures >= 0 && Failures <= Evaluations &&
                        ElapsedTicks >= 0 && (Evaluations != 0 || ElapsedTicks == 0) &&
                        (Engine == "direct-trigger"
                            ? version >= 2 && Transitions >= 0 && Transitions <= Evaluations
                            : Transitions is null),
                    "wpf" => Notifications is null && Evaluations is null && Writes is null &&
                        Failures is null && ElapsedTicks is null && Transitions is null,
                    _ => false
                };
                if (!valid) throw new InvalidDataException($"Invalid binding engine or counters at {File}({Line},{Column}).");
            }

            private static bool Label(string value) =>
                !string.IsNullOrWhiteSpace(value) && value.Length <= 4096 && !value.Any(char.IsControl);

            private static bool Hash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
        }

        private static readonly JsonSerializerOptions Format = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        public static int Run(string[] args, CancellationToken token)
        {
            if (args.Length < 2 || !FileArgument(args[1])) return BadArguments();
            string? sort = null, compare = null;
            int? top = null;
            bool json = false;
            for (int i = 2; i < args.Length; i++)
            {
                if (args[i] == "--json" && !json) json = true;
                else if (args[i] == "--compare" && compare is null && i + 1 < args.Length && FileArgument(args[i + 1]))
                    compare = args[++i];
                else if (args[i] == "--sort" && sort is null && i + 1 < args.Length &&
                    args[i + 1] is "time" or "notifications" or "evaluations" or "writes" or "failures" or "transitions" or "skipped" or "source")
                    sort = args[++i];
                else if (args[i] == "--top" && top is null && i + 1 < args.Length &&
                    int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0)
                    top = count;
                else return BadArguments();
            }

            sort ??= "time";
            var snapshot = Read(args[1], token);
            var report = compare is null
                ? Single(snapshot, sort, top ?? int.MaxValue, json)
                : Compare(Read(compare, token), snapshot, sort, top ?? int.MaxValue, json);
            token.ThrowIfCancellationRequested();
            Console.WriteLine(report);
            return 0;

            static bool FileArgument(string value) => !string.IsNullOrWhiteSpace(value) && !value.StartsWith('-');
            static int BadArguments()
            {
                Console.Error.WriteLine(ToolHelp.Profile);
                return 2;
            }
        }

        private static Capture Read(string path, CancellationToken token)
        {
            using var file = File.OpenRead(path);
            return Read(file, token);
        }

        // Only export validated raw profiles. The private scenario result contains
        // comparison data and must never be copied into a public capture.
        internal static void Export(string path, string directory, string name, string mode, VerifyResults results,
            CancellationToken token)
        {
            using var input = File.OpenRead(path);
            var capture = Read(input, token);
            if (capture.SchemaVersion < 2 || !directory.Equals(ResolveDirectory(directory), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid scenario profile.");
            _ = Summary(capture);
            var locations = capture.Bindings.Where(s => s.Engine != "wpf")
                .OrderBy(s => s.File, StringComparer.Ordinal).ThenBy(s => s.Line).ThenBy(s => s.Column)
                .Select(s => new VerifyResults.Location(s.File, s.Line, s.Column, s.Target, s.Evaluations!.Value,
                    s.Failures!.Value, s.BranchSignals, s.SkippedSignals, s.ActiveBranches, s.Recommendation))
                .ToArray();
            results.AttachCapture(mode, name, capture.Bindings.Length - locations.Length, locations, capture.Truncated, () =>
            {
                input.Position = 0;
                using var output = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                input.CopyTo(output);
            });
        }

        private static Capture Read(Stream file, CancellationToken token)
        {
            if (file.Length > 16 * 1024 * 1024)
                throw new InvalidDataException("The profile exceeds the 16 MiB size limit.");
            using var document = JsonDocument.Parse(file, new JsonDocumentOptions { MaxDepth = 5 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out var schema) ||
                !schema.TryGetInt32(out var version) || version is not (1 or 2 or 3) ||
                !root.TryGetProperty("bindings", out var sites) || sites.ValueKind != JsonValueKind.Array ||
                sites.GetArrayLength() > 4096 || !root.TryGetProperty("truncated", out _))
                throw Invalid();
            CheckObject(root, version == 1 ? 4 : 5);
            if (version >= 2)
            {
                if (!root.TryGetProperty("dispatcher", out var queue) || queue.ValueKind != JsonValueKind.Object ||
                    !queue.TryGetProperty("waitBuckets", out var buckets) || buckets.ValueKind != JsonValueKind.Array ||
                    buckets.GetArrayLength() != 5) throw Invalid();
                CheckObject(queue, 7);
            }
            else if (root.TryGetProperty("dispatcher", out _)) throw Invalid();
            foreach (var entry in sites.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (entry.ValueKind != JsonValueKind.Object) throw Invalid();
                var branch = entry.TryGetProperty("branchSignals", out var signals) ||
                    entry.TryGetProperty("skippedSignals", out _) || entry.TryGetProperty("activeBranches", out _);
                if (branch && (version != 3 || signals.ValueKind != JsonValueKind.Number)) throw Invalid();
                CheckObject(entry, branch ? 17 : version >= 2 ? 14 : null);
                if (version == 1 && (entry.TryGetProperty("siteId", out _) || entry.TryGetProperty("documentHash", out _) ||
                    entry.TryGetProperty("transitions", out _))) throw Invalid();
            }

            var capture = root.Deserialize<Capture>(Format);
            if (capture is not { TimestampFrequency: > 0 }) throw Invalid();
            foreach (var site in capture.Bindings) site.Validate(version);
            capture.Dispatcher?.Validate(capture.TimestampFrequency);
            return capture;

            static InvalidDataException Invalid() => new("Invalid or unsupported Typed XAML binding profile.");
            static void CheckObject(JsonElement element, int? count)
            {
                if (element.ValueKind != JsonValueKind.Object) throw Invalid();
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                    if (!names.Add(property.Name) || names.Count > 17) throw Invalid();
                if (count != null && names.Count != count) throw Invalid();
            }
        }

        private static long? Sum(IEnumerable<long?> values)
        {
            long? total = null;
            foreach (var value in values)
            {
                if (!value.HasValue) continue;
                try { total = checked((total ?? 0) + value.Value); }
                catch (OverflowException) { throw new InvalidDataException("The binding profile counters overflowed."); }
            }
            return total;
        }

        private static object Summary(Capture capture, bool legacy = false)
        {
            var sites = capture.Bindings;
            var observed = sites.Count(s => s.Engine != "wpf");
            var unobserved = sites.Length - observed;
            var notifications = Sum(sites.Select(s => s.Notifications));
            var evaluations = Sum(sites.Select(s => s.Evaluations));
            var writes = Sum(sites.Select(s => s.Writes));
            var failures = Sum(sites.Select(s => s.Failures));
            var elapsedMilliseconds = capture.Milliseconds(Sum(sites.Select(s => s.ElapsedTicks)));
            return legacy ? new
            {
                observed, unobserved, notifications = notifications ?? 0, evaluations = evaluations ?? 0,
                writes = writes ?? 0, failures = failures ?? 0, elapsedMilliseconds = elapsedMilliseconds ?? 0
            } : new
            {
                observed, unobserved, notifications, evaluations, writes, failures, elapsedMilliseconds,
                measured = sites.Count(s => s.Evaluations > 0), untouched = sites.Count(s => s.Evaluations == 0),
                transitions = Sum(sites.Select(s => s.Transitions)), branchSignals = Sum(sites.Select(s => s.BranchSignals)),
                potentialSkips = Sum(sites.Where(s => s.ActiveBranches == false).Select(s => s.SkippedSignals)),
                actualSkips = Sum(sites.Where(s => s.ActiveBranches == true).Select(s => s.SkippedSignals))
            };
        }

        private static string Single(Capture snapshot, string sort, int top, bool json)
        {
            var summary = Summary(snapshot, legacy: snapshot.SchemaVersion == 1);
            var selected = snapshot.Bindings.OrderByDescending(s => snapshot.Measure(s).SortKey(sort))
                .ThenBy(s => s.File, StringComparer.Ordinal)
                .ThenBy(s => s.Line).ThenBy(s => s.Column)
                .ThenBy(s => s.Target, StringComparer.Ordinal).Take(top).ToArray();
            if (json)
            {
                var bindings = selected.Select(snapshot.Row);
                if (snapshot.SchemaVersion == 1)
                    return JsonSerializer.Serialize(new
                    {
                        snapshot.SchemaVersion, snapshot.TimestampFrequency, snapshot.Truncated, sort, summary, bindings
                    }, Format);
                return JsonSerializer.Serialize(new
                {
                    snapshot.SchemaVersion, snapshot.TimestampFrequency, snapshot.Truncated, sort, summary, bindings,
                    partial = snapshot.Truncated || selected.Length < snapshot.Bindings.Length, dispatcher = snapshot.Queue()
                }, Format);
            }

            var text = new StringBuilder();
            var measured = snapshot.Bindings.Count(s => s.Evaluations > 0);
            var untouched = snapshot.Bindings.Count(s => s.Evaluations == 0);
            var pending = untouched == 0 ? "" : $"{untouched} untouched, ";
            var failureCount = Sum(snapshot.Bindings.Select(s => s.Failures));
            var failures = failureCount == null && snapshot.SchemaVersion >= 2 ? "failures unobserved" :
                failureCount == 1 ? "1 failure" : $"{failureCount ?? 0} failures";
            text.AppendLine($"{measured} measured, {pending}{snapshot.Bindings.Length - measured - untouched} unobserved WPF, {failures}. " +
                $"Showing {selected.Length} of {snapshot.Bindings.Length} sites.");
            if (snapshot.Truncated) text.AppendLine("The capture reached the site limit. Totals cover recorded sites only.");
            if (snapshot.Queue() is { } d) AppendDispatch(text, d, false);
            if (selected.Length != 0)
            {
                text.AppendLine(" Notifications  Evaluations      Writes    Failures          ms" +
                    (snapshot.SchemaVersion >= 2 ? "  Transitions" : "") + "  Binding");
                foreach (var site in selected)
                {
                    text.Append($"{Number(site.Notifications),14} {Number(site.Evaluations),12} {Number(site.Writes),11} " +
                        $"{Number(site.Failures),11} {Duration(snapshot.Milliseconds(site.ElapsedTicks)),11}");
                    if (snapshot.SchemaVersion >= 2) text.Append($" {Number(site.Transitions),12}");
                    text.Append($"  {Location(site)} {site.Member} → {site.Target} [{site.Engine}]");
                    if (site.Evaluations == 0) text.Append(" untouched");
                    AppendBranch(text, site);
                    text.AppendLine();
                }
            }
            return text.ToString().TrimEnd();
        }

        private static void AppendBranch(StringBuilder text, Site site, bool recommend = true)
        {
            if (site.BranchSignals is null) return;
            text.Append($" {site.SkippedSignals}/{site.BranchSignals} ")
                .Append(site.ActiveBranches == true ? "skipped" : "potential skips");
            if (recommend && site.Recommendation != null) text.Append(". Try TypedXamlActiveBranches=true on this view.");
        }

        private static string Location(Site site) => $"{site.File}({site.Line},{site.Column})";
        private static string Number(long? count, bool signed = false) =>
            count?.ToString(signed ? "+0;-0;0" : "0", CultureInfo.InvariantCulture) ?? "-";
        private static string Duration(decimal? ms, bool signed = false) =>
            ms?.ToString(signed ? "+0.000;-0.000;0.000" : "0.000", CultureInfo.InvariantCulture) ?? "-";

        private static void AppendDispatch(StringBuilder text, QueueReport dispatch, bool signed)
        {
            string N(long value) => Number(value, signed);
            text.AppendLine($"Dispatcher{(signed ? " change" : "")}  arrivals {N(dispatch.Arrivals)}  merged {N(dispatch.Merged)}  " +
                $"deliveries {N(dispatch.Deliveries)}  canceled {N(dispatch.Canceled)}  posts {N(dispatch.Posts)}  wait {Duration(dispatch.WaitMilliseconds, signed)} ms");
            text.AppendLine($"Wait buckets (<1, <4, <16, <50, >=50 ms)  {string.Join("  ", dispatch.WaitBuckets.Select(N))}");
        }
    }
}
