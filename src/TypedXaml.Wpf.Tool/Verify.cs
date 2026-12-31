using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    // ArtifactsPath supplies defaults. Individual project and ProjectReference
    // overrides can still write to the source tree before the host is inspected.
    // Keep these paths aligned with the watch output checks in Watch.targets.
    private static readonly string[] VerifyOutputPaths =
    [
        "TargetPath", "IntermediateOutputPath", "MSBuildProjectExtensionsPath",
        "OutputPath", "BaseOutputPath", "OutDir", "TargetDir", "BaseIntermediateOutputPath",
        "ProjectAssetsFile", "ProjectAssetsCacheFile", "TargetRefPath", "RestoreOutputPath", "ProjectDepsFilePath", "ProjectRuntimeConfigFilePath",
        "ProjectRuntimeConfigDevFilePath", "GeneratedGlobalUsingsFile", "GeneratedAssemblyInfoFile",
        "GeneratedAssemblyInfoInputsCacheFile", "TargetFrameworkMonikerAssemblyAttributesPath",
        "GeneratedMSBuildEditorConfigFile", "DocumentationFile", "CompilerGeneratedFilesOutputPath",
        "PackageOutputPath", "PdbFile", "ErrorLog"
    ];

    private static async Task<int> VerifyBindingsAsync(string[] args, CancellationToken token)
    {
        var json = args.Contains("--json", StringComparer.Ordinal);
        string? scratch = null, framework = null, capture = null;
        var scenarios = new List<VerifyResults>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 2; i < args.Length; i++)
        {
            var option = args[i];
            if (option != "--scenario" && !seen.Add(option)) return Invalid("invalid-options");
            if (option == "--json") continue;
            if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith('-'))
                return Invalid("invalid-options");
            switch (option)
            {
                case "--scenario":
                    var scenario = args[i].StartsWith("global::", StringComparison.Ordinal) ? args[i]["global::".Length..] : args[i];
                    if (scenario.Length > 1024 ||
                        !Regex.IsMatch(scenario, @"\A[\p{L}_][\w]*(?:[.+][\p{L}_][\w]*)*\.[\p{L}_][\w]*\z",
                            RegexOptions.NonBacktracking) || !names.Add(scenario))
                        return Invalid("invalid-scenario");
                    scenarios.Add(new VerifyResults(scenario, Guid.NewGuid().ToString("N")));
                    break;
                case "--capture": capture = args[i]; break;
                case "--scratch": scratch = args[i]; break;
                case "--framework": framework = args[i]; break;
                default: return Invalid("invalid-options");
            }
        }
        if (!OperatingSystem.IsWindows() || args.Length < 2 ||
            !args[1].EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || !File.Exists(args[1]))
            return Invalid("invalid-project");
        if (scenarios.Count == 0) return Invalid("invalid-scenario");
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

        if (capture != null)
        {
            capture = Path.TrimEndingDirectorySeparator(Path.GetFullPath(capture));
            if (Path.Exists(capture) || Directory.GetParent(capture) is not { } parent || File.Exists(parent.FullName) ||
                !capture.Equals(ResolveDirectory(capture), StringComparison.OrdinalIgnoreCase) ||
                Inside(folder, capture) || Inside(ResolveDirectory(folder), capture))
                return Invalid("invalid-capture");
        }
        var mode = "project";
        var current = 0;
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
            if (capture != null)
            {
                // Atomically claim the requested name after both hosts have been
                // verified. Never merge into an existing directory.
                var parent = Directory.GetParent(capture)!;
                if (!capture.Equals(ResolveDirectory(capture), StringComparison.OrdinalIgnoreCase))
                    throw new VerificationException("invalid-capture");
                using var staging = new ToolRun(parent.FullName);
                Directory.Move(staging.Workspace, capture);
            }
            for (; current < scenarios.Count; current++)
            {
                token.ThrowIfCancellationRequested();
                var result = scenarios[current];
                await RunAsync("baseline", baseline, result);
                await RunAsync("direct", direct, result);
            }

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
                // Restore evaluates the outer project and its framework-specific
                // references, even though we only build the requested app target.
                pending.Enqueue((project, string.IsNullOrEmpty(settings.GetProperty("TargetFrameworks").GetString()) ? framework : null));
                while (pending.TryDequeue(out var item))
                {
                    if (!seenProjects.Add(item.File + "|" + item.Target)) continue;
                    var evaluated = await QueryAsync(item.File, build, direct, item.Target);
                    var plan = evaluated.GetProperty("Properties");
                    var outer = item.Target is null && string.IsNullOrEmpty(plan.GetProperty("TargetFramework").GetString());
                    if (outer)
                    {
                        var targets = (plan.GetProperty("TargetFrameworks").GetString() ?? "")
                            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        if (targets.Length == 0 || !targets.All(ValidFramework)) throw new VerificationException("unsupported-reference");
                        if (item.File == project && !targets.Contains(framework, StringComparer.OrdinalIgnoreCase))
                            throw new VerificationException("unsupported-project");
                        foreach (var target in targets) pending.Enqueue((item.File, target));
                    }
                    else if (item.File == project && (item.Target == null || item.Target.Equals(framework, StringComparison.OrdinalIgnoreCase)) &&
                        !VerifyHost.SupportsProject(plan, framework))
                        throw new VerificationException("unsupported-project");
                    foreach (var key in VerifyOutputPaths)
                    {
                        var path = plan.GetProperty(key).GetString();
                        if (string.IsNullOrEmpty(path) && (outer || key is not ("TargetPath" or "IntermediateOutputPath" or "MSBuildProjectExtensionsPath")))
                            continue;
                        if (!VerifyHost.InsideBuild(build, path)) throw new VerificationException("unsafe-output");
                    }
                    // TreatAsLocalProperty permits a project to override even
                    // command-line properties. Verify the effective values.
                    if (!string.Equals(plan.GetProperty("RestoreLockedMode").GetString(), "true", StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(plan.GetProperty("RestoreForceEvaluate").GetString(), "false", StringComparison.OrdinalIgnoreCase))
                        throw new VerificationException("unsafe-output");
                    // Locked mode keeps an existing lock immutable, but NuGet
                    // still creates a missing one when one was requested.
                    if (string.Equals(plan.GetProperty("RestorePackagesWithLockFile").GetString(), "true", StringComparison.OrdinalIgnoreCase))
                    {
                        var directory = Path.GetDirectoryName(item.File)!;
                        var path = plan.GetProperty("NuGetLockFilePath").GetString();
                        var exists = !string.IsNullOrWhiteSpace(path) ? File.Exists(Path.GetFullPath(path, directory))
                            : File.Exists(Path.Combine(directory, "packages.lock.json")) ||
                              File.Exists(Path.Combine(directory, $"packages.{Path.GetFileNameWithoutExtension(item.File)}.lock.json"));
                        if (!exists) throw new VerificationException("missing-lock-file");
                    }
                    foreach (var reference in evaluated.GetProperty("Items").GetProperty("ProjectReference").EnumerateArray())
                    {
                        // A project-specific flag can redirect even a seemingly
                        // unrelated output through a child project's Condition.
                        if (ProjectHookChecks.HasReferenceOverride(reference))
                            throw new VerificationException("unsafe-output");
                        var file = reference.GetProperty("FullPath").GetString();
                        if (file is null || !Path.IsPathFullyQualified(file) ||
                            Path.GetDirectoryName(file) is not { } dir || Inside(dir, root) ||
                            Inside(ResolveDirectory(dir), ResolveDirectory(root)))
                            throw new VerificationException("unsupported-reference");
                        if (capture != null && (Inside(dir, capture) || Inside(ResolveDirectory(dir), capture)))
                            throw new VerificationException("invalid-capture");
                        pending.Enqueue((file, null));
                    }
                }
            }

            async Task<JsonElement> QueryAsync(string file, string artifacts, bool? direct, string? target, bool compile = false)
            {
                var start = CreateSdkStart(project);
                foreach (var arg in new[] { "msbuild", file, "-nologo", "-v:q", "-nr:false", "-m:1" })
                    start.ArgumentList.Add(arg);
                // Use the same isolated paths and mode during restore. Passing
                // the app's TargetFramework to restore would force every library
                // in the graph to restore as net*-windows and break mixed TFMs.
                void Property(string value)
                {
                    start.ArgumentList.Add("-p:" + value);
                    if (compile) start.ArgumentList.Add("-restoreProperty:" + value);
                }
                Property("Configuration=Debug");
                Property("ArtifactsPath=" + artifacts);
                Property("RestoreLockedMode=true");
                Property("RestoreForceEvaluate=false");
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
                    Property("UseSharedCompilation=false");
                    Property("TypedXamlVerificationProject=" + project);
                    Property("TypedXamlBindingProfiler=true");
                    Property("TypedXamlDirectBindings=" + (direct.Value ? "true" : "false"));
                    if (!direct.Value) Property("TypedXamlDirectTwoWayBindings=false");
                    start.ArgumentList.Add("-getProperty:" + string.Join(",", VerifyOutputPaths) + ",TargetFramework,TargetFrameworks," +
                        "RestorePackagesWithLockFile,NuGetLockFilePath,RestoreLockedMode,RestoreForceEvaluate," +
                        "TargetFrameworkIdentifier,TargetFrameworkVersion,UsingMicrosoftNETSdk,UseWPF,OutputType,Configuration," +
                        "StartupObject,TypedXamlBindingProfiler,TypedXamlDirectBindings,_TypedXamlVerificationMode");
                }
                using var output = new MemoryStream();
                if (await RunPrivateAsync(start, output, TimeSpan.FromMinutes(5), token) != 0)
                    throw new VerificationException("build-failed");
                output.Position = 0;
                using var document = JsonDocument.Parse(output);
                return document.RootElement.Clone();
            }

            async Task RunAsync(string name, FileStream assembly, VerifyResults result)
            {
                mode = name;
                var key = FormattableString.Invariant($"{current + 1:000}-{name}");
                var run = Path.Combine(root, key);
                if (Path.Exists(run) || !VerifyHost.IsIsolatedFile(Path.Combine(root, name), assembly.Name))
                    throw new VerificationException("unsafe-output");
                Directory.CreateDirectory(run);
                var path = Path.Combine(run, "result.json");
                var profile = Path.Combine(run, "profile.json");
                var start = CreateSdkStart(assembly.Name);
                // Every invocation gets a new process, dispatcher, work and temp
                // directory. Only the verified build outputs are shared.
                if (scenarios.Count > 1 || capture != null)
                {
                    start.WorkingDirectory = Directory.CreateDirectory(Path.Combine(run, "work")).FullName;
                    start.Environment["TEMP"] = start.Environment["TMP"] = Directory.CreateDirectory(Path.Combine(run, "temp")).FullName;
                }
                foreach (var arg in new[] { assembly.Name, result.Scenario, path, result.Nonce })
                    start.ArgumentList.Add(arg);
                if (capture != null) start.ArgumentList.Add(profile);
                int exit;
                try { exit = await RunPrivateAsync(start, Stream.Null, TimeSpan.FromSeconds(90), token); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    result.Fail(name, "timeout");
                    return;
                }
                try
                {
                    if (!VerifyHost.IsIsolatedFile(run, path))
                    {
                        result.Fail(name, "missing-result");
                        return;
                    }
                    using var input = File.OpenRead(path);
                    if (!result.Record(name, input, exit) || capture == null) return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    result.Fail(name, "result-io-failed");
                    return;
                }
                try
                {
                    if (!VerifyHost.IsIsolatedFile(run, profile)) result.Fail(name, "missing-capture");
                    else ProfileReport.Export(profile, capture, key + ".json", name, result, token);
                }
                catch (Exception ex) when (ex is InvalidDataException or JsonException or InvalidOperationException or FormatException)
                {
                    result.Fail(name, "invalid-capture");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    result.Fail(name, "capture-io-failed");
                }
            }
        }
        catch (VerificationException error) { FailRemaining(error.Code); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { FailRemaining("timeout"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or InvalidOperationException or JsonException or KeyNotFoundException or BadImageFormatException or
            System.ComponentModel.Win32Exception)
        {
            FailRemaining("verification-failed");
        }
        if (!Console.IsOutputRedirected || json) return VerifyResults.WriteSuite(Console.Out, json, scenarios, capture != null);
        using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false), leaveOpen: true);
        return VerifyResults.WriteSuite(writer, json, scenarios, capture != null);

        void FailRemaining(string code)
        {
            foreach (var result in scenarios.Skip(Math.Min(current, scenarios.Count - 1))) result.Fail(mode, code);
        }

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
