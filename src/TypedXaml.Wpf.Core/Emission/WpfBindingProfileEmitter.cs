using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Native;
using XamlToCSharpGenerator.Core.Models;

namespace TypedXaml.Wpf.Core.Emission;

// Every page contributes fields to one assembly-local partial type. Registering
// sites at type initialization also lists templates that have never been shown.
// The optional per-control observations use weak keys and no event subscriptions.
internal sealed class WpfBindingProfileEmitter
{
    private const string Owner = "global::TypedXaml.Wpf.Diagnostics.BindingProfiler";
    private readonly string prefix;
    private readonly string file;
    private readonly WpfBindingProfileSource source;
    private readonly StringBuilder fields = new();
    private readonly Dictionary<(int Line, int Column), string> adapters = new();
    private int next;

    internal static bool Enabled(CSharpParseOptions? options) =>
        options?.PreprocessorSymbolNames.Contains("TYPEDXAML_WPF_BINDING_PROFILER") == true &&
        options.PreprocessorSymbolNames.Contains("DEBUG");

    internal static string DocumentHash(string text) => WpfBindingProfileSource.DocumentHash(text);
    internal static string SiteId(string text, int line, int column) => new WpfBindingProfileSource(text).SiteId(line, column);

    internal WpfBindingProfileEmitter(string identity, string targetPath, string text)
    {
        prefix = "Site_" + identity + "_";
        source = new WpfBindingProfileSource(text);
        // TargetPath is the logical XAML path (including Link), never the source
        // path. Fall back to the leaf if a custom build supplied a rooted path.
        var path = targetPath.Replace('\\', '/');
        var parts = path.Split('/');
        if (path.IndexOf(':') >= 0 || parts.Any(p => p is "" or "." or ".."))
            path = parts[parts.Length - 1];
        file = string.IsNullOrWhiteSpace(path) || path is "." or ".." || path.IndexOf(':') >= 0 || path.Any(char.IsControl)
            ? "View.xaml" : path;
    }

    internal void Describe(WpfNativeDirectBindingPlanner? planner, WpfNativeMarkupRewriter markup,
        WpfNativeDirectDataTriggers? triggers, IEnumerable<ResolvedPropertyAssignment> bindings)
    {
        if (planner is not null)
        {
            foreach (var entry in planner.RootEntries.Concat(planner.TemplateGroups.SelectMany(group => group.Entries)))
            {
                var (line, column) = WpfBindingMigrationEdits.Position(entry.Attribute);
                var member = entry.IsExpression ? "expression" :
                    entry.NamedSource is not null ? (entry.ReadLength ? "Text.Length" : "Text") :
                    string.Join(".", entry.Steps.Select(step => step.PropertyName));
                entry.ProfileSite = Add(line, column, member, entry.TargetOwnerType.Name + "." + entry.TargetPropertyName, "direct");
            }
        }
        markup.Profiler = this;
        triggers?.DescribeProfiles(this);
        var triggerSites = triggers is null ? null : new HashSet<(int Line, int Column)>(
            triggers.DirectTriggers.Select(t => WpfBindingMigrationEdits.Position(t.BindingAttribute)));
        foreach (var binding in bindings)
        {
            if (triggerSites?.Contains((binding.Line, binding.Column)) == true ||
                markup.TryGetDirectColumn(binding.Line, binding.Column, out _, out _)) continue;
            // A period inside Picker<global::Demo.Supplier> belongs to the
            // type argument, not the owner of the target property.
            var owner = binding.ClrPropertyOwnerTypeName is { } name
                ? SyntaxFactory.ParseTypeName(name) switch
                {
                    QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                    AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
                    SimpleNameSyntax simple => simple.Identifier.ValueText,
                    _ => "Element"
                } : "Element";
            adapters[(binding.Line, binding.Column)] = Add(binding.Line, binding.Column, "binding",
                owner + "." + binding.PropertyName, "wpf");
        }
    }

    internal string? Adapter(int line, int column) =>
        adapters.TryGetValue((line, column), out var site) ? site : null;

