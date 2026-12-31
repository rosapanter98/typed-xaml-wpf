#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageVerificationRoot,
    [Parameter(Mandatory)][string]$VsixVerificationRoot,
    [Parameter(Mandatory)][ValidateSet('2022','2026')][string]$VisualStudio,
    [Parameter(Mandatory)][string]$OutputRoot,
    [switch]$MeasureEditorOnly,
    [switch]$IncludeDesigner,
    [switch]$IncludeCompletion,
    [switch]$IncludeMemberCompletion,
    [switch]$IncludeCompact,
    [switch]$IncludeBindingReports,
    [switch]$IncludeNavigation,
    [switch]$IncludeTypeViewPreview,
    [switch]$IncludeEditor38,
    [switch]$IncludeOrdinaryBindingQuickAction,
    [ValidatePattern('^(?:8|10)\.[0-9]+\.[0-9]+$')][string]$FixtureSdkVersion,
    [switch]$RequireVisualStudioFloor,
    [string]$ControlsVerificationRoot
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'The live Visual Studio smoke requires Windows.' }
if ($IncludeEditor38) {
    if ($VisualStudio -ne '2026') { throw 'IncludeEditor38 exercises the Visual Studio 2026 fixture.' }
    $IncludeNavigation = $true
}
$checkEditor311 = $PSBoundParameters.ContainsKey('ControlsVerificationRoot')
if ($checkEditor311) {
    if ($VisualStudio -ne '2026') { throw 'The live picker and inferred-type checks require Visual Studio 2026.' }
    $IncludeMemberCompletion = $true
    $IncludeNavigation = $true
}
if ($IncludeCompact -or $IncludeBindingReports) { $IncludeMemberCompletion = $true }
if ($MeasureEditorOnly -and ($IncludeDesigner -or $IncludeCompletion -or $IncludeMemberCompletion -or
    $IncludeNavigation -or $IncludeTypeViewPreview -or $IncludeOrdinaryBindingQuickAction)) {
    throw 'Run MeasureEditorOnly separately from the functional checks.'
}
if ($RequireVisualStudioFloor) {
    if ($VisualStudio -ne '2022') { throw 'RequireVisualStudioFloor selects Visual Studio 2022 17.8.' }
    if ($FixtureSdkVersion -and $FixtureSdkVersion -cne '8.0.100') {
        throw 'The Visual Studio 2022 17.8 floor requires fixture SDK 8.0.100.'
    }
    $FixtureSdkVersion = '8.0.100'
}
if (![IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$source = Join-Path $PSScriptRoot '../tests/VisualStudioLiveSmoke'
$fixture = Join-Path $OutputRoot 'fixture'
$build = Join-Path $OutputRoot 'build'
$packages = Join-Path $OutputRoot 'packages'
$ideOutput = Join-Path $OutputRoot 'ide'

. (Join-Path $PSScriptRoot 'TypedXamlLiveArtifacts.Helpers.ps1')
$artifacts = Read-TypedXamlLiveArtifacts $PackageVerificationRoot $VsixVerificationRoot
$package = $artifacts.PackageReceipt
$vsix = $artifacts.VsixReceipt
if ($IncludeEditor38 -and ([version]($package.PackageVersion.Split('-')[0]) -lt [version]'3.8' -or [version]$vsix.VsixVersion -lt [version]'3.8')) {
    throw 'IncludeEditor38 requires the 3.8 or newer package and extension.'
}
$packageArchive = $artifacts.PackageArchive
$vsixArchive = $artifacts.VsixArchive
if ($checkEditor311) {
    if ([version]($package.PackageVersion.Split('-')[0]) -lt [version]'3.11.0' -or
        [version]$vsix.VsixVersion -lt [version]'3.11') {
        throw 'The live picker and inferred-type checks require 3.11 or newer packages and extension.'
    }
    $controlsRoot = (Resolve-Path -LiteralPath $ControlsVerificationRoot).ProviderPath
    $controls = Get-Content -LiteralPath (Join-Path $controlsRoot 'result.json') -Raw | ConvertFrom-Json
    $controlsArchive = Resolve-ReceiptArchive $controlsRoot $controls.PackagePath
    if ($controls.Passed -ne $true -or $controls.PackageId -cne 'TypedXaml.Wpf.Controls' -or
        $controls.PackageVersion -cne $package.PackageVersion -or $controls.CoreSHA256 -cne $package.PackageSHA256 -or
        (Get-FileHash -LiteralPath $controlsArchive).Hash -cne $controls.PackageSHA256) {
        throw 'Use a matching Test-Controls result built against the verified core package.'
    }
}

$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$range = if ($RequireVisualStudioFloor) { '[17.8,17.9)' }
    elseif ($VisualStudio -eq '2022') { '[17.8,18.0)' }
    else { '[18.0,19.0)' }
$instances = & $vswhere -latest -products Microsoft.VisualStudio.Product.Community Microsoft.VisualStudio.Product.Professional Microsoft.VisualStudio.Product.Enterprise -version $range -format json
if ($LASTEXITCODE -ne 0) { throw 'Visual Studio discovery failed.' }
$instance = @($instances | ConvertFrom-Json)[0]
if ($RequireVisualStudioFloor -and $instance.installationVersion -cnotmatch '^17\.8\.\d+(?:\.\d+)?$') {
    throw 'The live floor check requires a registered Visual Studio 2022 17.8 IDE.'
}
if (!$instance.productPath -or [IO.Path]::GetFileName($instance.productPath) -ine 'devenv.exe' -or
    $instance.instanceId -notmatch '^[a-fA-F0-9]{8}$') {
    throw "Visual Studio $VisualStudio with a full IDE installation and desktop MSBuild is required."
}
$installation = [IO.Path]::GetFullPath($instance.installationPath)
$devenv = Join-Path $installation 'Common7/IDE/devenv.exe'
$msbuild = Join-Path $installation 'MSBuild/Current/Bin/amd64/MSBuild.exe'
$interop = Join-Path $installation 'Common7/IDE/PublicAssemblies/Microsoft.VisualStudio.Interop.dll'
foreach ($path in @($devenv,$msbuild,$interop)) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "The chosen Visual Studio installation is missing $path." }
}

