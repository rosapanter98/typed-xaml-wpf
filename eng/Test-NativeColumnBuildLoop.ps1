#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Native WPF verification requires Windows.' }
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')
foreach ($path in @($VerificationRoot, $OutputRoot)) {
    if (-not [IO.Path]::IsPathFullyQualified($path)) { throw 'Both roots must be absolute paths.' }
}
$VerificationRoot = (Resolve-Path -LiteralPath $VerificationRoot).Path
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot).TrimEnd('\','/')
if (Test-Path -LiteralPath $OutputRoot) { throw 'Use a fresh OutputRoot; previous outputs are never overwritten.' }
if ($OutputRoot.StartsWith($VerificationRoot.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'OutputRoot must be separate from the verified run.'
}
$fixture = Join-Path $repo 'tests/NativeColumnBuildLoop'
$names = @('NativeColumnBuildLoop.csproj', 'ColumnView.xaml', 'ColumnView.xaml.cs', 'ObservableRow.cs', 'Program.cs')
$verified = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if ($verified.Passed -ne $true -or $verified.Published -ne $false -or $verified.SmokeResult -ne 'Native package smoke: 12 checks passed.' -or
    $verified.ColumnReadResult -ne 'Native column reads: 8 checks passed.' -or
    $verified.CompilerFolderPublish.Passed -ne $true) {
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
function Run-DotNet([string]$Name, [string[]]$Arguments, [bool]$ExpectSuccess = $true) {
    Write-Host $Name
    $log = Join-Path $OutputRoot ($Name + '.log')
    & dotnet @Arguments *> $log
    $code = $LASTEXITCODE
    if (($code -eq 0) -ne $ExpectSuccess) {
        Get-Content -LiteralPath $log -Tail 30 | Write-Host
        throw "$Name returned unexpected exit code $code. See $log"
    }
    [pscustomobject]@{ ExitCode = $code; Log = $log }
}
function Native-Snapshot {
    $folders = @(Get-ChildItem -LiteralPath (Join-Path $artifacts 'obj/NativeColumnBuildLoop') -Filter wxsg -Recurse -Directory |
        Where-Object { $_.Parent.Parent.Name -eq 'NativeColumnBuildLoop' })
    if ($folders.Count -ne 1) { throw 'Expected one current Native intermediate root.' }
    $publication = Read-WxsgPublication $folders[0].FullName
    $manifest = $publication.ManifestPath; $native = $publication.Root
    $snapshotRoot = if ($publication.Version -eq 2) { $publication.StorageRoot } else { $native }
    $privateRoots = @($native, (Join-Path $publication.StorageRoot 'native-content'))
    $xml = $publication.Document
    if ($xml.DocumentElement.Name -cne 'NativeOutputs') { throw 'Invalid native publication manifest.' }
    $pages = @($xml.SelectNodes('/NativeOutputs/Page')); $sources = @($xml.SelectNodes('/NativeOutputs/Source'))
    $factories = @($xml.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]"))
    $files = @($xml.SelectNodes('/NativeOutputs/File') | ForEach-Object { $_.GetAttribute('Path') } | Sort-Object -Unique)
    if ($pages.Count -ne 1 -or $factories.Count -gt 1) { throw 'Expected one selected column page and at most one binding factory.' }
    if ($factories.Count -eq 0 -and $sources.Count -ne 0) { throw 'A publication without a column factory must not retain binding support.' }
    foreach ($name in @('ColumnView.xaml')) {
        $matches = @($pages | Where-Object { $_.GetAttribute('OriginalPath') -ieq (Join-Path $source $name) })
        $namespaceOnly = if ($name -eq 'Resources.xaml') { 'true' } else { 'false' }
        if ($matches.Count -ne 1 -or $matches[0].GetAttribute('TargetPath') -cne $name -or
            $matches[0].GetAttribute('PhysicalTargetPath') -cne $name -or
            $matches[0].GetAttribute('SourceItemGroup') -cne 'Page' -or
            $matches[0].GetAttribute('NamespaceOnly') -cne $namespaceOnly) { throw 'Native page ownership changed.' }
    }
    $declared = @(@($pages | ForEach-Object { $_.GetAttribute('Path') }) + @($sources | ForEach-Object { $_.GetAttribute('Path') }))
    if ($publication.Version -eq 2) { $declared += @($publication.ContextPath,$publication.InputsPath) }
    else { $declared += $manifest }
    Assert-Same @($declared | Sort-Object -Unique) $files 'Native File entries do not match declared publication ownership.'
    $published = $files
    $dependencyRoot = if ($publication.Version -eq 2) { Join-Path $publication.StorageRoot 'native-content' } else { $native }
    foreach ($path in $published) {
        if (-not [IO.Path]::IsPathFullyQualified($path) -or
            -not $path.StartsWith($dependencyRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Publication dependency escaped its owned directory.' }
    }
    $statePath = $publication.StatePath; $state = $publication.StateDocument
    if ($state.DocumentElement.Name -cne 'NativePreparationState' -or
        $state.DocumentElement.GetAttribute('InputSignature') -notmatch '^[0-9A-F]{64}$') { throw 'Invalid native preparation state.' }
    $stateFiles = @($state.SelectNodes('/NativePreparationState/File'))
    Assert-Same $published @($stateFiles | ForEach-Object { $_.GetAttribute('Path') } | Sort-Object -Unique) 'State retains incorrect native ownership.'
    foreach ($entry in $stateFiles) {
        $item = Get-Item -LiteralPath $entry.GetAttribute('Path')
        if ($entry.GetAttribute('Signature') -cne "$($item.Length)|$($item.LastWriteTimeUtc.Ticks)") { throw 'State signature does not match its output.' }
    }
    $owned = @($publication.OwnedFiles | Sort-Object -Unique)
    $disk = @($privateRoots | Where-Object { Test-Path -LiteralPath $_ -PathType Container } |
        ForEach-Object { Get-ChildItem -LiteralPath $_ -Recurse -File } | ForEach-Object FullName | Sort-Object -Unique)
    $listPath = Join-Path (Split-Path $publication.StorageRoot) 'NativeColumnBuildLoop.csproj.FileListAbsolute.txt'
    $writes = @([IO.File]::ReadAllLines($listPath) | Where-Object {
        $path = $_
        @($privateRoots | Where-Object { $path.StartsWith($_ + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
    } | Sort-Object -Unique)
    Assert-Same $owned $disk 'Unexpected unowned native publication/content output.'
    Assert-Same $owned $writes 'SDK FileWrites does not match current publication/content ownership.'
    [pscustomobject]@{ Version = $publication.Version; StorageRoot = $snapshotRoot; InputSignature = $publication.InputSignature
        StatePath = $statePath; StateRelative = [IO.Path]::GetRelativePath($snapshotRoot, $statePath)
        Files = @(Snapshot-Files $owned $snapshotRoot); FileWrites = $writes
        PreparedPath = $pages[0].GetAttribute('Path'); PreparedSHA256 = (Get-FileHash -LiteralPath $pages[0].GetAttribute('Path') -Algorithm SHA256).Hash
        FactoryPaths = @($factories | ForEach-Object { $_.GetAttribute('Path') })
        Factories = @($factories | ForEach-Object { [IO.Path]::GetFileName($_.GetAttribute('Path')) }) }
}
function Build-Phase([string]$Name, [string]$Mode, [string]$Sort, [int]$FactoryCount,
    [bool]$ExpectSuccess = $true, [bool]$Restore = $false) {
    $arguments = @('build', $project, '-c', 'Release', '-f', 'net10.0-windows', '--artifacts-path', $artifacts,
        "-p:WxsgPackageVersion=$version","-p:WxsgPackageId=$packageId", "-p:RestorePackagesPath=$packages", "-p:RestoreConfigFile=$config",
        "-p:RestoreSources=$feed", '-p:RestoreFallbackFolders=', '-p:RestoreAdditionalProjectFallbackFolders=',
        '-p:RestoreAdditionalProjectSources=', '-p:NuGetAudit=false', '-nr:false', '-m:1', '--verbosity', 'diagnostic')
    if (-not $Restore) { $arguments += '--no-restore' }
    $build = Run-DotNet $Name $arguments $ExpectSuccess
    $phase = [ordered]@{ Name = $Name; BuildExitCode = $build.ExitCode; Log = $build.Log
        Sources = @(Snapshot-Files @($names | ForEach-Object { Join-Path $source $_ }) $source)
        Native = Native-Snapshot; RuntimeGroups = 0; Diagnostic = $null }
    if ($phase.Native.Factories.Count -ne $FactoryCount) { throw "Wrong factory count in $Name." }
    if ($ExpectSuccess) {
        $run = Run-DotNet ($Name + '-runtime') @((Join-Path $artifacts 'bin/NativeColumnBuildLoop/release/NativeColumnBuildLoop.dll'),
            '--mode', $Mode, '--sort', $Sort)
        if (([IO.File]::ReadAllText($run.Log)).Trim() -cne 'Native column loop runtime: 6 groups passed.') {
            throw 'Unexpected column runtime result.'
        }
        $phase.RuntimeGroups = 6
    }
    $result.Phases += [pscustomobject]$phase
    return $result.Phases[-1]
}
function Require-Diagnostic($Phase, [string]$Code, [int]$Line, [int]$Column) {
    $matches = [regex]::Matches([IO.File]::ReadAllText($Phase.Log), '(?m)^\s*(?<path>[^\r\n]+?)\((?<line>\d+),(?<column>\d+)\):\s+error\s+(?<code>[A-Z]+\d+):')
    $codePattern = '^' + (Get-TypedXamlDiagnosticCodePattern $Code) + '$'
    $found = @($matches | Where-Object {
        $_.Groups['code'].Value -cmatch $codePattern -and [int]$_.Groups['line'].Value -eq $Line -and
        [int]$_.Groups['column'].Value -eq $Column -and
        [IO.Path]::GetFullPath($_.Groups['path'].Value.Trim(), $source) -ieq $selected
    })
    if ($found.Count -eq 0) { throw "Missing $Code at original ColumnView.xaml($Line,$Column)." }
    $Phase.Diagnostic = [pscustomobject]@{ Code = $found[0].Groups['code'].Value; Path = $selected; Line = $Line; Column = $Column }
}
$environmentNames = @('TEMP','TMP','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH','NUGET_SCRATCH',
    'DOTNET_CLI_HOME','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','DOTNET_SKIP_FIRST_TIME_EXPERIENCE','DOTNET_CLI_TELEMETRY_OPTOUT','DOTNET_GENERATE_ASPNET_CERTIFICATE')
$previous = @{}
foreach ($name in $environmentNames) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$originals = @(Snapshot-Files @($names | ForEach-Object { Join-Path $fixture $_ }) $fixture)
$protected = @(Snapshot-Files @((Join-Path $VerificationRoot 'result.json'), $archive, $cachedArchive, $config) $VerificationRoot)
foreach ($name in $names) { Copy-Item -LiteralPath (Join-Path $fixture $name) -Destination (Join-Path $source $name) }
$sdk = ([IO.File]::ReadAllText((Join-Path $VerificationRoot 'sdk.log'))).Trim()
if ($sdk -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$') { throw 'The verified SDK version must be explicit.' }
@{ sdk = @{ version = $sdk; rollForward = 'disable' } } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $source 'global.json')
Push-Location $source
try {
    $result.OriginalFixture = $originals; $result.ProtectedInputs = $protected; $result.SDK = $sdk
    Assert-Same @($originals | Select-Object Path,SHA256,Length) @(Snapshot-Files @($names | ForEach-Object { Join-Path $source $_ }) $source | Select-Object Path,SHA256,Length) 'Fixture copy differs.'
    foreach ($name in @('tmp','http-cache','plugin-cache','nuget-scratch','cli-home')) {
        New-Item -ItemType Directory -Path (Join-Path $OutputRoot $name) | Out-Null
    }
    $env:TEMP = Join-Path $OutputRoot 'tmp'; $env:TMP = $env:TEMP
    $env:NUGET_PACKAGES = $packages; $env:NUGET_HTTP_CACHE_PATH = Join-Path $OutputRoot 'http-cache'
    $env:NUGET_PLUGINS_CACHE_PATH = Join-Path $OutputRoot 'plugin-cache'; $env:NUGET_SCRATCH = Join-Path $OutputRoot 'nuget-scratch'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:DOTNET_CLI_HOME = Join-Path $OutputRoot 'cli-home'; $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $project = Join-Path $source 'NativeColumnBuildLoop.csproj'; $selected = Join-Path $source 'ColumnView.xaml'
    $original = [IO.File]::ReadAllText($selected); $sourceTime = (Get-Item -LiteralPath $selected).LastWriteTimeUtc
    if ([regex]::Matches($original, '\{wx:Bind').Count -ne 2) { throw 'The column fixture must have exactly two compiled reads.' }
    function Set-Xaml([string]$Text) {
        [IO.File]::WriteAllText($selected, $Text, [Text.UTF8Encoding]::new($false))
        [IO.File]::SetLastWriteTimeUtc($selected, $sourceTime)
    }
    function Require-Reuse($Phase) {
        if (-not ([IO.File]::ReadAllText($Phase.Log)).Contains('WXSG native preparation is unchanged; reused 1 prepared pages.')) {
            throw 'No-change preparation did not reuse its publication.'
        }
        $Phase | Add-Member NoteProperty PreparationReused $true
    }
    $baseline = Build-Phase '01-typed-baseline' 'typed' 'Name' 1 -Restore $true
    $assets = Get-Content -LiteralPath (Join-Path $artifacts 'obj/NativeColumnBuildLoop/project.assets.json') -Raw | ConvertFrom-Json
    if ($assets.libraries.PSObject.Properties.Name -notcontains "$packageId/$version" -or
        @($assets.packageFolders.PSObject.Properties.Name).Count -ne 1 -or
        [IO.Path]::GetFullPath(@($assets.packageFolders.PSObject.Properties.Name)[0]).TrimEnd('\','/') -ine $packages.TrimEnd('\','/')) {
        throw 'Unexpected package version or fallback cache.'
    }
    $unchanged = Build-Phase '02-typed-reuse' 'typed' 'Name' 1
    Assert-Same $baseline.Native $unchanged.Native 'No-change typed publication changed.'; Require-Reuse $unchanged
    $invalidText = $original.Replace('wx:Bind Name,', 'wx:Bind Nope,')
    if ($invalidText -ceq $original -or [Text.Encoding]::UTF8.GetByteCount($invalidText) -ne [Text.Encoding]::UTF8.GetByteCount($original)) { throw 'The typo must preserve source length.' }
    Set-Xaml $invalidText
    $invalid = Build-Phase '03-invalid-member' 'typed' 'Name' 1 -ExpectSuccess $false
    $lines = $invalidText -split "`n"; $line = @($lines | Where-Object { $_.Contains('wx:Bind Nope,') })
    if ($line.Count -ne 1) { throw 'Expected one typo attribute.' }
    $lineNumber = [Array]::IndexOf($lines, $line[0]) + 1; $column = $line[0].IndexOf('Binding=', [StringComparison]::Ordinal) + 1
    Require-Diagnostic $invalid 'TX0215' $lineNumber $column
    Assert-Same $baseline.Native $invalid.Native 'A failed column edit changed last-good publication/state.'
    Set-Xaml $original
    $recovered = Build-Phase '04-member-recovery' 'typed' 'Name' 1
    Assert-Same $baseline.Native $recovered.Native 'Exact correction did not retain last-good publication.'
    $sortedText = $original.Replace('SortMemberPath="Name"', 'SortMemberPath="Count"')
    if ($sortedText -ceq $original) { throw 'Sort override was not changed.' }; Set-Xaml $sortedText
    $sorted = Build-Phase '05-sort-edit' 'typed' 'Count' 1
    if ($sorted.Native.InputSignature -ceq $baseline.Native.InputSignature -or $sorted.Native.PreparedSHA256 -ceq $baseline.Native.PreparedSHA256) { throw 'Sort edit did not invalidate preparation.' }
    $typedFactory = @(Snapshot-Files $sorted.Native.FactoryPaths $sorted.Native.StorageRoot)
    $nativeText = $sortedText.Replace('{wx:Bind', '{Binding')
    if ([Text.Encoding]::UTF8.GetByteCount($nativeText) -ne [Text.Encoding]::UTF8.GetByteCount($sortedText)) { throw 'Native transition must preserve source length.' }
    Set-Xaml $nativeText
    $native = Build-Phase '06-native-retirement' 'native' 'Count' 0
    foreach ($path in $sorted.Native.FactoryPaths) {
        if (Test-Path -LiteralPath $path) { throw 'Retired factory remains on disk.' }
        if ($native.Native.FileWrites -contains $path) { throw 'Retired factory remains in SDK FileWrites.' }
    }
    $nativeReuse = Build-Phase '07-native-reuse' 'native' 'Count' 0
    Assert-Same $native.Native $nativeReuse.Native 'Native no-helper publication changed.'; Require-Reuse $nativeReuse
    Set-Xaml $sortedText
    $returned = Build-Phase '08-typed-return' 'typed' 'Count' 1
    $returnedFactory = @(Snapshot-Files $returned.Native.FactoryPaths $returned.Native.StorageRoot)
    Assert-Same @($typedFactory | Select-Object Path,SHA256,Length) @($returnedFactory | Select-Object Path,SHA256,Length) 'Returning typed reads did not restore the same factory bytes.'
    $stable = @($names | Where-Object { $_ -ne 'ColumnView.xaml' })
    foreach ($phase in $result.Phases) {
        Assert-Same @($baseline.Sources | Where-Object Path -in $stable) @($phase.Sources | Where-Object Path -in $stable) 'A phase changed maintained C# or project inputs.'
    }
    foreach ($phase in $result.Phases) {
        $xaml = @($phase.Sources | Where-Object Path -eq 'ColumnView.xaml')
        if ($xaml.Count -ne 1 -or $xaml[0].UtcTicks -ne ($baseline.Sources | Where-Object Path -eq 'ColumnView.xaml').UtcTicks) {
            throw 'A saved edit changed the preserved XAML timestamp.'
        }
    }
    $result.SameTimestampEdits = $true; $result.SameLengthTypoAndNativeTransition = $true
    $result.FactoryRetiredAndRecreated = $true; $result.Passed = $true
} catch {
    $result.Failure = $_.Exception.Message
    throw
} finally {
    $result.MaintainedFixtureUnchanged = (($originals | ConvertTo-Json -Depth 8 -Compress) -ceq ((Snapshot-Files @($names | ForEach-Object { Join-Path $fixture $_ }) $fixture) | ConvertTo-Json -Depth 8 -Compress))
    $result.ProtectedInputsUnchanged = (($protected | ConvertTo-Json -Depth 8 -Compress) -ceq ((Snapshot-Files @((Join-Path $VerificationRoot 'result.json'), $archive, $cachedArchive, $config) $VerificationRoot) | ConvertTo-Json -Depth 8 -Compress))
    $result.Passed = $result.Passed -and $result.MaintainedFixtureUnchanged -and $result.ProtectedInputsUnchanged
    $result | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    Pop-Location
    foreach ($name in $environmentNames) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
}
if (-not $result.Passed) { throw 'Column build loop preservation checks failed.' }
Write-Host 'Native column build loop: 8 phases passed; no performance measurement.'
