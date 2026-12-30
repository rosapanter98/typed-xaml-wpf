using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private static async Task<int> VerifyBindingsAsync(string[] args, CancellationToken token)
    {
        var json = args.Contains("--json", StringComparer.Ordinal);
        string? scenario = null, scratch = null, framework = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 2; i < args.Length; i++)
        {
            var option = args[i];
            if (!seen.Add(option)) return Invalid("invalid-options");
            if (option == "--json") continue;
            if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith('-'))
                return Invalid("invalid-options");
            switch (option)
            {
                case "--scenario": scenario = args[i]; break;
                case "--scratch": scratch = args[i]; break;
                case "--framework": framework = args[i]; break;
                default: return Invalid("invalid-options");
            }
        }
        if (!OperatingSystem.IsWindows() || args.Length < 2 ||
            !args[1].EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || !File.Exists(args[1]))
            return Invalid("invalid-project");
        if (scenario?.StartsWith("global::", StringComparison.Ordinal) == true) scenario = scenario["global::".Length..];
        if (scenario is null || scenario.Length > 1024 ||
            !Regex.IsMatch(scenario, @"\A[\p{L}_][\w]*(?:[.+][\p{L}_][\w]*)*\.[\p{L}_][\w]*\z",
                RegexOptions.NonBacktracking))
            return Invalid("invalid-scenario");
        if (framework is not null && !ValidFramework(framework)) return Invalid("invalid-framework");
        var project = Path.GetFullPath(args[1]);
        scratch ??= Path.GetTempPath();
        if (!Directory.Exists(scratch)) return Invalid("invalid-scratch");
        scratch = Path.TrimEndingDirectorySeparator(Path.GetFullPath(scratch));
        var folder = Path.GetDirectoryName(project)!;
        if (Inside(folder, scratch) || Inside(ResolveDirectory(folder), ResolveDirectory(scratch)) ||
            !scratch.Equals(ResolveDirectory(scratch), StringComparison.OrdinalIgnoreCase) ||
            new[] { scratch, project }.Any(p => p.IndexOfAny([';', ',', '\'', '%']) >= 0 || p.Contains("$(") || p.Contains("@(")))
            return Invalid("invalid-scratch");

        var nonce = Guid.NewGuid().ToString("N");
        var results = new VerifyResults(scenario, nonce);
        var mode = "project";
        try
        {
            using var workspace = new ToolRun(scratch);
            var root = workspace.Workspace;
            var settings = (await QueryAsync(project, Path.Combine(root, "evaluate"), null, null)).GetProperty("Properties");
            var declared = settings.GetProperty("TargetFrameworks").GetString();
            if (string.IsNullOrWhiteSpace(declared)) declared = settings.GetProperty("TargetFramework").GetString();
            var frameworks = (declared ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (framework is null && frameworks.Length != 1) return Invalid("specify-framework");
            framework ??= frameworks[0];
            if (!ValidFramework(framework) || !frameworks.Contains(framework, StringComparer.OrdinalIgnoreCase))
                return Invalid("invalid-framework");

            // Prove both entry points before running either mode. Hold read leases so
            // neither build or scenario can replace the other's DLL between checks.
            using var baseline = await BuildAsync("baseline", direct: false);
            using var direct = await BuildAsync("direct", direct: true);
            await RunAsync("baseline", baseline);
            await RunAsync("direct", direct);

            async Task<FileStream> BuildAsync(string name, bool direct)
            {
                mode = name;
                var build = Path.Combine(root, name);
                await CheckOutputsAsync(build, direct);
                var props = (await QueryAsync(project, build, direct, framework, compile: true)).GetProperty("Properties");
                if (!VerifyHost.Matches(props, framework, direct)) throw new VerificationException("unsupported-host");
                var path = props.GetProperty("TargetPath").GetString();
                if (path is null || !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                    !VerifyHost.IsIsolatedFile(build, path)) throw new VerificationException("unsafe-output");
                var assembly = File.OpenRead(path);
                try
                {
                    if (!VerifyHost.IsScenarioHost(assembly)) throw new VerificationException("wrong-entry-point");
                    return assembly;
                }
                catch
                {
                    assembly.Dispose();
                    throw;
                }
            }

            // A child project can also hardcode OutputPath or redirect obj away from
            // ArtifactsPath. Check the evaluated paths before invoking restore or build.
            async Task CheckOutputsAsync(string build, bool direct)
            {
                var pending = new Queue<(string File, string? Target)>();
                var seenProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                pending.Enqueue((project, framework));
                while (pending.TryDequeue(out var item))
                {
                    if (!seenProjects.Add(item.File + "|" + item.Target)) continue;
                    var evaluated = await QueryAsync(item.File, build, direct, item.Target);
                    var plan = evaluated.GetProperty("Properties");
                    if (item.File == project && !VerifyHost.SupportsProject(plan, framework))
                        throw new VerificationException("unsupported-project");
                    if (item.Target is null && string.IsNullOrEmpty(plan.GetProperty("TargetFramework").GetString()))
                    {
                        var targets = (plan.GetProperty("TargetFrameworks").GetString() ?? "")
                            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        if (targets.Length == 0 || !targets.All(ValidFramework)) throw new VerificationException("unsupported-reference");
                        foreach (var target in targets) pending.Enqueue((item.File, target));
                        continue;
                    }
                    foreach (var key in new[] { "TargetPath", "IntermediateOutputPath", "MSBuildProjectExtensionsPath" })
                        if (!VerifyHost.InsideBuild(build, plan.GetProperty(key).GetString()))
                            throw new VerificationException("unsafe-output");
                    foreach (var reference in evaluated.GetProperty("Items").GetProperty("ProjectReference").EnumerateArray())
                    {
                        if (ProjectHookChecks.HasReferenceOverride(reference, "ArtifactsPath", "UseArtifactsOutput",
                            "OutputPath", "BaseOutputPath", "OutDir", "TargetPath", "IntermediateOutputPath",
                            "BaseIntermediateOutputPath", "MSBuildProjectExtensionsPath", "RestoreOutputPath"))
                            throw new VerificationException("unsafe-output");
                        var file = reference.GetProperty("FullPath").GetString();
                        if (file is null || !Path.IsPathFullyQualified(file) ||
                            Path.GetDirectoryName(file) is not { } dir || Inside(dir, root) ||
                            Inside(ResolveDirectory(dir), ResolveDirectory(root)))
                            throw new VerificationException("unsupported-reference");
                        pending.Enqueue((file, null));
                    }
                }
            }

            async Task<JsonElement> QueryAsync(string file, string artifacts, bool? direct, string? target, bool compile = false)
            {
                var start = CreateSdkStart(project);
                foreach (var arg in new[] { "msbuild", file, "-nologo", "-v:q", "-nr:false", "-m:1",
                    "-p:Configuration=Debug", "-p:ArtifactsPath=" + artifacts })
                    start.ArgumentList.Add(arg);
                if (direct is null)
                    start.ArgumentList.Add("-getProperty:TargetFramework,TargetFrameworks");
                else
                {
                    if (compile)
                    {
                        start.ArgumentList.Add("-restore");
                        start.ArgumentList.Add("-target:Build");
                    }
                    else start.ArgumentList.Add("-getItem:ProjectReference");
                    if (target is not null) start.ArgumentList.Add("-p:TargetFramework=" + target);
                    foreach (var arg in new[] { "-p:UseSharedCompilation=false", "-p:TypedXamlVerificationProject=" + project,
                        "-p:TypedXamlBindingProfiler=true", "-p:TypedXamlDirectBindings=" + (direct.Value ? "true" : "false"),
                        "-getProperty:TargetPath,IntermediateOutputPath,MSBuildProjectExtensionsPath,TargetFramework,TargetFrameworks," +
                        "TargetFrameworkIdentifier,TargetFrameworkVersion,UsingMicrosoftNETSdk,UseWPF,OutputType,Configuration," +
                        "StartupObject,TypedXamlBindingProfiler,TypedXamlDirectBindings,_TypedXamlVerificationMode" })
                        start.ArgumentList.Add(arg);
                    if (!direct.Value) start.ArgumentList.Add("-p:TypedXamlDirectTwoWayBindings=false");
                }
                using var output = new MemoryStream();
                if (await RunPrivateAsync(start, output, TimeSpan.FromMinutes(5), token) != 0)
                    throw new VerificationException("build-failed");
                output.Position = 0;
                using var document = JsonDocument.Parse(output);
                return document.RootElement.Clone();
            }

            async Task RunAsync(string name, FileStream assembly)
            {
                mode = name;
                var path = Path.Combine(root, name + ".json");
                if (Path.Exists(path) || !VerifyHost.IsIsolatedFile(Path.Combine(root, name), assembly.Name))
                    throw new VerificationException("unsafe-output");
                var start = CreateSdkStart(assembly.Name);
                foreach (var arg in new[] { assembly.Name, scenario, path, nonce })
                    start.ArgumentList.Add(arg);
                var exit = await RunPrivateAsync(start, Stream.Null, TimeSpan.FromSeconds(90), token);
                if (!VerifyHost.IsIsolatedFile(root, path)) throw new VerificationException("missing-result");
                using var input = File.OpenRead(path);
                results.Record(name, input, exit);
            }
        }
        catch (VerificationException error) { results.Fail(mode, error.Code); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { results.Fail(mode, "timeout"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or InvalidOperationException or JsonException or KeyNotFoundException or BadImageFormatException or
            System.ComponentModel.Win32Exception)
        {
            results.Fail(mode, "verification-failed");
        }
        if (!Console.IsOutputRedirected || json) return results.Write(Console.Out, json);
        using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false), leaveOpen: true);
        return results.Write(writer, json);

        int Invalid(string code)
        {
            var invalid = new VerifyResults("", "");
            invalid.Fail("project", code);
            if (!json) Console.Error.WriteLine("Run dotnet typed-xaml verify --help for usage.");
            return invalid.Write(json ? Console.Out : Console.Error, json, failureCode: 2);
        }

        static bool ValidFramework(string value) => value.Length is > 0 and <= 128 &&
            value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-');
    }

    private sealed class VerificationException(string code) : Exception
    {
        internal string Code => code;
    }

    private static async Task<int> RunPrivateAsync(ProcessStartInfo start, Stream output, TimeSpan timeout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        start.RedirectStandardOutput = start.RedirectStandardError = start.CreateNoWindow = true;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        using var process = Process.Start(start) ?? throw new VerificationException("launch-failed");
        var stdout = CopyBoundedAsync(process.StandardOutput.BaseStream, output, ReferenceEquals(output, Stream.Null) ? long.MaxValue : 16 * 1024 * 1024, deadline.Token);
        var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
        try
        {
            await WaitForSdkAsync(process, deadline.Token);
            await Task.WhenAll(stdout, stderr);
            return process.ExitCode;
        }
        finally
        {
            try { await Task.WhenAll(stdout, stderr); }
            catch (OperationCanceledException) { }
            catch (VerificationException) { }
        }
    }

    private static async Task CopyBoundedAsync(Stream source, Stream destination, long limit, CancellationToken token)
    {
        var buffer = new byte[8192];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, token)) > 0)
        {
            total += read;
            if (total > limit) throw new VerificationException("verification-failed");
            if (!ReferenceEquals(destination, Stream.Null))
                await destination.WriteAsync(buffer.AsMemory(0, read), token);
        }
    }
}
