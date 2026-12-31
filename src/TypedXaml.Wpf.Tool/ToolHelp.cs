namespace TypedXaml.Wpf.Tool;

internal static class ToolHelp
{
    internal static string Overview => $"""
        TypedXaml.Wpf.Tool {Doctor.ToolVersion}
        Run dotnet typed-xaml <command> --help for options and examples.

        Check a project
          doctor       Inspect WPF settings and package versions without building.
          analyze      Check bindings, preview renames or compare a CI baseline.
          analyze --perf [--fix [--apply]] [--json]   Scan XAML without building.

        Work on a view
          watch        Check expression eligibility or launch a Hot Reload session.
          expand       Inspect the generated WPF markup and C# for a page.
          verify       Compare the same interaction with direct bindings off and on.
          profile      Rank or compare saved binding profiles.
          explain      Inspect a saved control property capture.

        Preview changes
          fix          Suggest binding repairs.
          migrate      Convert eligible WPF bindings to typed bindings.
          opt-out      Disable compact XAML syntax.
          eject        Export a Native project to stock WPF.
          ai-rules     Print coding guidance or create a new instructions file.

        Try dotnet typed-xaml doctor MyApp.csproj
        """;

    internal const string Performance = """
        dotnet typed-xaml analyze [input] --perf [--fix [--apply]] [--json]
        dotnet typed-xaml analyze [project-or-solution] --perf --verify [--scratch <directory>] [--json]
          Scan a .csproj, .sln, .slnx, directory or .xaml file without building.
          With no input, use the only .csproj in this directory, otherwise the only .sln or .slnx.
          --fix previews repairs. Specify the intended path before adding --apply to write them.
          Run --verify separately to build trusted projects and check direct trigger coverage.
        """;

    internal const string Profile = """
        dotnet typed-xaml profile <bindings.json> [--compare <before.json>] [--sort <key>] [--top <count>] [--json]
          Read a saved binding profile. Use explain for a single control capture.
          Sort by time (default), notifications, evaluations, writes, failures, transitions, skipped or source.
          --top requires a positive integer. Comparisons show changes from before to after.
          dotnet typed-xaml profile after.json --compare before.json --sort evaluations --top 10
        """;

    internal const string Explain = """
        dotnet typed-xaml explain <capture.json> [--json]
          Inspect a control property saved with BindingProfiler.SaveExplanation.
          Use profile for aggregate counters saved with BindingProfiler.Save.
        """;

    internal static string? For(string[] args) => args[0] switch
    {
        "doctor" => """
            dotnet typed-xaml doctor <project.csproj|solution.sln|solution.slnx> [--json]
              Check WPF settings and package versions without building. Exit code 1 indicates issues.
              dotnet typed-xaml doctor MyApp.sln
            """,
        "analyze" when args.Contains("--perf") => Performance,
        "analyze" => """
            dotnet typed-xaml analyze <input> [--summary|--broken-only] [--fail-on-broken] [--json]
            dotnet typed-xaml analyze <input> (--write-baseline <new-file> | --baseline <file> [--fail-on-new-broken]) [--summary|--broken-only] [--json]
            dotnet typed-xaml analyze <input> (--resources|--compact-preview) [--summary|--broken-only] [--fail-on-broken]
            dotnet typed-xaml analyze <project.csproj> --rename-preview <Namespace.Type.Property> <NewName> [--json]
              Use a trusted .csproj, .sln or .slnx on Windows. Add --scratch <existing-directory> for build files.
              dotnet typed-xaml analyze MyApp.sln --broken-only --fail-on-broken
              For a static performance scan, see dotnet typed-xaml analyze --perf --help.
            """,
        "watch" => """
            dotnet typed-xaml watch <app.csproj> [--check | --session <new-absolute-directory>]
              Use a trusted single-target .NET 10 WPF executable on Windows.
              --check builds once and lists expression eligibility without starting the app.
              Otherwise the app starts in Debug. Save an eligible expression to reload it.
              --session keeps sources and builds in a new directory outside the project.
              dotnet typed-xaml watch MyApp.csproj --check
            """,
        "verify" => """
            dotnet typed-xaml verify <app.csproj> --scenario <Namespace.Type.Method> [--scenario <other-method>]...
              [--capture <new-directory>] [--framework <tfm>] [--scratch <directory>] [--json]
              Build a trusted .NET 8+ WPF app twice on Windows. Run each static scenario in fresh
              processes with direct bindings off and on. Use explicit assertions and disposable data.
              Choose --framework for multitargeted apps. Use an existing scratch directory and
              a new capture directory outside the projects. Use profile to read the captures.
              dotnet typed-xaml verify MyApp.csproj --scenario MyApp.Checks.Rename
            """,
        "profile" => Profile,
        "explain" => Explain,
        "expand" => """
            dotnet typed-xaml expand <view.xaml> [--project <project.csproj>] [--json] [--scratch <directory>]
              Build a trusted Native project to inspect prepared XAML and generated C#.
              Specify --project when the page has more than one possible owner.
            """,
        "fix" => """
            dotnet typed-xaml fix <project.csproj> [--json] [--apply] [--scratch <directory>]
              Build a trusted Native project and preview binding repairs. Add --apply to write and verify.
            """,
        "migrate" => """
            dotnet typed-xaml migrate <project.csproj|solution.sln|solution.slnx> [--file <view.xaml>]... [--scratch <directory>] [--apply]
              Build a trusted project or solution to preview conversions. Add --apply to edit files.
              dotnet typed-xaml migrate MyApp.csproj --file Views/Editor.xaml
            """,
        "opt-out" => """
            dotnet typed-xaml opt-out <project.csproj> [--properties|--extensions] [--scratch <directory>] [--apply]
              Preview disabling compact properties and extensions, or select one. Add --apply to edit and rebuild.
            """,
        "eject" => """
            dotnet typed-xaml eject <project.csproj> [--scratch <directory>] [--apply]
              Build a trusted Native project to preview its export to stock WPF. Add --apply to write the export.
            """,
        "ai-rules" => """
            dotnet typed-xaml ai-rules [--stdout | --format stdout]
            dotnet typed-xaml ai-rules [--format agents|copilot|cursor|llms] [--output <new-file>]
              Print guidance by default. File formats create AGENTS.md, .github/copilot-instructions.md,
              .cursor/rules/typed-xaml.mdc or llms.txt. Use --output for a different path.
              Existing files are never overwritten.
            """,
        _ => null
    };
}
