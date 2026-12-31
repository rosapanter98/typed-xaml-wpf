using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private sealed class ProjectHookChecks(string entryPoint, string? performanceConfiguration = null,
        string[]? verificationConfigurations = null)
    {
        private readonly Dictionary<string, HashSet<string>> checkedFrameworks = new(StringComparer.OrdinalIgnoreCase);

        private readonly List<ProjectFile> knownSources = [];
        private readonly HashSet<string> crossTargetingProjects = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<ProjectFile> KnownSources => knownSources;

        public string? PerformanceConfiguration => performanceConfiguration;
        public string? VerificationFailure { get; private set; }

        public IEnumerable<string> EvaluatedFrameworks(string project) =>
            checkedFrameworks[project].Where(framework => framework.Length != 0);

        public async Task CheckGraphAsync(CancellationToken token)
        {
            var roots = string.Equals(Path.GetExtension(entryPoint), ".csproj", StringComparison.OrdinalIgnoreCase)
                ? new[] { entryPoint }
                : await ReadSolutionProjectsAsync(entryPoint, token);
            await CheckProjectsAsync(roots.Select(project => new Evaluation(project, "")), token);
        }

        public Task CheckReportedProjectsAsync(IEnumerable<ProjectScan> reports, CancellationToken token) =>
            CheckProjectsAsync(reports.Select(report => new Evaluation(report.Project, report.Framework)), token);

        public async Task CheckExclusivePageOwnersAsync(IEnumerable<string> changedPages, CancellationToken token)
        {
            var changed = changedPages.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (changed.Count == 0) return;

            // A solution member may link our page without being a dependency of this project.
            var owners = checkedFrameworks.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (var directory = Directory.GetParent(entryPoint); directory is not null; directory = directory.Parent)
            {
                foreach (var solution in directory.EnumerateFiles("*.sln*"))
                {
                    token.ThrowIfCancellationRequested();
                    var extension = solution.Extension.ToLowerInvariant();
                    if (extension is not (".sln" or ".slnx")) continue;
                    var projects = extension == ".slnx"
                        ? ReadXmlSolutionProjects(solution.FullName)
                        : await ReadSolutionProjectsAsync(solution.FullName, token);
                    if (projects.Contains(entryPoint, StringComparer.OrdinalIgnoreCase))
                        owners.UnionWith(projects);
                }
                var git = Path.Combine(directory.FullName, ".git");
                if (Directory.Exists(git) || File.Exists(git)) break;
            }

            owners.Remove(entryPoint);
            foreach (var sibling in owners.Where(project => Path.GetExtension(project).ToLowerInvariant() is ".csproj" or ".vbproj" or ".fsproj"))
            {
                // Read evaluated items only. Siblings need neither a build nor our custom MSBuild hook.
                var scopes = new Queue<(string Configuration, string Framework)>();
                scopes.Enqueue(("", ""));
                while (scopes.TryDequeue(out var scope))
                {
                    token.ThrowIfCancellationRequested();
                    var options = new List<string> { "msbuild", sibling, "-nologo", "-nr:false",
                        "-getProperty:Configuration,TargetFrameworks,IsCrossTargetingBuild", "-getItem:Page,ApplicationDefinition" };
                    if (scope.Configuration.Length != 0) options.Add($"-p:Configuration={scope.Configuration}");
                    AddFrameworkOption(options, new Evaluation(sibling, scope.Framework));
                    var output = await QuerySdkAsync($"Could not evaluate WPF page ownership for {sibling}.", options, token);
                    using var result = JsonDocument.Parse(output);
                    var properties = result.RootElement.GetProperty("Properties");
                    // Only inner builds compile pages. The outer evaluation can contain items every inner build removes.
                    if (!ReadProperty(properties, "IsCrossTargetingBuild").Equals("true", StringComparison.OrdinalIgnoreCase))
                        foreach (var file in ReadPagePaths(result.RootElement.GetProperty("Items")))
                            if (changed.Contains(file))
                                throw new InvalidOperationException($"The Native page {file} is shared with {sibling}. Editing this file would change it for both projects.");

                    if (scope.Framework.Length != 0) continue;
                    if (scope.Configuration.Length == 0)
                        foreach (var configuration in new[] { "Debug", "Release" })
                            if (!configuration.Equals(ReadProperty(properties, "Configuration"), StringComparison.OrdinalIgnoreCase))
                                scopes.Enqueue((configuration, ""));
                    foreach (var framework in ReadFrameworks(properties))
                        scopes.Enqueue((scope.Configuration, framework));
                }
            }
        }

        // A project using the .NET 8 SDK may also be included in a newer XML solution.
        private static string[] ReadXmlSolutionProjects(string solution) =>
            XDocument.Load(solution).Descendants("Project").Attributes("Path")
                .Select(path => Path.GetFullPath(path.Value, Path.GetDirectoryName(solution)!)).ToArray();

        public async Task<string[]> ReadPerformanceConfigurationsAsync(string input, CancellationToken token)
        {
            var output = await QuerySdkAsync($"Could not read the configurations for {entryPoint}.",
                ["msbuild", entryPoint, "-nologo", "-nr:false", "-getProperty:Configuration,Configurations"], token);
            using var result = JsonDocument.Parse(output);
            var properties = result.RootElement.GetProperty("Properties");
            var configurations = ReadProperty(properties, "Configurations")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Append(ReadProperty(properties, "Configuration")).Concat(["Debug", "Release"])
                .Concat(SolutionConfigurations(input))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (configurations.Any(value => value.Length == 0 ||
                value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not (' ' or '.' or '_' or '-'))))
                throw new InvalidDataException($"Unsupported performance verification configuration in {entryPoint}.");
            return configurations;
        }

        private static bool AnyCpu(string value) =>
            value.Equals("AnyCPU", StringComparison.OrdinalIgnoreCase) || value.Equals("Any CPU", StringComparison.OrdinalIgnoreCase);

        // A solution can introduce build types not listed by the project. Check
        // the union, including project mappings. Never infer other platforms.
        private static IEnumerable<string> SolutionConfigurations(string input)
        {
            const string unsupported = "Solution configuration or platform coverage could not be verified.";
            var extension = Path.GetExtension(input).ToLowerInvariant();
            if (extension == ".slnx")
            {
                foreach (var item in XDocument.Load(input).Descendants()
                    .Where(e => e.Name.LocalName is "BuildType" or "Platform"))
                {
                    var name = ((string?)item.Attribute("Name") ?? (string?)item.Attribute("Project"))?.Trim();
                    if (name is null || item.Name.LocalName == "Platform" && !AnyCpu(name))
                        throw new InvalidDataException(unsupported);
                    if (item.Name.LocalName == "BuildType") yield return name;
                }
            }
            else if (extension == ".sln")
            {
                var inConfigurations = false;
                foreach (var raw in File.ReadLines(input))
                {
                    var line = raw.Trim();
                    if (line.StartsWith("GlobalSection(", StringComparison.OrdinalIgnoreCase))
                    {
                        inConfigurations = line.StartsWith("GlobalSection(SolutionConfigurationPlatforms)", StringComparison.OrdinalIgnoreCase) ||
                            line.StartsWith("GlobalSection(ProjectConfigurationPlatforms)", StringComparison.OrdinalIgnoreCase);
                        continue;
                    }
                    if (line.Equals("EndGlobalSection", StringComparison.OrdinalIgnoreCase)) inConfigurations = false;
                    if (!inConfigurations || line.Length == 0) continue;
                    var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
                    if (pair.Length != 2 || pair[1].Split('|', StringSplitOptions.TrimEntries) is not [var name, var platform] ||
                        !AnyCpu(platform)) throw new InvalidDataException(unsupported);
                    yield return name;
                }
            }
        }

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
            EjectionExport export, bool requireExportedPages, CancellationToken token)
        {
            var arguments = new List<string>
            {
                "msbuild", entryPoint, "-nologo", "-nr:false", $"-p:ArtifactsPath={artifacts}",
                $"-p:Configuration={configuration}", "-getItem:Page,ApplicationDefinition,Compile"
            };
            if (crossTargetingProjects.Contains(entryPoint))
                arguments.Add($"-p:TargetFramework={framework}");

            var output = await QuerySdkAsync($"Could not evaluate ejected compile items for {entryPoint} [{configuration}, {framework}].", arguments, token);
            using var result = JsonDocument.Parse(output);
            var items = result.RootElement.GetProperty("Items");
            var compile = items.GetProperty("Compile").EnumerateArray().ToLookup(ReadFullPath, StringComparer.OrdinalIgnoreCase);
            var pageItems = new[] { "Page", "ApplicationDefinition" }.SelectMany(kind =>
                items.GetProperty(kind).EnumerateArray().Select(item => (Path: ReadFullPath(item), Kind: kind)))
                .ToLookup(item => item.Path, item => item.Kind, StringComparer.OrdinalIgnoreCase);
            var directory = Path.GetDirectoryName(entryPoint)!;
            var missing = new List<string>();
            if (export.IncludeBindingBatch)
            {
                var count = compile[Path.Combine(directory, EjectedBindingBatch)].Count();
                if (count > 1)
                    throw new InvalidDataException($"The ejected project includes {EjectedBindingBatch} more than once in Compile [{configuration}, {framework}].");
                if (count == 0) missing.Add(EjectedBindingBatch);
            }
            foreach (var page in export.Pages)
            {
                var owners = pageItems[page.OriginalPath].ToArray();
                if (owners.Length != 0 && (owners.Length != 1 || owners[0] != page.ItemKind) ||
                    owners.Length == 0 && requireExportedPages)
                    throw new InvalidDataException($"The ejected project must include {page.OriginalPath} exactly once as {page.ItemKind} [{configuration}, {framework}].");
                if (page.AdapterPath is not { } adapter) continue;
                var count = compile[adapter].Count();
                var relative = Path.GetRelativePath(directory, adapter);
                if (count > 1)
                    throw new InvalidDataException($"The ejected project includes {relative} more than once in Compile [{configuration}, {framework}].");
                if (owners.Length == 0 && count != 0)
                    throw new InvalidDataException($"The ejected project compiles {relative} without its owning {page.ItemKind} [{configuration}, {framework}].");
                if (owners.Length != 0 && count == 0) missing.Add(relative);
            }
            missing.Sort(StringComparer.OrdinalIgnoreCase);
            return missing.ToArray();
        }

        private async Task<string[]> ReadSolutionProjectsAsync(string solution, CancellationToken token)
        {
            var output = await QuerySdkAsync(
                $"Could not list the projects in {solution}.", ["sln", solution, "list"], token);
            if (output.Trim() == "No projects found in the solution.") return [];
            var lines = output.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
            var header = Array.FindIndex(lines, line => line.Trim() == "Project(s)");
            if (header < 0 || header + 1 >= lines.Length ||
                !lines[header + 1].Trim().StartsWith("---", StringComparison.Ordinal))
                throw new InvalidDataException($"The SDK did not list any projects in {solution}.");

            return lines.Skip(header + 2).Where(line => !string.IsNullOrWhiteSpace(line))
                .Select(path => Path.GetFullPath(path, Path.GetDirectoryName(solution)!)).ToArray();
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

                var checkDirect = performanceConfiguration is not null &&
                    string.Equals(entryPoint, evaluation.Project, StringComparison.OrdinalIgnoreCase);
                var options = new List<string>
                {
                    "msbuild", evaluation.Project, "-nologo", "-nr:false",
                    "-getProperty:CustomAfterMicrosoftCommonTargets,MSBuildExtensionsPath,MSBuildToolsVersion,TargetFramework,TargetFrameworks,UseWPF,IsCrossTargetingBuild" +
                        (checkDirect ? ",Configuration,Configurations,Platform,Platforms,TypedXamlEnabled,TypedXamlDirectBindings" : ""),
                    "-getItem:ProjectReference,Page,ApplicationDefinition"
                };
                if (performanceConfiguration is not null) options.Add($"-p:Configuration={performanceConfiguration}");
                AddFrameworkOption(options, evaluation);

                var output = await QuerySdkAsync($"Could not preflight the MSBuild hooks for {evaluation}.", options, token);
                try
                {
                    using var result = JsonDocument.Parse(output);
                    var properties = result.RootElement.GetProperty("Properties");
                    CheckHook(properties, evaluation);
                    var isCrossTargeting = ReadProperty(properties, "IsCrossTargetingBuild").Equals("true", StringComparison.OrdinalIgnoreCase);
                    if (isCrossTargeting)
                        crossTargetingProjects.Add(evaluation.Project);
                    var framework = ReadProperty(properties, "TargetFramework");
                    if (evaluation.Framework.Length == 0 && framework.Length != 0)
                        pending.Enqueue(new Evaluation(evaluation.Project, framework));
                    foreach (var target in ReadFrameworks(properties))
                        pending.Enqueue(new Evaluation(evaluation.Project, target));

                    var items = result.RootElement.GetProperty("Items");
                    if (checkDirect && !isCrossTargeting && evaluation.Framework.Length != 0)
                    {
                        var variant = $"{performanceConfiguration}, {evaluation.Framework}";
                        if (!string.Equals(ReadProperty(properties, "Configuration"), performanceConfiguration, StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(framework, evaluation.Framework, StringComparison.OrdinalIgnoreCase))
                            VerificationFailure ??= $"Could not confirm the evaluated target [{variant}].";
                        else if ((ReadProperty(properties, "Platform") + ";" + ReadProperty(properties, "Platforms"))
                            .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Any(p => !AnyCpu(p)))
                            VerificationFailure ??= $"Cannot verify additional platform configurations [{variant}].";
                        else if (ReadProperty(properties, "Configurations")
                            .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                            .FirstOrDefault(c => verificationConfigurations?.Contains(c, StringComparer.OrdinalIgnoreCase) != true)
                            is { } additional)
                            VerificationFailure ??= $"Additional target configuration '{additional}' is unverified [{variant}].";
                        else if (ReadProperty(properties, "TypedXamlEnabled").Equals("false", StringComparison.OrdinalIgnoreCase) ||
                            !ReadProperty(properties, "TypedXamlDirectBindings").Equals("true", StringComparison.OrdinalIgnoreCase))
                            VerificationFailure ??= $"Direct bindings are disabled [{variant}].";
                    }
                    // Single-target projects are evaluated twice. Only the explicit framework
                    // pass counts towards unique page ownership during performance verification.
                    if (!isCrossTargeting && (performanceConfiguration is null || evaluation.Framework.Length != 0) &&
                        ReadProperty(properties, "UseWPF").Equals("true", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var file in ReadPagePaths(items))
                            knownSources.Add(new ProjectFile(evaluation.Project, framework, file));
                    }

                    var references = items.GetProperty("ProjectReference");
                    foreach (var reference in references.EnumerateArray())
                    {
                        var file = ReadFullPath(reference);
                        if (HasReferenceOverride(reference, "CustomAfterMicrosoftCommonTargets"))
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

        private static string[] ReadFrameworks(JsonElement properties) =>
            ReadProperty(properties, "TargetFrameworks").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        private static IEnumerable<string> ReadPagePaths(JsonElement items) =>
            items.GetProperty("Page").EnumerateArray().Concat(items.GetProperty("ApplicationDefinition").EnumerateArray()).Select(ReadFullPath);

        private static void AddFrameworkOption(List<string> options, Evaluation evaluation)
        {
            if (evaluation.Framework.Length == 0) return;
            if (evaluation.Framework.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_' or '+')))
                throw new InvalidDataException($"Unsupported target framework value in {evaluation.Project}.");
            options.Add($"-p:TargetFramework={evaluation.Framework}");
        }

        internal static bool HasReferenceOverride(JsonElement reference, params string[] propertyNames)
        {
            foreach (var metadata in reference.EnumerateObject())
            {
                if (metadata.Name.ToLowerInvariant() is not ("additionalproperties" or "properties" or "globalpropertiestoremove" or
                    "undefineproperties" or "removeproperties" or "setconfiguration" or "setplatform" or
                    "settargetframework" or "additionalpropertiesfromproject"))
                    continue;
                foreach (var setting in (metadata.Value.GetString() ?? "").Split(';'))
                {
                    var name = setting.Split('=', 2)[0].Trim();
                    // With no filter the caller needs the whole evaluated child
                    // configuration to match, including application-specific flags.
                    if (name.Length != 0 && (propertyNames.Length == 0 || propertyNames.Contains(name, StringComparer.OrdinalIgnoreCase)))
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
