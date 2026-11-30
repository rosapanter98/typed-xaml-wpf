# Build and test WXSG on Windows

Use Git, PowerShell 7, and the .NET 10 SDK. Clone the source with the pinned
submodules. Run these commands from a fresh checkout:

```powershell
git clone --recurse-submodules https://github.com/rosapanter98/wxsg.git
Set-Location wxsg
$run = Join-Path ([IO.Path]::GetTempPath()) ('wxsg-native-' + [guid]::NewGuid())
& .\eng\Test-Native.ps1 -OutputRoot $run -PackageVersion 0.1.86
```

The script builds a local package, runs the Native regression suite, and
builds and exercises a package-only WPF consumer. The output directory
contains the feed, a result JSON file, and the test logs. Use a fresh output
directory for each run.

To build only the Native compiler:

```powershell
dotnet build .\src\XamlToCSharpGenerator.Native.WPF.Compiler\XamlToCSharpGenerator.Native.WPF.Compiler.csproj -c Release
```

The shared compiler is pinned in `external/XamlToCSharpGenerator`. Restore
uses NuGet.org for external packages. See [Native bindings](SimpleXaml.md)
for the WPF project settings.