    internal string Add(int line, int column, string member, string target, string engine)
    {
        var field = prefix + (next++).ToString(CultureInfo.InvariantCulture);
        line = Math.Max(1, line);
        column = Math.Max(1, column);
        fields.Append("        internal static readonly Site ").Append(field)
            .Append(" = Register(").Append(SymbolDisplay.FormatLiteral(file, true)).Append(", ")
            .Append(line.ToString(CultureInfo.InvariantCulture)).Append(", ")
            .Append(column.ToString(CultureInfo.InvariantCulture)).Append(", ")
            .Append(SymbolDisplay.FormatLiteral(member, true)).Append(", ")
            .Append(SymbolDisplay.FormatLiteral(target, true)).Append(", ")
            .Append(SymbolDisplay.FormatLiteral(engine, true)).Append(", \"")
            .Append(source.Hash).Append("\", \"").Append(source.SiteId(line, column)).AppendLine("\");");
        return Owner + "." + field;
    }

    internal string EmitFields() => fields.Length == 0 ? "" :
        "\nnamespace TypedXaml.Wpf.Diagnostics\n{\n    internal static partial class BindingProfiler\n    {\n" +
        fields + "    }\n}\n";

    internal static string Runtime => AggregateRuntime + WpfBindingExplanationEmitter.Emit();

