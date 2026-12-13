#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [ValidateSet('Terminate','Cancel','Boundary','Timeout')][string]$Mode = 'Terminate'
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
if ($Mode -eq 'Boundary') { $names += 'NativePublicationBoundary.targets' }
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
$cacheId = $packageId.ToLowerInvariant()
$cacheVersion = $version.ToLowerInvariant()
$cachedArchive = Join-Path $packages "$cacheId/$cacheVersion/$cacheId.$cacheVersion.nupkg"
if (-not (Test-Path -LiteralPath $cachedArchive) -or
    (Get-FileHash -LiteralPath $cachedArchive -Algorithm SHA256).Hash -cne $packageHash) {
    throw 'The verified cache must already contain the exact package; no download fallback is allowed.'
}
$verifiedRoots = @(Get-ChildItem -LiteralPath (Join-Path $VerificationRoot 'smoke/obj/NativePackageSmoke') -Filter wxsg -Recurse -Directory |
    Where-Object { $_.Parent.Parent.Name -eq 'NativePackageSmoke' })
if ($verifiedRoots.Count -ne 1) { throw 'Expected one verified smoke publication.' }
$verifiedPublication = Read-WxsgPublication $verifiedRoots[0].FullName
$expectedSourceNames = @($verifiedPublication.Document.SelectNodes('/NativeOutputs/Source') |
    ForEach-Object { [IO.Path]::GetFileName($_.GetAttribute('Path')) } | Sort-Object)
