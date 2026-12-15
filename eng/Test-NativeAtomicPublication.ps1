#requires -Version 7.0
# Exercise retention, retry, and reuse through the installed WPF build task.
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
$viewFactory = 'Wxsg_NativePackageSmoke_SelectedView.native-bindings.g.cs'
function Publication-Snapshot([string[]]$ExpectedPages) {
    $folders = @(Get-ChildItem -LiteralPath (Join-Path $artifacts 'obj/NativePackageSmoke') -Filter wxsg -Recurse -Directory |
        Where-Object { $_.Parent.Parent.Name -eq 'NativePackageSmoke' })
    if ($folders.Count -ne 1) { throw 'Expected one current Native intermediate root.' }
    $pub = Read-WxsgPublication $folders[0].FullName
    if ($pub.Version -ne 2) { throw 'This acceptance requires the committed v2 publication protocol.' }
    $pages = @($pub.Document.SelectNodes('/NativeOutputs/Page'))
    $sources = @($pub.Document.SelectNodes('/NativeOutputs/Source'))
    $factories = @($pub.Document.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]"))
    Assert-Same @($ExpectedPages | Sort-Object) @($pages | ForEach-Object { $_.GetAttribute('TargetPath') } | Sort-Object) 'Unexpected current prepared pages.'
    $factoryNames = @($factories | ForEach-Object { [IO.Path]::GetFileName($_.GetAttribute('Path')) })
    $resourceFactories = @($factoryNames -cmatch '^__WXSG_NativeResource_[0-9A-F]+\.native-bindings\.g\.cs$')
    if ($factoryNames.Count -ne 2 -or $viewFactory -cnotin $factoryNames -or $resourceFactories.Count -ne 1) {
        throw 'Expected binding factories for SelectedView.xaml and the typed template in Resources.xaml.'
    }
    foreach ($page in $pages) {
        $name = $page.GetAttribute('TargetPath'); $namespaceOnly = if ($name -eq 'SelectedView.xaml') { 'false' } else { 'true' }
        if ($page.GetAttribute('OriginalPath') -ine (Join-Path $source $name) -or $page.GetAttribute('PhysicalTargetPath') -cne $name -or
            $page.GetAttribute('SourceItemGroup') -cne 'Page' -or $page.GetAttribute('NamespaceOnly') -cne $namespaceOnly) { throw 'Publication page identity changed.' }
    }
    $declared = @(@($pages | ForEach-Object { $_.GetAttribute('Path') }) + @($sources | ForEach-Object { $_.GetAttribute('Path') }) + @($pub.ContextPath,$pub.InputsPath) | Sort-Object -Unique)
    Assert-Same $declared @($pub.DependencyFiles | Sort-Object) 'Current File coverage must equal Page/Source paths and the context pair.'
    $roots = @($pub.Root,(Join-Path $pub.StorageRoot 'native-content'))
    $disk = @($roots | ForEach-Object { Get-ChildItem -LiteralPath $_ -Recurse -File } | ForEach-Object FullName | Sort-Object -Unique)
    $fileList = Join-Path (Split-Path $pub.StorageRoot) 'NativePackageSmoke.csproj.FileListAbsolute.txt'
    $writes = @([IO.File]::ReadAllLines($fileList) | Where-Object {
        $path = $_; @($roots | Where-Object { $path.StartsWith($_ + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
    } | Sort-Object -Unique)
    Assert-Same @($pub.OwnedFiles | Sort-Object) $writes 'SDK FileWrites must name the current owned publication only.'
    [pscustomobject]@{ ManifestPath = $pub.ManifestPath; Root = $pub.Root; StorageRoot = $pub.StorageRoot
        InputSignature = $pub.InputSignature; RecordPaths = $pub.RecordPaths; Pages = $pages.Count
        OwnedPaths = $pub.OwnedFiles; DependencyPaths = $pub.DependencyFiles
        Owned = @(Snapshot-Files $pub.OwnedFiles $pub.StorageRoot)
        Dependencies = @(Snapshot-Files $pub.DependencyFiles $pub.StorageRoot)
        Factories = $factoryNames
        Disk = @(Snapshot-Files $disk $pub.StorageRoot)
        UnreferencedContent = @(Snapshot-Files @($disk | Where-Object { $_.StartsWith($roots[1] + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -and $_ -notin $pub.DependencyFiles }) $pub.StorageRoot)
        FileWrites = $writes }
}
function Invoke-Build([string]$Name, [bool]$Restore = $false) {
    Write-Host $Name; $log = Join-Path $OutputRoot ($Name + '.log')
    $arguments = @('build',$project,'-c','Release','-f','net10.0-windows','--artifacts-path',$artifacts,
        "-p:WxsgPackageVersion=$version","-p:WxsgPackageId=$packageId","-p:RestorePackagesPath=$packages","-p:RestoreConfigFile=$config","-p:RestoreSources=$feed",
        '-p:RestoreFallbackFolders=','-p:RestoreAdditionalProjectFallbackFolders=','-p:RestoreAdditionalProjectSources=','-p:NuGetAudit=false','-p:UseSharedCompilation=false','--verbosity','diagnostic')
    if (-not $Restore) { $arguments += '--no-restore' }
    & dotnet @arguments *> $log
    [pscustomobject]@{ ExitCode = $LASTEXITCODE; Log = $log }
}
function Build-Success([string]$Name,[string[]]$Pages,[bool]$Restore = $false,[bool]$Reuse = $false) {
    $build = Invoke-Build $Name $Restore
    if ($build.ExitCode -ne 0) { throw "$Name failed; see $($build.Log)." }
    $phase = [pscustomobject]@{ Name = $Name; BuildExitCode = $build.ExitCode; Log = $build.Log
        Sources = @(Snapshot-Files @(Get-ChildItem -LiteralPath $source -Recurse -File | ForEach-Object FullName) $source)
        Publication = Publication-Snapshot $Pages; SmokeChecks = 0; PreparationReused = $Reuse }
    $result.Phases += $phase
    $smokeLog = Join-Path $OutputRoot ($Name + '-smoke.log')
    & dotnet (Join-Path $artifacts 'bin/NativePackageSmoke/release/NativePackageSmoke.dll') *> $smokeLog
    if ($LASTEXITCODE -ne 0 -or ([IO.File]::ReadAllText($smokeLog)).Trim() -cne 'Native package smoke: 12 checks passed.') { throw "Unexpected smoke result; see $smokeLog." }
    $phase.SmokeChecks = 12
    $message = if ($Reuse) { "WXSG native preparation is unchanged; reused $($Pages.Count) prepared pages." } else { "WXSG native preparation completed for $($Pages.Count) pages." }
    if (-not ([IO.File]::ReadAllText($build.Log)).Contains($message)) { throw "$Name expected $message See $($build.Log)." }
    return $phase
}
function Publication-Deltas($Before,$After) {
    foreach ($file in $Before) {
        $current = @($After | Where-Object Path -eq $file.Path)
        if (-not $current.Count) { [pscustomobject]@{ Change = 'Missing'; Path = $file.Path; Before = $file; After = $null } }
        elseif ($file.SHA256 -cne $current[0].SHA256 -or $file.Length -ne $current[0].Length -or $file.UtcTicks -ne $current[0].UtcTicks) {
            [pscustomobject]@{ Change = 'Changed'; Path = $file.Path; Before = $file; After = $current[0] }
        }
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
    $baseline = Build-Success '01-baseline' @('SelectedView.xaml','Resources.xaml') -Restore $true
    $assets = Get-Content -LiteralPath (Join-Path $artifacts 'obj/NativePackageSmoke/project.assets.json') -Raw | ConvertFrom-Json
    if ($assets.libraries.PSObject.Properties.Name -notcontains "$packageId/$version" -or
        @($assets.packageFolders.PSObject.Properties.Name).Count -ne 1 -or
        [IO.Path]::GetFullPath(@($assets.packageFolders.PSObject.Properties.Name)[0]).TrimEnd('\','/') -ine $packages.TrimEnd('\','/')) { throw 'Unexpected package version or fallback cache.' }
    $selected = Join-Path $source 'SelectedView.xaml'; $original = [IO.File]::ReadAllText($selected)
    if ([regex]::Matches($original,[regex]::Escape('Count > 0')).Count -ne 1) { throw 'Expected one expression to edit.' }
    [IO.File]::WriteAllText($selected,$original.Replace('Count > 0','Count >=1'),[Text.UTF8Encoding]::new($false))
    # Cross the file batch threshold with identical content in distinct logical pages.
    $extraPages = @(1..128 | ForEach-Object { 'Extra{0:D3}.xaml' -f $_ })
    $expectedPages = @('SelectedView.xaml','Resources.xaml') + $extraPages
    foreach ($extra in $extraPages) {
        [IO.File]::WriteAllText((Join-Path $source $extra),'<ResourceDictionary><SolidColorBrush x:Key="PublicationAccent" Color="#FF8844CC" /></ResourceDictionary>',[Text.UTF8Encoding]::new($false))
    }
    $xml = Read-Xml $project; $page = $xml.CreateElement('Page'); $page.SetAttribute('Include','Extra*.xaml'); $page.SetAttribute('TypedXamlCompile','true')
    [void]$xml.SelectSingleNode('/Project/ItemGroup[Page]').AppendChild($page); $xml.Save($project)

    $ordinal = 0UL
    foreach ($record in $baseline.Publication.RecordPaths) {
        $match = [regex]::Match([IO.Path]::GetFileName($record),'^publication_([0-9A-F]{16})\.xml$')
        if (-not $match.Success) { throw 'Invalid enumerated publication ordinal.' }
        $value = [Convert]::ToUInt64($match.Groups[1].Value,16); if ($value -gt $ordinal) { $ordinal = $value }
    }
    if ($ordinal -eq [ulong]::MaxValue) { throw 'Publication ordinal exhausted.' }
    $name = 'publication_' + ($ordinal + 1UL).ToString('X16',[Globalization.CultureInfo]::InvariantCulture) + '.xml'
    $blocker = [IO.Path]::GetFullPath((Join-Path $baseline.Publication.Root $name))
    if (-not $blocker.StartsWith($baseline.Publication.Root + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($blocker) -cne $name -or (Test-Path -LiteralPath $blocker)) { throw 'Invalid or occupied task-owned commit blocker path.' }
    [void][IO.Directory]::CreateDirectory($blocker)
    try {
        $build = Invoke-Build '02-blocked-commit'
        $diskPaths = @(@($baseline.Publication.Root,(Join-Path $baseline.Publication.StorageRoot 'native-content')) |
            ForEach-Object { Get-ChildItem -LiteralPath $_ -Recurse -File } | ForEach-Object FullName | Sort-Object -Unique)
        $disk = @(Snapshot-Files $diskPaths $baseline.Publication.StorageRoot)
        $afterOwned = @($disk | Where-Object { $_.Path -in $baseline.Publication.Owned.Path })
        $deltas = @(Publication-Deltas $baseline.Publication.Owned $afterOwned)
        $current = $null; $readError = $null
        try { $current = Read-WxsgPublication $baseline.Publication.StorageRoot } catch { $readError = $_.Exception.ToString() }
        $logText = [IO.File]::ReadAllText($build.Log)
        $errors = @([regex]::Matches($logText,'(?m)^.*:\s+error(?:\s+[A-Za-z]+[0-9]+)?\s*:[^\r\n]+') | ForEach-Object Value | Sort-Object -Unique)
        # The build task reports a coded diagnostic for the underlying Windows error.
        $collisionMessages = @(80,183 | ForEach-Object { [ComponentModel.Win32Exception]::new($_).Message })
        $commitErrors = @($errors | Where-Object {
            $line = $_
            $line -match ':\s+error TX0306:' -and ($collisionMessages | Where-Object { $line.Contains($_) })
        })
        $unreferenced = @($disk | Where-Object { $_.Path.StartsWith('native-content' + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -and $_.Path -notin $baseline.Publication.Dependencies.Path })
        $phase = [pscustomobject]@{ Name = '02-blocked-commit'; BuildExitCode = $build.ExitCode; Log = $build.Log; Blocker = $blocker
            BeforeManifest = $baseline.Publication.ManifestPath; AfterManifest = $(if ($current) { $current.ManifestPath } else { $null }); ReadError = $readError
            Before = $baseline.Publication.Owned; After = $afterOwned; Deltas = $deltas; UnreferencedContent = $unreferenced
            Errors = $errors; CommitErrors = $commitErrors; BlockerRemoved = $false
            RetentionPassed = ($current -and $current.Version -eq 2 -and $current.ManifestPath -ceq $baseline.Publication.ManifestPath -and $deltas.Count -eq 0) }
        $result.Phases += $phase; Save-Receipt
        if ($build.ExitCode -eq 0 -or -not $commitErrors.Count -or -not $unreferenced.Count) { throw 'Expected a genuine I/O failure at NativePublicationStore.Commit.' }
        if (-not $phase.RetentionPassed) { throw 'Blocked commit changed the current publication or its previously owned files; inspect Deltas.' }
    } finally {
        $full = [IO.Path]::GetFullPath($blocker)
        if (-not $full.StartsWith($baseline.Publication.Root + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($full) -cne $name) { throw 'Refusing to remove an unowned blocker.' }
        if (Test-Path -LiteralPath $full) {
            if (([IO.File]::GetAttributes($full) -band [IO.FileAttributes]::ReparsePoint) -ne 0 -or @([IO.Directory]::EnumerateFileSystemEntries($full)).Count) { throw 'Refusing to remove a nonempty or redirected blocker.' }
            [IO.Directory]::Delete($full,$false)
        }
        if ($phase) { $phase.BlockerRemoved = $true }
    }

    # A retry must also tolerate an I/O failure in the middle of the object batch.
    $objects = @($unreferenced | Where-Object { $_.Path -like '*.xaml' })
    if ($objects.Count -lt $extraPages.Count) { throw 'The failed commit did not stage the full page batch.' }
    $locked = Join-Path $baseline.Publication.StorageRoot $objects[64].Path
    $handle = [IO.File]::Open($locked, 'Open', 'Read', 'None')
    try {
        $batch = Invoke-Build '02b-locked-object'
        if ($batch.ExitCode -eq 0 -or !(Select-String -LiteralPath $batch.Log -Pattern ('error TX0306:.*' + [regex]::Escape([IO.Path]::GetFileName($locked))) -Quiet)) {
            throw 'Expected the locked object to cause a Native publication failure.'
        }
    } finally { $handle.Dispose() }
    $retained = Read-WxsgPublication $baseline.Publication.StorageRoot
    if ($retained.ManifestPath -cne $baseline.Publication.ManifestPath) { throw 'A failed batch replaced the previous publication.' }
    Assert-Same $baseline.Publication.Owned @(Snapshot-Files $retained.OwnedFiles $retained.StorageRoot) 'A failed batch modified the previous publication.'

    $retry = Build-Success '03-retry' $expectedPages
    $changedFactories = @($retry.Publication.Dependencies | Where-Object {
        $candidate = $_; $logical = [IO.Path]::GetFileName($candidate.Path)
        $before = @($baseline.Publication.Dependencies | Where-Object { [IO.Path]::GetFileName($_.Path) -ceq $logical })
        $logical -in $retry.Publication.Factories -and $before.Count -eq 1 -and $candidate.SHA256 -cne $before[0].SHA256
    })
    if ($retry.Publication.ManifestPath -cne $blocker -or
        $retry.Publication.InputSignature -ceq $baseline.Publication.InputSignature -or
        $changedFactories.Count -ne 1 -or [IO.Path]::GetFileName($changedFactories[0].Path) -cne $viewFactory) {
        throw 'Retry must publish at the previously blocked path with the edited view factory.'
    }
    $reuse = Build-Success '04-reuse' $expectedPages -Reuse $true
    Assert-Same $retry.Publication $reuse.Publication 'Unchanged retry publication was not reusable.'

    $model = Join-Path $source 'SmokeModel.cs'; $beforeModel = @(Snapshot-Files @($model) $source)[0]
    (Get-Item -LiteralPath $model).LastWriteTimeUtc = (Get-Item -LiteralPath $model).LastWriteTimeUtc.AddSeconds(2)
    $afterModel = @(Snapshot-Files @($model) $source)[0]
    if ($beforeModel.SHA256 -cne $afterModel.SHA256 -or $beforeModel.Length -ne $afterModel.Length -or $afterModel.UtcTicks -ne $beforeModel.UtcTicks + 20000000L) { throw 'Metadata probe must change only the source timestamp by two seconds.' }
    $touch = Build-Success '05-source-metadata-touch' $expectedPages -Reuse $true
    Assert-Same $reuse.Publication $touch.Publication 'A timestamp-only source save changed the publication.'
    $touch | Add-Member NoteProperty MetadataOnlyTouch ([pscustomobject]@{ Before = $beforeModel; After = $afterModel })

    # A same-length source edit must invalidate preparation even if the timestamp is restored.
    # Change whitespace between C# tokens so generated bindings should stay byte-identical.
    $bytes = [IO.File]::ReadAllBytes($model)
    $space = [Array]::IndexOf($bytes, [byte]32)
    if ($space -lt 0) { throw 'Expected a space in the C# fixture.' }
    $bytes[$space] = 9
    [IO.File]::WriteAllBytes($model, $bytes)
    [IO.File]::SetLastWriteTimeUtc($model, [DateTime]::new($afterModel.UtcTicks, [DateTimeKind]::Utc))
    $edited = @(Snapshot-Files @($model) $source)[0]
    if ($edited.SHA256 -ceq $afterModel.SHA256 -or $edited.Length -ne $afterModel.Length -or $edited.UtcTicks -ne $afterModel.UtcTicks) {
        throw 'Content probe must change source bytes while preserving length and timestamp.'
    }
    $edit = Build-Success '06-same-metadata-edit' $expectedPages
    if ($edit.Publication.ManifestPath -ceq $touch.Publication.ManifestPath -or $edit.Publication.InputSignature -ceq $touch.Publication.InputSignature) {
        throw 'Changed source bytes did not create a new publication and input signature.'
    }
    Assert-Same $touch.Publication.Dependencies $edit.Publication.Dependencies 'A whitespace edit rewrote immutable dependencies.'
    $editReuse = Build-Success '07-edit-reuse' $expectedPages -Reuse $true
    Assert-Same $edit.Publication $editReuse.Publication 'The publication after a source edit was not reusable.'
    $result.Passed = $true
} catch { $result.Failure = $_.Exception.Message; throw }
finally {
    if ($originals) { $result.MaintainedFixtureUnchanged = (($originals | ConvertTo-Json -Depth 8 -Compress) -ceq (@(Snapshot-Files @($names | ForEach-Object { Join-Path $fixture $_ }) $fixture) | ConvertTo-Json -Depth 8 -Compress)) }
    if ($protected) { $result.ProtectedInputsUnchanged = (($protected | ConvertTo-Json -Depth 8 -Compress) -ceq (@(Snapshot-Files @((Join-Path $VerificationRoot 'result.json'),$archive,$cachedArchive,$config) $VerificationRoot) | ConvertTo-Json -Depth 8 -Compress)) }
    if ($result.MaintainedFixtureUnchanged -ne $true -or $result.ProtectedInputsUnchanged -ne $true) { $result.Passed = $false; if (-not $result.Failure) { $result.Failure = 'Original fixture or verified inputs changed.' } }
    Save-Receipt; Pop-Location
    foreach ($name in $environmentNames) { [Environment]::SetEnvironmentVariable($name,$previous[$name],'Process') }
}
if (-not $result.Passed) { throw $result.Failure }
Write-Host "Native atomic publication passed ($($result.Phases.Count) recorded phases)."
