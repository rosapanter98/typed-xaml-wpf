#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$SdkVersion
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Native WPF verification requires Windows.' }
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')

if (-not [IO.Path]::IsPathFullyQualified($VerificationRoot) -or -not [IO.Path]::IsPathFullyQualified($OutputRoot)) {
    throw 'Both roots must be absolute paths.'
}
$VerificationRoot = (Resolve-Path -LiteralPath $VerificationRoot).Path.TrimEnd('\','/')
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
if ((Test-Path -LiteralPath $OutputRoot) -or
    $OutputRoot.StartsWith($VerificationRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Use a fresh OutputRoot separate from the verified package.'
}
$verified = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if ($verified.Passed -ne $true -or $verified.Published -ne $false -or
    $verified.SmokeResult -cne 'Native package smoke: 12 checks passed.') {
    throw 'VerificationRoot must contain a successful eng/Test-Native.ps1 result.'
}
$packageId = Get-WxsgVerifiedPackageId $verified
$version = [string]$verified.PackageVersion
if ($version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid verified package version.' }
$archive = [IO.Path]::GetFullPath([string]$verified.PackagePath)
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
if ($hash -cne $verified.PackageSHA256) { throw 'The verified package archive hash changed.' }

$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$fixture = Join-Path $repo 'tests/NativePackageSmoke'
$source = Join-Path $OutputRoot 'source'
$feed = Join-Path $OutputRoot 'feed'
$packages = Join-Path $OutputRoot 'packages'
$barrier = Join-Path $OutputRoot 'overlap'
$project = Join-Path $source 'NativePackageSmoke.csproj'
$config = Join-Path $source 'NuGet.Config'
$frameworks = @('net8.0-windows', 'net10.0-windows')
$keys = 'nativeview.baml,resources.baml,selectedview.baml'
New-Item -ItemType Directory -Path $source, $feed, $packages | Out-Null
Get-ChildItem -LiteralPath $fixture -File | Copy-Item -Destination $source
Copy-Item -LiteralPath $archive -Destination $feed
'<configuration><packageSources><clear /></packageSources><fallbackPackageFolders><clear /></fallbackPackageFolders></configuration>' |
    Set-Content -LiteralPath $config -Encoding utf8
if ($SdkVersion) {
    @{ sdk = @{ version = $SdkVersion; rollForward = 'disable' } } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $source 'global.json') -Encoding utf8
} else {
    Copy-Item -LiteralPath (Join-Path $repo 'global.json') -Destination $source
}
$projectText = [IO.File]::ReadAllText($project)
$singleTarget = '<TargetFramework>net10.0-windows</TargetFramework>'
if (-not $projectText.Contains($singleTarget)) { throw 'Expected the package smoke fixture to target net10.0-windows.' }
$projectText.Replace($singleTarget, "<TargetFrameworks>$($frameworks -join ';')</TargetFrameworks>").
    Replace('</Project>', '<Import Project="MultiTargetProbe.targets" /></Project>') |
    Set-Content -LiteralPath $project -Encoding utf8

# A bounded wait in each real inner build proves they reached Native preparation together.
@'
<Project>
  <ItemGroup Condition="'$(NativeMultiTargetDirectSourceGen)' == 'true'">
    <Page Update="Resources.xaml" TypedXamlCompile="false" />
  </ItemGroup>
  <UsingTask TaskName="NativeMultiTargetRendezvous" TaskFactory="RoslynCodeTaskFactory"
             AssemblyFile="$(MSBuildToolsPath)/Microsoft.Build.Tasks.Core.dll">
    <ParameterGroup>
      <Framework ParameterType="System.String" Required="true" />
      <DirectoryPath ParameterType="System.String" Required="true" />
      <IntermediateDirectory ParameterType="System.String" Required="true" />
    </ParameterGroup>
    <Task>
      <Using Namespace="System.Diagnostics" />
      <Using Namespace="System.IO" />
      <Using Namespace="System.Threading" />
      <Code Type="Fragment" Language="cs"><![CDATA[
        Directory.CreateDirectory(DirectoryPath);
        var sibling = Framework == "net8.0-windows" ? "net10.0-windows" : "net8.0-windows";
        var ready = Path.Combine(DirectoryPath, Framework + ".ready");
        var staging = ready + ".tmp";
        File.WriteAllText(staging, IntermediateDirectory);
        File.Move(staging, ready);
        var otherMarker = Path.Combine(DirectoryPath, sibling + ".ready");
        var timeout = Stopwatch.StartNew();
        while (!File.Exists(otherMarker))
        {
            if (timeout.Elapsed.TotalSeconds >= 60)
            {
                Log.LogError("The {0} Native inner build did not reach its sibling within 60 seconds.", Framework);
                return false;
            }
            Thread.Sleep(25);
        }
      ]]></Code>
    </Task>
  </UsingTask>
  <Target Name="MeetNativeMultiTargetSibling" BeforeTargets="_WxsgPrepareNativeXamlCSharp"
          Condition="'$(NativeMultiTargetBarrier)' != '' and '$(TargetFramework)' != ''">
    <NativeMultiTargetRendezvous Framework="$(TargetFramework)" DirectoryPath="$(NativeMultiTargetBarrier)"
        IntermediateDirectory="$(IntermediateOutputPath)" />
  </Target>
  <Target Name="HoldNativeMultiTargetPublication" AfterTargets="_WxsgPrepareNativeXamlCSharp"
          Condition="'$(NativeMultiTargetPublicationBarrier)' != ''">
    <NativeMultiTargetRendezvous Framework="$(TargetFramework)" DirectoryPath="$(NativeMultiTargetPublicationBarrier)"
        IntermediateDirectory="$(IntermediateOutputPath)" />
  </Target>
  <Target Name="HoldNativeMultiTargetClean" AfterTargets="_TypedXamlAcquireIntermediateLease"
          Condition="'$(NativeMultiTargetCleanBarrier)' != ''">
    <NativeMultiTargetRendezvous Framework="$(TargetFramework)" DirectoryPath="$(NativeMultiTargetCleanBarrier)"
        IntermediateDirectory="$(IntermediateOutputPath)" />
  </Target>
  <Target Name="ReportNativeMultiTargetPreparation" AfterTargets="_WxsgPrepareNativeXamlCSharp">
    <Message Importance="high" Text="Native multi-target preparation: $(TargetFramework) skipped=$(_WxsgNativePreparationSkipped)" />
  </Target>
</Project>
'@ | Set-Content -LiteralPath (Join-Path $source 'MultiTargetProbe.targets') -Encoding utf8

$packageArguments = @("-p:WxsgPackageId=$packageId", "-p:WxsgPackageVersion=$version", "-p:RestorePackagesPath=$packages",
    "-p:RestoreSources=$feed", "-p:RestoreConfigFile=$config", '-p:RestoreFallbackFolders=',
    '-p:RestoreAdditionalProjectSources=', '-p:RestoreAdditionalProjectFallbackFolders=', '-p:NuGetAudit=false')
$common = @('-c', 'Release', '-m:2', '-nr:false', '-p:UseSharedCompilation=false', '--verbosity', 'normal') + $packageArguments
$result = [ordered]@{ Passed = $false; PackageVersion = $version; PackageSHA256 = $hash
    Frameworks = $frameworks; IntermediatePaths = @{}; RuntimeChecks = @{}; NoOpReuse = $false
    OverlappingInnerBuilds = $false; CleanedFramework = $null; CleanOverlappedSiblingBuild = $false
    CleanPreservedSibling = $false; RebuildPreservedSibling = $false
    RejectedSameIntermediate = @(); SameIntermediateStateIntact = $false
    ForeignPublicationPreserved = $false; ActiveCleanStateIntact = $false; ActiveCleanPreservedSibling = $false
    CliStagingUnchanged = $false; RebuildAfterGuardPassed = $false; Failure = $null }
function Invoke-DotNet([string]$Step, [string[]]$Arguments) {
    Write-Host $Step
    $log = Join-Path $OutputRoot "$Step.log"
    & dotnet @Arguments *> $log
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        Get-Content -LiteralPath $log -Tail 35 | Write-Host
        throw "$Step failed with exit code $exitCode. See $log."
    }
    return $log
}
function Assert-IntermediateRejected([string]$Step, [string[]]$Arguments,
    [string]$ExpectedDiagnostic = '\berror TX0315: The intermediate output directory is already in use by another build\.') {
    Write-Host $Step
    $log = Join-Path $OutputRoot "$Step.log"
    & dotnet @Arguments *> $log
    $exitCode = $LASTEXITCODE
    $errors = @(Select-String -LiteralPath $log -Pattern '\berror [A-Z]+\d+:')
    if ($exitCode -eq 0 -or $errors.Count -eq 0 -or
        @($errors | Where-Object Line -NotMatch $ExpectedDiagnostic).Count) {
        Get-Content -LiteralPath $log -Tail 35 | Write-Host
        throw "Expected TX0315 before $Step could use the active intermediate directory. See $log."
    }
    $result.RejectedSameIntermediate += $Step
}
function Invoke-HeldOperation([string]$Step, [string[]]$Arguments, [string]$Barrier,
    [string]$Framework, [string]$ReleaseFramework, [scriptblock]$WhileHeld) {
    Write-Host $Step
    $log = Join-Path $OutputRoot "$Step.log"
    $startInfo = [Diagnostics.ProcessStartInfo]::new((Get-Command dotnet -CommandType Application | Select-Object -First 1).Source)
    $startInfo.WorkingDirectory = $source
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $startInfo.ArgumentList.Add($argument) }

    $process = [Diagnostics.Process]::Start($startInfo)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $ready = Join-Path $Barrier "$Framework.ready"
        while (-not (Test-Path -LiteralPath $ready -PathType Leaf)) {
            if ($process.HasExited -or $timer.Elapsed.TotalSeconds -ge 30) {
                throw "$Step did not reach the rendezvous. See $log."
            }
            Start-Sleep -Milliseconds 25
        }
        $intermediate = [IO.Path]::GetFullPath([IO.File]::ReadAllText($ready), $source).TrimEnd('\','/')
        if ($intermediate -ine $result.IntermediatePaths[$Framework]) {
            throw "$Step reached the rendezvous with an unexpected intermediate directory."
        }
        & $WhileHeld
        if ($process.HasExited) { throw "$Step left the rendezvous before release. See $log." }

        [IO.File]::WriteAllText((Join-Path $Barrier "$ReleaseFramework.ready"), '')
        if (-not $process.WaitForExit(30000) -or $process.ExitCode -ne 0) {
            throw "$Step failed to finish after release. See $log."
        }
    } finally {
        try {
            if (-not $process.HasExited) {
                $process.Kill($true)
                [void]$process.WaitForExit(5000)
            }
            if ($process.HasExited) {
                [IO.File]::WriteAllText($log, $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult())
            }
        } finally { $process.Dispose() }
    }
}
function Read-WpfControlState([string]$Intermediate) {
    $selection = Join-Path $Intermediate 'wxsg/native.selection.inputs'
    $wpfFiles = @(Get-ChildItem -LiteralPath $Intermediate -File |
        Where-Object Name -Match '_MarkupCompile\.(cache|lref)$' | Select-Object -ExpandProperty FullName)
    if (-not (Test-Path -LiteralPath $selection -PathType Leaf) -or $wpfFiles.Count -eq 0) {
        throw 'Expected the existing Native selection and WPF markup build cache.'
    }
    $sourceGenSelection = Join-Path $Intermediate 'wxsg/selection.inputs'
    $selectionFiles = @($selection)
    if (Test-Path -LiteralPath $sourceGenSelection -PathType Leaf) {
        $selectionFiles += $sourceGenSelection
    }
    @(($selectionFiles + $wpfFiles) | Sort-Object | ForEach-Object {
        $file = Get-Item -LiteralPath $_
        [pscustomobject]@{ Path = $file.FullName; SHA256 = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash
            UtcTicks = $file.LastWriteTimeUtc.Ticks }
    })
}
function Read-StagingState([string]$Intermediate) {
    $staging = Join-Path $Intermediate 'wxsg/native-staging'
    if (!(Test-Path -LiteralPath $staging -PathType Container)) { return }
    # A losing compiler must not create and then remove a private stage before rejecting.
    @(Get-Item -LiteralPath $staging) + @(Get-ChildItem -LiteralPath $staging -Force -Recurse) |
        Sort-Object FullName | Select-Object FullName, @{ Name='UtcTicks'; Expression={ $_.LastWriteTimeUtc.Ticks } }
}
function Assert-Preparation([string]$Log, [string[]]$ExpectedFrameworks, [bool]$Reused) {
    $lines = @(Select-String -LiteralPath $Log -SimpleMatch 'Native multi-target preparation:')
    if ($lines.Count -ne $ExpectedFrameworks.Count) { throw "Unexpected number of Native inner builds in $Log." }
    foreach ($framework in $ExpectedFrameworks) {
        $expected = "Native multi-target preparation: $framework skipped=$Reused"
        if (-not ($lines.Line | Select-String -SimpleMatch $expected -Quiet)) {
            throw "Missing preparation result '$expected' in $Log."
        }
    }
}
function Read-FrameworkSnapshot([string]$Framework) {
    $intermediate = Join-Path $source "obj/Release/$Framework"
    $publication = Read-WxsgPublication (Join-Path $intermediate 'wxsg')
    $pages = @($publication.Document.SelectNodes('/NativeOutputs/Page') | ForEach-Object { $_.GetAttribute('TargetPath') } | Sort-Object)
    if (($pages -join ',') -cne 'Resources.xaml,SelectedView.xaml' -or
        $publication.Document.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]").Count -lt 1) {
        throw "$Framework did not publish its selected views and compiled bindings."
    }
    $binary = Join-Path $source "bin/Release/$Framework/NativePackageSmoke.dll"
    $resources = Join-Path $intermediate 'NativePackageSmoke.g.resources'
    $files = @($publication.OwnedFiles + @($binary, $resources) | Sort-Object | ForEach-Object {
        $file = Get-Item -LiteralPath $_
        [pscustomobject]@{ Path = $file.FullName; SHA256 = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash
            UtcTicks = $file.LastWriteTimeUtc.Ticks }
    })
    [pscustomobject]@{ InputSignature = $publication.InputSignature; Binary = $binary; Files = $files }
}
function Assert-SameSnapshot($Before, $After, [string]$Failure) {
    if (($Before | ConvertTo-Json -Compress -Depth 6) -cne ($After | ConvertTo-Json -Compress -Depth 6)) {
        throw $Failure
    }
}
function Test-Runtime([string]$Phase, [string]$Framework, [string]$Binary) {
    $log = Invoke-DotNet "$Phase-runtime-$Framework" @($Binary, "--baml-keys=$keys", '--extra-brush=none')
    if (([IO.File]::ReadAllText($log)).Trim() -cne 'Native package smoke: 13 checks passed.') {
        throw "$Framework did not pass the detached runtime and exact BAML membership smoke."
    }
    $result.RuntimeChecks["$Phase-$Framework"] = 13
}

