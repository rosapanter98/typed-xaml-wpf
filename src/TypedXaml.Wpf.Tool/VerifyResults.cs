#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace TypedXaml.Wpf.Tool;

// Keep comparison evidence private. An opted-in capture adds source coordinates
// and counters, never the observed values, per-run nonce or fingerprints.
internal sealed class VerifyResults(string scenario, string nonce)
{
    private sealed record Check(string Name, string Kind, bool Passed, string Digest);
    private sealed record Coverage(int Checks, int Assertions, int WpfSites, int DirectSites, int ExercisedSites,
        [property: System.Text.Json.Serialization.JsonIgnore] bool Truncated);
    private sealed record Failure(string Mode, string Code, string? Label);

    private readonly List<Failure> failures = [];
    private Coverage? baseline, direct;
    private Check[]? expected;
    private string? baselineCapture, directCapture;
    private Location[]? sites;

    internal sealed record Location(string File, int Line, int Column, string Target, long Evaluations, long Failures,
        long? BranchSignals, long? SkippedSignals, bool? ActiveBranches, string? Recommendation)
    {
        public string Status => Evaluations == 0 ? "untouched" : "measured";
    }

    internal string Scenario => scenario;
    internal string Nonce => nonce;

    internal void Fail(string mode, string code, string? label = null) => failures.Add(new(mode, code, label));

    internal bool Record(string mode, Stream input, int exitCode)
    {
        try
        {
            if (input.Length > 4 * 1024 * 1024) throw new InvalidDataException();
            using var data = JsonDocument.Parse(input, new() { MaxDepth = 4 });
            var root = data.RootElement;
            // Require exactly the known fields, including error even on success. Looking up
            // every required field also rejects duplicates that displaced another field.
            if (root.EnumerateObject().Count() != 9 || root.GetProperty("schemaVersion").GetInt32() != 1 ||
                root.GetProperty("nonce").GetString() != nonce || root.GetProperty("scenario").GetString() != scenario)
                throw new InvalidDataException();
            int wpf = root.GetProperty("wpfSites").GetInt32(), sites = root.GetProperty("directSites").GetInt32(),
                exercised = root.GetProperty("exercisedSites").GetInt32();
            var truncated = root.GetProperty("truncated").GetBoolean();
            var error = root.GetProperty("error").GetString();
            var entries = root.GetProperty("checks");
            if (wpf is < 0 or > 4096 || sites < 0 || sites > 4096 - wpf ||
                exercised < 0 || exercised > sites || entries.GetArrayLength() > 4096)
                throw new InvalidDataException();
            var labels = new HashSet<string>(StringComparer.Ordinal);
            var checks = entries.EnumerateArray().Select(entry => ReadCheck(entry, labels)).ToArray();
            if (error is not null || exitCode != 0)
            {
                Fail(mode, error == "scenario-signature" ? "scenario-signature" : "scenario-failed");
                return false;
            }
            var coverage = new Coverage(checks.Length, checks.Count(c => c.Kind != "observe"), wpf, sites, exercised, truncated);
            if (coverage.Assertions == 0) Fail(mode, "no-assertions");
            if (truncated) Fail(mode, "truncated");
            if (mode == "baseline" ? sites != 0 || wpf == 0 : exercised == 0) Fail(mode, "missing-coverage");
            foreach (var check in checks)
                if (!check.Passed) Fail(mode, "assertion-failed", check.Name);
            if (mode == "baseline")
            {
                baseline = coverage;
                expected = checks;
                return true;
            }
            direct = coverage;
            if (expected is null) return true;
            for (var i = 0; i < Math.Max(expected.Length, checks.Length); i++)
            {
                if (i >= expected.Length || i >= checks.Length || checks[i] != expected[i])
                    Fail("compare", "mismatch", i < expected.Length ? expected[i].Name : checks[i].Name);
            }
            expected = null;
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or JsonException or
            FormatException or KeyNotFoundException)
        {
            Fail(mode, "invalid-result");
            return false;
        }
    }

    internal void AttachCapture(string mode, string file, int wpfSites, Location[] locations, bool truncated, Action export)
    {
        var coverage = mode == "baseline" ? baseline : direct;
        if (coverage == null || coverage.Truncated != truncated || coverage.WpfSites != wpfSites || coverage.DirectSites != locations.Length ||
            coverage.ExercisedSites != locations.Count(s => s.Evaluations > 0))
            throw new InvalidDataException("The capture does not match the scenario.");
        // Never claim a file if creating or flushing it failed.
        export();
        if (mode == "baseline") baselineCapture = file;
        else
        {
            directCapture = file;
            sites = locations;
        }
    }

    private static Check ReadCheck(JsonElement entry, HashSet<string> labels)
    {
        var name = entry.GetProperty("name").GetString();
        var kind = entry.GetProperty("kind").GetString();
        var passed = entry.GetProperty("passed").GetBoolean();
        var digest = entry.GetProperty("digest").GetString();
        if (entry.EnumerateObject().Count() != 4 || string.IsNullOrWhiteSpace(name) || name.Length > 128 ||
            !labels.Add(name) || kind is not ("equal" or "true" or "observe") ||
            digest is not { Length: 64 } || !digest.All(char.IsAsciiHexDigitUpper))
            throw new InvalidDataException();
        foreach (var rune in name.EnumerateRunes())
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                throw new InvalidDataException();
        return new(name, kind, passed, digest);
    }