$suffix = 'TypedXamlLive' + [guid]::NewGuid().ToString('N').Substring(0,10)
$instanceProfile = "$(([version]$instance.installationVersion).Major).0_$($instance.instanceId)$suffix"
$localProfile = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) "Microsoft/VisualStudio/$instanceProfile"
$roamingProfile = Join-Path ([Environment]::GetFolderPath('ApplicationData')) "Microsoft/VisualStudio/$instanceProfile"
$extensions = Join-Path $localProfile 'Extensions'
$profiles = @($localProfile,$roamingProfile)
function Assert-NoReparsePoints([string]$Path) {
    $resolved = [IO.Path]::GetFullPath($Path)
    while ($resolved) {
        if (Test-Path -LiteralPath $resolved) {
            $item = Get-Item -LiteralPath $resolved -Force
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse point at $resolved" }
        }
        $resolved = [IO.Path]::GetDirectoryName($resolved)
    }
}

function Test-PrivateHostShutdown([string]$Report, [string]$ExpectedSuffix) {
    if (!(Test-Path -LiteralPath $Report -PathType Leaf)) { return $false }
    Assert-NoReparsePoints $Report
    $receipt = Get-Content -LiteralPath $Report -Raw | ConvertFrom-Json
    return $receipt.RootSuffix -ceq $ExpectedSuffix -and $receipt.Executable -ieq $devenv -and
        $receipt.CleanupComplete -eq $true -and $receipt.ActiveJobProcesses -eq 0
}

function Remove-PrivateProtocolLogs([string]$Run) {
    # Language server traces can contain sign-in messages. This TEMP tree
    # belongs exclusively to this probe. Never scan the user's normal TEMP.
    $directory = [IO.Path]::GetFullPath((Join-Path $Run 'tmp/VisualStudio/LSP'))
    if (!$directory.StartsWith([IO.Path]::TrimEndingDirectorySeparator($OutputRoot) + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The language server directory is outside the private run.'
    }
    if (!(Test-Path -LiteralPath $directory -PathType Container)) { return }
    Assert-NoReparsePoints $directory
    foreach ($file in Get-ChildItem -LiteralPath $directory -File -Filter '*.log' -Force) {
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link in the private language server directory.' }
        Remove-Item -LiteralPath $file.FullName -Force
    }
}
Assert-NoReparsePoints $OutputRoot
foreach ($profile in $profiles) {
    Assert-NoReparsePoints $profile
    if (Test-Path -LiteralPath $profile) { throw 'An unused experimental profile is required.' }
}

function Invoke-Logged([string]$Tool, [string]$Step, [string[]]$Arguments) {
    $log = Join-Path $OutputRoot "$Step.log"
    & $Tool @Arguments *> $log
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $log -Tail 25 | Write-Host
        throw "$Step failed. See $log."
    }
    $log
}

function Remove-PrivateProfiles([string[]]$profiles, [string]$instanceProfile, [bool]$safeToRemoveProfile) {
    foreach ($profile in $profiles) {
        if (!(Test-Path -LiteralPath $profile)) { continue }
        if (!$safeToRemoveProfile) {
            Write-Warning "The IDE shutdown is unconfirmed. Retained experimental profile $profile."
            continue
        }
        Assert-NoReparsePoints $profile
        $item = Get-Item -LiteralPath $profile -Force
        if ($item.FullName -ine [IO.Path]::GetFullPath($profile) -or $item.Name -cne $instanceProfile -or
            (Get-ChildItem -LiteralPath $profile -Recurse -Force -Attributes ReparsePoint | Select-Object -First 1)) {
            throw "The private Visual Studio profile needs manual cleanup at $profile."
        }
        # Windows can briefly retain a handle to a DLL after the IDE job exits.
        for ($attempt = 0; Test-Path -LiteralPath $profile; $attempt++) {
            try { Remove-Item -LiteralPath $profile -Recurse -Force }
            catch [IO.IOException], [UnauthorizedAccessException] {
                if ($attempt -ge 10) { throw }
                Start-Sleep -Milliseconds 500
            }
        }
    }
}

