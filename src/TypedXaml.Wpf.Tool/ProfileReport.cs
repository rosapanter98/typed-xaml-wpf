using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    // A snapshot is local data. Reading one never loads the application or evaluates a binding.
    private static class ProfileReport
    {
        private sealed record Capture(int SchemaVersion, long TimestampFrequency, bool? Truncated, Site[] Bindings);

        private sealed record Site(string File, int Line, int Column, string Member, string Target, string Engine,
            long? Notifications, long? Evaluations, long? Writes, long? Failures, long? ElapsedTicks)
        {
            public void Validate()
            {
                if (!Label(File) || File.StartsWith('/') || File.StartsWith('\\') || File.Contains(':') ||
                    !Label(Member) || !Label(Target) || Line <= 0 || Column <= 0)
                    throw new InvalidDataException("A profile entry has an invalid source location, member or target.");

                bool valid = Engine switch
                {
                    // A recovered evaluation can both fail and write its fallback.
                    // Each flag is counted at most once when that evaluation ends.
                    "direct" or "direct-grid" => Notifications >= 0 && Evaluations >= 0 &&
                        Writes >= 0 && Writes <= Evaluations && Failures >= 0 && Failures <= Evaluations &&
                        ElapsedTicks >= 0 && (Evaluations != 0 || ElapsedTicks == 0),
                    "wpf" => Notifications is null && Evaluations is null && Writes is null &&
                        Failures is null && ElapsedTicks is null,
                    _ => false
                };
                if (!valid) throw new InvalidDataException($"Invalid binding engine or counters at {File}({Line},{Column}).");
            }

            private static bool Label(string value) => !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);
        }

        private static readonly JsonSerializerOptions Format = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        public static int Run(string[] args, CancellationToken token)
        {
            if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]) || args[1].StartsWith('-')) return BadArguments();
            string? sort = null;
            int? top = null;
            bool json = false;
            for (int i = 2; i < args.Length; i++)
            {
                if (args[i] == "--json" && !json) json = true;
                else if (args[i] == "--sort" && sort is null && i + 1 < args.Length &&
                    args[i + 1] is "time" or "notifications" or "evaluations" or "writes" or "failures" or "source")
                    sort = args[++i];
                else if (args[i] == "--top" && top is null && i + 1 < args.Length &&
                    int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0)
                    top = count;
                else return BadArguments();
            }

            using var file = File.OpenRead(args[1]);
            if (file.Length > 16 * 1024 * 1024)
                throw new InvalidDataException("The profile exceeds the 16 MiB size limit.");
            var snapshot = JsonSerializer.Deserialize<Capture>(file, Format);
            if (snapshot is not { SchemaVersion: 1, TimestampFrequency: > 0, Bindings.Length: <= 4096, Truncated: not null } ||
                snapshot.Bindings.Any(site => site is null))
                throw new InvalidDataException("Invalid or unsupported Typed XAML binding profile.");
            foreach (var site in snapshot.Bindings)
            {
                token.ThrowIfCancellationRequested();
                site.Validate();
            }

            sort ??= "time";
            var observed = snapshot.Bindings.Where(site => site.Engine != "wpf").ToArray();
            int unobserved = snapshot.Bindings.Length - observed.Length;
            var summary = new
            {
                observed = observed.Length, unobserved,
                notifications = Total(site => site.Notifications), evaluations = Total(site => site.Evaluations),
                writes = Total(site => site.Writes), failures = Total(site => site.Failures),
                elapsedMilliseconds = Milliseconds(Total(site => site.ElapsedTicks))
            };
            long? Metric(Site site) => sort switch
            {
                "source" => 0,
                "notifications" => site.Notifications,
                "evaluations" => site.Evaluations,
                "writes" => site.Writes,
                "failures" => site.Failures,
                _ => site.ElapsedTicks
            };
            var selected = snapshot.Bindings.OrderByDescending(Metric)
                .ThenBy(site => site.File, StringComparer.Ordinal)
                .ThenBy(site => site.Line).ThenBy(site => site.Column)
                .ThenBy(site => site.Target, StringComparer.Ordinal)
                .Take(top ?? int.MaxValue).ToArray();
            if (json)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    snapshot.SchemaVersion, snapshot.TimestampFrequency, snapshot.Truncated, sort, summary,
                    bindings = selected.Select(site => new
                    {
                        site.File, site.Line, site.Column, site.Member, site.Target, site.Engine,
                        site.Notifications, site.Evaluations, site.Writes, site.Failures, site.ElapsedTicks,
                        elapsedMilliseconds = site.ElapsedTicks is { } ticks ? Milliseconds(ticks) : (double?)null
                    })
                }, Format));
                return 0;
            }

            var failures = summary.failures == 1 ? "1 failure" : $"{summary.failures} failures";
            Console.WriteLine($"{summary.observed} measured, {unobserved} unobserved WPF, {failures}. " +
                $"Showing {selected.Length} of {snapshot.Bindings.Length} sites.");
            if (snapshot.Truncated.Value) Console.WriteLine("The capture reached the site limit. Totals cover recorded sites only.");
            if (selected.Length == 0) return 0;
            Console.WriteLine(" Notifications  Evaluations      Writes    Failures          ms  Binding");
            foreach (var site in selected)
            {
                token.ThrowIfCancellationRequested();
                var ms = site.ElapsedTicks is { } ticks ? Milliseconds(ticks).ToString("0.000", CultureInfo.InvariantCulture) : "-";
                Console.WriteLine($"{Number(site.Notifications),14} {Number(site.Evaluations),12} {Number(site.Writes),11} " +
                    $"{Number(site.Failures),11} {ms,11}  {site.File}({site.Line},{site.Column}) {site.Member} → {site.Target} [{site.Engine}]");
            }
            return 0;

            double Milliseconds(long ticks) => 1000d * ticks / snapshot.TimestampFrequency;
            static string Number(long? count) => count?.ToString(CultureInfo.InvariantCulture) ?? "-";
            long Total(Func<Site, long?> read)
            {
                try { return observed.Sum(site => read(site)!.Value); }
                catch (OverflowException) { throw new InvalidDataException("The binding profile counters overflowed."); }
            }

            static int BadArguments()
            {
                Console.Error.WriteLine(Usage);
                return 2;
            }
        }
    }
}
