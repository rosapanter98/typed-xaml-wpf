#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$')][string]$Version,
    [Parameter(Mandatory)][string]$PackageDirectory,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-F]{64}$')][string]$PackageHash,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-F]{64}$')][string]$SymbolsHash,
    [Parameter(Mandatory)][string]$ToolingDirectory,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-F]{64}$')][string]$VsixHash
)

$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/Assert-TypedXamlReleaseTag.ps1" -Version $Version
$tag = "v$Version"
$repository = $env:GITHUB_REPOSITORY
$prerelease = $Version.Contains('-')
$assets = @(
    @{ Path = Join-Path $PackageDirectory "TypedXaml.Wpf.$Version.nupkg"; Hash = $PackageHash },
    @{ Path = Join-Path $PackageDirectory "TypedXaml.Wpf.$Version.snupkg"; Hash = $SymbolsHash },
    @{ Path = Join-Path $ToolingDirectory 'TypedXaml.Wpf.VisualStudio.vsix'; Hash = $VsixHash }
)
foreach ($asset in $assets) {
    if ((Get-FileHash -LiteralPath $asset.Path -Algorithm SHA256).Hash -cne $asset.Hash) {
        throw "The release asset differs from the verified artifact: $($asset.Path)."
    }
}

function Get-MatchingRelease {
    # Authenticated release listings include drafts as well as published releases.
    $json = & gh api "repos/$repository/releases?per_page=100" --paginate --slurp
    if ($LASTEXITCODE -ne 0) { throw "Could not list GitHub Releases for $repository." }
    $pages = ConvertFrom-Json -InputObject ($json -join "`n") -NoEnumerate
    $releases = @(foreach ($page in $pages) {
        foreach ($candidate in $page) {
            if ($candidate.tag_name -ceq $tag) { $candidate }
        }
    })
    if ($releases.Count -gt 1) { throw "More than one GitHub Release matches $tag." }
    if ($releases.Count -eq 1) {
        if ($releases[0].prerelease -ne $prerelease) { throw "The GitHub Release for $tag has the wrong prerelease setting." }
        return $releases[0]
    }
}

function Get-MissingAssets($Release) {
    foreach ($asset in $assets) {
        $name = [IO.Path]::GetFileName($asset.Path)
        $existing = @($Release.assets | Where-Object { $_.name -ceq $name })
        if ($existing.Count -eq 0) {
            $asset.Path
        } elseif ($existing.Count -ne 1 -or $existing[0].state -cne 'uploaded' -or
            $existing[0].digest -ine "sha256:$($asset.Hash)") {
            throw "The existing $tag release asset differs from the verified artifact: $name."
        }
    }
}

$release = Get-MatchingRelease
if ($null -eq $release) {
    $createArgs = @('release', 'create', $tag, '--repo', $repository, '--verify-tag', '--title', $tag)
    # Use the version's changelog entry for direct releases without a pull request.
    $changelog = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../CHANGELOG.md') -Raw
    $pattern = '(?ms)^## \[' + [regex]::Escape($Version) + '\]\r?\n(.+?)(?=^## |\z)'
    $entry = [regex]::Match($changelog, $pattern)
    if ($entry.Success) {
        $notes = $entry.Groups[1].Value.Trim().Replace('](docs/', "](https://github.com/$repository/blob/$tag/docs/")
        $createArgs += @('--notes', $notes)
    } else {
        $createArgs += '--generate-notes'
    }
    if ($prerelease) { $createArgs += '--prerelease' }
    $createArgs += $assets.Path
    & gh @createArgs
    if ($LASTEXITCODE -ne 0) { throw "Could not create GitHub Release $tag with its verified assets." }
} else {
    $missing = @(Get-MissingAssets $release)
    if ($missing.Count -gt 0) {
        if ($release.immutable -eq $true) { throw "The immutable $tag release is missing verified assets." }
        & gh release upload $tag @missing --repo $repository
        if ($LASTEXITCODE -ne 0) { throw "Could not attach the verified assets to $tag." }
    }
}

$release = Get-MatchingRelease
if ($null -eq $release -or @(Get-MissingAssets $release).Count -ne 0) {
    throw "The GitHub Release for $tag is missing verified assets."
}
Write-Host "Verified $tag assets at $($release.html_url)"
