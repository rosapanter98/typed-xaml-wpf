using System.Diagnostics;
using System.Text.Json;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private sealed class ProjectHookChecks(string entryPoint)
    {
        private readonly Dictionary<string, HashSet<string>> checkedFrameworks = new(StringComparer.OrdinalIgnoreCase);

        private readonly List<ProjectFile> knownSources = [];
        private readonly HashSet<string> crossTargetingProjects = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<ProjectFile> KnownSources => knownSources;

        public IEnumerable<string> EvaluatedFrameworks(string project) =>
            checkedFrameworks[project].Where(framework => framework.Length != 0);

        public async Task CheckGraphAsync(CancellationToken token)
        {
            var roots = string.Equals(Path.GetExtension(entryPoint), ".csproj", StringComparison.OrdinalIgnoreCase)
                ? new[] { entryPoint }
                : await ReadSolutionProjectsAsync(token);
            await CheckProjectsAsync(roots.Select(project => new Evaluation(project, "")), token);
        }

        public Task CheckReportedProjectsAsync(IEnumerable<ProjectScan> reports, CancellationToken token) =>
            CheckProjectsAsync(reports.Select(report => new Evaluation(report.Project, report.Framework)), token);

        public async Task<string[]> ReadEjectionConfigurationsAsync(string artifacts, CancellationToken token)
        {
            var configuration = (await QuerySdkAsync($"Could not read the default stock configuration for {entryPoint}.",
                ["msbuild", entryPoint, "-nologo", "-nr:false", $"-p:ArtifactsPath={artifacts}", "-getProperty:Configuration"], token)).Trim();
            if (configuration.Length == 0 ||
                configuration.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not (' ' or '.' or '_' or '-')))
                throw new InvalidDataException($"Unsupported default ejection configuration in {entryPoint}.");
            return new[] { configuration, "Debug", "Release" }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public async Task<string[]> FindMissingCompileItemsAsync(string artifacts, string configuration, string framework,
            string[] generated, CancellationToken token)
        {
            var arguments = new List<string>
            {
                "msbuild", entryPoint, "-nologo", "-nr:false", $"-p:ArtifactsPath={artifacts}",
                $"-p:Configuration={configuration}", "-getItem:Compile"
            };
            if (crossTargetingProjects.Contains(entryPoint))
                arguments.Add($"-p:TargetFramework={framework}");

            var output = await QuerySdkAsync($"Could not evaluate ejected compile items for {entryPoint} [{configuration}, {framework}].", arguments, token);
            using var result = JsonDocument.Parse(output);
            var items = result.RootElement.GetProperty("Items").GetProperty("Compile").EnumerateArray()
                .ToLookup(ReadFullPath, StringComparer.OrdinalIgnoreCase);
            var directory = Path.GetDirectoryName(entryPoint)!;
            var missing = new List<string>();
            foreach (var file in generated)
            {
                var count = items[Path.Combine(directory, file)].Count();
                if (count > 1)
                    throw new InvalidDataException($"The ejected project includes {file} more than once in Compile [{configuration}, {framework}].");
                if (count == 0) missing.Add(file);
            }
            return missing.ToArray();
        }

        private async Task<string[]> ReadSolutionProjectsAsync(CancellationToken token)
        {
            var output = await QuerySdkAsync(
                $"Could not list the projects in {entryPoint}.", ["sln", entryPoint, "list"], token);
            var lines = output.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
            var header = Array.FindIndex(lines, line => line.Trim() == "Project(s)");
            if (header < 0 || header + 1 >= lines.Length ||
                !lines[header + 1].Trim().StartsWith("---", StringComparison.Ordinal))
                throw new InvalidDataException($"The SDK did not list any projects in {entryPoint}.");

            return lines.Skip(header + 2).Where(line => !string.IsNullOrWhiteSpace(line))
                .Select(path => Path.GetFullPath(path, Path.GetDirectoryName(entryPoint)!)).ToArray();
        }

        private async Task CheckProjectsAsync(IEnumerable<Evaluation> roots, CancellationToken token)
        {
            var pending = new Queue<Evaluation>(roots);
            while (pending.TryDequeue(out var evaluation))
            {
                token.ThrowIfCancellationRequested();
                // Shared project files supply imported items and have no separate build hook.
                if (Path.GetExtension(evaluation.Project).ToLowerInvariant() is ".shproj" or ".projitems") continue;
                if (!checkedFrameworks.TryGetValue(evaluation.Project, out var frameworks))
                    checkedFrameworks.Add(evaluation.Project, frameworks = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                if (!frameworks.Add(evaluation.Framework)) continue;

                var options = new List<string>
                {
                    "msbuild", evaluation.Project, "-nologo", "-nr:false",
                    "-getProperty:CustomAfterMicrosoftCommonTargets,MSBuildExtensionsPath,MSBuildToolsVersion,TargetFramework,TargetFrameworks,UseWPF,IsCrossTargetingBuild",
                    "-getItem:ProjectReference,Page,ApplicationDefinition"
                };
                if (evaluation.Framework.Length != 0)
                {
                    if (evaluation.Framework.Any(character => !char.IsAsciiLetterOrDigit(character) &&
                                                               character is not ('.' or '-' or '_' or '+')))
                        throw new InvalidDataException($"Unsupported target framework value in {evaluation.Project}.");
                    options.Add($"-p:TargetFramework={evaluation.Framework}");
                }

                var output = await QuerySdkAsync($"Could not preflight the MSBuild hooks for {evaluation}.", options, token);
                try
                {
                    using var result = JsonDocument.Parse(output);
                    var properties = result.RootElement.GetProperty("Properties");
                    CheckHook(properties, evaluation);
                    if (ReadProperty(properties, "IsCrossTargetingBuild").Equals("true", StringComparison.OrdinalIgnoreCase))
                        crossTargetingProjects.Add(evaluation.Project);
                    var framework = ReadProperty(properties, "TargetFramework");
                    if (evaluation.Framework.Length == 0 && framework.Length != 0)
                        pending.Enqueue(new Evaluation(evaluation.Project, framework));
                    foreach (var target in ReadProperty(properties, "TargetFrameworks")
                                                        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        pending.Enqueue(new Evaluation(evaluation.Project, target));

                    var items = result.RootElement.GetProperty("Items");
                    if (ReadProperty(properties, "UseWPF").Equals("true", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var kind in new[] { "Page", "ApplicationDefinition" })
                            foreach (var item in items.GetProperty(kind).EnumerateArray())
                                knownSources.Add(new ProjectFile(evaluation.Project, framework, ReadFullPath(item)));
                    }

                    var references = items.GetProperty("ProjectReference");
                    foreach (var reference in references.EnumerateArray())
                    {
                        var file = ReadFullPath(reference);
                        if (UsesReferenceHookOverride(reference))
                            throw new InvalidOperationException($"The project reference to {file} changes CustomAfterMicrosoftCommonTargets. " +
                                "Typed XAML migration analysis cannot preserve that project-reference hook.");
                        pending.Enqueue(new Evaluation(file, ""));
                    }
                }
                catch (Exception error) when (error is JsonException or KeyNotFoundException)
                {
                    throw new InvalidDataException($"Could not read the evaluated project references and hook for {evaluation}.", error);
                }
            }
        }

        private static bool UsesReferenceHookOverride(JsonElement reference)
        {
            foreach (var metadata in reference.EnumerateObject())
            {
                if (metadata.Name is not ("AdditionalProperties" or "Properties" or "GlobalPropertiesToRemove" or "UndefineProperties"))
                    continue;
                foreach (var setting in (metadata.Value.GetString() ?? "").Split(';'))
                {
                    var name = setting.Split('=', 2)[0].Trim();
                    if (name.Equals("CustomAfterMicrosoftCommonTargets", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        private static void CheckHook(JsonElement properties, Evaluation evaluation)
        {
            var hook = ReadProperty(properties, "CustomAfterMicrosoftCommonTargets");
            if (hook.Length == 0) return;
            var sdkHook = Path.Combine(ReadProperty(properties, "MSBuildExtensionsPath"),
                "v" + ReadProperty(properties, "MSBuildToolsVersion"), "Custom.After.Microsoft.Common.targets");
            if (!string.Equals(Path.GetFullPath(hook, Path.GetDirectoryName(evaluation.Project)!), Path.GetFullPath(sdkHook),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{evaluation} defines a custom CustomAfterMicrosoftCommonTargets hook. " +
                    "Typed XAML migration analysis requires that hook and cannot replace the project's setting.");
        }

        private static string ReadFullPath(JsonElement item)
        {
            var file = item.GetProperty("FullPath").GetString();
            if (string.IsNullOrEmpty(file) || !Path.IsPathFullyQualified(file))
                throw new InvalidDataException("An evaluated MSBuild item did not resolve to a full path.");
            return Path.GetFullPath(file);
        }

        private static string ReadProperty(JsonElement properties, string name) =>
            properties.GetProperty(name).GetString() ?? "";

        private async Task<string> QuerySdkAsync(string failure, IEnumerable<string> arguments, CancellationToken token)
        {
            var start = CreateSdkStart(entryPoint);
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en-US";
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the .NET SDK.");
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await WaitForSdkAsync(process, token);
            var stdout = (await output).TrimEnd('\n', '\r');
            var stderr = (await errors).Trim();
            if (process.ExitCode != 0)
                throw new InvalidOperationException(failure + " " + (stderr.Length == 0 ? stdout.Trim() : stderr));
            return stdout;
        }
    }

    private sealed record Evaluation(string Project, string Framework)
    {
        public override string ToString() => Framework.Length == 0 ? Project : $"{Project} [{Framework}]";
    }
}
