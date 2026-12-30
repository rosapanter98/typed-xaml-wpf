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
function Native-Snapshot([string[]]$Selected) {
    $folders = @(Get-ChildItem -LiteralPath (Join-Path $artifacts 'obj/NativePackageSmoke') -Filter wxsg -Recurse -Directory |
        Where-Object { $_.Parent.Parent.Name -eq 'NativePackageSmoke' })
    if ($folders.Count -ne 1) { throw 'Expected one current Native intermediate root.' }
    $publication = Read-WxsgPublication $folders[0].FullName
    $manifest = $publication.ManifestPath; $native = $publication.Root
    $snapshotRoot = if ($publication.Version -eq 2) { $publication.StorageRoot } else { $native }
    $privateRoots = @($native, (Join-Path $publication.StorageRoot 'native-content'))
    $xml = $publication.Document
    if ($xml.DocumentElement.Name -cne 'NativeOutputs') { throw 'Invalid native publication manifest.' }
    $pages = @($xml.SelectNodes('/NativeOutputs/Page'))
    $sources = @($xml.SelectNodes('/NativeOutputs/Source'))
    $files = @($xml.SelectNodes('/NativeOutputs/File') | ForEach-Object { $_.GetAttribute('Path') } | Sort-Object -Unique)
    Assert-Same @($Selected | Sort-Object) @($pages | ForEach-Object { $_.GetAttribute('TargetPath') } | Sort-Object) 'Selected native membership changed.'
    # The implicit template in Resources.xaml has a factory while selected.
    # Brush-only dictionaries must never contribute one.
    $factories = @($xml.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]"))
    $factoryNames = @($factories | ForEach-Object { [IO.Path]::GetFileName($_.GetAttribute('Path')) })
    $dictionaries = [int]('Resources.xaml' -cin $Selected)
    if ($factoryNames.Count -ne (1 + $dictionaries) -or 'Wxsg_NativePackageSmoke_SelectedView.native-bindings.g.cs' -cnotin $factoryNames -or
        @($factoryNames -cmatch '^__WXSG_NativeResource_[0-9A-F]+\.native-bindings\.g\.cs$').Count -ne $dictionaries) {
        throw 'Unexpected selected view or resource dictionary binding factories.'
    }
    # Only multi-page compilations emit per-factory ownership for page reuse.
    if ($Selected.Count -gt 1) {
        $expectedOwners = @('Resources.xaml','SelectedView.xaml') | ForEach-Object { Join-Path $source $_ }
        Assert-Same $expectedOwners @($factories | ForEach-Object { $_.GetAttribute('OriginalPath') } | Sort-Object) 'Unexpected binding factory ownership.'
    }
    foreach ($page in $pages) {
        $name = $page.GetAttribute('TargetPath')
        $namespaceOnly = if ($name -eq 'SelectedView.xaml') { 'false' } else { 'true' }
        if ($page.GetAttribute('OriginalPath') -ine (Join-Path $source $name) -or
            $page.GetAttribute('PhysicalTargetPath') -cne $name -or
            $page.GetAttribute('SourceItemGroup') -cne 'Page' -or
            $page.GetAttribute('NamespaceOnly') -cne $namespaceOnly) { throw 'Native page ownership changed.' }
    }
    $declared = @(@($pages | ForEach-Object { $_.GetAttribute('Path') }) + @($sources | ForEach-Object { $_.GetAttribute('Path') }))
    if ($publication.Version -eq 2) { $declared += @($publication.ContextPath,$publication.InputsPath) }
    else { $declared += $manifest }
    Assert-Same @($declared | Sort-Object -Unique) $files 'Native File entries do not match current publication ownership.'
    $dependencyRoot = if ($publication.Version -eq 2) { Join-Path $publication.StorageRoot 'native-content' } else { $native }
    foreach ($path in $files) {
        if (-not [IO.Path]::IsPathFullyQualified($path) -or
            -not $path.StartsWith($dependencyRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
            -not (Test-Path -LiteralPath $path -PathType Leaf)) { throw 'Publication dependency escaped its owned directory or is missing.' }
    }
    $statePath = $publication.StatePath; $state = $publication.StateDocument
    if ($state.DocumentElement.Name -cne 'NativePreparationState' -or
        $state.DocumentElement.GetAttribute('InputSignature') -notmatch '^[0-9A-F]{64}$') { throw 'Invalid native preparation state.' }
    $stateFiles = @($state.SelectNodes('/NativePreparationState/File'))
    Assert-Same $files @($stateFiles | ForEach-Object { $_.GetAttribute('Path') } | Sort-Object -Unique) 'State retains incorrect native membership.'
    foreach ($entry in $stateFiles) {
        $item = Get-Item -LiteralPath $entry.GetAttribute('Path')
        if ($entry.GetAttribute('Signature') -cne "$($item.Length)|$($item.LastWriteTimeUtc.Ticks)") { throw 'State signature does not match its output.' }
    }
    $inputs = Read-Xml $publication.InputsPath
    Assert-Same @($Selected | ForEach-Object { Join-Path $source $_ } | Sort-Object) @($inputs.SelectNodes('/NativeCompilation/Pages/Item') | ForEach-Object { $_.GetAttribute('Path') } | Sort-Object) 'Native compiler inputs retain incorrect selected pages.'
    $projectXml = Read-Xml $project
    # The conditional roadmap probe is a separate consumer, disabled here.
    $allPages = @($projectXml.SelectNodes('/Project/ItemGroup[not(@Condition)]/Page'))
    $allNames = @(@('SelectedView.xaml','NativeView.xaml','Resources.xaml') + @($Selected | Where-Object { $_.StartsWith('Extras/') }) | Sort-Object)
    Assert-Same $allNames @($allPages | ForEach-Object { $_.GetAttribute('Include') } | Sort-Object) 'Copied project retains incorrect Page items.'
    Assert-Same @($Selected | Sort-Object) @($allPages | Where-Object { $_.GetAttribute('TypedXamlCompile') -eq 'true' } | ForEach-Object { $_.GetAttribute('Include') } | Sort-Object) 'Copied project selection metadata changed.'
    # Stock pages and dictionaries still provide resource context without being prepared.
    Assert-Same @($allNames | ForEach-Object { Join-Path $source $_ } | Sort-Object) @($inputs.SelectNodes('/NativeCompilation/ContextPages/Item') | ForEach-Object { $_.GetAttribute('Path') } | Sort-Object) 'Native context pages retain incorrect membership.'
    $owned = @($publication.OwnedFiles | Sort-Object -Unique)
    $disk = @($privateRoots | Where-Object { Test-Path -LiteralPath $_ -PathType Container } |
        ForEach-Object { Get-ChildItem -LiteralPath $_ -Recurse -File } | ForEach-Object FullName | Sort-Object -Unique)
    $listPath = Join-Path (Split-Path $publication.StorageRoot) 'NativePackageSmoke.csproj.FileListAbsolute.txt'
    $fileWrites = @([IO.File]::ReadAllLines($listPath) | Where-Object {
        $path = $_
        @($privateRoots | Where-Object { $path.StartsWith($_ + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
    } | Sort-Object -Unique)
    [pscustomobject]@{ Version = $publication.Version; InputSignature = $publication.InputSignature
        StatePath = $statePath; StateRelative = [IO.Path]::GetRelativePath($snapshotRoot, $statePath)
        Pages = @($pages | ForEach-Object { [pscustomobject]@{ OriginalPath = $_.GetAttribute('OriginalPath'); TargetPath = $_.GetAttribute('TargetPath'); NamespaceOnly = $_.GetAttribute('NamespaceOnly'); Path = $_.GetAttribute('Path') } })
        Files = @(Snapshot-Files $owned $snapshotRoot); DiskFiles = @(Snapshot-Files $disk $snapshotRoot)
        StaleFiles = @(Snapshot-Files @($disk | Where-Object { $_ -notin $owned }) $snapshotRoot)
        FileWrites = $fileWrites; ExpectedFileWrites = $owned }
}
function Build-Phase([string]$Name, [string[]]$Selected, [string]$ExtraKey = '', [bool]$Restore = $false, [bool]$Reuse = $false) {
    $arguments = @('build', $project, '-c', 'Release', '-f', 'net10.0-windows', '--artifacts-path', $artifacts,
        "-p:WxsgPackageVersion=$version","-p:WxsgPackageId=$packageId", "-p:RestorePackagesPath=$packages", "-p:RestoreConfigFile=$config",
        "-p:RestoreSources=$feed", '-p:RestoreFallbackFolders=', '-p:RestoreAdditionalProjectFallbackFolders=',
        '-p:RestoreAdditionalProjectSources=', '-p:NuGetAudit=false', '-p:NativePackageIncludeRoadmap=false', '--verbosity', 'diagnostic')
    if (-not $Restore) { $arguments += '--no-restore' }
    $build = Run-DotNet $Name $arguments
    $keys = @(@('selectedview.baml','nativeview.baml','resources.baml') + @($ExtraKey | Where-Object { $_ }) | Sort-Object)
    $phase = [pscustomobject]@{ Name = $Name; BuildExitCode = $build.ExitCode; Log = $build.Log
        Sources = @(Snapshot-Files @(Get-ChildItem -LiteralPath $source -File -Recurse | ForEach-Object FullName) $source)
        Native = Native-Snapshot $Selected; BamlKeys = $keys; SmokeChecks = 0; TemplateChecks = 0; PreparationReused = $Reuse }
    $result.Phases += $phase
    $brush = if ($ExtraKey) { 'FF8844CC' } else { 'none' }
    $dll = Join-Path $artifacts 'bin/NativePackageSmoke/release/NativePackageSmoke.dll'
    $smoke = Run-DotNet ($Name + '-smoke') @($dll, ('--baml-keys=' + ($keys -join ',')), "--extra-brush=$brush")
    if (([IO.File]::ReadAllText($smoke.Log)).Trim() -cne 'Native package smoke: 13 checks passed.') { throw 'Unexpected membership smoke check count.' }
    $phase.SmokeChecks = 13
    $templateArgs = @($dll, '--template-type')
    if ('Resources.xaml' -cnotin $Selected) { $templateArgs += '--stock-dictionary' }
    $templates = Run-DotNet ($Name + '-templates') $templateArgs
    if (([IO.File]::ReadAllText($templates.Log)).Trim() -cne 'Native template type inference: 6 checks passed.') { throw 'Unexpected template check count.' }
    $phase.TemplateChecks = 6
    $message = if ($Reuse) { "WXSG native preparation is unchanged; reused $($Selected.Count) prepared pages." } else { "WXSG native preparation completed for $($Selected.Count) pages." }
    if (-not ([IO.File]::ReadAllText($build.Log)).Contains($message)) { throw 'Unexpected native preparation reuse result.' }
    # The integrated SDK build, rather than the prepass, retires old FileWrites.
    # Preserve their inventory in result.json before rejecting unexpected retention.
    if ($phase.Native.StaleFiles.Count) { throw 'Successful SDK build retained obsolete native files; inspect this phase StaleFiles.' }
    Assert-Same $phase.Native.ExpectedFileWrites $phase.Native.FileWrites 'SDK FileWrites retains incorrect native membership.'
    return $phase
}
function Set-Page([string]$OldName, [string]$NewName, [string]$Compile = 'true') {
    $xml = Read-Xml $project
    $matches = @($xml.SelectNodes('/Project/ItemGroup/Page') | Where-Object { $_.GetAttribute('Include') -ceq $OldName })
    if ($matches.Count -ne 1) { throw "Expected one Page $OldName." }
    if ($NewName) { $matches[0].SetAttribute('Include', $NewName); $matches[0].SetAttribute('TypedXamlCompile', $Compile) }
    else { [void]$matches[0].ParentNode.RemoveChild($matches[0]) }
    $xml.Save($project)
}
function Set-Extra([string]$Name) {
    $xml = [Xml.XmlDocument]::new(); $xml.LoadXml($nativeOriginal)
    if ($Name) {
        $node = $xml.CreateElement('ResourceDictionary', 'http://schemas.microsoft.com/winfx/2006/xaml/presentation')
        $node.SetAttribute('Source', $Name)
        [void]$xml.SelectSingleNode('//*[local-name()="ResourceDictionary.MergedDictionaries"]').AppendChild($node)
        $xml.DocumentElement.SetAttribute('Background', '{DynamicResource ExtraBrush}')
    }
    $xml.Save($nativePath)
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
    $resourcesPath = Join-Path $source 'Resources.xaml'
    $nativePath = Join-Path $source 'NativeView.xaml'
    $resourceOriginal = [IO.File]::ReadAllText($resourcesPath)
    $nativeOriginal = [IO.File]::ReadAllText($nativePath)
    $baseline = Build-Phase '01-baseline' @('SelectedView.xaml','Resources.xaml') -Restore $true
    $assets = Get-Content -LiteralPath (Join-Path $artifacts 'obj/NativePackageSmoke/project.assets.json') -Raw | ConvertFrom-Json
    if ($assets.libraries.PSObject.Properties.Name -notcontains "$packageId/$version" -or
        @($assets.packageFolders.PSObject.Properties.Name).Count -ne 1 -or
        [IO.Path]::GetFullPath(@($assets.packageFolders.PSObject.Properties.Name)[0]).TrimEnd('\','/') -ine $packages.TrimEnd('\','/')) { throw 'Unexpected package version or fallback cache.' }

    New-Item -ItemType Directory -Path (Join-Path $source 'Extras') | Out-Null
    $additional = Join-Path $source 'Extras/Additional.xaml'
    [IO.File]::WriteAllText($additional, '<ResourceDictionary><SolidColorBrush x:Key="ExtraBrush" Color="#FF8844CC" /></ResourceDictionary>', [Text.UTF8Encoding]::new($false))
    $xml = Read-Xml $project
    $page = $xml.CreateElement('Page'); $page.SetAttribute('Include', 'Extras/Additional.xaml'); $page.SetAttribute('TypedXamlCompile', 'true')
    [void]$xml.SelectSingleNode('/Project/ItemGroup[Page]').AppendChild($page); $xml.Save($project)
    Set-Extra 'Extras/Additional.xaml'
    $null = Build-Phase '02-add' @('SelectedView.xaml','Resources.xaml','Extras/Additional.xaml') 'extras/additional.baml'

    $renamed = Join-Path $source 'Extras/Renamed.xaml'
    foreach ($path in @($additional,$renamed)) {
        if (-not [IO.Path]::GetFullPath($path).StartsWith($source + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Rename escaped the copied source.' }
    }
    Move-Item -LiteralPath $additional -Destination $renamed
    Set-Page 'Extras/Additional.xaml' 'Extras/Renamed.xaml'
    Set-Extra 'Extras/Renamed.xaml'
    $null = Build-Phase '03-rename' @('SelectedView.xaml','Resources.xaml','Extras/Renamed.xaml') 'extras/renamed.baml'

    Remove-Item -LiteralPath $renamed
    Set-Page 'Extras/Renamed.xaml' ''
    Set-Extra ''
    $null = Build-Phase '04-remove' @('SelectedView.xaml','Resources.xaml')

    $stock = $resourceOriginal.Replace('<ResourceDictionary>', '<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:models="clr-namespace:Wxsg.NativePackageSmoke.Models">').
        Replace('<SmokeModel ', '<models:SmokeModel ').Replace('{x:Type SmokeModel}', '{x:Type models:SmokeModel}').Replace(' x:DataType="SmokeModel"', '').
        Replace('{x:TypeExtension SmokeModel}', '{x:TypeExtension models:SmokeModel}').Replace('{wx:Bind Name, Mode=OneWay}', '{Binding Name, Mode=OneWay}')
    [IO.File]::WriteAllText($resourcesPath, $stock, [Text.UTF8Encoding]::new($false))
    $null = Read-Xml $resourcesPath
    Set-Page 'Resources.xaml' 'Resources.xaml' 'false'
    $null = Build-Phase '05-resources-optout' @('SelectedView.xaml')

    [IO.File]::WriteAllText($resourcesPath, $resourceOriginal, [Text.UTF8Encoding]::new($false))
    Set-Page 'Resources.xaml' 'Resources.xaml' 'true'
    $optin = Build-Phase '06-resources-optin' @('SelectedView.xaml','Resources.xaml')
    $unchanged = Build-Phase '07-no-change' @('SelectedView.xaml','Resources.xaml') -Reuse $true
    Assert-Same $optin.Native $unchanged.Native 'No-change native publication/state/inventory changed.'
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
Write-Host 'Native membership: 7 phases passed.'
