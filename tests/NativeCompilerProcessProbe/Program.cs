using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using XamlToCSharpGenerator.Build.Tasks;

namespace Wxsg.NativeCompilerProcessProbe;

public static class Program
{
    public static int Main(string[] args)
    {
        switch (args.Length, args.Length == 0 ? null : args[0])
        {
            case (4, "--verify"):
                Verify(args[1], args[2], args[3]);
                return 0;
            case (4, "--verify-in-job"):
                Directory.CreateDirectory(args[3]);
                return Resolve(args[1], args[2]).Run(args[3], 40, () => { }, Console.WriteLine,
                    "--verify", args[1], args[2], args[3]);
            case (4, "--echo"):
                Console.WriteLine($"{args[1]}|{args[2]}|{args[3]}");
                Console.Error.Write("stderr tail");
                return 17;
            case (3, "--parent"):
                return StartDescendant(args[1], args[2]);
            case (2, "--descendant"):
                WriteIdentity(Path.Combine(args[1], "descendant.pid"));
                Console.WriteLine("descendant ready");
                Thread.Sleep(TimeSpan.FromSeconds(25));
                return 0;
            case (2, "--sibling"):
                WriteIdentity(Path.Combine(args[1], "sibling.pid"));
                return SpinWait.SpinUntil(() => File.Exists(Path.Combine(args[1], "sibling.release")), 15_000) ? 0 : 1;
            default:
                throw new ArgumentException("Invalid Native compiler process probe arguments.");
        }
    }

    // Can also be called from an inline task hosted by desktop MSBuild.
    public static void Verify(string host, string worker, string root)
    {
        var launch = Resolve(host, worker);
        Directory.CreateDirectory(root);

        var lines = new List<string>();
        var exit = launch.Run(root, 10, () => { }, lines.Add, "--echo", "has spaces", "", "a\"b\\");
        Require(exit == 17 && lines.Count == 2 && lines.Contains("has spaces||a\"b\\") && lines.Contains("stderr tail"),
            "The launcher did not preserve exit code, arguments, stdout and the unterminated stderr line.");

        VerifyNoReverseInheritance(host, worker, Path.Combine(root, "unrelated launch"));

        var timeoutRoot = Path.Combine(root, "timeout");
        Directory.CreateDirectory(timeoutRoot);
        var parent = Path.Combine(timeoutRoot, "parent.pid");
        var descendant = Path.Combine(timeoutRoot, "descendant.pid");
        var observedOrphan = false;
        var clock = Stopwatch.StartNew();
        try
        {
            _ = launch.Run(timeoutRoot, 4, () =>
            {
                if (File.Exists(parent) && File.Exists(descendant) && !IsAlive(parent) && IsAlive(descendant))
                    observedOrphan = true;
            }, _ => { }, "--parent", timeoutRoot, "exit");
            throw new InvalidOperationException("Inherited stdout did not hold the launch open until its deadline.");
        }
        catch (TimeoutException) { }
        Require(observedOrphan && clock.Elapsed < TimeSpan.FromSeconds(8),
            "The probe did not observe a live descendant after its host exited within the bounded timeout.");
        Require(SpinWait.SpinUntil(() => !IsAlive(descendant), 3_000), "The exited host's descendant survived the timeout.");

        var cancelRoot = Path.Combine(root, "cancellation");
        Directory.CreateDirectory(cancelRoot);
        parent = Path.Combine(cancelRoot, "parent.pid");
        descendant = Path.Combine(cancelRoot, "descendant.pid");
        var siblingIdentity = Path.Combine(cancelRoot, "sibling.pid");
        var siblingRelease = Path.Combine(cancelRoot, "sibling.release");
        var sibling = Task.Run(() => launch.Run(cancelRoot, 15, () => { }, _ => { }, "--sibling", cancelRoot));
        using var cancellation = new CancellationTokenSource();
        try
        {
            try
            {
                _ = launch.Run(cancelRoot, 10, () =>
                {
                    if (File.Exists(parent) && File.Exists(descendant) && File.Exists(siblingIdentity) &&
                        IsAlive(parent) && IsAlive(descendant) && IsAlive(siblingIdentity))
                        cancellation.Cancel();
                    cancellation.Token.ThrowIfCancellationRequested();
                }, _ => { }, "--parent", cancelRoot, "wait");
                throw new InvalidOperationException("The cancellation probe did not cancel.");
            }
            catch (OperationCanceledException error) when (error.CancellationToken == cancellation.Token) { }

            Require(SpinWait.SpinUntil(() => !IsAlive(parent) && !IsAlive(descendant), 3_000),
                "The canceled compiler host or its descendant survived.");
            Require(IsAlive(siblingIdentity), "The independently launched sibling was terminated.");
        }
        finally
        {
            File.WriteAllText(siblingRelease, "");
            Require(sibling.GetAwaiter().GetResult() == 0, "The independently launched sibling did not complete.");
        }

        Console.WriteLine("Native process probe passed: arguments and streams, exited-parent timeout, cancellation, and bidirectional handle isolation.");
    }

