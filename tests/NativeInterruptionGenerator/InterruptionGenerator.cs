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
        var waitAfterCancellation = lines.Length == 4 && lines[3] == "wait-after-cancellation";
        if ((lines.Length != 3 && !waitAfterCancellation) || string.IsNullOrWhiteSpace(lines[0]))
            throw new InvalidOperationException("Expected phase, signal path, release path and an optional wait-after-cancellation control.");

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
            WaitAfterCancellation = waitAfterCancellation,
            CompilerAssembly = Path.GetFullPath(compiler),
            GeneratorModuleVersionId = typeof(InterruptionGenerator).Assembly.ManifestModule.ModuleVersionId.ToString("D")
        });
        WriteReceipt(signal, record);
        var elapsed = Stopwatch.StartNew();
        try
        {
            WaitForRelease(release, elapsed, context.CancellationToken);
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) => WriteReceipt(signal + ".managed-exit", record);
            WriteReceipt(signal + ".canceled", record);
            if (waitAfterCancellation)
                WaitForRelease(release, elapsed, CancellationToken.None);
            throw;
        }
    }

    private static void WriteReceipt(string path, string record)
    {
        var pending = path + ".writing";
        File.WriteAllText(pending, record);
        File.Move(pending, path);
    }

    private static void WaitForRelease(string release, Stopwatch elapsed, CancellationToken cancellation)
    {
        while (!File.Exists(release))
        {
            cancellation.ThrowIfCancellationRequested();
            if (elapsed.Elapsed > TimeSpan.FromSeconds(120))
                throw new TimeoutException("Native interruption test was not released within 120 seconds.");
            cancellation.WaitHandle.WaitOne(25);
        }

        cancellation.ThrowIfCancellationRequested();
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
