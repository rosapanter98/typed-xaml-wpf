using System.Diagnostics;
using System.Text.Json;
using Microsoft.CodeAnalysis;

namespace Wxsg.NativeInterruptionGenerator;

/// <summary>A bounded Native-host pause used only by the installed-package interruption test.</summary>
[Generator]
public sealed class InterruptionGenerator : ISourceGenerator
{
    public void Initialize(GeneratorInitializationContext context) { }

    public void Execute(GeneratorExecutionContext context)
    {
        const string compilerName = "XamlToCSharpGenerator.Native.WPF.Compiler.dll";
        var compiler = Environment.GetCommandLineArgs().FirstOrDefault(argument =>
            Path.GetFileName(argument).Equals(compilerName, StringComparison.OrdinalIgnoreCase));
        // Csc also discovers this peer. Never pause ordinary compilation or a compiler server.
        if (compiler is null) return;

        var request = context.AdditionalFiles.SingleOrDefault(file =>
            Path.GetFileName(file.Path).Equals("wxsg-interruption.request", StringComparison.Ordinal));
        var text = request?.GetText(context.CancellationToken)?.ToString();
        if (string.IsNullOrWhiteSpace(text)) return;
        var lines = text.Replace("\r", "").TrimEnd('\n').Split('\n');
        if (lines.Length != 3 || string.IsNullOrWhiteSpace(lines[0]))
            throw new InvalidOperationException("Expected phase, signal path and release path.");

        var root = Path.GetDirectoryName(Path.GetFullPath(request!.Path))! + Path.DirectorySeparatorChar;
        var signal = CheckedPath(lines[1].Replace("{pid}", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), root);
        var release = CheckedPath(lines[2], root);
        if (signal.Equals(release, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Signal and release must be distinct.");
        using var process = Process.GetCurrentProcess();
        var record = JsonSerializer.Serialize(new
        {
            Phase = lines[0],
            ProcessId = Environment.ProcessId,
            StartTimeUtcTicks = process.StartTime.ToUniversalTime().Ticks,
            CompilerAssembly = Path.GetFullPath(compiler),
            GeneratorModuleVersionId = typeof(InterruptionGenerator).Assembly.ManifestModule.ModuleVersionId.ToString("D")
        });
        // Parent observes a complete signal, not a partially written JSON document.
        var pending = signal + ".writing";
        File.WriteAllText(pending, record);
        File.Move(pending, signal);
        var elapsed = Stopwatch.StartNew();
        while (!File.Exists(release))
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (elapsed.Elapsed > TimeSpan.FromSeconds(120))
                throw new TimeoutException("Native interruption test was not released within 120 seconds.");
            context.CancellationToken.WaitHandle.WaitOne(25);
        }
        context.CancellationToken.ThrowIfCancellationRequested();
    }

    private static string CheckedPath(string path, string root)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("Gate paths must be absolute.");
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Gate paths must belong to the test request directory.");
        return full;
    }
}
