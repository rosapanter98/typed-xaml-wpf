using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Compiler;

namespace XamlToCSharpGenerator.Native.WPF.Compiler;

/// <summary>Opt-in diagnostics; never part of generated output or preparation cache state.</summary>
internal sealed class NativePreparationTimings
{
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly string runId = Guid.NewGuid().ToString("N");
    private readonly DateTimeOffset startedUtc = DateTimeOffset.UtcNow;
    private readonly List<PhaseTiming> phases = [];
    private readonly List<PhaseTiming> generators = [];
    private readonly ConcurrentQueue<PhaseTiming> bindingSteps = new();
    private string phase = "managed-entry";
    private double phaseStart;
    private string? reportPath;
    private object? workload;
    private double? generatorDriverMilliseconds;

    internal void SetManifest(CompilationManifest manifest)
    {
        reportPath = Path.Combine(manifest.IntermediateDirectory, "wxsg", "diagnostics", "native-preparation.json");
        workload = new
        {
            SourceFiles = manifest.Sources.Select(item => item.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            References = manifest.References.Length,
            Analyzers = manifest.Analyzers.Length,
            SelectedPages = manifest.Pages.Length,
            ContextPages = manifest.ContextPages.Length
        };
    }

    internal void BeginPhase(string name)
    {
        FinishPhase();
        phase = name;
    }

    internal void AddGeneratorTimings(GeneratorDriverTimingInfo timing)
    {
        generatorDriverMilliseconds = generatorDriverMilliseconds.GetValueOrDefault() + timing.ElapsedTime.TotalMilliseconds;
        foreach (var generator in timing.GeneratorTimes)
            generators.Add(new(generator.Generator.GetGeneratorType().FullName ?? generator.Generator.GetType().Name,
                generator.ElapsedTime.TotalMilliseconds));
    }

    internal IDisposable MeasureBindingStep(string name) => new BindingStep(this, name);

    internal void TryWrite(bool succeeded)
    {
        string? temporaryPath = null;
        try
        {
            clock.Stop();
            FinishPhase();
            // A malformed manifest or invalid compiler arguments have no trusted output directory.
            if (reportPath is null) return;
            var report = new
            {
                SchemaVersion = 1,
                RunId = runId,
                StartedUtc = startedUtc,
                Succeeded = succeeded,
                ElapsedMilliseconds = clock.Elapsed.TotalMilliseconds,
                LastPhase = phase,
                Phases = phases,
                Workload = workload,
                GeneratorDriverMilliseconds = generatorDriverMilliseconds,
                Generators = generators.GroupBy(generator => generator.Name).Select(group => new PhaseTiming(group.Key, group.Sum(generator => generator.Milliseconds))),
                BindingSteps = bindingSteps,
                Scope = "Managed preparation elapsed time. Generator times are nested under run-peer-generators; binding steps are nested under prepare-and-validate-bindings. Binding steps can overlap. Both include lazy semantic work. Process startup and MSBuild task checks are outside this report."
            };
            var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
            Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
            temporaryPath = reportPath + "." + runId + ".tmp";
            File.WriteAllText(temporaryPath, json, new UTF8Encoding(false));
            File.Move(temporaryPath, reportPath, overwrite: true);
        }
        catch (Exception)
        {
            // Optional diagnostics must not change compiler diagnostics, exit status, or output publication.
        }
        finally
        {
            if (temporaryPath is not null)
            {
                try { File.Delete(temporaryPath); }
                catch (Exception) { /* Best-effort diagnostic cleanup must not hide the compiler result. */ }
            }
        }
    }

    private void FinishPhase()
    {
        var elapsed = clock.Elapsed.TotalMilliseconds;
        phases.Add(new(phase, elapsed - phaseStart));
        phaseStart = elapsed;
    }

    private sealed class BindingStep(NativePreparationTimings owner, string name) : IDisposable
    {
        private readonly long started = Stopwatch.GetTimestamp();

        public void Dispose() => owner.bindingSteps.Enqueue(new(name, Stopwatch.GetElapsedTime(started).TotalMilliseconds));
    }

    private sealed record PhaseTiming(string Name, double Milliseconds);
}
