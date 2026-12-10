#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Native CLI cancellation requires Windows.' }
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')
foreach ($path in @($VerificationRoot,$OutputRoot)) {
    if (-not [IO.Path]::IsPathFullyQualified($path)) { throw 'Both roots must be absolute.' }
}
$VerificationRoot = (Resolve-Path -LiteralPath $VerificationRoot).Path
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot).TrimEnd('\','/')
if (Test-Path -LiteralPath $OutputRoot) { throw 'Use a fresh OutputRoot.' }
for ($directory = [IO.DirectoryInfo]::new((Split-Path -Parent $OutputRoot)); $null -ne $directory; $directory = $directory.Parent) {
    if ($directory.Exists -and ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "The output directory has a reparse-point ancestor: $($directory.FullName)"
    }
}
if ($OutputRoot.StartsWith($VerificationRoot.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar,
        [StringComparison]::OrdinalIgnoreCase)) { throw 'OutputRoot must be separate from VerificationRoot.' }
$verified = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if ($verified.Passed -ne $true -or $verified.Published -ne $false -or
    $verified.SmokeResult -cne 'Native package smoke: 12 checks passed.') { throw 'A successful Test-Native run is required.' }
$version = [string]$verified.PackageVersion
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
$packageId = Get-WxsgVerifiedPackageId $verified
if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid package version.' }
$archive = [IO.Path]::GetFullPath([string]$verified.PackagePath)
$packages = [IO.Path]::GetFullPath([string]$verified.IsolatedPackages)
$config = Join-Path $VerificationRoot 'Consumer.NuGet.Config'
$feed = Join-Path $VerificationRoot 'feed'
foreach ($path in @($archive,$packages,$config,$feed)) {
    if (-not $path.StartsWith($VerificationRoot.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar,
            [StringComparison]::OrdinalIgnoreCase) -or -not (Test-Path -LiteralPath $path)) { throw 'Verified inputs must belong to VerificationRoot.' }
}
$cacheId = $packageId.ToLowerInvariant()
$cacheVersion = $version.ToLowerInvariant()
$cached = Join-Path $packages "$cacheId/$cacheVersion/$cacheId.$cacheVersion.nupkg"
foreach ($path in @($archive,$cached)) {
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne $verified.PackageSHA256) { throw 'Exact verified archive required.' }
}
$cacheRoot = Split-Path $cached
$cli = Join-Path $cacheRoot 'buildTransitive/native/net8.0/XamlToCSharpGenerator.Native.WPF.Compiler.dll'
$fixture = Join-Path $repo 'tests/NativePackageSmoke'
$fixtureFiles = @('NativePackageSmoke.csproj','NativeView.xaml','NativeView.xaml.cs','Program.cs',
    'Resources.xaml','SelectedView.xaml','SelectedView.xaml.cs','SmokeModel.cs','ColumnReadProbe.cs', 'DataTriggerReadProbe.cs')
New-Item -ItemType Directory -Path $OutputRoot | Out-Null
$source = Join-Path $OutputRoot 'source'
$intermediate = Join-Path $OutputRoot 'intermediate'
$wxsg = Join-Path $intermediate 'wxsg'
$gates = Join-Path $OutputRoot 'gates'
New-Item -ItemType Directory -Path $source,$gates | Out-Null
$requestPath = Join-Path $OutputRoot 'request.xml'
$gatePath = Join-Path $gates 'wxsg-interruption.request'
$signalPath = Join-Path $gates 'cancellation.ready.json'
$releasePath = Join-Path $gates 'cancellation.release'
$result = [ordered]@{ Passed=$false; PackageVersion=$version; PackageSHA256=$verified.PackageSHA256
    Scope='Standalone installed CLI cancellation during peer generation; no MSBuild scheduler, startup or commit-boundary claim.'
    Phases=@(); Failure=$null; AppBuilt=$false; PresentedUi=$false; Published=$false }
