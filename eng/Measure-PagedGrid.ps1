#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$ControlsRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [ValidateRange(10000, 1000000)][int]$RowCount = 1000000,
    [ValidateRange(1, 20)][int]$Repetitions = 4,
    [ValidateRange(2, 100)][int]$Jumps = 24,
    [switch]$WpfBindings
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'The paging benchmark requires Windows.' }
if (![IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$core = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
$controls = Get-Content -LiteralPath (Join-Path $ControlsRoot 'result.json') -Raw | ConvertFrom-Json
$version = $core.PackageVersion
if (!$core.Passed -or !$controls.Passed -or $core.PackageId -cne 'TypedXaml.Wpf' -or
    $controls.PackageId -cne 'TypedXaml.Wpf.Controls' -or $controls.PackageVersion -cne $version -or
    $controls.CoreSHA256 -cne $core.PackageSHA256 -or [version]($version.Split('-')[0]) -lt [version]'3.10.0') {
    throw 'Use matching 3.10 or newer Test-Native and Test-Controls results.'
}
$run = [IO.Path]::GetFullPath($OutputRoot)
$feed = Join-Path $run 'feed'
$source = Join-Path $run 'source'
$null = New-Item -ItemType Directory -Path $run,$feed,$source,"$run/tmp"
foreach ($package in $core,$controls) {
    if ((Get-FileHash -LiteralPath $package.PackagePath).Hash -cne $package.PackageSHA256) { throw 'Changed package.' }
    Copy-Item -LiteralPath $package.PackagePath -Destination $feed
}
foreach ($file in 'PagedGridBenchmark.csproj','LoanGrid.xaml','Program.cs','LoanStore.cs') {
    Copy-Item -LiteralPath "$PSScriptRoot/../tests/PagedGridBenchmark/$file" -Destination $source
}
Copy-Item -LiteralPath "$PSScriptRoot/../global.json" -Destination $source
@'
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="../feed" />
    <add key="nuget" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="TypedXaml.Wpf*" /></packageSource>
    <packageSource key="nuget"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
'@ | Set-Content -LiteralPath "$source/NuGet.Config"

function Get-PagingMedian([double[]]$Values) {
    $sorted = @($Values | Sort-Object)
    $middle = $sorted.Length -shr 1
    if ($sorted.Length % 2) { return $sorted[$middle] }
    return ($sorted[$middle - 1] + $sorted[$middle]) / 2
}

$settings = @{
    NUGET_PACKAGES = "$run/packages"
    NUGET_HTTP_CACHE_PATH = "$run/http"
    NUGET_SCRATCH = "$run/scratch"
    TEMP = "$run/tmp"
    TMP = "$run/tmp"
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_CLI_HOME = "$run/cli"
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
}
$previous = @{}
Push-Location -LiteralPath $source
try {
    foreach ($key in $settings.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
        [Environment]::SetEnvironmentVariable($key, $settings[$key], 'Process')
    }
    $direct = !$WpfBindings
    $sdk = dotnet --version
    if ($LASTEXITCODE) { throw 'SDK unavailable.' }
    dotnet build PagedGridBenchmark.csproj -c Release --artifacts-path "$run/build" --disable-build-servers -m:1 -nr:false "-p:TypedXamlDirectBindings=$direct" "-p:BenchmarkPackageVersion=$version" -p:UseSharedCompilation=false -p:NuGetAudit=false *> "$run/build.log"
    if ($LASTEXITCODE) { throw "Paging consumer build failed. See $run/build.log." }
    foreach ($package in $core,$controls) {
        $id = $package.PackageId.ToLowerInvariant()
        if ((Get-FileHash -LiteralPath "$run/packages/$id/$version/$id.$version.nupkg").Hash -cne $package.PackageSHA256) {
            throw "The benchmark restored different $id bytes."
        }
    }
    $app = "$run/build/bin/PagedGridBenchmark/release/PagedGridBenchmark.dll"
    $database = "$run/loans.sqlite"
    dotnet $app seed $database $RowCount
    if ($LASTEXITCODE) { throw 'SQLite fixture creation failed.' }
    # Verify a viewport larger than the cache separately from timed pairs.
    dotnet $app paged $database $RowCount 8 "$run/pressure.json" 1
    if ($LASTEXITCODE) { throw 'Paging with a single cache page failed.' }
    $pressure = Get-Content -LiteralPath "$run/pressure.json" -Raw | ConvertFrom-Json
    if (!$pressure.verified -or $pressure.cachePages -ne 1 -or $pressure.maximumCache -ne 1) {
        throw 'The one-page cache probe did not exercise the requested limit.'
    }
    $samples = [Collections.Generic.List[object]]::new()
    for ($round = 0; $round -le $Repetitions; $round++) {
        $modes = if ($round % 2) { 'stock','paged' } else { 'paged','stock' }
        foreach ($mode in $modes) {
            $file = "$run/$round-$mode.json"
            dotnet $app $mode $database $RowCount $Jumps $file 6
            if ($LASTEXITCODE) { throw "Grid verification failed in $mode round $round." }
            $sample = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
            if ($sample.verified -ne $true -or $sample.mode -cne $mode -or $sample.count -ne $RowCount -or
                $sample.direct -ne ($direct -and $mode -eq 'paged') -or $sample.cachePages -ne 6 -or
                $sample.jumpsMs.Count -ne $Jumps) { throw "Incomplete sample in $file." }
            if ($round) { $samples.Add($sample) }
        }
    }
    $summary = foreach ($mode in 'stock','paged') {
        $rows = @($samples | Where-Object mode -EQ $mode)
        $times = @($rows | ForEach-Object { $_.jumpsMs } | Sort-Object)
        [ordered]@{
            Mode = $mode
            ReadyMs = Get-PagingMedian $rows.readyMs
            FirstRows = Get-PagingMedian $rows.firstRows
            AllocatedBytes = Get-PagingMedian $rows.allocated
            ManagedDeltaBytes = Get-PagingMedian $rows.retained
            MedianJumpMs = Get-PagingMedian $times
            P95JumpMs = $times[[Math]::Ceiling($times.Count * 0.95) - 1]
        }
    }
    [ordered]@{
        Passed = $true; Sdk = $sdk; PackageVersion = $version; CoreSHA256 = $core.PackageSHA256
        ControlsSHA256 = $controls.PackageSHA256; Direct = $direct; Rows = $RowCount
        SinglePageVerified = $true; WarmupPairs = 1; MeasuredPairs = $Repetitions; JumpsPerRun = $Jumps
        PagedSortMs = Get-PagingMedian @($samples | Where-Object mode -EQ 'paged' | ForEach-Object sortMs)
        PagedSortUiAllocatedBytes = Get-PagingMedian @($samples | Where-Object mode -EQ 'paged' | ForEach-Object sortAllocated)
        Summary = $summary; Samples = $samples
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath "$run/result.json"
    $summary | ForEach-Object { [pscustomobject]$_ } | Format-Table
} finally {
    Pop-Location
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key], 'Process') }
}
