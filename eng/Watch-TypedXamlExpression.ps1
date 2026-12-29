#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Project,
    [Parameter(Mandatory)][string]$Session,
    [switch]$Apply
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![IO.Path]::IsPathFullyQualified($Session)) {
    throw 'Use Windows and an absolute session folder outside the project.'
}
$projectPath = (Resolve-Path -LiteralPath $Project).ProviderPath
$projectFolder = [IO.Path]::GetDirectoryName($projectPath)
$Session = [IO.Path]::GetFullPath($Session).TrimEnd('\','/')
if (!$projectPath.EndsWith('.csproj', [StringComparison]::OrdinalIgnoreCase) -or
    ($Session + '\').StartsWith($projectFolder + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Select a C# WPF project and a separate session folder.'
}
if ($env:CustomBeforeMicrosoftCommonTargets) { throw 'This project already supplies a custom MSBuild import.' }
$manifest = Join-Path $Session 'session.json'
$active = Join-Path $Session 'watching.lock'
# dotnet watch monitors the directory of each external source. Keep all
# candidate build outputs outside that directory.
$sourceFile = Join-Path $Session 'managed/Expressions.cs'
$inputFile = Join-Path $Session 'inputs.txt'
if ($Apply) {
    if (!(Test-Path -LiteralPath $active)) { throw 'The watch session is not running.' }
    $original = Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json
    if (![string]::Equals($original.Project, $projectPath, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'This session targets another project.'
    }
    if (![string]::Equals($original.ProjectHash, (Get-FileHash -LiteralPath $projectPath).Hash, [StringComparison]::Ordinal)) {
        throw 'Rebuild required. The project file changed.'
    }
} elseif (Test-Path -LiteralPath $Session) {
    throw 'Start in a fresh session folder. Use -Apply to update a running session.'
} else {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($sourceFile))
}

function Get-ExpressionSnapshot {
    # Build into a different tree. The running application and its generated,
    # content-addressed files must remain untouched on a failed candidate.
    [IO.File]::WriteAllText($inputFile, '')
    $env:TypedXamlWatchLive = 'false'
    $env:ArtifactsPath = Join-Path $Session 'capture'
    & dotnet build $projectPath -c Debug --nologo --disable-build-servers -v:q --artifacts-path $env:ArtifactsPath "-p:CustomBeforeMicrosoftCommonTargets=$env:CustomBeforeMicrosoftCommonTargets" |
        ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE) { throw 'The candidate did not compile. The running evaluator was left intact.' }

    $methods = [Text.StringBuilder]::new()
    [void]$methods.AppendLine('#nullable disable')
    $contracts = [Collections.Generic.List[string]]::new()
    $block = [regex]'(?ms)^#if !TYPED_XAML_EXTERNAL_EXPRESSIONS\r?\n(?<members>.*?)^#endif\s*\z'
    $capture = $env:ArtifactsPath + '\'
    $inputs = Get-Content -LiteralPath $inputFile | Sort-Object { [IO.Path]::GetFileName($_) }
    foreach ($path in $inputs) {
        $hash = (Get-FileHash -LiteralPath $path).Hash
        if ($path.EndsWith('.native-bindings.g.cs', [StringComparison]::Ordinal)) {
            $text = [IO.File]::ReadAllText($path)
            $match = $block.Match($text)
            if ($match.Success) {
                [void]$methods.Append($match.Groups['members'].Value)
                $text = $text.Remove($match.Index, $match.Length)
                $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($text)))
            }
        }
        # Compare all prepared XAML and remaining generated C#, including the
        # source types, ordered reads, observer paths, options and binding IDs.
        # Content-addressed output directories can change on a supported edit.
        # Ordinary XAML paths determine resource URIs, even for identical bytes.
        $identity = if ($path.StartsWith($capture, [StringComparison]::OrdinalIgnoreCase)) {
            [IO.Path]::GetFileName($path)
        } else {
            [IO.Path]::GetRelativePath($projectFolder, $path)
        }
        $contracts.Add($identity + '/' + $hash)
    }
    if (!$methods.ToString().Contains('__TypedXamlEvaluate_')) {
        throw 'Rebuild required. No eligible Debug expressions. See docs/ExpressionHotReload.md.'
    }
    [pscustomobject]@{ Contract = $contracts -join '|'; Source = $methods.ToString() }
}

$settings = @{
    CustomBeforeMicrosoftCommonTargets = Join-Path $PSScriptRoot 'ExpressionHotReload/Watch.targets'
    TypedXamlWatchProject = $projectPath
    TypedXamlWatchRoot = $Session
    TypedXamlWatchLive = 'false'
    ArtifactsPath = Join-Path $Session 'capture'
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER = '1'
}
$previous = @{}
Push-Location -LiteralPath $projectFolder
try {
    foreach ($name in $settings.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
    }
    $lock = [IO.File]::Open((Join-Path $Session 'apply.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
    try {
        $candidate = Get-ExpressionSnapshot
        if ($Apply) {
            if (!(Test-Path -LiteralPath $active)) { throw 'The watch session has closed.' }
            if (![string]::Equals($candidate.Contract, $original.Contract, [StringComparison]::Ordinal)) {
                throw 'Rebuild required. A binding input, option or other generated output changed. The live source was not replaced.'
            }
            # Culture-aware equality can discard characters such as zero-width
            # spaces inside a literal. Compare C# and contract text ordinally.
            if ([string]::Equals([IO.File]::ReadAllText($sourceFile), $candidate.Source, [StringComparison]::Ordinal)) {
                Write-Host 'No expression changes.'
                return
            }
        } else {
            @{ Project = $projectPath; ProjectHash = (Get-FileHash -LiteralPath $projectPath).Hash; Contract = $candidate.Contract } | ConvertTo-Json |
                Set-Content -LiteralPath $manifest
        }
        $stage = Join-Path $Session 'Expressions.tmp'
        [IO.File]::WriteAllText($stage, $candidate.Source)
        [IO.File]::Move($stage, $sourceFile, $true)
    } finally { $lock.Dispose() }

    if ($Apply) {
        Write-Host 'Expression update submitted. Check the dotnet watch terminal for the result.'
    } else {
        $env:TypedXamlWatchLive = 'true'
        $env:ArtifactsPath = Join-Path $Session 'live'
        $lease = [IO.FileStream]::new($active, 'CreateNew', 'Write', 'Read', 1, 'DeleteOnClose')
        try {
            & dotnet watch --non-interactive --project $projectPath run --no-launch-profile
            if ($LASTEXITCODE) { throw 'dotnet watch failed.' }
        } finally { $lease.Dispose() }
    }
} finally {
    foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
    Pop-Location
}
