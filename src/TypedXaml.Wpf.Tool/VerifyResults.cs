#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace TypedXaml.Wpf.Tool;

// Keep comparison evidence private. Only labels, failure codes and counts may leave the tool.
internal sealed class VerifyResults(string scenario, string nonce)
{
    private sealed record Check(string Name, string Kind, bool Passed, string Digest);
    private sealed record Coverage(int Checks, int Assertions, int WpfSites, int DirectSites, int ExercisedSites);
    private sealed record Failure(string Mode, string Code, string? Label);

    private readonly List<Failure> failures = [];
    private Coverage? baseline, direct;
    private Check[]? expected;

    internal void Fail(string mode, string code, string? label = null) => failures.Add(new(mode, code, label));

    internal void Record(string mode, Stream input, int exitCode)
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
                return;
            }
            var coverage = new Coverage(checks.Length, checks.Count(c => c.Kind != "observe"), wpf, sites, exercised);
            if (coverage.Assertions == 0) Fail(mode, "no-assertions");
            if (truncated) Fail(mode, "truncated");
            if (mode == "baseline" ? sites != 0 || wpf == 0 : exercised == 0) Fail(mode, "missing-coverage");
            foreach (var check in checks)
                if (!check.Passed) Fail(mode, "assertion-failed", check.Name);
            if (mode == "baseline")
            {
                baseline = coverage;
                expected = checks;
                return;
            }
            direct = coverage;
            if (expected is null) return;
            for (var i = 0; i < Math.Max(expected.Length, checks.Length); i++)
            {
                if (i >= expected.Length || i >= checks.Length || checks[i] != expected[i])
                    Fail("compare", "mismatch", i < expected.Length ? expected[i].Name : checks[i].Name);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or JsonException or
            FormatException or KeyNotFoundException)
        {
            Fail(mode, "invalid-result");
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

    internal int Write(TextWriter output, bool json, int failureCode = 1)
    {
        if (failures.Count == 0 && (baseline is null || direct is null)) Fail("compare", "incomplete");
        var passed = failures.Count == 0;
        if (json)
            output.WriteLine(JsonSerializer.Serialize(new { schemaVersion = 1, passed, baseline, direct, failures },
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        else
        {
            if (baseline is not null)
                output.WriteLine($"Baseline checked {Count(baseline.Checks, "value")} with {Count(baseline.WpfSites, "registered WPF site")}.");
            if (direct is not null)
                output.WriteLine($"Direct checked {Count(direct.Checks, "value")} and exercised {direct.ExercisedSites} of {Count(direct.DirectSites, "direct site")}.");
            foreach (var failure in failures)
                output.WriteLine($"{failure.Mode} {failure.Code}" + (failure.Label is null ? "" : $" ({failure.Label})"));
            output.WriteLine(passed ? "Binding verification passed." : "Binding verification failed.");
        }
        return passed ? 0 : failureCode;

        static string Count(int number, string noun) => $"{number} {noun}" + (number == 1 ? "" : "s");
    }
}