    private void Complete()
    {
        if (failures.Count == 0 && (baseline is null || direct is null)) Fail("compare", "incomplete");
    }

    private static readonly JsonSerializerOptions Format = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal static int WriteSuite(TextWriter output, bool json, IReadOnlyList<VerifyResults> results, bool capture)
    {
        // Preserve the original single-scenario contract for existing CI clients.
        if (results.Count == 1 && !capture) return results[0].Write(output, json);
        foreach (var result in results) result.Complete();
        var passed = results.All(r => r.failures.Count == 0);
        if (json)
        {
            output.WriteLine(JsonSerializer.Serialize(new
            {
                schemaVersion = 2, passed,
                scenarios = results.Select(r => new
                {
                    r.Scenario, passed = r.failures.Count == 0, r.baseline, r.direct, r.failures,
                    captures = capture ? new { baseline = r.baselineCapture, direct = r.directCapture } : null,
                    r.sites
                })
            }, Format));
        }
        else
        {
            foreach (var result in results)
            {
                output.WriteLine(result.Scenario);
                result.Write(output, false);
                if (result.baselineCapture != null) output.WriteLine($"  Baseline profile {result.baselineCapture}");
                if (result.directCapture != null) output.WriteLine($"  Direct profile {result.directCapture}");
                foreach (var site in result.sites ?? [])
                {
                    output.Write($"  {site.File}({site.Line},{site.Column}) {site.Target} {site.Status}, " +
                        $"{site.Evaluations} evaluations, {site.Failures} failures");
                    if (site.BranchSignals is not null)
                        output.Write($", {site.SkippedSignals}/{site.BranchSignals} " +
                            (site.ActiveBranches == true ? "skipped" : "potential skips"));
                    if (site.Recommendation != null) output.Write(". Try TypedXamlActiveBranches=true on this view.");
                    output.WriteLine();
                }
            }
            output.WriteLine($"{results.Count(r => r.failures.Count == 0)} of {results.Count} scenarios passed.");
        }
        return passed ? 0 : 1;
    }

    internal int Write(TextWriter output, bool json, int failureCode = 1)
    {
        Complete();
        var passed = failures.Count == 0;
        if (json)
            output.WriteLine(JsonSerializer.Serialize(new { schemaVersion = 1, passed, baseline, direct, failures }, Format));
        else
        {
            if (baseline is not null)
                output.WriteLine($"Baseline checked {Count(baseline.Checks, "value")} with {Count(baseline.WpfSites, "registered WPF site")}.");
            if (direct is not null)
                output.WriteLine($"Direct checked {Count(direct.Checks, "value")} and exercised {direct.ExercisedSites} of {Count(direct.DirectSites, "direct site")}.");
            foreach (var failure in failures)
            {
                output.WriteLine($"{failure.Mode} {failure.Code}" + (failure.Label is null ? "" : $" ({failure.Label})"));
                if (Advice(failure) is { } advice) output.WriteLine("  " + advice);
            }
            output.WriteLine(passed ? "Binding verification passed." : "Binding verification failed.");
        }
        return passed ? 0 : failureCode;

        static string Count(int number, string noun) => $"{number} {noun}" + (number == 1 ? "" : "s");
    }

    // Keep private project paths and scenario data out of diagnostics and leave JSON codes stable.
    private static string? Advice(Failure failure) => failure.Code switch
    {
        "invalid-project" or "unsupported-project" => "Pass an existing .NET 8+ C# WPF executable project on Windows.",
        "invalid-scenario" => "Pass --scenario Namespace.Type.Method once per distinct method, without parentheses.",
        "scenario-signature" => "Use a static method taking one BindingCheck and returning void or Task.",
        "invalid-framework" or "specify-framework" => "Use --framework with one of the project's target frameworks.",
        "invalid-scratch" => "Use an existing --scratch directory outside the project. Avoid MSBuild separators in both paths.",
        "invalid-capture" => "Choose a new --capture directory outside the app and its referenced projects.",
        "missing-lock-file" => "Run dotnet restore to create the requested NuGet lock file before verifying.",
        "unsafe-output" => "Check for custom build output paths, project reference property overrides and unlocked restore settings.",
        "build-failed" => "Check the project's Debug build and NuGet lock file. Verification uses locked restore.",
        "unsupported-host" or "wrong-entry-point" => "Check the TypedXaml.Wpf package version and custom startup settings.",
        "no-assertions" => "Add an expected result with check.Equal or check.True.",
        "missing-coverage" when failure.Mode == "direct" => "Exercise an eligible direct binding. Add --capture to see untouched sites.",
        "missing-coverage" => "The baseline needs a registered WPF binding and no direct sites.",
        _ => null
    };
}
