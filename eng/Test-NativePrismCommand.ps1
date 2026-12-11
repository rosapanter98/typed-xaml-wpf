#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [switch]$CompareCompilerTimings
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Native WPF verification requires Windows.' }
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')

if (-not [IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$VerificationRoot = (Resolve-Path -LiteralPath $VerificationRoot).Path.TrimEnd('\', '/')
if ($OutputRoot.StartsWith($VerificationRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Use an OutputRoot outside VerificationRoot.'
}
$receipt = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if ($receipt.Passed -ne $true -or $receipt.SmokeResult -cne 'Native package smoke: 12 checks passed.') {
    throw 'VerificationRoot must contain a successful Test-Native result.'
}
$packageId = Get-WxsgVerifiedPackageId $receipt
$version = [string]$receipt.PackageVersion
if ($version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid verified package version.' }
$archive = [IO.Path]::GetFullPath([string]$receipt.PackagePath)
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
if ($hash -cne $receipt.PackageSHA256) { throw 'The verified package archive changed.' }

$fixture = 'NativePrismCommandSmoke'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$source = Join-Path $OutputRoot 'source'
$feed = Join-Path $OutputRoot 'feed'
$packages = Join-Path $OutputRoot 'packages'
$artifacts = Join-Path $OutputRoot 'artifacts'
$project = Join-Path $source "$fixture.csproj"
$config = Join-Path $OutputRoot 'NuGet.Config'
New-Item -ItemType Directory -Path $source, $feed | Out-Null
foreach ($file in @("$fixture.csproj", 'CommandView.xaml', 'Program.cs')) {
    Copy-Item -LiteralPath (Join-Path $repo "tests/$fixture/$file") -Destination $source
}
Copy-Item -LiteralPath $archive -Destination $feed
$escapedFeed = [Security.SecurityElement]::Escape($feed)
@"
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="$escapedFeed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="candidate"><package pattern="$packageId" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath $config

$settings = @{
    TEMP = (Join-Path $OutputRoot 'tmp')
    TMP = (Join-Path $OutputRoot 'tmp')
    DOTNET_CLI_HOME = (Join-Path $OutputRoot 'cli-home')
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_NOLOGO = 'true'
    MSBUILDDISABLENODEREUSE = '1'
    NUGET_PACKAGES = $packages
    NUGET_HTTP_CACHE_PATH = (Join-Path $OutputRoot 'http-cache')
    NUGET_PLUGINS_CACHE_PATH = (Join-Path $OutputRoot 'plugins')
    NUGET_SCRATCH = (Join-Path $OutputRoot 'nuget-scratch')
}
$previous = @{}
foreach ($name in $settings.Keys) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }

Push-Location $repo
try {
    New-Item -ItemType Directory -Path $settings.TEMP, $settings.DOTNET_CLI_HOME | Out-Null
    foreach ($name in $settings.Keys) { [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process') }
    $buildArgs = @('build', $project, '-c', 'Release', '-f', 'net10.0-windows', '--artifacts-path', $artifacts,
        '--disable-build-servers', "-p:RestoreConfigFile=$config", "-p:RestorePackagesPath=$packages",
        '-p:RestoreFallbackFolders=', '-p:RestoreAdditionalProjectFallbackFolders=', '-p:RestoreAdditionalProjectSources=',
        '-p:NuGetAudit=false', '-p:UseSharedCompilation=false', "-p:WxsgPackageId=$packageId", "-p:WxsgPackageVersion=$version")
    $reporting = if ($CompareCompilerTimings) {
        @('-m:1', '-p:ReportAnalyzer=true', '-p:PreferredUILang=en-US', '--verbosity', 'detailed')
    } else { @('--verbosity', 'quiet') }
    & dotnet @buildArgs @reporting *> "$OutputRoot/build.log"
    if ($LASTEXITCODE -ne 0 -or
        (Select-String -LiteralPath "$OutputRoot/build.log" -Pattern 'warning (CS9057|CS8032|CS8784|CS8785|AD0001):' -Quiet)) {
        Get-Content -LiteralPath "$OutputRoot/build.log" -Tail 30 | Write-Host
        throw 'The Prism consumer did not build.'
    }
    $assets = Get-Content -LiteralPath (Join-Path $artifacts "obj/$fixture/project.assets.json") -Raw | ConvertFrom-Json
    if ($assets.libraries.PSObject.Properties.Name -notcontains "$packageId/$version" -or
        $assets.libraries.PSObject.Properties.Name -notcontains 'Prism.Core/8.1.97' -or
        $assets.libraries.PSObject.Properties.Name -notcontains 'MvvmAIO.Prism.SourceGenerators/0.8.1') {
        throw 'The fixture did not restore the pinned packages.'
    }
    $cacheId = $packageId.ToLowerInvariant()
    $cacheVersion = $version.ToLowerInvariant()
    $cached = Join-Path $packages "$cacheId/$cacheVersion/$cacheId.$cacheVersion.nupkg"
    if ((Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -cne $hash) {
        throw 'The fixture did not restore the verified Typed XAML package.'
    }
    $app = Join-Path $artifacts "bin/$fixture/release"
    $prism = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $app 'Prism.dll'))
    if ($prism.Name -cne 'Prism' -or
        @(Get-ChildItem -LiteralPath $app -File | Where-Object Name -Match '^(TypedXaml|XamlToCSharpGenerator)\..+\.dll$').Count) {
        throw 'Unexpected Prism or Typed XAML assemblies in the consumer output.'
    }
    & dotnet (Join-Path $app "$fixture.dll") *> "$OutputRoot/runtime.log"
    if ($LASTEXITCODE -ne 0 -or (Get-Content -LiteralPath "$OutputRoot/runtime.log" -Raw).Trim() -cne 'Native Prism command smoke passed.') {
        Get-Content -LiteralPath "$OutputRoot/runtime.log" -Tail 25 | Write-Host
        throw 'The detached Prism command smoke failed.'
    }

    $timing = if ($CompareCompilerTimings) {
        $wxsg = Join-Path $artifacts "obj/$fixture/release/wxsg"
        $publication = Read-WxsgPublication $wxsg
        $publicationHash = (Get-FileHash -LiteralPath $publication.ManifestPath).Hash
        $compiler = Join-Path $packages "$cacheId/$cacheVersion/buildTransitive/native/net8.0/XamlToCSharpGenerator.Native.WPF.Compiler.dll"
        $candidate = Join-Path $wxsg 'native-staging/prism-timing/candidate'
        & dotnet $compiler $publication.InputsPath '--timings' '--candidate' $candidate *> "$OutputRoot/native-peer-timing.log"
        if ($LASTEXITCODE -ne 0) {
            Get-Content -LiteralPath "$OutputRoot/native-peer-timing.log" -Tail 25 | Write-Host
            throw 'The Prism peer generator timing replay did not pass.'
        }

        $afterReplay = Read-WxsgPublication $wxsg
        if ($afterReplay.ManifestPath -cne $publication.ManifestPath -or
            (Get-FileHash -LiteralPath $afterReplay.ManifestPath).Hash -cne $publicationHash) {
            throw 'The timing replay changed the active publication.'
        }
        $report = Get-Content -LiteralPath (Join-Path $wxsg 'diagnostics/native-preparation.json') -Raw | ConvertFrom-Json
        $prismGenerators = @($report.Generators | Where-Object Name -clike 'Prism.SourceGenerators.*')
        if ($report.Succeeded -ne $true -or
            $prismGenerators.Name -cnotcontains 'Prism.SourceGenerators.DelegateCommandGenerator') {
            throw 'The Native timing replay did not report the Prism command generator.'
        }
        [pscustomobject]@{
            DotNetSdk = (& dotnet --version).Trim()
            NativeGeneratorDriverMilliseconds = $report.GeneratorDriverMilliseconds
            NativePrismGenerators = $prismGenerators
            CscPasses = @(Get-CscPeerTimings "$OutputRoot/build.log" @("${fixture}_*_wpftmp.csproj", "$fixture.csproj") $prismGenerators.Name)
        }
    }

    $view = Join-Path $source 'CommandView.xaml'
    $original = [IO.File]::ReadAllBytes($view)
    $authored = [IO.File]::ReadAllText($view)
    $negative = $authored
    $diagnostics = foreach ($test in @(@{ Member = 'Quantity'; Type = 'long' }, @{ Member = 'SelectedRow'; Type = 'CheckoutRow' })) {
        $attribute = 'CommandParameter="{tx:Bind ' + $test.Member + '}"'
        $locations = @(Select-String -LiteralPath $view -SimpleMatch $attribute)
        if ($locations.Count -ne 1) { throw "Expected one typed $($test.Member) parameter." }
        $position = '{0},{1}' -f $locations[0].LineNumber, ($locations[0].Line.IndexOf($attribute, [StringComparison]::Ordinal) + 1)
        $negative = $negative.Replace($attribute, 'CommandParameter="{tx:Bind WrongQuantity}"')
        'CommandView\.xaml\(' + $position + '\):\s+error TX0225:.*\bint\b.*\b' + $test.Type + '\b'
    }
    try {
        [IO.File]::WriteAllText($view, $negative)
        & dotnet @buildArgs '--no-restore' '--verbosity' 'quiet' *> "$OutputRoot/invalid-parameter.log"
        $code = $LASTEXITCODE
        $errors = @(Select-String -LiteralPath "$OutputRoot/invalid-parameter.log" -Pattern '\berror [A-Z]+\d+:' |
            ForEach-Object { $_.Line.Trim() } | Sort-Object -Unique)
        if ($code -eq 0 -or $errors.Count -ne $diagnostics.Count -or
            @($diagnostics | Where-Object { @($errors -match $_).Count -ne 1 }).Count -ne 0) {
            Get-Content -LiteralPath "$OutputRoot/invalid-parameter.log" -Tail 25 | Write-Host
            throw 'Expected authored TX0225 errors for boxed int parameters on the handwritten and generated Prism commands.'
        }
    } finally {
        [IO.File]::WriteAllBytes($view, $original)
    }

    $generatedCommand = 'Command="{tx:Bind RemoveCommand}"'
    $commandLocation = @(Select-String -LiteralPath $view -SimpleMatch $generatedCommand)
    if ($commandLocation.Count -ne 1) { throw 'Expected one typed generated command binding.' }
    $skipArgs = @($buildArgs + @('--no-restore', '--verbosity', 'quiet', '-p:TypedXamlNativeSkipPeerAssemblies=*'))
    $expected = 'CommandView\.xaml\(' + $commandLocation[0].LineNumber + ',\d+\): error TX0215:.*\bRemoveCommand\b'
    try {
        $missingPeerLog = Join-Path $OutputRoot 'wildcard-missing-peer.log'
        & dotnet @skipArgs *> $missingPeerLog
        $code = $LASTEXITCODE
        $errors = @(Select-String -LiteralPath $missingPeerLog -Pattern '\berror [A-Z]+\d+:' |
            ForEach-Object { $_.Line.Trim() } | Sort-Object -Unique)
        if ($code -eq 0 -or $errors.Count -ne 1 -or $errors[0] -cnotmatch $expected) {
            Get-Content -LiteralPath $missingPeerLog -Tail 25 | Write-Host
            throw 'Expected TX0215 for the typed Prism command when all Native peers are skipped.'
        }

        # Stock WPF can still bind to the command generated by the normal C# compiler.
        [IO.File]::WriteAllText($view, $authored.Replace($generatedCommand, 'Command="{Binding RemoveCommand}"'))
        $stockPeerLog = Join-Path $OutputRoot 'wildcard-stock-peer.log'
        & dotnet @skipArgs *> $stockPeerLog
        if ($LASTEXITCODE -ne 0 -or
            (Select-String -LiteralPath $stockPeerLog -Pattern 'warning (CS9057|CS8032|CS8784|CS8785|AD0001):' -Quiet)) {
            Get-Content -LiteralPath $stockPeerLog -Tail 25 | Write-Host
            throw 'Skipping all Native peers must keep ordinary C# source generators enabled.'
        }
        $stockRunLog = Join-Path $OutputRoot 'wildcard-runtime.log'
        & dotnet (Join-Path $app "$fixture.dll") '--skip-native-peers' *> $stockRunLog
        if ($LASTEXITCODE -ne 0 -or (Get-Content -LiteralPath $stockRunLog -Raw).Trim() -cne 'Native Prism command smoke passed.') {
            Get-Content -LiteralPath $stockRunLog -Tail 25 | Write-Host
            throw 'The generated Prism command did not run after skipping all Native peers.'
        }
    } finally {
        [IO.File]::WriteAllBytes($view, $original)
    }

    $restoredBuildLog = Join-Path $OutputRoot 'wildcard-restored-default.log'
    & dotnet @buildArgs '--no-restore' '--verbosity' 'quiet' *> $restoredBuildLog
    if ($LASTEXITCODE -ne 0 -or
        (Select-String -LiteralPath $restoredBuildLog -Pattern 'warning (CS9057|CS8032|CS8784|CS8785|AD0001):' -Quiet)) {
        Get-Content -LiteralPath $restoredBuildLog -Tail 25 | Write-Host
        throw 'The Prism consumer did not rebuild after removing the wildcard.'
    }
    $restoredRunLog = Join-Path $OutputRoot 'wildcard-restored-runtime.log'
    & dotnet (Join-Path $app "$fixture.dll") *> $restoredRunLog
    if ($LASTEXITCODE -ne 0 -or (Get-Content -LiteralPath $restoredRunLog -Raw).Trim() -cne 'Native Prism command smoke passed.') {
        Get-Content -LiteralPath $restoredRunLog -Tail 25 | Write-Host
        throw 'The generated Prism command binding did not recover after removing the wildcard.'
    }

    $result = [ordered]@{
        Passed = $true
        PackageVersion = $version
        PackageSHA256 = $hash
        PrismCore = '8.1.97'
        PrismPeerGenerator = 'MvvmAIO.Prism.SourceGenerators/0.8.1'
        PrismAssembly = $prism.FullName
        StockAndTypedRuntime = $true
        BoxedNullableParameter = $true
        InvalidParameterDiagnostic = 'TX0225'
        WildcardMissingPeerDiagnostic = 'TX0215'
        WildcardRetainsGeneratedCSharpCommand = $true
        WildcardRestoredDefault = $true
        RuntimeToolingAssemblies = 0
    }
    if ($CompareCompilerTimings) { $result.Timing = $timing }
    $result | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath "$OutputRoot/result.json"
    Get-Content -LiteralPath "$OutputRoot/result.json"
} finally {
    Pop-Location
    foreach ($name in $settings.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
}

# The expected diagnostic build fails. Return success after verification and cleanup.
exit 0