    private static void VerifyNoReverseInheritance(string host, string worker, string root)
    {
        Directory.CreateDirectory(root);
        // Check the actual pipe allocation boundary, then start a deliberately broad
        // .NET Process.Start while the launcher still owns both local endpoints.
        var windows = typeof(NativeCompilerLaunch).GetNestedType("WindowsProcess", BindingFlags.NonPublic)!;
        var openOutput = windows.GetMethod("OpenOutput", BindingFlags.Static | BindingFlags.NonPublic)!;
        var arguments = new object?[] { null };
        using var reader = (SafeFileHandle)openOutput.Invoke(null, arguments)!;
        using var writer = (SafeFileHandle)arguments[0]!;
        var info = new ProcessStartInfo(host, NativeCompilerLaunch.QuoteWindowsArgument(worker) +
            " --sibling " + NativeCompilerLaunch.QuoteWindowsArgument(root))
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true
        };
        using var unrelated = Process.Start(info) ?? throw new InvalidOperationException("Could not start the unrelated probe child.");
        var release = Path.Combine(root, "sibling.release");
        try
        {
            writer.Dispose();
            Require(SpinWait.SpinUntil(() => File.Exists(Path.Combine(root, "sibling.pid")), 5_000),
                "The unrelated process did not start.");
            using var stream = new FileStream(reader, FileAccess.Read);
            var eof = Task.Run(stream.ReadByte);
            Require(eof.Wait(2000) && eof.Result == -1 && !unrelated.HasExited,
                "The unrelated process inherited a launcher pipe writer and held the stream open.");
        }
        finally
        {
            File.WriteAllText(release, "");
            Require(unrelated.WaitForExit(5000) && unrelated.ExitCode == 0,
                "The unrelated process did not exit on release.");
        }
    }

    private static NativeCompilerLaunch Resolve(string host, string worker) =>
        NativeCompilerLaunch.Resolve(worker, "", host, "false");

    private static int StartDescendant(string root, string lifetime)
    {
        WriteIdentity(Path.Combine(root, "parent.pid"));
        using var current = Process.GetCurrentProcess();
        var worker = typeof(Program).Assembly.Location;
        // Redirecting stdin lets this child keep the parent's existing stdout
        // and stderr pipe handles through the ordinary .NET subprocess path.
        var info = new ProcessStartInfo(current.MainModule!.FileName!,
            NativeCompilerLaunch.QuoteWindowsArgument(worker) + " --descendant " + NativeCompilerLaunch.QuoteWindowsArgument(root))
        {
            WorkingDirectory = root, UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true
        };
        using var child = Process.Start(info) ?? throw new InvalidOperationException("Could not start the probe descendant.");
        Require(SpinWait.SpinUntil(() => File.Exists(Path.Combine(root, "descendant.pid")), 5_000),
            "Probe descendant did not start.");
        if (lifetime == "wait") Thread.Sleep(TimeSpan.FromSeconds(25));
        return 0;
    }

    private static void WriteIdentity(string path)
    {
        using var process = Process.GetCurrentProcess();
        var pending = path + ".pending";
        File.WriteAllText(pending, process.Id.ToString(CultureInfo.InvariantCulture) + "\n" +
            process.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
        File.Move(pending, path);
    }

    private static bool IsAlive(string path)
    {
        var identity = File.ReadAllLines(path);
        try
        {
            using var process = Process.GetProcessById(int.Parse(identity[0], CultureInfo.InvariantCulture));
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks ==
                long.Parse(identity[1], CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
