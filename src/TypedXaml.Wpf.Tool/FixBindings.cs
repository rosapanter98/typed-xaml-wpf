using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TypedXaml.Wpf.Compiler;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private sealed record RepairBuild(bool Succeeded, BuildDiagnostic[] Diagnostics);
    private sealed record RepairEdit(string File, string[] Frameworks, string DiagnosticId, int Line,
        int Column, int Start, string OldText, string NewText, string SourceHash);
    private sealed record RepairScan(RepairBuild Build, ProjectHookChecks Graph, BindingRepairReport[] Reports);

    private static async Task<int> FixAsync(string project, string scratch, bool apply, bool json, CancellationToken token)
    {
        var changes = new List<PreparedMigration>();
        var edits = new List<RepairEdit>();
        RepairBuild? build = null, verification = null;
        string? failure = null;
        var applied = false;
        try
        {
            var scan = await ScanRepairsAsync(project, scratch, json, token);
            build = scan.Build;
            var pending = new List<RepairEdit>();
            foreach (var group in scan.Reports.SelectMany(report => report.Pages)
                .Where(page => page.Edits.Count > 0).GroupBy(page => page.File, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                var file = group.Key;
                var relative = Path.GetRelativePath(Path.GetDirectoryName(project)!, file);
                if (!Path.GetExtension(file).Equals(".xaml", StringComparison.OrdinalIgnoreCase) ||
                    relative.StartsWith(@"..\", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                    continue;

                // Require a compiler proof for the exact same source and edit in every
                // target that includes this page. Never edit a referenced project.
                var pages = CoveringPages(scan, project, file);
                if (pages.Length == 0) continue;
                var first = pages[0].Page;
                var frameworks = pages.Select(item => item.Framework).ToArray();
                var agreed = first.Edits.Where(edit => pages.All(item =>
                    item.Page.SourceHash == first.SourceHash && item.Page.Edits.Contains(edit)) &&
                    build.Diagnostics.Any(d => SameLocation(d, file, edit.DiagnosticId, edit.Line, edit.Column)))
                    .Distinct().OrderBy(edit => edit.Start).ToArray();
                if (agreed.Length == 0) continue;
                var plan = new EditPlan(first.SourceHash, agreed.Reverse().Select(edit =>
                    new TextEdit(edit.Start, edit.OldText, edit.NewText)).ToArray());
                changes.Add(PrepareMigration(file, plan, implicitNamespaces: true));
                pending.AddRange(agreed.Select(edit => new RepairEdit(file, frameworks, edit.DiagnosticId,
                    edit.Line, edit.Column, edit.Start, edit.OldText, edit.NewText, first.SourceHash)));
            }

            if (changes.Count > 0)
            {
                await scan.Graph.CheckExclusivePageOwnersAsync(changes.Select(change => change.File), token);
                edits.AddRange(pending);
                if (apply)
                {
                    await ApplyMigrationsAsync(changes, token, VerifyAsync);
                    applied = true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or JsonException or System.Xml.XmlException or System.ComponentModel.Win32Exception)
        {
            failure = ex.Message;
        }

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                schemaVersion = 1, project, build, edits, applied, verification, failure
            }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        }
        else
        {
            if (failure is not null) Console.Error.WriteLine(failure);
            foreach (var edit in edits)
                Console.WriteLine($"{edit.File}({edit.Line},{edit.Column}) {edit.DiagnosticId} {edit.OldText} -> {edit.NewText}");
            Console.WriteLine(applied ? $"Verified {edits.Count} repair(s) after rebuilding." :
                $"Applied no changes. Found {edits.Count} candidate repair(s).");
            if (!apply && edits.Count > 0 && failure is null)
                Console.WriteLine("Review the edits and run fix with --apply to write and verify them.");
        }
        return failure is null && (verification ?? build)?.Succeeded == true ? 0 : 1;

        async Task VerifyAsync(Action<PreparedMigration> _, CancellationToken verificationToken)
        {
            var after = await ScanRepairsAsync(project, scratch, json, verificationToken);
            verification = after.Build;
            if (!verification.Succeeded)
                throw new InvalidDataException("The verification build failed. Reverting the repairs.");
            await after.Graph.CheckExclusivePageOwnersAsync(changes.Select(change => change.File), verificationToken);
            foreach (var change in changes)
            {
                var pages = CoveringPages(after, project, change.File);
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DecodeSourceDocument(change.File, change.Updated).Text)));
                var fileEdits = edits.Where(edit => string.Equals(edit.File, change.File, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (!pages.Select(item => item.Framework).SequenceEqual(fileEdits[0].Frameworks) ||
                    pages.Any(item => item.Page.SourceHash != hash))
                    throw new InvalidDataException($"The rebuild did not verify {change.File} in every original target. Reverting the repairs.");

                var endLine = 0;
                var lineDelta = 0;
                var delta = 0;
                foreach (var edit in fileEdits)
                {
                    if (endLine != edit.Line) delta = 0;
                    var mappedLine = edit.Line + lineDelta;
                    var mappedCol = edit.Column + delta;
                    if (verification.Diagnostics.Any(d => SameLocation(d, edit.File, edit.DiagnosticId, mappedLine, mappedCol)))
                        throw new InvalidDataException($"The diagnostic remains at {edit.File}({mappedLine},{mappedCol}). Reverting the repairs.");
                    var oldLines = edit.OldText.Count(c => c == '\n');
                    var newLines = edit.NewText.Count(c => c == '\n');
                    endLine = edit.Line + oldLines;
                    lineDelta += newLines - oldLines;
                    var lastNewLine = edit.NewText.LastIndexOf('\n');
                    var newTailLen = lastNewLine >= 0 ? edit.NewText.Length - lastNewLine - 1 : edit.NewText.Length;
                    var lastOldLine = edit.OldText.LastIndexOf('\n');
                    var oldTailLen = lastOldLine >= 0 ? edit.OldText.Length - lastOldLine - 1 : edit.OldText.Length;
                    var oldEndCol = oldLines == 0 ? edit.Column + oldTailLen : oldTailLen + 1;
                    var newEndCol = newLines == 0 ? mappedCol + newTailLen : newTailLen + 1;
                    delta = newEndCol - oldEndCol;
                }
            }
        }
    }

    private static bool SameLocation(BuildDiagnostic diagnostic, string file, string id, int line, int column) =>
        diagnostic.DiagnosticId == id && diagnostic.Line == line && diagnostic.Column == column &&
        string.Equals(diagnostic.File, file, StringComparison.OrdinalIgnoreCase);

    private static (string Framework, BindingRepairPage Page)[] CoveringPages(RepairScan scan, string project, string file)
    {
        var frameworks = scan.Graph.KnownSources.Where(source =>
            string.Equals(source.Project, project, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(source.File, file, StringComparison.OrdinalIgnoreCase) && source.Framework.Length > 0)
            .Select(source => source.Framework).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var pages = scan.Reports.SelectMany(report => report.Pages.Where(page =>
            string.Equals(page.File, file, StringComparison.OrdinalIgnoreCase)).Select(page => (report.Framework, page)))
            .OrderBy(item => item.Framework, StringComparer.Ordinal).ToArray();
        return frameworks.SequenceEqual(pages.Select(item => item.Framework)) ? pages : [];
    }

    private static async Task<RepairScan> ScanRepairsAsync(string project, string scratch, bool json, CancellationToken token,
        ProjectHookChecks? performanceGraph = null)
    {
        using var run = new ToolRun(scratch);
        var graph = performanceGraph ?? new ProjectHookChecks(project);
        if (performanceGraph is null) await graph.CheckGraphAsync(token);
        var reports = Directory.CreateDirectory(Path.Combine(run.Workspace, "reports")).FullName;
        var events = Path.Combine(run.Workspace, "events.json");
        var logger = typeof(Program).Assembly.Location;
        if (run.Workspace.IndexOfAny([',', ';']) >= 0 || logger.IndexOfAny([',', ';']) >= 0)
            throw new ArgumentException("Choose tool and scratch directories without commas or semicolons.");
        var targets = Path.Combine(AppContext.BaseDirectory, "Analyze.targets");
        var start = CreateBuildStart(project, Path.Combine(run.Workspace, "build"),
        [
            $"-p:CustomAfterMicrosoftCommonTargets={targets}", "-p:_TypedXamlRequestRepairs=true",
            $"-logger:TypedXaml.Wpf.Tool.BuildDiagnosticLogger,{logger};{events}"
        ]);
        if (graph.PerformanceConfiguration is { } configuration)
        {
            start.ArgumentList.Add($"-p:Configuration={configuration}");
            start.ArgumentList.Add("-p:TypedXamlDirectBindingsReport=true");
        }
        start.Environment["TYPEDXAML_REPAIR_REPORTS"] = reports;
        start.RedirectStandardOutput = json;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the .NET SDK.");
        var log = json ? process.StandardOutput.BaseStream.CopyToAsync(Console.OpenStandardError(), token) : Task.CompletedTask;
        await WaitForSdkAsync(process, token);
        await log;
        if (!File.Exists(events))
            throw new InvalidDataException($"MSBuild exited with code {process.ExitCode} without writing diagnostic events.");
        var diagnostics = JsonSerializer.Deserialize<BuildDiagnostic[]>(File.ReadAllBytes(events))
            ?? throw new InvalidDataException("Missing MSBuild diagnostic events.");
        var proof = Directory.GetFiles(reports, "*.json").Select(path =>
            JsonSerializer.Deserialize<BindingRepairReport>(File.ReadAllBytes(path)) is { Version: 1, Pages: not null } report &&
            !report.Pages.Any(p => p is null || p.Decisions?.Any(d => d is null) == true)
                ? report : throw new InvalidDataException("Invalid binding repair report."))
            .OrderBy(report => report.Project, StringComparer.OrdinalIgnoreCase)
            .ThenBy(report => report.Framework, StringComparer.Ordinal).ToArray();
        var decisions = from report in proof
                        from page in report.Pages
                        from item in page.Decisions ?? []
                        select new BuildDiagnostic("info", "TX0241", item.Message, report.Project, page.File,
                            item.Line, item.Column, item.EndLine, item.EndColumn, report.Framework,
                            item.Engine, item.ReasonCode, item.Suggestion);
        return new RepairScan(new RepairBuild(process.ExitCode == 0, [.. diagnostics, .. decisions]), graph,
            proof.Where(report => string.Equals(report.Project, project, StringComparison.OrdinalIgnoreCase)).ToArray());
    }
}