$environment = @{
    DOTNET_CLI_HOME = (Join-Path $OutputRoot 'cli-home')
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = 'true'
    TEMP = (Join-Path $OutputRoot 'tmp')
    TMP = (Join-Path $OutputRoot 'tmp')
    NUGET_PACKAGES = $packages
    NUGET_HTTP_CACHE_PATH = (Join-Path $OutputRoot 'http-cache')
    NUGET_PLUGINS_CACHE_PATH = (Join-Path $OutputRoot 'plugin-cache')
    NUGET_SCRATCH = (Join-Path $OutputRoot 'nuget-scratch')
}
$previous = @{}
Push-Location $source
try {
    New-Item -ItemType Directory -Path $environment.TEMP, $environment.DOTNET_CLI_HOME | Out-Null
    foreach ($name in $environment.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $environment[$name], 'Process')
    }
    $null = Invoke-DotNet 'sdk' @('--version')
    $build = @('build', $project, '--disable-build-servers') + $common
    $first = Invoke-DotNet '01-overlapping-build' ($build + "-p:NativeMultiTargetBarrier=$barrier")
    Assert-Preparation $first $frameworks $false
    $snapshots = @{}
    foreach ($framework in $frameworks) {
        $marker = [IO.File]::ReadAllText((Join-Path $barrier "$framework.ready"))
        $intermediate = [IO.Path]::GetFullPath($marker, $source).TrimEnd('\','/')
        if ($intermediate -ine (Join-Path $source "obj\Release\$framework")) {
            throw "$framework used unexpected intermediate path $intermediate."
        }
        $result.IntermediatePaths[$framework] = $intermediate
        $snapshots[$framework] = Read-FrameworkSnapshot $framework
        Test-Runtime 'initial' $framework $snapshots[$framework].Binary
    }

    $result.OverlappingInnerBuilds = $true

    $noOp = Invoke-DotNet '02-no-op' ($build + '--no-restore')
    Assert-Preparation $noOp $frameworks $true
    foreach ($framework in $frameworks) {
        Assert-SameSnapshot $snapshots[$framework] (Read-FrameworkSnapshot $framework) "$framework changed during a no-op build."
    }
    $result.NoOpReuse = $true

    $cleaned, $sibling = $frameworks
    $buildBarrier = Join-Path $OutputRoot 'build-overlap'
    $competing = $build + @('--no-restore', '-f', $sibling)
    $heldBuild = $competing + "-p:NativeMultiTargetPublicationBarrier=$buildBarrier"
    Invoke-HeldOperation '03-sibling-build' $heldBuild $buildBarrier $sibling $cleaned {
        $protectedControlState = Read-WpfControlState $result.IntermediatePaths[$sibling]
        Assert-IntermediateRejected '03-reject-same-framework-clean' (@('clean', $project, '-f', $sibling) + $common)
        Assert-IntermediateRejected '03-reject-same-framework-build' $competing
        Assert-IntermediateRejected '03-reject-same-framework-rebuild' ($competing + '-t:Rebuild')
        Assert-IntermediateRejected '03-reject-same-framework-disable' ($competing + '-p:TypedXamlEnabled=false')
        Assert-IntermediateRejected '03-reject-same-framework-sourcegen' ($competing + '-p:TypedXamlBackend=SourceGen')
        Assert-IntermediateRejected '03-reject-same-directory-other-framework' ($build + @('--no-restore', '-f', $cleaned,
            "-p:IntermediateOutputPath=$($result.IntermediatePaths[$sibling])/"))
        $directSourceGen = @('msbuild', $project, '-t:GenerateMSBuildEditorConfigFileShouldRun',
            '-p:Configuration=Release', "-p:TargetFramework=$sibling", '-p:TypedXamlBackend=SourceGen',
            '-p:NativeMultiTargetDirectSourceGen=true', '-p:UseSharedCompilation=false', '-nr:false',
            '-verbosity:normal') + $packageArguments
        Assert-IntermediateRejected '03-reject-direct-sourcegen-editor-config' $directSourceGen
        Assert-SameSnapshot $protectedControlState (Read-WpfControlState $result.IntermediatePaths[$sibling]) 'A rejected operation changed the live selection or WPF cache.'
        Assert-SameSnapshot $snapshots[$sibling] (Read-FrameworkSnapshot $sibling) 'A rejected operation changed the active WPF publication.'
        $result.SameIntermediateStateIntact = $true

        $null = Invoke-DotNet '03-clean-net8' (@('clean', $project, '-f', $cleaned) + $common)
        foreach ($file in $snapshots[$cleaned].Files) {
            if (Test-Path -LiteralPath $file.Path) { throw "Clean retained an owned $cleaned file: $($file.Path)" }
        }
        Assert-SameSnapshot $snapshots[$sibling] (Read-FrameworkSnapshot $sibling) "Cleaning $cleaned changed $sibling."
    }
    Assert-Preparation (Join-Path $OutputRoot '03-sibling-build.log') @($sibling) $true
    Assert-SameSnapshot $snapshots[$sibling] (Read-FrameworkSnapshot $sibling) "$sibling changed after resuming from Clean."
    $result.CleanedFramework = $cleaned
    $result.CleanOverlappedSiblingBuild = $true
    $result.CleanPreservedSibling = $true


    $rebuild = Invoke-DotNet '04-build-net8' ($build + @('--no-restore', '-f', $cleaned))
    Assert-Preparation $rebuild @($cleaned) $false
    Assert-SameSnapshot $snapshots[$sibling] (Read-FrameworkSnapshot $sibling) "Rebuilding $cleaned changed $sibling."
    foreach ($framework in $frameworks) {
        $snapshot = Read-FrameworkSnapshot $framework
        Test-Runtime 'after-rebuild' $framework $snapshot.Binary
    }
    $result.RebuildPreservedSibling = $true

    $foreign = Join-Path $OutputRoot 'foreign-source'
    New-Item -ItemType Directory -Path $foreign | Out-Null
    Get-ChildItem -LiteralPath $fixture -File | Copy-Item -Destination $foreign
    $foreignProject = Join-Path $foreign 'NativePackageSmoke.csproj'
    $null = Invoke-DotNet '05-restore-foreign-project' (@('restore', $foreignProject, '--disable-build-servers') + $packageArguments)
    $protectedControlState = Read-WpfControlState $result.IntermediatePaths[$sibling]
    Assert-IntermediateRejected '05-reject-idle-foreign-owner' (@('build', $foreignProject, '--no-restore', '--disable-build-servers',
        "-p:IntermediateOutputPath=$($result.IntermediatePaths[$sibling])/") + $common) '\berror TX0315: .*belongs to a different project'
    Assert-SameSnapshot $protectedControlState (Read-WpfControlState $result.IntermediatePaths[$sibling]) 'The rejected foreign project changed the WPF cache.'
    Assert-SameSnapshot $snapshots[$sibling] (Read-FrameworkSnapshot $sibling) 'The rejected foreign project changed the Native publication.'
    $result.ForeignPublicationPreserved = $true

    $otherFramework = Read-FrameworkSnapshot $cleaned
    $beforeClean = Read-FrameworkSnapshot $sibling
    $siblingIntermediate = $result.IntermediatePaths[$sibling]
    $beforeCleanControlState = Read-WpfControlState $siblingIntermediate
    $beforeCleanStaging = @(Read-StagingState $siblingIntermediate)
    $cliInputs = (Read-WxsgPublication (Join-Path $siblingIntermediate 'wxsg')).InputsPath
    $restoredPackage = Join-Path $packages "$($packageId.ToLowerInvariant())/$version"
    $restoredArchive = Join-Path $restoredPackage "$($packageId.ToLowerInvariant()).$version.nupkg"
    if ((Get-FileHash -LiteralPath $restoredArchive -Algorithm SHA256).Hash -cne $hash) {
        throw 'The standalone CLI contender must use the verified package.'
    }
    $cli = Join-Path $restoredPackage 'buildTransitive/native/net8.0/XamlToCSharpGenerator.Native.WPF.Compiler.dll'
    $cleanBarrier = Join-Path $OutputRoot 'active-clean'
    $heldClean = @('clean', $project, '-f', $sibling, "-p:NativeMultiTargetCleanBarrier=$cleanBarrier") + $common
    Invoke-HeldOperation '06-held-clean-net10' $heldClean $cleanBarrier $sibling $cleaned {
        Assert-SameSnapshot $beforeClean (Read-FrameworkSnapshot $sibling) 'Clean changed the Native publication before retirement.'
        Assert-SameSnapshot $beforeCleanControlState (Read-WpfControlState $result.IntermediatePaths[$sibling]) 'Clean changed the selection or WPF cache before retirement.'

        Assert-IntermediateRejected '06-reject-build-during-clean' $competing
        Assert-IntermediateRejected '06-reject-disable-during-clean' ($competing + '-p:TypedXamlEnabled=false')
        Assert-IntermediateRejected '06-reject-cli-during-clean' @($cli, $cliInputs)
        Assert-SameSnapshot $beforeCleanStaging @(Read-StagingState $siblingIntermediate) 'The rejected CLI changed private staging.'
        $result.CliStagingUnchanged = $true
        Assert-SameSnapshot $beforeClean (Read-FrameworkSnapshot $sibling) 'A competing operation changed the publication held by Clean.'
        Assert-SameSnapshot $beforeCleanControlState (Read-WpfControlState $siblingIntermediate) 'A competing operation changed the selection or WPF cache held by Clean.'
        $result.ActiveCleanStateIntact = $true
    }
    foreach ($file in $beforeClean.Files) {
        if (Test-Path -LiteralPath $file.Path) { throw "Resumed Clean retained an owned $sibling file: $($file.Path)" }
    }
    Assert-SameSnapshot $otherFramework (Read-FrameworkSnapshot $cleaned) "Cleaning $sibling changed $cleaned."
    $result.ActiveCleanPreservedSibling = $true

    $sameRootRebuild = Invoke-DotNet '07-rebuild-net10' ($competing + '-t:Rebuild')
    Assert-Preparation $sameRootRebuild @($sibling) $false
    Assert-SameSnapshot $otherFramework (Read-FrameworkSnapshot $cleaned) "Rebuilding $sibling changed $cleaned."
    $sameRootSnapshot = Read-FrameworkSnapshot $sibling
    Test-Runtime 'after-same-root-rebuild' $sibling $sameRootSnapshot.Binary
    $result.RebuildAfterGuardPassed = $true
    $result.Passed = $true
} catch {
    $result.Failure = $_.Exception.Message
    throw
} finally {
    Pop-Location
    foreach ($name in $previous.Keys) {
        $value = $previous[$name]
        if ($null -eq $value) { $value = [NullString]::Value }
        [Environment]::SetEnvironmentVariable($name, $value, 'Process')
    }
    $result | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json') -Encoding utf8
}
Write-Host 'Native multi-target: overlapping builds, same-directory contention, per-framework BAML, no-op reuse and clean/rebuild passed.'
