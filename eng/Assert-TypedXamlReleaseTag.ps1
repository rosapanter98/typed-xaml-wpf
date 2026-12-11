#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$')][string]$Version
)

$ErrorActionPreference = 'Stop'
$tag = "refs/tags/v$Version"
if ($env:GITHUB_REPOSITORY -cne 'rosapanter98/typed-xaml-wpf' -or
    $env:GITHUB_REF -cne $tag -or $env:GITHUB_SHA -cnotmatch '^[0-9a-f]{40}$') {
    throw 'Expected the exact release repository, tag, and commit for the verified package version.'
}

$peeledTag = "$tag^{}"
$PSNativeCommandUseErrorActionPreference = $false
$tagRefs = @(& git ls-remote --exit-code --tags https://github.com/rosapanter98/typed-xaml-wpf.git $tag $peeledTag)
if ($LASTEXITCODE -eq 2) { throw "Release tag $tag no longer exists." }
if ($LASTEXITCODE -ne 0) { throw "Could not look up release tag $tag." }

$refs = @{}
foreach ($line in $tagRefs) {
    $sha, $ref = $line -split "`t", 2
    if ($sha -cnotmatch '^[0-9a-f]{40}$' -or ($ref -cne $tag -and $ref -cne $peeledTag) -or $refs.ContainsKey($ref)) {
        throw "Unexpected Git response for release tag $tag."
    }
    $refs[$ref] = $sha
}
if (!$refs.ContainsKey($tag)) { throw "Release tag $tag no longer exists." }
$remoteCommit = $refs[$peeledTag] ?? $refs[$tag]
if ($remoteCommit -cne $env:GITHUB_SHA) {
    throw "Release tag $tag now resolves to $remoteCommit. Expected $env:GITHUB_SHA."
}
