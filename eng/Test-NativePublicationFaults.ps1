#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputRoot,
    [string]$PackageVerificationRoot,
    [string]$ScratchRoot = 'E:\TestSpace\typed-xaml-wpf'
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Native publication fault verification requires Windows.' }
if (-not [IO.Path]::IsPathFullyQualified($OutputRoot) -or -not [IO.Path]::IsPathFullyQualified($ScratchRoot)) {
    throw 'OutputRoot and ScratchRoot must be absolute.'
}
if (-not (Test-Path -LiteralPath $ScratchRoot -PathType Container)) {
    throw "The requested scratch directory is unavailable: $ScratchRoot"
}
$testSpace = (Resolve-Path -LiteralPath $ScratchRoot).ProviderPath.TrimEnd('\','/')
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot).TrimEnd('\','/')
if (-not $OutputRoot.StartsWith($testSpace + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'OutputRoot must be a task-owned directory beneath ScratchRoot.'
}
if (Test-Path -LiteralPath $OutputRoot) { throw 'Use a fresh OutputRoot; previous outputs are never overwritten.' }
for ($directory = [IO.DirectoryInfo]::new((Split-Path -Parent $OutputRoot)); $null -ne $directory; $directory = $directory.Parent) {
    if ($directory.Exists -and ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "The scratch directory contains a reparse-point ancestor: $($directory.FullName)"
    }
}
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$project = Join-Path $repo 'tests/NativePublicationHarness/NativePublicationHarness.csproj'
$config = Join-Path $repo 'NuGet.Config'
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')
$dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$artifacts = Join-Path $OutputRoot 'artifacts'
$logs = Join-Path $OutputRoot 'logs'
$packages = Join-Path $OutputRoot 'packages'
$worker = Join-Path $artifacts 'bin/NativePublicationHarness/release/NativePublicationHarness.dll'
[void][IO.Directory]::CreateDirectory($logs)
$children = [Collections.Generic.List[object]]::new()
$result = [ordered]@{
    Passed = $false; Published = $false
    Scope = 'Source-linked publication protocol fault harness, optionally followed by the installed retirement component; no WPF disable/Clean hook integration.'
    OutputRoot = $OutputRoot; Artifacts = $artifacts; Worker = $worker; Processes = @(); Cases = @()
    Failure = $null; CleanupErrors = @(); SourceInputsUnchanged = $false; InstalledRetirementPackage = $null
}

function Snapshot-Files([string[]]$Paths, [string]$RelativeTo) {
    @($Paths | Sort-Object -Unique | ForEach-Object {
        $item = Get-Item -LiteralPath $_
        [pscustomobject]@{ Path = [IO.Path]::GetRelativePath($RelativeTo, $item.FullName)
            SHA256 = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
            Length = $item.Length; UtcTicks = $item.LastWriteTimeUtc.Ticks }
    })
}
function Snapshot-SentinelTree([string]$Root) {
    $directories = @((Get-Item -LiteralPath $Root)) + @(Get-ChildItem -LiteralPath $Root -Recurse -Directory)
    [pscustomobject]@{
        Directories = @($directories | Sort-Object FullName | ForEach-Object {
            # Enumeration metadata can predate the already closed sentinel files.
            $fresh = [IO.DirectoryInfo]::new($_.FullName)
            $fresh.Refresh()
            [pscustomobject]@{ Path = [IO.Path]::GetRelativePath($Root, $fresh.FullName)
                Attributes = [string]$fresh.Attributes; UtcTicks = $fresh.LastWriteTimeUtc.Ticks }
        })
        Files = @(Snapshot-Files @(Get-ChildItem -LiteralPath $Root -Recurse -File | ForEach-Object FullName) $Root)
    }
}
function New-CaseJunction([string]$CaseRoot, [string]$Link, [string]$Target, $Case) {
    $prefix = [IO.Path]::GetFullPath($CaseRoot).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    foreach ($path in @($Link,$Target)) {
        if (-not [IO.Path]::IsPathFullyQualified($path) -or
            -not [IO.Path]::GetFullPath($path).StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'A test junction link or target escaped its fresh case root.'
        }
    }
    if (Test-Path -LiteralPath $Link) { throw 'A fresh test junction endpoint is already occupied.' }
    [void][IO.Directory]::CreateDirectory($Target)
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Link))
    try { $null = New-Item -ItemType Junction -Path $Link -Target $Target -ErrorAction Stop }
    catch {
        $Case.Excluded = $true
        $Case.ExclusionReason = $_.Exception.Message
        throw "Junction case excluded because this host could not create the task-owned junction; acceptance is incomplete. $($_.Exception.Message)"
    }
    $item = Get-Item -LiteralPath $Link -Force
    if ($item.LinkType -cne 'Junction' -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) {
        throw 'The host did not create the required NTFS junction.'
    }
    [pscustomobject]@{ Link = $Link; Target = $Target; Type = [string]$item.LinkType
        Provenance = 'Task-owned junction and target; retained without recursive link or target cleanup.' }
}
function Assert-Same($Before, $After, [string]$Message) {
    if (($Before | ConvertTo-Json -Depth 12 -Compress) -cne ($After | ConvertTo-Json -Depth 12 -Compress)) { throw $Message }
}
function Start-Child([string]$Name, [string[]]$Arguments) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $dotnet
    $start.WorkingDirectory = $repo
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $start
    $stdoutPath = Join-Path $logs ($Name + '.stdout.log')
    $stderrPath = Join-Path $logs ($Name + '.stderr.log')
    $stdout = [IO.File]::Open($stdoutPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read)
    $stderr = $null
    $started = $false
    try {
        $stderr = [IO.File]::Open($stderrPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read)
        if (-not $process.Start()) { throw "Could not start $Name." }
        $started = $true
        $summary = [pscustomobject]@{ Name = $Name; ProcessId = $process.Id; Arguments = $Arguments
            Stdout = $stdoutPath; Stderr = $stderrPath; ExitCode = $null; Killed = $false }
        $child = [pscustomobject]@{ Process = $process; Summary = $summary; Stdout = $stdout; Stderr = $stderr
            StdoutCopy = $null; StderrCopy = $null; Closed = $false }
        $children.Add($child)
        $result.Processes += $summary
        $child.StdoutCopy = $process.StandardOutput.BaseStream.CopyToAsync($stdout)
        $child.StderrCopy = $process.StandardError.BaseStream.CopyToAsync($stderr)
        return $child
    } catch {
        if (-not $started) {
            $stdout.Dispose()
            if ($stderr) { $stderr.Dispose() }
            $process.Dispose()
        }
        throw
    }
}
function Finish-Child($Child, [int]$TimeoutMilliseconds = 30000, [switch]$Kill) {
    if ($Child.Closed) { return $Child.Summary }
    if ($Kill -and -not $Child.Process.HasExited) {
        $Child.Process.Kill($true)
        $Child.Summary.Killed = $true
    }
    if (-not $Child.Process.WaitForExit($TimeoutMilliseconds)) { throw "Child $($Child.Summary.Name) timed out." }
    $Child.Summary.ExitCode = $Child.Process.ExitCode
    try {
        foreach ($copy in @($Child.StdoutCopy, $Child.StderrCopy)) {
            if ($null -eq $copy) { continue }
            if (-not $copy.Wait(5000)) { throw "Child $($Child.Summary.Name) log capture timed out." }
            [void]$copy.GetAwaiter().GetResult()
        }
    } finally {
        $Child.Stdout.Dispose()
        $Child.Stderr.Dispose()
        $Child.Process.Dispose()
        $Child.Closed = $true
    }
    return $Child.Summary
}
function Invoke-Worker([string]$Name, [string]$CaseRoot, [string]$Value, [int]$ExpectedExitCode = 0, [switch]$ReadCurrent) {
    $arguments = @($worker, '--root', $CaseRoot, '--value', $Value)
    if ($ReadCurrent) { $arguments += '--read-current' }
    $child = Start-Child $Name $arguments
    $completed = Finish-Child $child
    if ($completed.ExitCode -ne $ExpectedExitCode) {
        throw "$Name returned $($completed.ExitCode), expected $ExpectedExitCode. See $($completed.Stderr)"
    }
    return $completed
}
function Wait-Checkpoint($Child, [string]$CaseRoot, [string]$Checkpoint) {
    $signal = Join-Path $CaseRoot ($Checkpoint + '.signal')
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.ElapsedMilliseconds -lt 30000) {
        if ($Child.Process.HasExited) { throw "Child exited before $Checkpoint; see $($Child.Summary.Stderr)" }
        if ([IO.File]::Exists($signal)) {
            try { $text = [IO.File]::ReadAllText($signal) }
            catch [IO.IOException] { Start-Sleep -Milliseconds 50; continue }
            if ($text -ceq ("$Checkpoint $($Child.Summary.ProcessId)" + [char]10)) {
                if ($Child.Process.HasExited) { throw "Checkpoint $Checkpoint did not leave a live child." }
                return $signal
            }
            if ($text.EndsWith([char]10)) { throw "Checkpoint $Checkpoint signal did not match this child's PID." }
        }
        Start-Sleep -Milliseconds 50
    }
    throw "Child did not reach $Checkpoint within 30 seconds."
}
function Input-Signature([string]$Value) {
    $token = if ($Value -ceq 'old') { 'A' } else { 'B' }
    Get-WxsgPublicationHash -Bytes ([Text.Encoding]::UTF8.GetBytes($token))
}
function Read-State([string]$CaseRoot, [string]$Value) {
    $wxsg = Join-Path $CaseRoot 'intermediate/wxsg'
    $publication = Read-WxsgPublication $wxsg
    if ($publication.Version -ne 2 -or $publication.InputSignature -cne (Input-Signature $Value)) {
        throw "The current publication is not the complete expected $Value state."
    }
    $pages = @($publication.Document.SelectNodes('/NativeOutputs/Page'))
    # The fault harness builds its candidate directly, without the binding compiler.
    $sources = @($publication.Document.SelectNodes('/NativeOutputs/Source'))
    if ($pages.Count -ne 1 -or $sources.Count -ne 1 -or $publication.DependencyFiles.Count -ne 4) {
        throw 'Unexpected harness publication membership.'
    }
    $page = $pages[0]
    if ($page.GetAttribute('OriginalPath') -ine (Join-Path $CaseRoot 'View.xaml') -or
        $page.GetAttribute('TargetPath') -cne 'View.xaml' -or $page.GetAttribute('PhysicalTargetPath') -cne 'View.xaml' -or
        $page.GetAttribute('SourceItemGroup') -cne 'Page' -or $page.GetAttribute('NamespaceOnly') -cne 'false') {
        throw 'Logical Page metadata changed.'
    }
    $prepared = Read-WxsgPublicationXml ([IO.File]::ReadAllBytes($page.GetAttribute('Path')))
    if ($prepared.DocumentElement.Name -cne 'UserControl' -or
        $prepared.DocumentElement.NamespaceURI -cne 'http://schemas.microsoft.com/winfx/2006/xaml/presentation' -or
        $prepared.DocumentElement.ChildNodes.Count -ne 1 -or
        $prepared.DocumentElement.FirstChild.GetAttribute('Text') -cne $Value -or
        -not ([IO.File]::ReadAllText($sources[0].GetAttribute('Path'))).Contains('Value = "' + $Value + '";')) {
        throw 'Prepared and binding bytes do not both match the expected value.'
    }
    $inputs = Read-WxsgPublicationXml ([IO.File]::ReadAllBytes($publication.InputsPath))
    $token = if ($Value -ceq 'old') { 'A' } else { 'B' }
    if ($inputs.DocumentElement.Name -cne 'NativeCompilation' -or
        $inputs.DocumentElement.GetAttribute('DefineConstants') -cne $token -or
        $inputs.DocumentElement.GetAttribute('ContextSourcePath') -ine $publication.ContextPath -or
        $inputs.DocumentElement.GetAttribute('ProjectDirectory') -ine $CaseRoot -or
        $inputs.DocumentElement.GetAttribute('IntermediateDirectory') -ine (Join-Path $CaseRoot 'intermediate')) {
        throw 'Immutable compilation context does not match the expected publication.'
    }
    # Old valid records remain reachable history. Interrupted private work and
    # corrupt records are reported separately from all committed ownership.
    $reachable = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($record in $publication.RecordPaths) {
        try { $historical = Read-WxsgCommittedPublication $record $wxsg $publication.RecordPaths }
        catch [IO.InvalidDataException] { continue }
        catch [Xml.XmlException] { continue }
        catch [Text.DecoderFallbackException] { continue }
        foreach ($path in $historical.OwnedFiles) { [void]$reachable.Add($path) }
    }
    $disk = @(Get-ChildItem -LiteralPath $wxsg -Recurse -File | ForEach-Object FullName)
    [pscustomobject]@{ Value = $Value; InputSignature = $publication.InputSignature; ManifestPath = $publication.ManifestPath
        OwnedFiles = @(Snapshot-Files $publication.OwnedFiles $wxsg)
        UnreachableFiles = @(Snapshot-Files @($disk | Where-Object { -not $reachable.Contains($_) }) $wxsg)
        ContextPath = $publication.ContextPath; InputsPath = $publication.InputsPath }
}
function Remove-EmptyBlocker([string]$Path, [string]$CaseRoot) {
    $full = [IO.Path]::GetFullPath($Path)
    $prefix = [IO.Path]::GetFullPath($CaseRoot).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    if (-not $full.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Commit blocker escaped its test case.' }
    $item = Get-Item -LiteralPath $full -Force
    if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 -or
        [IO.Directory]::GetFileSystemEntries($full).Length -ne 0) { throw 'Refusing to remove a nonempty or redirected commit blocker.' }
    Remove-Item -LiteralPath $full -ErrorAction Stop
}
function Get-VerifiedRetirementPackage([string]$VerificationRoot) {
    if (-not [IO.Path]::IsPathFullyQualified($VerificationRoot)) { throw 'PackageVerificationRoot must be absolute.' }
    $VerificationRoot = (Resolve-Path -LiteralPath $VerificationRoot).Path.TrimEnd('\','/')
    $prefix = $VerificationRoot + [IO.Path]::DirectorySeparatorChar
    if ($OutputRoot.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'OutputRoot must be separate from the verified package run.'
    }
    $verificationPath = Join-Path $VerificationRoot 'result.json'
    $verified = Get-Content -LiteralPath $verificationPath -Raw | ConvertFrom-Json
    if ($verified.Passed -ne $true -or $verified.Published -ne $false -or
        $verified.SmokeResult -cne 'Native package smoke: 12 checks passed.') {
        throw 'PackageVerificationRoot must contain a successful eng/Test-Native.ps1 result.'
    }
    $version = [string]$verified.PackageVersion
    . (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
    $packageId = Get-WxsgVerifiedPackageId $verified
    if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$' -or
        [string]$verified.PackageSHA256 -notmatch '^[0-9A-F]{64}$') { throw 'Invalid verified package identity or archive hash.' }
    $archive = [IO.Path]::GetFullPath([string]$verified.PackagePath)
    $cache = [IO.Path]::GetFullPath([string]$verified.IsolatedPackages)
    foreach ($path in @($archive,$cache)) {
        if (-not $path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or -not (Test-Path -LiteralPath $path)) {
            throw 'Verified archive and package cache must belong to PackageVerificationRoot.'
        }
    }
    $id = $packageId.ToLowerInvariant()
    $package = Join-Path $cache "$id/$($version.ToLowerInvariant())"
    $cachedArchive = Join-Path $package "$id.$($version.ToLowerInvariant()).nupkg"
    $taskEntry = 'buildTransitive/tasks/net8.0/XamlToCSharpGenerator.Build.Tasks.dll'
    $taskAssembly = Join-Path $package $taskEntry
    foreach ($path in @($archive,$cachedArchive)) {
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne [string]$verified.PackageSHA256) {
            throw 'The verified canonical archive or cached archive hash changed.'
        }
    }
    $taskHash = (Get-FileHash -LiteralPath $taskAssembly -Algorithm SHA256).Hash
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $entry = $zip.GetEntry($taskEntry)
        if ($null -eq $entry) { throw 'The verified package has no retirement task assembly.' }
        $stream = $entry.Open()
        try { $entryHash = Get-WxsgPublicationHash -Stream $stream }
        finally { $stream.Dispose() }
        if ($entryHash -cne $taskHash) { throw 'The installed task assembly differs from the verified archive entry.' }
    } finally { $zip.Dispose() }
    [pscustomobject]@{
        VerificationRoot = $VerificationRoot; PackageVersion = $version; PackagePath = $archive
        PackageSHA256 = [string]$verified.PackageSHA256; CachedArchive = $cachedArchive
        TaskAssembly = $taskAssembly; TaskSHA256 = $taskHash
        Inputs = @(Snapshot-Files @($verificationPath,$archive,$cachedArchive,$taskAssembly) $VerificationRoot)
    }
}
function Invoke-InstalledRetirement([string]$CaseRoot, [string]$Name, [string]$TaskAssembly,
    [Xml.XmlElement]$SavedOwner = $null, [bool]$RequireStagingFiles = $true) {
    $intermediate = Join-Path $CaseRoot 'intermediate'
    $wxsg = Join-Path $intermediate 'wxsg'
    if ($SavedOwner) { $owner = $SavedOwner }
    else { $owner = (Read-WxsgPublication $wxsg).Document.DocumentElement }
    if ($owner.GetAttribute('ProjectDirectory') -ine $CaseRoot -or
        $owner.GetAttribute('IntermediateDirectory') -ine $intermediate) {
        throw 'Retirement owner metadata does not match this case and its actual intermediate directory.'
    }
    $fileWrites = @(Get-ChildItem -LiteralPath $CaseRoot -Filter '*.FileListAbsolute.txt' -Recurse -File)
    if ($fileWrites.Count) { throw 'The killed worker case unexpectedly has an SDK FileWrites record.' }
    $before = @(
        foreach ($directory in @('native','native-content','native-staging')) {
            $path = Join-Path $wxsg $directory
            $files = if (Test-Path -LiteralPath $path -PathType Container) { @(Get-ChildItem -LiteralPath $path -Recurse -File) } else { @() }
            if (-not $files.Count -and ($directory -cne 'native-staging' -or $RequireStagingFiles)) {
                throw "The worker did not retain expected private files in $path."
            }
            [pscustomobject]@{ Path = $path; Files = $files.Count }
        }
    )
    $document = [Xml.XmlDocument]::new()
    $projectNode = $document.CreateElement('Project')
    [void]$document.AppendChild($projectNode)
    $taskName = 'XamlToCSharpGenerator.Build.Tasks.WxsgRetireNativePublication'
    $using = $document.CreateElement('UsingTask')
    $using.SetAttribute('TaskName', $taskName)
    $using.SetAttribute('AssemblyFile', $TaskAssembly)
    [void]$projectNode.AppendChild($using)
    $target = $document.CreateElement('Target')
    $target.SetAttribute('Name', 'Retire')
    [void]$projectNode.AppendChild($target)
    $task = $document.CreateElement($taskName)
    foreach ($attribute in @('ProjectDirectory','ProjectName','AssemblyName')) {
        $task.SetAttribute($attribute, $owner.GetAttribute($attribute))
    }
    $task.SetAttribute('IntermediateDirectory', $intermediate)
    [void]$target.AppendChild($task)
    $retireProject = Join-Path $CaseRoot 'Retire.proj'
    [IO.File]::WriteAllText($retireProject, $document.OuterXml, [Text.UTF8Encoding]::new($false))
    $child = Start-Child ($Name + '-retire') @('msbuild', $retireProject, '-t:Retire', '-nologo', '-v:minimal', '-nr:false')
    $completed = Finish-Child $child
    if ($completed.ExitCode -ne 0) { throw "Installed retirement failed; see $($completed.Stderr) and $($completed.Stdout)" }
    $directories = @(
        foreach ($directory in @('native','native-content','native-staging')) {
            $path = Join-Path $wxsg $directory
            if (Test-Path -LiteralPath $path) {
                $item = Get-Item -LiteralPath $path -Force
                if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                    throw "Installed retirement left an unexpected private root at $path."
                }
            }
            $exists = Test-Path -LiteralPath $path -PathType Container
            $files = if ($exists) { @(Get-ChildItem -LiteralPath $path -Recurse -File) } else { @() }
            if ($files.Count) { throw "Installed retirement retained private files in $path." }
            [pscustomobject]@{ Path = $path; Exists = $exists; Files = $files.Count }
        }
    )
    if (@(Get-ChildItem -LiteralPath $CaseRoot -Filter '*.FileListAbsolute.txt' -Recurse -File).Count) {
        throw 'Direct retirement unexpectedly created an SDK FileWrites record.'
    }
    $siblings = @(
        foreach ($filename in @('native.inputs.xml','native.context.g.cs','native.selection.inputs','resource-membership.hash')) {
            $path = Join-Path $wxsg $filename
            if (Test-Path -LiteralPath $path) { throw "Installed retirement retained a fixed owned sibling at $path." }
            [pscustomobject]@{ Path = $path; Exists = $false }
        }
    )
    [pscustomobject]@{ Project = $retireProject; NoSdkFileWritesRecord = $true
        BeforePrivateDirectories = $before; PrivateDirectories = $directories; FixedOwnedSiblings = $siblings
        Scope = 'Installed retirement task invoked directly after a killed source-linked worker; WPF disable/Clean hooks are not executed here.' }
}

