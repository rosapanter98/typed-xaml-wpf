# Build and test Typed XAML for WPF

## Try the Native preview

On Windows, use the .NET 10 SDK and PowerShell. Build the package from this
fork to try the Native backend.

```powershell
git clone --recurse-submodules https://github.com/rosapanter98/typed-xaml-wpf.git
Set-Location typed-xaml-wpf
dotnet pack src/XamlToCSharpGenerator.Generator.WPF/XamlToCSharpGenerator.Generator.WPF.csproj -c Release -o artifacts/local-packages
```

## Enable a WPF view

Add the build properties and items below to your project. Replace the
package source path with the folder created by `dotnet pack`. The `Page`
item opts in just this view.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <Nullable>enable</Nullable>
    <WpfXsgEnabled>true</WpfXsgEnabled>
    <WpfXsgBackend>Native</WpfXsgBackend>
    <WpfXsgDefaultCompile>false</WpfXsgDefaultCompile>
    <RestoreAdditionalProjectSources>$(RestoreAdditionalProjectSources);C:\path\to\typed-xaml-wpf\artifacts\local-packages</RestoreAdditionalProjectSources>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="CommunityToolkit.Mvvm" Version="8.4.2" />
    <PackageReference Include="TypedXaml.Wpf"
                      Version="0.1.0-preview.1"
                      PrivateAssets="all" />
    <Page Update="CheckoutView.xaml" WpfXsgCompile="true" />
  </ItemGroup>
</Project>
```

Continue with the [typed binding example](../README.md#use-a-typed-binding).

## Run regression tests

From the repository root, run the package and WPF smoke tests:

```powershell
$run = Join-Path ([IO.Path]::GetTempPath()) ('wxsg-native-' + [guid]::NewGuid())
& .\eng\Test-Native.ps1 -OutputRoot $run
```

The script builds a local package, runs the Native tests, and builds and
exercises a WPF consumer that references only the package. It writes the
feed, test results, and logs under the run directory.

For changes to the compiler or test harness, see the
[generated file protocol](NativePublication.md) and
[sample regression conventions](regression-infra.md).

## Release a version

Keep development on short-lived branches and merge tested changes to `main`.
The package version is set in `Directory.Build.props`. Tag the exact release
commit with that version, for example `v0.1.0-preview.1`.

Set up [NuGet Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing)
for the personal NuGet account that will own the package.

| Policy field | Value |
| --- | --- |
| Repository owner | `rosapanter98` |
| Repository | `typed-xaml-wpf` |
| Workflow file | `publish-nuget.yml` |
| Environment | Leave empty |
| Package pattern | `TypedXaml.Wpf` |
| Scope | Push new packages and package versions |

Set the GitHub Actions repository variable `NUGET_USER` to that account's
NuGet.org profile name. The workflow exchanges its GitHub identity for a
short-lived publishing key.

Run the `publish-nuget.yml` workflow with publishing
disabled to build, test, and download an archive for inspection. To publish,
run the workflow from the matching version tag on `main` with the publish
option enabled. Use GitHub CLI to select the tag:

```powershell
gh workflow run publish-nuget.yml --repo rosapanter98/typed-xaml-wpf --ref v0.1.0-preview.1 -f publish=true
```

Once NuGet lists the version, create a matching GitHub Release with release
notes. Clone release tags with `--recurse-submodules` to fetch the pinned
compiler.
