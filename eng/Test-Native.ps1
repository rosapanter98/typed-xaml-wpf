#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputRoot,
    [ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$')]
    [string]$PackageVersion,
    [string]$ExistingPackage,
    [switch]$PackOnly,
    [switch]$IncludeNonUiRoots,
    [switch]$IncludePresenters,
    [switch]$IncludeElementSources,
    [switch]$IncludeSingleFile
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Native WPF verification requires Windows.' }
if ($PackOnly -and ($ExistingPackage -or $IncludeNonUiRoots -or $IncludePresenters -or $IncludeElementSources -or $IncludeSingleFile)) {
    throw 'PackOnly cannot be combined with ExistingPackage or test switches.'
}
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (-not (Test-Path -LiteralPath (Join-Path $repo 'external/XamlToCSharpGenerator/src/XamlToCSharpGenerator.Core/XamlToCSharpGenerator.Core.csproj'))) {
    throw 'Initialize external/XamlToCSharpGenerator at the committed gitlink first. See docs/NativeDevelopment.md.'
}
if (-not [IO.Path]::IsPathFullyQualified($OutputRoot)) { throw 'OutputRoot must be an absolute path.' }
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
if (Test-Path -LiteralPath $OutputRoot) { throw 'Use a fresh OutputRoot; previous outputs are never overwritten.' }
[xml]$metadata = Get-Content -LiteralPath (Join-Path $repo 'Directory.Build.props') -Raw
$packageId = $metadata.SelectSingleNode('/Project/PropertyGroup/WxsgPackageId').InnerText
if ($ExistingPackage) {
    $ExistingPackage = (Resolve-Path -LiteralPath $ExistingPackage).Path
    $zip = [IO.Compression.ZipFile]::OpenRead($ExistingPackage)
    try {
        $entries = @($zip.Entries | Where-Object { $_.FullName -match '^[^/]+\.nuspec$' })
        if ($entries.Count -ne 1) { throw 'Expected one NuGet package manifest.' }
        $reader = [IO.StreamReader]::new($entries[0].Open())
        try { [xml]$spec = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $packageId = [string]$spec.package.metadata.id
        $archiveVersion = [string]$spec.package.metadata.version
        $currentId = $metadata.SelectSingleNode('/Project/PropertyGroup/WxsgPackageId').InnerText
        if ($packageId -ine $currentId -or !$zip.GetEntry('tools/design-time/net8.0-windows/TypedXaml.Wpf.DesignTime.dll')) {
            throw 'Expected a current Typed XAML package with the design-time schema. Use the matching release tag''s smoke test for earlier packages.'
        }
        if ($archiveVersion -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$') {
            throw 'The archive manifest has an invalid package version.'
        }
        if ($PackageVersion -and $PackageVersion -ine $archiveVersion) {
            throw 'The requested version does not match the package manifest.'
        }
        $PackageVersion = $archiveVersion
    } finally { $zip.Dispose() }
} elseif (-not $PackageVersion) {
    $PackageVersion = [string]$metadata.Project.PropertyGroup.WxsgReleaseVersion
}
New-Item -ItemType Directory -Path $OutputRoot | Out-Null
$feed = Join-Path $OutputRoot 'feed'
$packages = Join-Path $OutputRoot 'packages'
$temp = Join-Path $OutputRoot 'tmp'
$cliHome = Join-Path $OutputRoot 'dotnet-home'
New-Item -ItemType Directory -Path $feed,$packages,$temp,$cliHome | Out-Null
$archive = Join-Path $feed "$packageId.$PackageVersion.nupkg"
$symbols = Join-Path $feed "$packageId.$PackageVersion.snupkg"
$repoConfig = Join-Path $repo 'NuGet.Config'
$common = @("-p:WxsgPackageId=$packageId", "-p:RestorePackagesPath=$packages",
    '-p:UseSharedCompilation=false', '-nr:false',
    '-p:RestoreFallbackFolders=', '-p:RestoreAdditionalProjectFallbackFolders=',
    '-p:RestoreAdditionalProjectSources=', '-p:NuGetAudit=false', '--verbosity', 'quiet')
function Test-PortableCompilerArchive([string]$Path) {
    $root = 'buildTransitive/native/'
    $portable = $root + 'net8.0/'
    $compiler = 'XamlToCSharpGenerator.Native.WPF.Compiler'
    $nonPortableFlags = [Reflection.PortableExecutable.CorFlags]::Requires32Bit -bor
        [Reflection.PortableExecutable.CorFlags]::Prefers32Bit -bor
        [Reflection.PortableExecutable.CorFlags]::NativeEntryPoint
    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        foreach ($name in @("$compiler.dll", "$compiler.runtimeconfig.json", "$compiler.deps.json")) {
            $entry = $zip.GetEntry($portable + $name)
            if ($null -eq $entry -or $entry.Length -eq 0) { throw "Missing compiler payload file: $portable$name" }
        }
        $files = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $anyCpuDlls = 0
        foreach ($entry in $zip.Entries) {
            if (!$entry.Name) { continue }
            $entryPath = $entry.FullName.Replace('\', '/')
            if ($entryPath -match '^(lib|runtimes)/' -and $entry.Name -ne '_._') {
                throw "The tooling package contains an application runtime asset: $entryPath"
            }
            if (!$entryPath.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { continue }
            if (!$entryPath.StartsWith($portable, [StringComparison]::Ordinal) -or
                $entryPath -match '\.(exe|so|dylib)$' -or !$files.Add($entryPath)) {
                throw "Unexpected compiler payload file: $entryPath"
            }
            if ($entry.Name -notlike '*.dll') { continue }

            $inputStream = $entry.Open()
            $image = [IO.MemoryStream]::new()
            try {
                $inputStream.CopyTo($image)
                $image.Position = 0
                $pe = [Reflection.PortableExecutable.PEReader]::new($image, [Reflection.PortableExecutable.PEStreamOptions]::LeaveOpen)
                try {
                    $headers = $pe.PEHeaders
                    $cor = $headers.CorHeader
                    if ($headers.CoffHeader.Machine -ne [Reflection.PortableExecutable.Machine]::I386 -or
                        $null -eq $cor -or ($cor.Flags -band [Reflection.PortableExecutable.CorFlags]::ILOnly) -eq 0 -or
                        ($cor.Flags -band $nonPortableFlags) -ne 0 -or
                        $cor.ManagedNativeHeaderDirectory.RelativeVirtualAddress -ne 0 -or $cor.ManagedNativeHeaderDirectory.Size -ne 0) {
                        throw "Compiler payload DLL is not AnyCPU IL: $entryPath"
                    }
                    $anyCpuDlls++
                } finally { $pe.Dispose() }
            } finally {
                $image.Dispose()
                $inputStream.Dispose()
            }
        }
        [pscustomobject]@{ Path = $portable; Files = $files.Count; AnyCpuDlls = $anyCpuDlls }
    } finally { $zip.Dispose() }
}
function Assert-BranchlessPackageManifest([string]$Path) {
    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $entry = $zip.GetEntry("$packageId.nuspec")
        if ($null -eq $entry) { throw "Missing package manifest in $Path." }
        $reader = [IO.StreamReader]::new($entry.Open())
        try { [xml]$spec = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $repository = $spec.package.metadata.repository
        if ($null -eq $repository -or $repository.HasAttribute('branch')) {
            throw "The deterministic package must record repository information without a branch: $Path"
        }
    } finally { $zip.Dispose() }
}
function Run-DotNet([string]$Step, [string[]]$Arguments) {
    Write-Host $Step
    $log = Join-Path $OutputRoot ($Step + '.log')
    & dotnet @Arguments *> $log
    $code = $LASTEXITCODE
    if ($code -ne 0) {
        Get-Content -LiteralPath $log -Tail 35 | Write-Host
        throw "$Step failed with exit code $code. See $log"
    }
}
function Add-Source([xml]$Document, [string]$Key, [string]$Value) {
    $node = $Document.CreateElement('add')
    $node.SetAttribute('key', $Key)
    $node.SetAttribute('value', $Value)
    [void]$Document.configuration.packageSources.AppendChild($node)
}
$environmentNames = @('TEMP','TMP','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH','NUGET_SCRATCH',
    'DOTNET_CLI_HOME','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','DOTNET_GENERATE_ASPNET_CERTIFICATE')
$previous = @{}
foreach ($name in $environmentNames) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
Push-Location $repo
try {
    # Isolate SDK first-run state without generating a development certificate.
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:DOTNET_CLI_HOME = $cliHome
    $env:TEMP = $temp
    $env:TMP = $temp
    $env:NUGET_PACKAGES = $packages
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $OutputRoot 'http-cache'
    $env:NUGET_PLUGINS_CACHE_PATH = Join-Path $OutputRoot 'plugin-cache'
    $env:NUGET_SCRATCH = Join-Path $OutputRoot 'nuget-scratch'
    Run-DotNet 'sdk' @('--version')

    if ($ExistingPackage) {
        Copy-Item -LiteralPath $ExistingPackage -Destination $archive
    } else {
        $normalizeDebugPaths = Join-Path $PSScriptRoot 'NormalizeReleaseDebugPaths.targets'
        $releasePackOptions = @()
        if ($env:DeterministicTimestamp) {
            # Keep the project's explicit public URL, but do not infer a branch from the checkout's HEAD.
            $releasePackOptions += '-p:PublishRepositoryUrl=false'
        }
        Run-DotNet 'pack' (@('pack', 'src/XamlToCSharpGenerator.Generator.WPF/XamlToCSharpGenerator.Generator.WPF.csproj',
            "-p:CustomAfterMicrosoftCommonTargets=$normalizeDebugPaths",
            '-c', 'Release', '--artifacts-path', (Join-Path $OutputRoot 'pack'), '-o', $feed,
            "-p:Version=$PackageVersion", "-p:PackageVersion=$PackageVersion", "-p:RestoreConfigFile=$repoConfig") + $common + $releasePackOptions)
        if ($env:DeterministicTimestamp) {
            Assert-BranchlessPackageManifest $archive
            Assert-BranchlessPackageManifest $symbols
        }
    }
    if (-not (Test-Path -LiteralPath $archive -PathType Leaf)) { throw 'The requested local package was not produced.' }
    $archiveHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
    $portableCompilerPayload = Test-PortableCompilerArchive $archive
    if ($PackOnly) {
        if (-not (Test-Path -LiteralPath $symbols -PathType Leaf)) { throw 'The requested local symbol archive was not produced.' }
        $receipt = Join-Path $OutputRoot 'result.json'
        [pscustomobject]@{
            Passed = $true; PackedOnly = $true; PackageId = $packageId; PackageVersion = $PackageVersion
            PackagePath = $archive; PackageSHA256 = $archiveHash
            SymbolsPath = $symbols; SymbolsSHA256 = (Get-FileHash -LiteralPath $symbols -Algorithm SHA256).Hash
            SdkVersion = (Get-Content -LiteralPath (Join-Path $OutputRoot 'sdk.log') -Raw).Trim()
            PortableCompilerPayload = $portableCompilerPayload
        } | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $receipt
        Get-Content -LiteralPath $receipt
        return
    }

    # Exercise the actual Windows job launcher before running the package consumers.
    $processProbeArtifacts = Join-Path $OutputRoot 'compiler process artifacts'
    Run-DotNet 'build-native-compiler-process-probe' (@('build', 'tests/NativeCompilerProcessProbe/NativeCompilerProcessProbe.csproj',
        '-c', 'Release', '-f', 'net8.0', '--artifacts-path', $processProbeArtifacts,
        "-p:RestoreConfigFile=$repoConfig") + $common)
    $processProbe = Join-Path $processProbeArtifacts 'bin/NativeCompilerProcessProbe/release_net8.0/NativeCompilerProcessProbe.dll'
    $dotnetHost = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
    Run-DotNet 'native-compiler-process-probe' @($processProbe, '--verify-in-job', $dotnetHost, $processProbe,
        (Join-Path $OutputRoot 'compiler process work'))
    $processProbeResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'native-compiler-process-probe.log') -Tail 1).Trim()
    if ($processProbeResult -cne 'Native process probe passed: arguments and streams, exited-parent timeout, cancellation, and bidirectional handle isolation.') {
        throw 'The Native compiler process probe did not confirm success.'
    }

    $testArtifacts = Join-Path $OutputRoot 'tests'
    Run-DotNet 'build-native-tests' (@('build', 'tests/Wxsg.Native.Tests/Wxsg.Native.Tests.csproj',
        '-c', 'Release', '-f', 'net10.0-windows', '--artifacts-path', $testArtifacts,
        "-p:RestoreConfigFile=$repoConfig") + $common)
    $testDll = Join-Path $testArtifacts 'bin/Wxsg.Native.Tests/release/Wxsg.Native.Tests.dll'
    $testResult = Join-Path $OutputRoot 'native-tests.xml'
    Run-DotNet 'native-tests' @($testDll, '-noLogo', '-noColor', '-parallel', 'none', '-xml', $testResult)
    [xml]$result = Get-Content -LiteralPath $testResult -Raw
    $assemblies = @($result.SelectNodes('//assembly'))
    $testCount = [int](($assemblies | ForEach-Object { [int]$_.total } | Measure-Object -Sum).Sum)
    $passedCount = [int](($assemblies | ForEach-Object { [int]$_.passed } | Measure-Object -Sum).Sum)
    $skippedCount = [int](($assemblies | ForEach-Object { [int]$_.skipped } | Measure-Object -Sum).Sum)
    if ($passedCount -lt 1 -or $skippedCount -ne 0 -or
        @($assemblies | Where-Object { [int]$_.failed -ne 0 -or [int]$_.errors -ne 0 }).Count) {
        throw 'Native tests must pass without skipped cases.'
    }

    # A separate consumer feed admits this package only from the freshly built/copied archive.
    [xml]$consumer = '<configuration><packageSources><clear /></packageSources><fallbackPackageFolders><clear /></fallbackPackageFolders><packageSourceMapping><packageSource key="local"><package pattern="" /></packageSource><packageSource key="nuget.org"><package pattern="*" /></packageSource></packageSourceMapping></configuration>'
    $consumer.configuration.packageSourceMapping.packageSource[0].package.SetAttribute('pattern', $packageId)
    Add-Source $consumer 'local' $feed
    Add-Source $consumer 'nuget.org' 'https://api.nuget.org/v3/index.json'
    $consumerConfig = Join-Path $OutputRoot 'Consumer.NuGet.Config'
    $consumer.Save($consumerConfig)
    # The interruption and CLI gates replay this publication with the base fixture's source files.
    $smokeArtifacts = Join-Path $OutputRoot 'smoke'
    $smokeBuild = @('build', 'tests/NativePackageSmoke/NativePackageSmoke.csproj', '-c', 'Release', '-f', 'net10.0-windows',
        "-p:WxsgPackageVersion=$PackageVersion", "-p:RestoreConfigFile=$consumerConfig") + $common
    Run-DotNet 'build-package-smoke' ($smokeBuild + @('--artifacts-path', $smokeArtifacts, '-p:NativePackageIncludeRoadmap=false'))
    . (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')
    $packaged = Read-WxsgPublication (Join-Path $smokeArtifacts 'obj/NativePackageSmoke/release/wxsg')
    $smokePages = @($packaged.Document.SelectNodes('/NativeOutputs/Page') | ForEach-Object { $_.GetAttribute('TargetPath') })
    if ($smokePages.Count -ne 2 -or $smokePages -cnotcontains 'SelectedView.xaml' -or $smokePages -cnotcontains 'Resources.xaml') {
        throw 'The publication replay fixture must prepare exactly SelectedView.xaml and Resources.xaml.'
    }
    $bindingSupport = @($packaged.Document.SelectNodes("/NativeOutputs/Source[@Kind='BindingSupport']"))
    if ($packaged.Version -ne 2 -or $bindingSupport.Count -ne 1 -or
        $packaged.Document.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]").Count -lt 1) {
        throw 'The installed package must publish view factories and exactly one shared binding support source.'
    }
    $supportPath = $bindingSupport[0].GetAttribute('Path')
    if ([IO.Path]::GetFileName($supportPath) -cne 'typed-xaml.binding-support.g.cs' -or
        @($packaged.Document.SelectNodes('/NativeOutputs/File') | Where-Object { $_.GetAttribute('Path') -ceq $supportPath }).Count -ne 1) {
        throw 'The shared binding support source must have its expected name and exactly one File ownership entry.'
    }
    $smokeDll = Join-Path $smokeArtifacts 'bin/NativePackageSmoke/release/NativePackageSmoke.dll'
    Run-DotNet 'package-smoke' @($smokeDll)

    $roadmapArtifacts = Join-Path $OutputRoot 'roadmap-smoke'
    Run-DotNet 'build-roadmap-smoke' ($smokeBuild + @('--artifacts-path', $roadmapArtifacts, '-p:NativePackageIncludeRoadmap=true'))
    $roadmapPublication = Read-WxsgPublication (Join-Path $roadmapArtifacts 'obj/NativePackageSmoke/release/wxsg')
    if ($null -eq $roadmapPublication.Document.SelectSingleNode("/NativeOutputs/Page[@TargetPath='RoadmapView.xaml']")) {
        throw 'The roadmap smoke build did not prepare the roadmap view.'
    }
    Run-DotNet 'roadmap-smoke' @((Join-Path $roadmapArtifacts 'bin/NativePackageSmoke/release/NativePackageSmoke.dll'))
    $roadmapSmokeResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'roadmap-smoke.log') -Raw).Trim()
    if ($roadmapSmokeResult -cne 'Native package smoke: 12 checks passed.') {
        throw 'The detached roadmap smoke tests did not pass.'
    }

    $diagnosticView = Join-Path $repo 'tests/NativePackageSmoke/SelectedView.xaml'
    Run-DotNet 'package-runtime-diagnostics' @($smokeDll, '--runtime-diagnostics', $diagnosticView)
    $runtimeDiagnosticResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'package-runtime-diagnostics.log') -Raw).Trim()
    if ($runtimeDiagnosticResult -cne 'Native runtime diagnostics: 14 checks passed.') {
        throw 'The detached runtime diagnostics checks did not pass.'
    }
    $singleFileResult = $null
    if ($IncludeSingleFile) {
        $bundle = Join-Path $OutputRoot 'single-file'
        Run-DotNet 'publish-single-file' (@('publish', 'tests/NativePackageSmoke/NativePackageSmoke.csproj',
            '-c', 'Release', '-f', 'net10.0-windows', '-r', 'win-x64', '--self-contained', 'false',
            '--artifacts-path', (Join-Path $OutputRoot 'single-file-build'), '-o', $bundle,
            '-p:PublishSingleFile=true', '-p:UseAppHost=true', '-p:DebugType=embedded',
            '-p:NativePackageIncludeRoadmap=true', "-p:WxsgPackageVersion=$PackageVersion",
            "-p:RestoreConfigFile=$consumerConfig") + $common)
        $executable = Join-Path $bundle 'NativePackageSmoke.exe'
        $bundleFiles = @(Get-ChildItem -LiteralPath $bundle -File -Recurse)
        if ($bundleFiles.Count -ne 1 -or $bundleFiles[0].FullName -ine $executable) {
            throw 'The WPF single-file publish did not produce only the application executable.'
        }
        $log = Join-Path $OutputRoot 'single-file-smoke.log'
        & $executable *> $log
        $singleFileExitCode = $LASTEXITCODE
        $singleFileResult = (Get-Content -LiteralPath $log -Raw).Trim()
        if ($singleFileExitCode -ne 0 -or $singleFileResult -cne 'Native package smoke: 12 checks passed.') {
            Get-Content -LiteralPath $log -Tail 35 | Write-Host
            throw 'The bundled WPF consumer did not pass its detached smoke test.'
        }
    }
    Run-DotNet 'package-compact-grid' @($smokeDll, '--compact-grid')
    $compactGridResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'package-compact-grid.log') -Raw).Trim()
    if ($compactGridResult -cne 'Native compact Grid: 3 checks passed.') {
        throw 'The detached compact Grid checks did not pass.'
    }
    Run-DotNet 'package-stack-panel-spacing' @($smokeDll, '--stack-panel-spacing')
    $spacingResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'package-stack-panel-spacing.log') -Raw).Trim()
    if ($spacingResult -cne 'Native StackPanel spacing: 10 checks passed.') {
        throw 'The detached StackPanel spacing checks did not pass.'
    }
    Run-DotNet 'package-template-type' @($smokeDll, '--template-type')
    $templateTypeResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'package-template-type.log') -Raw).Trim()
    if ($templateTypeResult -cne 'Native template type inference: 6 checks passed.') {
        throw 'The detached DataTemplate type inference checks did not pass.'
    }
    Run-DotNet 'package-binding-default' @($smokeDll, '--binding-default')
    $bindingDefaultResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'package-binding-default.log') -Raw).Trim()
    if ($bindingDefaultResult -cne 'Native binding metadata defaults: 4 checks passed.') {
        throw 'The detached binding mode metadata checks did not pass.'
    }
    Run-DotNet 'package-background-notifications' @($smokeDll, '--background-notifications')
    $backgroundResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'package-background-notifications.log') -Raw).Trim()
    if ($backgroundResult -cne 'Native background notifications: 6 checks passed.') {
        throw 'The detached background notification checks did not pass.'
    }
    Run-DotNet 'package-column-reads' @($smokeDll, '--column-read-bindings')
    $columnReadResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'package-column-reads.log') -Raw).Trim()
    if ($columnReadResult -cne 'Native column reads: 8 checks passed.') {
        throw 'The detached native DataGrid column-read checks did not pass.'
    }
    Run-DotNet 'package-data-trigger-reads' @($smokeDll, '--data-trigger-reads')
    $dataTriggerReadResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'package-data-trigger-reads.log') -Raw).Trim()
    if ($dataTriggerReadResult -cne 'Native data trigger reads: 8 checks passed.') {
        throw 'The detached native DataTrigger-read checks did not pass.'
    }
    Run-DotNet 'package-data-trigger-expressions' @($smokeDll, '--data-trigger-expressions')
    $dataTriggerExpressionResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'package-data-trigger-expressions.log') -Raw).Trim()
    if ($dataTriggerExpressionResult -cne 'Native data trigger expressions: 8 checks passed.') {
        throw 'The detached native DataTrigger-expression checks did not pass.'
    }
    Run-DotNet 'package-enum-expressions' @($smokeDll, '--enum-expressions')
    $enumExpressionResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'package-enum-expressions.log') -Raw).Trim()
    if ($enumExpressionResult -cne 'Native enum expressions: 8 checks passed.') {
        throw 'The detached native enum-expression checks did not pass.'
    }
    $lifetimeArtifacts = Join-Path $OutputRoot 'binding-lifetime'
    Run-DotNet 'build-binding-lifetime' (@('build', 'tests/NativeBindingLifetimeSmoke/NativeBindingLifetimeSmoke.csproj',
        '-c', 'Release', '-f', 'net8.0-windows', '--artifacts-path', $lifetimeArtifacts,
        "-p:WxsgPackageVersion=$PackageVersion", "-p:RestoreConfigFile=$consumerConfig") + $common)
    $lifetimePublication = Read-WxsgPublication (Join-Path $lifetimeArtifacts 'obj/NativeBindingLifetimeSmoke/release/wxsg')
    $lifetimeSupport = @($lifetimePublication.Document.SelectNodes("/NativeOutputs/Source[@Kind='BindingSupport']"))
    if ($lifetimeSupport.Count -ne 1) { throw 'The lifetime fixture must publish one shared binding support source.' }
    $lifetimeSupportPath = $lifetimeSupport[0].GetAttribute('Path')
    $sharedSource = [IO.File]::ReadAllText($lifetimeSupportPath)
    $viewSources = @($lifetimePublication.Document.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]") |
        ForEach-Object { [IO.File]::ReadAllText($_.GetAttribute('Path')) })
    foreach ($helper in '__WXSG_ValidationBinding', '__WXSG_AsyncBinding') {
        if ([regex]::Matches($sharedSource, "internal static class $helper\b").Count -ne 1 -or
            @($viewSources | Where-Object { $_ -match "static class $helper\b" }).Count -ne 0 -or
            @($viewSources | Where-Object { $_ -match "global::\w+\.$helper\.Initialize[<(]" }).Count -ne 2) {
            throw "Both lifetime views must use the same shared $helper helper."
        }
    }
    $lifetimeDll = Join-Path $lifetimeArtifacts 'bin/NativeBindingLifetimeSmoke/release/NativeBindingLifetimeSmoke.dll'
    Run-DotNet 'binding-lifetime-views' @($lifetimeDll, 'views')
    Run-DotNet 'binding-lifetime-recycling' @($lifetimeDll, 'recycling')
    Run-DotNet 'binding-lifetime-async' @($lifetimeDll, 'async')
    Run-DotNet 'binding-lifetime-validation' @($lifetimeDll, 'validation')
    $viewLifetimeResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'binding-lifetime-views.log') -Tail 1).Trim()
    $recyclingLifetimeResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'binding-lifetime-recycling.log') -Tail 1).Trim()
    $asyncLifetimeResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'binding-lifetime-async.log') -Tail 1).Trim()
    $validationLifetimeResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'binding-lifetime-validation.log') -Tail 1).Trim()
    if ($viewLifetimeResult -cne 'WPF view binding lifetime checks passed.' -or
        $recyclingLifetimeResult -cne 'WPF recycled row binding lifetime checks passed.' -or
        $asyncLifetimeResult -cne 'WPF async binding lifetime checks passed.' -or
        $validationLifetimeResult -cne 'WPF validation binding lifetime checks passed.') {
        throw 'The stock and Native binding lifetime checks did not pass.'
    }

    $assetsPath = Join-Path $smokeArtifacts 'obj/NativePackageSmoke/project.assets.json'
    $assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json
    if ($assets.libraries.PSObject.Properties.Name -notcontains "$packageId/$PackageVersion") {
        throw 'The smoke test did not resolve the requested package version.'
    }
    if (@($assets.packageFolders.PSObject.Properties.Name).Count -ne 1 -or
        [IO.Path]::GetFullPath(@($assets.packageFolders.PSObject.Properties.Name)[0]).TrimEnd('\','/') -ne $packages.TrimEnd('\','/')) {
        throw 'The package consumer used an unexpected fallback/package cache.'
    }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -cne $archiveHash) {
        throw 'The local package changed during verification.'
    }
    $nonUiRootResult = $null
    if ($IncludeNonUiRoots) {
        $rootRuns = [Collections.Generic.List[object]]::new()
        foreach ($variant in @('stock', 'native')) {
            $rootArtifacts = Join-Path $OutputRoot "non-ui-root-$variant"
            $nativeRoot = if ($variant -eq 'native') { 'true' } else { 'false' }
            Run-DotNet "build-non-ui-root-$variant" (@('build', 'tests/NativeNonUiRootSmoke/NativeNonUiRootSmoke.csproj',
                '-c', 'Release', '-f', 'net10.0-windows', '--artifacts-path', $rootArtifacts,
                "-p:TestNativeRoot=$nativeRoot", "-p:WxsgPackageVersion=$PackageVersion", "-p:RestoreConfigFile=$consumerConfig") + $common)
            $rootAssets = Get-Content -LiteralPath (Join-Path $rootArtifacts 'obj/NativeNonUiRootSmoke/project.assets.json') -Raw | ConvertFrom-Json
            $hasCompiler = @($rootAssets.libraries.PSObject.Properties.Name | Where-Object { $_ -like "$packageId/*" })
            if (($variant -eq 'native' -and ($hasCompiler.Count -ne 1 -or $hasCompiler[0] -cne "$packageId/$PackageVersion")) -or
                ($variant -eq 'stock' -and $hasCompiler.Count -ne 0)) {
                throw "The $variant non-UI root test resolved unexpected compiler packages."
            }
            $preparedPages = 0
            if ($variant -eq 'native') {
                $publication = Read-WxsgPublication (Join-Path $rootArtifacts 'obj/NativeNonUiRootSmoke/release/wxsg')
                $preparedPages = $publication.Document.SelectNodes('/NativeOutputs/Page').Count
                if ($preparedPages -ne 1 -or $publication.Document.SelectNodes('/NativeOutputs/Source').Count -ne 0) {
                    throw 'The Native non-UI root must prepare one page without a binding factory.'
                }
            }
            $rootJson = Join-Path $OutputRoot "non-ui-root-$variant.json"
            Run-DotNet "non-ui-root-$variant" @((Join-Path $rootArtifacts 'bin/NativeNonUiRootSmoke/release/NativeNonUiRootSmoke.dll'), $rootJson)
            $rootRuntime = Get-Content -LiteralPath $rootJson -Raw | ConvertFrom-Json
            if ($rootRuntime.Passed -ne $true -or @($rootRuntime.Checks).Count -ne 5 -or
                @($rootRuntime.Checks | Where-Object Passed -ne $true).Count -ne 0 -or @($rootRuntime.Roots).Count -ne 2) {
                throw "The $variant non-UI root runtime checks did not pass."
            }
            $rootRuns.Add([pscustomobject]@{ Variant=$variant; Checks=5; PreparedPages=$preparedPages; Runtime=$rootRuntime })
        }
        if (($rootRuns[0].Runtime.Roots | ConvertTo-Json -Depth 10 -Compress) -cne
            ($rootRuns[1].Runtime.Roots | ConvertTo-Json -Depth 10 -Compress)) {
            throw 'Native non-UI root initialization differs from stock WPF BAML.'
        }
        $nonUiRootResult = [pscustomobject]@{ Passed=$true; LifecycleExactlyEqual=$true; Runs=$rootRuns.ToArray() }
    }
    $presenterResult = $null
    if ($IncludePresenters) {
        $presenterRuns = [Collections.Generic.List[object]]::new()
        foreach ($variant in @('stock', 'native')) {
            $presenterArtifacts = Join-Path $OutputRoot "presenter-$variant"
            $nativePresenter = if ($variant -eq 'native') { 'true' } else { 'false' }
            Run-DotNet "build-presenter-$variant" (@('build', 'tests/NativePresenterContextSmoke/NativePresenterContextSmoke.csproj',
                '-c', 'Release', '-f', 'net10.0-windows', '--artifacts-path', $presenterArtifacts,
                "-p:TestNativePresenter=$nativePresenter", "-p:WxsgPackageVersion=$PackageVersion", "-p:RestoreConfigFile=$consumerConfig") + $common)
            $presenterAssets = Get-Content -LiteralPath (Join-Path $presenterArtifacts 'obj/NativePresenterContextSmoke/project.assets.json') -Raw | ConvertFrom-Json
            $hasCompiler = @($presenterAssets.libraries.PSObject.Properties.Name | Where-Object { $_ -like "$packageId/*" })
            if (($variant -eq 'native' -and ($hasCompiler.Count -ne 1 -or $hasCompiler[0] -cne "$packageId/$PackageVersion")) -or
                ($variant -eq 'stock' -and $hasCompiler.Count -ne 0)) {
                throw "The $variant presenter test resolved unexpected compiler packages."
            }
            $pages = 0; $factories = 0
            if ($variant -eq 'native') {
                $publication = Read-WxsgPublication (Join-Path $presenterArtifacts 'obj/NativePresenterContextSmoke/release/wxsg')
                $pages = $publication.Document.SelectNodes('/NativeOutputs/Page').Count
                $factories = $publication.Document.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]").Count
                if ($pages -ne 2 -or $factories -ne 2 -or
                    $publication.Document.SelectNodes('/NativeOutputs/Page[@NamespaceOnly="true"]').Count -ne 1) {
                    throw 'The Native presenter fixture must prepare one classed host and one classless dictionary with two factories.'
                }
            }
            $presenterJson = Join-Path $OutputRoot "presenter-$variant.json"
            Run-DotNet "presenter-$variant" @((Join-Path $presenterArtifacts 'bin/NativePresenterContextSmoke/release/NativePresenterContextSmoke.dll'), $presenterJson)
            $presenterRuntime = Get-Content -LiteralPath $presenterJson -Raw | ConvertFrom-Json
            if ($presenterRuntime.Passed -ne $true -or $presenterRuntime.Checks -ne 6 -or @($presenterRuntime.Results).Count -ne 6 -or
                @($presenterRuntime.Results | Where-Object Passed -ne $true).Count -ne 0 -or
                $presenterRuntime.LoadedEvents -ne 0 -or $presenterRuntime.ManualPresenterContextAssignments -ne 0 -or
                @($presenterRuntime.States).Count -lt 1) {
                throw "The $variant presenter runtime checks did not pass."
            }
            $presenterRuns.Add([pscustomobject]@{ Variant=$variant; Checks=6; Pages=$pages; Factories=$factories; Runtime=$presenterRuntime })
        }
        if (($presenterRuns[0].Runtime.States | ConvertTo-Json -Depth 10 -Compress) -cne
            ($presenterRuns[1].Runtime.States | ConvertTo-Json -Depth 10 -Compress)) {
            throw 'Native presenter source/context behavior differs from stock WPF BAML.'
        }
        $presenterResult = [pscustomobject]@{ Passed=$true; StatesExactlyEqual=$true; Runs=$presenterRuns.ToArray() }
    }
    $elementSourceResult = $null
    if ($IncludeElementSources) {
        $elementSource = Join-Path $OutputRoot 'element-source'
        $elementArtifacts = Join-Path $OutputRoot 'element-artifacts'
        New-Item -ItemType Directory -Path $elementSource | Out-Null
        foreach ($name in @('NativeElementSourceProbe.csproj', 'Model.cs', 'Program.cs', 'ScopeIdentityControls.cs',
            'NativeView.xaml', 'NativeView.xaml.cs', 'StockView.xaml', 'StockView.xaml.cs')) {
            Copy-Item -LiteralPath (Join-Path $repo "tests/NativeElementSourceProbe/$name") -Destination $elementSource
        }
        Run-DotNet 'build-element-sources' (@('build', (Join-Path $elementSource 'NativeElementSourceProbe.csproj'),
            '-c', 'Release', '-f', 'net10.0-windows', '--artifacts-path', $elementArtifacts,
            "--configfile", $consumerConfig, "-p:WxsgPackageVersion=$PackageVersion") + $common)
        $elementAssets = Get-Content -LiteralPath (Join-Path $elementArtifacts 'obj/NativeElementSourceProbe/project.assets.json') -Raw | ConvertFrom-Json
        $elementPackages = @($elementAssets.libraries.PSObject.Properties.Name | Where-Object { $_ -like "$packageId/*" })
        if ($elementPackages.Count -ne 1 -or $elementPackages[0] -cne "$packageId/$PackageVersion") {
            throw 'The named-source fixture resolved an unexpected compiler package.'
        }
        $elementPublication = Read-WxsgPublication (Join-Path $elementArtifacts 'obj/NativeElementSourceProbe/release/wxsg')
        if ($elementPublication.Document.SelectNodes('/NativeOutputs/Page').Count -ne 1 -or
            $elementPublication.Document.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]").Count -ne 1) {
            throw 'The named-source fixture must prepare only its Native view with one factory.'
        }
        $elementJson = Join-Path $OutputRoot 'element-sources.json'
        Run-DotNet 'element-sources' @((Join-Path $elementArtifacts 'bin/NativeElementSourceProbe/release/NativeElementSourceProbe.dll'), $elementJson)
        $elementRuntime = Get-Content -LiteralPath $elementJson -Raw | ConvertFrom-Json
        if ($elementRuntime.Passed -ne $true -or @($elementRuntime.Checks).Count -ne 11 -or
            @($elementRuntime.Checks | Where-Object Passed -ne $true).Count -ne 0 -or
            $elementRuntime.LoadedEvents -ne 0 -or $elementRuntime.ApplicationCreated -ne $false -or
            $elementRuntime.FocusUnchanged -ne $true -or $elementRuntime.ForegroundUnchanged -ne $true) {
            throw 'The stock-versus-Native named-source runtime checks did not pass.'
        }
        $elementSourceResult = [pscustomobject]@{ Passed=$true; Checks=11; Pages=1; Factories=1; Runtime=$elementRuntime }
    }
    $compilerFolderPublish = $null
    if (!$ExistingPackage) {
        $compilerPublish = Join-Path $OutputRoot 'compiler-publish'
        $compilerName = 'XamlToCSharpGenerator.Native.WPF.Compiler'
        Run-DotNet 'publish-native-compiler' (@('publish', "src/$compilerName/$compilerName.csproj",
            '-c', 'Release', '-f', 'net8.0', '--no-build', '--no-restore', '--artifacts-path', (Join-Path $OutputRoot 'pack'),
            '-o', $compilerPublish, "-p:Version=$PackageVersion", "-p:PackageVersion=$PackageVersion", "-p:RestoreConfigFile=$repoConfig") + $common)
        foreach ($name in @("$compilerName.dll", "$compilerName.deps.json", "$compilerName.runtimeconfig.json",
            'Microsoft.CodeAnalysis.dll', 'Microsoft.CodeAnalysis.CSharp.dll', 'System.Reflection.Metadata.dll')) {
            if (-not (Test-Path -LiteralPath (Join-Path $compilerPublish $name) -PathType Leaf)) {
                throw "Native compiler folder publish is missing runtime file: $name"
            }
        }
        $request = Read-WxsgPublicationXml ([IO.File]::ReadAllBytes($roadmapPublication.InputsPath))
        $publishCheck = Join-Path $OutputRoot 'compiler-publish-check'
        New-Item -ItemType Directory -Path $publishCheck | Out-Null
        $request.DocumentElement.SetAttribute('IntermediateDirectory', $publishCheck)
        # Replaying a private request outside MSBuild must still export a complete standalone candidate.
        $snapshotNamespace = 'urn:typed-xaml:native-input-snapshot'
        $previous = $roadmapPublication.Document.DocumentElement
        if ($previous.HasAttribute('BindingContext')) {
            $null = $request.DocumentElement.SetAttribute('PreviousBindingContext', $snapshotNamespace, $previous.GetAttribute('BindingContext'))
            foreach ($page in $request.SelectNodes('/NativeCompilation/Pages/Item')) {
                $match = $previous.SelectNodes('Page') | Where-Object { $_.GetAttribute('OriginalPath') -eq $page.GetAttribute('Path') }
                $null = $page.SetAttribute('PreviousSupport', $snapshotNamespace, $match.GetAttribute('BindingSupport'))
                $null = $page.SetAttribute('NativeInputSHA256', $snapshotNamespace, $match.GetAttribute('InputHash'))
            }
        }
        $requestPath = Join-Path $publishCheck 'inputs.xml'
        [IO.File]::WriteAllText($requestPath, $request.OuterXml, [Text.UTF8Encoding]::new($false))
        $candidate = Join-Path $publishCheck 'wxsg/native-staging/one/candidate'
        & {
            $PSNativeCommandUseErrorActionPreference = $false
            # Introduce stale snapshots cumulatively. The same manifest must always report
            # configuration before additional files, and both before speculative C# reads.
            $stale = $request.CloneNode($true)
            foreach ($group in 'Sources', 'AdditionalFiles', 'AnalyzerConfigs') {
                $item = $stale.SelectSingleNode("/NativeCompilation/$group/Item")
                $null = $item.SetAttribute('NativeInputSHA256', $snapshotNamespace, ('0' * 64))
                $badRequest = Join-Path $publishCheck "stale-$group.xml"
                [IO.File]::WriteAllText($badRequest, $stale.OuterXml, [Text.UTF8Encoding]::new($false))
                $badCandidate = Join-Path $publishCheck "wxsg/native-staging/stale-$group/candidate"
                $log = Join-Path $publishCheck "stale-$group.log"
                & $dotnetHost (Join-Path $compilerPublish "$compilerName.dll") $badRequest --candidate $badCandidate *> $log
                $diagnostic = $item.GetAttribute('Path') + '(1,1): error TX0306:'
                if ($LASTEXITCODE -ne 1 -or !([string](Get-Content -LiteralPath $log -Raw)).StartsWith($diagnostic, [StringComparison]::Ordinal) -or
                    (Test-Path -LiteralPath (Join-Path $badCandidate 'outputs.xml'))) {
                    throw "Unexpected compiler startup failure for $group. See $log"
                }
            }
        }
        Run-DotNet 'published-compiler-smoke' @((Join-Path $compilerPublish "$compilerName.dll"), $requestPath, '--candidate', $candidate)
        $output = Read-WxsgPublicationXml ([IO.File]::ReadAllBytes((Join-Path $candidate 'outputs.xml')))
        $expected = @($roadmapPublication.Document.SelectNodes('/NativeOutputs/Page | /NativeOutputs/Source'))
        $actual = @($output.SelectNodes('/NativeOutputs/Page | /NativeOutputs/Source'))
        if ($output.SelectNodes('/NativeOutputs/Page').Count -lt 1 -or $output.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]").Count -lt 1) {
            throw 'The folder-published compiler smoke must prepare a page and a binding factory.'
        }
        $entries = [Collections.Generic.Dictionary[string, Xml.XmlElement]]::new([StringComparer]::Ordinal)
        foreach ($entry in $actual) {
            $key = $entry.Name + ':' + $(if ($entry.Name -eq 'Page') { $entry.GetAttribute('TargetPath') } else { [IO.Path]::GetFileName($entry.GetAttribute('Path')) })
            if (-not $entries.TryAdd($key, $entry)) { throw "Duplicate folder-publish output identity: $key" }
        }
        if ($actual.Count -ne $expected.Count) { throw 'Folder-published compiler changed Page/Source membership.' }
        foreach ($entry in $expected) {
            $key = $entry.Name + ':' + $(if ($entry.Name -eq 'Page') { $entry.GetAttribute('TargetPath') } else { [IO.Path]::GetFileName($entry.GetAttribute('Path')) })
            if (-not $entries.ContainsKey($key)) { throw "Folder-published compiler lost output: $key" }
            $match = $entries[$key]
            if ((Get-FileHash -LiteralPath $entry.GetAttribute('Path') -Algorithm SHA256).Hash -cne
                (Get-FileHash -LiteralPath $match.GetAttribute('Path') -Algorithm SHA256).Hash) {
                throw "Folder-published compiler output bytes differ: $key"
            }
            $beforeAttributes = @($entry.Attributes | Where-Object Name -ne 'Path' | Sort-Object Name | ForEach-Object { $_.Name + '=' + $_.Value })
            $afterAttributes = @($match.Attributes | Where-Object Name -ne 'Path' | Sort-Object Name | ForEach-Object { $_.Name + '=' + $_.Value })
            if (($beforeAttributes | ConvertTo-Json -Compress) -cne ($afterAttributes | ConvertTo-Json -Compress)) {
                throw "Folder-published compiler output attributes differ: $key"
            }
        }
        $compilerFolderPublish = [pscustomobject]@{ Passed=$true; Directory=$compilerPublish; PreparedPages=$output.SelectNodes('/NativeOutputs/Page').Count; BindingSources=$output.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]").Count }
    }
    [pscustomobject]@{
        Passed = $true; PackageId = $packageId; PackageVersion = $PackageVersion; PackagePath = $archive
        ProjectSettingsContract = 'TypedXaml'
        PackageSizeBytes = (Get-Item -LiteralPath $archive).Length
        PackageSHA256 = $archiveHash; NativeTests = $testCount; NativePassed = $passedCount; NativeSkipped = $skippedCount
        SmokeResult = (Get-Content -LiteralPath (Join-Path $OutputRoot 'package-smoke.log') -Raw).Trim()
        RoadmapSmokeResult = $roadmapSmokeResult
        NativeCompilerProcessProbeResult = $processProbeResult
        StackPanelSpacingResult = $spacingResult
        BackgroundNotificationResult = $backgroundResult
        ColumnReadResult = $columnReadResult
        DataTriggerReadResult = $dataTriggerReadResult
        DataTriggerExpressionResult = $dataTriggerExpressionResult
        EnumExpressionResult = $enumExpressionResult
        RuntimeDiagnosticResult = $runtimeDiagnosticResult
        ViewLifetimeResult = $viewLifetimeResult
        RecyclingLifetimeResult = $recyclingLifetimeResult
        AsyncLifetimeResult = $asyncLifetimeResult
        ValidationLifetimeResult = $validationLifetimeResult
        IsolatedPackages = $packages; IsolatedCliHome = $cliHome
        PortableCompilerPayload = $portableCompilerPayload
        CompilerFolderPublish = $compilerFolderPublish
        BindingSupportFileOwned = $true
        SingleFileResult = $singleFileResult
        NonUiRootResult = $nonUiRootResult
        PresenterResult = $presenterResult
        ElementSourceResult = $elementSourceResult
        DevelopmentCertificateGeneration = $false; SourceRoot = $repo; Published = $false
    } | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    Get-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
} finally {
    Pop-Location
    foreach ($name in $environmentNames) {
        $restoreValue = $previous[$name]
        if ($null -eq $restoreValue) { $restoreValue = [NullString]::Value }
        [Environment]::SetEnvironmentVariable($name, $restoreValue, 'Process')
    }
}
