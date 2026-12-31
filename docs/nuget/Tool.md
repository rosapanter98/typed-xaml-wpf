# Typed XAML for WPF CLI

Find broken bindings in an SDK-style C# WPF app and preview conversions
to [Typed XAML](https://www.nuget.org/packages/TypedXaml.Wpf). You can
check an existing WPF project before adding the library.

## Start with an existing app

On Windows, use the .NET 10 or 11 SDK. Replace `MyApp.csproj` with your
project path. If the tool is already installed, use `dotnet tool update`
in place of `dotnet tool install`. Match the CLI and library versions
for Typed XAML projects.

~~~powershell
dotnet tool install --global TypedXaml.Wpf.Tool --version 3.11.0
dotnet typed-xaml --help
dotnet typed-xaml doctor .\MyApp.csproj
dotnet typed-xaml analyze .\MyApp.csproj --summary
~~~

`doctor` reads settings without building. It checks `UseWPF`, package
versions and retired `SourceGen` settings. It also lists compact syntax
and Hot Reload options. Issues return exit code `1`.

`analyze` builds the project and reports valid, broken, convertible and
unverified bindings. It can infer some `DataContext` types from code-behind.
Use trusted projects for commands that run MSBuild. Both commands accept
`.sln` and `.slnx` files and support `--json`. Use
`dotnet typed-xaml analyze --help` for supported combinations.

## Check bindings in CI

To fail on any broken binding, run
`dotnet typed-xaml analyze MyApp.sln --broken-only --fail-on-broken`.

To flag only new failures, create a baseline once. Review it and check it
into source control. The CLI refuses to overwrite an existing baseline.

~~~powershell
dotnet typed-xaml analyze MyApp.sln --write-baseline binding-baseline.json
~~~

In CI, compare against the reviewed baseline. The tool matches each
project and target framework independently, even after lines move.

~~~powershell
dotnet typed-xaml analyze MyApp.sln --baseline binding-baseline.json --fail-on-new-broken --json
~~~

## Preview changes

~~~powershell
dotnet typed-xaml migrate MyApp.csproj
dotnet typed-xaml fix MyApp.csproj --json
dotnet typed-xaml expand .\Views\Editor.xaml --project MyApp.csproj
~~~

- `migrate` previews conversions. Repeat `--file` to limit edits to specific pages.
- `fix` reports build diagnostics and previews spelling repairs on Native pages.
- `expand` prints prepared markup and generated C# for a Native page. Use
  `--json` for per-framework output, including `hotReloadCSharp` when generated.
- `analyze MyApp.csproj --compact-preview` checks for naming conflicts.
  `opt-out` previews disabling compact properties, extensions or both.
- `eject` previews a stock WPF export. It omits the Hot Reload helper.

If you installed the package first, `migrate` only edits bindings on
pages already compiled by Native. A design-time `d:DataContext` can prove
a path is convertible while the page still needs a runtime type. If the
runtime model matches, add the suggested `Scope.DataType` alongside
`d:DataContext`. Use the prefix mapped to `urn:typed-xaml` and preview again.

Review the preview before adding `--apply` to `migrate`, `fix`, `opt-out`
or `eject`. See [migration, rename previews and returning to stock WPF](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Migration.md).

## Find performance issues

Run a static scan on a project, solution, folder or XAML file without building.
With no path the CLI picks the only `.csproj` in the current directory,
otherwise the only solution. Specify the path when using `--apply`.

~~~powershell
dotnet typed-xaml analyze .\Views\Editor.xaml --perf
dotnet typed-xaml analyze MyApp.sln --perf --fix --json
~~~

`--fix` previews repairs to disabled virtualization on `ListBox`, `ListView`
and `DataGrid` (`PERF001`) and simple path bindings in typed templates
(`PERF005`). Review the `fixes` array before adding `--apply`. Plain
`ItemsControl` findings require manual review. Converting bindings requires
a project that compiles Typed XAML.

The scan also flags template triggers (`PERF002`), dynamic resources
(`PERF003`), and converters, `MultiBinding` or `PriorityBinding` (`PERF004`).
Check fallback behavior before changing bindings. The static scan cannot
resolve every external resource or determine a template's runtime host.

Run `dotnet typed-xaml analyze MyApp.sln --perf --verify` separately from
`--fix`. It builds trusted projects and lowers `PERF002` to informational
only when the compiler confirms direct triggers across all checked
configurations and frameworks.

## Check or reload expressions

For a trusted single-target .NET 10 WPF executable, run
`dotnet typed-xaml watch MyApp.csproj --check` to build once and list
eligible expressions without starting the app. Omit `--check` to launch
in Debug. Save a supported `TextBlock.Text` expression and wait for
`Expression update applied.` Press Ctrl+C to stop.
See [supported edits and session options](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/ExpressionHotReload.md).

## Verify an interaction and read captures

[Add a scenario](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/BindingProfiler.md#verify-a-wpf-interaction)
to a trusted .NET 8+ WPF app. For example, if `MyApp.Checks.Rename` exists,
run this from the directory above the project. Choose a new capture directory
outside the app and its referenced projects.

~~~powershell
dotnet typed-xaml verify MyApp/MyApp.csproj --scenario MyApp.Checks.Rename --capture ./profiles
dotnet typed-xaml profile ./profiles/001-direct.json --sort failures --top 10
~~~

`verify` builds twice with direct bindings off and on. Repeat `--scenario`
to reuse the builds. Each scenario runs in fresh processes in place of normal
startup and needs explicit assertions, disposable data and at least one
exercised direct binding. If you use NuGet lock files, restore the project
before running `verify` or `watch`.

- `profile` reads [binding counters](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/BindingProfiler.md).
  Use `--sort skipped` to inspect inactive expression and trigger inputs.
  WPF sites have no runtime counters.
- `dotnet typed-xaml profile after.json --compare before.json --sort evaluations`
  shows changes from before to after. Add `--json` for site and dispatcher counters.
- `dotnet typed-xaml explain save.json` reads a [single control capture](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/BindingProfiler.md#explain-a-control)
  without launching the app.

## Share coding guidance

Run `dotnet typed-xaml ai-rules --stdout` to review guidance for a coding
assistant. Use `--format agents`, `copilot`, `cursor` or `llms` to create
a file. Existing instructions are never overwritten.
See the [output formats and file locations](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Upgrade3.md#3-ai-assistant-rules-cli).
