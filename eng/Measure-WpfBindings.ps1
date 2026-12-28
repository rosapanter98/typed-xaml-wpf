#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [ValidateRange(1, 100)][int]$Repetitions = 7,
    [ValidateRange(1000, 1000000)][int]$RowCount = 10000,
    [switch]$Collections,
    [switch]$DirectTemplates,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$SdkVersion
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'The WPF binding benchmark requires Windows.' }
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')

if (-not [IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$receipt = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if ($receipt.Passed -ne $true -or $receipt.Published -ne $false -or
    $receipt.SmokeResult -cne 'Native package smoke: 12 checks passed.') {
    throw 'VerificationRoot must contain a successful eng/Test-Native.ps1 result.'
}
$packageId = Get-WxsgVerifiedPackageId $receipt
$version = [string]$receipt.PackageVersion
if ($version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or
    [version]($version.Split('-')[0]) -lt [version]'0.2.0') {
    throw 'The benchmark needs a verified Typed XAML 0.2 or later package.'
}
if ($DirectTemplates) {
    if ($Collections) { throw 'Run DirectTemplates separately from Collections.' }
    if ([version]($version.Split('-')[0]) -lt [version]'3.6.0') { throw 'DirectTemplates requires Typed XAML 3.6 or later.' }
    if (!$PSBoundParameters.ContainsKey('Repetitions')) { $Repetitions = 8 }
    if (!$PSBoundParameters.ContainsKey('RowCount')) { $RowCount = 250000 }
    if ($Repetitions % 2) { throw 'Use an even repetition count to balance stock-first and direct-first pairs.' }
}
$archive = [IO.Path]::GetFullPath([string]$receipt.PackagePath)
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
if ($hash -cne $receipt.PackageSHA256) { throw 'The verified archive hash changed.' }

$source = Join-Path $OutputRoot 'source'
$artifacts = Join-Path $OutputRoot 'artifacts'
$packages = Join-Path $OutputRoot 'packages'
$temp = Join-Path $OutputRoot 'tmp'
foreach ($path in @($source, $packages, $temp)) { [void][IO.Directory]::CreateDirectory($path) }
$fixture = Join-Path $PSScriptRoot '../tests/WpfBindingBenchmark'
$typedSearch = $Collections -and [version]($version.Split('-')[0]) -ge [version]'2.4.0'
$files = @('Program.cs','CollectionProbe.cs','ThumbnailProbe.cs','StockGrid.xaml','TypedGrid.xaml',
    'DirectBindingProbe.cs','StockCard.xaml','TypedCard.xaml')
if ($typedSearch) { $files += 'QueryGrid.xaml' }
if ($DirectTemplates) { $files += 'DirectTemplateProbe.cs', 'StockCellsGrid.xaml', 'DirectCellsGrid.xaml' }
foreach ($file in $files) {
    Copy-Item -LiteralPath (Join-Path $fixture $file) -Destination $source
}
$config = Join-Path $source 'NuGet.Config'
'<configuration><packageSources><clear /></packageSources><fallbackPackageFolders><clear /></fallbackPackageFolders></configuration>' |
    Set-Content -LiteralPath $config
if ($SdkVersion) {
    @{ sdk = @{ version = $SdkVersion; rollForward = 'disable' } } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $source 'global.json')
} else {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../global.json') -Destination $source
}

$environment = @{
    TEMP = $temp
    TMP = $temp
    DOTNET_CLI_HOME = Join-Path $OutputRoot 'dotnet-home'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    NUGET_HTTP_CACHE_PATH = Join-Path $OutputRoot 'http-cache'
    NUGET_SCRATCH = Join-Path $OutputRoot 'nuget-scratch'
}
$previous = @{}
Push-Location -LiteralPath $source
try {
    foreach ($name in $environment.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $environment[$name], 'Process')
    }
    $sdk = (& dotnet --version | Select-Object -Last 1)
    if ($LASTEXITCODE -ne 0) { throw 'Could not determine the benchmark SDK.' }
    $targetFramework = "net$(([version]$sdk).Major).0-windows"
    Copy-WpfFixtureProject (Join-Path $fixture 'WpfBindingBenchmark.csproj') (Join-Path $source 'WpfBindingBenchmark.csproj') $targetFramework
    $buildLog = Join-Path $OutputRoot 'build.log'
    $buildOptions = @('-c', 'Release', '--artifacts-path', $artifacts,
        '--disable-build-servers', '--nologo', '-v:quiet', "-p:BenchmarkPackageId=$packageId",
        "-p:BenchmarkPackageVersion=$version", "-p:RestorePackagesPath=$packages",
        "-p:RestoreSources=$(Split-Path $archive -Parent)", "-p:RestoreConfigFile=$config",
        '-p:RestoreFallbackFolders=', '-p:RestoreAdditionalProjectFallbackFolders=',
        '-p:RestoreAdditionalProjectSources=', '-p:NuGetAudit=false',
        '-p:ImportDirectoryBuildProps=false', '-p:ImportDirectoryBuildTargets=false',
        '-p:ImportDirectoryPackagesProps=false')
    if ($typedSearch) { $buildOptions += '-p:UseTypedSearch=true' }
    if ($DirectTemplates) { $buildOptions += '-p:UseDirectTemplates=true', '-p:TypedXamlDirectBindings=true' }
    & dotnet build WpfBindingBenchmark.csproj @buildOptions *> $buildLog
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $buildLog -Tail 30 | Write-Host
        throw "The benchmark build failed. See $buildLog"
    }

    $normalizedId = $packageId.ToLowerInvariant()
    $normalizedVersion = $version.ToLowerInvariant()
    $restored = Join-Path $packages "$normalizedId/$normalizedVersion/$normalizedId.$normalizedVersion.nupkg"
    if ((Get-FileHash -LiteralPath $restored -Algorithm SHA256).Hash -cne $hash) {
        throw 'The restored benchmark package differs from the verified archive.'
    }

    $dll = Join-Path $artifacts 'bin/WpfBindingBenchmark/release/WpfBindingBenchmark.dll'
    $measurementsPath = Join-Path $OutputRoot 'measurements.json'
    $arguments = @($Repetitions, $measurementsPath, $RowCount)
    if ($Collections) { $arguments += 'collections' }
    if ($DirectTemplates) { $arguments += 'direct-templates' }
    & dotnet $dll @arguments
    if ($LASTEXITCODE -ne 0) { throw 'The detached grid benchmark failed.' }
    $run = Get-Content -LiteralPath $measurementsPath -Raw | ConvertFrom-Json
    $modes = if ($DirectTemplates) { 'Stock', 'Direct' } else { 'Stock', 'Typed' }
    $workloads = if ($DirectTemplates) {
        'Flat', 'Dotted', 'Style', 'Template', 'Multi', 'Amount', 'Status', 'TwoLabels', 'SameAmount'
    } else { 'Grid' }
    $summary = foreach ($workload in $workloads) {
        foreach ($mode in $modes) {
            $runs = @($run.Measurements | Where-Object {
                $_.Mode -ceq $mode -and (!$DirectTemplates -or $_.Workload -ceq $workload)
            })
            if ($runs.Count -ne $Repetitions) { throw "Missing $mode $workload measurements." }
            $row = [ordered]@{}
            if ($DirectTemplates) {
                if (@($runs | Where-Object First).Count * 2 -ne $Repetitions) { throw "Unbalanced $mode $workload." }
                $row.Workload = $workload
                $row.UpdateAllocatedBytes = [Math]::Round((Get-WpfBenchmarkMedian $runs.UpdateAllocatedBytes))
                $row.NotificationAllocatedBytes = [Math]::Round((Get-WpfBenchmarkMedian $runs.NotificationAllocatedBytes))
            }
            $row.Mode = $mode
            $row.ScrollMedianMilliseconds = [Math]::Round((Get-WpfBenchmarkMedian $runs.ScrollMilliseconds), 2)
            $row.UpdateMedianMilliseconds = [Math]::Round((Get-WpfBenchmarkMedian $runs.UpdateMilliseconds), 2)
            $row.ScrollAllocatedBytes = [Math]::Round((Get-WpfBenchmarkMedian $runs.ScrollAllocatedBytes))
            $row.MaximumRealizedRows = ($runs.RealizedRows | Measure-Object -Maximum).Maximum
            [pscustomobject]$row
        }
    }

    $result = [ordered]@{
        Package = @{ Id = $packageId; Version = $version; SHA256 = $hash }
        DotNetSdk = $sdk
        TargetFramework = $targetFramework
        Runtime = $run.Runtime
        Host = [Runtime.InteropServices.RuntimeInformation]::OSDescription
        Architecture = $run.Architecture
        RowCount = $run.RowCount
        ScrollSteps = $run.ScrollSteps
        WarmupPairs = $run.WarmupPairs
        Repetitions = $Repetitions
        Summary = $summary
        Search = $run.Search
        Thumbnails = $run.Thumbnails
        Measurements = $run.Measurements
    }
    if ($DirectTemplates) { $result.UpdateSteps = $run.UpdateSteps }
    $result | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    if ($DirectTemplates) {
        $summary | Format-Table -AutoSize Workload, Mode,
            @{ Label = 'Scroll ms'; Expression = 'ScrollMedianMilliseconds' },
            @{ Label = 'Update ms'; Expression = 'UpdateMedianMilliseconds' },
            @{ Label = 'Scroll MiB'; Expression = { $_.ScrollAllocatedBytes / 1MB }; FormatString = 'N1' },
            @{ Label = 'Update KiB'; Expression = { $_.UpdateAllocatedBytes / 1KB }; FormatString = 'N1' },
            @{ Label = 'Notify KiB'; Expression = { $_.NotificationAllocatedBytes / 1KB }; FormatString = 'N1' },
            @{ Label = 'Rows'; Expression = 'MaximumRealizedRows'; FormatString = 'N0' }
    } else {
        $summary | Format-Table
    }
} finally {
    foreach ($name in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
    }
    Pop-Location
}
