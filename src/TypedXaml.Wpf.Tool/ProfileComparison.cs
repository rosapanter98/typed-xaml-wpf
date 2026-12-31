using System.Text;
using System.Text.Json;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private static partial class ProfileReport
    {
        private sealed record Pair(string Status, Site? Before, Site? After, Metrics? Delta)
        {
            public Site Anchor => After ?? Before!;
        }

        private static string Compare(Capture before, Capture after, string sort, int top, bool json)
        {
            // Validate both totals even when --top or a lack of matching identities
            // would hide an overflowing counter in the rendered rows.
            var baseline = Summary(before);
            var current = Summary(after);
            var pairs = Match(before, after);
            var selected = pairs.OrderByDescending(p => sort == "source" ? 0 : p.Delta?.SortKey(sort))
                .ThenBy(p => p.Anchor.File, StringComparer.Ordinal)
                .ThenBy(p => p.Anchor.Line).ThenBy(p => p.Anchor.Column)
                .ThenBy(p => p.Anchor.Target, StringComparer.Ordinal)
                .ThenBy(p => p.Status, StringComparer.Ordinal).Take(top).ToArray();
            var deltas = pairs.Select(p => p.Delta).OfType<Metrics>().Where(m => m.Evaluations.HasValue).ToArray();
            var delta = new Metrics(Sum(deltas.Select(m => m.Notifications)), Sum(deltas.Select(m => m.Evaluations)),
                Sum(deltas.Select(m => m.Writes)), Sum(deltas.Select(m => m.Failures)), Sum(deltas.Select(m => m.Transitions)),
                deltas.Length == 0 ? null : deltas.Sum(m => m.ElapsedMilliseconds),
                Sum(deltas.Select(m => m.BranchSignals)), Sum(deltas.Select(m => m.SkippedSignals)));
            int Count(string status) => pairs.Count(p => p.Status == status);
            var version = before.SchemaVersion == 3 || after.SchemaVersion == 3 ? 3 : 2;
            var measured = pairs.Count(p => p.Delta != null && p.Before?.Evaluations > 0 && p.After?.Evaluations > 0);
            var summary = new
            {
                matched = Count("matched"), engineChanged = Count("engineChanged"), changed = Count("changed"),
                added = Count("added"), removed = Count("removed"), ambiguous = Count("ambiguous"),
                unverified = Count("unverified"), comparablePairs = deltas.Length,
                // In the v2 contract measuredPairs included zero-count direct sites.
                measuredPairs = version == 2 ? deltas.Length : measured, delta
            };
            var first = before.Queue();
            var last = after.Queue();
            var queueDelta = first is null || last is null ? null : new QueueReport(
                last.Arrivals - first.Arrivals, last.Merged - first.Merged, last.Deliveries - first.Deliveries,
                last.Canceled - first.Canceled, last.Posts - first.Posts, last.WaitMilliseconds - first.WaitMilliseconds,
                last.WaitBuckets.Zip(first.WaitBuckets, (a, b) => a - b).ToArray(), null);
            var limited = selected.Length != pairs.Count;
            if (json)
            {
                return JsonSerializer.Serialize(new
                {
                    schemaVersion = version,
                    sort, partial = before.Truncated || after.Truncated || limited,
                    before = new { before.SchemaVersion, before.TimestampFrequency, before.Truncated, summary = baseline },
                    after = new { after.SchemaVersion, after.TimestampFrequency, after.Truncated, summary = current },
                    summary, dispatcher = new { before = first, after = last, delta = queueDelta },
                    bindings = selected.Select(p => new
                    {
                        p.Status, before = p.Before == null ? null : before.Row(p.Before),
                        after = p.After == null ? null : after.Row(p.After), p.Delta
                    })
                }, Format);
            }

            var text = new StringBuilder();
            text.AppendLine($"After minus before. {measured} of {summary.comparablePairs} comparable pairs ran in both captures. " +
                $"Showing {selected.Length} of {pairs.Count} entries.");
            text.AppendLine($"Matched {summary.matched}, engine changed {summary.engineChanged}, changed {summary.changed}, " +
                $"added {summary.added}, removed {summary.removed}, ambiguous {summary.ambiguous}, unverified {summary.unverified}.");
            if (before.SchemaVersion == 1 || after.SchemaVersion == 1)
                text.AppendLine("Version 1 has no site identities. No per-binding changes can be verified.");
            if (before.Truncated || after.Truncated)
                text.AppendLine("Partial coverage. A capture reached its site limit. Missing sites may be unrecorded.");
            if (limited) text.AppendLine("Only the displayed entries are limited by --top. Totals cover all recorded sites.");
            if (queueDelta != null) AppendDispatch(text, queueDelta, true);
            if (pairs.Count > 0)
            {
                text.AppendLine(" Notifications  Evaluations      Writes    Failures          ms  Transitions  Binding");
                text.AppendLine($"{Columns(delta)}  Measured pairs");
                foreach (var pair in selected)
                {
                    var site = pair.Anchor;
                    var former = pair.Before is { } old && pair.After != null && Location(old) != Location(site)
                        ? Location(old) + " -> " : "";
                    var engine = pair.Before != null && pair.After != null && pair.Before.Engine != pair.After.Engine
                        ? pair.Before.Engine + " -> " + pair.After.Engine : site.Engine;
                    var side = pair.Before == null ? " after" : pair.After == null ? " before" : "";
                    text.Append($"{Columns(pair.Delta)}  {former}{Location(site)} {site.Member} -> {site.Target} [{engine}, {pair.Status}{side}]");
                    if (pair.Before?.BranchSignals != null)
                    {
                        text.Append(" before");
                        AppendBranch(text, pair.Before, recommend: false);
                    }
                    if (pair.After?.BranchSignals != null)
                    {
                        text.Append(" after");
                        AppendBranch(text, pair.After);
                    }
                    text.AppendLine();
                }
            }
            return text.ToString().TrimEnd();

            static string Columns(Metrics? metrics) =>
                $"{Number(metrics?.Notifications, true),14} {Number(metrics?.Evaluations, true),12} " +
                $"{Number(metrics?.Writes, true),11} {Number(metrics?.Failures, true),11} " +
                $"{Duration(metrics?.ElapsedMilliseconds, true),11} {Number(metrics?.Transitions, true),12}";
        }

        private static List<Pair> Match(Capture before, Capture after)
        {
            var result = new List<Pair>();
            var entries = before.Bindings.Select(site => (Site: site, Before: true))
                .Concat(after.Bindings.Select(site => (Site: site, Before: false)));
            if (before.SchemaVersion == 1 || after.SchemaVersion == 1)
            {
                foreach (var entry in entries) Unpaired(entry, "unverified");
                return result;
            }

            var unmatched = new List<(Site Site, bool Before)>();
            foreach (var group in entries.GroupBy(e => (FileKey(e.Site), e.Site.SiteId)))
            {
                var old = group.Where(e => e.Before).ToArray();
                var next = group.Where(e => !e.Before).ToArray();
                if (old.Length == 0 || next.Length == 0)
                {
                    unmatched.AddRange(group);
                    continue;
                }
                if (old.Length == 1 && next.Length == 1)
                {
                    var a = old[0].Site;
                    var b = next[0].Site;
                    // Moved lines require a unique site in two complete captures.
                    // In the same document, different coordinates are different occurrences.
                    if (a.DocumentHash == b.DocumentHash && (a.Line != b.Line || a.Column != b.Column) ||
                        a.DocumentHash != b.DocumentHash && (before.Truncated || after.Truncated))
                    {
                        Unpaired(old[0], "unverified");
                        Unpaired(next[0], "unverified");
                    }
                    else PairSites(a, b);
                    continue;
                }

                // Repeated markup can have the same site ID. Neither encounter
                // order nor nearest-line matching identifies the right occurrence.
                foreach (var location in group.GroupBy(e => (e.Site.DocumentHash, e.Site.Line, e.Site.Column)))
                {
                    var occurrences = location.ToArray();
                    if (occurrences.Length == 2 && occurrences[0].Before != occurrences[1].Before)
                        PairSites(occurrences[0].Site, occurrences[1].Site);
                    else foreach (var entry in occurrences) Unpaired(entry, "ambiguous");
                }
            }

            // The same location can contain entirely different markup after an
            // edit. Show both sides without attributing a speedup to that edit.
            foreach (var location in unmatched.GroupBy(e => (FileKey(e.Site), e.Site.Line, e.Site.Column)))
            {
                var occurrences = location.ToArray();
                if (occurrences.Length == 2 && occurrences[0].Before != occurrences[1].Before)
                {
                    result.Add(new("changed", occurrences[0].Site, occurrences[1].Site, null));
                    continue;
                }
                foreach (var entry in occurrences)
                {
                    var missing = entry.Before ? after : before;
                    Unpaired(entry, occurrences.Length > 1 ? "ambiguous" :
                        missing.Truncated ? "unverified" : entry.Before ? "removed" : "added");
                }
            }
            return result;

            static string FileKey(Site site) => site.File.Replace('\\', '/').ToUpperInvariant();

            void Unpaired((Site Site, bool Before) entry, string status) =>
                result.Add(new(status, entry.Before ? entry.Site : null, entry.Before ? null : entry.Site, null));

            void PairSites(Site old, Site next)
            {
                // WPF fallbacks can carry a generic label. Conflicting labels
                // on two measured sites must never produce a numerical delta.
                if ((old.Engine == next.Engine || old.Engine != "wpf" && next.Engine != "wpf") &&
                    (old.Target != next.Target || old.Member != next.Member))
                {
                    result.Add(new("changed", old, next, null));
                    return;
                }
                var first = before.Measure(old);
                var last = after.Measure(next);
                result.Add(new(old.Engine == next.Engine ? "matched" : "engineChanged", old, next, new Metrics(
                    last.Notifications - first.Notifications, last.Evaluations - first.Evaluations, last.Writes - first.Writes,
                    last.Failures - first.Failures, last.Transitions - first.Transitions, last.ElapsedMilliseconds - first.ElapsedMilliseconds,
                    last.BranchSignals - first.BranchSignals,
                    old.ActiveBranches == next.ActiveBranches ? last.SkippedSignals - first.SkippedSignals : null)));
            }
        }
    }
}
