using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    private enum ScanMode { Bindings, Resources, CompactPreview, DisableProperties, DisableExtensions }

    private const string Usage = """
        dotnet typed-xaml analyze <project.csproj|solution.sln|solution.slnx> [--scratch <directory>] [--resources|--compact-preview] [--summary|--broken-only] [--fail-on-broken] [--json]
        dotnet typed-xaml analyze <project.csproj|solution.sln|solution.slnx> (--write-baseline <new-file> | --baseline <file> [--fail-on-new-broken]) [--summary|--broken-only] [--json] [--scratch <directory>]
        dotnet typed-xaml analyze <project.csproj|solution.sln|solution.slnx> --perf [--fix [--apply]] [--json]
        dotnet typed-xaml analyze <project.csproj|solution.sln|solution.slnx> --perf --verify [--scratch <directory>] [--json]
          --verify builds trusted projects to check direct trigger coverage.
        dotnet typed-xaml watch <app.csproj> [--session <new-absolute-directory>]
          Build and run a trusted .NET 10 WPF app and reload eligible saved expressions.
        dotnet typed-xaml verify <app.csproj> --scenario <Namespace.Type.Method> [--framework <tfm>] [--scratch <directory>] [--json]
          Build a trusted .NET 8+ WPF app twice and compare a scenario with direct bindings off and on.
        dotnet typed-xaml explain <capture.json> [--json]
          Explain the captured state of one WPF control property without loading the app.
        dotnet typed-xaml profile <bindings.json> [--compare <before.json>] [--sort time|notifications|evaluations|writes|failures|transitions|source] [--top <count>] [--json]
        dotnet typed-xaml analyze <project.csproj> --rename-preview <Namespace.Type.Property> <NewName> [--json] [--scratch <directory>]
        dotnet typed-xaml opt-out <project.csproj> [--properties|--extensions] [--scratch <directory>] [--apply]
        dotnet typed-xaml expand <view.xaml> [--project <project.csproj>] [--json] [--scratch <directory>]
        dotnet typed-xaml fix <project.csproj> [--json] [--apply] [--scratch <directory>]
        dotnet typed-xaml migrate <project.csproj|solution.sln|solution.slnx> [--file <view.xaml>]... [--scratch <directory>] [--apply]
        dotnet typed-xaml doctor <project.csproj|solution.sln|solution.slnx> [--json]
        dotnet typed-xaml ai-rules [--stdout | --format stdout | [--format agents|copilot|cursor|llms] [--output <new-file>]]
          Defaults to stdout. File output never overwrites existing instructions.
        dotnet typed-xaml eject <project.csproj> [--scratch <directory>] [--apply]
        """;

    private enum ReportOutput { Full, Summary, BrokenOnly }

    private static async Task<int> Main(string[] args)
    {
        if (args is [] or ["--help"] or ["-h"] or ["analyze" or "migrate" or "eject" or "fix" or "expand" or "opt-out" or "doctor" or "ai-rules" or "profile" or "watch" or "verify" or "explain", "--help" or "-h"])
        {
            Console.WriteLine(Usage);
            return 0;
        }
        if (args[0] == "ai-rules")
            return AiRules.Run(args);

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancel;
        try
        {
            if (args[0] == "watch")
                return await WatchExpressionsAsync(args, cancellation.Token);
            if (args[0] == "verify")
                return await VerifyBindingsAsync(args, cancellation.Token);
            if (args[0] == "explain")
                return ExplainReport.Run(args, cancellation.Token);
            if (args[0] == "profile")
                return ProfileReport.Run(args, cancellation.Token);
            // The static performance scan does not require Windows or the WPF build targets.
            if (args[0] == "analyze" && args.Skip(1).Contains("--perf", StringComparer.Ordinal))
                return await PerfAnalyzer.RunAsync(args, cancellation.Token);

            if (!TryReadOptions(args, out var apply, out var mode, out var scratchOption, out var renamePreview, out var json, out var projectOption, out var migrationFiles, out var reportOutput, out var failOnBroken, out var baseline))
            {
                Console.Error.WriteLine(Usage);
                return 2;
            }

            if (!OperatingSystem.IsWindows())
            {
                Console.Error.WriteLine("Typed XAML migration analysis requires the Windows WPF build targets.");
                return 2;
            }

            var input = Path.GetFullPath(args[1]);
            var scratch = Path.TrimEndingDirectorySeparator(Path.GetFullPath(scratchOption ?? Path.GetTempPath()));
            if (!Directory.Exists(scratch))
            {
                Console.Error.WriteLine("The scratch directory must already exist.");
                return 2;
            }

            if (args[0] == "expand")
            {
                await ExpandAsync(input, projectOption, scratch, json, cancellation.Token);
                return 0;
            }

            if (Path.GetExtension(input).ToLowerInvariant() is not (".csproj" or ".sln" or ".slnx") ||
                !File.Exists(input))
            {
                Console.Error.WriteLine("Pass an existing C# project or solution.");
                return 2;
            }

            if (renamePreview is not null && !Path.GetExtension(input).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("Pass the C# WPF project to preview a rename.");
                return 2;
            }

            if (args[0] == "doctor")
                return Doctor.Run(input, json);

            if (args[0] == "opt-out")
            {
                if (!Path.GetExtension(input).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    Console.Error.WriteLine("Pass one C# WPF project to opt out.");
                    return 2;
                }
                await OptOutAsync(input, scratch, mode, apply, cancellation.Token);
                return 0;
            }

            if (args[0] == "fix")
            {
                if (!Path.GetExtension(input).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    Console.Error.WriteLine("Pass one C# WPF project to preview or apply binding repairs.");
                    return 2;
                }
                return await FixAsync(input, scratch, apply, json, cancellation.Token);
            }

            if (args[0] == "eject")
            {
                if (!Path.GetExtension(input).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    Console.Error.WriteLine("Pass the C# WPF project to eject.");
                    return 2;
                }

                await EjectAsync(input, scratch, apply, cancellation.Token);
                return 0;
            }

            var previous = baseline.Read();
            MigrationAnalysis analysis;
            using (var run = new ToolRun(scratch))
                analysis = await run.BuildAndReadAsync(input, cancellation.Token, mode, renamePreview, redirectStdout: json);
            if (renamePreview is not null)
            {
                PrintRenamePreview(analysis.Reports, renamePreview);
                return 0;
            }

            if (migrationFiles.Count != 0)
                analysis = SelectMigrationFiles(input, analysis, migrationFiles);
            cancellation.Token.ThrowIfCancellationRequested();
            var changes = baseline.CompareOrWrite(input, analysis.Reports, previous);
            var brokenCount = json
                ? PrintJsonReport(input, analysis.Reports, reportOutput, changes)
                : PrintReport(analysis.Reports, reportOutput);
            if (!json) changes?.Print(reportOutput);
            if (mode == ScanMode.Resources)
                PrintResourceInventory(analysis);
            if (mode == ScanMode.CompactPreview)
                PrintCompactPreview(analysis);
            if (args[0] == "migrate")
                await MigrateAsync(input, analysis, apply, scratch, cancellation.Token);
            return (failOnBroken && brokenCount > 0) || (baseline.FailOnNew && changes?.NewCount > 0) ? 1 : 0;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Typed XAML tooling was canceled.");
            return 130;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
                                      InvalidOperationException or JsonException or System.Xml.XmlException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    private static bool TryReadOptions(string[] args, out bool apply, out ScanMode mode, out string? scratch,
        out RenamePreviewRequest? renamePreview, out bool json, out string? projectOption, out List<string> migrationFiles,
        out ReportOutput reportOutput, out bool failOnBroken, out BaselineOptions baseline)
    {
        baseline = new BaselineOptions();
        migrationFiles = [];
        projectOption = null;
        apply = false;
        mode = ScanMode.Bindings;
        scratch = null;
        renamePreview = null;
        json = false;
        reportOutput = ReportOutput.Full;
        failOnBroken = false;
        if (args.Length < 2 || args[0] is not ("analyze" or "migrate" or "eject" or "fix" or "expand" or "opt-out" or "doctor") || args[1].StartsWith("-", StringComparison.Ordinal))
            return false;

        for (var index = 2; index < args.Length; index++)
        {
            if (args[index] == "--scratch" && scratch is null && index + 1 < args.Length &&
                !args[index + 1].StartsWith("-", StringComparison.Ordinal))
                scratch = args[++index];
            else if (args[index] == "--file" && args[0] == "migrate" && index + 1 < args.Length &&
                !args[index + 1].StartsWith("-", StringComparison.Ordinal) &&
                Path.GetExtension(args[index + 1]).Equals(".xaml", StringComparison.OrdinalIgnoreCase))
                migrationFiles.Add(args[++index]);
            else if (args[index] == "--project" && args[0] == "expand" && projectOption is null &&
                index + 1 < args.Length && !args[index + 1].StartsWith("-", StringComparison.Ordinal))
                projectOption = args[++index];
            else if (args[index] is ("--properties" or "--extensions") && args[0] == "opt-out" && mode == ScanMode.Bindings)
                mode = args[index] == "--properties" ? ScanMode.DisableProperties : ScanMode.DisableExtensions;
            else if (args[index] == "--apply" && args[0] is ("fix" or "migrate" or "eject" or "opt-out") && !apply)
                apply = true;
            else if (args[index] is ("--resources" or "--compact-preview") && args[0] == "analyze" && mode == ScanMode.Bindings && renamePreview is null)
                mode = args[index] == "--resources" ? ScanMode.Resources : ScanMode.CompactPreview;
            else if (args[index] is ("--summary" or "--broken-only") && args[0] == "analyze" && reportOutput == ReportOutput.Full && renamePreview is null)
                reportOutput = args[index] == "--summary" ? ReportOutput.Summary : ReportOutput.BrokenOnly;
            else if (args[index] == "--fail-on-broken" && args[0] == "analyze" && !failOnBroken && renamePreview is null)
                failOnBroken = true;
            else if (args[0] == "analyze" && args[index] is "--baseline" or "--write-baseline" &&
                baseline.FileName is null && index + 1 < args.Length && !string.IsNullOrWhiteSpace(args[index + 1]) &&
                !args[index + 1].StartsWith("-", StringComparison.Ordinal))
            {
                baseline.Write = args[index] == "--write-baseline";
                baseline.FileName = args[++index];
            }
            else if (args[index] == "--fail-on-new-broken" && args[0] == "analyze" && !baseline.FailOnNew)
                baseline.FailOnNew = true;
            else if (args[index] == "--json" && !json)
                json = true;
            else if (args[index] == "--rename-preview" && args[0] == "analyze" && mode == ScanMode.Bindings && renamePreview is null &&
                reportOutput == ReportOutput.Full && !failOnBroken &&
                index + 2 < args.Length && TryReadRenamePreview(args[index + 1], args[index + 2], out renamePreview))
                index += 2;
            else
                return false;
        }

        if (baseline.FileName is not null && (mode != ScanMode.Bindings || renamePreview is not null || failOnBroken) ||
            baseline.FailOnNew && (baseline.FileName is null || baseline.Write)) return false;
        if (json && args[0] is not ("fix" or "expand" or "analyze" or "doctor"))
            return false;
        if (json && args[0] == "analyze")
        {
            if (mode != ScanMode.Bindings) return false;
            if (renamePreview is not null)
                renamePreview = renamePreview with { Json = true };
        }
        return true;
    }

    private static int PrintReport(IReadOnlyList<ProjectScan> reports, ReportOutput output = ReportOutput.Full)
    {
        foreach (var scan in reports.OrderBy(report => report.Project, StringComparer.OrdinalIgnoreCase)
                                    .ThenBy(report => report.Framework, StringComparer.Ordinal))
            Console.WriteLine($"{scan.Project} [{scan.Framework}] — {scan.XamlFiles} XAML file(s)");

        // Count each source location once per project, using the most conservative
        // result when different target frameworks reach different conclusions.
        var sites = reports.SelectMany(scan => scan.Findings.Select(finding => (scan, finding)))
            .GroupBy(item => new BindingLocation(item.scan.Project, item.finding.File, item.finding.Line, item.finding.Column))
            .Select(site => (Location: site.Key, State: site.Max(item => item.finding.State), Results: site))
            .OrderBy(site => site.Location.Project, StringComparer.OrdinalIgnoreCase)
            .ThenBy(site => site.Location.File, StringComparer.OrdinalIgnoreCase)
            .ThenBy(site => site.Location.Line)
            .ThenBy(site => site.Location.Column)
            .ToArray();

        if (output != ReportOutput.Summary)
        {
            foreach (var site in sites)
            {
                if (output == ReportOutput.BrokenOnly && site.State != BindingState.Broken) continue;
                foreach (var variant in site.Results.GroupBy(item => (item.finding.State, item.finding.Message)))
                {
                    if (output == ReportOutput.BrokenOnly && variant.Key.State != BindingState.Broken) continue;
                    var frameworks = string.Join(", ", variant.Select(item => item.scan.Framework).Distinct(StringComparer.Ordinal)
                        .OrderBy(framework => framework, StringComparer.Ordinal));
                    var location = site.Location;
                    Console.WriteLine($"{location.File}({location.Line},{location.Column}) [{frameworks}] {variant.Key.State} — {variant.Key.Message}");
                }
            }
        }

        var broken = Count(BindingState.Broken);
        Console.WriteLine($"Valid: {Count(BindingState.Valid)}  Broken: {broken}  " +
            $"Convertible: {Count(BindingState.Convertible)}  Unverified: {Count(BindingState.Unverified)}");
        return broken;
        int Count(BindingState state) => sites.Count(site => site.State == state);
    }

    private static int PrintJsonReport(string input, IReadOnlyList<ProjectScan> reports, ReportOutput output, BaselineChanges? changes)
    {
        var projects = reports.OrderBy(report => report.Project, StringComparer.OrdinalIgnoreCase)
            .ThenBy(report => report.Framework, StringComparer.Ordinal)
            .Select(scan => new { project = scan.Project, framework = scan.Framework, xamlFiles = scan.XamlFiles })
            .ToArray();

        var sites = reports.SelectMany(scan => scan.Findings.Select(finding => (scan, finding)))
            .GroupBy(item => new BindingLocation(item.scan.Project, item.finding.File, item.finding.Line, item.finding.Column))
            .Select(site => (Location: site.Key, State: site.Max(item => item.finding.State), Results: site))
            .OrderBy(site => site.Location.Project, StringComparer.OrdinalIgnoreCase)
            .ThenBy(site => site.Location.File, StringComparer.OrdinalIgnoreCase)
            .ThenBy(site => site.Location.Line)
            .ThenBy(site => site.Location.Column)
            .ToArray();

        var findings = new List<object>();
        if (output != ReportOutput.Summary)
        {
            foreach (var site in sites)
            {
                if (output == ReportOutput.BrokenOnly && site.State != BindingState.Broken) continue;
                foreach (var variant in site.Results.GroupBy(item => (item.finding.State, item.finding.Message)))
                {
                    if (output == ReportOutput.BrokenOnly && variant.Key.State != BindingState.Broken) continue;
                    var frameworks = variant.Select(item => item.scan.Framework).Distinct(StringComparer.Ordinal)
                        .OrderBy(framework => framework, StringComparer.Ordinal).ToArray();
                    var location = site.Location;
                    findings.Add(new
                    {
                        project = location.Project,
                        file = location.File,
                        line = location.Line,
                        column = location.Column,
                        frameworks,
                        state = variant.Key.State.ToString(),
                        message = variant.Key.Message
                    });
                }
            }
        }

        int Count(BindingState state) => sites.Count(site => site.State == state);
        var broken = Count(BindingState.Broken);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            input,
            projects,
            summary = new
            {
                valid = Count(BindingState.Valid),
                broken,
                convertible = Count(BindingState.Convertible),
                unverified = Count(BindingState.Unverified)
            },
            findings,
            baseline = changes?.ToReport(output)
        }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }));
        return broken;
    }

    // Higher values take precedence when a source location differs across frameworks.
    private enum BindingState { Convertible, Valid, Unverified, Broken }

    private readonly record struct BindingLocation(string Project, string File, int Line, int Column)
    {
        public bool Equals(BindingLocation other) => Line == other.Line && Column == other.Column &&
            StringComparer.OrdinalIgnoreCase.Equals(Project, other.Project) &&
            StringComparer.OrdinalIgnoreCase.Equals(File, other.File);

        public override int GetHashCode() => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(Project),
            StringComparer.OrdinalIgnoreCase.GetHashCode(File), Line, Column);
    }

    private sealed record BindingFinding(BindingState State, string Message, string File, int Line, int Column,
        EditPlan? Plan, BindingIdentity? Identity = null);
    private sealed record ProjectScan(string Project, string Framework, IReadOnlySet<string> Files,
        IReadOnlyList<BindingFinding> Findings, IReadOnlySet<string>? NativePages, ResourceInventory? Resources,
        RenamePreviewReport? RenamePreview, CompactFinding[]? Compact)
    {
        public int XamlFiles => Files.Count;
    }

    private sealed record ProjectFile(string Project, string Framework, string File);
    private sealed record MigrationAnalysis(IReadOnlyList<ProjectScan> Reports, IReadOnlyList<ProjectFile> KnownSources);

    private sealed class ToolRun : IDisposable
    {
        private readonly string scratch;
        private readonly string workspace;

        public string Workspace => workspace;

        public ToolRun(string scratch)
        {
            this.scratch = scratch;
            workspace = Path.Combine(scratch, "typed-xaml-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workspace);
        }

        public async Task<MigrationAnalysis> BuildAndReadAsync(string project, CancellationToken token, ScanMode mode = ScanMode.Bindings,
            RenamePreviewRequest? renamePreview = null, string? verifyOptOut = null, bool redirectStdout = false)
        {
            token.ThrowIfCancellationRequested();
            if (workspace.Contains(',') || workspace.Contains(';'))
                throw new ArgumentException("Choose a scratch directory without commas or semicolons, which are separators in compiler arguments.");
            var hookChecks = new ProjectHookChecks(project);
            await hookChecks.CheckGraphAsync(token);

            var analyzerPath = Path.Combine(AppContext.BaseDirectory, "analyzers");
            if (!File.Exists(Path.Combine(analyzerPath, "TypedXaml.Wpf.Generator.dll")))
                throw new IOException("The Typed XAML tool is missing its compiler analyzer payload.");

            var analyzerDestination = Directory.CreateDirectory(Path.Combine(workspace, "analyzers")).FullName;
            foreach (var path in Directory.EnumerateFiles(analyzerPath, "*.dll"))
                File.Copy(path, Path.Combine(analyzerDestination, Path.GetFileName(path)));
            Directory.CreateDirectory(Path.Combine(workspace, "reports"));
            var targets = Path.Combine(workspace, "Analyze.targets");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Analyze.targets"), targets);
            File.WriteAllText(Path.Combine(workspace, "scan-input.txt"), "");

            var start = CreateBuildStart(project, Path.Combine(workspace, "build"),
                [$"-p:CustomAfterMicrosoftCommonTargets={targets}"]);
            if (verifyOptOut is not null)
            {
                start.Environment["_TypedXamlVerifyOptOutProject"] = project;
                start.Environment["_TypedXamlVerifyOptOut"] = verifyOptOut;
            }
            if (mode == ScanMode.CompactPreview) start.ArgumentList.Add("-p:_TypedXamlRequestCompactPreview=true");
            if (mode == ScanMode.Resources) start.ArgumentList.Add("-p:_TypedXamlRequestResourceInventory=true");
            if (renamePreview is not null)
            {
                start.ArgumentList.Add($"-p:_TypedXamlRenamePreviewProperty={renamePreview.Property}");
                start.ArgumentList.Add($"-p:_TypedXamlRenamePreviewNewName={renamePreview.NewName}");
                // Scope this global request to the input project without passing a path as an MSBuild value.
                start.ArgumentList.Add($"-p:_TypedXamlRenamePreviewProjectHash={GetRenamePreviewProjectHash(project)}");
            }

            // Keep stdout machine-readable even if the SDK prints warnings or a build summary.
            start.RedirectStandardOutput = redirectStdout || renamePreview?.Json == true;
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the .NET SDK.");
            var log = start.RedirectStandardOutput
                ? process.StandardOutput.BaseStream.CopyToAsync(Console.OpenStandardError(), token) : Task.CompletedTask;
            await WaitForSdkAsync(process, token);
            await log;
            if (process.ExitCode != 0)
                throw new InvalidOperationException(renamePreview is null
                    ? "The build failed. A complete Typed XAML migration report is unavailable."
                    : "The build failed. The XAML rename preview is unavailable.");

            var reports = ReadReports(Path.Combine(workspace, "reports"), mode, renamePreview, project);
            await hookChecks.CheckReportedProjectsAsync(reports, token);
            return new MigrationAnalysis(reports, hookChecks.KnownSources);
        }

        public void Dispose()
        {
            var directory = new DirectoryInfo(workspace);
            if (!directory.Exists) return;
            if (!string.Equals(directory.Parent?.FullName, scratch, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Could not safely remove the temporary analysis folder {workspace}.");
            for (var ancestor = directory; ancestor is not null; ancestor = ancestor.Parent)
                if ((ancestor.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Could not safely remove the temporary analysis folder {workspace}.");
            directory.Delete(recursive: true);
        }
    }

    private static ProcessStartInfo CreateBuildStart(string project, string artifacts, IReadOnlyList<string> options)
    {
        var start = CreateSdkStart(project);
        // WPF temporary compiles can share one intermediate assembly across
        // target frameworks even when the final assemblies use distinct paths.
        foreach (var argument in new[]
        {
            "build", project, "--artifacts-path", artifacts,
            "--disable-build-servers", "--verbosity", "quiet", "-m:1", "-nr:false"
        })
            start.ArgumentList.Add(argument);
        foreach (var option in options)
            start.ArgumentList.Add(option);
        return start;
    }

    private static ProcessStartInfo CreateSdkStart(string project)
    {
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        var start = new ProcessStartInfo(string.IsNullOrWhiteSpace(host) ? "dotnet" : host)
        {
            WorkingDirectory = Path.GetDirectoryName(project)!,
            UseShellExecute = false
        };
        start.Environment["DOTNET_NOLOGO"] = "true";
        return start;
    }

    private static async Task WaitForSdkAsync(Process process, CancellationToken token)
    {
        try
        {
            await process.WaitForExitAsync(token);
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited) { }
            catch (System.ComponentModel.Win32Exception) when (process.HasExited) { }
            await process.WaitForExitAsync();
            throw;
        }
    }

    private static IReadOnlyList<ProjectScan> ReadReports(string directory, ScanMode mode,
        RenamePreviewRequest? renamePreview, string project)
    {
        var receipts = Directory.GetFiles(directory, "*.scan");
        if (receipts.Length == 0)
            throw new InvalidDataException("The build produced no C# WPF migration scans.");
        var reports = new List<ProjectScan>(receipts.Length);
        foreach (var receipt in receipts)
        {
            try { reports.Add(ReadReport(receipt, mode, renamePreview, project)); }
            catch (Exception error) when (error is KeyNotFoundException or FormatException or
                                         OverflowException or IndexOutOfRangeException)
            {
                throw new InvalidDataException($"Invalid Typed XAML compiler report {Path.GetFileName(receipt)}.", error);
            }
        }
        return reports;
    }

    private static ProjectScan ReadReport(string receipt, ScanMode mode, RenamePreviewRequest? renamePreview, string project)
    {
        var context = File.ReadAllLines(receipt);
        if (context.Length != 4 || !Path.IsPathFullyQualified(context[0]) || string.IsNullOrWhiteSpace(context[1]) ||
            !int.TryParse(context[2], NumberStyles.None, CultureInfo.InvariantCulture, out var expectedFiles) ||
            context[3] is not ("Native" or "Stock"))
            throw new InvalidDataException("A WPF migration scan did not identify its project and target framework.");
        var reportPath = Path.ChangeExtension(receipt, ".sarif");
        if (!File.Exists(reportPath))
            throw IncompleteReport(context);

        using var stream = File.OpenRead(reportPath);
        using var report = JsonDocument.Parse(stream);
        Match? coverage = null;
        IReadOnlySet<string>? xamlFiles = null;
        string? inventoryJson = null;
        string? renamePreviewJson = null;
        var hasStableEditProof = false;
        var findings = new List<BindingFinding>();
        foreach (var run in report.RootElement.GetProperty("runs").EnumerateArray())
        {
            if (!run.TryGetProperty("results", out var results)) continue;
            foreach (var result in results.EnumerateArray())
            {
                var code = result.GetProperty("ruleId").GetString();
                if (code == "TX0705")
                    throw renamePreview is null ? IncompleteReport(context) :
                        new InvalidDataException($"Could not preview the rename in {context[0]} [{context[1]}]. {ReadMessage(result)}");
                if (code == "TX0700")
                {
                    if (coverage is not null) throw IncompleteReport(context);
                    coverage = CoveragePattern().Match(ReadMessage(result));
                    var filesJson = ReadCustomProperty(result, "TypedXamlFiles") ?? throw IncompleteReport(context);
                    var files = JsonSerializer.Deserialize<string[]>(filesJson) ?? throw IncompleteReport(context);
                    if (files.Any(file => file is null || !Path.IsPathFullyQualified(file)))
                        throw IncompleteReport(context);
                    xamlFiles = files.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (xamlFiles.Count != files.Length) throw IncompleteReport(context);
                    hasStableEditProof = ReadCustomProperty(result, "TypedXamlMigrationEditProof") == "StableClrPropertyV1";
                    if (mode == ScanMode.Resources) inventoryJson = ReadCustomProperty(result, "TypedXamlResourceInventory");
                    if (mode == ScanMode.CompactPreview) inventoryJson = ReadCustomProperty(result, "TypedXamlCompactPreview");
                    if (renamePreview is not null) renamePreviewJson = ReadCustomProperty(result, "TypedXamlRenamePreview");
                    continue;
                }

                BindingState? state = code switch
                {
                    "TX0701" => BindingState.Valid,
                    "TX0702" => BindingState.Broken,
                    "TX0703" => BindingState.Convertible,
                    "TX0704" => BindingState.Unverified,
                    _ => null
                };
                if (state is null) continue;
                var location = result.GetProperty("locations")[0].GetProperty("physicalLocation");
                var file = ReadFilePath(location.GetProperty("artifactLocation"), context[0]);
                var region = location.GetProperty("region");
                findings.Add(new BindingFinding(state.Value, ReadMessage(result), file,
                    region.GetProperty("startLine").GetInt32(), region.GetProperty("startColumn").GetInt32(),
                    state == BindingState.Convertible ? ReadEditPlan(result, context) : null,
                    state == BindingState.Broken ? BindingIdentity.Read(result) : null));
            }
        }

        if (coverage?.Success != true ||
            !string.Equals(coverage.Groups["Project"].Value, context[0], StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(coverage.Groups["Framework"].Value, context[1], StringComparison.Ordinal) ||
            ReadCount(coverage.Groups["Files"].Value) != expectedFiles || xamlFiles?.Count != expectedFiles ||
            findings.Any(finding => !xamlFiles!.Contains(finding.File)) ||
            Enum.GetValues<BindingState>().Any(state => ReadCount(coverage.Groups[state.ToString()].Value) != findings.Count(finding => finding.State == state)))
            throw IncompleteReport(context);
        findings.RemoveAll(finding => finding.Plan is { } plan && plan.Edits.Any(edit =>
            edit.OldText.Length > 0 && !StartsWithMarkupBrace(edit.OldText)));
        if (!hasStableEditProof)
        {
            for (var index = 0; index < findings.Count; index++)
            {
                var finding = findings[index];
                if (finding.State != BindingState.Convertible) continue;
                findings[index] = finding with
                {
                    State = BindingState.Unverified,
                    Message = "The installed TypedXaml.Wpf analyzer does not verify which CLR property WPF reads at runtime. Upgrade it to preview or apply this conversion.",
                    Plan = null
                };
            }
        }
        var previewRequested = renamePreview is not null &&
            string.Equals(Path.GetFullPath(context[0]), project, StringComparison.OrdinalIgnoreCase);
        if (previewRequested && context[3] == "Native" && !File.Exists(Path.ChangeExtension(receipt, ".native")))
            throw new InvalidDataException($"Native XAML page coverage is unavailable for {context[0]} [{context[1]}].");

        var nativePages = context[3] == "Native" ? ReadNativeMigrationPages(receipt, context, xamlFiles!) : null;
        var inventory = mode == ScanMode.Resources ? ReadResourceInventory(inventoryJson, xamlFiles!, context[0], context[1]) : null;
        var preview = previewRequested ?
            ReadRenamePreviewReport(renamePreviewJson, context, xamlFiles!, nativePages, renamePreview!) : null;
        return new ProjectScan(context[0], context[1], xamlFiles!, findings, nativePages, inventory, preview,
            mode == ScanMode.CompactPreview ? ReadCompactPreview(inventoryJson, xamlFiles!, context[0]) : null);
    }

    private static bool StartsWithMarkupBrace(string authoredValue)
    {
        // An installed Native analyzer can be older than this tool. Its edit
        // replaces the entire raw value, so prove that WPF sees an opening brace
        // as the first character, including when it is an XML character reference.
        if (authoredValue[0] == '{') return true;
        if (!authoredValue.StartsWith("&#", StringComparison.Ordinal)) return false;

        var hex = authoredValue.Length > 2 && authoredValue[2] == 'x';
        var start = hex ? 3 : 2;
        var end = authoredValue.IndexOf(';');
        return end > start &&
            int.TryParse(authoredValue.AsSpan(start, end - start),
                hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out var codePoint) &&
            codePoint == '{';
    }

    private static IReadOnlySet<string> ReadNativeMigrationPages(string receipt, string[] context, IReadOnlySet<string> authoredFiles)
    {
        var ownership = Path.ChangeExtension(receipt, ".native");
        if (!File.Exists(ownership)) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var lines = File.ReadAllLines(ownership);
        if (lines is not ["Native", ..] || lines.Skip(1).Any(path => !Path.IsPathFullyQualified(path)))
            throw IncompleteReport(context);
        var pages = lines.Skip(1).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (pages.Count != lines.Length - 1 || !pages.IsSubsetOf(authoredFiles))
            throw IncompleteReport(context);
        return pages;
    }

    private static EditPlan ReadEditPlan(JsonElement result, string[] context)
    {
        var editsJson = ReadCustomProperty(result, "TypedXamlEdits");
        var hash = ReadCustomProperty(result, "TypedXamlSourceHash");
        if (editsJson is null || hash is null || hash.Length != 64 || !hash.All(char.IsAsciiHexDigit))
            throw IncompleteReport(context);
        var edits = JsonSerializer.Deserialize<TextEdit[]>(editsJson);
        if (edits is null || edits.Length == 0 ||
            edits.Any(edit => edit is null || edit.Start < 0 || edit.OldText is null || edit.NewText is null))
            throw IncompleteReport(context);
        return new EditPlan(hash, edits);
    }

    private static string? ReadCustomProperty(JsonElement result, string name)
    {
        return result.TryGetProperty("properties", out var properties) &&
               properties.TryGetProperty("customProperties", out var custom) &&
               custom.TryGetProperty(name, out var value) ? value.GetString() : null;
    }

    private static InvalidDataException IncompleteReport(string[] context) =>
        new($"Incomplete Typed XAML analyzer report for {context[0]} [{context[1]}]. Check analyzer and diagnostic settings.");

    private static int ReadCount(string text) => int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);

    private static string ReadMessage(JsonElement result) =>
        result.GetProperty("message").GetProperty("text").GetString() ?? "";

    private static string ReadFilePath(JsonElement artifact, string project)
    {
        var value = artifact.GetProperty("uri").GetString() ?? throw new InvalidDataException("A binding finding has no file.");
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.IsFile)
            return uri.LocalPath;
        return Path.GetFullPath(Uri.UnescapeDataString(value), Path.GetDirectoryName(project)!);
    }

    [GeneratedRegex(@"^Analyzed (?<Files>\d+) XAML file\(s\) in (?<Project>.+) \((?<Framework>[^()]*)\)\. Valid=(?<Valid>\d+) Broken=(?<Broken>\d+) Convertible=(?<Convertible>\d+) Unverified=(?<Unverified>\d+)\.$",
        RegexOptions.CultureInvariant)]
    private static partial Regex CoveragePattern();
}
