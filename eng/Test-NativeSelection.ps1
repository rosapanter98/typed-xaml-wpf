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
$fixture = Join-Path $repo 'tests/NativeSelectionSmoke'
$names = @('NativeSelectionSmoke.csproj','View.xaml','View.xaml.cs','Program.cs')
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
        $item = Get-Item -LiteralPath $_ -Force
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
function Native-Snapshot([bool]$Typed) {
    $folders = @(Get-ChildItem -LiteralPath (Join-Path $artifacts 'obj/NativeSelectionSmoke') -Filter wxsg -Recurse -Directory |
        Where-Object { $_.Parent.Parent.Name -eq 'NativeSelectionSmoke' })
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
    if ($pages.Count -ne [int]$Typed -or $factories.Count -ne [int]$Typed -or (!$Typed -and $sources.Count -ne 0)) {
        throw 'Unexpected prepared-page/factory membership.'
    }
    $declared = @($sources | ForEach-Object { $_.GetAttribute('Path') })
    if ($Typed) {
        $page = $pages[0]
        if ($page.GetAttribute('OriginalPath') -ine $view -or $page.GetAttribute('TargetPath') -cne 'View.xaml' -or
            $page.GetAttribute('PhysicalTargetPath') -cne 'View.xaml' -or $page.GetAttribute('SourceItemGroup') -cne 'Page' -or
            $page.GetAttribute('NamespaceOnly') -cne 'false') { throw 'Selected view ownership changed.' }
        $declared += $page.GetAttribute('Path')
    }
    if ($publication.Version -eq 2) { $declared += @($publication.ContextPath,$publication.InputsPath) }
    elseif ($Typed) { $declared += $manifest }
    elseif ($xml.DocumentElement.ChildNodes.Count -ne 0) { throw 'Legacy empty selection must publish NativeOutputs without any entries.' }
    Assert-Same @($declared | Sort-Object -Unique) $files 'Native File entries do not match current ownership.'
    # Legacy empty selection owns outputs.xml in its state despite having no File entries.
    $published = if ($publication.Version -eq 2) { $files } else { @($files + @($manifest) | Sort-Object -Unique) }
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
    $inputs = Read-Xml $publication.InputsPath
    $selected = @($inputs.SelectNodes('/NativeCompilation/Pages/Item'))
    if ($selected.Count -ne [int]$Typed -or ($Typed -and $selected[0].GetAttribute('Path') -ine $view)) { throw 'Native inputs retain obsolete selected pages.' }
    $context = @($inputs.SelectNodes('/NativeCompilation/ContextPages/Item'))
    if ($context.Count -ne 1 -or $context[0].GetAttribute('Path') -ine $view) { throw 'The current classed view must remain a native context page.' }
    $sources = @($inputs.SelectNodes('/NativeCompilation/Sources/Item') | ForEach-Object { $_.GetAttribute('Path') })
    foreach ($path in $sources) {
        if (@($privateRoots | Where-Object { $path.StartsWith($_ + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) }).Count) { throw 'Native compiler inputs contain a prior publication dependency.' }
    }
    $projectXml = Read-Xml $project; $items = @($projectXml.SelectNodes('/Project/ItemGroup/Page'))
    if ($items.Count -ne 1 -or $items[0].GetAttribute('Include') -cne 'View.xaml' -or
        $items[0].GetAttribute('TypedXamlCompile') -ine $Typed.ToString()) { throw 'Copied project selection metadata changed.' }
    $owned = @($publication.OwnedFiles | Sort-Object -Unique)
    $disk = @($privateRoots | Where-Object { Test-Path -LiteralPath $_ -PathType Container } |
        ForEach-Object { Get-ChildItem -LiteralPath $_ -Recurse -File } | ForEach-Object FullName | Sort-Object -Unique)
    $listPath = Join-Path (Split-Path $publication.StorageRoot) 'NativeSelectionSmoke.csproj.FileListAbsolute.txt'
    $writes = @([IO.File]::ReadAllLines($listPath) | Where-Object {
        $path = $_
        @($privateRoots | Where-Object { $path.StartsWith($_ + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
    } | Sort-Object -Unique)
    [pscustomobject]@{ Version = $publication.Version; Pages = $pages.Count; Factories = $factories.Count; StateFiles = $stateFiles.Count
        InputSignature = $publication.InputSignature; InputSources = $sources
        StatePath = $statePath; StateRelative = [IO.Path]::GetRelativePath($snapshotRoot, $statePath)
        Files = @(Snapshot-Files $owned $snapshotRoot); DiskFiles = @(Snapshot-Files $disk $snapshotRoot)
        StaleFiles = @(Snapshot-Files @($disk | Where-Object { $_ -notin $owned }) $snapshotRoot)
        FileWrites = $writes; ExpectedFileWrites = $owned }
}
function Disabled-Snapshot {
    # Retirement can remove wxsg itself. The single SDK intermediate and its
    # FileListAbsolute must still exist, even with no Native files on disk.
    $folders = @(Get-ChildItem -LiteralPath (Join-Path $artifacts 'obj/NativeSelectionSmoke') -Directory -Force)
    if ($folders.Count -ne 1) { throw 'Expected one SDK intermediate directory.' }
    $wxsg = Join-Path $folders[0].FullName 'wxsg'
    $disk = @(if (Test-Path -LiteralPath $wxsg) {
        if (-not (Test-Path -LiteralPath $wxsg -PathType Container)) { throw 'Unexpected file at the Native intermediate path.' }
        Get-ChildItem -LiteralPath $wxsg -Recurse -File -Force | ForEach-Object FullName | Sort-Object -Unique
    })
    $listPath = Join-Path $folders[0].FullName 'NativeSelectionSmoke.csproj.FileListAbsolute.txt'
    $writes = @([IO.File]::ReadAllLines($listPath) | Where-Object { $_.StartsWith($wxsg + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) } | Sort-Object -Unique)
    $xml = Read-Xml $project
    $pages = @($xml.SelectNodes('/Project/ItemGroup/Page'))
    if ($pages.Count -ne 1 -or $pages[0].GetAttribute('TypedXamlCompile') -ine 'true') { throw 'Global disable must override explicit page selection.' }
    [pscustomobject]@{ Pages = 0; Factories = 0; StateFiles = 0; InputSignature = $null; InputSources = @()
        Files = @(); DiskFiles = @(Snapshot-Files $disk $wxsg); StaleFiles = @(Snapshot-Files $disk $wxsg)
        FileWrites = $writes; ExpectedFileWrites = @() }
}
function Build-Phase([string]$Name, [bool]$Typed, [bool]$Restore = $false, [bool]$Reuse = $false, [bool]$Enabled = $true) {
    $xml = Read-Xml $project
    $properties = @($xml.SelectNodes('/Project/PropertyGroup/TypedXamlEnabled'))
    if ($properties.Count -ne 1 -or $properties[0].InnerText -ine $Enabled.ToString()) { throw 'Copied project enable setting changed.' }
    $arguments = @('build', $project, '-c', 'Release', '-f', 'net10.0-windows', '--artifacts-path', $artifacts,
        "-p:WxsgPackageVersion=$version","-p:WxsgPackageId=$packageId", "-p:RestorePackagesPath=$packages", "-p:RestoreConfigFile=$config",
        "-p:RestoreSources=$feed", '-p:RestoreFallbackFolders=', '-p:RestoreAdditionalProjectFallbackFolders=',
        '-p:RestoreAdditionalProjectSources=', '-p:NuGetAudit=false', '--verbosity', 'diagnostic')
    if (-not $Restore) { $arguments += '--no-restore' }
    $build = Run-DotNet $Name $arguments
    $mode = if ($Typed) { 'typed' } else { 'classic' }
    $phase = [pscustomobject]@{ Name = $Name; Mode = $mode; WxsgEnabled = $Enabled; BuildExitCode = $build.ExitCode; Log = $build.Log
        Sources = @(Snapshot-Files @($names | ForEach-Object { Join-Path $source $_ }) $source)
        Native = $(if ($Enabled) { Native-Snapshot $Typed } else { Disabled-Snapshot }); SmokeChecks = 0; PreparationReused = $(if ($Enabled) { $Reuse } else { $null }) }
    $result.Phases += $phase
    $smoke = Run-DotNet ($Name + '-smoke') @((Join-Path $artifacts 'bin/NativeSelectionSmoke/release/NativeSelectionSmoke.dll'), "--$mode")
    if (([IO.File]::ReadAllText($smoke.Log)).Trim() -cne "Native selection smoke ($mode): 8 checks passed.") { throw 'Unexpected selection smoke check count.' }
    $phase.SmokeChecks = 8
    $logText = [IO.File]::ReadAllText($build.Log)
    if ($Enabled) {
        $message = if ($Reuse) { "WXSG native preparation is unchanged; reused $([int]$Typed) prepared pages." } else { "WXSG native preparation completed for $([int]$Typed) pages." }
        if (-not $logText.Contains($message)) { throw 'Unexpected native preparation reuse result.' }
    } elseif ($logText.Contains('WXSG native preparation ') -or
        [regex]::IsMatch($logText, '(?m)^\s*Task "(?:TypedXaml\.Wpf|XamlToCSharpGenerator)\.Build\.Tasks\.WxsgPrepareNativeXaml"')) {
        throw 'Disabled WXSG still executed its Native preparation task.'
    }
    # Pages.Length==0 bypasses the host in the task; no process instrumentation is claimed.
    # The SDK retires old prepared/factory FileWrites after the successful build.
    if ($phase.Native.StaleFiles.Count) { throw 'Successful SDK build retained obsolete native files; inspect this phase StaleFiles.' }
    Assert-Same $phase.Native.ExpectedFileWrites $phase.Native.FileWrites 'SDK FileWrites retains obsolete prepared/factory files.'
    return $phase
}
function Set-Selection([bool]$Typed) {
    $xml = Read-Xml $project; $pages = @($xml.SelectNodes('/Project/ItemGroup/Page'))
    if ($pages.Count -ne 1 -or $pages[0].GetAttribute('Include') -cne 'View.xaml') { throw 'Expected only View.xaml.' }
    $pages[0].SetAttribute('TypedXamlCompile', $Typed.ToString().ToLowerInvariant()); $xml.Save($project)
}
function Set-Enabled([bool]$Enabled) {
    $xml = Read-Xml $project
    $properties = @($xml.SelectNodes('/Project/PropertyGroup/TypedXamlEnabled'))
    if ($properties.Count -ne 1) { throw 'Expected one global WXSG enable setting.' }
    $properties[0].InnerText = $Enabled.ToString().ToLowerInvariant()
    $xml.Save($project)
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
    $project = Join-Path $source 'NativeSelectionSmoke.csproj'
    $view = Join-Path $source 'View.xaml'; $original = [IO.File]::ReadAllText($view)
    $class = [regex]::Match($original, '\bx:Class="([^"]+)"')
    if (-not $class.Success) { throw 'The maintained view must declare its class.' }
    $null = Build-Phase '01-baseline-typed' $true -Restore $true
    $assets = Get-Content -LiteralPath (Join-Path $artifacts 'obj/NativeSelectionSmoke/project.assets.json') -Raw | ConvertFrom-Json
    if ($assets.libraries.PSObject.Properties.Name -notcontains "$packageId/$version" -or
        @($assets.packageFolders.PSObject.Properties.Name).Count -ne 1 -or
        [IO.Path]::GetFullPath(@($assets.packageFolders.PSObject.Properties.Name)[0]).TrimEnd('\','/') -ine $packages.TrimEnd('\','/')) { throw 'Unexpected package version or fallback cache.' }
    $classic = '<UserControl x:Class="' + $class.Groups[1].Value + '" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><TextBlock x:Name="Caption" Text="{Binding Name, Mode=OneWay}" /></UserControl>'
    [IO.File]::WriteAllText($view, $classic, [Text.UTF8Encoding]::new($false)); Set-Selection $false
    $empty = Build-Phase '02-optout-classic' $false
    $emptyReuse = Build-Phase '03-no-change-empty' $false -Reuse $true
    Assert-Same $empty.Native $emptyReuse.Native 'Empty-selection no-change publication/state changed.'
    [IO.File]::WriteAllText($view, $original, [Text.UTF8Encoding]::new($false)); Set-Selection $true
    $null = Build-Phase '04-optin-typed' $true
    [IO.File]::WriteAllText($view, $classic, [Text.UTF8Encoding]::new($false)); Set-Enabled $false
    $disabled = Build-Phase '05-disabled-classic' $false -Enabled $false
    $disabledReuse = Build-Phase '06-no-change-disabled' $false -Enabled $false
    Assert-Same $disabled.Native $disabledReuse.Native 'Disabled no-change build recreated Native files.'
    [IO.File]::WriteAllText($view, $original, [Text.UTF8Encoding]::new($false)); Set-Enabled $true
    $typed = Build-Phase '07-reenabled-typed' $true
    $typedReuse = Build-Phase '08-no-change-selected' $true -Reuse $true
    Assert-Same $typed.Native $typedReuse.Native 'Selected no-change publication/state changed.'
    Assert-Same $originals @(Snapshot-Files @($names | ForEach-Object { Join-Path $fixture $_ }) $fixture) 'Maintained fixture sources changed.'
    Assert-Same $protected @(Snapshot-Files @((Join-Path $VerificationRoot 'result.json'), $archive, $cachedArchive, $config) $VerificationRoot) 'Verified package/config inputs changed.'
    $result.ProtectedInputsUnchanged = $true; $result.MaintainedFixtureUnchanged = $true; $result.Passed = $true
} catch {
    $result.Failure = $_.Exception.Message
    throw
} finally {
    $result | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    Pop-Location
    foreach ($name in $environmentNames) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
}
Write-Host 'Native selection: 8 phases passed.'
