# Typed XAML for WPF CLI

Find broken bindings in an SDK-style C# WPF app and preview which bindings
you can convert to [Typed XAML](https://www.nuget.org/packages/TypedXaml.Wpf).
You can analyze an existing WPF project before adding the library.

On Windows, run these commands from your repository with the .NET 10 or 11 SDK.
Replace `MyApp.csproj` with your project path.

~~~powershell
dotnet tool install --global TypedXaml.Wpf.Tool --version 3.6.0
dotnet typed-xaml doctor .\MyApp.sln
dotnet typed-xaml analyze .\MyApp.sln --broken-only --fail-on-broken
dotnet typed-xaml analyze .\MyApp.sln --summary --json
dotnet typed-xaml analyze .\MyApp.sln --perf
dotnet typed-xaml analyze .\MyApp.sln --perf --json
dotnet typed-xaml migrate .\MyApp.csproj
dotnet typed-xaml fix .\MyApp.csproj --json
~~~

`doctor` inspects WPF projects and solutions for `<UseWPF>`, package/tool version
alignment, retired `SourceGen` settings, and active `Compact`/`HotReload` options.
It returns exit code `1` if it finds issues and supports `--json`.

`analyze` reports valid, broken, convertible and unverified bindings (including
read-only code-behind `DataContext` inference). Pass `--summary`, `--broken-only`,
`--fail-on-broken`, or `--json` for CI checks.
Pass `--perf` (optionally with `--json`) to statically analyze XAML files for
unvirtualized lists/grids (`PERF001`), `DataTrigger`s (`PERF002`),
`DynamicResource`s (`PERF003`), `MultiBinding`s/converters (`PERF004`), and
uncompiled bindings (`PERF005`) inside `DataTemplate`s without running a build.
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
Add `--json` for one result per target framework. In 3.5.0, `hotReloadCSharp`
includes the Hot Reload helper when the project generates one. `eject` omits
that helper from the exported WPF project. Run these commands on trusted
projects because they build the application.

Run `dotnet typed-xaml ai-rules --stdout` to review guidance for a coding assistant,
including [grid editing](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/GridEditing.md),
`tx:Form.IsDirty` and direct binding options.
See the [output formats and file locations](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Upgrade3.md#3-ai-assistant-rules-cli) before writing a rules file.

Use the same version of the CLI and the library for Native projects.

[Migration, rename previews and returning to stock WPF](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Migration.md)