function Snapshot-Files([string[]]$Paths) {
    @($Paths | Sort-Object -Unique | ForEach-Object {
        $item = Get-Item -LiteralPath $_
        [pscustomobject]@{ Path=$item.FullName; SHA256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash
            Length=$item.Length; UtcTicks=$item.LastWriteTimeUtc.Ticks }
    })
}
function Assert-Same($Before,$After,[string]$Message) {
    if (($Before | ConvertTo-Json -Depth 7 -Compress) -cne ($After | ConvertTo-Json -Depth 7 -Compress)) { throw $Message }
}
function Publication {
    $publication = Read-WxsgPublication $wxsg
    if ($publication.Version -ne 2 -or $publication.Document.SelectNodes('/NativeOutputs/Page').Count -ne 2) {
        throw 'Unexpected CLI publication pages.'
    }
    $sources = @($publication.Document.SelectNodes('/NativeOutputs/Source') | ForEach-Object { $_.GetAttribute('Path') })
    Assert-Same $expectedSourceNames @($sources | ForEach-Object { [IO.Path]::GetFileName($_) } | Sort-Object) 'CLI generated source membership differs from the verified SDK build.'
    $selectedFactory = @($publication.Document.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]") |
        ForEach-Object { $_.GetAttribute('Path') } | Where-Object { [IO.Path]::GetFileName($_) -ceq 'Wxsg_NativePackageSmoke_SelectedView.native-bindings.g.cs' })
    if ($selectedFactory.Count -ne 1) { throw 'Expected the SelectedView binding factory.' }
    [pscustomobject]@{ ManifestPath=$publication.ManifestPath; InputSignature=$publication.InputSignature
        Records=@($publication.RecordPaths)
        FactorySHA256=(Get-FileHash -LiteralPath $selectedFactory[0] -Algorithm SHA256).Hash
        Files=@(Snapshot-Files (@($publication.OwnedFiles)+@($publication.DependencyFiles))) }
}
function Require-NoStage {
    if (Test-Path -LiteralPath (Join-Path $wxsg 'native-staging')) {
        if (@(Get-ChildItem -LiteralPath (Join-Path $wxsg 'native-staging') -Force).Count) { throw 'CLI left private staging behind.' }
    }
}
function Run-DotNet([string]$Name,[string[]]$Arguments) {
    Write-Host $Name
    $log = Join-Path $OutputRoot ($Name + '.log')
    & dotnet @Arguments *> $log
    if ($LASTEXITCODE -ne 0) { Get-Content -LiteralPath $log -Tail 20; throw "$Name failed. See $log" }
}
$environmentNames = @('TEMP','TMP','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH','NUGET_SCRATCH',
    'DOTNET_CLI_HOME','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','DOTNET_GENERATE_ASPNET_CERTIFICATE','DOTNET_CLI_TELEMETRY_OPTOUT')
