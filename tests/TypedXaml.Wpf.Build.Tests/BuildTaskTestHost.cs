using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace TypedXaml.Wpf.Build.Tests;

internal static class BuildTaskTestHost
{
    public static Task<(int ExitCode, string Text)> Run(string projectPath, string target) =>
        Run(projectPath, target, Array.Empty<string>());

    public static async Task<(int ExitCode, string Text)> Run(string projectPath, string target, params string[] extraArguments)
    {
        var startup = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(projectPath)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "msbuild", projectPath, "-nologo", "-nodeReuse:false", "-target:" + target, "-verbosity:normal" })
            startup.ArgumentList.Add(argument);
        foreach (var argument in extraArguments)
            startup.ArgumentList.Add(argument);
        using var process = Process.Start(startup)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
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
        return (process.ExitCode, await stdout + await stderr);
    }
}
