# Build and test WXSG

## Try the Native preview

On Windows, use the .NET 10 SDK and PowerShell. Build the package from this
fork to try the Native backend.

```powershell
git clone --recurse-submodules https://github.com/rosapanter98/wxsg.git
Set-Location wxsg
$version = '0.1.86-wxsg.local'
dotnet pack src/XamlToCSharpGenerator.Generator.WPF/XamlToCSharpGenerator.Generator.WPF.csproj `
  -c Release -o artifacts/local-packages -p:DisableGitVersionTask=true `
  "-p:Version=$version" "-p:PackageVersion=$version" -p:PackageLicenseExpression=MIT
```

## Enable a WPF view

Add the WXSG properties and items below to your project. Replace the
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
    <RestoreAdditionalProjectSources>$(RestoreAdditionalProjectSources);C:\path\to\wxsg\artifacts\local-packages</RestoreAdditionalProjectSources>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="XamlToCSharpGenerator.Generator.WPF"
                      Version="0.1.86-wxsg.local"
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
& .\eng\Test-Native.ps1 -OutputRoot $run -PackageVersion 0.1.86-wxsg.local
```

The script builds a local package, runs the Native tests, and builds and
exercises a WPF consumer that references only the package. It writes the
feed, test results, and logs under the run directory.

For changes to the compiler or test harness, see the
[generated file protocol](NativePublication.md) and
[sample regression conventions](regression-infra.md).
