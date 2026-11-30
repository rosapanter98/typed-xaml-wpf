#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputRoot,
    [string]$SourceRepository = (Split-Path -Parent $PSScriptRoot),
    [string]$CoreRepository
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

# Only committed source is copied. All Git transport stays local; shallow history is retained.
if (-not [IO.Path]::IsPathFullyQualified($OutputRoot)) { throw 'OutputRoot must be an absolute path.' }
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
if (Test-Path -LiteralPath $OutputRoot) { throw 'Use a fresh OutputRoot; existing directories are never overwritten.' }
$SourceRepository = (Resolve-Path -LiteralPath $SourceRepository).ProviderPath
if (-not $CoreRepository) { $CoreRepository = Join-Path $SourceRepository 'external/XamlToCSharpGenerator' }
$CoreRepository = (Resolve-Path -LiteralPath $CoreRepository).ProviderPath
$comparison = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
foreach ($source in @($SourceRepository, $CoreRepository)) {
    $prefix = [IO.Path]::TrimEndingDirectorySeparator($source) + [IO.Path]::DirectorySeparatorChar
    if ($OutputRoot.Equals($source, $comparison) -or $OutputRoot.StartsWith($prefix, $comparison)) {
        throw 'OutputRoot must be outside both source repositories.'
    }
}
foreach ($name in @('GIT_DIR','GIT_WORK_TREE','GIT_COMMON_DIR','GIT_INDEX_FILE','GIT_OBJECT_DIRECTORY','GIT_ALTERNATE_OBJECT_DIRECTORIES','GIT_SHALLOW_FILE')) {
    if ([Environment]::GetEnvironmentVariable($name, 'Process')) { throw "Unset $name before creating an independent checkout." }
}
$git = (Get-Command git -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
New-Item -ItemType Directory -Path $OutputRoot | Out-Null
$logs = Join-Path $OutputRoot 'logs'
$mirrors = Join-Path $OutputRoot 'mirrors'
New-Item -ItemType Directory -Path $logs,$mirrors | Out-Null
$checkout = Join-Path $OutputRoot 'wxsg'
$parentMirror = Join-Path $mirrors 'wxsg.git'
$coreMirror = Join-Path $mirrors 'Core.git'
$steps = [Collections.Generic.List[object]]::new()
$result = [ordered]@{
    Passed = $false; CheckoutPath = $checkout; ParentCommit = $null; CoreCommit = $null
    SourceRepository = $SourceRepository; CoreRepository = $CoreRepository
    ParentMirror = $parentMirror; CoreMirror = $coreMirror
    MetadataInitialized = $false; Published = $false
}

function Run-Git([string]$Step, [string[]]$Arguments) {
    Write-Host $Step
    $stdout = Join-Path $logs ($Step + '.stdout.log')
    $stderr = Join-Path $logs ($Step + '.stderr.log')
    # Restrict every command and its subcommands to local file transport.
    & $git --no-optional-locks -c protocol.allow=never -c protocol.file.allow=always -c clone.rejectShallow=false -c gc.auto=0 -c maintenance.auto=false -c core.fsmonitor=false @Arguments 1> $stdout 2> $stderr
    $code = $LASTEXITCODE
    $steps.Add([pscustomobject]@{ Step=$Step; Arguments=$Arguments; ExitCode=$code; Stdout=$stdout; Stderr=$stderr })
    if ($code -ne 0) { throw "$Step failed with exit code $code. See $stderr" }
    return @(Get-Content -LiteralPath $stdout)
}
function Git-Text([string]$Step, [string[]]$Arguments) {
    return ((Run-Git $Step $Arguments) -join [Environment]::NewLine).Trim()
}
function Assert-Clean([string]$Step, [string]$Repository) {
    $bare = Git-Text ($Step + '-bare') @('-C', $Repository, 'rev-parse', '--is-bare-repository')
    if ($bare -eq 'false') {
        $status = Git-Text ($Step + '-status') @('-C', $Repository, 'status', '--porcelain', '--untracked-files=normal')
        if ($status) { throw "$Step is dirty; commit the intended source first. See the status log." }
    }
}
function Repository-State([string]$Step, [string]$Repository) {
    $gitDirectory = Git-Text ($Step + '-gitdir') @('-C', $Repository, 'rev-parse', '--absolute-git-dir')
    if (Test-Path -LiteralPath (Join-Path $gitDirectory 'objects/info/alternates')) {
        throw "$Step uses alternate objects instead of an independent object store."
    }
    $shallow = Git-Text ($Step + '-shallow') @('-C', $Repository, 'rev-parse', '--is-shallow-repository')
    $boundaries = Join-Path $gitDirectory 'shallow'
    [void](Run-Git ($Step + '-fsck') @('-C', $Repository, 'fsck', '--full'))
    return [pscustomobject]@{
        Path=$Repository; GitDirectory=$gitDirectory; AlternatesAbsent=$true
        Shallow=($shallow -eq 'true')
        ShallowBoundaries=if (Test-Path -LiteralPath $boundaries) { @(Get-Content -LiteralPath $boundaries) } else { @() }
    }
}

try {
    Assert-Clean 'source-parent' $SourceRepository
    Assert-Clean 'source-core' $CoreRepository
    $parentCommit = Git-Text 'source-parent-head' @('-C', $SourceRepository, 'rev-parse', 'HEAD')
    $coreSourceHead = Git-Text 'source-core-head' @('-C', $CoreRepository, 'rev-parse', 'HEAD')
    $coreEntry = Git-Text 'source-core-gitlink' @('-C', $SourceRepository, 'ls-tree', $parentCommit, '--', 'external/XamlToCSharpGenerator')
    if ($coreEntry -notmatch '^160000 commit ([0-9a-f]+)\texternal/XamlToCSharpGenerator$') {
        throw 'The source commit must contain the external/XamlToCSharpGenerator gitlink.'
    }
    $coreCommit = $Matches[1]
    $result.ParentCommit = $parentCommit
    $result.CoreCommit = $coreCommit
    $result.CoreSourceHead = $coreSourceHead
    [void](Run-Git 'source-core-has-pin' @('-C', $CoreRepository, 'cat-file', '-e', ($coreCommit + '^{commit}')))
    $gitmodules = Git-Text 'source-gitmodules' @('-C', $SourceRepository, 'rev-parse', ($parentCommit + ':.gitmodules'))

    [void](Run-Git 'mirror-parent' @('clone', '--mirror', '--no-local', '--no-reject-shallow', $SourceRepository, $parentMirror))
    [void](Run-Git 'mirror-core' @('clone', '--mirror', '--no-local', '--no-reject-shallow', $CoreRepository, $coreMirror))
    # Remove only source-path configuration; remote removal could prune mirrored refs.
    [void](Run-Git 'detach-parent-mirror-origin' @('-C', $parentMirror, 'config', '--local', '--remove-section', 'remote.origin'))
    [void](Run-Git 'detach-core-mirror-origin' @('-C', $coreMirror, 'config', '--local', '--remove-section', 'remote.origin'))
    $mirrorParentHead = Git-Text 'mirror-parent-head' @('-C', $parentMirror, 'rev-parse', 'HEAD')
    $mirrorCoreHead = Git-Text 'mirror-core-head' @('-C', $coreMirror, 'rev-parse', 'HEAD')
    if ($mirrorParentHead -cne $parentCommit -or $mirrorCoreHead -cne $coreSourceHead) {
        throw 'A source HEAD changed while its mirror was being created.'
    }

    [void](Run-Git 'clone-parent' @('clone', '--no-local', '--no-reject-shallow', $parentMirror, $checkout))
    $checkoutHead = Git-Text 'checkout-parent-head' @('-C', $checkout, 'rev-parse', 'HEAD')
    if ($checkoutHead -cne $parentCommit) { throw 'The checkout does not match the committed parent source.' }
    $coreMirrorUri = [Uri]::new([IO.Path]::GetFullPath($coreMirror)).AbsoluteUri
    [void](Run-Git 'configure-local-core' @('-C', $checkout, 'config', '--local', 'submodule.external/XamlToCSharpGenerator.url', $coreMirrorUri))
    [void](Run-Git 'checkout-core' @('-C', $checkout, 'submodule', 'update', '--init', '--checkout', '--', 'external/XamlToCSharpGenerator'))
    $coreCheckout = Join-Path $checkout 'external/XamlToCSharpGenerator'
    $checkoutCoreHead = Git-Text 'checkout-core-head' @('-C', $coreCheckout, 'rev-parse', 'HEAD')
    if ($checkoutCoreHead -cne $coreCommit) { throw 'The Core checkout does not match the parent gitlink.' }
    $checkoutGitmodules = Git-Text 'checkout-gitmodules' @('-C', $checkout, 'hash-object', '--path=.gitmodules', '.gitmodules')
    if ($checkoutGitmodules -cne $gitmodules) { throw '.gitmodules changed during local bootstrap.' }
    [void](Run-Git 'gitmodules-diff' @('-C', $checkout, 'diff', '--exit-code', 'HEAD', '--', '.gitmodules'))
    Assert-Clean 'checkout-parent' $checkout
    Assert-Clean 'checkout-core' $coreCheckout

    $parentState = Repository-State 'objects-parent' $checkout
    $coreState = Repository-State 'objects-core' $coreCheckout
    $parentMirrorState = Repository-State 'objects-parent-mirror' $parentMirror
    $coreMirrorState = Repository-State 'objects-core-mirror' $coreMirror
    if ((Test-Path -LiteralPath (Join-Path $checkout 'external/metadata/.git')) -or
        (Test-Path -LiteralPath (Join-Path $parentState.GitDirectory 'modules/external/metadata'))) {
        throw 'The legacy metadata submodule must remain uninitialized.'
    }
    $finalParentHead = Git-Text 'source-parent-final-head' @('-C', $SourceRepository, 'rev-parse', 'HEAD')
    $finalCoreHead = Git-Text 'source-core-final-head' @('-C', $CoreRepository, 'rev-parse', 'HEAD')
    if ($finalParentHead -cne $parentCommit -or $finalCoreHead -cne $coreSourceHead) {
        throw 'A source HEAD changed during bootstrap; use a stable committed source.'
    }
    $result.Passed = $true
    $result.GitmodulesUnchanged = $true
    $result.LocalTransportOnly = $true
    $result.Repositories = @($parentState, $coreState, $parentMirrorState, $coreMirrorState)
} catch {
    $result.Failure = $_.Exception.Message
    throw
} finally {
    $result.Steps = $steps.ToArray()
    $result | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json') -Encoding utf8
}
Get-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
