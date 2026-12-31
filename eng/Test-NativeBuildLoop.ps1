#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    # For archived packages that reported a TX0201 point at the attribute name.
    [switch]$LegacyExpressionPoint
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
    $folders = @(Get-ChildItem -LiteralPath (Join-Path $artifacts 'obj/NativePackageSmoke') -Filter wxsg -Recurse -Directory |
        Where-Object { $_.Parent.Parent.Name -eq 'NativePackageSmoke' })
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
    if ($pages.Count -ne 2 -or $factories.Count -lt 1) { throw 'Unexpected selected pages or missing binding factory.' }
    foreach ($name in @('SelectedView.xaml', 'Resources.xaml')) {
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
    $listPath = Join-Path (Split-Path $publication.StorageRoot) 'NativePackageSmoke.csproj.FileListAbsolute.txt'
    $writes = @([IO.File]::ReadAllLines($listPath) | Where-Object {
        $path = $_
        @($privateRoots | Where-Object { $path.StartsWith($_ + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
    } | Sort-Object -Unique)
    Assert-Same $owned $disk 'Unexpected unowned native publication/content output.'
    Assert-Same $owned $writes 'SDK FileWrites does not match current publication/content ownership.'
    [pscustomobject]@{ Version = $publication.Version; InputSignature = $publication.InputSignature
        StatePath = $statePath; StateRelative = [IO.Path]::GetRelativePath($snapshotRoot, $statePath)
        Files = @(Snapshot-Files $owned $snapshotRoot); FileWrites = $writes
        Factories = @($factories | ForEach-Object { [IO.Path]::GetFileName($_.GetAttribute('Path')) }) }
}
$profileArgs = @()
if ([version]($version.Split('-')[0]) -ge [version]'3.9.0') {
    $profileArgs = @('-p:TypedXamlBuildProfile=true')
}
function Assert-BuildProfile($Phase, [string]$Expected) {
    if ($profileArgs.Count -and !(Select-String -LiteralPath $Phase.Log -SimpleMatch -Quiet -Pattern "Typed XAML build | $Expected")) {
        throw "Unexpected Typed XAML build profile for $($Phase.Name). See $($Phase.Log)"
    }
}
function Build-Phase([string]$Name, [bool]$ExpectSuccess = $true, [bool]$Restore = $false, [bool]$Diagnostic = $false,
    [string[]]$AdditionalArguments = @()) {
    $arguments = @('build', $project, '-c', 'Release', '-f', 'net10.0-windows', '--artifacts-path', $artifacts,
        '--disable-build-servers',
        "-p:WxsgPackageVersion=$version","-p:WxsgPackageId=$packageId", "-p:RestorePackagesPath=$packages", "-p:RestoreConfigFile=$config",
        "-p:RestoreSources=$feed", '-p:RestoreFallbackFolders=', '-p:RestoreAdditionalProjectFallbackFolders=',
        '-p:RestoreAdditionalProjectSources=', '-p:NuGetAudit=false', '--verbosity', $(if ($Diagnostic) { 'diagnostic' } else { 'minimal' }))
    if (-not $Restore) { $arguments += '--no-restore' }
    $build = Run-DotNet $Name ($arguments + $AdditionalArguments) $ExpectSuccess
    $phase = [ordered]@{ Name = $Name; BuildExitCode = $build.ExitCode; Log = $build.Log
        Sources = @(Snapshot-Files @($names | ForEach-Object { Join-Path $source $_ }) $source)
        Native = Native-Snapshot; SmokeChecks = 0; Diagnostic = $null }
    if ($ExpectSuccess) {
        $smoke = Run-DotNet ($Name + '-smoke') @((Join-Path $artifacts 'bin/NativePackageSmoke/release/NativePackageSmoke.dll'))
        if (([IO.File]::ReadAllText($smoke.Log)).Trim() -cne 'Native package smoke: 12 checks passed.') { throw 'Unexpected smoke check count.' }
        $phase.SmokeChecks = 12
    }
    $result.Phases += [pscustomobject]$phase
    return $result.Phases[-1]
}
function Restore-Clean-RebuildOwner([string]$Name, [string]$Project, [string]$RetainedRecord, [string[]]$Options) {
    $projectDirectory = Split-Path -Parent $Project
    $intermediate = Join-Path $projectDirectory 'obj/Release/net10.0-windows'
    $storage = Join-Path $intermediate 'wxsg'
    $marker = Join-Path $storage 'unowned-sibling.txt'
    $retainedHash = (Get-FileHash -LiteralPath $RetainedRecord).Hash

    $restore = Run-DotNet "$Name-restore" (@('restore', $Project) + $Options)
    $targets = Join-Path $projectDirectory "obj/$([IO.Path]::GetFileName($Project)).nuget.g.targets"
    $assets = Get-Content -LiteralPath (Join-Path $projectDirectory 'obj/project.assets.json') -Raw | ConvertFrom-Json
    if ($assets.project.restore.projectPath -ine $Project -or
        -not (Select-String -LiteralPath $targets -SimpleMatch "$packageId.targets" -Quiet) -or
        (Get-FileHash -LiteralPath $RetainedRecord).Hash -cne $retainedHash) {
        throw "$Name restore must resolve the current project, import the package, and retain the previous publication."
    }
    $clean = Run-DotNet "$Name-clean" (@('clean', $Project, '-c', 'Release') + $Options)
    $privateFiles = @(foreach ($directory in @('native', 'native-content', 'native-staging')) {
        $path = Join-Path $storage $directory
        if (Test-Path -LiteralPath $path) { Get-ChildItem -LiteralPath $path -Recurse -File }
    })
    $privateSiblings = @('native.selection.inputs', 'resource-membership.hash', 'native.inputs.xml', 'native.context.g.cs') |
        Where-Object { Test-Path -LiteralPath (Join-Path $storage $_) }
    if ($privateFiles.Count -ne 0 -or $privateSiblings -or (Test-Path -LiteralPath $RetainedRecord) -or
        [IO.File]::ReadAllText($marker) -cne 'Unowned sibling.') {
        throw "$Name Clean must retire the retained Native publication and leave its unowned sibling intact."
    }

    # The copied SDK file list can leave the old app DLL behind after Clean.
    $assembly = Join-Path $projectDirectory 'bin/Release/net10.0-windows/NativePackageSmoke.dll'
    if (Test-Path -LiteralPath $assembly -PathType Leaf) { Remove-Item -LiteralPath $assembly }
    $build = Run-DotNet "$Name-build" (@('build', $Project, '-c', 'Release', '--no-restore', '--disable-build-servers') + $Options)
    $publication = Read-WxsgPublication $storage
    $owner = $publication.Document.DocumentElement
    $projectName = [IO.Path]::GetFileNameWithoutExtension($Project)
    if ($owner.GetAttribute('ProjectDirectory') -ine $projectDirectory -or
        $owner.GetAttribute('ProjectName') -cne $projectName -or
        $owner.GetAttribute('AssemblyName') -cne 'NativePackageSmoke' -or
        [IO.File]::ReadAllText($marker) -cne 'Unowned sibling.') {
        throw "$Name rebuild did not publish under the current project identity or preserve its unowned sibling."
    }
    $smoke = Run-DotNet "$Name-smoke" @($assembly)
    if ([IO.File]::ReadAllText($smoke.Log).Trim() -cne 'Native package smoke: 12 checks passed.') {
        throw "$Name rebuilt assembly did not pass the WPF runtime smoke."
    }
    if (Select-String -LiteralPath $restore.Log, $clean.Log, $build.Log -SimpleMatch 'MSB4018' -Quiet) {
        throw "$Name reported an unhandled MSBuild task error."
    }
    [pscustomobject]@{
        Name = $Name; Project = $Project; RetainedRecordSHA256 = $retainedHash
        Publication = $publication.ManifestPath; Assembly = $assembly
        RestoreLog = $restore.Log; CleanLog = $clean.Log; BuildLog = $build.Log; SmokeLog = $smoke.Log
        PublicationRetired = $true; UnownedSiblingPreserved = $true; SmokeChecks = 12
    }
}

function Require-Diagnostic($Phase, [string]$Code, [int]$Line, [int]$Column, [string]$Severity = 'error',
    [int]$EndLine = 0, [int]$EndColumn = 0) {
    # Match MSBuild console point locations and both canonical spellings of a same-line range.
    $pattern = '(?m)^[ \t]*(?<path>[^\r\n]+?)\((?<line>\d+),(?<column>\d+)(?:,(?<endLine>\d+),(?<endColumn>\d+)|-(?<sameLineEndColumn>\d+))?\):\s+(?<severity>error|warning)\s+(?<code>[A-Z]+\d+):'
    $matches = [regex]::Matches([IO.File]::ReadAllText($Phase.Log), $pattern)
    $codePattern = '^' + (Get-TypedXamlDiagnosticCodePattern $Code) + '$'
    $found = @($matches | Where-Object {
        $actualEndLine = if ($_.Groups['sameLineEndColumn'].Success) { [int]$_.Groups['line'].Value } else { [int]$_.Groups['endLine'].Value }
        $actualEndColumn = if ($_.Groups['sameLineEndColumn'].Success) { [int]$_.Groups['sameLineEndColumn'].Value } else { [int]$_.Groups['endColumn'].Value }
        $_.Groups['severity'].Value -ceq $Severity -and $_.Groups['code'].Value -cmatch $codePattern -and
        [int]$_.Groups['line'].Value -eq $Line -and [int]$_.Groups['column'].Value -eq $Column -and
        $actualEndLine -eq $EndLine -and $actualEndColumn -eq $EndColumn -and
        [IO.Path]::GetFullPath($_.Groups['path'].Value.Trim(), $source) -ieq $selected
    })
    $location = if ($EndLine -gt 0) { "$Line,$Column,$EndLine,$EndColumn" } else { "$Line,$Column" }
    if ($found.Count -eq 0) { throw "Missing $Code at original SelectedView.xaml($location)." }
    $diagnostic = [ordered]@{ Code = $found[0].Groups['code'].Value; Path = $selected; Line = $Line; Column = $Column }
    if ($EndLine -gt 0) {
        $diagnostic.EndLine = $EndLine
        $diagnostic.EndColumn = $EndColumn
    }
    $Phase.Diagnostic = [pscustomobject]$diagnostic
}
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
    $selected = Join-Path $source 'SelectedView.xaml'
    $original = [IO.File]::ReadAllText($selected)
    $sourceTime = (Get-Item -LiteralPath $selected).LastWriteTimeUtc
    $baseline = Build-Phase '01-baseline' -Restore $true -Diagnostic $true
    if (-not ([IO.File]::ReadAllText($baseline.Log)).Contains('WXSG native preparation completed for 2 pages.')) { throw 'Baseline did not report native preparation.' }
    $baseline | Add-Member NoteProperty PreparationReused $false
    $assets = Get-Content -LiteralPath (Join-Path $artifacts 'obj/NativePackageSmoke/project.assets.json') -Raw | ConvertFrom-Json
    if ($assets.libraries.PSObject.Properties.Name -notcontains "$packageId/$version" -or
        @($assets.packageFolders.PSObject.Properties.Name).Count -ne 1 -or
        [IO.Path]::GetFullPath(@($assets.packageFolders.PSObject.Properties.Name)[0]).TrimEnd('\','/') -ine $packages.TrimEnd('\','/')) { throw 'Unexpected package version or fallback cache.' }
    $unchanged = Build-Phase '02-no-change' -Diagnostic $true -AdditionalArguments $profileArgs
    Assert-Same $baseline.Native $unchanged.Native 'No-change native outputs/state changed.'
    Assert-BuildProfile $unchanged 'cache hit | 2 pages, 2 reused, 0 regenerated | compiler skipped'
    if (-not ([IO.File]::ReadAllText($unchanged.Log)).Contains('WXSG native preparation is unchanged; reused 2 prepared pages.')) { throw 'No-change build did not report native preparation reuse.' }
    $unchanged | Add-Member NoteProperty PreparationReused $true

    $model = Join-Path $source 'SmokeModel.cs'
    $modelBytes = [IO.File]::ReadAllBytes($model)
    $modelTime = (Get-Item -LiteralPath $model).LastWriteTimeUtc
    try {
        [IO.File]::SetLastWriteTimeUtc($selected, $sourceTime.AddSeconds(2))
        [IO.File]::SetLastWriteTimeUtc($model, $modelTime.AddSeconds(2))
        if ([IO.File]::GetLastWriteTimeUtc($selected) -eq $sourceTime -or [IO.File]::GetLastWriteTimeUtc($model) -eq $modelTime) {
            throw 'Expected both XAML and C# timestamps to change.'
        }
        $resaved = Build-Phase '02-identical-save' -Diagnostic $true
        Assert-Same $baseline.Native $resaved.Native 'Saving identical XAML and C# changed native outputs/state.'
        if (-not ([IO.File]::ReadAllText($resaved.Log)).Contains('WXSG native preparation is unchanged; reused 2 prepared pages.')) {
            throw 'Saving identical XAML and C# did not reuse native preparation.'
        }
        $resaved | Add-Member NoteProperty PreparationReused $true
    } finally {
        [IO.File]::SetLastWriteTimeUtc($selected, $sourceTime)
        [IO.File]::SetLastWriteTimeUtc($model, $modelTime)
    }
    $modelText = [Text.Encoding]::UTF8.GetString($modelBytes)
    $member = 'public string Name {'
    if ([regex]::Matches($modelText, [regex]::Escape($member)).Count -ne 1) {
        throw 'Expected one observable model property to rename.'
    }
    $caption = @($original -split "`n" | Select-String -SimpleMatch 'x:Name="Caption" Text="{wx:Bind Name,')
    if ($caption.Count -ne 1) { throw 'Expected one typed Caption binding.' }
    $captionColumn = $caption[0].Line.IndexOf('Text="', [StringComparison]::Ordinal) + 1
    try {
        $renamed = $modelText.Replace($member, 'public string Text {')
        [IO.File]::WriteAllBytes($model, [Text.Encoding]::UTF8.GetBytes($renamed))
        [IO.File]::SetLastWriteTimeUtc($model, $modelTime)
        $beforeModel = @($unchanged.Sources | Where-Object Path -eq 'SmokeModel.cs')[0]
        $afterModel = @(Snapshot-Files @($model) $source)[0]
        if ($beforeModel.Length -ne $afterModel.Length -or $beforeModel.UtcTicks -ne $afterModel.UtcTicks -or
            $beforeModel.SHA256 -ceq $afterModel.SHA256) { throw 'The C# rename must change only content.' }
        $invalidSource = Build-Phase '02a-bound-member-renamed' -ExpectSuccess $false
        Require-Diagnostic $invalidSource 'TX0215' $caption[0].LineNumber $captionColumn
        Assert-Same $unchanged.Native $invalidSource.Native 'Invalid C# changed the last-good native publication/state.'
    } finally {
        [IO.File]::WriteAllBytes($model, $modelBytes)
        [IO.File]::SetLastWriteTimeUtc($model, $modelTime)
    }
    $sourceRecovery = Build-Phase '02b-bound-member-restored' -Diagnostic $true
    Assert-Same $unchanged.Native $sourceRecovery.Native 'Restoring the model did not retain the last-good native publication/state.'
    if (-not ([IO.File]::ReadAllText($sourceRecovery.Log)).Contains('WXSG native preparation is unchanged; reused 2 prepared pages.')) {
        throw 'Restoring the model did not support reuse.'
    }
    $sourceRecovery | Add-Member NoteProperty PreparationReused $true

    $statePath = $unchanged.Native.StatePath
    $stateText = [IO.File]::ReadAllText($statePath)
    if ($stateText.Length -lt 2) { throw 'Cache state was unexpectedly empty.' }
    [IO.File]::WriteAllText($statePath, $stateText.Substring(0, [int]($stateText.Length / 2)), [Text.UTF8Encoding]::new($false))
    try {
        $null = Read-Xml $statePath
        throw 'Truncated cache-state probe must be malformed XML.'
    } catch [Xml.XmlException] { }
    $stateRecovery = Build-Phase '03-cache-state-recovery' -Diagnostic $true -AdditionalArguments $profileArgs
    Assert-BuildProfile $stateRecovery 'cache miss (no valid publication) | 2 pages, 0 reused, 2 regenerated'
    Assert-Same @($baseline.Native.Files | Where-Object Path -ne $baseline.Native.StateRelative) @($stateRecovery.Native.Files | Where-Object Path -ne $stateRecovery.Native.StateRelative) 'Cache recovery rewrote good publication dependencies.'
    if ($stateRecovery.Native.InputSignature -cne $baseline.Native.InputSignature -or
        -not ([IO.File]::ReadAllText($stateRecovery.Log)).Contains('WXSG native preparation completed for 2 pages.')) { throw 'Malformed cache state did not trigger preparation and rebuild its state.' }
    $stateRecovery | Add-Member NoteProperty PreparationReused $false
    $stateRecovery | Add-Member NoteProperty MalformedCacheStateRecovered $true
    $stateReuse = Build-Phase '04-recovered-state-reuse' -Diagnostic $true
    Assert-Same $stateRecovery.Native $stateReuse.Native 'Recovered state did not support unchanged reuse.'
    if (-not ([IO.File]::ReadAllText($stateReuse.Log)).Contains('WXSG native preparation is unchanged; reused 2 prepared pages.')) { throw 'Recovered cache state was not reusable.' }
    $stateReuse | Add-Member NoteProperty PreparationReused $true

    if ([regex]::Matches($original, [regex]::Escape('Count > 0')).Count -ne 1) { throw 'Expected one smoke expression to edit.' }
    $edited = $original.Replace('Count > 0', 'Count >=1')
    [IO.File]::WriteAllText($selected, $edited, [Text.UTF8Encoding]::new($false))
    (Get-Item -LiteralPath $selected).LastWriteTimeUtc = $sourceTime
    $before = @($baseline.Sources | Where-Object Path -eq 'SelectedView.xaml')[0]
    $after = @(Snapshot-Files @($selected) $source)[0]
    if ($before.Length -ne $after.Length -or $before.UtcTicks -ne $after.UtcTicks -or $before.SHA256 -ceq $after.SHA256) { throw 'The edit must change only content while preserving length and timestamp.' }
    $changed = Build-Phase '05-equivalent-expression' -Diagnostic $true -AdditionalArguments $profileArgs
    Assert-BuildProfile $changed 'cache miss (XAML changed SelectedView.xaml) | 2 pages, 1 reused, 1 regenerated'
    $changedFactories = @($changed.Native.Files | Where-Object {
        $candidate = $_
        $name = [IO.Path]::GetFileName($candidate.Path)
        $previousFile = @($baseline.Native.Files | Where-Object { [IO.Path]::GetFileName($_.Path) -ceq $name })
        $name -in $changed.Native.Factories -and $previousFile.Count -eq 1 -and $candidate.SHA256 -cne $previousFile[0].SHA256
    })
    if ($changed.Native.InputSignature -ceq $baseline.Native.InputSignature -or $changedFactories.Count -eq 0 -or
        -not ([IO.File]::ReadAllText($changed.Log)).Contains('WXSG native preparation completed for 2 pages.')) { throw 'Selected XAML content change did not invalidate the binding factory and state.' }
    $changed | Add-Member NoteProperty PreparationReused $false
    $changed | Add-Member NoteProperty SameLengthAndTimestampEdit $true
    $supportsPageReuse = [version]($version.Split('-')[0]) -ge [version]'0.6.0'
    if ($supportsPageReuse -and !(Select-String -LiteralPath $changed.Log -SimpleMatch 'Typed XAML reused 1 of 2 prepared pages.' -Quiet)) {
        throw 'Editing the view must reuse the unchanged dictionary and its binding factory.'
    }

    $bad = $edited.Replace('!IsBusy', '!NoSuchBusy')
    $lines = $bad -split "`n"
    $expressionLines = @(0..($lines.Length - 1) | Where-Object { $lines[$_].Contains('!NoSuchBusy') })
    if ($expressionLines.Count -ne 1) { throw 'Expected one invalid expression.' }
    $line = $expressionLines[0] + 1
    [IO.File]::WriteAllText($selected, $bad, [Text.UTF8Encoding]::new($false))
    $invalid = Build-Phase '06-invalid-expression' -ExpectSuccess $false
    if ($LegacyExpressionPoint) {
        $column = $lines[$line - 1].IndexOf('Tag="', [StringComparison]::Ordinal) + 1
        Require-Diagnostic $invalid 'TX0201' $line $column
    } else {
        $column = $lines[$line - 1].IndexOf('!NoSuchBusy', [StringComparison]::Ordinal) + 2
        Require-Diagnostic $invalid 'TX0201' $line $column -EndLine $line -EndColumn ($column + 'NoSuchBusy'.Length)
    }
    Assert-Same $changed.Native $invalid.Native 'Invalid expression changed last-good native publication/state.'
    [IO.File]::WriteAllText($selected, $edited, [Text.UTF8Encoding]::new($false))
    (Get-Item -LiteralPath $selected).LastWriteTimeUtc = $sourceTime
    $recovered = Build-Phase '07-expression-recovery'
    Assert-Same $changed.Native $recovered.Native 'Expression recovery did not retain last-good native publication/state.'

    $malformed = $edited.Replace('</StackPanel>', '</StackPaneX>')
    if ($malformed -ceq $edited) { throw 'Expected a descendant closing tag to corrupt.' }
    # Headerless XAML gets namespace mappings from the compiler. This oracle checks
    # XML syntax without inventing a partial set of physical namespace declarations.
    $parser = [Xml.XmlTextReader]::new([IO.StringReader]::new($malformed))
    $parser.Namespaces = $false
    $parser.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $parser.XmlResolver = $null
    try {
        while ($parser.Read()) { }
        throw 'The malformed XML probe was accepted.'
    } catch [Xml.XmlException] { $xmlLine = $_.Exception.LineNumber; $xmlColumn = $_.Exception.LinePosition }
    finally { $parser.Dispose() }
    [IO.File]::WriteAllText($selected, $malformed, [Text.UTF8Encoding]::new($false))
    $xmlFailure = Build-Phase '08-malformed-descendant' -ExpectSuccess $false
    Require-Diagnostic $xmlFailure 'TX0801' $xmlLine $xmlColumn
    Assert-Same $changed.Native $xmlFailure.Native 'Malformed XML changed last-good native publication/state.'
    [IO.File]::WriteAllText($selected, $edited, [Text.UTF8Encoding]::new($false))
    (Get-Item -LiteralPath $selected).LastWriteTimeUtc = $sourceTime
    $final = Build-Phase '09-xml-recovery'
    Assert-Same $changed.Native $final.Native 'XML recovery did not retain last-good native publication/state.'

    if ($supportsPageReuse) {
        # A dictionary edit can invalidate the type of a resource in an untouched view.
        $dictionary = Join-Path $source 'Resources.xaml'
        $originalDictionary = [IO.File]::ReadAllBytes($dictionary)
        $resourceView = $edited.Replace('x:Name="Caption"', 'x:Name="Caption" Foreground="{wx:Resource Accent}"')
        $merge = '<ResourceDictionary.MergedDictionaries><ResourceDictionary Source="Resources.xaml" /></ResourceDictionary.MergedDictionaries>'
        $resourceView = $resourceView.Replace('<UserControl.Resources>', "<UserControl.Resources><ResourceDictionary>$merge")
        $resourceView = $resourceView.Replace('</UserControl.Resources>', '</ResourceDictionary></UserControl.Resources>')
        try {
            [IO.File]::WriteAllText($selected, $resourceView)
            $withBrush = Build-Phase '09a-shared-brush'
            $wrongType = [IO.File]::ReadAllText($dictionary).Replace('<SolidColorBrush x:Key="Accent" Color="#FF336699" />',
                '<Color x:Key="Accent">Red</Color>')
            [IO.File]::WriteAllText($dictionary, $wrongType)
            $invalidResource = Build-Phase '09b-shared-type-changed' -ExpectSuccess $false
            if (!(Select-String -LiteralPath $invalidResource.Log -Pattern 'SelectedView\.xaml\(\d+,\d+\): error TX0227:.*Accent' -Quiet)) {
                throw 'Changing only the dictionary must revalidate the original view.'
            }
            Assert-Same $withBrush.Native $invalidResource.Native 'Invalid shared resource changed the last-good publication.'
        } finally {
            [IO.File]::WriteAllBytes($dictionary, $originalDictionary)
            [IO.File]::WriteAllText($selected, $edited)
        }
    }

    $projectConfig = Join-Path $source 'xaml-sourcegen.config.json'
    $validConfig = '{"schemaVersion":1}'
    [IO.File]::WriteAllText($projectConfig, $validConfig)
    $configBaseline = Build-Phase '10-project-config-baseline' -AdditionalArguments $profileArgs
    $configReason = if ([version]($version.Split('-')[0]) -ge [version]'3.11.0') { 'configuration' } else { 'shared inputs' }
    Assert-BuildProfile $configBaseline "cache miss ($configReason changed) | 2 pages, 0 reused, 2 regenerated"
    $metadataBefore = Get-Item -LiteralPath $projectConfig
    $configTime = $metadataBefore.LastWriteTimeUtc
    $configLength = $metadataBefore.Length

    [IO.File]::WriteAllText($projectConfig, '{"schemaVersion":x}')
    [IO.File]::SetLastWriteTimeUtc($projectConfig, $configTime)
    $metadataAfter = Get-Item -LiteralPath $projectConfig
    if ($metadataAfter.Length -ne $configLength -or $metadataAfter.LastWriteTimeUtc -ne $configTime) {
        throw 'The config probe must preserve file length and timestamp.'
    }
    $invalidConfig = Build-Phase '11-invalid-project-config' -ExpectSuccess $false
    if (!(Select-String -LiteralPath $invalidConfig.Log -Pattern 'error TX0916:.+xaml-sourcegen\.config\.json' -Quiet)) {
        throw 'The edited project config did not report invalid JSON.'
    }
    Assert-Same $configBaseline.Native $invalidConfig.Native 'Invalid configuration changed the last-good native publication.'

    [IO.File]::WriteAllText($projectConfig, $validConfig)
    [IO.File]::SetLastWriteTimeUtc($projectConfig, $configTime)
    $recoveredConfig = Build-Phase '12-project-config-recovery'
    Assert-Same $configBaseline.Native $recoveredConfig.Native 'Project config recovery did not reuse the last-good native publication.'
    $warningView = $edited.Replace('x:Name="Caption"', 'x:Name="Caption" Tag="{Binding MissingForReplay}"')
    $warningLine = @($warningView -split "\n" | Select-String -SimpleMatch 'Tag="{Binding MissingForReplay}"')
    if ($warningLine.Count -ne 1) { throw 'Expected one ordinary binding for the warning replay check.' }
    $warningColumn = $warningLine[0].Line.IndexOf('MissingForReplay', [StringComparison]::Ordinal) + 1
    [IO.File]::WriteAllText($selected, $warningView, [Text.UTF8Encoding]::new($false))
    $validation = @('-p:TypedXamlValidateBindings=true')
    $promotedColdWarning = Build-Phase '13a-promoted-cold-warning' -ExpectSuccess $false -AdditionalArguments ($validation + '-warnaserror:TX0210')
    Require-Diagnostic $promotedColdWarning 'TX0210' $warningLine[0].LineNumber $warningColumn
    Assert-Same $recoveredConfig.Native $promotedColdWarning.Native 'Promoting a cold warning replaced the last successful publication.'
    $coldWarning = Build-Phase '13b-cold-warning' -AdditionalArguments $validation
    Require-Diagnostic $coldWarning 'TX0210' $warningLine[0].LineNumber $warningColumn -Severity 'warning'
    $cachedWarning = Build-Phase '14-cached-warning' -Diagnostic $true -AdditionalArguments $validation
    Require-Diagnostic $cachedWarning 'TX0210' $warningLine[0].LineNumber $warningColumn -Severity 'warning'
    Assert-Same $coldWarning.Native $cachedWarning.Native 'Warning replay changed the publication.'
    if (-not ([IO.File]::ReadAllText($cachedWarning.Log)).Contains('WXSG native preparation is unchanged; reused 2 prepared pages.')) {
        throw 'The cached warning must be reported without new preparation.'
    }
    $promotedWarning = Build-Phase '15-promoted-cached-warning' -ExpectSuccess $false -AdditionalArguments ($validation + '-warnaserror:TX0210')
    Require-Diagnostic $promotedWarning 'TX0210' $warningLine[0].LineNumber $warningColumn
    Assert-Same $cachedWarning.Native $promotedWarning.Native 'Promoting a cached warning changed the publication.'

    if ([version]($version.Split('-')[0]) -ge [version]'3.10.0') {
        # Moving a warning should update its location and leave the clean dictionary alone.
        [IO.File]::WriteAllText($selected, [Environment]::NewLine + $warningView)
        $moved = Build-Phase '16-moved-warning' -AdditionalArguments ($validation + $profileArgs)
        Require-Diagnostic $moved 'TX0210' ($warningLine[0].LineNumber + 1) $warningColumn -Severity warning
        Assert-BuildProfile $moved 'cache miss (XAML changed SelectedView.xaml) | 2 pages, 1 reused, 1 regenerated'
        [IO.File]::WriteAllText($selected, $edited)
        $fixed = Build-Phase '17-repaired-warning' -AdditionalArguments ($validation + $profileArgs + '-warnaserror:TX0210')
        Assert-BuildProfile $fixed 'cache miss (XAML changed SelectedView.xaml) | 2 pages, 1 reused, 1 regenerated'
        if (Select-String -LiteralPath $fixed.Log -Quiet -SimpleMatch 'MissingForReplay') {
            throw 'An obsolete binding warning survived the edit to its own page.'
        }
    }

    # A relocated publication is recognized only at the same project-relative intermediate path.
    $ownerSource = Join-Path $OutputRoot 'owner-source'
    $ownerCopy = Join-Path $OutputRoot 'owner-copy'
    New-Item -ItemType Directory -Path $ownerSource | Out-Null
    foreach ($name in $names) { Copy-Item -LiteralPath (Join-Path $fixture $name) -Destination $ownerSource }
    $ownerProject = Join-Path $ownerSource 'NativePackageSmoke.csproj'
    $ownerOptions = @("-p:WxsgPackageVersion=$version", "-p:WxsgPackageId=$packageId",
        "-p:RestorePackagesPath=$packages", "-p:RestoreConfigFile=$config", "-p:RestoreSources=$feed",
        '-p:RestoreFallbackFolders=', '-p:RestoreAdditionalProjectFallbackFolders=',
        '-p:RestoreAdditionalProjectSources=', '-p:NuGetAudit=false', '-p:UseSharedCompilation=false', '-nr:false')
    $null = Run-DotNet 'owner-baseline' (@('build', $ownerProject, '-c', 'Release', '--disable-build-servers') + $ownerOptions)
    $ownerIntermediate = 'obj/Release/net10.0-windows'
    $ownerStorage = Join-Path $ownerIntermediate 'wxsg'
    $donorPublication = Read-WxsgPublication (Join-Path $ownerSource $ownerStorage)
    [IO.File]::WriteAllText((Join-Path $donorPublication.StorageRoot 'unowned-sibling.txt'), 'Unowned sibling.')
    $donorFiles = @(Snapshot-Files @(Get-ChildItem -LiteralPath $ownerSource -Recurse -File | ForEach-Object FullName) $ownerSource)
    Copy-Item -LiteralPath $ownerSource -Destination $ownerCopy -Recurse
    $copyFileList = Join-Path $ownerCopy "$ownerIntermediate/NativePackageSmoke.csproj.FileListAbsolute.txt"
    $donorAssembly = Join-Path $ownerSource 'bin/Release/net10.0-windows/NativePackageSmoke.dll'
    if (-not (Select-String -LiteralPath $copyFileList -SimpleMatch $donorAssembly -Quiet)) {
        throw 'The copied SDK file list must retain its original absolute output paths.'
    }
    $copyProject = Join-Path $ownerCopy 'NativePackageSmoke.csproj'
    $copyRecord = Join-Path $ownerCopy ([IO.Path]::GetRelativePath($ownerSource, $donorPublication.ManifestPath))
    if ((Get-FileHash -LiteralPath $copyRecord).Hash -cne (Get-FileHash -LiteralPath $donorPublication.ManifestPath).Hash) {
        throw 'The copied Native record did not retain its original owner bytes.'
    }
    $copyRecovery = Restore-Clean-RebuildOwner 'owner-copy' $copyProject $copyRecord $ownerOptions

    $renamedProject = Join-Path $ownerCopy 'Renamed Wpf Smoke.csproj'
    Move-Item -LiteralPath $copyProject -Destination $renamedProject
    $renameRecovery = Restore-Clean-RebuildOwner 'owner-rename' $renamedProject $copyRecovery.Publication $ownerOptions
    $donorAfter = @(Snapshot-Files @(Get-ChildItem -LiteralPath $ownerSource -Recurse -File | ForEach-Object FullName) $ownerSource)
    Assert-Same $donorFiles $donorAfter 'The copied and renamed project changed its original project or build output.'
    $result.OwnerRecovery = [pscustomobject]@{ CopiedProject = $copyRecovery; RenamedProject = $renameRecovery; OriginalUnchanged = $true }

    Assert-Same $originals @(Snapshot-Files @($names | ForEach-Object { Join-Path $fixture $_ }) $fixture) 'Maintained fixture sources changed.'
    Assert-Same $protected @(Snapshot-Files @((Join-Path $VerificationRoot 'result.json'), $archive, $cachedArchive, $config) $VerificationRoot) 'Verified package/config inputs changed.'
    $result.ProtectedInputsUnchanged = $true
    $result.MaintainedFixtureUnchanged = $true
    $result.Passed = $true
} catch {
    $result.Failure = $_.Exception.Message
    throw
} finally {
    $result | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    Pop-Location
    foreach ($name in $environmentNames) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
}
Write-Host "Native build loop: $($result.Phases.Count) phases passed."
