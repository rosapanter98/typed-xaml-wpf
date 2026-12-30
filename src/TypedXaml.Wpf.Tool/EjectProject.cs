using System.Diagnostics;
using System.Text.Json;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private const string EjectedBindingBatch = "TypedXaml.Ejected.BindingBatch.cs";

    private static async Task EjectAsync(string project, string scratch, bool apply, CancellationToken token)
    {
        var root = Path.GetDirectoryName(project)!;
        var authoredProject = ReadSourceDocument(project);
        var stockProject = PrepareEjectedProject(project, authoredProject.Text);
        var graph = new ProjectHookChecks(project);
        await graph.CheckGraphAsync(token);
        // Snapshot before the build so concurrent edits can be detected. Stock WPF
        // pages may use a different encoding and do not need to be decoded here.
        var authored = graph.KnownSources.Where(source => PathEquals(project, source.Project))
            .Select(source => source.File).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(file => file, ReadSourceBytes, StringComparer.OrdinalIgnoreCase);
        if (authored.Count == 0)
            throw new InvalidOperationException("The project has no evaluated WPF Page or ApplicationDefinition items.");

        using var run = new ToolRun(scratch);
        if (new[] { project, run.Workspace }.Any(path => path.Contains(';') || path.Contains(',')))
            throw new InvalidOperationException("Choose project and scratch paths without commas or semicolons.");
        var typedBuild = Path.Combine(run.Workspace, "typed-build");
        var targets = Path.Combine(run.Workspace, "Eject.targets");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Eject.targets"), targets);
        Console.WriteLine("Building the Native project to export its prepared WPF inputs.");
        await BuildEjectionProjectAsync(project, typedBuild,
            [$"-p:CustomAfterMicrosoftCommonTargets={targets}", $"-p:TypedXamlEjectProject={project}", "-p:TypedXamlHotReload=false"],
            "The Native build failed. No ejection edits were written.", token);

        var exports = ReadEjectionExports(Path.Combine(run.Workspace, "eject-reports"), typedBuild, project);
        var frameworks = graph.EvaluatedFrameworks(project).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!frameworks.SetEquals(exports.Select(export => export.Framework)))
            throw new InvalidOperationException("The Native export did not cover all evaluated target frameworks.");

        var plans = exports.Select(ReadPlan).ToArray();
        var plan = plans[0];
        if (plans.Skip(1).Any(variant => variant.Count != plan.Count ||
            variant.Any(entry => !plan.TryGetValue(entry.Key, out var selected) ||
                !selected.Updated.AsSpan().SequenceEqual(entry.Value.Updated))))
            throw new InvalidOperationException("Target frameworks produced different WPF outputs. Eject requires identical output across the project's frameworks.");

        await graph.CheckExclusivePageOwnersAsync(plan.Values.Where(change => change.Original is not null)
            .Select(change => change.File), token);

        var byFramework = exports.ToDictionary(export => export.Framework, StringComparer.OrdinalIgnoreCase);
        var projectEdit = new PreparedMigration(project, authoredProject.Bytes, authoredProject.Encode(stockProject));
        CheckCurrent(projectEdit);
        var migrations = plan.Values.OrderBy(change => change.File, StringComparer.OrdinalIgnoreCase).Append(projectEdit).ToArray();
        foreach (var edit in migrations)
            Console.WriteLine($"{(edit.Original is null ? "Add" : "Update")} {Path.GetRelativePath(root, edit.File)}");
        if (!apply)
        {
            Console.WriteLine("Use eject --apply to write and verify these package-free WPF sources.");
            return;
        }

        await ApplyMigrationsAsync(migrations, token, async (write, verificationToken) =>
        {
            var stockBuild = Path.Combine(run.Workspace, "stock-build");
            (string Configuration, string Framework, string Artifacts)[] targets = [];
            string? defaultConfiguration = null;
            if (exports.Any(export => export.Pages.Count > 0 || export.IncludeBindingBatch))
            {
                var configurations = await graph.ReadEjectionConfigurationsAsync(stockBuild, verificationToken);
                defaultConfiguration = configurations[0];
                targets = configurations.SelectMany((configuration, index) =>
                    frameworks.OrderBy(framework => framework, StringComparer.Ordinal).Select(framework =>
                        (configuration, framework, index == 0 ? stockBuild : Path.Combine(run.Workspace, $"stock-compile-{index}")))).ToArray();
                var required = new List<EjectedCompileItems>();
                // Restore after the stock files exist. Each configuration keeps its own NuGet imports.
                foreach (var target in targets.DistinctBy(target => target.Configuration, StringComparer.OrdinalIgnoreCase))
                    await BuildEjectionProjectAsync(project, target.Artifacts, ["--no-restore", "-t:Restore", $"-p:Configuration={target.Configuration}"],
                        "The package-free restore failed. Reverting the ejection edits.", verificationToken);
                foreach (var target in targets)
                {
                    var missing = await graph.FindMissingCompileItemsAsync(target.Artifacts, target.Configuration, target.Framework,
                        byFramework[target.Framework], target.Configuration == defaultConfiguration, verificationToken);
                    if (missing.Length > 0)
                        required.Add(new EjectedCompileItems(target.Configuration, frameworks.Count == 1 ? null : target.Framework, missing));
                }
                if (required.Count > 0)
                {
                    if (required.Count == targets.Length && required.Skip(1).All(items => items.Files.SequenceEqual(required[0].Files)))
                        required = [new EjectedCompileItems(null, null, required[0].Files)];
                    var projectWithCompileItems = PrepareEjectedProject(project, authoredProject.Text, required);
                    write(new PreparedMigration(project, projectEdit.Updated, authoredProject.Encode(projectWithCompileItems)));
                }
            }

            Console.WriteLine("Building the ejected project with the standard WPF targets.");
            await BuildEjectionProjectAsync(project, stockBuild, [],
                "The package-free WPF build failed. Reverting the ejection edits.", verificationToken);
            VerifyPackageWasRemoved(stockBuild, project);
            foreach (var target in targets)
            {
                var missing = await graph.FindMissingCompileItemsAsync(target.Artifacts, target.Configuration, target.Framework,
                    byFramework[target.Framework], target.Configuration == defaultConfiguration, verificationToken);
                if (missing.Length > 0)
                    throw new InvalidDataException($"The ejected project's Compile items are missing {string.Join(", ", missing)} " +
                        $"[{target.Configuration}, {target.Framework}].");
            }
            verificationToken.ThrowIfCancellationRequested();
            run.Dispose();
        });

        Console.WriteLine("Ejected the project and verified its package-free WPF build.");

        Dictionary<string, PreparedMigration> ReadPlan(EjectionExport export)
        {
            var changes = new Dictionary<string, PreparedMigration>(StringComparer.OrdinalIgnoreCase);
            if (export.IncludeBindingBatch)
            {
                // Preserve authored Begin calls. With no generated queue, the partial calls
                // disappear and the stock WPF bindings continue to refresh synchronously.
                using var reader = new StreamReader(typeof(Program).Assembly.GetManifestResourceStream("TypedXaml.Wpf.BindingBatch.cs")
                    ?? throw new InvalidDataException("The tool is missing its BindingBatch source."));
                var source = "#define TYPEDXAML_WPF_BINDING_BATCH_API" + Environment.NewLine + reader.ReadToEnd();
                var edit = new PreparedMigration(Path.Combine(root, EjectedBindingBatch), null, System.Text.Encoding.UTF8.GetBytes(source));
                CheckCurrent(edit);
                changes.Add(edit.File, edit);
            }
            foreach (var page in export.Pages)
            {
                token.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(root, page.OriginalPath);
                if (Path.IsPathRooted(relative) || relative.StartsWith(@"..\", StringComparison.Ordinal) || relative == "..")
                    throw new InvalidOperationException($"The Native page {page.OriginalPath} is linked from outside the project directory.");
                if (!authored.TryGetValue(page.OriginalPath, out var originalBytes))
                    throw new InvalidDataException($"The Native page {page.OriginalPath} was not in the evaluated project before the build.");
                var original = DecodeSourceDocument(page.OriginalPath, originalBytes);
                var prepared = ReadSourceDocument(page.PreparedPath);
                if (!page.Provenance.MatchesSnapshots(original.Text, prepared.Text))
                    throw new InvalidDataException($"Native compiled a different XAML snapshot for {page.OriginalPath}. Run eject again.");
                var stockMarkup = PreserveRootDesignHints(original.Text, prepared.Text);
                var edit = new PreparedMigration(page.OriginalPath, original.Bytes, original.Encode(MatchSourceStyle(original.Text, stockMarkup)));
                CheckCurrent(edit);
                if (!edit.Updated.AsSpan().SequenceEqual(original.Bytes) && !changes.TryAdd(edit.File, edit))
                    throw new InvalidDataException($"Native export listed {page.OriginalPath} more than once.");

                if (page.GeneratedSource is not { } generated || page.AdapterPath is not { } destination) continue;
                var output = new PreparedMigration(destination, null, ReadSourceDocument(generated).Bytes);
                CheckCurrent(output);
                if (!changes.TryAdd(destination, output))
                    throw new InvalidDataException($"Native export produced multiple sources at {destination}.");
            }

            return changes;
        }
    }

    private static async Task BuildEjectionProjectAsync(string project, string artifacts, IReadOnlyList<string> options,
        string failure, CancellationToken token, bool redirectOutput = false)
    {
        var start = CreateBuildStart(project, artifacts, options);
        start.RedirectStandardOutput = redirectOutput;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the .NET SDK.");
        var log = redirectOutput ? process.StandardOutput.BaseStream.CopyToAsync(Console.OpenStandardError(), token) : Task.CompletedTask;
        await WaitForSdkAsync(process, token);
        await log;
        if (process.ExitCode != 0) throw new InvalidOperationException(failure);
    }

    private static void VerifyPackageWasRemoved(string artifacts, string project)
    {
        var foundAssets = false;
        var search = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var path in Directory.EnumerateFiles(Path.Combine(artifacts, "obj"), "project.assets.json", search))
        {
            using var stream = File.OpenRead(path);
            using var assets = JsonDocument.Parse(stream);
            var root = assets.RootElement;
            if (!root.TryGetProperty("project", out var owner) || owner.ValueKind != JsonValueKind.Object ||
                !owner.TryGetProperty("restore", out var restore) || restore.ValueKind != JsonValueKind.Object ||
                !restore.TryGetProperty("projectPath", out var projectPath) || projectPath.ValueKind != JsonValueKind.String)
                throw new InvalidDataException($"The stock SDK returned invalid project assets in {path}.");
            if (!PathEquals(projectPath.GetString()!, project)) continue;
            if (!root.TryGetProperty("libraries", out var libraries) || libraries.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"The stock SDK returned no resolved libraries in {path}.");
            foundAssets = true;
            if (libraries.EnumerateObject().Any(library =>
                library.Name.StartsWith("TypedXaml.Wpf/", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The ejected project still restores TypedXaml.Wpf, possibly through an imported package reference.");
        }
        if (!foundAssets)
            throw new InvalidDataException("Could not verify the ejected project's NuGet assets.");
    }

    private static bool PathEquals(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
