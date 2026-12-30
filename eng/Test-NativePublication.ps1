#requires -Version 7.0
# Use the publication protocol emitted by the verified consumer. The legacy
# mutable-manifest reproducer below expects package91 to fail retention.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Native WPF verification requires Windows.' }
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
foreach ($path in @($VerificationRoot, $OutputRoot)) {
    if (-not [IO.Path]::IsPathFullyQualified($path)) { throw 'Both roots must be absolute paths.' }
}
$VerificationRoot = (Resolve-Path -LiteralPath $VerificationRoot).Path
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot).TrimEnd('\','/')
if (Test-Path -LiteralPath $OutputRoot) { throw 'Use a fresh OutputRoot; previous outputs are never overwritten.' }
if ($OutputRoot.StartsWith($VerificationRoot.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'OutputRoot must be separate from the verified run.'
}
$fixture = Join-Path $repo 'tests/NativePackageSmoke'
$names = @('NativePackageSmoke.csproj', 'NativeView.xaml', 'NativeView.xaml.cs', 'Program.cs',
    'Resources.xaml', 'SelectedView.xaml', 'SelectedView.xaml.cs', 'SmokeModel.cs', 'ColumnReadProbe.cs', 'DataTriggerReadProbe.cs')
$verified = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if ($verified.Passed -ne $true -or $verified.Published -ne $false -or $verified.SmokeResult -ne 'Native package smoke: 12 checks passed.') {
    throw 'VerificationRoot must contain a successful eng/Test-Native.ps1 result.'
}
$version = [string]$verified.PackageVersion
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
$packageId = Get-WxsgVerifiedPackageId $verified
if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid verified package version.' }
$archive = [IO.Path]::GetFullPath([string]$verified.PackagePath)
$packages = [IO.Path]::GetFullPath([string]$verified.IsolatedPackages)
$config = Join-Path $VerificationRoot 'Consumer.NuGet.Config'
$feed = Join-Path $VerificationRoot 'feed'
foreach ($path in @($archive, $packages, $config, $feed)) {
    if (-not $path.StartsWith($VerificationRoot.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
        -not (Test-Path -LiteralPath $path)) { throw 'Verified package, cache and config must belong to VerificationRoot.' }
}
$packageHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
if ($packageHash -cne [string]$verified.PackageSHA256) { throw 'The verified package archive hash changed.' }
$cachedArchive = Join-Path $packages "$packageId/$($version.ToLowerInvariant())/$packageId.$($version.ToLowerInvariant()).nupkg"
if (-not (Test-Path -LiteralPath $cachedArchive) -or
    (Get-FileHash -LiteralPath $cachedArchive -Algorithm SHA256).Hash -cne $packageHash) {
    throw 'The verified cache must already contain the exact package; no download fallback is allowed.'
}
# Locking outputs.xml cannot exercise an immutable v2 commit. Use the same
# blocked commit, locked object, retry and coherent-context checks as CI.
$smokeRoot = Join-Path $VerificationRoot 'smoke/obj/NativePackageSmoke/release/wxsg'
if (Test-Path -LiteralPath $smokeRoot -PathType Container) {
    . (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')
    if ((Read-WxsgPublication $smokeRoot).Version -eq 2) {
        & (Join-Path $PSScriptRoot 'Test-NativeAtomicPublication.ps1') -VerificationRoot $VerificationRoot -OutputRoot $OutputRoot
        return
    }
}
New-Item -ItemType Directory -Path $OutputRoot | Out-Null
$source = Join-Path $OutputRoot 'source'
$artifacts = Join-Path $OutputRoot 'artifacts'
New-Item -ItemType Directory -Path $source | Out-Null
$result = [ordered]@{ Passed = $false; VerificationRoot = $VerificationRoot; PackageVersion = $version
    PackagePath = $archive; PackageSHA256 = $packageHash; OfflineFeed = $feed; ReusedPackages = $packages
    SourceRoot = $source; Phases = @(); Failure = $null; Published = $false }

function Read-Xml([string]$Path) {
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $reader = [Xml.XmlReader]::Create($Path, $settings)
    try { $document = [Xml.XmlDocument]::new(); $document.XmlResolver = $null; $document.Load($reader); return ,$document }
    finally { $reader.Dispose() }
}
function Snapshot-Files([string[]]$Paths, [string]$RelativeTo) {
    @($Paths | Sort-Object -Unique | ForEach-Object {
        $item = Get-Item -LiteralPath $_
        [pscustomobject]@{ Path = [IO.Path]::GetRelativePath($RelativeTo, $item.FullName)
            SHA256 = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
            Length = $item.Length; UtcTicks = $item.LastWriteTimeUtc.Ticks }
    })
}
function Assert-Same($Before, $After, [string]$Message) {
    if (($Before | ConvertTo-Json -Depth 8 -Compress) -cne ($After | ConvertTo-Json -Depth 8 -Compress)) { throw $Message }
}
function Native-Snapshot([string[]]$ExpectedPages) {
    $manifests = @(Get-ChildItem -LiteralPath (Join-Path $artifacts 'obj/NativePackageSmoke') -Filter outputs.xml -Recurse -File |
        Where-Object { $_.Directory.Name -eq 'native' -and $_.Directory.Parent.Name -eq 'wxsg' })
    if ($manifests.Count -ne 1) { throw 'Expected one native publication manifest.' }
    $manifest = $manifests[0].FullName
    $native = $manifests[0].Directory.FullName
    $xml = Read-Xml $manifest
    if ($xml.DocumentElement.Name -cne 'NativeOutputs') { throw 'Invalid native publication manifest.' }
    $pages = @($xml.SelectNodes('/NativeOutputs/Page'))
    $sources = @($xml.SelectNodes('/NativeOutputs/Source'))
    $factories = @($xml.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]"))
    $files = @($xml.SelectNodes('/NativeOutputs/File') | ForEach-Object { $_.GetAttribute('Path') } | Sort-Object -Unique)
    if ($pages.Count -ne $ExpectedPages.Count -or $factories.Count -ne 1) { throw 'Unexpected selected pages or missing binding factory.' }
    foreach ($name in $ExpectedPages) {
        $matches = @($pages | Where-Object { $_.GetAttribute('OriginalPath') -ieq (Join-Path $source $name) })
        $namespaceOnly = if ($name -eq 'SelectedView.xaml') { 'false' } else { 'true' }
        if ($matches.Count -ne 1 -or $matches[0].GetAttribute('TargetPath') -cne $name -or
            $matches[0].GetAttribute('PhysicalTargetPath') -cne $name -or
            $matches[0].GetAttribute('SourceItemGroup') -cne 'Page' -or
            $matches[0].GetAttribute('NamespaceOnly') -cne $namespaceOnly) { throw 'Native page ownership changed.' }
    }
    $declared = @(@($pages | ForEach-Object { $_.GetAttribute('Path') }) +
        @($sources | ForEach-Object { $_.GetAttribute('Path') }) + @($manifest) | Sort-Object -Unique)
    Assert-Same $declared $files 'Native File entries do not match Page/Source ownership.'
    foreach ($path in $files) {
        if (-not [IO.Path]::IsPathFullyQualified($path) -or
            -not $path.StartsWith($native + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
            -not (Test-Path -LiteralPath $path -PathType Leaf)) { throw 'Native output escaped its publication directory or is missing.' }
    }
    $statePath = Join-Path $native 'preparation.state.xml'
    $state = Read-Xml $statePath
    if ($state.DocumentElement.Name -cne 'NativePreparationState' -or
        $state.DocumentElement.GetAttribute('InputSignature') -notmatch '^[0-9A-F]{64}$') { throw 'Invalid native preparation state.' }
    $stateFiles = @($state.SelectNodes('/NativePreparationState/File'))
    Assert-Same $files @($stateFiles | ForEach-Object { $_.GetAttribute('Path') } | Sort-Object -Unique) 'State file ownership does not match publication.'
    foreach ($entry in $stateFiles) {
        $item = Get-Item -LiteralPath $entry.GetAttribute('Path')
        if ($entry.GetAttribute('Signature') -cne "$($item.Length)|$($item.LastWriteTimeUtc.Ticks)") { throw 'State signature does not match its output.' }
    }
    $owned = @($files + @($statePath) | Sort-Object -Unique)
    Assert-Same $owned @(Get-ChildItem -LiteralPath $native -Recurse -File | ForEach-Object FullName | Sort-Object -Unique) 'Unexpected unowned native output.'
    $list = Join-Path (Split-Path (Split-Path $native)) 'NativePackageSmoke.csproj.FileListAbsolute.txt'
    $writes = @([IO.File]::ReadAllLines($list) | Where-Object { $_.StartsWith($native + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) } | Sort-Object -Unique)
    Assert-Same $owned $writes 'SDK FileWrites does not match native publication.'
    [pscustomobject]@{ Root = $native; Manifest = $manifest; InputSignature = $state.DocumentElement.GetAttribute('InputSignature')
        Files = @(Snapshot-Files $owned $native)
        Factories = @($factories | ForEach-Object { [IO.Path]::GetRelativePath($native, $_.GetAttribute('Path')) }) }
}
function Invoke-Build([string]$Name, [bool]$Restore = $false) {
    Write-Host $Name
    $log = Join-Path $OutputRoot ($Name + '.log')
    $arguments = @('build', $project, '-c', 'Release', '-f', 'net10.0-windows', '--artifacts-path', $artifacts,
        "-p:WxsgPackageVersion=$version","-p:WxsgPackageId=$packageId", "-p:RestorePackagesPath=$packages", "-p:RestoreConfigFile=$config",
        "-p:RestoreSources=$feed", '-p:RestoreFallbackFolders=', '-p:RestoreAdditionalProjectFallbackFolders=',
        '-p:RestoreAdditionalProjectSources=', '-p:NuGetAudit=false', '--verbosity', 'diagnostic')
    if (-not $Restore) { $arguments += '--no-restore' }
    & dotnet @arguments *> $log
    [pscustomobject]@{ ExitCode = $LASTEXITCODE; Log = $log }
}
function Build-Success([string]$Name, [string[]]$Pages, [bool]$Restore = $false, [bool]$Reuse = $false) {
    $build = Invoke-Build $Name $Restore
    if ($build.ExitCode -ne 0) { throw "$Name failed with exit code $($build.ExitCode); see $($build.Log)." }
    $phase = [pscustomobject]@{ Name = $Name; BuildExitCode = $build.ExitCode; Log = $build.Log
        Sources = @(Snapshot-Files @(Get-ChildItem -LiteralPath $source -Recurse -File | ForEach-Object FullName) $source)
        Native = Native-Snapshot $Pages; SmokeChecks = 0; PreparationReused = $Reuse }
    $result.Phases += $phase
    $smokeLog = Join-Path $OutputRoot ($Name + '-smoke.log')
    & dotnet (Join-Path $artifacts 'bin/NativePackageSmoke/release/NativePackageSmoke.dll') *> $smokeLog
    if ($LASTEXITCODE -ne 0 -or ([IO.File]::ReadAllText($smokeLog)).Trim() -cne 'Native package smoke: 12 checks passed.') { throw "Unexpected smoke result; see $smokeLog." }
    $phase.SmokeChecks = 12
    $message = if ($Reuse) { "WXSG native preparation is unchanged; reused $($Pages.Count) prepared pages." } else { "WXSG native preparation completed for $($Pages.Count) pages." }
    if (-not ([IO.File]::ReadAllText($build.Log)).Contains($message)) { throw 'Unexpected native preparation reuse result.' }
    return $phase
}
function Publication-Deltas($Before, $After) {
    foreach ($file in $Before) {
        $current = @($After | Where-Object Path -eq $file.Path)
        if ($current.Count -eq 0) { [pscustomobject]@{ Change = 'Missing'; Path = $file.Path; Before = $file; After = $null } }
        elseif ($file.SHA256 -cne $current[0].SHA256 -or $file.Length -ne $current[0].Length -or $file.UtcTicks -ne $current[0].UtcTicks) {
            [pscustomobject]@{ Change = 'Changed'; Path = $file.Path; Before = $file; After = $current[0] }
        }
    }
    foreach ($file in $After) {
        if (-not @($Before | Where-Object Path -eq $file.Path).Count) { [pscustomobject]@{ Change = 'Added'; Path = $file.Path; Before = $null; After = $file } }
    }
}
function Save-Receipt { $result | ConvertTo-Json -Depth 14 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json') }
$environmentNames = @('TEMP','TMP','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH','NUGET_SCRATCH',
    'DOTNET_CLI_HOME','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','DOTNET_SKIP_FIRST_TIME_EXPERIENCE','DOTNET_CLI_TELEMETRY_OPTOUT')
$previous = @{}
foreach ($name in $environmentNames) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
Push-Location $repo
try {
    foreach ($name in $names) { Copy-Item -LiteralPath (Join-Path $fixture $name) -Destination (Join-Path $source $name) }
    $originals = @(Snapshot-Files @($names | ForEach-Object { Join-Path $fixture $_ }) $fixture)
    Assert-Same @($originals | Select-Object Path,SHA256,Length) @(Snapshot-Files @($names | ForEach-Object { Join-Path $source $_ }) $source | Select-Object Path,SHA256,Length) 'Fixture copy is not byte-identical.'
    $result.OriginalFixture = $originals
    $protected = @(Snapshot-Files @((Join-Path $VerificationRoot 'result.json'), $archive, $cachedArchive, $config) $VerificationRoot)
    $result.ProtectedInputs = $protected
    $env:TEMP = Join-Path $OutputRoot 'tmp'
    $env:TMP = $env:TEMP
    $env:NUGET_PACKAGES = $packages
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $OutputRoot 'http-cache'
    $env:NUGET_PLUGINS_CACHE_PATH = Join-Path $OutputRoot 'plugin-cache'
    $env:NUGET_SCRATCH = Join-Path $OutputRoot 'nuget-scratch'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:DOTNET_CLI_HOME = Join-Path $OutputRoot 'cli-home'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    New-Item -ItemType Directory -Path $env:TEMP,$env:NUGET_HTTP_CACHE_PATH,$env:NUGET_PLUGINS_CACHE_PATH,$env:NUGET_SCRATCH,$env:DOTNET_CLI_HOME | Out-Null
    $project = Join-Path $source 'NativePackageSmoke.csproj'
    $selected = Join-Path $source 'SelectedView.xaml'; $original = [IO.File]::ReadAllText($selected)
    $baseline = Build-Success '01-baseline' @('SelectedView.xaml','Resources.xaml') -Restore $true
    $assets = Get-Content -LiteralPath (Join-Path $artifacts 'obj/NativePackageSmoke/project.assets.json') -Raw | ConvertFrom-Json
    if ($assets.libraries.PSObject.Properties.Name -notcontains "$packageId/$version" -or
        @($assets.packageFolders.PSObject.Properties.Name).Count -ne 1 -or
        [IO.Path]::GetFullPath(@($assets.packageFolders.PSObject.Properties.Name)[0]).TrimEnd('\','/') -ine $packages.TrimEnd('\','/')) { throw 'Unexpected package version or fallback cache.' }
    if ([regex]::Matches($original, [regex]::Escape('Count > 0')).Count -ne 1) { throw 'Expected one smoke expression to edit.' }
    [IO.File]::WriteAllText($selected, $original.Replace('Count > 0', 'Count >=1'), [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText((Join-Path $source 'Extra.xaml'), '<ResourceDictionary><SolidColorBrush x:Key="PublicationAccent" Color="#FF8844CC" /></ResourceDictionary>', [Text.UTF8Encoding]::new($false))
    $xml = Read-Xml $project; $page = $xml.CreateElement('Page')
    $page.SetAttribute('Include','Extra.xaml'); $page.SetAttribute('TypedXamlCompile','true')
    [void]$xml.SelectSingleNode('/Project/ItemGroup[Page]').AppendChild($page); $xml.Save($project)

    # Read sharing permits snapshots but denies compiler writes/replacement/deletion.
    $lock = [IO.File]::Open($baseline.Native.Manifest, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        $build = Invoke-Build '02-locked-publication'
        $after = @(Snapshot-Files @(Get-ChildItem -LiteralPath $baseline.Native.Root -Recurse -File | ForEach-Object FullName) $baseline.Native.Root)
        $deltas = @(Publication-Deltas $baseline.Native.Files $after)
        $errors = @([regex]::Matches([IO.File]::ReadAllText($build.Log), '(?m)^.*:\s+error\s+(?:TX|WXSG)0306:\s+(?<message>[^\r\n]+)') |
            Where-Object { $_.Groups['message'].Value.IndexOf($baseline.Native.Manifest, [StringComparison]::OrdinalIgnoreCase) -ge 0 } |
            ForEach-Object { $_.Value.Trim() } | Sort-Object -Unique)
        $phase = [pscustomobject]@{ Name = '02-locked-publication'; BuildExitCode = $build.ExitCode; Log = $build.Log
            Lock = [pscustomobject]@{ Path = $baseline.Native.Manifest; Access = 'Read'; Share = 'Read'; HeldDuringBuild = $true }
            Sources = @(Snapshot-Files @(Get-ChildItem -LiteralPath $source -Recurse -File | ForEach-Object FullName) $source)
            Before = $baseline.Native.Files; After = $after; Deltas = $deltas; LockDiagnostics = $errors
            RetentionPassed = ($deltas.Count -eq 0); SmokeChecks = 0 }
        $result.Phases += $phase
        Save-Receipt
        if ($build.ExitCode -eq 0) { throw 'A changed publication unexpectedly succeeded while outputs.xml denied writes.' }
        if ($errors.Count -eq 0) { throw 'The failed build did not report the locked outputs.xml as a native host I/O failure.' }
        if (-not $phase.RetentionPassed) { throw 'I/O publication failure changed last-good native files/state or added files; inspect locked phase Deltas.' }
    } finally { $lock.Dispose() }

    $unlocked = Build-Success '03-unlocked-publication' @('SelectedView.xaml','Resources.xaml','Extra.xaml')
    $beforeManifest = @($baseline.Native.Files | Where-Object Path -eq 'outputs.xml')[0]
    $afterManifest = @($unlocked.Native.Files | Where-Object Path -eq 'outputs.xml')[0]
    $changedFactories = @($unlocked.Native.Files | Where-Object {
        $candidate = $_; $previousFile = @($baseline.Native.Files | Where-Object Path -eq $candidate.Path)
        $candidate.Path -in $unlocked.Native.Factories -and $previousFile.Count -eq 1 -and $candidate.SHA256 -cne $previousFile[0].SHA256
    })
    if ($beforeManifest.SHA256 -ceq $afterManifest.SHA256 -or $changedFactories.Count -eq 0 -or
        $baseline.Native.InputSignature -ceq $unlocked.Native.InputSignature) { throw 'Valid edits did not change manifest, factory and preparation state.' }
    $unchanged = Build-Success '04-no-change' @('SelectedView.xaml','Resources.xaml','Extra.xaml') -Reuse $true
    Assert-Same $unlocked.Native $unchanged.Native 'No-change publication/state changed after I/O recovery.'
    $result.Passed = $true
} catch {
    $result.Failure = $_.Exception.Message
    throw
} finally {
    if ($originals) { $result.MaintainedFixtureUnchanged = (($originals | ConvertTo-Json -Depth 8 -Compress) -ceq (@(Snapshot-Files @($names | ForEach-Object { Join-Path $fixture $_ }) $fixture) | ConvertTo-Json -Depth 8 -Compress)) }
    if ($protected) { $result.ProtectedInputsUnchanged = (($protected | ConvertTo-Json -Depth 8 -Compress) -ceq (@(Snapshot-Files @((Join-Path $VerificationRoot 'result.json'), $archive, $cachedArchive, $config) $VerificationRoot) | ConvertTo-Json -Depth 8 -Compress)) }
    if ($result.MaintainedFixtureUnchanged -ne $true -or $result.ProtectedInputsUnchanged -ne $true) { $result.Passed = $false; if (-not $result.Failure) { $result.Failure = 'Original fixture or verified package/config inputs changed.' } }
    Save-Receipt
    Pop-Location
    foreach ($name in $environmentNames) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
}
if (-not $result.Passed) { throw $result.Failure }
Write-Host 'Native publication: 4 phases passed.'
