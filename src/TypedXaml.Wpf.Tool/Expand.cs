using System.Text.Json;
using System.Text.Json.Serialization;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private sealed record ExpandedTarget(
        string framework,
        string xaml,
        string? generatedCSharp,
        string? sharedCSharp,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? hotReloadCSharp = null);

    private static async Task ExpandAsync(string file, string? projectOption, string scratch, bool json,
        CancellationToken token)
    {
        if (!file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
            throw new ArgumentException("Pass an existing XAML file to expand.");
        var project = projectOption is null ? FindProject(file) : Path.GetFullPath(projectOption);
        if (!project.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || !File.Exists(project))
            throw new ArgumentException("Pass an existing C# WPF project with --project.");

        var graph = new ProjectHookChecks(project);
        await graph.CheckGraphAsync(token);
        if (!graph.KnownSources.Any(item => PathEquals(project, item.Project) && PathEquals(file, item.File)))
            throw new InvalidOperationException($"The selected project does not include {file} as a WPF page.");
        var original = ReadSourceDocument(file);
        using var run = new ToolRun(scratch);
        if (new[] { project, run.Workspace }.Any(path => path.Contains(';') || path.Contains(',')))
            throw new InvalidOperationException("Choose project and scratch paths without commas or semicolons.");
        var build = Path.Combine(run.Workspace, "native");
        var targets = Path.Combine(run.Workspace, "Eject.targets");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Eject.targets"), targets);
        // Capture the normal Native inputs. Ejection would deliberately turn some
        // typed bindings back into stock Binding and produce a different preview.
        await BuildEjectionProjectAsync(project, build,
            [$"-p:CustomAfterMicrosoftCommonTargets={targets}", $"-p:TypedXamlEjectProject={project}", "-p:_TypedXamlExpand=true"],
            "The Native build failed. Fix build errors before expanding this view.", token, redirectOutput: true);

        var exports = ReadEjectionExports(Path.Combine(run.Workspace, "eject-reports"), build, project, expand: true);
        if (!graph.EvaluatedFrameworks(project).ToHashSet(StringComparer.OrdinalIgnoreCase)
                .SetEquals(exports.Select(export => export.Framework)))
            throw new InvalidDataException("Expansion did not cover all evaluated target frameworks.");
        var targetsByFramework = exports.Select(export =>
        {
            token.ThrowIfCancellationRequested();
            var page = export.Pages.SingleOrDefault(p => SameFullPath(p.OriginalPath, file))
                ?? throw new InvalidOperationException($"Native did not prepare {file} for {export.Framework}. Check page selection.");
            var xaml = ReadSourceDocument(page.PreparedPath).Text;
            if (!page.Provenance.MatchesSnapshots(original.Text, xaml))
                throw new InvalidDataException("The compiled XAML differs from the requested snapshot. Run expand again.");
            return new ExpandedTarget(
                export.Framework,
                xaml,
                page.GeneratedSource is { } source ? ReadSourceDocument(source).Text : null,
                export.SharedSource is { } shared && page.GeneratedSource is not null
                    ? ReadSourceDocument(shared).Text : null,
                export.HotReloadSource is { } hotReload ? ReadSourceDocument(hotReload).Text : null);
        }).ToArray();
        if (!ReadSourceBytes(file).AsSpan().SequenceEqual(original.Bytes))
            throw new InvalidDataException("The XAML changed during expansion. Run expand again.");
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { schemaVersion = 1, project, file, targets = targetsByFramework }));
            return;
        }
        foreach (var target in targetsByFramework)
        {
            Console.WriteLine($"<!-- {Path.GetFileName(file)} [{target.framework}] -->");
            Console.WriteLine(target.xaml);
            if (target.generatedCSharp is not null)
                Console.WriteLine($"\n// Generated bindings\n{target.generatedCSharp}");
            if (target.sharedCSharp is not null)
                Console.WriteLine($"\n// Shared project helpers\n{target.sharedCSharp}");
            if (target.hotReloadCSharp is not null)
                Console.WriteLine($"\n// Hot reload support\n{target.hotReloadCSharp}");
        }
    }

    private static string FindProject(string file)
    {
        for (var directory = Directory.GetParent(file); directory is not null; directory = directory.Parent)
        {
            var projects = directory.EnumerateFiles("*.csproj").Take(2).ToArray();
            if (projects.Length == 1) return projects[0].FullName;
            if (projects.Length > 1) throw new ArgumentException("Multiple C# projects found. Select one with --project.");
            var git = Path.Combine(directory.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git)) break;
        }
        throw new ArgumentException("No enclosing C# project found. Supply --project for a linked page.");
    }
}
