#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [ValidateSet('win-x64','win-arm64')][string]$Runtime = 'win-x64',
    [switch]$SelfContained
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Publishing the WPF Controls Gallery requires Windows.' }
if (-not [IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$receipt = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if (!$receipt.Passed -or $receipt.PackageId -ne 'TypedXaml.Wpf' -or
    (Get-FileHash -LiteralPath $receipt.PackagePath).Hash -ne $receipt.PackageSHA256) {
    throw 'Run Test-Native.ps1 first and use the verified package without modifying it.'
}

$version = $receipt.PackageVersion
$feed = (New-Item -ItemType Directory -Path (Join-Path $OutputRoot feed)).FullName
Copy-Item -LiteralPath $receipt.PackagePath -Destination $feed
$publishDir = Join-Path $OutputRoot 'publish'
$previous = @{}
foreach ($key in @('NUGET_PACKAGES','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH')) {
    $previous[$key] = [Environment]::GetEnvironmentVariable($key)
}
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:NUGET_PACKAGES = Join-Path $OutputRoot packages
    $common = @('-c','Release','--disable-build-servers','-p:UseSharedCompilation=false',
        "-p:RestoreSources=$feed",'-p:NuGetAudit=false',"-p:TypedXamlVersion=$version")

    dotnet pack src/TypedXaml.Wpf.Controls/TypedXaml.Wpf.Controls.csproj @common `
        --artifacts-path "$OutputRoot/library" -o $feed "-p:Version=$version" "-p:PackageVersion=$version"
    if ($LASTEXITCODE) { throw 'Controls package pack failed.' }

    $sc = if ($SelfContained) { 'true' } else { 'false' }
    $publishArgs = @(
        'publish', 'tests/ControlsSmoke/ControlsSmoke.csproj',
        '-c', 'Release', '-r', $Runtime,
        "--self-contained:$sc",
        '--disable-build-servers',
        '-p:UseSharedCompilation=false',
        '-p:OutputType=WinExe',
        '-p:AssemblyName=TypedXaml.Wpf.Controls.Gallery',
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        "-p:TypedXamlVersion=$version",
        "-p:RestoreAdditionalProjectSources=$feed",
        '-p:NuGetAudit=false',
        '--artifacts-path', "$OutputRoot/gallery",
        '-o', $publishDir
    )
    & dotnet @publishArgs
    if ($LASTEXITCODE) { throw 'Controls Gallery publish failed.' }

    $exe = Join-Path $publishDir 'TypedXaml.Wpf.Controls.Gallery.exe'
    if (-not (Test-Path -LiteralPath $exe)) { throw "Expected gallery executable at $exe." }

    $zipPath = Join-Path $OutputRoot "TypedXaml.Wpf.Controls.Gallery-$version-$Runtime.zip"
    Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $zipPath -Force
    $result = [pscustomobject]@{
        Passed = $true
        Version = $version
        Runtime = $Runtime
        SelfContained = [bool]$SelfContained
        Executable = $exe
        Archive = $zipPath
        ArchiveSHA256 = (Get-FileHash -LiteralPath $zipPath).Hash
        ArchiveBytes = (Get-Item -LiteralPath $zipPath).Length
    }
    $result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    $result | ConvertTo-Json
} finally {
    Pop-Location
    foreach ($pair in $previous.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($pair.Key, $pair.Value)
    }
}