function Deploy-Vsix([string]$Archive, [string]$Id, [string]$Hash, [string]$Version) {
    if ((Get-FileHash -LiteralPath $Archive).Hash -cne $Hash) { throw "VSIX $Id hash changed." }
    $manifestFolder = Join-Path $OutputRoot $Id
    New-Item -ItemType Directory -Path $manifestFolder | Out-Null
    $manifest = Join-Path $manifestFolder 'extension.vsixmanifest'
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    try {
        $entry = $zip.GetEntry('extension.vsixmanifest')
        if (!$entry) { throw "VSIX $Id is missing its manifest." }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$manifest)
        $identity = ([xml](Get-Content -LiteralPath $manifest -Raw)).PackageManifest.Metadata.Identity
        if ($identity.Id -cne $Id -or ($Version -and $identity.Version -cne $Version)) {
            throw "VSIX $Id has an unexpected identity or version."
        }
        $arguments = @($deploymentProject,'-nologo','-v:m','-nr:false',"-p:InstanceId=$($instance.instanceId)",
            "-p:ExpectedIdeDirectory=$([IO.Path]::GetDirectoryName($devenv))",
            "-p:DeploymentTasks=$deploymentTasks","-p:Manifest=$manifest","-p:RootSuffix=$suffix",
            "-p:ExpectedExtensions=$extensions","-p:ExpectedVsixId=$Id","-p:ExpectedVsixVersion=$($identity.Version)")
        $log = Invoke-Logged $msbuild "resolve-$Id" ($arguments + '-t:Resolve')
        $destinations = @(Select-String -LiteralPath $log -Pattern '^\s*DEPLOYMENT=(.+)$')
        if ($destinations.Count -ne 1) { throw "Cannot resolve a unique VSIX deployment path for $Id." }
        $destination = [IO.Path]::GetFullPath($destinations[0].Matches[0].Groups[1].Value.Trim())
        if (!$destination.StartsWith($extensions + '\',[StringComparison]::OrdinalIgnoreCase) -or
            (Test-Path -LiteralPath $destination)) {
            throw "Unsafe VSIX deployment path for $Id."
        }
        Assert-NoReparsePoints $destination
        [IO.Compression.ZipFileExtensions]::ExtractToDirectory($zip,$destination)

        $payloadHash = $null
        $assembly = $null
        if ($Version) {
            $payload = $zip.GetEntry("$Id.dll").Open()
            try { $payloadHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($payload)) }
            finally { $payload.Dispose() }
            $assembly = Join-Path $destination "$Id.dll"
            if ((Get-FileHash -LiteralPath $assembly).Hash -cne $payloadHash) { throw "VSIX $Id payload changed." }
        }
        Invoke-Logged $msbuild "enable-$Id" ($arguments + '-t:Enable') | Out-Null
        @{ Assembly = $assembly; PayloadHash = $payloadHash }
    } finally { $zip.Dispose() }
}

