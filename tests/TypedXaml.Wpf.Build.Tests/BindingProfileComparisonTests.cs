using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace TypedXaml.Wpf.Build.Tests;

public sealed partial class BindingProfileTests
{
    private static object Entry(char id, int line, long evaluations = 3, long ticks = 1, string engine = "direct",
        char document = 'e', string file = "Views/Loans.xaml", long transitions = 1)
    {
        var measured = engine != "wpf";
        return new
        {
            file, line, column = 3, member = engine == "wpf" ? "binding" : "Quantity",
            target = "TextBlock.Text", engine, documentHash = new string(document, 64), siteId = new string(id, 64),
            notifications = measured ? evaluations : (long?)null, evaluations = measured ? evaluations : (long?)null,
            writes = measured ? 1 : (int?)null, failures = measured ? 0 : (int?)null,
            elapsedTicks = measured ? ticks : (long?)null, transitions = engine == "direct-trigger" ? transitions : (long?)null
        };
    }

    private static string Snapshot(object[] bindings, long frequency = 1000, bool truncated = false, bool olderQueue = false) =>
        JsonSerializer.Serialize(new
        {
            schemaVersion = 2, timestampFrequency = frequency, truncated, bindings,
            dispatcher = olderQueue
                ? new { arrivals = 10, merged = 1, deliveries = 4, canceled = 2, posts = 3, waitTicks = 200, waitBuckets = new[] { 1, 2, 1, 0, 0 } }
                : new { arrivals = 11, merged = 2, deliveries = 5, canceled = 0, posts = 5, waitTicks = 40, waitBuckets = new[] { 1, 1, 2, 1, 0 } }
        });