$environmentNames = @('TEMP','TMP','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH','NUGET_SCRATCH',
    'DOTNET_CLI_HOME','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','DOTNET_GENERATE_ASPNET_CERTIFICATE','DOTNET_SKIP_FIRST_TIME_EXPERIENCE','DOTNET_CLI_TELEMETRY_OPTOUT')
$previous = @{}
foreach ($name in $environmentNames) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    $env:TEMP = Join-Path $OutputRoot 'tmp'; $env:TMP = $env:TEMP
    $env:NUGET_PACKAGES = $packages
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $OutputRoot 'http-cache'
    $env:NUGET_PLUGINS_CACHE_PATH = Join-Path $OutputRoot 'plugin-cache'
    $env:NUGET_SCRATCH = Join-Path $OutputRoot 'nuget-scratch'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:DOTNET_CLI_HOME = Join-Path $OutputRoot 'cli-home'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    foreach ($path in @($env:TEMP,$packages,$env:NUGET_HTTP_CACHE_PATH,$env:NUGET_PLUGINS_CACHE_PATH,$env:NUGET_SCRATCH,$env:DOTNET_CLI_HOME)) {
        [void][IO.Directory]::CreateDirectory($path)
    }
    $sourcePaths = @($project, (Join-Path $repo 'tests/NativePublicationHarness/Program.cs'),
        (Join-Path $repo 'src/XamlToCSharpGenerator.Build.Tasks/NativeFileBatch.cs'),
        (Join-Path $repo 'src/XamlToCSharpGenerator.Build.Tasks/NativePublicationStore.cs'),
        (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1'), $PSCommandPath, $config)
    $result.SourceInputs = @(Snapshot-Files $sourcePaths $repo)
    if ($PackageVerificationRoot) {
        $result.InstalledRetirementPackage = Get-VerifiedRetirementPackage $PackageVerificationRoot
    }
    $build = Start-Child 'build-worker' @('build', $project, '-c', 'Release', '-f', 'net10.0', '--artifacts-path', $artifacts,
        '--verbosity', 'minimal', '--disable-build-servers', '-p:UseSharedCompilation=false',
        "-p:RestoreConfigFile=$config", "-p:RestorePackagesPath=$packages",
        '-p:RestoreFallbackFolders=', '-p:RestoreAdditionalProjectFallbackFolders=', '-p:RestoreAdditionalProjectSources=', '-p:NuGetAudit=false')
    $built = Finish-Child $build -TimeoutMilliseconds 120000
    if ($built.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $worker -PathType Leaf)) {
        throw "Harness build failed; see $($built.Stderr) and $($built.Stdout)"
    }
    $result.WorkerSHA256 = (Get-FileHash -LiteralPath $worker -Algorithm SHA256).Hash

    $caseRoot = Join-Path $OutputRoot 'cases/lease-cancellation'
    $cancelledLease = Finish-Child (Start-Child 'lease-cancellation' @($worker,'--lease-cancellation',$caseRoot))
    if ($cancelledLease.ExitCode -ne 0 -or $cancelledLease.Killed -or
        ([IO.File]::ReadAllText($cancelledLease.Stdout)).Trim() -cne 'Source-linked Native mutation lease: cancellation, stale-file recovery and occupied-path preservation passed.') {
        throw 'Mutation lease wait did not cancel and release cleanly.'
    }
    $result.Cases += [pscustomobject]@{ Name='lease-cancellation'; Root=$caseRoot; Passed=$true; Process=$cancelledLease; SourceLinked=$true }

    $caseRoot = Join-Path $OutputRoot 'cases/owner-recovery'
    $ownerRecovery = Finish-Child (Start-Child 'owner-recovery' @($worker,'--owner-recovery',$caseRoot))
    if ($ownerRecovery.ExitCode -ne 0 -or
        ([IO.File]::ReadAllText($ownerRecovery.Stdout)).Trim() -cne 'Source-linked Native publication owner: assembly rename, project rename, relocation and conflicting owner passed.') {
        throw 'Native ownership recovery did not pass. See owner-recovery logs.'
    }
    $result.Cases += [pscustomobject]@{ Name='owner-recovery'; Root=$caseRoot; Passed=$true; Process=$ownerRecovery; SourceLinked=$true }

    $caseRoot = Join-Path $OutputRoot 'cases/candidate-tamper'
    $candidateTamper = Finish-Child (Start-Child 'candidate-tamper' @($worker,'--candidate-tamper',$caseRoot))
    if ($candidateTamper.ExitCode -ne 0 -or
        ([IO.File]::ReadAllText($candidateTamper.Stdout)).Trim() -cne 'Source-linked Native publication: modified prepared page and context inputs rejected, previous records intact, retries passed.') {
        throw 'Changed candidate bytes were not rejected. See candidate-tamper logs.'
    }
    $result.Cases += [pscustomobject]@{ Name='candidate-tamper'; Root=$caseRoot; Passed=$true; Process=$candidateTamper; SourceLinked=$true }

    foreach ($checkpoint in @('after-object','before-commit','after-commit')) {
        Write-Host "Process termination at $checkpoint"
        $caseRoot = Join-Path $OutputRoot "cases/$checkpoint"
        $case = [ordered]@{ Name = $checkpoint; Root = $caseRoot; Passed = $false }
        $result.Cases += $case
        $null = Invoke-Worker ($checkpoint + '-seed') $caseRoot 'old'
        $case.Seed = Read-State $caseRoot 'old'
        $child = Start-Child ($checkpoint + '-paused') @($worker, '--root', $caseRoot, '--value', 'new', '--pause', $checkpoint)
        $case.Signal = Wait-Checkpoint $child $caseRoot $checkpoint
        $terminated = Finish-Child $child -Kill
        if (-not $terminated.Killed) { throw "Paused child exited before termination at $checkpoint." }
        $expected = if ($checkpoint -ceq 'after-commit') { 'new' } else { 'old' }
        $case.AfterTermination = Read-State $caseRoot $expected
        if ($expected -ceq 'old') {
            Assert-Same $case.Seed.OwnedFiles $case.AfterTermination.OwnedFiles 'Pre-commit process termination changed the old committed publication.'
        }
        $case.Passed = $true
    }

    Write-Host 'Commit I/O failure and retry'
    $caseRoot = Join-Path $OutputRoot 'cases/commit-io'
    $case = [ordered]@{ Name = 'commit-io'; Root = $caseRoot; Passed = $false }
    $result.Cases += $case
    $null = Invoke-Worker 'commit-io-seed' $caseRoot 'old'
    $case.Seed = Read-State $caseRoot 'old'
    $basename = [IO.Path]::GetFileNameWithoutExtension($case.Seed.ManifestPath)
    $ordinal = [Convert]::ToUInt64($basename.Substring('publication_'.Length), 16)
    if ($ordinal -eq [ulong]::MaxValue) { throw 'Publication ordinal exhausted in the commit I/O fixture.' }
    $blocker = Join-Path ([IO.Path]::GetDirectoryName($case.Seed.ManifestPath)) ('publication_' + ($ordinal + 1UL).ToString('X16') + '.xml')
    [void][IO.Directory]::CreateDirectory($blocker)
    $case.Blocker = $blocker
    $failedCommit = Invoke-Worker 'commit-io-failure' $caseRoot 'new' -ExpectedExitCode 1
    $case.CommitStack = @([regex]::Matches([IO.File]::ReadAllText($failedCommit.Stderr),
        '(?m)^[^\r\n]*NativePublicationStore\.Commit\b[^\r\n]*') | ForEach-Object Value | Sort-Object -Unique)
    if (-not $case.CommitStack.Count) { throw 'The source-linked I/O failure did not originate in NativePublicationStore.Commit.' }
    $case.AfterFailure = Read-State $caseRoot 'old'
    Assert-Same $case.Seed.OwnedFiles $case.AfterFailure.OwnedFiles 'Commit I/O failure changed the old committed publication.'
    Remove-EmptyBlocker $blocker $caseRoot
    $case.BlockerRemoved = $true
    $null = Invoke-Worker 'commit-io-retry' $caseRoot 'new'
    $case.AfterRetry = Read-State $caseRoot 'new'
    $case.Passed = $true

    Write-Host 'Corrupt committed record fallback and repair'
    $caseRoot = Join-Path $OutputRoot 'cases/corrupt-record'
    $case = [ordered]@{ Name = 'corrupt-record'; Root = $caseRoot; Passed = $false }
    $result.Cases += $case
    $null = Invoke-Worker 'corrupt-record-seed' $caseRoot 'old'
    $case.Seed = Read-State $caseRoot 'old'
    $null = Invoke-Worker 'corrupt-record-new' $caseRoot 'new'
    $case.BeforeCorruption = Read-State $caseRoot 'new'
    $bytes = [IO.File]::ReadAllBytes($case.BeforeCorruption.ManifestPath)
    if ($bytes.Length -lt 2) { throw 'Expected a nonempty publication record to truncate.' }
    [IO.File]::WriteAllBytes($case.BeforeCorruption.ManifestPath, [byte[]]$bytes[0..([int][Math]::Floor($bytes.Length / 2) - 1)])
    $case.AfterCorruption = Read-State $caseRoot 'old'
    Assert-Same $case.Seed.OwnedFiles $case.AfterCorruption.OwnedFiles 'Corrupt record fallback changed the prior complete publication.'
    $null = Invoke-Worker 'corrupt-record-read-old' $caseRoot 'old' -ReadCurrent
    $case.StoreReaderFallback = $true
    $null = Invoke-Worker 'corrupt-record-repair' $caseRoot 'new'
    $case.AfterRepair = Read-State $caseRoot 'new'
    $null = Invoke-Worker 'corrupt-record-read-new' $caseRoot 'new' -ReadCurrent
    $case.StoreReaderRepair = $true
    $case.Passed = $true

    foreach ($privatePath in @('native-staging','native-content/objects','native')) {
        $name = 'reject-junction-' + $privatePath.Replace('/','-')
        Write-Host "Source-linked private-path guard: $privatePath"
        $caseRoot = Join-Path $OutputRoot "cases/$name"
        $case = [ordered]@{ Name = $name; Root = $caseRoot; Passed = $false; SourceLinked = $true }
        $result.Cases += $case
        $sentinel = Join-Path $caseRoot 'outside-sentinel'
        [void][IO.Directory]::CreateDirectory((Join-Path $sentinel 'nested'))
        [IO.File]::WriteAllText((Join-Path $sentinel 'sentinel.txt'), 'Unchanged outside private storage.', [Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllBytes((Join-Path $sentinel 'nested/sentinel.bin'), [byte[]]@(0,1,2,127,128,254,255))
        $link = Join-Path (Join-Path $caseRoot 'intermediate/wxsg') $privatePath
        $case.Junction = New-CaseJunction $caseRoot $link $sentinel $case
        $case.BeforeSentinel = Snapshot-SentinelTree $sentinel
        $rejected = Invoke-Worker $name $caseRoot 'old' -ExpectedExitCode 1
        $case.AfterSentinel = Snapshot-SentinelTree $sentinel
        Assert-Same $case.BeforeSentinel $case.AfterSentinel 'Private-path rejection changed the outside sentinel tree.'
        $case.GuardStack = @([regex]::Matches([IO.File]::ReadAllText($rejected.Stderr),
            '(?m)^[^\r\n]*NativePublicationStore\.CheckPrivatePath\b[^\r\n]*') | ForEach-Object Value | Sort-Object -Unique)
        if (-not $case.GuardStack.Count) { throw 'The source-linked junction rejection did not originate in CheckPrivatePath.' }
        $case.Passed = $true
    }
    Write-Host 'Source-linked same-name projects with an aliased intermediate'
    $caseRoot = Join-Path $OutputRoot 'cases/reject-relocated-intermediate-alias'
    $case = [ordered]@{ Name = 'reject-relocated-intermediate-alias'; Root = $caseRoot; Passed = $false; SourceLinked = $true }
    $result.Cases += $case
    $owner = Join-Path $caseRoot 'owner'
    $other = Join-Path $caseRoot 'other'
    $null = Invoke-Worker 'relocated-alias-seed' $owner 'old'
    $case.Seed = Read-State $owner 'old'
    $case.Junction = New-CaseJunction $caseRoot (Join-Path $other 'intermediate') (Join-Path $owner 'intermediate') $case
    $case.Rejection = Invoke-Worker 'reject-relocated-intermediate-alias' $other 'new' -ExpectedExitCode 1
    if ([IO.File]::ReadAllText($case.Rejection.Stderr) -notmatch 'Native publication directory belongs to a different project') {
        throw 'The same-name project alias was not rejected by publication ownership.'
    }
    $case.AfterRejection = Read-State $owner 'old'
    Assert-Same $case.Seed.OwnedFiles $case.AfterRejection.OwnedFiles 'The rejected same-name project alias changed the committed publication.'
    $case.Passed = $true

    Write-Host 'Source-linked caller intermediate endpoint junction'
    $caseRoot = Join-Path $OutputRoot 'cases/allow-intermediate-junction'
    $case = [ordered]@{ Name = 'allow-intermediate-junction'; Root = $caseRoot; Passed = $false; SourceLinked = $true }
    $result.Cases += $case
    $case.Junction = New-CaseJunction $caseRoot (Join-Path $caseRoot 'intermediate') (Join-Path $caseRoot 'actual-intermediate') $case
    $null = Invoke-Worker 'allow-intermediate-junction-publish' $caseRoot 'old'
    $case.Publication = Read-State $caseRoot 'old'
    $null = Invoke-Worker 'allow-intermediate-junction-read' $caseRoot 'old' -ReadCurrent
    $case.StoreReaderAccepted = $true
    $case.Passed = $true

    if ($result.InstalledRetirementPackage) {
        foreach ($retirement in @('disabled-retirement','clean-retirement')) {
            Write-Host "Installed $retirement after committed worker termination"
            $caseRoot = Join-Path $OutputRoot "cases/$retirement"
            $case = [ordered]@{ Name = $retirement; Root = $caseRoot; Passed = $false }
            $result.Cases += $case
            $null = Invoke-Worker ($retirement + '-seed') $caseRoot 'old'
            $case.Seed = Read-State $caseRoot 'old'
            $child = Start-Child ($retirement + '-paused') @($worker, '--root', $caseRoot, '--value', 'new', '--pause', 'after-commit')
            $case.Signal = Wait-Checkpoint $child $caseRoot 'after-commit'
            $terminated = Finish-Child $child -Kill
            if (-not $terminated.Killed) { throw 'Committed worker exited before the retirement-case termination.' }
            $case.AfterTermination = Read-State $caseRoot 'new'
            # Simulate fixed MSBuild housekeeping not recorded before process death.
            # The source-linked worker itself never writes these sibling files.
            $wxsg = Join-Path $caseRoot 'intermediate/wxsg'
            $verifiedPublication = Read-WxsgPublication $wxsg
            $legacyInputs = Read-WxsgPublicationXml ([IO.File]::ReadAllBytes($verifiedPublication.InputsPath))
            $legacyInputs.DocumentElement.SetAttribute('ContextSourcePath', (Join-Path $wxsg 'native.context.g.cs'))
            $housekeeping = [ordered]@{
                'native.inputs.xml' = $legacyInputs.OuterXml
                'native.context.g.cs' = '// <auto-generated/>' + [char]10
                'native.selection.inputs' = 'SimulatedOwnedSelection=true' + [char]10
                'resource-membership.hash' = (Input-Signature 'new') + [char]10
            }
            $housekeepingPaths = @(
                foreach ($entry in $housekeeping.GetEnumerator()) {
                    $path = Join-Path $wxsg $entry.Key
                    if (Test-Path -LiteralPath $path) { throw "Simulated housekeeping would overwrite an existing file: $path" }
                    [IO.File]::WriteAllText($path, $entry.Value, [Text.UTF8Encoding]::new($false))
                    $path
                }
            )
            $case.SimulatedUnrecordedHousekeeping = [ordered]@{
                Provenance = 'Four fixed owned sibling files created by this test runner after worker termination, not written by the worker or recorded in SDK FileWrites.'
                Files = @(Snapshot-Files $housekeepingPaths $wxsg)
            }
            $case.Retirement = Invoke-InstalledRetirement $caseRoot $retirement $result.InstalledRetirementPackage.TaskAssembly
            $case.Passed = $true
        }
        foreach ($removeCarrier in @($false,$true)) {
            $retirement = if ($removeCarrier) { 'corrupt-record-missing-carrier-retirement' } else { 'corrupt-sole-record-retirement' }
            Write-Host "Installed $retirement using immutable input ownership"
            $caseRoot = Join-Path $OutputRoot "cases/$retirement"
            $case = [ordered]@{ Name = $retirement; Root = $caseRoot; Passed = $false }
            $result.Cases += $case
            $null = Invoke-Worker ($retirement + '-seed') $caseRoot 'old'
            $case.Seed = Read-State $caseRoot 'old'
            $wxsg = Join-Path $caseRoot 'intermediate/wxsg'
            $verifiedPublication = Read-WxsgPublication $wxsg
            if ($verifiedPublication.RecordPaths.Count -ne 1) { throw 'The corrupt ownership case must have exactly one committed record.' }
            # Save identity and ordinary-file paths while the entire publication is
            # independently verified. No paths are recovered from damaged XML.
            $savedOwner = [Xml.XmlElement]$verifiedPublication.Document.DocumentElement.CloneNode($true)
            $recordPath = [IO.Path]::GetFullPath($verifiedPublication.ManifestPath)
            $carrierPath = [IO.Path]::GetFullPath($verifiedPublication.ContextPath)
            $casePrefix = [IO.Path]::GetFullPath($caseRoot).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
            if (-not $recordPath.StartsWith($casePrefix, [StringComparison]::OrdinalIgnoreCase) -or
                -not $carrierPath.StartsWith($casePrefix, [StringComparison]::OrdinalIgnoreCase)) {
                throw 'Previously verified publication paths escaped their fresh ownership case.'
            }
            $case.SavedOwner = [ordered]@{}
            foreach ($attribute in @('ProjectDirectory','ProjectName','AssemblyName','IntermediateDirectory')) {
                $case.SavedOwner[$attribute] = $savedOwner.GetAttribute($attribute)
            }
            $bytes = [IO.File]::ReadAllBytes($recordPath)
            if ($bytes.Length -lt 2) { throw 'Expected a nonempty sole publication record to truncate.' }
            [IO.File]::WriteAllBytes($recordPath, [byte[]]$bytes[0..([int][Math]::Floor($bytes.Length / 2) - 1)])
            $case.TruncatedSoleRecord = $recordPath
            if ($removeCarrier) {
                $content = Join-Path $wxsg 'native-content'
                $validatedCarrier = Resolve-WxsgPublicationDependency $carrierPath $content
                if ($validatedCarrier -ine $carrierPath -or [IO.Path]::GetFileName($validatedCarrier) -cne 'native.context.g.cs') {
                    throw 'The saved carrier is not the previously verified owned content file.'
                }
                [IO.File]::Delete($validatedCarrier)
                $case.RemovedPreviouslyVerifiedCarrier = $validatedCarrier
            }
            try {
                $null = Read-WxsgPublication $wxsg
                throw 'The damaged sole record unexpectedly remained a readable publication.'
            } catch [IO.InvalidDataException] {
                $case.IndependentReaderHasNoCompleteRecord = $true
            }
            $case.Retirement = Invoke-InstalledRetirement $caseRoot $retirement $result.InstalledRetirementPackage.TaskAssembly -SavedOwner $savedOwner -RequireStagingFiles $false
            $case.Retirement.Scope = 'Installed retirement task using retained immutable input ownership after sole-record corruption; no WPF hooks or SDK FileWrites.'
            $case.Passed = $true
        }
        $provenance = $result.InstalledRetirementPackage
        Assert-Same $provenance.Inputs @(Snapshot-Files @((Join-Path $provenance.VerificationRoot 'result.json'),
            $provenance.PackagePath,$provenance.CachedArchive,$provenance.TaskAssembly) $provenance.VerificationRoot) 'Verified retirement package inputs changed.'
    }
    Assert-Same $result.SourceInputs @(Snapshot-Files $sourcePaths $repo) 'Maintained source inputs changed during verification.'
    $result.SourceInputsUnchanged = $true
    $result.Passed = $true
} catch {
    $result.Failure = $_.Exception.Message
    throw
} finally {
    foreach ($child in $children) {
        if ($child.Closed) { continue }
        try { $null = Finish-Child $child -TimeoutMilliseconds 10000 -Kill }
        catch { $result.CleanupErrors += $_.Exception.Message; $result.Passed = $false }
    }
    foreach ($name in $environmentNames) {
        $restoreValue = $previous[$name]
        if ($null -eq $restoreValue) { $restoreValue = [NullString]::Value }
        [Environment]::SetEnvironmentVariable($name,$restoreValue,'Process')
    }
    $result | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json') -Encoding utf8
}
if ($result.CleanupErrors.Count) { throw 'Child process cleanup failed; see result.json.' }
Write-Host "Native publication faults: $($result.Cases.Count) cases passed; source-linked protocol and optional installed retirement component."
