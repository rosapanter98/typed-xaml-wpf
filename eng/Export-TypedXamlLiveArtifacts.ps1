#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageVerificationRoot,
    [Parameter(Mandatory)][string]$VsixVerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot
)

$ErrorActionPreference = 'Stop'
if (![IO.Path]::IsPathFullyQualified($OutputRoot)) { throw 'Use a fresh absolute OutputRoot.' }
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
if (Test-Path -LiteralPath $OutputRoot) { throw 'Use a fresh absolute OutputRoot.' }

. (Join-Path $PSScriptRoot 'TypedXamlLiveArtifacts.Helpers.ps1')
$artifacts = Read-TypedXamlLiveArtifacts $PackageVerificationRoot $VsixVerificationRoot
$package = $artifacts.PackageReceipt
$vsix = $artifacts.VsixReceipt
$packageFolder = Join-Path $OutputRoot 'package'
$vsixFolder = Join-Path $OutputRoot 'vsix'
$package.PackagePath = "$($package.PackageId).$($package.PackageVersion).nupkg"
$vsix.Vsix = 'TypedXaml.Wpf.VisualStudio.vsix'
$packageArchive = Join-Path $packageFolder $package.PackagePath
$vsixArchive = Join-Path $vsixFolder $vsix.Vsix

New-Item -ItemType Directory -Path $packageFolder,$vsixFolder | Out-Null
[IO.File]::Copy($artifacts.PackageArchive, $packageArchive)
[IO.File]::Copy($artifacts.VsixArchive, $vsixArchive)
if ((Get-FileHash -LiteralPath $packageArchive).Hash -cne $package.PackageSHA256 -or
    (Get-FileHash -LiteralPath $vsixArchive).Hash -cne $vsix.VsixSHA256) {
    throw 'A staged archive differs from its verification receipt.'
}
$package | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $packageFolder 'result.json')
$vsix | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $vsixFolder 'result.json')