$previous = @{}
foreach ($name in $environmentNames) { $previous[$name] = [Environment]::GetEnvironmentVariable($name,'Process') }
$protected = @()
Push-Location $repo
try {
    $env:TEMP = Join-Path $OutputRoot 'tmp'; $env:TMP = $env:TEMP
    $env:NUGET_PACKAGES = Join-Path $OutputRoot 'packages'
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $OutputRoot 'http-cache'
    $env:NUGET_PLUGINS_CACHE_PATH = Join-Path $OutputRoot 'plugin-cache'
    $env:NUGET_SCRATCH = Join-Path $OutputRoot 'scratch'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:DOTNET_CLI_HOME = Join-Path $OutputRoot 'cli-home'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    New-Item -ItemType Directory -Path $env:TEMP,$env:DOTNET_CLI_HOME | Out-Null
    $borrowed = @($archive,$cached,$config,$PSCommandPath,(Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1'))
    # Prove installed tool bytes, not just the cached archive name.
    $toolFiles = @()
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        foreach ($entry in $zip.Entries) {
            if (-not $entry.FullName.StartsWith('buildTransitive/native/net8.0/',[StringComparison]::Ordinal) -or $entry.FullName.EndsWith('/')) { continue }
            $path = [IO.Path]::GetFullPath((Join-Path $cacheRoot $entry.FullName))
            $toolFiles += $path
            $stream = $entry.Open()
            try { $hash = Get-WxsgPublicationHash -Stream $stream } finally { $stream.Dispose() }
            if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne $hash) { throw 'Installed Native tool differs from archive.' }
            $borrowed += $path
        }
    } finally { $zip.Dispose() }
    if ($toolFiles.Count -eq 0 -or $toolFiles -notcontains [IO.Path]::GetFullPath($cli)) { throw 'Native compiler payload missing.' }
    $installed = @(Get-ChildItem -LiteralPath (Split-Path $cli) -Recurse -File | ForEach-Object FullName | Sort-Object)
    Assert-Same @($toolFiles | Sort-Object) $installed 'Installed Native tool membership differs from verified archive.'
    foreach ($name in $fixtureFiles) { Copy-Item -LiteralPath (Join-Path $fixture $name) -Destination $source; $borrowed += Join-Path $fixture $name }
    $folders = @(Get-ChildItem -LiteralPath (Join-Path $VerificationRoot 'smoke/obj/NativePackageSmoke') -Filter wxsg -Recurse -Directory |
        Where-Object { $_.Parent.Parent.Name -eq 'NativePackageSmoke' })
    if ($folders.Count -ne 1) { throw 'Expected one verified smoke context.' }
    $template = Read-WxsgPublication $folders[0].FullName
    $expectedSourceNames = @($template.Document.SelectNodes('/NativeOutputs/Source') |
        ForEach-Object { [IO.Path]::GetFileName($_.GetAttribute('Path')) } | Sort-Object)
    $borrowed += @($template.OwnedFiles)
    $request = Read-WxsgPublicationXml ([IO.File]::ReadAllBytes($template.InputsPath))
    $originalProject = [IO.Path]::GetFullPath($request.DocumentElement.GetAttribute('ProjectDirectory'))
    foreach ($item in $request.SelectNodes('/NativeCompilation/*/Item')) {
        $path = [IO.Path]::GetFullPath($item.GetAttribute('Path')); $borrowed += $path
        if ($path.StartsWith($originalProject + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
            $relative = [IO.Path]::GetRelativePath($originalProject,$path)
            $copied = Join-Path $source $relative
            if ($relative -notin $fixtureFiles -or
                [IO.File]::ReadAllText($path).Replace("`r`n","`n") -cne [IO.File]::ReadAllText($copied).Replace("`r`n","`n")) {
                throw 'Captured authored input differs from maintained fixture beyond checkout line endings.'
            }
            # Git may check out CRLF while the local worktree has LF. Prepare the
            # exact verified bytes, after proving current fixture text agrees.
            Copy-Item -LiteralPath $path -Destination $copied -Force
            $item.SetAttribute('Path',$copied)
        }
    }
    $request.DocumentElement.SetAttribute('ProjectDirectory',$source)
    $request.DocumentElement.SetAttribute('IntermediateDirectory',$intermediate)
    $request.DocumentElement.SetAttribute('ContextSourcePath',(Join-Path $wxsg 'native.context.g.cs'))
    $request.DocumentElement.SetAttribute('ProjectName','NativePackageSmoke')
    $request.DocumentElement.RemoveAttribute('PublicationSchemaVersion')
    $protected = @(Snapshot-Files $borrowed)
    $helperRoot = Join-Path $repo 'tests/NativeCliCancellationProbe'
    $generatorRoot = Join-Path $repo 'tests/NativeInterruptionGenerator'
    # These projects are test infrastructure. Restore their dependencies in the
    # current run instead of relying on the package verification cache.
    $harnessConfig = Join-Path $repo 'NuGet.Config'
    $common = @('-c','Release','--verbosity','quiet','--disable-build-servers','-nr:false','-p:UseSharedCompilation=false',
        "-p:RestorePackagesPath=$env:NUGET_PACKAGES","-p:RestoreConfigFile=$harnessConfig",'-p:RestoreFallbackFolders=',
        '-p:RestoreAdditionalProjectFallbackFolders=','-p:RestoreAdditionalProjectSources=','-p:NuGetAudit=false')
    Run-DotNet 'build-helper' (@('build',(Join-Path $helperRoot 'NativeCliCancellationProbe.csproj'),'-f','net10.0-windows',
        '--artifacts-path',(Join-Path $OutputRoot 'helper')) + $common)
    Run-DotNet 'build-generator' (@('build',(Join-Path $generatorRoot 'NativeInterruptionGenerator.csproj'),'-f','net8.0',
        '--artifacts-path',(Join-Path $OutputRoot 'generator')) + $common)
    $helper = Join-Path $OutputRoot 'helper/bin/NativeCliCancellationProbe/release/NativeCliCancellationProbe.dll'
    $generator = Join-Path $OutputRoot 'generator/bin/NativeInterruptionGenerator/release/Wxsg.NativeInterruptionGenerator.dll'
    [IO.File]::WriteAllText($gatePath,'')
    foreach ($pair in @(@('Analyzers',$generator),@('AdditionalFiles',$gatePath))) {
        $group = $request.SelectSingleNode('/NativeCompilation/'+$pair[0])
        if ($null -eq $group) { $group = $request.CreateElement($pair[0]); [void]$request.DocumentElement.AppendChild($group) }
        $item = $request.CreateElement('Item'); $item.SetAttribute('Path',$pair[1]); [void]$group.AppendChild($item)
    }
    [IO.File]::WriteAllText($requestPath,$request.OuterXml,[Text.UTF8Encoding]::new($false))
    Run-DotNet '01-baseline' @($cli,$requestPath)
    $baseline = Publication; Require-NoStage
    $result.Phases += [pscustomobject]@{ Name='01-baseline'; Publication=$baseline }
    $selected = Join-Path $source 'SelectedView.xaml'
    $original = [IO.File]::ReadAllText($selected)
    if ($original.Split('Count > 0').Count -ne 2) { throw 'Expected one expression edit target.' }
    [IO.File]::WriteAllText($selected,$original.Replace('Count > 0','Count > 1'))
    [IO.File]::WriteAllText($gatePath,"standalone-cancellation`n$signalPath`n$releasePath`n")
    $inputs = @(Snapshot-Files (@($request.SelectNodes('/NativeCompilation/*/Item') | ForEach-Object { $_.GetAttribute('Path') }) + @($requestPath,$generator,$helper)))
    $helperResult = Join-Path $OutputRoot '02-cancellation.json'
    $cliStderr = Join-Path $OutputRoot '02-cli.stderr.log'
    $start = [Diagnostics.ProcessStartInfo]::new((Get-Command dotnet -CommandType Application | Select-Object -First 1).Source)
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true
    $probeArguments = @($helper,$start.FileName,$cli,$requestPath,$signalPath,$helperResult,
        (Join-Path $OutputRoot '02-cli.stdout.log'),$cliStderr,$OutputRoot)
    foreach ($argument in $probeArguments) { $start.ArgumentList.Add($argument) }
    $child = [Diagnostics.Process]::Start($start)
    try {
        if (-not $child.WaitForExit(65000)) { $child.Kill($true); throw 'Cancellation helper timed out and needed cleanup; not a pass.' }
        if ($child.ExitCode -ne 0) { throw "Cancellation helper failed. See $helperResult" }
    } catch {
        foreach ($log in $helperResult, $cliStderr) {
            foreach ($line in Get-Content -LiteralPath $log -Tail 15 -ErrorAction SilentlyContinue) {
                Write-Host "[$([IO.Path]::GetFileName($log))] $($line.Substring(0, [Math]::Min($line.Length, 1000)))"
            }
        }
        throw
    } finally { $child.Dispose() }
    $cancelled = Get-Content -LiteralPath $helperResult -Raw | ConvertFrom-Json
    if ($cancelled.Passed -ne $true) { throw 'Cancellation helper did not pass.' }
    $signalHash = (Get-FileHash -LiteralPath $signalPath -Algorithm SHA256).Hash
    foreach ($suffix in '.canceled','.managed-exit') {
        $eventPath = $signalPath + $suffix
        if (!(Test-Path -LiteralPath $eventPath -PathType Leaf) -or
            (Get-FileHash -LiteralPath $eventPath -Algorithm SHA256).Hash -cne $signalHash) {
            throw "Expected the signal-matched CLI cancellation receipt: $eventPath."
        }
    }
    Assert-Same $baseline (Publication) 'Cancelled standalone CLI changed last-good publication/context/owned files.'
    Assert-Same $inputs @(Snapshot-Files @($inputs.Path)) 'Cancellation changed authored/captured/helper inputs.'
    Require-NoStage
    if (Test-Path -LiteralPath $releasePath) { throw 'Cancellation was substituted with generator release.' }
    $result.Phases += [pscustomobject]@{ Name='02-cancellation'; Process=$cancelled; PeerCancellationObserved=$true
        ManagedExitObserved=$true; PriorPublicationRetained=$true; PrivateStageRemoved=$true; InputsUnchanged=$true }
    [IO.File]::WriteAllText($gatePath,'')
    Run-DotNet '03-recovery' @($cli,$requestPath)
    $recovered = Publication; Require-NoStage
    if ($recovered.ManifestPath -ceq $baseline.ManifestPath -or $recovered.InputSignature -ceq $baseline.InputSignature -or
        $recovered.FactorySHA256 -ceq $baseline.FactorySHA256) { throw 'Recovery did not publish the changed expression factory.' }
    $result.Phases += [pscustomobject]@{ Name='03-recovery'; Publication=$recovered }
    Run-DotNet '04-identical-rerun' @($cli,$requestPath)
    Assert-Same $recovered (Publication) 'Identical recovery rerun changed authority/dependencies or timestamps.'
    Require-NoStage
    $result.Phases += [pscustomobject]@{ Name='04-identical-rerun'; ExactPublicationReused=$true }
    $result.Passed = $true
} catch { $result.Failure = $_.Exception.ToString(); throw }
finally {
    try {
        if ($protected.Count) { Assert-Same $protected @(Snapshot-Files @($protected.Path)) 'Borrowed verified/compiler/fixture inputs changed.' }
        $result.ProtectedInputsUnchanged = $true
    } catch { $result.Passed=$false; $result.Failure=$_.Exception.ToString(); throw }
    finally {
        $result | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
        Pop-Location
        foreach ($name in $environmentNames) {
            $restoreValue = $previous[$name]
            if ($null -eq $restoreValue) { $restoreValue = [NullString]::Value }
            [Environment]::SetEnvironmentVariable($name,$restoreValue,'Process')
        }
    }
}
[pscustomobject]@{ Passed=$result.Passed; PackageVersion=$version; Phases=$result.Phases.Count; Scope=$result.Scope; Published=$false } | ConvertTo-Json
