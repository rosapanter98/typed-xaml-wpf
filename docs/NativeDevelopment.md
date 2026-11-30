# Build and test Typed XAML for WPF

## Tested compatibility

Use the .NET 10.0.4xx or .NET 11 SDK for the Native backend on Windows.

| Backend | App targets checked |
| --- | --- |
| Native | `net8.0-windows`, `net10.0-windows`, and `net11.0-windows` |
| SourceGen | `net8.0-windows`, `net10.0-windows`, and an SDK-style `net48` smoke project using the .NET 10.0.4xx SDK |

An app's target framework can be older than its build SDK. The .NET 8 SDK
and early .NET 10 SDKs lack the Roslyn version needed to load the packaged
analyzer. Use a [Microsoft-supported .NET runtime](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
for new deployments. The Native sample was checked with Visual Studio 18.12
MSBuild. Designer and Hot Reload compatibility varies by scenario.

## Build a local package

On Windows, use the .NET 10.0.4xx SDK and PowerShell.

```powershell
git clone --recurse-submodules https://github.com/rosapanter98/typed-xaml-wpf.git
Set-Location typed-xaml-wpf
dotnet pack src/XamlToCSharpGenerator.Generator.WPF/XamlToCSharpGenerator.Generator.WPF.csproj -c Release -o artifacts/local-packages
```

To install your local build, add the full path to `artifacts/local-packages`
as a package source in NuGet.Config or in Visual Studio.

## Enable a WPF view

For the Native backend, use a C# WPF project on Windows. This configuration
enables Typed XAML for `CheckoutView.xaml`; other pages use the usual WPF build.
NuGet restores the package using your configured sources.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <Nullable>enable</Nullable>
    <WpfXsgEnabled>true</WpfXsgEnabled>
    <WpfXsgBackend>Native</WpfXsgBackend>
    <WpfXsgDefaultCompile>false</WpfXsgDefaultCompile>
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
