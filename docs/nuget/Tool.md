# Typed XAML for WPF CLI

Find broken bindings in an SDK-style C# WPF app and preview which bindings
you can convert to [Typed XAML](https://www.nuget.org/packages/TypedXaml.Wpf).
You can analyze an existing WPF project before adding the library.

On Windows, run these commands from your repository with the .NET 10 or 11 SDK.
Replace `MyApp.csproj` with your project path.

~~~powershell
dotnet tool install --global TypedXaml.Wpf.Tool --version 3.10.0
dotnet typed-xaml doctor .\MyApp.sln
dotnet typed-xaml analyze .\MyApp.sln --broken-only --fail-on-broken
dotnet typed-xaml analyze .\MyApp.sln --write-baseline bindings.json
dotnet typed-xaml analyze .\MyApp.sln --baseline bindings.json --fail-on-new-broken
dotnet typed-xaml analyze .\MyApp.sln --summary --json
dotnet typed-xaml analyze .\MyApp.sln --perf
dotnet typed-xaml analyze .\MyApp.sln --perf --json
dotnet typed-xaml analyze .\MyApp.sln --perf --verify
dotnet typed-xaml analyze .\MyApp.csproj --perf --verify
dotnet typed-xaml analyze .\MyApp.sln --perf --fix
dotnet typed-xaml analyze .\MyApp.sln --perf --fix --apply
dotnet typed-xaml migrate .\MyApp.csproj
dotnet typed-xaml fix .\MyApp.csproj --json
dotnet typed-xaml watch .\MyApp.csproj
dotnet typed-xaml verify .\MyApp.csproj --scenario MyApp.Checks.Rename
dotnet typed-xaml explain .\save.json
~~~

`doctor` inspects WPF projects and solutions for `<UseWPF>`, package/tool version
alignment, retired `SourceGen` settings, and active `Compact`/`HotReload` options.
It returns exit code `1` if it finds issues and supports `--json`.

`analyze` reports valid, broken, convertible and unverified bindings (including
read-only code-behind `DataContext` inference). Pass `--summary`, `--broken-only`,
`--fail-on-broken`, or `--json` for CI checks.

To adopt the check in an existing project, capture a baseline once with
`--write-baseline`, review it and use `--baseline` with `--fail-on-new-broken`
in CI. The tool matches each project and framework independently, even after
lines move. It never overwrites an existing baseline.

Use [verify](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/BindingProfiler.md#verify-a-wpf-interaction)
to build a trusted WPF application with direct bindings off and on. Both
processes run your named scenario in place of normal startup. Use explicit
assertions and isolated test data. A comparison requires an exercised
direct binding. Use [explain](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/BindingProfiler.md#explain-a-control)
to inspect a saved Debug control capture without starting the app.

Run `dotnet typed-xaml profile bindings.json` to inspect a local Debug
capture. Use `--sort failures` or `--sort notifications --top 10` to find
the relevant binding locations. Unmeasured WPF sites have no counters.
Compare two captures with
`dotnet typed-xaml profile after.json --compare before.json --sort evaluations`.
The report shows signed changes from before to after. It adjusts for each
capture's clock frequency and keeps unobserved or ambiguous sites out of
the deltas. Add `--json` for individual site and dispatcher counters.

Run `dotnet typed-xaml watch MyApp.csproj` to launch a trusted single-target
.NET 10 WPF executable in Debug. Save an eligible one-way `TextBlock.Text`
expression to update the running view. Wait for `Expression update applied.`
to confirm the runtime received it. Invalid expressions leave the last good
evaluator in place. Changed inputs and other structural edits need a rebuild.
Use `--session <new-absolute-directory>` outside the project to keep the
temporary sources and builds. Press Ctrl+C to stop.

Run `analyze --perf` with a project, solution, folder or XAML file for a static
review without building the app. Add `--json` for findings by file and rule.
Use `--verify` separately on a trusted project or solution to build it and
lower `PERF002` to `Info` only for compiler-confirmed direct triggers across
all checked configurations and frameworks.
Add `--fix` to preview changes to disabled virtualization settings on
`ListBox`, `ListView` and `DataGrid` (`PERF001`) and simple path bindings
in typed data templates (`PERF005`). Plain `ItemsControl` findings require
manual review. Converting bindings requires a project that compiles Typed
XAML. With `--fix --json`, the report includes a `fixes` array. Review the
preview, add `--apply` to write the changes, then build and test the views.

- `PERF001` checks list and grid virtualization. It follows `ItemsPanel` references
  through visible dictionaries in the same file, including inline merges.
  Static references see prior entries. Dynamic references can use local
  style resources. External dictionaries and the runtime host of a reusable
  template can leave a reference unresolved.
- Inside data templates, `PERF002` flags `DataTrigger` and `MultiDataTrigger`,
  `PERF003` flags `DynamicResource`, `PERF004` flags `MultiBinding`, `PriorityBinding`
  and converters, and `PERF005` flags uncompiled bindings.

Use findings to choose what to measure. For example, check whether a
`PriorityBinding` relies on asynchronous fallback before replacing it.

For a **trusted** Windows project or solution, `--perf --verify` runs
builds to check the compiler's trigger decisions. It marks `PERF002` as
informational only when the trigger compiles directly across the checked
configurations and frameworks. Missing or stale evidence keeps the warning.
Run this separately from `--fix`.

Use `analyze MyApp.csproj --compact-preview` to check for naming conflicts
before adopting 2.0 defaults. Preview a project change with
`dotnet typed-xaml opt-out MyApp.csproj`. Add `--properties` or `--extensions`
for a narrower edit. Only `--apply` writes the change and rebuilds the project.
If verification fails, the CLI restores the project file.

`migrate` previews the changes. Review the preview before running
`dotnet typed-xaml migrate .\MyApp.csproj --apply` to edit files.

`fix` reports build warnings and errors and previews verified spelling
repairs on Native pages. Add `--apply` to write the edits and rebuild.
A failed verification rolls the edits back.

For a Native project, `dotnet typed-xaml expand .\Views\Editor.xaml`
prints the prepared WPF markup and generated C# without editing the source.
Add `--json` for one result per target framework. `hotReloadCSharp`
includes the Hot Reload helper when the project generates one. `eject` omits
that helper from the exported WPF project. Run these commands on trusted
projects because they build the application.

Run `dotnet typed-xaml ai-rules --stdout` to review guidance for a coding assistant,
including [grid editing](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/GridEditing.md),
`tx:Match`, typed method arguments, localization, theme checks and direct
bindings for eligible cells and template triggers.
See the [output formats and file locations](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Upgrade3.md#3-ai-assistant-rules-cli) before writing a rules file.

Use the same version of the CLI and the library for Native projects.

[Migration, rename previews and returning to stock WPF](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Migration.md)