function Invoke-DesignerQualification([string]$HostExecutable, [string]$Solution) {
    $designerRoot = Join-Path $OutputRoot 'designer'
    Assert-NoReparsePoints $designerRoot
    $null = New-Item -ItemType Directory -Path $designerRoot
    $inputFiles = @(Get-ChildItem -LiteralPath (Join-Path $fixture 'Designer') -File | Get-FileHash)
    $cases = @(foreach ($case in 'Stock','WithData','WithoutData','Legacy') {
        $caseOutput = Join-Path $designerRoot $case
        $caseSuffix = 'TypedXamlLive' + [guid]::NewGuid().ToString('N').Substring(0,10)
        $profileName = "$(([version]$instance.installationVersion).Major).0_$($instance.instanceId)$caseSuffix"
        $caseProfiles = @((Join-Path (Split-Path -Parent $localProfile) $profileName),
            (Join-Path (Split-Path -Parent $roamingProfile) $profileName))
        foreach ($profile in $caseProfiles) {
            Assert-NoReparsePoints $profile
            if (Test-Path -LiteralPath $profile) { throw 'An unused Designer profile is required.' }
        }
        $caseXaml = Join-Path $fixture "Designer/$case.xaml"
        $report = Join-Path $caseOutput 'result.json'
        $caseLauncherReport = Join-Path $caseOutput 'launcher.json'
        $caseObservation = Join-Path $caseOutput 'designer-observation.json'
        $capture = Join-Path $caseOutput 'preview.png'
        $failure = $null
        $observationPassed = $false
        $previewVerified = $false
        try {
            Invoke-Logged $HostExecutable "designer-$case" @('--designer',$devenv,$Solution,$caseOutput,$caseSuffix,$caseXaml) | Out-Null
            $caseResult = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
            $observation = Get-Content -LiteralPath $caseObservation -Raw | ConvertFrom-Json
            $caseLauncher = Get-Content -LiteralPath $caseLauncherReport -Raw | ConvertFrom-Json
            if ($caseResult.ObservationComplete -ne $true -or $caseResult.RootSuffix -cne $caseSuffix -or
                $caseResult.Executable -ine $devenv -or $caseResult.Xaml -ine $caseXaml -or
                ([version]$caseResult.IdeVersion).Major -ne ([version]$instance.installationVersion).Major -or
                $caseLauncher.Exit -ne 0 -or $caseLauncher.CleanupComplete -ne $true -or
                $caseLauncher.ActiveJobProcesses -ne 0 -or $caseLauncher.ControlledDesktopNeverInput -ne $true -or
                $observation.Case -cne $case -or $observation.ObservationPassed -ne $true -or
                $observation.Event.IsInDesignMode -ne $true -or $observation.HostOwnedByJob -ne $true -or
                $observation.HostDesktop -cne $caseSuffix) {
                throw 'The live Designer did not produce the expected private observation.'
            }
            $observationPassed = $true
            if ($observation.Preview) {
                if ($observation.Preview -ine $capture -or $observation.PreviewUnavailableReason -or
                    !(Test-Path -LiteralPath $capture -PathType Leaf) -or
                    (Get-FileHash -LiteralPath $capture).Hash -cne $observation.PreviewSHA256) {
                    throw 'The Designer preview did not match its receipt.'
                }
                $previewVerified = $true
            } elseif ($observation.PreviewSHA256 -or (Test-Path -LiteralPath $capture) -or
                [string]::IsNullOrWhiteSpace($observation.PreviewUnavailableReason)) {
                throw 'The Designer receipt did not explain the unavailable preview.'
            }
        } catch {
            $failure = $_.Exception.Message
        } finally {
            $safeToRemove = Test-PrivateHostShutdown $caseLauncherReport $caseSuffix
            try { Remove-PrivateProfiles $caseProfiles $profileName $safeToRemove }
            finally { if ($safeToRemove) { Remove-PrivateProtocolLogs $caseOutput } }
        }
        [pscustomobject]@{
            Name = $case; Passed = $observationPassed -and $previewVerified; Error = $failure
            ObservationPassed = $observationPassed; PreviewVerified = $previewVerified
            Report = $report; Launcher = $caseLauncherReport; Observation = $caseObservation
            Preview = $(if ($previewVerified) { $observation.Preview })
            PreviewUnavailableReason = $(if ($observationPassed) { $observation.PreviewUnavailableReason })
        }
        if ($case -eq 'Stock' -and !$observationPassed) { break }
    })

    $sourceFilesIntact = @($inputFiles | Where-Object { (Get-FileHash -LiteralPath $_.Path).Hash -cne $_.Hash }).Count -eq 0
    $observationsPassed = $cases.Count -eq 4 -and @($cases | Where-Object ObservationPassed -ne $true).Count -eq 0
    $previewsVerified = $cases.Count -eq 4 -and @($cases | Where-Object PreviewVerified -ne $true).Count -eq 0
    $qualified = $observationsPassed -and $previewsVerified -and $sourceFilesIntact
    $summary = Join-Path $designerRoot 'result.json'
    [pscustomobject]@{
        Passed = $qualified; ObservationsPassed = $observationsPassed; PreviewsVerified = $previewsVerified
        VisualStudio = $VisualStudio; InstanceVersion = $instance.installationVersion
        PackageVersion = $package.PackageVersion; PackageSHA256 = $package.PackageSHA256
        AuthoredFilesIntact = $sourceFilesIntact; Cases = $cases
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $summary
    if (!$qualified) { throw "The live Designer qualification failed. See $summary." }
    $summary
}

$feed = Join-Path $OutputRoot 'feed'
$temp = Join-Path $OutputRoot 'tmp'
New-Item -ItemType Directory -Path $fixture,$feed,$temp | Out-Null
$sample = Join-Path $source 'Fixture'
Get-ChildItem -LiteralPath $sample -File | Copy-Item -Destination $fixture
if ($IncludeEditor38) {
    Copy-Item -LiteralPath (Join-Path $source 'Editor38/SwitchModel.cs') -Destination $fixture
}
if ($checkEditor311) {
    Copy-Item -LiteralPath (Join-Path $source 'Editor311/Editor311.cs') -Destination $fixture
    Copy-Item -LiteralPath $controlsArchive -Destination (Join-Path $feed "TypedXaml.Wpf.Controls.$($package.PackageVersion).nupkg")
}
if ($IncludeDesigner) {
    Copy-Item -LiteralPath (Join-Path $sample 'Designer') -Recurse -Destination $fixture
}
# VS 2026 should exercise the current application framework. The VS 2022
# compatibility job can use a newer SDK band while still targeting .NET 8.
$useNet10 = $VisualStudio -eq '2026' -and (!$FixtureSdkVersion -or $FixtureSdkVersion -like '10.*')
$fixtureTarget = if ($useNet10) { 'net10.0-windows' } else { 'net8.0-windows' }
if ($FixtureSdkVersion) {
    @{ sdk = @{ version = $FixtureSdkVersion; rollForward = 'disable' } } | ConvertTo-Json |
        Set-Content -LiteralPath (Join-Path $fixture 'global.json')
}
else {
    $sdkRoot = if ($useNet10) { Join-Path $PSScriptRoot '..' } else { $source }
    Copy-Item -LiteralPath (Join-Path $sdkRoot 'global.json') -Destination $fixture
}
$toolSource = $source
if ($RequireVisualStudioFloor) {
    # Resolve both tooling projects from the same pinned SDK, even when newer bands are installed.
    $toolSource = Join-Path $OutputRoot 'tooling'
    New-Item -ItemType Directory -Path $toolSource | Out-Null
    Copy-Item -LiteralPath (Join-Path $fixture 'global.json') -Destination $toolSource
    foreach ($name in @('Observer', 'Host')) {
        $destination = Join-Path $toolSource $name
        New-Item -ItemType Directory -Path $destination | Out-Null
        Get-ChildItem -LiteralPath (Join-Path $source $name) -File | Copy-Item -Destination $destination
    }
    foreach ($name in @('Directory.Build.props', 'Directory.Packages.props', 'NuGet.Config')) {
        $configPath = Join-Path $PSScriptRoot "../$name"
        if (Test-Path -LiteralPath $configPath -PathType Leaf) {
            Copy-Item -LiteralPath $configPath -Destination $toolSource
        }
    }
}
$fixtureProject = Join-Path $fixture 'DesignerProbe.csproj'
$projectText = [IO.File]::ReadAllText($fixtureProject).Replace('__TYPED_XAML_PACKAGE_VERSION__',$package.PackageVersion)
[xml]$project = $projectText
$project.Project.PropertyGroup.TargetFramework = $fixtureTarget
# 2.0 defaults to compact mode, where tx is already in scope. The import/undo
# scenario needs an unbound prefix while keeping the two shorthand switches on.
$properties = $project.Project.PropertyGroup
$editor39 = $VisualStudio -eq '2026' -and
    [version]($package.PackageVersion.Split('-')[0]) -ge [version]'3.9' -and [version]$vsix.VsixVersion -ge [version]'3.9'
$checkGrid39 = $IncludeMemberCompletion -and $editor39
$checkProfile39 = $IncludeNavigation -and $editor39
$checkControl310 = $checkProfile39 -and
    [version]($package.PackageVersion.Split('-')[0]) -ge [version]'3.10' -and [version]$vsix.VsixVersion -ge [version]'3.10'
if ($checkControl310) {
    $properties.AppendChild($project.CreateElement('TypedXamlBindingProfiler')).InnerText = 'true'
}
if ($IncludeCompact) {
    foreach ($name in 'TypedXamlImplicitProperties','TypedXamlImplicitExtensions') {
        $null = $properties.RemoveChild($properties.SelectSingleNode($name))
    }
}
if ($IncludeMemberCompletion) {
    $null = $properties.AppendChild($project.CreateElement('TypedXamlCompact'))
    $properties.TypedXamlCompact = if ($IncludeCompact) { 'true' } else { 'false' }
}
if ($IncludeBindingReports) {
    foreach ($name in 'TypedXamlDirectBindings','TypedXamlDirectBindingsReport') {
        $properties.AppendChild($project.CreateElement($name)).InnerText = 'true'
    }
}
$project.Save($fixtureProject)
$xaml = Join-Path $fixture 'Live.xaml'
[IO.File]::WriteAllText($xaml,([IO.File]::ReadAllText($xaml) -replace '\r?\n',[Environment]::NewLine))
$xamlHash = (Get-FileHash -LiteralPath $xaml).Hash
Copy-Item -LiteralPath $packageArchive -Destination (Join-Path $feed "TypedXaml.Wpf.$($package.PackageVersion).nupkg")
$escapedFeed = [Security.SecurityElement]::Escape($feed)
@"
<configuration>
  <packageSources>
    <clear />
    <add key="verified" value="$escapedFeed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="verified"><package pattern="TypedXaml.Wpf" /><package pattern="TypedXaml.Wpf.Controls" /></packageSource>
    <packageSource key="nuget.org"><package pattern="CommunityToolkit.Mvvm" /></packageSource>
  </packageSourceMapping>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
</configuration>
"@ | Set-Content -LiteralPath (Join-Path $fixture 'NuGet.Config')

$checkTypeView = $IncludeTypeViewPreview -or ($IncludeNavigation -and [version]$vsix.VsixVersion -ge [version]'3.7')
$environment = @{
    DOTNET_CLI_HOME = (Join-Path $OutputRoot 'dotnet-home')
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = 'true'
    DOTNET_NOLOGO = 'true'
    MSBUILDDISABLENODEREUSE = '1'
    MSBuildSDKsPath = [NullString]::Value
    MSBuildExtensionsPath = [NullString]::Value
    MSBUILD_EXE_PATH = [NullString]::Value
    VSINSTALLDIR = [NullString]::Value
    TEMP = $temp
    TMP = $temp
    NUGET_PACKAGES = $packages
    NUGET_HTTP_CACHE_PATH = (Join-Path $OutputRoot 'http-cache')
    NUGET_PLUGINS_CACHE_PATH = (Join-Path $OutputRoot 'plugin-cache')
    NUGET_SCRATCH = (Join-Path $OutputRoot 'nuget-scratch')
    TYPED_XAML_MEASURE_EDITOR = $(if ($MeasureEditorOnly) { '1' } else { '0' })
    TYPED_XAML_LIVE_COMPLETION = $(if ($IncludeCompletion) { '1' } else { '0' })
    TYPED_XAML_LIVE_COMPACT = $(if ($IncludeCompact) { '1' } else { '0' })
    TYPED_XAML_LIVE_BINDING_REPORTS = $(if ($IncludeBindingReports) { '1' } else { '0' })
    TYPED_XAML_LIVE_MEMBER_COMPLETION = $(if ($IncludeMemberCompletion) { '1' } else { '0' })
    TYPED_XAML_LIVE_NAVIGATION = $(if ($IncludeNavigation) { '1' } else { '0' })
    TYPED_XAML_LIVE_TYPE_VIEW = $(if ($checkTypeView) { '1' } else { '0' })
    TYPED_XAML_LIVE_EDITOR38 = $(if ($IncludeEditor38) { '1' } else { '0' })
    TYPED_XAML_LIVE_GRID39 = $(if ($checkGrid39) { '1' } else { '0' })
    TYPED_XAML_LIVE_PROFILE39 = $(if ($checkProfile39) { '1' } else { '0' })
    TYPED_XAML_LIVE_CONTROL310 = $(if ($checkControl310) { '1' } else { '0' })
    TYPED_XAML_LIVE_EDITOR311 = $(if ($checkEditor311) { '1' } else { '0' })
    TYPED_XAML_LIVE_ORDINARY_QUICK_ACTION = $(if ($IncludeOrdinaryBindingQuickAction) { '1' } else { '0' })
    TYPED_XAML_LIVE_VS_FLOOR = $(if ($RequireVisualStudioFloor) { '1' } else { '0' })
    TYPED_XAML_RELEASE_VSIX_VERSION = $vsix.VsixVersion
    TYPED_XAML_RELEASE_ASSEMBLY_SHA = ''
    TYPED_XAML_RELEASE_ASSEMBLY_PATH = ''
}
$previous = @{}
$deploymentProject = Join-Path $source 'Deploy.proj'
$hostStarted = $false
$launcherReport = Join-Path $ideOutput 'launcher.json'
Push-Location $toolSource
try {
    foreach ($name in $environment.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,$environment[$name],'Process')
    }
    $observerProject = Join-Path $toolSource 'Observer/VisualStudioLiveObserver.csproj'
    Invoke-Logged $msbuild 'build-observer' @($observerProject,'-restore','-t:Build','-m:1','-nr:false','-nologo',
        '-p:Configuration=Release',"-p:ArtifactsPath=$build",'-p:UseArtifactsOutput=true','-p:DeployExtension=false',
        "-p:LiveObserverVisualStudio=$VisualStudio",'-p:UseSharedCompilation=false') | Out-Null
    $observer = @(Get-ChildItem -LiteralPath (Join-Path $build 'bin') -File -Recurse -Filter 'VisualStudioLiveObserver.vsix')
    if ($observer.Count -ne 1) { throw 'The private observer VSIX was not found uniquely.' }

    # Both SDK generations ship this same DLL name. Select the package that matches the IDE host.
    $deploymentSdk = if ($VisualStudio -eq '2022') { '17.8.2365' } else { '18.5.38461' }
    $deploymentTasks = Join-Path $packages "microsoft.vssdk.buildtools/$deploymentSdk/tools/vssdk/Microsoft.VisualStudio.Sdk.BuildTasks.17.0.dll"
    if (!(Test-Path -LiteralPath $deploymentTasks -PathType Leaf)) {
        throw "Visual Studio $VisualStudio deployment task is missing: $deploymentTasks."
    }

    $hostProject = Join-Path $toolSource 'Host/VisualStudioLiveSmoke.Host.csproj'
    Invoke-Logged 'dotnet' 'build-private-host' @('build',$hostProject,'-c','Release','--disable-build-servers',
        '--artifacts-path',$build,"-p:InteropPath=$([IO.Path]::GetDirectoryName($interop))",'-p:UseSharedCompilation=false') | Out-Null
    $launcher = @(Get-ChildItem -LiteralPath (Join-Path $build 'bin') -File -Recurse -Filter 'VisualStudioLiveSmoke.Host.exe')
    if ($launcher.Count -ne 1) { throw 'The private Visual Studio launcher was not built.' }

    Push-Location $fixture
    try {
        $log = Invoke-Logged 'dotnet' 'fixture-sdk' @('--version')
        $sdkVersion = (Get-Content -LiteralPath $log -Raw).Trim()
        if ($FixtureSdkVersion -and $sdkVersion -cne $FixtureSdkVersion) {
            throw "Expected SDK $FixtureSdkVersion for the live fixture, got $sdkVersion."
        }
        $defaultSdkMajor = if ($useNet10) { 10 } else { 8 }
        if (!$FixtureSdkVersion -and ([version]$sdkVersion).Major -ne $defaultSdkMajor) {
            throw "Expected a matching SDK for $fixtureTarget, got $sdkVersion."
        }

        $desktopLog = Invoke-Logged $msbuild 'fixture-desktop-sdk' @($fixtureProject, '-nologo',
            '-p:DesignTimeBuild=true', '-getProperty:NETCoreSdkVersion,MSBuildRuntimeType,TargetFramework')
        $desktop = (Get-Content -LiteralPath $desktopLog -Raw | ConvertFrom-Json).Properties
        if ($desktop.TargetFramework -cne $fixtureTarget) {
            throw "Visual Studio expected $fixtureTarget, got '$($desktop.TargetFramework)'. See $desktopLog."
        }
        if ($desktop.MSBuildRuntimeType -cne 'Full' -or $desktop.NETCoreSdkVersion -cne $sdkVersion) {
            throw "The live fixture uses SDK $sdkVersion with dotnet, but Visual Studio MSBuild reported SDK '$($desktop.NETCoreSdkVersion)' and runtime '$($desktop.MSBuildRuntimeType)'. See $desktopLog."
        }

        Invoke-Logged 'dotnet' 'build-fixture' @('build',$fixtureProject,'--disable-build-servers','-p:UseSharedCompilation=false') | Out-Null
    } finally { Pop-Location }
    $cache = Join-Path $packages "typedxaml.wpf/$($package.PackageVersion)/typedxaml.wpf.$($package.PackageVersion).nupkg"
    if ((Get-FileHash -LiteralPath $cache).Hash -cne $package.PackageSHA256) { throw 'The fixture did not restore the verified WPF package.' }
    if ($checkEditor311) {
        $controlsCache = Join-Path $packages "typedxaml.wpf.controls/$($package.PackageVersion)/typedxaml.wpf.controls.$($package.PackageVersion).nupkg"
        if ((Get-FileHash -LiteralPath $controlsCache).Hash -cne $controls.PackageSHA256) {
            throw 'The fixture did not restore the verified Controls package.'
        }
    }

    $deployment = Deploy-Vsix $vsixArchive 'TypedXaml.Wpf.VisualStudio' $vsix.VsixSHA256 $vsix.VsixVersion
    $env:TYPED_XAML_RELEASE_ASSEMBLY_SHA = $deployment.PayloadHash
    $env:TYPED_XAML_RELEASE_ASSEMBLY_PATH = $deployment.Assembly
    Deploy-Vsix $observer[0].FullName 'TypedXaml.LiveDiagnostics.IsolatedProbe' (Get-FileHash -LiteralPath $observer[0].FullName).Hash '' | Out-Null
    $solution = Join-Path $fixture 'DesignerProbe.sln'
    $hostStarted = $true
    Invoke-Logged $launcher[0].FullName 'live-host' @($devenv,$solution,$ideOutput,$suffix,$xaml) | Out-Null

    $live = Get-Content -LiteralPath (Join-Path $ideOutput 'result.json') -Raw | ConvertFrom-Json
    $launch = Get-Content -LiteralPath $launcherReport -Raw | ConvertFrom-Json
    if ($live.ObservationComplete -ne $true -or $live.OwnedObserver -ne $true -or $launch.Exit -ne 0 -or
        $launch.CleanupComplete -ne $true -or $launch.ControlledDesktopNeverInput -ne $true -or
        $live.Executable -ine $devenv -or
        ([version]$live.IdeVersion).Major -ne ([version]$instance.installationVersion).Major -or
        (Get-FileHash -LiteralPath $xaml).Hash -cne $xamlHash) {
        throw 'The IDE, loaded extension, or authored fixture did not pass the live checks.'
    }
    $result = [pscustomobject]@{
        Passed = $true; VisualStudio = $VisualStudio; InstanceVersion = $instance.installationVersion
        IdeVersion = $live.IdeVersion; IdeFileVersion = $live.FileVersion; FixtureSdk = $sdkVersion
        FixtureDesktopSdk = $desktop.NETCoreSdkVersion; FixtureDesktopMSBuildRuntimeType = $desktop.MSBuildRuntimeType
        FixtureTargetFramework = $desktop.TargetFramework
        PackageVersion = $package.PackageVersion; PackageSHA256 = $package.PackageSHA256
        VsixVersion = $vsix.VsixVersion; VsixSHA256 = $vsix.VsixSHA256; VsixAssemblySHA256 = $deployment.PayloadHash
        LiveReport = (Join-Path $ideOutput 'result.json')
    }
    if ($RequireVisualStudioFloor) {
        $result | Add-Member -NotePropertyName VisualStudioFloor -NotePropertyValue '17.8'
    }
    if ($MeasureEditorOnly) {
        $samples = foreach ($line in Get-Content -LiteralPath (Join-Path $ideOutput 'diagnostics.log')) {
            if ($line -match ' EditorTiming\.(\w+)\[(\d+)\]=(\d+)$') {
                [pscustomobject]@{ Operation=$Matches[1]; Index=[int]$Matches[2]; Microseconds=[long]$Matches[3] }
            }
        }
        if (@($samples | Where-Object Operation -eq 'Hover').Count -ne 11 -or
            @($samples | Where-Object Operation -eq 'Diagnostic').Count -ne 7) { throw 'Editor timings incomplete.' }
        $result | Add-Member -NotePropertyName EditorTimings -NotePropertyValue $samples
    }
    $qualificationFailures = [Collections.Generic.List[string]]::new()
    if ($IncludeCompletion) {
        $completionReport = Join-Path $ideOutput 'diagnostics.log'
        $completionPassed = (Test-Path -LiteralPath $completionReport -PathType Leaf) -and
            (Select-String -LiteralPath $completionReport -Pattern ' Completion\.Passed=True$' -CaseSensitive -Quiet)
        $result | Add-Member -NotePropertyName CompletionReport -NotePropertyValue $completionReport
        $result | Add-Member -NotePropertyName CompletionPassed -NotePropertyValue $completionPassed
        if (!$completionPassed) {
            $qualificationFailures.Add("The live XAML completion checks did not pass. See $completionReport.")
        }
    }
    if ($IncludeMemberCompletion) {
        $memberReport = Join-Path $ideOutput 'diagnostics.log'
        $memberPassed = (Test-Path -LiteralPath $memberReport -PathType Leaf) -and
            (Select-String -LiteralPath $memberReport -Pattern ' MemberCompletion\.Passed=True$' -CaseSensitive -Quiet)
        if ($checkGrid39) {
            $memberPassed = $memberPassed -and (Select-String -LiteralPath $memberReport -Pattern ' Completion\.FilterHeaderDelay=True; TabCommitted=FilterHeaderDelay;' -CaseSensitive -Quiet)
        }
        $result | Add-Member -NotePropertyName MemberCompletionReport -NotePropertyValue $memberReport
        $result | Add-Member -NotePropertyName MemberCompletionPassed -NotePropertyValue $memberPassed
        if ($IncludeCompact) {
            $compactPassed = $memberPassed -and
                (Select-String -LiteralPath $memberReport -Pattern ' Completion\.CompactView=True;' -CaseSensitive -Quiet)
            $result | Add-Member -NotePropertyName CompactViewPassed -NotePropertyValue $compactPassed
            if (!$compactPassed) {
                $qualificationFailures.Add("The compact view checks did not pass. See $memberReport.")
            }
        }
        if ($IncludeBindingReports) {
            $reportsPassed = $memberPassed -and
                (Select-String -LiteralPath $memberReport -SimpleMatch 'QuickInfo.Decision=direct-one-way;' -Quiet) -and
                (Select-String -LiteralPath $memberReport -SimpleMatch 'Fallback.QuickInfo.Decision=two-way-disabled;' -Quiet)
            $result | Add-Member -NotePropertyName BindingReportsPassed -NotePropertyValue $reportsPassed
            if (!$reportsPassed) {
                $qualificationFailures.Add("Binding decision Quick Info failed. See $memberReport.")
            }
        }
        if (!$memberPassed) {
            $qualificationFailures.Add("The live typed binding member completion did not pass. See $memberReport.")
        }
    }
    if ($IncludeNavigation) {
        $navigationReport = Join-Path $ideOutput 'diagnostics.log'
        $navigationPassed = (Test-Path -LiteralPath $navigationReport -PathType Leaf) -and
            (Select-String -LiteralPath $navigationReport -Pattern ' Navigation\.Passed=True$' -CaseSensitive -Quiet)
        $result | Add-Member -NotePropertyName NavigationPassed -NotePropertyValue $navigationPassed
        if (!$navigationPassed) {
            $qualificationFailures.Add("The live XAML navigation checks did not pass. See $navigationReport.")
        }
        if ($checkProfile39) {
            $profilePassed = $navigationPassed -and
                (Select-String -LiteralPath $navigationReport -SimpleMatch 'Navigation.Profile39=True; StaleBlocked=True; Attribute=Text; DiskIntact=True' -CaseSensitive -Quiet)
            $result | Add-Member -NotePropertyName ProfileNavigationPassed -NotePropertyValue $profilePassed
            if (!$profilePassed) { $qualificationFailures.Add("The live profile F12 check did not pass. See $navigationReport.") }
        }
        if ($checkControl310) {
            $watchPassed = $navigationPassed -and
                (Select-String -LiteralPath $navigationReport -SimpleMatch 'Navigation.Watch310=True; Preview=True; Model=EditorModel.Name; DiskIntact=True' -CaseSensitive -Quiet)
            $result | Add-Member -NotePropertyName ControlWatchPassed -NotePropertyValue $watchPassed
            if (!$watchPassed) { $qualificationFailures.Add("The live Watch expression and C# source checks did not pass. See $navigationReport.") }
            $controlPassed = $navigationPassed -and
                (Select-String -LiteralPath $navigationReport -SimpleMatch 'Navigation.Control310=True; QuickInfo=True; StaleBlocked=True; Attribute=Text; DiskIntact=True' -CaseSensitive -Quiet)
            $result | Add-Member -NotePropertyName ControlNavigationPassed -NotePropertyValue $controlPassed
            if (!$controlPassed) { $qualificationFailures.Add("The live control capture Quick Info and F12 checks did not pass. See $navigationReport.") }
        }
    }
    if ($checkTypeView) {
        $previewReport = Join-Path $ideOutput 'diagnostics.log'
        $previewPassed = (Test-Path -LiteralPath $previewReport -PathType Leaf) -and
            (Select-String -LiteralPath $previewReport -SimpleMatch 'Navigation.TypeViewPreview=True; RuntimeType=True; Untouched=True; DiskIntact=True' -CaseSensitive -Quiet)
        $result | Add-Member -NotePropertyName TypeViewPreviewPassed -NotePropertyValue $previewPassed
        if (!$previewPassed) {
            $qualificationFailures.Add("The Type this view preview did not pass. See $previewReport.")
        }
        if ($IncludeNavigation) {
            $applyPassed = $previewPassed -and
                (Select-String -LiteralPath $previewReport -SimpleMatch 'Navigation.TypeViewApplied=True; CancelUnchanged=True; Confirmed=True; OneUndo=True; DiskIntact=True' -CaseSensitive -Quiet)
            $result | Add-Member -NotePropertyName TypeViewApplyPassed -NotePropertyValue $applyPassed
            if (!$applyPassed) {
                $qualificationFailures.Add("The Type this view Cancel, Apply and Undo checks did not pass. See $previewReport.")
            }
        }
    }
    if ($IncludeEditor38) {
        $enumPassed = $navigationPassed -and
            (Select-String -LiteralPath $navigationReport -SimpleMatch 'Navigation.EnumCases=True; TX0245=True; Preview=True; OneUndo=True; DiskIntact=True' -CaseSensitive -Quiet)
        $pickerPassed = $navigationPassed -and
            (Select-String -LiteralPath $navigationReport -SimpleMatch 'Navigation.ModelPicker=True; Confirmed=True; OneUndo=True; DiskIntact=True' -CaseSensitive -Quiet)
        $result | Add-Member -NotePropertyName EnumCasesPassed -NotePropertyValue $enumPassed
        $result | Add-Member -NotePropertyName ModelPickerPassed -NotePropertyValue $pickerPassed
        if (!$enumPassed) { $qualificationFailures.Add("The missing enum cases action did not pass. See $navigationReport.") }
        if (!$pickerPassed) { $qualificationFailures.Add("The runtime model picker did not pass. See $navigationReport.") }
    }
    if ($checkEditor311) {
        $required = @(
            'Completion.Auto311=True; TabCommitted=ProbeTitle;'
            'Completion.NamedElement311=True; TabCommitted=LoanEditor;'
            'Completion.NamedProperty311=True; TabCommitted=DisplayCaption;'
            'Completion.SuggestionHandler311=True; TabCommitted=FindBorrowersAsync;'
            'Completion.SuggestionPath311=True; TabCommitted=CompanyName;'
            'Navigation.Editor311=True; Auto=ProbeTitle; Name=LoanEditor; Member=DisplayCaption; Handler=FindBorrowersAsync; Display=CompanyName; DiskIntact=True'
        )
        $missing = @($required | Where-Object {
            !(Select-String -LiteralPath $navigationReport -SimpleMatch $_ -CaseSensitive -Quiet)
        })
        $editor311Passed = $memberPassed -and $navigationPassed -and !$missing.Count
        $result | Add-Member -NotePropertyName ControlsSHA256 -NotePropertyValue $controls.PackageSHA256
        $result | Add-Member -NotePropertyName Editor311Passed -NotePropertyValue $editor311Passed
        if ($missing.Count) {
            $qualificationFailures.Add("Missing 3.11 editor evidence in $navigationReport. Expected: $($missing -join ' / ')")
        }
    }
    if ($IncludeOrdinaryBindingQuickAction) {
        $ordinaryReport = Join-Path $ideOutput 'diagnostics.log'
        $ordinaryPassed = (Test-Path -LiteralPath $ordinaryReport -PathType Leaf) -and
            (Select-String -LiteralPath $ordinaryReport -SimpleMatch 'OrdinaryBindingOptions.QuickAction.Applied=True; DiagnosticCleared=True; OneUndoRestoredTypo=True; DiskIntact=True' -CaseSensitive -Quiet)
        $result | Add-Member -NotePropertyName OrdinaryBindingQuickActionPassed -NotePropertyValue $ordinaryPassed
        if (!$ordinaryPassed) {
            $qualificationFailures.Add("The live ordinary binding Quick Action did not pass. See $ordinaryReport.")
        }
    }
    if ($IncludeDesigner) {
        $designerPassed = $false
        try {
            Invoke-DesignerQualification $launcher[0].FullName $solution | Out-Null
            $designerPassed = $true
        } catch {
            $qualificationFailures.Add($_.Exception.Message)
        }
        $designerReport = Join-Path $OutputRoot 'designer/result.json'
        if (Test-Path -LiteralPath $designerReport -PathType Leaf) {
            $result | Add-Member -NotePropertyName DesignerReport -NotePropertyValue $designerReport
        }
        $result | Add-Member -NotePropertyName DesignerPassed -NotePropertyValue $designerPassed
    }
    $result.Passed = $qualificationFailures.Count -eq 0
    $result | Add-Member -NotePropertyName QualificationFailures -NotePropertyValue $qualificationFailures.ToArray()
} finally {
    Pop-Location
    foreach ($name in $previous.Keys) {
        $value = $previous[$name]
        if ($null -eq $value) { $value = [NullString]::Value }
        [Environment]::SetEnvironmentVariable($name,$value,'Process')
    }
    $shutdown = $hostStarted -and (Test-PrivateHostShutdown $launcherReport $suffix)
    try { Remove-PrivateProfiles $profiles $instanceProfile (!$hostStarted -or $shutdown) }
    finally { if ($shutdown) { Remove-PrivateProtocolLogs $ideOutput } }
}
$result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
if (!$result.Passed) { throw ($qualificationFailures -join [Environment]::NewLine) }