    private const string AggregateRuntime = """
        #nullable enable
        namespace TypedXaml.Wpf.Diagnostics
        {
        #if TYPEDXAML_WPF_VERIFY
            internal sealed partial class BindingCheck
            {
                // Use the inspector's own observations. In particular, do not
                // re-run a guard or invoke CanExecute to explain a disabled button.
                public void Cause(string name, global::System.Windows.FrameworkElement target,
                    global::System.Windows.DependencyProperty property, string expected)
                {
                    using var report = global::System.Text.Json.JsonDocument.Parse(BindingProfiler.Explain(target, property));
                    foreach (var cause in report.RootElement.GetProperty("causes").EnumerateArray())
                    {
                        if (cause.GetProperty("code").GetString() != expected) continue;
                        True(name, true);
                        return;
                    }
                    True(name, false);
                }
            }
        #endif

            internal static partial class BindingProfiler
            {
                // Partial type field order is unspecified. The backing store must
                // be initialized independently, before any page calls Register.
                private static class Store
                {
                    internal static readonly global::System.Collections.Generic.List<Site> Sites = new();
                    internal static readonly Site Overflow = new("", 0, 0, "", "", "", "", "");
                    internal static bool Truncated;
                }

                static BindingProfiler() { }

        #if TYPEDXAML_WPF_VERIFY
                static partial void CountScenarioSites(ref int direct, ref int exercised, ref int wpf, ref bool truncated,
                    global::System.IO.Stream? capture)
                {
                    // The counts and optional capture must come from the same observations.
                    Snapshot(capture, out direct, out exercised, out wpf, out truncated);
                }
        #endif

                private static Site Register(string file, int line, int column, string member, string target, string engine,
                    string documentHash, string siteId)
                {
                    lock (Store.Sites)
                    {
                        if (Store.Sites.Count >= 4096)
                        {
                            Store.Truncated = true;
                            return Store.Overflow;
                        }
                        var site = new Site(file, line, column, member, target, engine, documentHash, siteId);
                        Store.Sites.Add(site);
                        return site;
                    }
                }

                internal sealed partial class Site
                {
                    internal readonly string file, member, target, engine, documentHash, siteId;
                    internal readonly int line, column;
                    internal long notifications, evaluations, writes, failures, elapsedTicks, transitions;
                    internal long branchSignals, skippedSignals;
                    internal bool activeBranches;

                    internal Site(string file, int line, int column, string member, string target, string engine,
                        string documentHash, string siteId)
                    {
                        this.file = file; this.line = line; this.column = column;
                        this.member = member; this.target = target; this.engine = engine;
                        this.documentHash = documentHash; this.siteId = siteId;
                    }

                    internal void Notify() { lock (this) notifications++; }
                    internal bool ObserveBranch(bool activeBranches, bool skipped)
                    {
                        lock (this)
                        {
                            this.activeBranches = activeBranches;
                            branchSignals++;
                            if (skipped) skippedSignals++;
                        }
                        return !activeBranches || !skipped;
                    }
                    internal Sample Begin() => new Sample(this);
                }

                internal struct Sample
                {
                    private readonly Site site;
                    private readonly long start;
                    internal bool Wrote, Failed, Transitioned;
                    internal Observation? Observation;
                    internal long Ticket;
                    internal bool? Branch;

                    internal Sample(Site site)
                    {
                        this.site = site;
                        Wrote = Failed = Transitioned = false;
                        Observation = null;
                        Ticket = 0;
                        Branch = null;
                        start = global::System.Diagnostics.Stopwatch.GetTimestamp();
                    }

                    internal void End()
                    {
                        var elapsed = global::System.Diagnostics.Stopwatch.GetTimestamp() - start;
                        Observation?.Complete(Ticket, Failed, Branch);
                        lock (site)
                        {
                            site.evaluations++;
                            if (Wrote) site.writes++;
                            if (Failed) site.failures++;
                            if (Transitioned) site.transitions++;
                            site.elapsedTicks += elapsed;
                        }
                    }
                }

                // One arrival is one logical request. Several requests can merge
                // before a single dispatcher post. Retries count as new posts.
                internal static class Dispatch
                {
                    private static readonly object Gate = new object();
                    private static readonly long[] Buckets = new long[5];
                    private static long started = 1, last;
                    private static long arrivals, merged, deliveries, canceled, posts, waitTicks;

                    internal static long Arrive()
                    {
                        lock (Gate)
                        {
                            arrivals++;
                            return last = global::System.Math.Max(started, global::System.Diagnostics.Stopwatch.GetTimestamp());
                        }
                    }

                    internal static void Merge(long arrival)
                    {
                        lock (Gate) if (arrival >= started) merged++;
                    }

                    internal static void Post()
                    {
                        lock (Gate) posts++;
                    }

                    internal static void Finish(long arrival, bool delivered)
                    {
                        if (arrival == 0) return;
                        var now = global::System.Diagnostics.Stopwatch.GetTimestamp();
                        lock (Gate)
                        {
                            if (arrival < started) return;
                            if (!delivered) { canceled++; return; }
                            deliveries++;
                            var ticks = global::System.Math.Max(0L, now - arrival);
                            waitTicks += ticks;
                            var ms = ticks * 1000.0 / global::System.Diagnostics.Stopwatch.Frequency;
                            Buckets[ms < 1 ? 0 : ms < 4 ? 1 : ms < 16 ? 2 : ms < 50 ? 3 : 4]++;
                        }
                    }

                    internal static void Schedule(global::System.Windows.Threading.Dispatcher dispatcher,
                        global::System.Action<bool> complete, long preserveOnThrow = 0)
                    {
                        // A throwing OperationPosted hook can leave a callback queued.
                        // Ordinary binding callbacks still run in that case, whereas
                        // cell and trigger reservations are invalidated on failure.
                        const int pending = 0, finished = 1, faulted = 2;
                        int state = pending;
                        void Complete(bool deliver)
                        {
                            var previous = global::System.Threading.Interlocked.Exchange(ref state, finished);
                            if (previous == finished) return;
                            if (previous == faulted)
                            {
                                lock (Gate) if (preserveOnThrow >= started) canceled--;
                            }
                            complete(deliver);
                        }
                        global::System.Windows.Threading.DispatcherOperation op;
                        try
                        {
                            Post();
                            op = dispatcher.BeginInvoke(global::System.Windows.Threading.DispatcherPriority.Normal,
                                new global::System.Action(() => Complete(true)));
                        }
                        catch
                        {
                            if (preserveOnThrow == 0) Complete(false);
                            else lock (Gate)
                            {
                                // Only the profiler counter and a possible text batch
                                // reservation are retired here. Never run user code
                                // under the gate. A late delivery reverses the count.
                                if (global::System.Threading.Interlocked.CompareExchange(ref state, faulted, pending) == pending)
                                    complete(false);
                            }
                            throw;
                        }
                        op.Aborted += (_, _) => Complete(false);
                        if (op.Status == global::System.Windows.Threading.DispatcherOperationStatus.Aborted) Complete(false);
                    }

                    internal static void Reset()
                    {
                        lock (Gate)
                        {
                            // Exclude completions from the previous sample, even
                            // when two operations share a stopwatch tick.
                            started = last + 1;
                            arrivals = merged = deliveries = canceled = posts = waitTicks = 0;
                            global::System.Array.Clear(Buckets, 0, Buckets.Length);
                        }
                    }

                    internal sealed class Counters
                    {
                        public long arrivals { get; } = Dispatch.arrivals;
                        public long merged { get; } = Dispatch.merged;
                        public long deliveries { get; } = Dispatch.deliveries;
                        public long canceled { get; } = Dispatch.canceled;
                        public long posts { get; } = Dispatch.posts;
                        public long waitTicks { get; } = Dispatch.waitTicks;
                        public long[] waitBuckets { get; } = (long[])Buckets.Clone();
                    }

                    internal static Counters Snapshot()
                    {
                        lock (Gate) return new Counters();
                    }

                    internal static void Write(global::System.Text.Json.Utf8JsonWriter writer)
                    {
                        var data = Snapshot();
                        writer.WriteStartObject("dispatcher");
                        writer.WriteNumber("arrivals", data.arrivals);
                        writer.WriteNumber("merged", data.merged);
                        writer.WriteNumber("deliveries", data.deliveries);
                        writer.WriteNumber("canceled", data.canceled);
                        writer.WriteNumber("posts", data.posts);
                        writer.WriteNumber("waitTicks", data.waitTicks);
                        writer.WriteStartArray("waitBuckets");
                        foreach (var bucket in data.waitBuckets) writer.WriteNumberValue(bucket);
                        writer.WriteEndArray();
                        writer.WriteEndObject();
                    }
                }

                internal static void Reset()
                {
                    Dispatch.Reset();
                    Site[] snapshot;
                    lock (Store.Sites) snapshot = Store.Sites.ToArray();
                    foreach (var site in snapshot)
                        lock (site)
                        {
                            site.notifications = site.evaluations = site.writes = site.failures = site.elapsedTicks = site.transitions = 0;
                            site.branchSignals = site.skippedSignals = 0;
                        }
                }

                internal static void Save(string path)
                {
                    using var file = new global::System.IO.FileStream(path, global::System.IO.FileMode.Create,
                        global::System.IO.FileAccess.Write, global::System.IO.FileShare.None);
                    Snapshot(file, out _, out _, out _, out _);
                }

                // Write primitive fields explicitly. Scenario hosts can disable
                // reflection-based JSON and dispatcher threads can keep updating
                // other sites while the snapshot is written.
                private static void Snapshot(global::System.IO.Stream? capture, out int direct, out int exercised,
                    out int wpf, out bool truncated)
                {
                    direct = exercised = wpf = 0;
                    Site[] snapshot;
                    lock (Store.Sites)
                    {
                        snapshot = Store.Sites.ToArray();
                        truncated = Store.Truncated;
                    }
                    var rows = capture == null ? null : new (long notifications, long evaluations, long writes,
                        long failures, long elapsedTicks, long transitions, long signals, long skipped, bool active)[snapshot.Length];
                    var version = 2;
                    for (int i = 0; i < snapshot.Length; i++)
                    {
                        var site = snapshot[i];
                        lock (site)
                        {
                            if (site.engine == "wpf") wpf++;
                            else
                            {
                                direct++;
                                if (site.evaluations > 0) exercised++;
                            }
                            if (rows == null) continue;
                            if (site.branchSignals > 0) version = 3;
                            rows[i] = (site.notifications, site.evaluations, site.writes, site.failures,
                                site.elapsedTicks, site.transitions, site.branchSignals, site.skippedSignals, site.activeBranches);
                        }
                    }
                    if (capture == null || rows == null) return;
                    using var writer = new global::System.Text.Json.Utf8JsonWriter(capture);
                    writer.WriteStartObject();
                    writer.WriteNumber("schemaVersion", version);
                    writer.WriteNumber("timestampFrequency", global::System.Diagnostics.Stopwatch.Frequency);
                    writer.WriteBoolean("truncated", truncated);
                    writer.WriteStartArray("bindings");
                    for (int i = 0; i < snapshot.Length; i++)
                    {
                        var site = snapshot[i];
                        var row = rows[i];
                        writer.WriteStartObject();
                        writer.WriteString("file", site.file);
                        writer.WriteNumber("line", site.line);
                        writer.WriteNumber("column", site.column);
                        writer.WriteString("member", site.member);
                        writer.WriteString("target", site.target);
                        writer.WriteString("engine", site.engine);
                        writer.WriteString("documentHash", site.documentHash);
                        writer.WriteString("siteId", site.siteId);
                        void Count(string key, long value)
                        {
                            if (site.engine == "wpf") writer.WriteNull(key);
                            else writer.WriteNumber(key, value);
                        }
                        Count("notifications", row.notifications);
                        Count("evaluations", row.evaluations);
                        Count("writes", row.writes);
                        Count("failures", row.failures);
                        Count("elapsedTicks", row.elapsedTicks);
                        if (site.engine == "direct-trigger") writer.WriteNumber("transitions", row.transitions);
                        else writer.WriteNull("transitions");
                        if (row.signals > 0)
                        {
                            writer.WriteNumber("branchSignals", row.signals);
                            writer.WriteNumber("skippedSignals", row.skipped);
                            writer.WriteBoolean("activeBranches", row.active);
                        }
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                    Dispatch.Write(writer);
                    writer.WriteEndObject();
                }
            }
        }
        #nullable restore
        """;
}
