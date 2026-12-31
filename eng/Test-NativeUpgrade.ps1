#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [ValidateSet('1.5.0','2.10.2','3.0.0-rc.1','3.0.0','3.3.0','3.5.0','3.6.0','3.7.0','3.8.0','3.9.0','3.10.0')][string]$Baseline = '2.10.2',
    [ValidateNotNullOrEmpty()][string]$BaselineVerificationRoot
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'The Native WPF upgrade check requires Windows.' }
if (![IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh, absolute OutputRoot.'
}
$run = [IO.Path]::GetFullPath($OutputRoot)
$verifiedRoot = (Resolve-Path -LiteralPath $VerificationRoot).ProviderPath.TrimEnd('\','/')
if ($run.StartsWith($verifiedRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Use an OutputRoot outside VerificationRoot.'
}
$verified = Get-Content -LiteralPath (Join-Path $verifiedRoot 'result.json') -Raw | ConvertFrom-Json
$candidate = [string]$verified.PackageVersion
$archive = [string]$verified.PackagePath
if ($verified.Passed -ne $true -or $verified.PackageId -cne 'TypedXaml.Wpf' -or
    $candidate -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or
    ([version]($candidate.Split('-')[0]) -lt [version]($Baseline.Split('-')[0])) -or
    ($candidate.Split('-')[0] -eq $Baseline.Split('-')[0] -and (!$Baseline.Contains('-') -or $candidate.Contains('-'))) -or
    (Get-FileHash -LiteralPath $archive).Hash -cne $verified.PackageSHA256) {
    throw "Expected a verified TypedXaml.Wpf package newer than $baseline."
}

$baselineFeed = 'https://api.nuget.org/v3/index.json'
$baselineHash = $null
if ($BaselineVerificationRoot) {
    $previousRoot = (Resolve-Path -LiteralPath $BaselineVerificationRoot).ProviderPath.TrimEnd('\','/')
    if ($run.StartsWith($previousRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Use an OutputRoot outside BaselineVerificationRoot.'
    }
    $receipt = Get-Content -LiteralPath (Join-Path $previousRoot 'result.json') -Raw | ConvertFrom-Json
    $previousArchive = [string]$receipt.PackagePath
    if ($receipt.Passed -ne $true -or $receipt.PackageId -cne 'TypedXaml.Wpf' -or
        $receipt.PackageVersion -cne $Baseline -or $receipt.SmokeResult -cne 'Native package smoke: 12 checks passed.' -or
        (Get-FileHash -LiteralPath $previousArchive).Hash -cne $receipt.PackageSHA256) {
        throw "Expected a verified TypedXaml.Wpf $Baseline baseline package."
    }
    $baselineFeed = Split-Path -LiteralPath $previousArchive
    $baselineHash = $receipt.PackageSHA256
}

. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')
$source = Join-Path $run 'source'
$packages = Join-Path $run 'packages'
$temp = Join-Path $run 'tmp'
New-Item -ItemType Directory -Path $source,$packages,$temp | Out-Null
Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot '../tests/NativePackageSmoke') -File | Copy-Item -Destination $source
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../global.json') -Destination $run
$config = Join-Path $run 'NuGet.Config'
'<configuration><packageSources><clear /></packageSources><fallbackPackageFolders><clear /></fallbackPackageFolders></configuration>' |
    Set-Content -LiteralPath $config

function Test-ConsumerVersion([string]$Version, [string]$Feed) {
    # A normal build restores the changed PackageReference in place. Keep both bin and obj.
    $options = @('-c', 'Release', '--disable-build-servers', '-p:NuGetAudit=false',
        "-p:RestoreConfigFile=$config", "-p:RestoreSources=$Feed",
        '-p:WxsgPackageId=TypedXaml.Wpf', "-p:WxsgPackageVersion=$Version")
    & dotnet build @options | Out-Host
    if ($LASTEXITCODE) { throw "Native WPF build failed with $Version." }

    $assets = Get-Content -LiteralPath 'obj/project.assets.json' -Raw | ConvertFrom-Json -AsHashtable
    if (!$assets.libraries.Contains("TypedXaml.Wpf/$Version")) { throw "Expected to restore TypedXaml.Wpf $Version." }
    $cached = Join-Path $packages "typedxaml.wpf/$Version/typedxaml.wpf.$Version.nupkg"
    $hash = (Get-FileHash -LiteralPath $cached).Hash
    if ($Version -ceq $candidate -and $hash -cne $verified.PackageSHA256) {
        throw 'The upgraded package differs from the verified archive.'
    }
    if ($Version -ceq $Baseline -and $baselineHash -and $hash -cne $baselineHash) {
        throw 'The restored baseline differs from the verified archive.'
    }

    $publication = Read-WxsgPublication (Join-Path $source 'obj/Release/net10.0-windows/wxsg')
    $inputs = Read-WxsgPublicationXml ([IO.File]::ReadAllBytes($publication.InputsPath))
    $packageRoot = (Join-Path $packages 'typedxaml.wpf') + '\'
    $tools = @($inputs.NativeCompilation.Analyzers.Item.Path |
        Where-Object { $_.StartsWith($packageRoot, [StringComparison]::OrdinalIgnoreCase) })
    $expected = [Management.Automation.WildcardPattern]::Escape("$packageRoot$Version\") + '*'
    if (!$tools.Count -or ($tools -notlike $expected)) {
        throw "The Native compiler inputs must reference only the $Version package tools."
    }
    $bin = Join-Path $source 'bin/Release/net10.0-windows'
    $dlls = @(Get-ChildItem -LiteralPath $bin -Filter '*.dll' -Recurse -File)
    if ($dlls.Count -ne 1 -or $dlls[0].Name -cne 'NativePackageSmoke.dll') {
        throw "Unexpected application DLLs with $Version. Found $($dlls.Name -join ', ')."
    }
    $runtime = (& dotnet $dlls[0].FullName | Out-String).Trim()
    if ($LASTEXITCODE -or $runtime -cne 'Native package smoke: 12 checks passed.') {
        throw "Native WPF smoke failed with $Version. $runtime"
    }
    Write-Host "TypedXaml.Wpf $Version - $runtime"
    [pscustomobject]@{
        PackageVersion = $Version; PackageSHA256 = $hash; Runtime = $runtime
        InputSignature = $publication.InputSignature
    }
}

$settings = @{
    DOTNET_CLI_HOME = Join-Path $run 'home'
    DOTNET_NOLOGO = 'true'
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    NUGET_PACKAGES = $packages
    NUGET_HTTP_CACHE_PATH = Join-Path $run 'http-cache'
    NUGET_SCRATCH = Join-Path $run 'nuget-scratch'
    TEMP = $temp
    TMP = $temp
}
$previous = @{}
Push-Location -LiteralPath $source
try {
    foreach ($name in $settings.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
    }
    $sdk = (& dotnet --version | Out-String).Trim()
    if ($LASTEXITCODE -or $sdk -notmatch '^10\.0\.\d+$') { throw "Expected a .NET 10 SDK, found $sdk." }
    $before = Test-ConsumerVersion $Baseline $baselineFeed
    $after = Test-ConsumerVersion $candidate (Split-Path -LiteralPath $archive)
    if ($before.InputSignature -ceq $after.InputSignature) {
        throw 'The Native compiler reused the earlier package publication after the upgrade.'
    }
    # The downgrade must discard the candidate's generated files without deleting bin or obj.
    $rollback = Test-ConsumerVersion $Baseline $baselineFeed
    if ($rollback.PackageSHA256 -cne $before.PackageSHA256 -or $rollback.InputSignature -ceq $after.InputSignature) {
        throw "Rollback did not restore the original $Baseline package and invalidate the candidate publication."
    }
    [pscustomobject]@{
        Passed = $true; PackageId = $verified.PackageId; PackageVersion = $candidate; PackageSHA256 = $after.PackageSHA256
        SdkVersion = $sdk; TargetFramework = 'net10.0-windows'; Before = $before; After = $after; Rollback = $rollback
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'result.json')
} finally {
    Pop-Location
    foreach ($name in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
    }
}
