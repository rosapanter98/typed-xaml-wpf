using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TypedXaml.Wpf.Build.Tasks;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private static async Task<int> WatchExpressionsAsync(string[] args, CancellationToken token)
    {
        if (args is not (["watch", _] or ["watch", _, "--check"] or ["watch", _, "--session", _]) || !OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine(ToolHelp.For(args));
            return 2;
        }
        if (!args[1].EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || !File.Exists(args[1]))
        {
            Console.Error.WriteLine("Pass the path to an existing WPF executable .csproj. Run dotnet typed-xaml watch --help for examples.");
            return 2;
        }

        var project = Path.GetFullPath(args[1]);
        var checkOnly = args.Length == 3;
        var temporary = args.Length < 4;
        var requested = temporary ? Path.GetTempPath() : args[3];
        if (!Path.IsPathFullyQualified(requested) || !temporary && Path.Exists(requested))
        {
            Console.Error.WriteLine("Choose a new absolute session directory outside the project.");
            return 2;
        }

        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(requested));
        var targets = Path.Combine(AppContext.BaseDirectory, "ExpressionHotReload", "Watch.targets");
        var source = Path.GetDirectoryName(project)!;
        if (Inside(source, folder) || Inside(ResolveDirectory(source), ResolveDirectory(folder)) ||
            new[] { project, targets, folder }.Any(p => p.IndexOfAny([';', ',', '\'', '%']) >= 0 || p.Contains("$(")))
        {
            Console.Error.WriteLine("Choose a separate session directory outside the project and paths without MSBuild separators.");
            return 2;
        }
        if (!File.Exists(targets) || !File.Exists(Path.Combine(Path.GetDirectoryName(targets)!, "ExpressionRefresh.cs")))
            throw new InvalidOperationException("The installed tool is missing its expression watch files.");

        await CheckWatchHostAsync(project, token);
        using var scratch = temporary ? new ToolRun(folder) : null;
        var session = scratch?.Workspace ?? folder;
        if (!temporary)
        {
            // Claim the requested name atomically. Another watcher can launch
            // or a directory can appear while MSBuild evaluates the project.
            var parent = Directory.GetParent(session)!;
            var stage = Directory.CreateDirectory(Path.Combine(parent.FullName, ".typed-xaml-" + Guid.NewGuid().ToString("N")));
            try { Directory.Move(stage.FullName, session); }
            catch
            {
                stage.Delete();
                throw;
            }
        }
        Directory.CreateDirectory(Path.Combine(session, "managed"));
        using var lease = new FileStream(Path.Combine(session, "watching.lock"), FileMode.CreateNew, FileAccess.Write,
            FileShare.Read, 1, FileOptions.DeleteOnClose);
        var watch = new ExpressionWatch(project, session, targets);
        if (checkOnly)
        {
            await watch.CheckAsync(token);
            return 0;
        }
        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var stop = new FileSystemWatcher(session, "stop.txt");
        stop.Created += (_, _) => stopped.Cancel();
        stop.Renamed += (_, _) => stopped.Cancel();
        stop.EnableRaisingEvents = true;
        Console.WriteLine($"Expression watch session: {session}");
        try
        {
            await watch.RunAsync(stopped.Token);
        }
        catch (OperationCanceledException) when (stopped.IsCancellationRequested && !token.IsCancellationRequested) { }
        return 0;
    }

    private static bool Inside(string root, string path) =>
        string.Equals(root, path, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string ResolveDirectory(string path)
    {
        // A fresh child of a junction can still put both output trees inside
        // the app and feed generated sources back into its default globs.
        var current = Path.GetPathRoot(path)!;
        foreach (var segment in path[current.Length..].Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            var directory = new DirectoryInfo(current);
            if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0 &&
                directory.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                current = target.FullName;
        }
        return current;
    }

    private static async Task CheckWatchHostAsync(string project, CancellationToken token)
    {
        var start = CreateSdkStart(project);
        start.RedirectStandardOutput = true;
        foreach (var option in new[] { "msbuild", project, "-nologo", "-nr:false", "-p:Configuration=Debug",
            "-getProperty:UseWPF,TargetFrameworks,TargetFrameworkIdentifier,TargetFrameworkVersion,OutputType,CustomBeforeMicrosoftCommonTargets,MSBuildExtensionsPath,MSBuildToolsVersion" })
            start.ArgumentList.Add(option);
        using var sdk = Process.Start(start) ?? throw new InvalidOperationException("Could not start the .NET SDK.");
        var output = sdk.StandardOutput.ReadToEndAsync(token);
        await WaitForSdkAsync(sdk, token);
        if (sdk.ExitCode != 0) throw new InvalidOperationException("The SDK could not evaluate this project. " + await output);
        using var result = JsonDocument.Parse(await output);
        string Property(string name) => result.RootElement.GetProperty("Properties").GetProperty(name).GetString() ?? "";
        var hook = Property("CustomBeforeMicrosoftCommonTargets");
        var expected = Path.Combine(Property("MSBuildExtensionsPath"), "v" + Property("MSBuildToolsVersion"),
            "Custom.Before.Microsoft.Common.targets");
        if (hook.Length != 0 && !string.Equals(Path.GetFullPath(hook, Path.GetDirectoryName(project)!), expected,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expression watch cannot replace an existing CustomBeforeMicrosoftCommonTargets hook.");
        if (Property("TargetFrameworks").Length != 0 || Property("TargetFrameworkIdentifier") != ".NETCoreApp" ||
            Property("TargetFrameworkVersion") != "v10.0" || !Property("UseWPF").Equals("true", StringComparison.OrdinalIgnoreCase) ||
            Property("OutputType").ToLowerInvariant() is not ("exe" or "winexe"))
            throw new InvalidOperationException("Expression Hot Reload requires a single-target .NET 10 WPF executable.");
    }

    [GeneratedRegex(@"(?ms)^#if !TYPED_XAML_EXTERNAL_EXPRESSIONS\r?\n(?<members>.*?)^#endif\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex ExpressionBlock();

    private sealed class ExpressionWatch(string project, string session, string targets)
    {
        private sealed record Snapshot(string Source, string[] Contract, Dictionary<string, string?> Authored)
        {
            public bool IsCurrent() => Authored.All(input => Fingerprint(input.Key) == input.Value);

            public bool CompatibleWith(Snapshot initial) => Contract.SequenceEqual(initial.Contract) &&
                Authored.Count == initial.Authored.Count && Authored.All(pair =>
                    initial.Authored.TryGetValue(pair.Key, out var hash) &&
                    (pair.Key.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || hash == pair.Value));
        }
        private readonly string root = Path.GetDirectoryName(project)!;
        private readonly string capture = Path.Combine(session, "capture");
        private readonly string liveSource = Path.Combine(session, "managed", "Expressions.cs");
        private readonly string ready = Path.Combine(session, "ready.txt");

        public async Task CheckAsync(CancellationToken token)
        {
            var decisions = new List<string>();
            var snapshot = await CaptureAsync(token, decisions: decisions);
            if (!snapshot.IsCurrent())
                throw new InvalidDataException("A project input changed during the check. Run watch --check again.");
            foreach (var site in decisions) Console.WriteLine(site);
            if (decisions.Count > 0)
            {
                var eligible = decisions.Count(s => s.Contains("): Eligible.", StringComparison.Ordinal));
                Console.WriteLine($"Eligible expressions: {eligible}. Rebuild required: {decisions.Count - eligible}. The app was not started.");
            }
            else if (snapshot.Source.Contains("__TypedXamlEvaluate_", StringComparison.Ordinal))
                Console.WriteLine("Eligible expressions found. Update TypedXaml.Wpf to 3.11 or newer for file and line details.");
            else
                Console.WriteLine("No eligible Debug expressions. See the expression Hot Reload guide.");
        }

        public async Task RunAsync(CancellationToken token)
        {
            using var changes = new ExpressionChanges(root);
            var initial = await CaptureAsync(token);
            var sdk = CreateSdkStart(project);
            foreach (var option in new[] { "msbuild", Path.Combine(Path.GetDirectoryName(targets)!, "WatchSession.proj"),
                "-nologo", "-verbosity:quiet", "-m:1", "-nr:false", "-t:Run" })
                sdk.ArgumentList.Add(option);
            Settings(sdk, live: false);
            await using var builds = new WatchBuildSession(sdk);
            changes.IncludeLinkedInputs(initial.Authored.Keys);
            CheckStartup();
            var original = Publish(initial.Source);
            using var running = CancellationTokenSource.CreateLinkedTokenSource(token);
            var start = CreateSdkStart(project);
            foreach (var arg in new[] { "watch", "--non-interactive", "--quiet", "--project", project, "run", "--no-launch-profile" })
                start.ArgumentList.Add(arg);
            Settings(start, live: true);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start dotnet watch.");
            var monitor = MonitorAsync();
            try
            {
                await ConfirmAsync(ready, original, original, running.Token);
                CheckStartup();
                Console.WriteLine("Watching expressions. Save a XAML file or press Ctrl+C to stop.");
                await WatchAsync(changes, builds, initial, original, running.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && process.HasExited)
            {
                throw new InvalidOperationException($"dotnet watch exited with code {process.ExitCode}. Start a fresh session.");
            }
            finally
            {
                running.Cancel();
                await monitor;
            }

            void CheckStartup()
            {
                if (!initial.IsCurrent() || changes.Pending)
                    throw new InvalidOperationException("Rebuild required. A source changed during startup. Start a fresh session.");
            }

            async Task MonitorAsync()
            {
                try { await WaitForSdkAsync(process, running.Token); }
                catch (OperationCanceledException) when (running.IsCancellationRequested) { }
                finally { running.Cancel(); }
            }
        }

        private async Task WatchAsync(ExpressionChanges changes, WatchBuildSession builds, Snapshot initial, string original, CancellationToken token)
        {
            var inputs = initial.Authored;
            var observed = new Dictionary<string, string?>(inputs, StringComparer.OrdinalIgnoreCase);
            var accepted = initial.Source;
            var retry = false;
            while (true)
            {
                var touched = await changes.NextAsync(token);
                Snapshot candidate;
                try
                {
                    var updates = touched.ToDictionary(path => path, Fingerprint, StringComparer.OrdinalIgnoreCase);
                    var unchanged = updates.All(change => observed.GetValueOrDefault(change.Key) == change.Value);
                    if (unchanged && !retry)
                    {
                        Console.WriteLine("No expression changes.");
                        continue;
                    }
                    retry = false;
                    foreach (var update in updates) observed[update.Key] = update.Value;
                    // The watcher also sees excluded files such as IDE output in obj.
                    // Only a fresh capture can distinguish those from new project items.
                    if (observed.Any(pair => !pair.Key.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) &&
                        inputs.TryGetValue(pair.Key, out var initialHash) && initialHash != pair.Value))
                    {
                        Console.WriteLine("Rebuild required. A project or C# input changed. Restore it or start a fresh session.");
                        continue;
                    }
                    // Keep graph changes and referenced projects on the normal SDK
                    // path. Only an edit to an already captured page can reuse restore.
                    var pageOnly = touched.All(p => inputs.ContainsKey(p) && p.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                        && !inputs.Keys.Any(p => !string.Equals(p, project, StringComparison.OrdinalIgnoreCase) &&
                            p.EndsWith("proj", StringComparison.OrdinalIgnoreCase));
                    candidate = await CaptureAsync(token, pageOnly ? builds : null);
                    if (!candidate.IsCurrent() || changes.Pending)
                    {
                        // Retry once for late notifications of identical bytes.
                        // A target that rewrites an input on every build must not spin.
                        if (unchanged)
                            Console.WriteLine("Rebuild required. A source kept changing during compilation.");
                        else
                        {
                            retry = true;
                            changes.Retry(touched);
                        }
                        continue;
                    }
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    Console.WriteLine(error.Message);
                    continue;
                }
                if (!candidate.CompatibleWith(initial))
                {
                    Console.WriteLine("Rebuild required. A binding input, option or generated output changed. The live evaluator was left intact.");
                    continue;
                }
                if (candidate.Source == accepted)
                {
                    Console.WriteLine("No expression changes.");
                    continue;
                }

                token.ThrowIfCancellationRequested();
                var revision = Publish(candidate.Source);
                Console.WriteLine("Expression update submitted.");
                await ConfirmAsync(Path.Combine(session, "applied.txt"), revision, original, token);
                accepted = candidate.Source;
                Console.WriteLine("Expression update applied.");
            }
        }

        private async Task ConfirmAsync(string file, string revision, string original, CancellationToken token)
        {
            var limit = file == ready ? TimeSpan.FromMinutes(2) : TimeSpan.FromSeconds(30);
            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < limit)
            {
                token.ThrowIfCancellationRequested();
                if (File.Exists(ready) && NativeInputFile.ReadAllText(ready) != original)
                    throw new InvalidOperationException("Rebuild required. The application restarted during expression watch.");
                if (File.Exists(file) && NativeInputFile.ReadAllText(file) == revision) return;
                await Task.Delay(120, token);
            }
            throw new InvalidOperationException("Rebuild required. The runtime did not confirm this revision. Start a fresh session.");
        }

        private void Settings(ProcessStartInfo start, bool live)
        {
            start.Environment["CustomBeforeMicrosoftCommonTargets"] = targets;
            start.Environment["TypedXamlWatchProject"] = project;
            start.Environment["TypedXamlWatchRoot"] = session;
            start.Environment["TypedXamlWatchAck"] = "true";
            start.Environment["TypedXamlWatchCheck"] = "false";
            start.Environment["TypedXamlWatchLive"] = live ? "true" : "false";
            start.Environment["ArtifactsPath"] = Path.Combine(session, live ? "live" : "capture");
            start.Environment["RestoreLockedMode"] = "true";
            start.Environment["RestoreForceEvaluate"] = "false";
            start.Environment["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"] = "false";
            start.Environment["DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER"] = "1";
        }

        private async Task<Snapshot> CaptureAsync(CancellationToken token, WatchBuildSession? builds = null,
            List<string>? decisions = null)
        {
            var inputs = Path.Combine(session, "inputs.txt");
            var authored = Path.Combine(session, "authored.txt");
            void ResetCapture()
            {
                File.WriteAllText(inputs, "");
                File.WriteAllText(authored, "");
            }
            if (builds != null) ResetCapture();
            if (builds == null || !await builds.TryBuildAsync(token))
            {
                // A failed SDK child can leave a complete but unacknowledged
                // contract behind. Never associate it with its replacement.
                ResetCapture();
                var start = CreateBuildStart(project, capture,
                    ["-c", "Debug", "-clp:NoSummary", $"-p:CustomBeforeMicrosoftCommonTargets={targets}"]);
                Settings(start, live: false);
                if (decisions != null) start.Environment["TypedXamlWatchCheck"] = "true";
                using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the .NET SDK.");
                await WaitForSdkAsync(process, token);
                if (process.ExitCode != 0)
                    throw new InvalidDataException("The candidate did not compile. The running evaluator was left intact.");
            }

            var sources = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in File.ReadLines(authored))
            {
                if (entry.Length < 66 || entry[64] != '|' || !Path.IsPathFullyQualified(entry[65..]))
                    throw new InvalidDataException("Rebuild required. Invalid authored input record.");
                var path = Path.GetFullPath(entry[65..]);
                if (!Inside(session, path)) sources[path] = entry[..64];
            }
            var methods = new StringBuilder("#nullable disable\n");
            var contract = new List<string>();
            foreach (var path in File.ReadLines(inputs).OrderBy(Path.GetFileName, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) throw new InvalidDataException("Rebuild required. Missing watch input.");
                var generated = Inside(capture, Path.GetFullPath(path));
                string hash;
                if (generated && path.EndsWith(".native-bindings.g.cs", StringComparison.Ordinal))
                {
                    var text = NativeInputFile.ReadAllText(path);
                    if (decisions != null)
                    {
                        const string prefix = "// Typed XAML watch: ";
                        using var reader = new StringReader(text);
                        while (reader.ReadLine() is { } line)
                            if (line.StartsWith(prefix, StringComparison.Ordinal)) decisions.Add(line[prefix.Length..]);
                    }
                    var match = ExpressionBlock().Match(text);
                    if (match.Success)
                    {
                        methods.Append(match.Groups["members"].Value);
                        text = text.Remove(match.Index, match.Length);
                    }
                    hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
                }
                else hash = Fingerprint(path) ?? throw new InvalidDataException("Rebuild required. A watch input disappeared.");
                // Generated output folders are content addressed. Ordinary XAML
                // paths are part of the contract even when file bytes are equal.
                contract.Add((generated ? Path.GetFileName(path) : Path.GetRelativePath(root, path)) + "/" + hash);
            }
            var source = methods.ToString();
            if (!sources.ContainsKey(project) || contract.Count == 0)
                throw new InvalidDataException("Rebuild required. The SDK did not capture the project inputs.");
            if (decisions == null && !source.Contains("__TypedXamlEvaluate_", StringComparison.Ordinal))
                throw new InvalidDataException("Rebuild required. No eligible Debug expressions. See the expression Hot Reload guide.");
            return new Snapshot(source, contract.ToArray(), sources);
        }

        private string Publish(string source)
        {
            var revision = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var temporary = Path.Combine(session, "Expressions.tmp");
            File.WriteAllText(temporary, source + "\nnamespace TypedXaml.Wpf.HotReload { internal sealed partial class ExpressionRefresh {" +
                " static partial void ReadRevision(ref string revision) { revision = \"" + revision + "\"; } } }\n");
            File.Move(temporary, liveSource, overwrite: true);
            return revision;
        }

        private static string? Fingerprint(string path)
        {
            if (!File.Exists(path)) return null;
            using var stream = NativeInputFile.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
    }
}