New-Item -ItemType Directory -Path $OutputRoot | Out-Null
$source = Join-Path $OutputRoot 'source'
$artifacts = Join-Path $OutputRoot 'artifacts'
New-Item -ItemType Directory -Path $source | Out-Null
$scope = switch ($Mode) {
    'Boundary' { 'Abrupt termination of installed MSBuild before WPF markup compilation, followed by both build recovery and Clean of an unconsumed publication.' }
    'Cancel' { 'MSBuild scheduler cancellation with cooperative Native exit and Windows job fallback.' }
    'Terminate' { 'Intentional Native peer-generator/preparation process termination.' }
    'Timeout' { 'Native compiler timeout during installed-package peer generation.' }
}
$result = [ordered]@{ Passed = $false; VerificationRoot = $VerificationRoot; PackageVersion = $version
    PackagePath = $archive; PackageSHA256 = $packageHash; OfflineFeed = $feed; ReusedPackages = $packages
    SourceRoot = $source; Mode = $Mode; AnyCleanupKill = $false; Scope = $scope
    Processes = @(); Phases = @(); Failure = $null; Published = $false }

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
function Publication-Snapshot([string[]]$ExpectedPages,[switch]$BeforeSdkConsumption) {
    $folders = @(Get-ChildItem -LiteralPath (Join-Path $artifacts 'obj/NativePackageSmoke') -Filter wxsg -Recurse -Directory |
        Where-Object { $_.Parent.Parent.Name -eq 'NativePackageSmoke' })
    if ($folders.Count -ne 1) { throw 'Expected one current Native intermediate root.' }
    $pub = Read-WxsgPublication $folders[0].FullName
    if ($pub.Version -ne 2) { throw 'This acceptance requires the committed v2 publication protocol.' }
    $pages = @($pub.Document.SelectNodes('/NativeOutputs/Page'))
    $sources = @($pub.Document.SelectNodes('/NativeOutputs/Source'))
    $factories = @($pub.Document.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]"))
    Assert-Same @($ExpectedPages | Sort-Object) @($pages | ForEach-Object { $_.GetAttribute('TargetPath') } | Sort-Object) 'Unexpected current prepared pages.'
    $factoryNames = @($factories | ForEach-Object { [IO.Path]::GetFileName($_.GetAttribute('Path')) } | Sort-Object)
    $sourceNames = @($sources | ForEach-Object { [IO.Path]::GetFileName($_.GetAttribute('Path')) } | Sort-Object)
    Assert-Same $expectedSourceNames $sourceNames 'Generated source membership differs from the verified SDK build.'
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
    if (-not $BeforeSdkConsumption) {
        Assert-Same @($pub.OwnedFiles | Sort-Object) $writes 'SDK FileWrites must name the current owned publication only.'
    }
    [pscustomobject]@{ ManifestPath = $pub.ManifestPath; Root = $pub.Root; StorageRoot = $pub.StorageRoot
        InputSignature = $pub.InputSignature; RecordPaths = $pub.RecordPaths; Pages = $pages.Count
        OwnedPaths = $pub.OwnedFiles; DependencyPaths = $pub.DependencyFiles
        Owned = @(Snapshot-Files $pub.OwnedFiles $pub.StorageRoot)
        Dependencies = @(Snapshot-Files $pub.DependencyFiles $pub.StorageRoot)
        Factories = $factoryNames
        Disk = @(Snapshot-Files $disk $pub.StorageRoot)
        UnreferencedContent = @(Snapshot-Files @($disk | Where-Object { $_.StartsWith($roots[1] + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -and $_ -notin $pub.DependencyFiles }) $pub.StorageRoot)
        FileWrites = $writes; FileListPath = $fileList }
}
$children = [Collections.Generic.List[object]]::new()
function Save-Receipt { $result | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json') }
function Start-Owned([string]$Name,[string[]]$Arguments) {
    $start = [Diagnostics.ProcessStartInfo]::new(); $start.FileName = $dotnet; $start.WorkingDirectory = $repo
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true; $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::new(); $process.StartInfo = $start
    $outPath = Join-Path $OutputRoot ($Name + '.log'); $errPath = Join-Path $OutputRoot ($Name + '.stderr.log')
    $outStream = [IO.File]::Open($outPath,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    $errStream = [IO.File]::Open($errPath,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    try { if (-not $process.Start()) { throw 'Owned process did not start.' } }
    catch { $outStream.Dispose(); $errStream.Dispose(); $process.Dispose(); throw }
    $summary = [pscustomobject]@{ Name = $Name; ProcessId = $process.Id; StartTimeUtcTicks = $process.StartTime.ToUniversalTime().Ticks
        Arguments = $Arguments; Stdout = $outPath; Stderr = $errPath; ExitCode = $null; IntentionalKill = $false; CleanupKilled = $false }
    $child = [pscustomobject]@{ Process = $process; Summary = $summary; OutStream = $outStream; ErrStream = $errStream
        OutCopy = $process.StandardOutput.BaseStream.CopyToAsync($outStream); ErrCopy = $process.StandardError.BaseStream.CopyToAsync($errStream); Closed = $false }
    $children.Add($child); $result.Processes += $summary
    return $child
}
function Stop-Owned($Child,[switch]$Intentional) {
    if ($Child.Closed -or $Child.Process.HasExited) {
        if ($Intentional) { throw 'The owned process exited before intentional termination.' }
        return
    }
    if ($Child.Process.StartTime.ToUniversalTime().Ticks -ne $Child.Summary.StartTimeUtcTicks) { throw 'Owned process start identity changed.' }
    if (-not $Intentional) { $result.AnyCleanupKill = $true; $Child.Summary.CleanupKilled = $true }
    $Child.Process.Kill($true)
    if ($Intentional) { $Child.Summary.IntentionalKill = $true }
}
function Finish-Owned($Child,[int]$Seconds = 180) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    while (-not $Child.Process.WaitForExit(500)) { if ([DateTime]::UtcNow -ge $deadline) { Stop-Owned $Child; throw 'Owned process exceeded its bounded wait.' } }
    $Child.Summary.ExitCode = $Child.Process.ExitCode
    try {
        foreach ($copy in @($Child.OutCopy,$Child.ErrCopy)) { if (-not $copy.Wait(10000)) { throw 'Owned process log capture timed out.' }; [void]$copy.GetAwaiter().GetResult() }
    } finally { $Child.OutStream.Dispose(); $Child.ErrStream.Dispose(); $Child.Process.Dispose(); $Child.Closed = $true }
    return $Child.Summary
}
function Build-Arguments([bool]$Restore = $false) {
    $arguments = @('build',$project,'-c','Release','-f','net10.0-windows','--artifacts-path',$artifacts,'--disable-build-servers','-m:1','-nr:false','-p:UseSharedCompilation=false',
        "-p:WxsgPackageVersion=$version","-p:WxsgPackageId=$packageId","-p:RestorePackagesPath=$packages","-p:RestoreConfigFile=$config","-p:RestoreSources=$feed",
        '-p:RestoreFallbackFolders=','-p:RestoreAdditionalProjectFallbackFolders=','-p:RestoreAdditionalProjectSources=','-p:NuGetAudit=false','--verbosity','diagnostic')
    if (-not $Restore) { $arguments += '--no-restore' }
    return $arguments
}
function Build-Success([string]$Name,[bool]$Restore = $false,[bool]$Reuse = $false,[string]$ExpectedBrush) {
    $build = Finish-Owned (Start-Owned $Name (Build-Arguments $Restore))
    if ($build.ExitCode -ne 0) { throw "$Name failed; see $($build.Stdout)." }
    $phase = [pscustomobject]@{ Name = $Name; Build = $build; Sources = @(Snapshot-Files @($names | ForEach-Object { Join-Path $source $_ }) $source); Publication = Publication-Snapshot @('SelectedView.xaml','Resources.xaml'); SmokeChecks = 0; PreparationReused = $Reuse }
    $result.Phases += $phase
    $smokeArguments = @((Join-Path $artifacts 'bin/NativePackageSmoke/release/NativePackageSmoke.dll'))
    $checks = 12
    if ($ExpectedBrush) {
        $smokeArguments += @('--baml-keys=selectedview.baml,nativeview.baml,resources.baml',"--extra-brush=$ExpectedBrush")
        $checks = 13
        $phase | Add-Member -NotePropertyName ExpectedBamlExtraBrush -NotePropertyValue $ExpectedBrush
    }
    $smoke = Finish-Owned (Start-Owned ($Name + '-smoke') $smokeArguments)
    if ($smoke.ExitCode -ne 0 -or ([IO.File]::ReadAllText($smoke.Stdout)).Trim() -cne "Native package smoke: $checks checks passed.") {
        throw "The detached package smoke failed. See $($smoke.Stdout)."
    }
    $phase.SmokeChecks = $checks
    $message = if ($Reuse) { 'WXSG native preparation is unchanged; reused 2 prepared pages.' } else { 'WXSG native preparation completed for 2 pages.' }
    if (-not ([IO.File]::ReadAllText($build.Stdout)).Contains($message)) { throw 'Unexpected Native preparation reuse result.' }
    return $phase
}
function Cim-Process([int]$ProcessId) {
    $matches = @(Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$ProcessId" -ErrorAction Stop)
    if ($matches.Count -ne 1) { throw 'Expected one live process for identity verification.' }
    return $matches[0]
}
function Verify-Pause($Build,$Signal,[string]$ExpectedPhase,$Previous) {
    if ($Build.Process.HasExited -or $Build.Process.StartTime.ToUniversalTime().Ticks -ne $Build.Summary.StartTimeUtcTicks) { throw 'The owned build is no longer live.' }
    if ($Signal.Phase -cne $ExpectedPhase -or [IO.Path]::GetFullPath([string]$Signal.CompilerAssembly) -ine $nativeCli -or
        [string]$Signal.GeneratorModuleVersionId -ine $generatorMvid) { throw 'Pause signal compiler/generator/phase identity differs.' }
    $nativeProcess = [Diagnostics.Process]::GetProcessById([int]$Signal.ProcessId)
    try {
        # Retain the same process handle from identity verification through exit.
        $nativeHandle = $nativeProcess.SafeHandle
        if ($nativeHandle.IsInvalid -or $nativeHandle.IsClosed -or $nativeProcess.HasExited -or
            $nativeProcess.StartTime.ToUniversalTime().Ticks -ne [long]$Signal.StartTimeUtcTicks) {
            throw 'Native process handle or start identity differs from the signal.'
        }
        $row = Cim-Process $nativeProcess.Id
        if ([IO.Path]::GetFullPath([string]$row.ExecutablePath) -ine $dotnet -or
            [string]$row.CommandLine -notmatch [regex]::Escape($nativeCli)) { throw 'Signalled process is not the installed dotnet Native CLI.' }
        $manifestMatch = [regex]::Matches([string]$row.CommandLine,'"(?<path>[^"\r\n]+native\.inputs\.xml)"')
        if ($manifestMatch.Count -ne 1) { throw 'Expected one actual staged request on the Native command line.' }
        $staged = [IO.Path]::GetFullPath($manifestMatch[0].Groups['path'].Value)
        if (-not $staged.StartsWith((Join-Path $Previous.StorageRoot 'native-staging') + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'Native request escaped this build staging root.' }
        $request = Read-Xml $staged
        if ([IO.Path]::GetFullPath($request.NativeCompilation.ProjectDirectory) -ine $source -or
            @($request.SelectNodes('/NativeCompilation/Analyzers/Item') | Where-Object { $_.GetAttribute('Path') -ieq $generatorDll }).Count -ne 1 -or
            @($request.SelectNodes('/NativeCompilation/AdditionalFiles/Item') | Where-Object { $_.GetAttribute('Path') -ieq $gate }).Count -ne 1 -or
            @($request.SelectNodes('/NativeCompilation/Sources/Item') | Where-Object { $_.GetAttribute('Path') -ieq (Join-Path $source 'SmokeModel.cs') }).Count -ne 1 -or
            @($request.SelectNodes('/NativeCompilation/Pages/Item') | Where-Object { $_.GetAttribute('Path') -ieq $selected }).Count -ne 1) { throw 'Actual staged request does not belong to the copied fixture/gate/analyzer.' }
        $snapshotNamespace = 'urn:typed-xaml:native-input-snapshot'
        $snapshotInputs = [ordered]@{
            Pages = $selected
            ContextPages = $selected
            Sources = Join-Path $source 'SmokeModel.cs'
            AdditionalFiles = $gate
            AnalyzerConfigs = Join-Path (Split-Path $Previous.StorageRoot) 'NativePackageSmoke.GeneratedMSBuildEditorConfig.editorconfig'
        }
        $snapshotProof = foreach ($group in $snapshotInputs.Keys) {
            $path = $snapshotInputs[$group]
            $items = @($request.SelectNodes("/NativeCompilation/$group/Item") | Where-Object { $_.GetAttribute('Path') -ieq $path })
            $digest = (Get-FileHash -LiteralPath $path).Hash
            if ($items.Count -ne 1 -or $items[0].GetAttribute('NativeInputSHA256', $snapshotNamespace) -cne $digest) {
                throw "Actual staged $group input did not carry its expected compiler snapshot digest."
            }
            [pscustomobject]@{ Group = $group; Path = $path; SHA256 = $digest }
        }
        $lineage = @(); $current = $row; $lastStart = [long]$Signal.StartTimeUtcTicks
        for ($depth = 0; $depth -lt 32; $depth++) {
            $handle = [Diagnostics.Process]::GetProcessById([int]$current.ProcessId)
            try { $ticks = $handle.StartTime.ToUniversalTime().Ticks; if ($handle.HasExited -or $ticks -gt $lastStart) { throw 'Process lineage is no longer live or has reused an identity.' } }
            finally { $handle.Dispose() }
            $lineage += [pscustomobject]@{ ProcessId = [int]$current.ProcessId; ParentProcessId = [int]$current.ParentProcessId; StartTimeUtcTicks = $ticks; ExecutablePath = $current.ExecutablePath; CommandLine = $current.CommandLine }
            if ([int]$current.ProcessId -eq $Build.Summary.ProcessId) { break }
            $lastStart = $ticks; $current = Cim-Process ([int]$current.ParentProcessId)
        }
        if ($lineage[-1].ProcessId -ne $Build.Summary.ProcessId -or $lineage[-1].StartTimeUtcTicks -ne $Build.Summary.StartTimeUtcTicks -or
            [string]$lineage[-1].CommandLine -notmatch [regex]::Escape($project)) { throw 'Native CLI ancestry does not reach the exact owned build.' }
        if ((Get-FileHash -LiteralPath $nativeCli).Hash -cne $nativeHash -or (Get-FileHash -LiteralPath $generatorDll).Hash -cne $generatorHash) { throw 'Verified host/generator bytes changed.' }
        $proof = [pscustomobject]@{ Signal = $Signal; Lineage = $lineage; StagedRequest = $staged; StagedDirectory = [IO.Path]::GetDirectoryName($staged); StagedRequestSHA256 = (Get-FileHash -LiteralPath $staged).Hash
            CompilerSHA256 = $nativeHash; GeneratorSHA256 = $generatorHash; GeneratorModuleVersionId = $generatorMvid
            SnapshotInputs = @($snapshotProof) }
        return [pscustomobject]@{ Process = $nativeProcess; Proof = $proof }
    } catch { $nativeProcess.Dispose(); throw }
}
function Interrupt-Build([string]$Name,[bool]$WholeTree,$Previous,$PreviousSources,[int]$TimeoutSeconds = 0) {
    $currentSource = @(Snapshot-Files @($selected) $source)[0]
    $previousSource = @($PreviousSources | Where-Object Path -eq 'SelectedView.xaml')
    if ($previousSource.Count -ne 1 -or $previousSource[0].SHA256 -ceq $currentSource.SHA256) { throw 'Interruption must target a changed valid copied XAML input.' }
    $signalPath = Join-Path $gates ($Name + '.signal.json'); $releasePath = Join-Path $gates ($Name + '.release')
    if ((Test-Path -LiteralPath $signalPath) -or (Test-Path -LiteralPath $releasePath)) { throw 'Interruption signal/release paths must be unique.' }
    [IO.File]::WriteAllLines($gate,[string[]]@($Name,$signalPath,$releasePath),[Text.UTF8Encoding]::new($false))
    $arguments = @(Build-Arguments)
    $timeoutInputs = $null
    if ($TimeoutSeconds) {
        $arguments += "-p:TypedXamlCompilerTimeoutSeconds=$TimeoutSeconds"
        $timeoutInputs = @(Snapshot-Files (@($names | ForEach-Object { Join-Path $source $_ }) + @($gate)) $OutputRoot)
    }
    $build = Start-Owned $Name $arguments; $observed = $null
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(90)
        while (-not (Test-Path -LiteralPath $signalPath -PathType Leaf)) {
            if ($build.Process.HasExited) { $finished = Finish-Owned $build; throw "Owned build exited before its Native pause; see $($finished.Stdout)." }
            if ([DateTime]::UtcNow -ge $deadline) { throw 'Native pause was not observed within 90 seconds.' }
            Start-Sleep -Milliseconds 100
        }
        $signal = Get-Content -LiteralPath $signalPath -Raw | ConvertFrom-Json
        $observed = Verify-Pause $build $signal $Name $Previous
        $beforeKill = Publication-Snapshot @('SelectedView.xaml','Resources.xaml')
        Assert-Same $Previous $beforeKill 'The paused request published before the intentional interruption.'
        $scope = if ($TimeoutSeconds) { 'Package task timeout while the Native peer generator is paused' }
            else { 'Peer-generator/preparation termination before candidate publication' }
        $phase = [pscustomobject]@{ Name = $Name; Scope = $scope; WholeBuildTree = $WholeTree
            Ownership = $observed.Proof; PreviousSelectedSource = $previousSource[0]; CurrentSelectedSource = $currentSource; Gate = [IO.File]::ReadAllText($gate); Before = $Previous; AtPause = $beforeKill; After = $null; Build = $build.Summary; NativeExited = $false; RetentionPassed = $false; StagedDirectorySurvived = $null; StagedFilesAfter = @() }
        if ($TimeoutSeconds) {
            $phase | Add-Member -NotePropertyName CompilerTimeoutSeconds -NotePropertyValue $TimeoutSeconds
            $phase | Add-Member -NotePropertyName InputsUnchanged -NotePropertyValue $false
        }
        $result.Phases += $phase; Save-Receipt
        if ($observed.Process.HasExited -or $observed.Process.StartTime.ToUniversalTime().Ticks -ne [long]$signal.StartTimeUtcTicks -or $build.Process.HasExited) { throw 'Owned processes stopped being live before interruption.' }
        if ($TimeoutSeconds) {
            $finished = Finish-Owned $build ($TimeoutSeconds + 20)
            if (-not $observed.Process.WaitForExit(15000)) { throw 'The packaged timeout did not stop the signalled Native compiler.' }
        } else {
            if ($WholeTree) { Stop-Owned $build -Intentional } else { $observed.Process.Kill() }
            if (-not $observed.Process.WaitForExit(15000)) { throw 'The signalled Native host did not exit after interruption.' }
            $finished = Finish-Owned $build 30
        }
        $phase.NativeExited = $true
        $phase.Build = $finished
        $phase.StagedDirectorySurvived = Test-Path -LiteralPath $observed.Proof.StagedDirectory -PathType Container
        if ($phase.StagedDirectorySurvived) { $phase.StagedFilesAfter = @(Snapshot-Files @(Get-ChildItem -LiteralPath $observed.Proof.StagedDirectory -Recurse -File | ForEach-Object FullName) $observed.Proof.StagedDirectory) }
        $after = Publication-Snapshot @('SelectedView.xaml','Resources.xaml'); $phase.After = $after
        $phase.RetentionPassed = (($Previous | ConvertTo-Json -Depth 12 -Compress) -ceq ($after | ConvertTo-Json -Depth 12 -Compress)); Save-Receipt
        if ($finished.ExitCode -eq 0 -or -not $phase.RetentionPassed) { throw 'Interrupted build succeeded or changed the last-good publication/owned files.' }
        if ($TimeoutSeconds) {
            $buildOutput = [IO.File]::ReadAllText($finished.Stdout) + [IO.File]::ReadAllText($finished.Stderr)
            $diagnostic = "error TX0306: The Native compiler did not finish within $TimeoutSeconds seconds."
            if (-not $buildOutput.Contains($diagnostic, [StringComparison]::Ordinal) -or
                $buildOutput.Contains('Native interruption test was not released within 120 seconds.', [StringComparison]::Ordinal) -or
                $phase.StagedDirectorySurvived -or $result.AnyCleanupKill -or (Test-Path -LiteralPath $releasePath)) {
                throw 'The packaged compiler timeout did not report TX0306 and remove its stage without external intervention.'
            }
            $afterInputs = @(Snapshot-Files @($timeoutInputs | ForEach-Object { Join-Path $OutputRoot $_.Path }) $OutputRoot)
            Assert-Same $timeoutInputs $afterInputs 'The compiler timeout modified the copied fixture or its pause request.'
            $phase.InputsUnchanged = $true
        } elseif (-not $WholeTree) {
            $buildOutput = [IO.File]::ReadAllText($finished.Stdout) + [IO.File]::ReadAllText($finished.Stderr)
            if ($buildOutput -notmatch '\berror TX0306: Native preparation failed with exit code -?\d+\.' -or $phase.StagedDirectorySurvived) {
                throw 'Child termination did not report the actual Native task failure and retire its private request stage.'
            }
        }
        return $phase
    } finally {
        try { if (-not $build.Closed) { Stop-Owned $build; $null = Finish-Owned $build 30 } }
        finally {
            if ($observed) {
                try { if (-not $observed.Process.HasExited -and $observed.Process.StartTime.ToUniversalTime().Ticks -eq [long]$observed.Proof.Signal.StartTimeUtcTicks) { $result.AnyCleanupKill = $true; $observed.Process.Kill(); if (-not $observed.Process.WaitForExit(15000)) { throw 'Owned Native host cleanup timed out.' } } }
                finally { $observed.Process.Dispose() }
            }
        }
    }
}
function Interrupt-PublicationBoundary([string]$Name,[string]$Boundary,$Previous) {
    $signalPath = Join-Path $OutputRoot ($Name + '.signal.txt')
    $nonce = [Guid]::NewGuid().ToString('N')
    $argsForBuild = (Build-Arguments) + @("-p:TypedXamlBoundaryPhase=$Boundary",
        "-p:TypedXamlBoundarySignal=$signalPath","-p:TypedXamlBoundaryNonce=$nonce")
    $assembly = Join-Path $artifacts 'bin/NativePackageSmoke/release/NativePackageSmoke.dll'
    $sdkPaths = @($assembly,$Previous.FileListPath)
    $sdkSnapshot = @(Snapshot-Files $sdkPaths $artifacts)
    $build = Start-Owned $Name $argsForBuild
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(60)
        while (-not (Test-Path -LiteralPath $signalPath -PathType Leaf)) {
            if ($build.Process.HasExited) {
                $finished = Finish-Owned $build
                throw "Owned build exited before the Native target boundary. See $($finished.Stdout)."
            }
            if ([DateTime]::UtcNow -ge $deadline) { throw "Timed out waiting for the $Boundary Native target boundary." }
            Start-Sleep -Milliseconds 50
        }
        $signal = [IO.File]::ReadAllLines($signalPath)
        if ($signal.Count -ne 6 -or $signal[0] -cne $Boundary -or $signal[1] -cne $nonce -or
            $signal[2] -ine $project -or $signal[3].TrimEnd('\','/') -ine (Split-Path $Previous.StorageRoot) -or
            $signal[4] -cne [string]$build.Summary.ProcessId -or $signal[5] -cne [string]$build.Summary.StartTimeUtcTicks) {
            throw 'The pause does not belong to the exact owned MSBuild process and intermediate directory.'
        }
        $committed = $Boundary -ceq 'After'
        $atPause = Publication-Snapshot @('SelectedView.xaml','Resources.xaml') -BeforeSdkConsumption:$committed
        if ($committed) {
            Require-NewFactory $Previous $atPause
            if ($Previous.ManifestPath -notin $atPause.RecordPaths -or
                (@($atPause.RecordPaths | Sort-Object)[-1]) -ine $atPause.ManifestPath) {
                throw 'The newest complete publication must coexist with the previously consumed record at the pause.'
            }
            Assert-Same $Previous.FileWrites $atPause.FileWrites 'The SDK must still track the previously consumed publication.'
            Assert-Same $Previous.Owned @(Snapshot-Files $Previous.OwnedPaths $Previous.StorageRoot) 'Preparation changed the previously consumed publication on disk.'
        } else {
            Assert-Same $Previous $atPause 'The old publication must remain current before the Native target.'
        }
        Assert-Same $sdkSnapshot @(Snapshot-Files $sdkPaths $artifacts) 'MSBuild changed final SDK output before the pause.'
        if ($build.Process.HasExited -or $build.Process.StartTime.ToUniversalTime().Ticks -ne $build.Summary.StartTimeUtcTicks) {
            throw 'The verified owned build stopped before termination.'
        }
        Stop-Owned $build -Intentional
        $finished = Finish-Owned $build 30
        if ($finished.ExitCode -ne -1) { throw "Expected the Windows forced termination exit code, received $($finished.ExitCode)." }
        $afterKill = Publication-Snapshot @('SelectedView.xaml','Resources.xaml') -BeforeSdkConsumption:$committed
        Assert-Same $atPause $afterKill 'Publication changed during abrupt MSBuild termination.'
        Assert-Same $sdkSnapshot @(Snapshot-Files $sdkPaths $artifacts) 'The terminated build changed final SDK output.'
        $phase = [pscustomobject]@{
            Name = $Name; Boundary = $Boundary; Signal = $signal; Build = $finished
            PublicationBeforeBuild = $Previous; PublicationAtPause = $atPause; PublicationAfterKill = $afterKill
            PriorSdkOutputs = $sdkSnapshot; PriorSdkOutputsRetained = $true
        }
        $result.Phases += $phase
        Save-Receipt
        return $phase
    } finally {
        if (-not $build.Closed) { Stop-Owned $build; $null = Finish-Owned $build 30 }
    }
}

function Cancel-Build([string]$Name,$Previous,$PreviousSources,[switch]$WaitAfterCancellation) {
    $currentSource = @(Snapshot-Files @($selected) $source)[0]
    $previousSource = @($PreviousSources | Where-Object Path -eq 'SelectedView.xaml')
    if ($previousSource.Count -ne 1 -or $previousSource[0].SHA256 -ceq $currentSource.SHA256) { throw 'Cancellation must target a changed valid copied XAML input.' }
    $signalPath = Join-Path $gates ($Name + '.signal.json'); $releasePath = Join-Path $gates ($Name + '.release')
    $commandPath = Join-Path $gates ($Name + '.command.json')
    $initializedPath = $commandPath + '.initialized.json'; $requestedPath = $commandPath + '.requested.json'
    $completedPath = $commandPath + '.completed.json'; $errorPath = $commandPath + '.error.json'
    $taskStartedPath = $commandPath + '.task-started.json'; $taskFinishedPath = $commandPath + '.task-finished.json'; $engineCanceledPath = $commandPath + '.engine-canceled.json'
    $cooperativePath = $signalPath + '.canceled'
    $managedExitPath = $signalPath + '.managed-exit'
    $managedExitWritingPath = $managedExitPath + '.writing'
    foreach ($path in @($signalPath,$releasePath,$commandPath,$initializedPath,$requestedPath,$completedPath,$errorPath,$taskStartedPath,$taskFinishedPath,$engineCanceledPath,$cooperativePath,$managedExitPath,$managedExitWritingPath)) {
        if (Test-Path -LiteralPath $path) { throw 'Cancellation control/receipt paths must be fresh.' }
    }
    $request = @($Name,$signalPath,$releasePath)
    if ($WaitAfterCancellation) { $request += 'wait-after-cancellation' }
    [IO.File]::WriteAllLines($gate,[string[]]$request,[Text.UTF8Encoding]::new($false))
    $arguments = @(Build-Arguments) + @("-logger:Wxsg.NativeCancellationLogger.CancellationLogger,$loggerDll;$commandPath")
    $build = Start-Owned $Name $arguments; $observed = $null; $phase = $null; $pauseClock = $null; $pauseObservedUtcTicks = $null
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(90)
        while (-not ((Test-Path -LiteralPath $signalPath -PathType Leaf) -and (Test-Path -LiteralPath $initializedPath -PathType Leaf) -and (Test-Path -LiteralPath $taskStartedPath -PathType Leaf))) {
            if (-not $pauseClock -and (Test-Path -LiteralPath $signalPath -PathType Leaf)) { $pauseClock = [Diagnostics.Stopwatch]::StartNew(); $pauseObservedUtcTicks = [DateTime]::UtcNow.Ticks }
            if ($pauseClock -and $pauseClock.Elapsed.TotalSeconds -ge 30) { throw 'Logger readiness exceeded 30 seconds after observing the Native pause.' }
            if (Test-Path -LiteralPath $errorPath) { throw ('Cancellation logger failed before arming: ' + [IO.File]::ReadAllText($errorPath)) }
            if ($build.Process.HasExited) { $finished = Finish-Owned $build; throw "Build exited before cancellation readiness; see $($finished.Stdout)." }
            if ([DateTime]::UtcNow -ge $deadline) { throw 'Native pause and logger initialization were not observed within 90 seconds.' }
            Start-Sleep -Milliseconds 100
        }
        if (-not $pauseClock) { $pauseClock = [Diagnostics.Stopwatch]::StartNew(); $pauseObservedUtcTicks = [DateTime]::UtcNow.Ticks }
        $signal = Get-Content -LiteralPath $signalPath -Raw | ConvertFrom-Json
        $observed = Verify-Pause $build $signal $Name $Previous

        if ($signal.WaitAfterCancellation -isnot [bool] -or $signal.WaitAfterCancellation -ne $WaitAfterCancellation.IsPresent) {
            throw 'The paused peer did not confirm the requested cancellation mode.'
        }
        $initialized = Get-Content -LiteralPath $initializedPath -Raw | ConvertFrom-Json
        if ([int]$initialized.ProcessId -ne $build.Summary.ProcessId -or [long]$initialized.StartTimeUtcTicks -ne $build.Summary.StartTimeUtcTicks -or
            [string]$initialized.LoggerModuleVersionId -ine $loggerMvid -or $initialized.SameEngineAssemblyReference -ne $true -or
            -not [IO.Path]::IsPathFullyQualified([string]$initialized.BuildAssemblyPath) -or
            [Reflection.AssemblyName]::GetAssemblyName([string]$initialized.BuildAssemblyPath).Name -cne 'Microsoft.Build' -or
            (Get-FileHash -LiteralPath $loggerDll).Hash -cne $loggerHash) { throw 'Logger identity, build identity or same-engine BuildManager proof failed.' }
        $taskStarted = Get-Content -LiteralPath $taskStartedPath -Raw | ConvertFrom-Json
        if ($taskStarted.TaskName -cnotin @('WxsgPrepareNativeXaml','XamlToCSharpGenerator.Build.Tasks.WxsgPrepareNativeXaml') -or [int]$taskStarted.ProcessId -ne $build.Summary.ProcessId -or [long]$taskStarted.TimestampUtcTicks -le 0) { throw 'The actual Native MSBuild task did not provide its start receipt.' }
        $atPause = Publication-Snapshot @('SelectedView.xaml','Resources.xaml')
        Assert-Same $Previous $atPause 'The paused request published before scheduler cancellation.'
        $cancellationMode = if ($WaitAfterCancellation) { 'JobFallback' } else { 'Cooperative' }
        $phase = [pscustomobject]@{ Name = $Name; Scope = 'BuildManager.CancelAllSubmissions during Native peer-generator preparation'
            CancellationMode = $cancellationMode; NativeExitCode = $null; CooperativeExit = $false
            ManagedExitObserved = $false; JobFallbackObserved = $false
            Ownership = $observed.Proof; LoggerInitialized = $initialized; TaskStarted = $taskStarted; TaskFinished = $null; EngineCanceled = $null; Command = $null; CommandSHA256 = $null; Requested = $null; Completed = $null
            Before = $Previous; AtPause = $atPause; After = $null; Build = $build.Summary
            PeerCancellationObserved = $false
            PreviousSelectedSource = $previousSource[0]; CurrentSelectedSource = $currentSource
            NativeExited = $false; RetentionPassed = $false; StagedDirectorySurvived = $null; ElapsedMilliseconds = $null; PauseObservedUtcTicks = $pauseObservedUtcTicks; PauseToApprovalMilliseconds = $null; ExternalKillUsed = $false }
        $result.Phases += $phase; Save-Receipt
        if ($observed.Process.HasExited -or $build.Process.HasExited -or (Test-Path -LiteralPath $releasePath)) { throw 'Cancellation prerequisites stopped being live or were released.' }
        $command = [ordered]@{ SchemaVersion = 1; Phase = $Name; BuildProcessId = $build.Summary.ProcessId
            BuildStartTimeUtcTicks = $build.Summary.StartTimeUtcTicks; NativeProcessId = [int]$signal.ProcessId
            NativeStartTimeUtcTicks = [long]$signal.StartTimeUtcTicks; SignalPath = $signalPath
            SignalSHA256 = (Get-FileHash -LiteralPath $signalPath -Algorithm SHA256).Hash
            StagedRequestPath = $observed.Proof.StagedRequest; CompilerAssembly = $nativeCli; GeneratorModuleVersionId = $generatorMvid }
        $phase.Command = $command
        $pending = $commandPath + '.pending'; [IO.File]::WriteAllText($pending,($command | ConvertTo-Json),[Text.UTF8Encoding]::new($false))
        if ($pauseClock.Elapsed.TotalSeconds -ge 30) { throw 'Ownership/readiness proof exceeded 30 seconds after the Native pause; cancellation was not armed.' }
        $elapsed = [Diagnostics.Stopwatch]::StartNew(); [IO.File]::Move($pending,$commandPath)
        $phase.PauseToApprovalMilliseconds = $pauseClock.ElapsedMilliseconds
        if ($phase.PauseToApprovalMilliseconds -ge 30000) { throw 'Atomic command approval exceeded the bounded pause-to-approval interval.' }
        $phase.CommandSHA256 = (Get-FileHash -LiteralPath $commandPath -Algorithm SHA256).Hash
        while (-not ($build.Process.HasExited -and $observed.Process.HasExited -and
                     (Test-Path -LiteralPath $cooperativePath -PathType Leaf) -and
                     (Test-Path -LiteralPath $completedPath -PathType Leaf) -and
                     (Test-Path -LiteralPath $engineCanceledPath -PathType Leaf) -and
                     (Test-Path -LiteralPath $taskFinishedPath -PathType Leaf))) {
            if (Test-Path -LiteralPath $errorPath) { throw ('Cancellation logger failed: ' + [IO.File]::ReadAllText($errorPath)) }
            if ($elapsed.Elapsed.TotalSeconds -ge 30) { throw 'Scheduler cancellation did not stop the owned build and Native host within 30 seconds.' }
            Start-Sleep -Milliseconds 100
        }
        if (Test-Path -LiteralPath $errorPath) { throw ('Cancellation logger reported an error: ' + [IO.File]::ReadAllText($errorPath)) }
        $phase.ElapsedMilliseconds = $elapsed.ElapsedMilliseconds; $phase.NativeExited = $true
        $phase.NativeExitCode = $observed.Process.ExitCode
        if ($phase.ElapsedMilliseconds -ge 30000) { throw 'Cancellation completion was not observed within the 30-second deadline.' }
        $engineCanceled = Get-Content -LiteralPath $engineCanceledPath -Raw | ConvertFrom-Json
        $phase.EngineCanceled = $engineCanceled
        $taskFinished = Get-Content -LiteralPath $taskFinishedPath -Raw | ConvertFrom-Json
        $phase.TaskFinished = $taskFinished
        if ($taskFinished.TaskName -cne $taskStarted.TaskName -or $taskFinished.Succeeded -ne $false -or [int]$taskFinished.ProcessId -ne $build.Summary.ProcessId -or
            [long]$taskFinished.TimestampUtcTicks -lt [long]$taskStarted.TimestampUtcTicks) { throw 'The actual Native task did not finish unsuccessfully after cancellation.' }
        foreach ($contextName in @('TaskId','NodeId','ProjectContextId')) {
            if ([int]$taskStarted.$contextName -lt 0 -or [int]$taskFinished.$contextName -ne [int]$taskStarted.$contextName) { throw 'Native task start/finish engine context differs.' }
        }
        if ($engineCanceled.EventType -cne 'BuildCanceledEventArgs' -or [int]$engineCanceled.ProcessId -ne $build.Summary.ProcessId -or [long]$engineCanceled.TimestampUtcTicks -le 0) { throw 'The MSBuild engine did not report its own cancellation event.' }
        if ((Get-FileHash -LiteralPath $commandPath -Algorithm SHA256).Hash -cne $phase.CommandSHA256 -or (Get-FileHash -LiteralPath $signalPath -Algorithm SHA256).Hash -cne $command.SignalSHA256) { throw 'Approved cancellation command or Native signal bytes changed.' }
        $requested = Get-Content -LiteralPath $requestedPath -Raw | ConvertFrom-Json
        $completed = Get-Content -LiteralPath $completedPath -Raw | ConvertFrom-Json
        $phase.Requested = $requested; $phase.Completed = $completed
        foreach ($receipt in @($requested,$completed)) {
            if ($receipt.Phase -cne $Name -or [int]$receipt.ProcessId -ne $build.Summary.ProcessId -or
                [long]$receipt.StartTimeUtcTicks -ne $build.Summary.StartTimeUtcTicks -or [int]$receipt.NativeProcessId -ne [int]$signal.ProcessId -or
                [long]$receipt.NativeStartTimeUtcTicks -ne [long]$signal.StartTimeUtcTicks -or [long]$receipt.RequestedUtcTicks -le 0) { throw 'Scheduler cancellation receipt lost its exact process/phase identity.' }
        }
        if ($requested.Stage -cne 'requested' -or $completed.Stage -cne 'completed' -or
            [long]$completed.RequestedUtcTicks -ne [long]$requested.RequestedUtcTicks -or [long]$completed.CompletedUtcTicks -lt [long]$requested.RequestedUtcTicks) { throw 'Scheduler cancellation API receipts are incomplete or inconsistent.' }
        $phase.PeerCancellationObserved = (Test-Path -LiteralPath $cooperativePath -PathType Leaf) -and
            (Get-FileHash -LiteralPath $cooperativePath -Algorithm SHA256).Hash -ceq $command.SignalSHA256
        if (!$phase.PeerCancellationObserved) {
            throw 'The paused Native peer did not receive cancellation through its Roslyn token.'
        }
        $phase.ManagedExitObserved = (Test-Path -LiteralPath $managedExitPath -PathType Leaf) -and
            (Get-FileHash -LiteralPath $managedExitPath -Algorithm SHA256).Hash -ceq $command.SignalSHA256
        $phase.CooperativeExit = $phase.ManagedExitObserved -and $phase.NativeExitCode -eq 1
        $finished = Finish-Owned $build 5; $phase.Build = $finished
        if (([IO.File]::ReadAllText($finished.Stdout) + [IO.File]::ReadAllText($finished.Stderr)).Contains('not released within 120 seconds')) { throw 'The generator timed out naturally; this is not a scheduler-cancellation pass.' }
        $phase.StagedDirectorySurvived = Test-Path -LiteralPath $observed.Proof.StagedDirectory -PathType Container
        $after = Publication-Snapshot @('SelectedView.xaml','Resources.xaml'); $phase.After = $after
        $phase.RetentionPassed = (($Previous | ConvertTo-Json -Depth 12 -Compress) -ceq ($after | ConvertTo-Json -Depth 12 -Compress)); Save-Receipt
        if ($finished.ExitCode -eq 0 -or $phase.StagedDirectorySurvived -or -not $phase.RetentionPassed -or
            $result.AnyCleanupKill -or (Test-Path -LiteralPath $releasePath)) { throw 'Scheduler cancellation did not fail cleanly, retain old publication, remove its stage, and avoid external kill/release.' }
        if ($WaitAfterCancellation) {
            if ((Test-Path -LiteralPath $managedExitPath) -or (Test-Path -LiteralPath $managedExitWritingPath)) {
                throw 'The waiting Native peer should require job termination without entering managed process exit.'
            }
            $phase.JobFallbackObserved = $true
        }
        elseif (!$phase.CooperativeExit) {
            throw "The Native compiler did not produce a matching managed-exit receipt and exit code 1. Actual code: $($phase.NativeExitCode)."
        }
        Save-Receipt
        return $phase
    } finally {
        try { if (-not $build.Closed) { Stop-Owned $build; $null = Finish-Owned $build 30 } }
        finally {
            if ($observed) {
                try {
                    if (-not $observed.Process.HasExited -and $observed.Process.StartTime.ToUniversalTime().Ticks -eq [long]$observed.Proof.Signal.StartTimeUtcTicks) {
                        $result.AnyCleanupKill = $true; if ($phase) { $phase.ExternalKillUsed = $true }
                        $observed.Process.Kill(); if (-not $observed.Process.WaitForExit(15000)) { throw 'Failed-cancellation Native cleanup timed out.' }
                    }
                } finally { $observed.Process.Dispose() }
            }
        }
    }
}
function Require-NewFactory($Before,$After) {
    $changes = @($After.Dependencies | Where-Object { $candidate = $_; $name = [IO.Path]::GetFileName($candidate.Path)
        $old = @($Before.Dependencies | Where-Object { [IO.Path]::GetFileName($_.Path) -ceq $name })
        $name -in $After.Factories -and $old.Count -eq 1 -and $candidate.SHA256 -cne $old[0].SHA256 })
    if ($Before.ManifestPath -ceq $After.ManifestPath -or $Before.InputSignature -ceq $After.InputSignature -or -not $changes.Count) { throw 'Recovery did not publish a new record/signature and changed binding factory.' }
}
$environmentNames = @('TEMP','TMP','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH','NUGET_SCRATCH',
    'DOTNET_CLI_HOME','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','DOTNET_SKIP_FIRST_TIME_EXPERIENCE','DOTNET_CLI_TELEMETRY_OPTOUT','DOTNET_GENERATE_ASPNET_CERTIFICATE')
$previous = @{}
foreach ($name in $environmentNames) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
Push-Location $repo
try {
    foreach ($name in $names) { Copy-Item -LiteralPath (Join-Path $fixture $name) -Destination (Join-Path $source $name) }
    $originals = @(Snapshot-Files @($names | ForEach-Object { Join-Path $fixture $_ }) $fixture)
    Assert-Same @($originals | Select-Object Path,SHA256,Length) @(Snapshot-Files @($names | ForEach-Object { Join-Path $source $_ }) $source | Select-Object Path,SHA256,Length) 'Fixture copy is not byte-identical.'
    $result.OriginalFixture = $originals
    $protected = @(Snapshot-Files @((Join-Path $VerificationRoot 'result.json'), $archive, $cachedArchive, $config, $verifiedPublication.ManifestPath) $VerificationRoot)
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
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    New-Item -ItemType Directory -Path $env:TEMP,$env:NUGET_HTTP_CACHE_PATH,$env:NUGET_PLUGINS_CACHE_PATH,$env:NUGET_SCRATCH,$env:DOTNET_CLI_HOME | Out-Null
    $project = Join-Path $source 'NativePackageSmoke.csproj'
    $dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $nativeCli = Join-Path (Split-Path $cachedArchive) 'buildTransitive/native/net8.0/XamlToCSharpGenerator.Native.WPF.Compiler.dll'
    $zip = [IO.Compression.ZipFile]::OpenRead($archive); $packageProof = @()
    try {
        $buildFiles = if ($zip.GetEntry('build/XamlToCSharpGenerator.Build.WPF.targets')) {
            @("build/$packageId.targets", 'build/XamlToCSharpGenerator.Build.WPF.targets',
                'build/XamlToCSharpGenerator.Build.WPF.Native.targets')
        } else {
            @("buildTransitive/$packageId.targets", 'buildTransitive/XamlToCSharpGenerator.Build.WPF.Native.targets')
        }
        $toolFiles = @('buildTransitive/native/net8.0/XamlToCSharpGenerator.Native.WPF.Compiler.dll',
            'buildTransitive/tasks/net8.0/XamlToCSharpGenerator.Build.Tasks.dll')
        foreach ($relative in ($toolFiles + $buildFiles)) {
            $entry = $zip.GetEntry($relative); if (-not $entry) { throw "Verified archive lacks $relative." }
            $stream = $entry.Open(); $algorithm = [Security.Cryptography.SHA256]::Create()
            try { $hash = [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-','') } finally { $algorithm.Dispose(); $stream.Dispose() }
            $path = Join-Path (Split-Path $cachedArchive) $relative
            if ((Get-FileHash -LiteralPath $path).Hash -cne $hash) { throw 'Installed Native host/task/targets differ from the pinned archive.' }
            $packageProof += [pscustomobject]@{ Entry = $relative; Path = $path; SHA256 = $hash }
        }
    } finally { $zip.Dispose() }
    $protected += @(Snapshot-Files @($packageProof.Path + @($PSCommandPath,(Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1'))) $VerificationRoot)
    $result.ProtectedInputs = $protected
    $nativeHash = @($packageProof | Where-Object Path -eq $nativeCli)[0].SHA256
    if ([Reflection.AssemblyName]::GetAssemblyName($nativeCli).Name -cne 'XamlToCSharpGenerator.Native.WPF.Compiler') { throw 'Unexpected installed Native host assembly identity.' }
    $result.VerifiedPackageEntries = $packageProof
    if ($Mode -ne 'Boundary') {
        $generatorProject = Join-Path $repo 'tests/NativeInterruptionGenerator/NativeInterruptionGenerator.csproj'
        $generatorSources = @(Get-ChildItem -LiteralPath (Split-Path $generatorProject) -File | ForEach-Object FullName)
        $protected += @(Snapshot-Files $generatorSources $VerificationRoot)
        $result.ProtectedInputs = $protected
        $generatorArtifacts = Join-Path $OutputRoot 'generator'
        # The net8 test generator has dependencies beyond the net10 app smoke cache.
        $generatorPackages = Join-Path $generatorArtifacts 'packages'
        $generatorBuild = Finish-Owned (Start-Owned 'generator-build' @('build',$generatorProject,'-c','Release','-f','net8.0','--artifacts-path',$generatorArtifacts,'--disable-build-servers','-m:1','-nr:false','-p:UseSharedCompilation=false',
            "-p:RestorePackagesPath=$generatorPackages","-p:RestoreConfigFile=$config",'-p:RestoreFallbackFolders=','-p:RestoreAdditionalProjectFallbackFolders=','-p:RestoreAdditionalProjectSources=','-p:NuGetAudit=false','--verbosity','minimal'))
        if ($generatorBuild.ExitCode -ne 0) { throw "The maintained test generator failed to build. See $($generatorBuild.Stdout)." }
        $generatorDll = Join-Path $generatorArtifacts 'bin/NativeInterruptionGenerator/release/Wxsg.NativeInterruptionGenerator.dll'
        $generatorHash = (Get-FileHash -LiteralPath $generatorDll).Hash
        $generatorMvid = [Reflection.Assembly]::LoadFile($generatorDll).ManifestModule.ModuleVersionId.ToString('D')
        $generatorAssets = Get-Content -LiteralPath (Join-Path $generatorArtifacts 'obj/NativeInterruptionGenerator/project.assets.json') -Raw | ConvertFrom-Json
        if ($generatorAssets.libraries.PSObject.Properties.Name -notcontains 'Microsoft.CodeAnalysis.Common/5.6.0' -or @($generatorAssets.packageFolders.PSObject.Properties.Name).Count -ne 1 -or
            [IO.Path]::GetFullPath(@($generatorAssets.packageFolders.PSObject.Properties.Name)[0]).TrimEnd('\','/') -ine $generatorPackages) { throw 'Generator dependencies escaped the isolated cache or used a different Roslyn version.' }
        if ($Mode -eq 'Cancel') {
            $loggerProject = Join-Path $repo 'tests/NativeCancellationLogger/NativeCancellationLogger.csproj'
            $loggerSources = @(Get-ChildItem -LiteralPath (Split-Path $loggerProject) -File | ForEach-Object FullName)
            $protected += @(Snapshot-Files $loggerSources $VerificationRoot); $result.ProtectedInputs = $protected
            $loggerArtifacts = Join-Path $OutputRoot 'logger'
            $loggerBuild = Finish-Owned (Start-Owned 'logger-build' @('build',$loggerProject,'-c','Release','-f','net10.0','--artifacts-path',$loggerArtifacts,'--disable-build-servers','-m:1','-nr:false','-p:UseSharedCompilation=false',
                "-p:RestorePackagesPath=$packages","-p:RestoreConfigFile=$config","-p:RestoreSources=$feed",'-p:RestoreFallbackFolders=','-p:RestoreAdditionalProjectFallbackFolders=','-p:RestoreAdditionalProjectSources=','-p:NuGetAudit=false','--verbosity','minimal'))
            if ($loggerBuild.ExitCode -ne 0) { throw 'The test-only cancellation logger did not build.' }
            $loggerDll = Join-Path $loggerArtifacts 'bin/NativeCancellationLogger/release/Wxsg.NativeCancellationLogger.dll'
            if ([Reflection.AssemblyName]::GetAssemblyName($loggerDll).Name -cne 'Wxsg.NativeCancellationLogger') { throw 'Unexpected cancellation logger identity.' }
            $loggerHash = (Get-FileHash -LiteralPath $loggerDll).Hash
            $loggerMvid = [Reflection.Assembly]::LoadFile($loggerDll).ManifestModule.ModuleVersionId.ToString('D')
            $protected += @(Snapshot-Files @($loggerDll) $VerificationRoot); $result.ProtectedInputs = $protected
            $result.CancellationLogger = [pscustomobject]@{ Path = $loggerDll; SHA256 = $loggerHash; ModuleVersionId = $loggerMvid; Build = $loggerBuild }
        }
        $gates = Join-Path $OutputRoot 'gates'; [void][IO.Directory]::CreateDirectory($gates)
        $gate = Join-Path $gates 'wxsg-interruption.request'; [IO.File]::WriteAllText($gate,'',[Text.UTF8Encoding]::new($false))
        $xml = Read-Xml $project; $group = $xml.CreateElement('ItemGroup')
        foreach ($spec in @(@('Analyzer',$generatorDll),@('AdditionalFiles',$gate))) { $node = $xml.CreateElement($spec[0]); $node.SetAttribute('Include',$spec[1]); [void]$group.AppendChild($node) }
        [void]$xml.DocumentElement.AppendChild($group); $xml.Save($project)
        $result.Generator = [pscustomobject]@{ Path = $generatorDll; SHA256 = $generatorHash; ModuleVersionId = $generatorMvid; Build = $generatorBuild }
    }
    $baselineBrush = ''
    if ($Mode -eq 'Boundary') {
        $xml = Read-Xml $project
        $import = $xml.CreateElement('Import')
        $import.SetAttribute('Project','NativePublicationBoundary.targets')
        [void]$xml.DocumentElement.AppendChild($import)
        $xml.Save($project)

        $stockView = Join-Path $source 'NativeView.xaml'
        $view = [IO.File]::ReadAllText($stockView)
        $anchor = '<UserControl x:Class="Wxsg.NativePackageSmoke.NativeView"'
        if ([regex]::Matches($view, [regex]::Escape($anchor)).Count -ne 1) { throw 'Expected one stock WPF resource consumer.' }
        [IO.File]::WriteAllText($stockView, $view.Replace($anchor, $anchor + ' Background="{DynamicResource ExtraBrush}"'))
        $baselineBrush = 'none'
    }
    $baseline = Build-Success '01-baseline' -Restore $true -ExpectedBrush $baselineBrush
    $assets = Get-Content -LiteralPath (Join-Path $artifacts 'obj/NativePackageSmoke/project.assets.json') -Raw | ConvertFrom-Json
    if ($assets.libraries.PSObject.Properties.Name -notcontains "$packageId/$version" -or @($assets.packageFolders.PSObject.Properties.Name).Count -ne 1 -or
        [IO.Path]::GetFullPath(@($assets.packageFolders.PSObject.Properties.Name)[0]).TrimEnd('\','/') -ine $packages.TrimEnd('\','/')) { throw 'Smoke resolved an unexpected package/cache.' }
    $selected = Join-Path $source 'SelectedView.xaml'; $original = [IO.File]::ReadAllText($selected)
    if ([regex]::Matches($original,[regex]::Escape('Count > 0')).Count -ne 1) { throw 'Expected one expression to edit.' }
    [IO.File]::WriteAllText($selected,$original.Replace('Count > 0','Count >=1'),[Text.UTF8Encoding]::new($false))
    if ($Mode -eq 'Boundary') {
        $null = Interrupt-PublicationBoundary '02-before-native-target' 'Before' $baseline.Publication
        $first = Build-Success '03-before-commit-recovery' -ExpectedBrush 'none'
        Require-NewFactory $baseline.Publication $first.Publication

        [IO.File]::WriteAllText($selected,$original,[Text.UTF8Encoding]::new($false))
        $dictionary = Join-Path $source 'Resources.xaml'
        $resources = [IO.File]::ReadAllText($dictionary)
        $anchor = '<ResourceDictionary>'
        if ([regex]::Matches($resources, [regex]::Escape($anchor)).Count -ne 1) { throw 'Expected one resource dictionary to edit.' }
        $brush = '<SolidColorBrush x:Key="ExtraBrush" Color="#FF8844CC" />'
        [IO.File]::WriteAllText($dictionary,$resources.Replace($anchor, $anchor + [Environment]::NewLine + '  ' + $brush))
        $interrupted = Interrupt-PublicationBoundary '04-after-native-target' 'After' $first.Publication
        $committed = $interrupted.PublicationAfterKill
        $adopted = Build-Success '05-consume-committed-publication' -Reuse $true -ExpectedBrush 'FF8844CC'
        Assert-Same $committed.Owned $adopted.Publication.Owned 'Retry replaced the committed record or its immutable dependencies.'
        $retired = @($committed.FileWrites | Where-Object { $_ -notin $adopted.Publication.OwnedPaths })
        if (-not $retired.Count -or @($retired | Where-Object { Test-Path -LiteralPath $_ }).Count) {
            throw 'Successful SDK consumption did not retire the previous generation.'
        }
        $reuse = Build-Success '06-unchanged' -Reuse $true -ExpectedBrush 'FF8844CC'
        Assert-Same $adopted.Publication $reuse.Publication 'The recovered publication was not stable on an unchanged build.'

        [IO.File]::WriteAllText($selected,$original.Replace('Count > 0','Count >=1'),[Text.UTF8Encoding]::new($false))
        $interruptedClean = Interrupt-PublicationBoundary '07-after-native-target-before-clean' 'After' $reuse.Publication
        $unconsumed = $interruptedClean.PublicationAfterKill
        $untrackedDependencies = @($unconsumed.DependencyPaths | Where-Object { $_ -notin $unconsumed.FileWrites })
        if ($unconsumed.ManifestPath -in $unconsumed.FileWrites -or !$untrackedDependencies.Count) {
            throw 'The new Native record and at least one dependency must be absent from SDK FileWrites before Clean.'
        }

        $ownedBeforeClean = @($reuse.Publication.OwnedPaths + $unconsumed.OwnedPaths | Sort-Object -Unique)
        $sentinel = Join-Path $unconsumed.StorageRoot 'unowned-boundary-sibling.txt'
        [IO.File]::WriteAllText($sentinel,'Unowned by Native publication.',[Text.UTF8Encoding]::new($false))
        $sentinelBefore = @(Snapshot-Files @($sentinel) $unconsumed.StorageRoot)
        $cleanArguments = @(Build-Arguments -Restore $true)
        $cleanArguments[0] = 'clean'
        $clean = Finish-Owned (Start-Owned '08-clean-unconsumed-publication' $cleanArguments)
        $cleanPhase = [pscustomobject]@{
            Name = '08-clean-unconsumed-publication'; Clean = $clean
            PriorPublication = $reuse.Publication.ManifestPath; UnconsumedPublication = $unconsumed.ManifestPath
            UntrackedDependencies = $untrackedDependencies; OwnedPaths = $ownedBeforeClean
            PublicationsRetired = $false; UnownedSiblingPreserved = $false
        }
        $result.Phases += $cleanPhase
        if ($clean.ExitCode -ne 0 -or (Select-String -LiteralPath $clean.Stdout,$clean.Stderr -SimpleMatch 'MSB4018' -Quiet)) {
            throw "Clean failed after the committed interruption. See $($clean.Stdout)."
        }
        $retained = @($ownedBeforeClean | Where-Object { Test-Path -LiteralPath $_ })
        if ($retained.Count) { throw "Clean retained owned files: $($retained -join ', ')." }
        $appAssembly = Join-Path $artifacts 'bin/NativePackageSmoke/release/NativePackageSmoke.dll'
        if (Test-Path -LiteralPath $appAssembly) { throw 'Clean retained the previous WPF assembly.' }
        $cleanPhase.PublicationsRetired = $true
        Assert-Same $sentinelBefore @(Snapshot-Files @($sentinel) $unconsumed.StorageRoot) 'Clean changed the unowned sibling.'
        $cleanPhase.UnownedSiblingPreserved = $true

        $rebuilt = Build-Success '09-rebuild-after-interrupted-clean' -ExpectedBrush 'FF8844CC'
        Assert-Same $sentinelBefore @(Snapshot-Files @($sentinel) $rebuilt.Publication.StorageRoot) 'The rebuild changed the unowned sibling.'
    } elseif ($Mode -eq 'Cancel') {
        $null = Cancel-Build '02-scheduler-cancellation' $baseline.Publication $baseline.Sources
        $null = Cancel-Build '03-scheduler-cancellation-job-fallback' $baseline.Publication $baseline.Sources -WaitAfterCancellation
        [IO.File]::WriteAllText($gate,'',[Text.UTF8Encoding]::new($false))
        $recovered = Build-Success '04-cancellation-recovery'; Require-NewFactory $baseline.Publication $recovered.Publication
        $reuse = Build-Success '05-cancellation-reuse' -Reuse $true
        Assert-Same $recovered.Publication $reuse.Publication 'Scheduler-cancelled publication was not recoverable/reusable.'
    } elseif ($Mode -eq 'Timeout') {
        $null = Interrupt-Build '02-compiler-timeout' $false $baseline.Publication $baseline.Sources -TimeoutSeconds 30
        [IO.File]::WriteAllText($gate,'',[Text.UTF8Encoding]::new($false))
        $recovered = Build-Success '03-timeout-recovery'; Require-NewFactory $baseline.Publication $recovered.Publication
        $reuse = Build-Success '04-timeout-reuse' -Reuse $true
        Assert-Same $recovered.Publication $reuse.Publication 'The publication recovered after a compiler timeout was not reusable.'
    } else {
        $null = Interrupt-Build '02-native-child-termination' $false $baseline.Publication $baseline.Sources
        [IO.File]::WriteAllText($gate,'',[Text.UTF8Encoding]::new($false))
        $first = Build-Success '03-child-recovery'; Require-NewFactory $baseline.Publication $first.Publication
        $reuse = Build-Success '04-child-reuse' -Reuse $true; Assert-Same $first.Publication $reuse.Publication 'Recovered child-termination publication was not reusable.'
        [IO.File]::WriteAllText($selected,$original,[Text.UTF8Encoding]::new($false))
        $null = Interrupt-Build '05-owned-build-tree-termination' $true $first.Publication $first.Sources
        [IO.File]::WriteAllText($gate,'',[Text.UTF8Encoding]::new($false))
        $second = Build-Success '06-tree-recovery'; Require-NewFactory $first.Publication $second.Publication
        $reuse = Build-Success '07-tree-reuse' -Reuse $true; Assert-Same $second.Publication $reuse.Publication 'Recovered tree-termination publication was not reusable.'
    }
    $result.Passed = $true
} catch { $result.Failure = $_.Exception.Message; throw }
finally {
    try {
        $cleanupErrors = @()
        foreach ($child in $children) {
            try { if (-not $child.Closed) { Stop-Owned $child; $null = Finish-Owned $child 30 } }
            catch { $cleanupErrors += $_.Exception.ToString() }
        }
        $result.CleanupErrors = $cleanupErrors
        if ($result.AnyCleanupKill) { $result.Passed = $false; if (-not $result.Failure) { $result.Failure = 'A failed test needed external owned-process cleanup; this is not a successful cancellation/termination gate.' } }
        if ($cleanupErrors.Count) { $result.Passed = $false; if (-not $result.Failure) { $result.Failure = 'Owned process cleanup failed; see CleanupErrors.' } }
        try {
            $result.MaintainedFixtureUnchanged = (($originals | ConvertTo-Json -Depth 12 -Compress) -ceq (@(Snapshot-Files @($names | ForEach-Object { Join-Path $fixture $_ }) $fixture) | ConvertTo-Json -Depth 12 -Compress))
            $changed = @($protected | Where-Object { $path = [IO.Path]::GetFullPath($_.Path,$VerificationRoot); (Get-FileHash -LiteralPath $path).Hash -cne $_.SHA256 -or (Get-Item -LiteralPath $path).Length -ne $_.Length -or (Get-Item -LiteralPath $path).LastWriteTimeUtc.Ticks -ne $_.UtcTicks })
            $result.ProtectedInputsUnchanged = ($changed.Count -eq 0); $result.ChangedInputs = $changed
            if (-not $result.MaintainedFixtureUnchanged -or -not $result.ProtectedInputsUnchanged) { $result.Passed = $false; if (-not $result.Failure) { $result.Failure = 'Maintained or verified inputs changed.' } }
        } catch { $result.Passed = $false; $result.InputVerificationError = $_.Exception.ToString(); if (-not $result.Failure) { $result.Failure = 'Could not verify protected inputs during cleanup.' } }
    } finally {
        try { Save-Receipt }
        finally { Pop-Location; foreach ($name in $environmentNames) { [Environment]::SetEnvironmentVariable($name,$previous[$name],'Process') } }
    }
}

if (-not $result.Passed) { throw $result.Failure }
if ($Mode -eq 'Boundary') { Write-Host "Native publication boundary: $($result.Phases.Count) phases passed, including Clean and rebuild of an interrupted publication." }
elseif ($Mode -eq 'Cancel') { Write-Host 'Native host cancellation: 5 phases passed, including cooperative exit and Windows job fallback.' }
elseif ($Mode -eq 'Timeout') { Write-Host 'Native compiler timeout: 4 phases passed. The timed-out build preserved the prior publication and retry succeeded.' }
else { Write-Host 'Native host interruption: 7 phases passed; intentional preparation process termination only.' }
