#requires -Version 7.0
[CmdletBinding(DefaultParameterSetName = 'Inspect')]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [Parameter(Mandatory, ParameterSetName = 'Inspect')][string]$InspectCodePath,
    [Parameter(Mandatory, ParameterSetName = 'Prepare')][switch]$PrepareOnly,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$SdkVersion,
    [Parameter(ParameterSetName = 'Inspect')][ValidatePattern('^\d+\.\d+\.\d+$')][string]$ExpectedToolVersion = '2026.3.1',
    [string]$DotNetPath = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'JetBrains WPF XAML inspection requires Windows.' }
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')

# InspectCode can still write OS profile metadata. Run on a disposable Windows host.
if (![IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
if (![IO.Path]::IsPathFullyQualified($DotNetPath)) { throw 'Use an absolute path to dotnet.exe.' }
$VerificationRoot = (Resolve-Path -LiteralPath $VerificationRoot).ProviderPath.TrimEnd('\','/')
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
if ($OutputRoot.StartsWith($VerificationRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Use an OutputRoot outside VerificationRoot.'
}
$dotnet = Get-Item -LiteralPath $DotNetPath
if ($dotnet -isnot [IO.FileInfo] -or $dotnet.Name -ine 'dotnet.exe') { throw 'Provide an existing dotnet.exe.' }
if (!$PrepareOnly) {
    if (![IO.Path]::IsPathFullyQualified($InspectCodePath)) { throw 'Use an absolute path to jb.exe.' }
    $jb = Get-Item -LiteralPath $InspectCodePath
    if ($jb -isnot [IO.FileInfo] -or $jb.Name -ine 'jb.exe') { throw 'Provide an existing jb.exe.' }
    $jbHash = (Get-FileHash -LiteralPath $jb.FullName).Hash
}
$sdkPath = Join-Path $dotnet.DirectoryName "sdk/$SdkVersion"
$sdksPath = Join-Path $sdkPath 'Sdks'
$msbuildPath = Join-Path $sdkPath 'MSBuild.dll'
if (!(Test-Path -LiteralPath $msbuildPath -PathType Leaf) -or
    !(Test-Path -LiteralPath (Join-Path $sdkPath 'Current/Microsoft.Common.props') -PathType Leaf) -or
    !(Test-Path -LiteralPath (Join-Path $sdksPath 'Microsoft.NET.Sdk/Sdk/Sdk.props') -PathType Leaf) -or
    !(Test-Path -LiteralPath (Join-Path $sdksPath 'Microsoft.NET.Sdk/Sdk/Sdk.targets') -PathType Leaf)) {
    throw "The pinned SDK $SdkVersion is incomplete under $($dotnet.DirectoryName)."
}
$receiptPath = Join-Path $VerificationRoot 'result.json'
$receiptHash = (Get-FileHash -LiteralPath $receiptPath).Hash
$receipt = Get-Content -LiteralPath $receiptPath -Raw | ConvertFrom-Json
$package = Get-WxsgVerifiedPackageId $receipt
$version = [string]$receipt.PackageVersion
if ($receipt.Passed -ne $true -or $receipt.Published -ne $false -or
    $receipt.SmokeResult -cne 'Native package smoke: 12 checks passed.' -or
    $package -cne 'TypedXaml.Wpf' -or $version -cnotmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or
    ![IO.Path]::IsPathFullyQualified([string]$receipt.PackagePath)) {
    throw 'VerificationRoot must contain a successful, local TypedXaml.Wpf package receipt.'
}
$archive = (Resolve-Path -LiteralPath $receipt.PackagePath).ProviderPath
$hash = (Get-FileHash -LiteralPath $archive).Hash
if ($hash -cne $receipt.PackageSHA256) { throw 'The verified package archive changed.' }

$fixture = Join-Path $OutputRoot 'fixture'
$designer = Join-Path $fixture 'Designer'
$feed = Join-Path $OutputRoot 'feed'
$temp = Join-Path $OutputRoot 'tmp'
$packages = Join-Path $OutputRoot 'packages'
$localAppData = Join-Path $OutputRoot 'local-app-data'
$appData = Join-Path $OutputRoot 'app-data'
$fixtureSource = Join-Path $PSScriptRoot '../tests/VisualStudioLiveSmoke/Fixture'
$positiveFiles = @('Live.xaml','Designer/Stock.xaml','Designer/WithData.xaml','Designer/WithoutData.xaml')
$fixtureFiles = $positiveFiles + @('Designer/Legacy.xaml','Designer/DesignerViews.cs',
    'DesignerProbe.csproj','DesignerProbe.sln','Views.cs')
New-Item -ItemType Directory -Path $designer,$feed,$temp,$localAppData,$appData | Out-Null
foreach ($file in $fixtureFiles) {
    Copy-Item -LiteralPath (Join-Path $fixtureSource $file) -Destination (Join-Path $fixture $file)
}
$project = Join-Path $fixture 'DesignerProbe.csproj'
$referenceToken = '__TYPED_XAML_PACKAGE_VERSION__'
$projectText = [IO.File]::ReadAllText($project)
if ([regex]::Matches($projectText, $referenceToken).Count -ne 1) {
    throw 'The fixture must declare exactly one candidate package version placeholder.'
}
[IO.File]::WriteAllText($project, $projectText.Replace($referenceToken, $version))
@{ sdk = @{ version = $SdkVersion; rollForward = 'disable' } } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $fixture 'global.json')
$feedArchive = Join-Path $feed "$package.$version.nupkg"
Copy-Item -LiteralPath $archive -Destination $feedArchive
$config = Join-Path $fixture 'NuGet.Config'
@'
<configuration>
  <packageSources><clear /><add key="verified" value="../feed" /></packageSources>
  <config><add key="globalPackagesFolder" value="../packages" /></config>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
</configuration>
'@ | Set-Content -LiteralPath $config

function Assert-FixturePackage {
    foreach ($path in @($archive,$feedArchive,$cached)) {
        if ((Get-FileHash -LiteralPath $path).Hash -cne $hash) { throw "The fixture package changed at $path." }
    }
    if ((Get-FileHash -LiteralPath $receiptPath).Hash -cne $receiptHash) { throw 'The original verification receipt changed.' }
}

function Invoke-Logged([string]$Executable, [string]$Name, [string[]]$Options) {
    $log = Join-Path $OutputRoot "$Name.log"
    & $Executable @Options *> $log
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $log -Tail 30 | Write-Host
        throw "$Name failed. See $log."
    }
    $log
}

function Read-Inspection([string]$Name, [string[]]$ExpectedFiles) {
    $report = Join-Path $OutputRoot "$Name.sarif"
    $cache = Join-Path $OutputRoot 'inspectcode-cache'
    $logs = Join-Path $OutputRoot 'inspectcode-logs'
    $log = Invoke-Logged $jb.FullName $Name @('inspectcode','DesignerProbe.sln',
        "--dotnetcore=$($dotnet.FullName)","--dotnetcoresdk=$SdkVersion","--caches-home=$cache","--LogFolder=$logs",
        '--no-buildin-settings','--no-build','--no-updates','--exclude=**/Legacy.xaml',
        '--properties=Configuration=Release','--format=Sarif',"-o=$report")
    $console = Get-Content -LiteralPath $log -Raw
    $toolVersion = [regex]::Escape($ExpectedToolVersion)
    if ($console -cnotmatch "(?m)^JetBrains Inspect Code $toolVersion\r?$") {
        throw "InspectCode $ExpectedToolVersion was not reported. See $log."
    }
    foreach ($file in $ExpectedFiles) {
        # Clean files need not appear in SARIF artifacts. The inspection log proves each was inspected.
        $leaf = [regex]::Escape((Split-Path -Leaf $file))
        if ($console -cnotmatch "(?m)^Inspecting $leaf\r?$") { throw "$Name did not inspect $file. See $log." }
    }
    $sarif = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json -Depth 40
    $run = @($sarif.runs)
    if ($sarif.version -cne '2.1.0' -or $run.Count -ne 1 -or
        $run[0].tool.driver.name -cne 'InspectCode' -or !$run[0].tool.driver.semanticVersion -or
        @($run[0].invocations).Count -ne 1 -or $run[0].invocations[0].executionSuccessful -ne $true -or
        [uri]$run[0].originalUriBaseIds.solutionDir.uri -ne [uri]($fixture + [IO.Path]::DirectorySeparatorChar)) {
        throw "$Name did not report a successful inspection of the copied solution. See $report."
    }
    $run[0]
}

function Get-XamlIssues($Run) {
    foreach ($result in $Run.results) {
        foreach ($location in $result.locations.physicalLocation) {
            $artifact = $location.artifactLocation
            if ($artifact.uriBaseId -cne 'solutionDir' -or $artifact.uri -notmatch '\.xaml$') { continue }
            [pscustomobject]@{
                File = [uri]::UnescapeDataString($artifact.uri).Replace('\','/')
                Level = $result.level
                Rule = $result.ruleId
                Line = $location.region.startLine
                Column = $location.region.startColumn
                Message = $result.message.text
            }
        }
    }
}

$environment = @{
    DOTNET_CLI_HOME = Join-Path $OutputRoot 'dotnet-home'
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = 'true'
    DOTNET_NOLOGO = 'true'
    DOTNET_HOST_PATH = $dotnet.FullName
    DOTNET_ROOT = $dotnet.DirectoryName
    MSBUILDDISABLENODEREUSE = '1'
    UseSharedCompilation = 'false'
    # Both dotnet and InspectCode inherit the exact SDK path, including a mounted SDK in Windows Sandbox.
    MSBuildSDKsPath = $sdksPath
    MSBuildEnableWorkloadResolver = 'false'
    MSBuildExtensionsPath = $sdkPath
    MSBUILD_EXE_PATH = $msbuildPath
    VSINSTALLDIR = $null
    NUGET_PACKAGES = $packages
    NUGET_HTTP_CACHE_PATH = Join-Path $OutputRoot 'http-cache'
    NUGET_PLUGINS_CACHE_PATH = Join-Path $OutputRoot 'plugin-cache'
    NUGET_SCRATCH = Join-Path $OutputRoot 'nuget-scratch'
    TEMP = $temp
    TMP = $temp
    APPDATA = $appData
    LOCALAPPDATA = $localAppData
}
$previous = @{}
Push-Location -LiteralPath $fixture
try {
    foreach ($name in $environment.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $environment[$name], 'Process')
    }
    $sdkLog = Invoke-Logged $dotnet.FullName 'sdk' @('--version')
    if ((Get-Content -LiteralPath $sdkLog -Raw).Trim() -cne $SdkVersion) {
        throw "The fixture did not use the pinned SDK $SdkVersion."
    }

    Invoke-Logged $dotnet.FullName 'restore' @('restore',$project,'--configfile',$config,'--disable-build-servers',
        "-p:RestoreSources=$feed",'-p:NuGetAudit=false') | Out-Null
    $packageFolder = $package.ToLowerInvariant()
    $versionFolder = $version.ToLowerInvariant()
    $cached = Join-Path $packages "$packageFolder/$versionFolder/$packageFolder.$versionFolder.nupkg"
    if ((Get-FileHash -LiteralPath $cached).Hash -cne $hash) {
        throw 'The package restored for the fixture differs from the verified archive.'
    }
    Invoke-Logged $dotnet.FullName 'build' @('build',$project,'-c','Release','--no-restore',
        '--disable-build-servers','-p:UseSharedCompilation=false') | Out-Null

    if ($PrepareOnly) {
        Assert-FixturePackage
        Write-Output (Join-Path $fixture 'DesignerProbe.sln')
        return
    }

    $positive = Read-Inspection 'positive' $positiveFiles
    $issues = @(Get-XamlIssues $positive | Where-Object File -CIn $positiveFiles)
    if ($issues | Where-Object { $_.Level -cnotin @('note','none') }) {
        throw 'InspectCode reported a warning or error in the stock or Typed XAML fixture. See positive.sarif.'
    }
    $negativeFile = 'NegativeStockMarkup.xaml'
    $negativePath = Join-Path $fixture $negativeFile
    @'
<UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <TextBlock Text="{NoSuchJetBrainsProbeExtension}" />
</UserControl>
'@ | Set-Content -LiteralPath $negativePath
    $negative = Read-Inspection 'negative' ($positiveFiles + $negativeFile)
    $control = @(Get-XamlIssues $negative | Where-Object {
        $_.File -ceq $negativeFile -and $_.Level -ceq 'error' -and $_.Rule -ceq '.XAMLErrors' -and
        $_.Line -eq 3 -and $_.Column -eq 21 -and $_.Message -clike '*NoSuchJetBrainsProbeExtension*'
    })
    if ($control.Count -ne 1 -or $positive.tool.driver.semanticVersion -cne $negative.tool.driver.semanticVersion) {
        throw 'InspectCode did not report the deliberate, authored stock XAML error. See negative.sarif.'
    }
    Assert-FixturePackage
    if ((Get-FileHash -LiteralPath $jb.FullName).Hash -cne $jbHash) { throw 'The InspectCode launcher changed.' }
    [ordered]@{
        Passed = $true
        PackageVersion = $version
        PackageSHA256 = $hash
        DotNetSdk = $SdkVersion
        Tool = 'JetBrains.ReSharper.GlobalTools'
        ToolVersion = $ExpectedToolVersion
        EngineVersion = $positive.tool.driver.semanticVersion
        PositiveXamlFiles = $positiveFiles
        PositiveXamlIssues = $issues
        PositiveXamlWarningsOrErrors = 0
        NegativeXamlControl = $control[0]
        RiderIdeLaunched = $false
        DesignerPreviewTested = $false
    } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    Write-Host 'JetBrains InspectCode passed the stock and Typed XAML checks and detected the negative control.'
} finally {
    foreach ($name in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
    }
    Pop-Location
}
