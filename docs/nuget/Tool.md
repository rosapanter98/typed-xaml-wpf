# Typed XAML for WPF CLI

Find broken bindings in an SDK-style C# WPF app and preview which bindings
you can convert to [Typed XAML](https://www.nuget.org/packages/TypedXaml.Wpf).
You can analyze an existing WPF project before adding the library.

On Windows, run these commands from your repository with the .NET 10 or 11 SDK.
Replace `MyApp.csproj` with your project path.

~~~powershell
dotnet tool install --global TypedXaml.Wpf.Tool
dotnet typed-xaml analyze .\MyApp.csproj
dotnet typed-xaml migrate .\MyApp.csproj
dotnet typed-xaml fix .\MyApp.csproj --json
~~~

`analyze` reports valid, broken, convertible and unverified bindings.
`migrate` previews the changes. Review the preview before running
`dotnet typed-xaml migrate .\MyApp.csproj --apply` to edit files.

`fix` reports build warnings and errors and previews verified spelling
repairs on Native pages. Add `--apply` to write the edits and rebuild.
A failed verification rolls the edits back.

For a Native project, `dotnet typed-xaml expand .\Views\Editor.xaml`
prints the prepared WPF markup and generated C# without editing the source.
Add `--json` for one result per target framework. Run it on trusted projects
because it builds the application.

Use the same version of the CLI and the library for Native projects.

[Migration, rename previews and returning to stock WPF](https://github.com/rosapanter98/typed-xaml-wpf/blob/main/docs/Migration.md)