    private static async Task<(int ExitCode, string Stdout, string Stderr)> Compare(string before, string after, params string[] options)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, before);
            var result = await Report(after, ["--compare", path, .. options]);
            Assert.Equal(before, File.ReadAllText(path));
            return result;
        }
        finally { File.Delete(path); }
    }

    private static string BranchSnapshot(bool enabled, int skipped, bool trigger = false)
    {
        var branch = JsonSerializer.SerializeToNode(Entry('a', 7, engine: trigger ? "direct-trigger" : "direct"))!.AsObject();
        branch["member"] = trigger ? "IsLive, IsDelayed" : "expression";
        if (trigger) branch["target"] = "MultiDataTrigger.FontWeight";
        branch["branchSignals"] = 9;
        branch["skippedSignals"] = skipped;
        branch["activeBranches"] = enabled;
        var unseen = JsonSerializer.SerializeToNode(Entry('b', 12, evaluations: 0, ticks: 0))!.AsObject();
        unseen["writes"] = 0;
        return Snapshot([branch, unseen, Entry('c', 22, engine: "wpf")]).Replace("\"schemaVersion\":2", "\"schemaVersion\":3");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_measured_inactive_signals_recommend_active_tracking_and_unvisited_sites_stay_distinct(bool trigger)
    {
        var off = BranchSnapshot(false, 6, trigger);
        var on = BranchSnapshot(true, 6, trigger);
        var report = await Report(off, "--json", "--sort", "skipped");
        Assert.True(report.ExitCode == 0, report.Stderr);
        using var json = JsonDocument.Parse(report.Stdout);
        var summary = json.RootElement.GetProperty("summary");
        Assert.Equal(1, summary.GetProperty("measured").GetInt32());
        Assert.Equal(1, summary.GetProperty("untouched").GetInt32());
        Assert.Equal(1, summary.GetProperty("unobserved").GetInt32());
        Assert.Equal(6, summary.GetProperty("potentialSkips").GetInt32());
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("actualSkips").ValueKind);
        var rows = json.RootElement.GetProperty("bindings");
        Assert.Equal("try-active-branches", rows[0].GetProperty("recommendation").GetString());
        Assert.Equal("untouched", rows[1].GetProperty("status").GetString());
        Assert.Equal("unobserved", rows[2].GetProperty("status").GetString());
        var human = await Report(off);
        Assert.Contains("6/9 potential skips", human.Stdout);
        Assert.Contains("TypedXamlActiveBranches=true", human.Stdout);
        Assert.DoesNotContain("TypedXamlActiveBranches", (await Report(on)).Stdout);
        Assert.DoesNotContain("TypedXamlActiveBranches", (await Report(BranchSnapshot(false, 0, trigger))).Stdout);
        var change = await Compare(off, on, "--json", "--sort", "source");
        Assert.True(change.ExitCode == 0, change.Stderr);
        using var compare = JsonDocument.Parse(change.Stdout);
        Assert.Equal(2, compare.RootElement.GetProperty("summary").GetProperty("comparablePairs").GetInt32());
        Assert.Equal(1, compare.RootElement.GetProperty("summary").GetProperty("measuredPairs").GetInt32());
        var pair = compare.RootElement.GetProperty("bindings")[0];
        Assert.Equal(JsonValueKind.Null, pair.GetProperty("delta").GetProperty("skippedSignals").ValueKind);
        Assert.Equal(6, pair.GetProperty("after").GetProperty("skippedSignals").GetInt32());
        Assert.Equal(JsonValueKind.Null, pair.GetProperty("after").GetProperty("recommendation").ValueKind);
    }

    [Theory]
    [InlineData("\"branchSignals\":9", "\"branchSignals\":0")]
    [InlineData("\"branchSignals\":9", "\"branchSignals\":5")]
    [InlineData("\"skippedSignals\":6", "\"skippedSignals\":-1")]
    [InlineData("\"activeBranches\":false", "\"activeBranches\":null")]
    [InlineData(",\"activeBranches\":false", "")]
    [InlineData("\"schemaVersion\":3", "\"schemaVersion\":2")]
    [InlineData("\"expression\"", "\"Quantity\"")]
    public async Task Inconsistent_branch_metadata_is_never_an_optimization_recommendation(string before, string after)
    {
        var profile = BranchSnapshot(false, 6);
        var invalid = profile.Replace(before, after);
        Assert.NotEqual(profile, invalid);
        var report = await Report(invalid, "--json");
        Assert.Equal(1, report.ExitCode);
        Assert.Empty(report.Stdout);
    }

    [Fact]
    public async Task Comparison_preserves_signed_changes_across_clocks_moved_lines_and_engine_changes()
    {
        var before = Snapshot([
            Entry('a', 7, 12, 30, document: 'd', file: "views\\Loans.xaml"),
            Entry('b', 12, 2, 10, "direct-trigger", 'd'),
            Entry('c', 20, engine: "wpf", document: 'd'),
            Entry('d', 22, document: 'd'),
            Entry('e', 24, document: 'd')], 10000, olderQueue: true);
        var after = Snapshot([
            Entry('a', 11, 2, 1), Entry('b', 12, 9, 4, "direct-trigger", transitions: 2),
            Entry('c', 20), Entry('f', 22), Entry('0', 28)]);
        var (exit, stdout, stderr) = await Compare(before, after, "--json", "--sort", "evaluations");
        Assert.True(exit == 0, stderr);
        using var report = JsonDocument.Parse(stdout);
        var root = report.RootElement;
        var summary = root.GetProperty("summary");
        Assert.Equal(2, summary.GetProperty("measuredPairs").GetInt32());
        Assert.Equal(2, summary.GetProperty("matched").GetInt32());
        foreach (var status in new[] { "engineChanged", "changed", "removed", "added" })
            Assert.Equal(1, summary.GetProperty(status).GetInt32());
        var delta = summary.GetProperty("delta");
        Assert.Equal(-3, delta.GetProperty("evaluations").GetInt32());
        Assert.Equal(1, delta.GetProperty("elapsedMilliseconds").GetDecimal());
        Assert.Equal(1, delta.GetProperty("transitions").GetInt32());
        var rows = root.GetProperty("bindings").EnumerateArray().ToArray();
        Assert.Equal(7, rows[0].GetProperty("delta").GetProperty("evaluations").GetInt32());
        Assert.Equal(-10, rows[1].GetProperty("delta").GetProperty("evaluations").GetInt32());
        Assert.Equal(-2, rows[1].GetProperty("delta").GetProperty("elapsedMilliseconds").GetDecimal());
        Assert.Equal(7, rows[1].GetProperty("before").GetProperty("line").GetInt32());
        Assert.Equal(11, rows[1].GetProperty("after").GetProperty("line").GetInt32());
        var recompiled = rows.Single(r => r.GetProperty("status").GetString() == "engineChanged");
        Assert.Equal(JsonValueKind.Null, recompiled.GetProperty("delta").GetProperty("evaluations").ValueKind);
        Assert.Equal(JsonValueKind.Null, recompiled.GetProperty("before").GetProperty("writes").ValueKind);
        var queue = root.GetProperty("dispatcher").GetProperty("delta");
        Assert.Equal(20, queue.GetProperty("waitMilliseconds").GetDecimal());
        Assert.Equal(-2, queue.GetProperty("canceled").GetInt32());
        Assert.Equal(new[] { 0, -1, 1, 1, 0 }, queue.GetProperty("waitBuckets").EnumerateArray().Select(b => b.GetInt32()));

        var limited = await Compare(before, after, "--json", "--top", "1", "--sort", "transitions");
        using var top = JsonDocument.Parse(limited.Stdout);
        Assert.True(top.RootElement.GetProperty("partial").GetBoolean());
        Assert.Equal(summary.GetRawText(), top.RootElement.GetProperty("summary").GetRawText());
        Assert.Equal(12, Assert.Single(top.RootElement.GetProperty("bindings").EnumerateArray())
            .GetProperty("after").GetProperty("line").GetInt32());
        var human = await Compare(before, after);
        Assert.Contains("views\\Loans.xaml(7,3) -> Views/Loans.xaml(11,3)", human.Stdout);
        Assert.Contains("-2.000", human.Stdout);
        Assert.Contains("wpf -> direct", human.Stdout);
        Assert.Contains("Dispatcher change", human.Stdout);
    }

    [Fact]
    public async Task Repeated_markup_requires_exact_coordinates_in_the_same_document()
    {
        var before = Snapshot([Entry('a', 2, 9), Entry('a', 5, 10)]);
        var after = Snapshot([Entry('a', 5, 12), Entry('a', 2, 13)]);
        var result = await Compare(before, after, "--json", "--sort", "source");
        using var same = JsonDocument.Parse(result.Stdout);
        var rows = same.RootElement.GetProperty("bindings");
        Assert.Equal(4, rows[0].GetProperty("delta").GetProperty("evaluations").GetInt32());
        Assert.Equal(2, rows[1].GetProperty("delta").GetProperty("evaluations").GetInt32());
        var moved = Snapshot([Entry('a', 2, 5, document: 'f'), Entry('a', 6, 2, document: 'f')]);
        using var changed = JsonDocument.Parse((await Compare(before, moved, "--json")).Stdout);
        Assert.Equal(4, changed.RootElement.GetProperty("summary").GetProperty("ambiguous").GetInt32());
        Assert.All(changed.RootElement.GetProperty("bindings").EnumerateArray(),
            row => Assert.Equal(JsonValueKind.Null, row.GetProperty("delta").ValueKind));

        // When all occurrences are on one side there is nothing to pair.
        using var added = JsonDocument.Parse((await Compare(Snapshot([]), after, "--json")).Stdout);
        Assert.Equal(2, added.RootElement.GetProperty("summary").GetProperty("added").GetInt32());
        using var removed = JsonDocument.Parse((await Compare(before, Snapshot([]), "--json")).Stdout);
        Assert.Equal(2, removed.RootElement.GetProperty("summary").GetProperty("removed").GetInt32());
    }

    [Fact]
    public async Task Truncated_or_legacy_inputs_do_not_claim_unverified_additions_or_speedups()
    {
        var after = Snapshot([Entry('a', 1)], truncated: true);
        foreach (var before in new[] { Capture, Snapshot([Entry('a', 3, document: 'f'), Entry('b', 8, document: 'f')]) })
        {
            var (exit, stdout, stderr) = await Compare(before, after, "--json");
            Assert.True(exit == 0, stderr);
            using var report = JsonDocument.Parse(stdout);
            Assert.True(report.RootElement.GetProperty("partial").GetBoolean());
            Assert.All(report.RootElement.GetProperty("bindings").EnumerateArray(),
                row => Assert.Equal("unverified", row.GetProperty("status").GetString()));
            Assert.Equal(JsonValueKind.Null, report.RootElement.GetProperty("summary").GetProperty("delta").GetProperty("writes").ValueKind);
        }
        var legacy = await Compare(Capture, Capture);
        Assert.Contains("Version 1 has no site identities", legacy.Stdout);
    }

    [Fact]
    public async Task V2_lists_trigger_transitions_and_waits_without_treating_unobserved_metrics_as_zero()
    {
        var capture = Snapshot([Entry('0', 2, engine: "wpf"), Entry('1', 6, engine: "direct-trigger")]);
        var result = await Report(capture, "--sort", "transitions", "--json");
        using var report = JsonDocument.Parse(result.Stdout);
        Assert.Equal(1, report.RootElement.GetProperty("summary").GetProperty("transitions").GetInt32());
        Assert.Equal(40, report.RootElement.GetProperty("dispatcher").GetProperty("waitMilliseconds").GetDecimal());
        var rows = report.RootElement.GetProperty("bindings");
        Assert.Equal(1, rows[0].GetProperty("transitions").GetInt32());
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("transitions").ValueKind);
        var human = await Report(capture);
        Assert.Contains("Transitions", human.Stdout);
        Assert.Contains("Wait buckets", human.Stdout);
    }

    [Theory]
    [InlineData("\"transitions\":1", "\"transitions\":4")]
    [InlineData("\"transitions\":1", "\"transitions\":null")]
    [InlineData("\"transitions\":1", "\"transitions\":1,\"transitions\":1")]
    [InlineData("\"direct-trigger\"", "\"direct\"")]
    [InlineData("\"documentHash\":\"e", "\"documentHash\":\"E")]
    [InlineData("\"siteId\":\"a", "\"siteId\":\"")]
    [InlineData("Views/Loans.xaml", "../Loans.xaml")]
    [InlineData("\"arrivals\":11", "\"arrivals\":6")]
    [InlineData("\"merged\":2", "\"merged\":-1")]
    [InlineData("\"canceled\":0", "\"canceled\":9223372036854775807")]
    [InlineData("\"posts\":5", "\"posts\":0.5")]
    [InlineData("\"waitTicks\":40", "\"waitTicks\":-1")]
    [InlineData("\"waitTicks\":40", "\"waitTicks\":0")]
    [InlineData("\"waitTicks\":40", "\"waitTicks\":10000")]
    [InlineData("[1,1,2,1,0]", "[1,1,2,1]")]
    [InlineData("[1,1,2,1,0]", "[0,0,0,0,0]")]
    [InlineData("[1,1,2,1,0]", "[0,0,0,0,5]")]
    [InlineData("[1,1,2,1,0]", "[5,0,0,0,0]")]
    [InlineData("\"timestampFrequency\":1000", "\"timestampFrequency\":1")]
    [InlineData("\"timestampFrequency\":1000", "\"timestampFrequency\":9223372036854775807")]
    [InlineData("[1,1,2,1,0]", "[9223372036854775807,1,2,1,0]")]
    public async Task Invalid_comparisons_never_print_partial_results(string source, string replacement)
    {
        var good = Snapshot([Entry('a', 1, engine: "direct-trigger")]);
        var invalid = good.Replace(source, replacement, StringComparison.Ordinal);
        Assert.NotEqual(good, invalid);
        var (exit, stdout, stderr) = await Compare(invalid, good, "--json");
        Assert.Equal(1, exit);
        Assert.Empty(stdout);
        Assert.NotEmpty(stderr);
    }

    [Fact]
    public async Task Bounds_and_counter_overflow_are_checked_before_sorting_or_limiting()
    {
        var entry = Entry('a', 1);
        var good = Snapshot([entry]);
        foreach (var invalid in new[]
        {
            Snapshot(Enumerable.Repeat(entry, 4097).ToArray()),
            Snapshot([Entry('a', 1, file: new string('v', 4097))]),
            Snapshot([Entry('a', 1, ticks: long.MaxValue), Entry('b', 2)]),
            Snapshot([Entry('a', 1, long.MaxValue), Entry('b', 2)]),
            good.Replace("\"truncated\":false,", "", StringComparison.Ordinal),
            good.Replace("\"transitions\":null", "\"transitions\":0", StringComparison.Ordinal)
        })
        {
            var outcome = await Compare(good, invalid, "--top", "1");
            Assert.Equal(1, outcome.ExitCode);
            Assert.Empty(outcome.Stdout);
        }
    }

    [Theory]
    [InlineData("direct")]
    [InlineData("direct-grid")]
    public async Task Site_identity_is_scoped_to_its_document_and_conflicting_labels_are_not_compared(string engine)
    {
        var before = Snapshot([Entry('a', 1), Entry('a', 1, file: "Views/Other.xaml")]);
        var after = Snapshot([Entry('a', 1, engine: engine)]).Replace("Quantity", "Status", StringComparison.Ordinal);
        var outcome = await Compare(before, after, "--json");
        using var report = JsonDocument.Parse(outcome.Stdout);
        var summary = report.RootElement.GetProperty("summary");
        Assert.Equal(1, summary.GetProperty("changed").GetInt32());
        Assert.Equal(1, summary.GetProperty("removed").GetInt32());
        Assert.Equal(0, summary.GetProperty("measuredPairs").GetInt32());
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("delta").GetProperty("elapsedMilliseconds").ValueKind);
    }
}
