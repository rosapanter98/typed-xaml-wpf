#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Repository = (Join-Path $PSScriptRoot '..'),
    [ValidatePattern('^[0-9a-f]{40}$')][string]$ExpectedRevision
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Repository).ProviderPath
$compilerPath = 'external/XamlToCSharpGenerator'

function Read-Git([string]$Checkout, [string[]]$Arguments, [string]$Failure) {
    $result = & git -C $Checkout @Arguments
    if ($LASTEXITCODE -ne 0) { throw $Failure }
    $result
}

$revision = Read-Git $root @('rev-parse', '--verify', 'HEAD') 'Could not determine the package revision.'
if ($revision -cnotmatch '^[0-9a-f]{40}$' -or ($ExpectedRevision -and $revision -cne $ExpectedRevision)) {
    throw 'The package checkout does not match the expected release revision.'
}
$entry = Read-Git $root @('ls-tree', 'HEAD', '--', $compilerPath) 'Could not read the shared compiler pin.'
if ($entry -cnotmatch '^160000 commit ([0-9a-f]{40})\t') {
    throw 'The committed package revision must pin the shared XAML compiler submodule.'
}
$pin = $Matches[1]

$compiler = Join-Path $root $compilerPath
if (!(Test-Path -LiteralPath (Join-Path $compiler '.git'))) {
    throw 'Initialize the shared XAML compiler submodule before verifying release sources.'
}
$compilerRevision = Read-Git $compiler @('rev-parse', '--verify', 'HEAD') 'Could not determine the shared XAML compiler revision.'
if ($compilerRevision -cne $pin) {
    throw "The shared XAML compiler is at $compilerRevision. The package revision pins $pin."
}

$packageChanges = @(Read-Git $root @('status', '--porcelain=v1', '--untracked-files=normal', '--ignore-submodules=dirty') 'Could not inspect the package checkout.')
$compilerChanges = @(Read-Git $compiler @('status', '--porcelain=v1', '--untracked-files=normal', '--ignore-submodules=none') 'Could not inspect the shared compiler checkout.')
if ($packageChanges.Count -or $compilerChanges.Count) {
    if ($packageChanges.Count) { Write-Warning ("Package changes`n" + ($packageChanges -join "`n")) }
    if ($compilerChanges.Count) { Write-Warning ("Shared compiler changes`n" + ($compilerChanges -join "`n")) }
    throw "Release sources must be clean. Package checkout: $($packageChanges.Count) changed entries. Shared compiler: $($compilerChanges.Count) changed entries."
}

[pscustomobject]@{
    PackageRevision = $revision
    CompilerRevision = $compilerRevision
}
