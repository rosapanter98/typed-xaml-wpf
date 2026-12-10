#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Native CLI concurrency requires Windows.' }
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')
foreach ($path in @($VerificationRoot,$OutputRoot)) {
    if (-not [IO.Path]::IsPathFullyQualified($path)) { throw 'Both roots must be absolute.' }
}
$VerificationRoot = (Resolve-Path -LiteralPath $VerificationRoot).Path.TrimEnd('\','/')
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot).TrimEnd('\','/')
if ((Test-Path -LiteralPath $OutputRoot) -or
    $OutputRoot.StartsWith($VerificationRoot + '\',[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Use a fresh OutputRoot separate from the verified package.'
}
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
    if (-not $path.StartsWith($VerificationRoot + '\',[StringComparison]::OrdinalIgnoreCase) -or
        -not (Test-Path -LiteralPath $path)) { throw 'Verified package inputs must belong to VerificationRoot.' }
}
$cacheId = $packageId.ToLowerInvariant()
$cacheVersion = $version.ToLowerInvariant()
$cached = Join-Path $packages "$cacheId/$cacheVersion/$cacheId.$cacheVersion.nupkg"
foreach ($path in @($archive,$cached)) {
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne $verified.PackageSHA256) { throw 'Exact verified archive required.' }
}
$cacheRoot = Split-Path $cached
$cli = Join-Path $cacheRoot 'buildTransitive/native/net8.0/XamlToCSharpGenerator.Native.WPF.Compiler.dll'
$dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
$fixture = Join-Path $repo 'tests/NativePackageSmoke'
$fixtureFiles = @('NativePackageSmoke.csproj','NativeView.xaml','NativeView.xaml.cs','Program.cs',
    'Resources.xaml','SelectedView.xaml','SelectedView.xaml.cs','SmokeModel.cs','ColumnReadProbe.cs', 'DataTriggerReadProbe.cs')
$generatorRoot = Join-Path $repo 'tests/NativeInterruptionGenerator'
New-Item -ItemType Directory -Path $OutputRoot | Out-Null
$result = [ordered]@{ Passed=$false; PackageVersion=$version; PackageSHA256=$verified.PackageSHA256
    Scope='Concurrent standalone publication and contention with packaged MSBuild Clean while both CLI peers are paused.'
    Cases=@(); CleanupKilled=@(); Failure=$null; AppBuilt=$false; PresentedUi=$false; Published=$false }
$live = [Collections.Generic.List[object]]::new()
$protected = @()

function Snapshot-Files([string[]]$Paths) {
    @($Paths | Sort-Object -Unique | ForEach-Object {
        $item = Get-Item -LiteralPath $_
        [pscustomobject]@{ Path=$item.FullName; SHA256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash
            Length=$item.Length; UtcTicks=$item.LastWriteTimeUtc.Ticks }
    })
}
function Assert-Same($Before,$After,[string]$Message) {
    if (($Before | ConvertTo-Json -Depth 10 -Compress) -cne ($After | ConvertTo-Json -Depth 10 -Compress)) { throw $Message }
}
function Require-NoStage([string]$WxsgRoot) {
    $stage = Join-Path $WxsgRoot 'native-staging'
    if ((Test-Path -LiteralPath $stage) -and @(Get-ChildItem -LiteralPath $stage -Force).Count) { throw 'CLI left private staging behind.' }
}
function Copy-OwnerSource([string]$Destination) {
    New-Item -ItemType Directory -Path $Destination | Out-Null
    foreach ($name in $fixtureFiles) { Copy-Item -LiteralPath (Join-Path $fixture $name) -Destination $Destination }
    foreach ($item in $captured.SelectNodes('/NativeCompilation/*/Item')) {
        $path = [IO.Path]::GetFullPath($item.GetAttribute('Path'))
        if (-not $path.StartsWith($originalProject + '\',[StringComparison]::OrdinalIgnoreCase)) { continue }
        $relative = [IO.Path]::GetRelativePath($originalProject,$path)
        $copy = Join-Path $Destination $relative
        if ($relative -notin $fixtureFiles -or
            [IO.File]::ReadAllText($path).Replace("`r`n","`n") -cne [IO.File]::ReadAllText($copy).Replace("`r`n","`n")) {
            throw 'Captured authored input differs from the maintained fixture beyond checkout line endings.'
        }
        Copy-Item -LiteralPath $path -Destination $copy -Force
    }
}
function New-Request([string]$OwnerSource,[string]$ProjectName,[string]$Intermediate,[string]$Selected,
    [string]$Gate,[string]$ManifestPath) {
    $request = [Xml.XmlDocument]$captured.CloneNode($true)
    foreach ($item in $request.SelectNodes('/NativeCompilation/*/Item')) {
        $path = [IO.Path]::GetFullPath($item.GetAttribute('Path'))
        if ($path.StartsWith($originalProject + '\',[StringComparison]::OrdinalIgnoreCase)) {
            $relative = [IO.Path]::GetRelativePath($originalProject,$path)
            $item.SetAttribute('Path',$(if ($relative -eq 'SelectedView.xaml') { $Selected } else { Join-Path $OwnerSource $relative }))
        }
    }
    $request.DocumentElement.SetAttribute('ProjectDirectory',$OwnerSource)
    $request.DocumentElement.SetAttribute('ProjectName',$ProjectName)
    $request.DocumentElement.SetAttribute('IntermediateDirectory',$Intermediate)
    $request.DocumentElement.SetAttribute('ContextSourcePath',(Join-Path $Intermediate 'wxsg/native.context.g.cs'))
    $request.DocumentElement.RemoveAttribute('PublicationSchemaVersion')
    foreach ($pair in @(@('Analyzers',$generator),@('AdditionalFiles',$Gate))) {
        $group = $request.SelectSingleNode('/NativeCompilation/'+$pair[0])
        if ($null -eq $group) { $group = $request.CreateElement($pair[0]); [void]$request.DocumentElement.AppendChild($group) }
        $item = $request.CreateElement('Item'); $item.SetAttribute('Path',$pair[1]); [void]$group.AppendChild($item)
    }
    [IO.File]::WriteAllText($ManifestPath,$request.OuterXml,[Text.UTF8Encoding]::new($false))
    [pscustomobject]@{ Path=$ManifestPath; Document=$request; OwnerSource=$OwnerSource; ProjectName=$ProjectName; Selected=$Selected }
}
function New-Gate([string]$Directory,[string]$Phase,[bool]$PerProcess) {
    New-Item -ItemType Directory -Path $Directory | Out-Null
    $request = Join-Path $Directory 'wxsg-interruption.request'
    $signal = Join-Path $Directory $(if ($PerProcess) { 'ready-{pid}.json' } else { 'ready.json' })
    $release = Join-Path $Directory 'release'
    [IO.File]::WriteAllText($request,"$Phase`n$signal`n$release`n")
    [pscustomobject]@{ Request=$request; Signal=$signal; Release=$release; Phase=$Phase }
}
function New-Selected([string]$Directory,[int]$Threshold) {
    New-Item -ItemType Directory -Path $Directory | Out-Null
    $path = Join-Path $Directory 'SelectedView.xaml'
    $text = [IO.File]::ReadAllText((Join-Path $fixture 'SelectedView.xaml'))
    if ($text.Split('Count > 0').Count -ne 2) { throw 'Expected one selected expression predicate.' }
    [IO.File]::WriteAllText($path,$text.Replace('Count > 0','Count > '+$Threshold),[Text.UTF8Encoding]::new($false))
    $path
}
function Start-Native([string]$Name,$Request,$Gate,[string]$CaseRoot) {
    $start = [Diagnostics.ProcessStartInfo]::new($dotnet)
    $start.UseShellExecute=$false; $start.CreateNoWindow=$true
    $start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true; $start.WorkingDirectory=$CaseRoot
    $start.ArgumentList.Add($cli); $start.ArgumentList.Add($Request.Path)
    $stdout = Join-Path $CaseRoot ($Name+'.stdout.log'); $stderr = Join-Path $CaseRoot ($Name+'.stderr.log')
    $outFile = [IO.FileStream]::new($stdout,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    $errFile = [IO.FileStream]::new($stderr,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    $process = [Diagnostics.Process]::Start($start)
    $state = [pscustomobject]@{ Name=$Name; Process=$process; StartTicks=$process.StartTime.ToUniversalTime().Ticks
        Request=$Request; Gate=$Gate; Stdout=$stdout; Stderr=$stderr; OutFile=$outFile; ErrFile=$errFile
        OutTask=$process.StandardOutput.BaseStream.CopyToAsync($outFile); ErrTask=$process.StandardError.BaseStream.CopyToAsync($errFile)
        Ready=$null; Completed=$false; ExitCode=$null }
    $live.Add($state)
    @($dotnet,$cli,$Request.Path) | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $CaseRoot ($Name+'.arguments.json'))
    $state
}
function Complete-Native($State) {
    if (-not $State.Process.WaitForExit(30000)) { throw "Native process $($State.Name) did not terminate within 30 seconds." }
    if (-not $State.OutTask.Wait(5000) -or -not $State.ErrTask.Wait(5000)) { throw 'Redirected Native output did not finish.' }
    $State.OutFile.Dispose(); $State.ErrFile.Dispose()
    $State.Completed=$true; $State.ExitCode=$State.Process.ExitCode
    [pscustomobject]@{ Name=$State.Name; ProcessId=$State.Process.Id; StartTimeUtcTicks=$State.StartTicks
        ExitCode=$State.ExitCode; Signal=$State.Ready; Stdout=$State.Stdout; Stderr=$State.Stderr }
}
function Wait-BothReady($States) {
    $wait = [Diagnostics.Stopwatch]::StartNew()
    while (@($States | Where-Object { $null -eq $_.Ready }).Count) {
        foreach ($state in $States) {
            if ($null -ne $state.Ready) { continue }
            if ($state.Process.HasExited) { $null=Complete-Native $state; throw "Native process $($state.Name) exited before both peers were ready. See $($state.Stderr)" }
            $path = $state.Gate.Signal.Replace('{pid}',[string]$state.Process.Id)
            if (-not (Test-Path -LiteralPath $path)) { continue }
            $signal = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
            if ($signal.Phase -cne $state.Gate.Phase -or $signal.ProcessId -ne $state.Process.Id -or
                $signal.StartTimeUtcTicks -ne $state.StartTicks -or $state.Process.StartTime.ToUniversalTime().Ticks -ne $state.StartTicks -or
                [IO.Path]::GetFullPath($signal.CompilerAssembly) -ine [IO.Path]::GetFullPath($cli) -or
                $signal.GeneratorModuleVersionId -ine $generatorMvid -or (Test-Path -LiteralPath $state.Gate.Release)) {
                throw 'Ready signal does not identify the exact live Native process, compiler, peer and phase.'
            }
            $state.Ready=$signal
        }
        if ($wait.Elapsed -gt [TimeSpan]::FromSeconds(40)) { throw 'Both Native peers did not reach the pre-mutation gate within 40 seconds.' }
        if (@($States | Where-Object { $null -eq $_.Ready }).Count) { Start-Sleep -Milliseconds 25 }
    }
    if (@($States | Where-Object { $_.Process.HasExited }).Count) { throw 'A ready process is no longer live.' }
}
function Publication-Evidence([string]$WxsgRoot) {
    $publication = Read-WxsgPublication $WxsgRoot
    if ($publication.Version -ne 2) { throw 'Unexpected publication version.' }
    $logical = @($publication.Document.SelectNodes('/NativeOutputs/Page') | ForEach-Object { $_.GetAttribute('TargetPath') } | Sort-Object)
    $records = @($publication.RecordPaths | Sort-Object | ForEach-Object {
        $record = Read-WxsgCommittedPublication -Path $_ -WxsgRoot $WxsgRoot -RecordPaths $publication.RecordPaths
        $header = $record.Document.DocumentElement
        $context = Read-WxsgPublicationXml ([IO.File]::ReadAllBytes($record.InputsPath))
        $selected = @($context.SelectNodes('/NativeCompilation/Pages/Item') | Where-Object { $_.GetAttribute('TargetPath').Replace('\','/') -ceq 'SelectedView.xaml' })
        if ($selected.Count -ne 1) { throw 'Committed context lost the selected page identity.' }
        $selectedPath = [IO.Path]::GetFullPath($selected[0].GetAttribute('Path'))
        $selectedText = [IO.File]::ReadAllText($selectedPath)
        $predicate = [regex]::Matches($selectedText,'Count > (?<value>[01])')
        if ($predicate.Count -ne 1) { throw 'Committed context selected expression is not a known request.' }
        $recordTargets = @($record.Document.SelectNodes('/NativeOutputs/Page') | ForEach-Object { $_.GetAttribute('TargetPath') } | Sort-Object)
        Assert-Same $expectedTargets $recordTargets 'Committed logical page identities changed.'
        $sourceNames = @($record.Document.SelectNodes('/NativeOutputs/Source') |
            ForEach-Object { [IO.Path]::GetFileName($_.GetAttribute('Path')) } | Sort-Object)
        Assert-Same $expectedSourceNames $sourceNames 'Committed generated source membership changed.'
        $factory = $record.Document.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]") |
            ForEach-Object { $_.GetAttribute('Path') } | Where-Object { [IO.Path]::GetFileName($_) -ceq $selectedFactoryName }
        $factoryPredicates = [regex]::Matches([IO.File]::ReadAllText($factory),'\bCount\s*>\s*(?<value>[01])\b')
        if ($factoryPredicates.Count -ne 1 -or $factoryPredicates[0].Groups['value'].Value -cne $predicate[0].Groups['value'].Value) {
            throw 'Committed factory and its own captured selected input describe different predicates.'
        }
        [pscustomobject]@{ Record=$record.ManifestPath; InputSignature=$record.InputSignature
            ProjectName=$header.GetAttribute('ProjectName'); ProjectDirectory=$header.GetAttribute('ProjectDirectory')
            ContextInputs=$record.InputsPath; SelectedPath=$selectedPath; Predicate=[int]$predicate[0].Groups['value'].Value
            FactorySHA256=(Get-FileHash -LiteralPath $factory -Algorithm SHA256).Hash }
    })
    [pscustomobject]@{ ManifestPath=$publication.ManifestPath; InputSignature=$publication.InputSignature; LogicalPages=$logical
        Records=$records; Files=@(Snapshot-Files (@($publication.OwnedFiles)+@($publication.DependencyFiles)+@($publication.RecordPaths))) }
}
function Test-CleanAgainstCli([string]$CaseRoot, [string]$Project, [string]$Intermediate, [string[]]$Options, $States) {
    $wxsg = Join-Path $Intermediate 'wxsg'
    $staging = Join-Path $wxsg 'native-staging'
    $activeStages = @(Get-ChildItem -LiteralPath $staging -Directory | Sort-Object FullName | Select-Object -ExpandProperty FullName)
    if ($activeStages.Count -ne $States.Count) { throw 'Each ready CLI process must own private staging.' }
    $before = Publication-Evidence $wxsg
    $log = Join-Path $CaseRoot 'msbuild-clean.log'
    & $dotnet clean $Project @Options *> $log
    $exitCode = $LASTEXITCODE
    $errors = @(Select-String -LiteralPath $log -Pattern '\berror [A-Z]+\d+:')
    if ($exitCode -eq 0 -or !$errors.Count -or
        @($errors | Where-Object Line -NotMatch '\berror TX0315: The intermediate output directory is already in use by another build\.').Count) {
        Get-Content -LiteralPath $log -Tail 25 | Write-Host
        throw 'MSBuild Clean must reject the active standalone preparations with TX0315.'
    }
    if (@($States | Where-Object { $_.Process.HasExited }).Count) { throw 'A standalone preparation exited during the Clean attempt.' }
    Assert-Same $activeStages @(Get-ChildItem -LiteralPath $staging -Directory | Sort-Object FullName | Select-Object -ExpandProperty FullName) 'MSBuild Clean changed active CLI stages.'
    Assert-Same $before (Publication-Evidence $wxsg) 'MSBuild Clean changed the existing authority.'
}

function Input-Snapshot($Requests) {
    $paths = @($generator)
    foreach ($request in $Requests) { $paths += $request.Path; $paths += @($request.Document.SelectNodes('/NativeCompilation/*/Item') | ForEach-Object { $_.GetAttribute('Path') }) }
    Snapshot-Files $paths
}

$environmentNames = @('TEMP','TMP','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH','NUGET_SCRATCH',
    'DOTNET_CLI_HOME','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','DOTNET_GENERATE_ASPNET_CERTIFICATE','DOTNET_CLI_TELEMETRY_OPTOUT')
$previous = @{}
foreach ($name in $environmentNames) { $previous[$name] = [Environment]::GetEnvironmentVariable($name,'Process') }
Push-Location $repo
try {
    $env:TEMP=Join-Path $OutputRoot 'tmp'; $env:TMP=$env:TEMP; $env:NUGET_PACKAGES=$packages
    $env:NUGET_HTTP_CACHE_PATH=Join-Path $OutputRoot 'http-cache'; $env:NUGET_PLUGINS_CACHE_PATH=Join-Path $OutputRoot 'plugin-cache'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:NUGET_SCRATCH=Join-Path $OutputRoot 'scratch'; $env:DOTNET_CLI_HOME=Join-Path $OutputRoot 'cli-home'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'; $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
    New-Item -ItemType Directory -Path $env:TEMP,$env:DOTNET_CLI_HOME | Out-Null
    $borrowed = @($archive,$cached,$config,(Join-Path $VerificationRoot 'result.json'),$PSCommandPath,
        (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1'),(Join-Path $generatorRoot 'InterruptionGenerator.cs'),
        (Join-Path $generatorRoot 'NativeInterruptionGenerator.csproj'))
    $tools = @(); $zip=[IO.Compression.ZipFile]::OpenRead($archive)
    try {
        foreach ($entry in $zip.Entries) {
            if (-not $entry.FullName.StartsWith('buildTransitive/native/net8.0/',[StringComparison]::Ordinal) -or $entry.FullName.EndsWith('/')) { continue }
            $path=[IO.Path]::GetFullPath((Join-Path $cacheRoot $entry.FullName)); $tools += $path; $stream=$entry.Open()
            try { $hash=Get-WxsgPublicationHash -Stream $stream } finally { $stream.Dispose() }
            if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne $hash) { throw 'Installed Native tool differs from verified archive.' }
        }
    } finally { $zip.Dispose() }
    if (-not $tools.Count -or $tools -notcontains [IO.Path]::GetFullPath($cli)) { throw 'Native compiler payload missing.' }
    Assert-Same @($tools | Sort-Object) @(Get-ChildItem -LiteralPath (Split-Path $cli) -Recurse -File | ForEach-Object FullName | Sort-Object) 'Installed Native tool membership differs.'
    $borrowed += $tools; $borrowed += @($fixtureFiles | ForEach-Object { Join-Path $fixture $_ })
    $folders=@(Get-ChildItem -LiteralPath (Join-Path $VerificationRoot 'smoke/obj/NativePackageSmoke') -Filter wxsg -Recurse -Directory | Where-Object { $_.Parent.Parent.Name -eq 'NativePackageSmoke' })
    if ($folders.Count -ne 1) { throw 'Expected one verified smoke context.' }
    $template=Read-WxsgPublication $folders[0].FullName; $borrowed += @($template.OwnedFiles)
    $captured=Read-WxsgPublicationXml ([IO.File]::ReadAllBytes($template.InputsPath))
    $originalProject=[IO.Path]::GetFullPath($captured.DocumentElement.GetAttribute('ProjectDirectory'))
    $expectedTargets=@($captured.SelectNodes('/NativeCompilation/Pages/Item') | ForEach-Object { $_.GetAttribute('TargetPath') } | Sort-Object)
    $expectedSourceNames = @($template.Document.SelectNodes('/NativeOutputs/Source') |
        ForEach-Object { [IO.Path]::GetFileName($_.GetAttribute('Path')) } | Sort-Object)
    $templateFactories = @($template.Document.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]") |
        ForEach-Object { $_.GetAttribute('Path') })
    $selectedFactories = @($templateFactories | Where-Object { [IO.File]::ReadAllText($_) -cmatch '\bCount\s*>\s*0\b' })
    if ($selectedFactories.Count -ne 1) { throw 'Expected one verified generated source for the selected page predicate.' }
    $selectedFactoryName = [IO.Path]::GetFileName($selectedFactories[0])
    $borrowed += @($captured.SelectNodes('/NativeCompilation/*/Item') | ForEach-Object { $_.GetAttribute('Path') })
    $protected=@(Snapshot-Files $borrowed)
    # Restore the pause generator separately from the verified package cache.
    $generatorPackages=Join-Path $OutputRoot 'generator/packages'
    $arguments=@('build',(Join-Path $generatorRoot 'NativeInterruptionGenerator.csproj'),'-f','net8.0','-c','Release',
        '--artifacts-path',(Join-Path $OutputRoot 'generator'),'--verbosity','quiet',
        "-p:RestorePackagesPath=$generatorPackages","-p:RestoreConfigFile=$config",'-p:RestoreFallbackFolders=',
        '-p:RestoreAdditionalProjectFallbackFolders=','-p:RestoreAdditionalProjectSources=','-p:NuGetAudit=false')
    & $dotnet @arguments *> (Join-Path $OutputRoot 'build-generator.log')
    if ($LASTEXITCODE -ne 0) { throw 'Pause generator build failed. See build-generator.log.' }
    $generator=Join-Path $OutputRoot 'generator/bin/NativeInterruptionGenerator/release/Wxsg.NativeInterruptionGenerator.dll'
    $generatorMvid=[Reflection.Assembly]::LoadFile($generator).ManifestModule.ModuleVersionId.ToString('D')

    foreach ($kind in @('distinct-owners','same-owner-distinct','same-owner-identical','msbuild-clean')) {
        Write-Host $kind
        $caseRoot=Join-Path $OutputRoot $kind; New-Item -ItemType Directory -Path $caseRoot | Out-Null
        $intermediate=Join-Path $caseRoot 'intermediate'; $wxsg=Join-Path $intermediate 'wxsg'
        $case=[ordered]@{ Name=$kind; Passed=$false; Processes=@(); BothReadyBeforeRelease=$false; Publication=$null }
        $result.Cases += $case
        $sourceA=Join-Path $caseRoot 'A/source'; Copy-OwnerSource $sourceA
        if ($kind -eq 'distinct-owners') {
            $sourceB=Join-Path $caseRoot 'B/source'; Copy-OwnerSource $sourceB
            $gateA=New-Gate (Join-Path $caseRoot 'A/gates') ($kind+'-A') $false
            $gateB=New-Gate (Join-Path $caseRoot 'B/gates') ($kind+'-B') $false
            $a=New-Request $sourceA 'OwnerA' $intermediate (Join-Path $sourceA 'SelectedView.xaml') $gateA.Request (Join-Path $caseRoot 'A.xml')
            $b=New-Request $sourceB 'OwnerB' $intermediate (Join-Path $sourceB 'SelectedView.xaml') $gateB.Request (Join-Path $caseRoot 'B.xml')
        } else {
            $gateA=New-Gate (Join-Path $caseRoot 'gates') $kind $true; $gateB=$gateA
            if ($kind -eq 'same-owner-distinct') {
                $selectedA=New-Selected (Join-Path $sourceA 'variant-A') 0
                $selectedB=New-Selected (Join-Path $sourceA 'variant-B') 1
                $a=New-Request $sourceA 'SharedOwner' $intermediate $selectedA $gateA.Request (Join-Path $caseRoot 'A.xml')
                $b=New-Request $sourceA 'SharedOwner' $intermediate $selectedB $gateB.Request (Join-Path $caseRoot 'B.xml')
            } else {
                $owner = 'SharedOwner'
                if ($kind -eq 'msbuild-clean') {
                    $project = Join-Path $sourceA 'NativePackageSmoke.csproj'
                    $packageOptions = @("-p:WxsgPackageId=$packageId", "-p:WxsgPackageVersion=$version", "-p:RestorePackagesPath=$packages",
                        "-p:RestoreSources=$feed", "-p:RestoreConfigFile=$config", '-p:RestoreFallbackFolders=',
                        '-p:RestoreAdditionalProjectFallbackFolders=', '-p:RestoreAdditionalProjectSources=', '-p:NuGetAudit=false')
                    $msbuildOptions = @('-c','Release','-nr:false','-p:UseSharedCompilation=false',"-p:IntermediateOutputPath=$intermediate/") + $packageOptions
                    $seedLog = Join-Path $caseRoot 'msbuild-seed.log'
                    & $dotnet build $project @msbuildOptions *> $seedLog
                    if ($LASTEXITCODE -ne 0) { Get-Content -LiteralPath $seedLog -Tail 25 | Write-Host; throw 'Could not seed the MSBuild publication.' }
                    $seed = Publication-Evidence $wxsg
                    if ($seed.Records.Count -ne 1) { throw 'The Clean probe requires one prior MSBuild publication.' }
                    $owner = 'NativePackageSmoke'
                }
                $a=New-Request $sourceA $owner $intermediate (Join-Path $sourceA 'SelectedView.xaml') $gateA.Request (Join-Path $caseRoot 'request.xml')
                $b=$a
            }
        }
        $inputs=@(Input-Snapshot @($a,$b)); $inputs | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $caseRoot 'inputs-before.json')
        $processA=Start-Native 'A' $a $gateA $caseRoot; $processB=Start-Native 'B' $b $gateB $caseRoot
        Wait-BothReady @($processA,$processB); $case.BothReadyBeforeRelease=$true
        if ($kind -eq 'msbuild-clean') {
            Test-CleanAgainstCli $caseRoot $project $intermediate $msbuildOptions @($processA,$processB)
            $case.MSBuildCleanRejected = $true
        }
        if ($kind -eq 'distinct-owners') {
            [IO.File]::WriteAllText($gateA.Release,'release')
            $case.Processes += Complete-Native $processA
            if ($processA.ExitCode -ne 0) { throw 'OwnerA did not publish successfully.' }
            $authority=Publication-Evidence $wxsg
            $authority | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $caseRoot 'A-authority.json')
            [IO.File]::WriteAllText($gateB.Release,'release')
            $case.Processes += Complete-Native $processB
            $case.Publication=Publication-Evidence $wxsg
            if ($processB.ExitCode -ne 1) { throw "OwnerB must reject different-project ownership with exit 1; observed $($processB.ExitCode)." }
            $diagnostics=[IO.File]::ReadAllText($processB.Stdout)+[IO.File]::ReadAllText($processB.Stderr)
            if ($diagnostics -cnotmatch 'error (?:TX|WXSG)0306:.*different project') { throw 'Expected a different-project TX0306 diagnostic.' }
            Assert-Same $authority $case.Publication 'Rejected OwnerB changed OwnerA authority/context/inputs/files or timestamps.'
            if ($case.Publication.Records.Count -ne 1 -or $case.Publication.Records[0].ProjectName -cne 'OwnerA') { throw 'Different owners committed to one intermediate directory.' }
        } else {
            [IO.File]::WriteAllText($gateA.Release,'release')
            $case.Processes += Complete-Native $processA; $case.Processes += Complete-Native $processB
            if ($processA.ExitCode -ne 0 -or $processB.ExitCode -ne 0) { throw 'Concurrent requests from the same owner must both succeed.' }
            $case.Publication=Publication-Evidence $wxsg
            $expectedRecords=if ($kind -eq 'same-owner-identical') { 1 } else { 2 }
            if ($case.Publication.Records.Count -ne $expectedRecords -or
                @($case.Publication.Records | Where-Object { $_.ProjectName -cne $a.ProjectName -or $_.ProjectDirectory -ine $sourceA }).Count) { throw 'Concurrent same-owner authority is incomplete or has the wrong owner.' }
            if ($kind -eq 'same-owner-distinct') {
                if (@($case.Publication.Records.InputSignature | Sort-Object -Unique).Count -ne 2) { throw 'Distinct requests were incorrectly reused.' }
                Assert-Same @(@($a.Selected,$b.Selected) | ForEach-Object { [IO.Path]::GetFullPath($_) } | Sort-Object) @($case.Publication.Records.SelectedPath | Sort-Object) 'Committed records do not cover both submitted selected paths.'
                Assert-Same @(0,1) @($case.Publication.Records.Predicate | Sort-Object) 'Committed records do not cover both submitted predicates.'
            }
        }
        Require-NoStage $wxsg
        Assert-Same $inputs @(Snapshot-Files @($inputs.Path)) 'Concurrent preparation changed captured/authored inputs.'
        $case.InputsUnchanged=$true; $case.PrivateStagesRemoved=$true; $case.Passed=$true
    }
    $result.Passed=$result.Cases.Count -eq 4 -and @($result.Cases | Where-Object { -not $_.Passed }).Count -eq 0
} catch { $result.Failure=$_.Exception.ToString(); throw }
finally {
    foreach ($state in $live) {
        try {
            if (-not $state.Process.HasExited) {
                $result.CleanupKilled += $state.Name; $result.Passed=$false
                $state.Process.Kill(); [void]$state.Process.WaitForExit(5000)
            }
            if (-not $state.Completed) {
                [void]$state.OutTask.Wait(5000); [void]$state.ErrTask.Wait(5000)
                $state.OutFile.Dispose(); $state.ErrFile.Dispose()
            }
        } catch { $result.Passed=$false; $result.Failure += "`nCleanup: " + $_.Exception.ToString() }
        finally { $state.Process.Dispose() }
    }
    try {
        if ($protected.Count) { Assert-Same $protected @(Snapshot-Files @($protected.Path)) 'Verified tool/fixture/captured inputs changed.' }
        $result.ProtectedInputsUnchanged=$true
    } catch { $result.Passed=$false; $result.Failure += "`n" + $_.Exception.ToString(); throw }
    finally {
        $result.NoCleanupKill=$result.CleanupKilled.Count -eq 0
        $result | ConvertTo-Json -Depth 14 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
        Pop-Location
        foreach ($name in $environmentNames) {
            $restoreValue=$previous[$name]; if ($null -eq $restoreValue) { $restoreValue=[NullString]::Value }
            [Environment]::SetEnvironmentVariable($name,$restoreValue,'Process')
        }
    }
}
[pscustomobject]@{ Passed=$result.Passed; PackageVersion=$version; Cases=$result.Cases.Count; NoCleanupKill=$result.NoCleanupKill; Published=$false } | ConvertTo-Json