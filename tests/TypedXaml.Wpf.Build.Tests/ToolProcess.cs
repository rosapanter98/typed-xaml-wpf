using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace TypedXaml.Wpf.Build.Tests;

internal static class ToolProcess
{
    internal static Task<(int ExitCode, string Stdout, string Stderr)> RunToolAsync(params string[] arguments)
        => RunToolInAsync("", arguments);

    internal static async Task<(int ExitCode, string Stdout, string Stderr)> RunToolInAsync(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.Environment["DOTNET_NOLOGO"] = "true";
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "TypedXaml.Wpf.Tool.dll"));
        foreach (var arg in arguments)
            start.ArgumentList.Add(arg);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start dotnet process.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        return (process.ExitCode, await stdoutTask, await stderrTask);
    }
}
