#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'The Visual Basic WPF sample requires Windows.' }
if (![IO.Path]::IsPathFullyQualified($OutputRoot)) { throw 'OutputRoot must be an absolute path.' }
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
if (Test-Path -LiteralPath $OutputRoot) { throw 'Use a fresh OutputRoot.' }
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')

$receipt = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
$packageId = Get-WxsgVerifiedPackageId $receipt
$version = [string]$receipt.PackageVersion
if ($receipt.Passed -ne $true -or $packageId -cne 'TypedXaml.Wpf' -or
    $version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') {
    throw 'A successful TypedXaml.Wpf package verification is required.'
}
$archive = [IO.Path]::GetFullPath([string]$receipt.PackagePath)
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
if ($hash -cne $receipt.PackageSHA256) { throw 'The archive differs from the verified package.' }

$sdk = '8.0.100'
$framework = 'net8.0-windows'
$source = Join-Path $OutputRoot 'sample'
$packages = Join-Path $OutputRoot 'packages'
$temp = Join-Path $OutputRoot 'tmp'
New-Item -ItemType Directory -Path $source,$packages,$temp | Out-Null
$sample = Join-Path $PSScriptRoot '../samples/vb-classless-resources'
Get-ChildItem -LiteralPath $sample -File |
    Where-Object Extension -In '.vbproj','.vb','.xaml' |
    Copy-Item -Destination $source

$project = Join-Path $source 'VbClasslessResources.vbproj'
[xml]$projectXml = Get-Content -LiteralPath $project -Raw
$projectXml.SelectSingleNode('/Project/PropertyGroup/TargetFramework').InnerText = $framework
$projectXml.Save($project)
@{ sdk = @{ version = $sdk; rollForward = 'disable' } } | ConvertTo-Json |
    Set-Content -LiteralPath (Join-Path $source 'global.json')

$settings = @{
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_CLI_HOME = (Join-Path $OutputRoot 'cli-home')
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    TEMP = $temp
    TMP = $temp
}
$previous = @{}
foreach ($name in $settings.Keys) {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
}
Push-Location -LiteralPath $source
try {
    $actualSdk = (& dotnet --version | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $actualSdk -cne $sdk) { throw "Expected SDK $sdk, got $actualSdk." }

    $feed = Split-Path -LiteralPath $archive
    $generated = Join-Path $OutputRoot 'generated'
    $output = Join-Path $OutputRoot 'app'
    $buildLog = Join-Path $OutputRoot 'build.log'
    $buildArguments = @('build', $project, '-c', 'Release', '-o', $output, '--source', $feed,
        '--disable-build-servers', "-p:WxsgPackageVersion=$version", "-p:RestorePackagesPath=$packages",
        '-p:RestoreFallbackFolders=', '-p:RestoreAdditionalProjectFallbackFolders=', '-p:RestoreAdditionalProjectSources=',
        '-p:NuGetAudit=false', '-p:UseSharedCompilation=false', '-p:WarningsAsErrors=BC42502',
        '-p:EmitCompilerGeneratedFiles=true', "-p:CompilerGeneratedFilesOutputPath=$generated")
    & dotnet @buildArguments *> $buildLog
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $buildLog -Tail 30 | Write-Host
        throw 'The packaged Visual Basic SourceGen build failed.'
    }

    if ([version]($version.Split('-')[0]) -ge [version]'0.6.0' -and
        !(Select-String -LiteralPath $buildLog -SimpleMatch 'TX0317' -Quiet)) {
        throw 'The SourceGen sample built without its deprecation warning.'
    }

    $cachedId = $packageId.ToLowerInvariant()
    $cachedVersion = $version.ToLowerInvariant()
    $cached = Join-Path $packages "$cachedId/$cachedVersion/$cachedId.$cachedVersion.nupkg"
    if ((Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -cne $hash) {
        throw 'The restored package differs from the verified archive.'
    }
    $view = @(Get-ChildItem -LiteralPath $generated -Recurse -File -Filter '*Screens_ClickView.wpf.g.vb')
    if ($view.Count -ne 1 -or (Select-String -LiteralPath $view[0].FullName -Pattern 'Sub\s+InitializeComponent' -Quiet)) {
        throw 'Expected one generated VB view that leaves InitializeComponent to WPF.'
    }

    $runtimeDlls = @(Get-ChildItem -LiteralPath $output -Recurse -File -Filter '*.dll')
    if ($runtimeDlls.Count -ne 1 -or $runtimeDlls[0].Name -cne 'Presentation.dll') {
        throw 'The detached sample output must contain only the app DLL.'
    }
    $runtimeLog = Join-Path $OutputRoot 'runtime.log'
    & dotnet (Join-Path $output 'Presentation.dll') *> $runtimeLog
    if ($LASTEXITCODE -ne 0 -or !(Select-String -LiteralPath $runtimeLog -SimpleMatch -Pattern 'WXSG-SAMPLE-OK' -Quiet)) {
        Get-Content -LiteralPath $runtimeLog -Tail 20 | Write-Host
        throw 'The detached Visual Basic WPF app failed its resource and event checks.'
    }

    $result = [pscustomobject]@{
        Passed = $true; PackageId = $packageId; PackageVersion = $version; PackageSHA256 = $hash
        SdkVersion = $actualSdk; TargetFramework = $framework; AddedRuntimeDlls = 0
    }
    $result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    Write-Host "Packaged Visual Basic SourceGen passed on SDK $actualSdk ($framework)."
}
finally {
    Pop-Location
    foreach ($name in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
    }
}
