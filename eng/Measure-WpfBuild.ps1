#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [ValidateRange(1, 2147483647)][int[]]$ViewCounts = @(10, 100, 500),
    [ValidateRange(1, 2147483647)][int]$Repetitions = 3,
    [switch]$CompilerReuse,
    [switch]$AutomaticCompilerReuse,
    [switch]$AutomaticSdkCompilerReuse,
    [switch]$SharedCSharp,
    [switch]$AgainstStock,
    [switch]$EditCSharp,
    [switch]$CheckBindingReports,
    [switch]$WithPageWarning,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$SdkVersion,
    [ValidateRange(0, 2147483647)][int]$ExtraSourceFiles = 0
)
$ErrorActionPreference = 'Stop'
if ($AutomaticCompilerReuse -or $AutomaticSdkCompilerReuse) {
    if ($CompilerReuse -or ($AutomaticCompilerReuse -and $AutomaticSdkCompilerReuse)) {
        throw 'Choose one of CompilerReuse, AutomaticCompilerReuse and AutomaticSdkCompilerReuse.'
    }
    if ($env:CI -eq 'true' -or $env:ContinuousIntegrationBuild -eq 'true') {
        throw 'Run an automatic compiler reuse comparison outside CI. CI disables automatic reuse.'
    }
    $CompilerReuse = $true
}
if ($SharedCSharp -and !$CompilerReuse) { throw 'SharedCSharp requires a compiler reuse benchmark.' }
if ($EditCSharp -and (!$CompilerReuse -or $WithPageWarning -or $CheckBindingReports)) {
    throw 'EditCSharp requires a compiler reuse benchmark without XAML warning or report probes.'
}
if ($AgainstStock -and (!$AutomaticCompilerReuse -or $WithPageWarning -or $CheckBindingReports -or $Repetitions % 4)) {
    throw 'AgainstStock requires AutomaticCompilerReuse, a multiple of four repetitions and no warning or report probe.'
}
if ($CompilerReuse -and $Repetitions -gt 31) { throw 'Use at most 31 warm pairs per compiler process.' }
if (-not $IsWindows) { throw 'WPF builds require Windows.' }
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')

if (-not [IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$VerificationRoot = (Resolve-Path -LiteralPath $VerificationRoot).Path
$receipt = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if ($receipt.Passed -ne $true -or $receipt.Published -ne $false -or
    $receipt.SmokeResult -cne 'Native package smoke: 12 checks passed.') {
    throw 'VerificationRoot must contain a successful eng/Test-Native.ps1 result.'
}
$packageId = Get-WxsgVerifiedPackageId $receipt
$packageVersion = [string]$receipt.PackageVersion
if ($packageVersion -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid verified package version.' }
if ($EditCSharp -and [version]($packageVersion.Split('-')[0]) -lt [version]'3.9.0') {
    throw 'EditCSharp needs build profiles from TypedXaml.Wpf 3.9 or newer.'
}
$standalone = $EditCSharp -and ($AutomaticCompilerReuse -or $AutomaticSdkCompilerReuse) -and
    [version]($packageVersion.Split('-')[0]) -lt [version]'3.11.0'
if ($standalone -and !$AgainstStock) {
    throw 'Before 3.11, automatic C# edits use fresh processes. Compare with -AgainstStock instead.'
}
$archive = [IO.Path]::GetFullPath([string]$receipt.PackagePath)
$packageHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
if ($packageHash -cne $receipt.PackageSHA256) { throw 'The verified package archive hash changed.' }
$viewCounts = @($ViewCounts | Sort-Object -Unique)
if ($WithPageWarning -and (!$CompilerReuse -or $viewCounts[0] -lt 3 -or [version]($packageVersion.Split('-')[0]) -lt [version]'3.9.0')) {
    throw 'WithPageWarning requires a compiler reuse benchmark, at least three views and TypedXaml.Wpf 3.9 or newer.'
}
$defaultSdk = Join-Path $PSScriptRoot '../global.json'
$frameworkSdk = if ($SdkVersion) { $SdkVersion } else { (Get-Content -LiteralPath $defaultSdk -Raw | ConvertFrom-Json).sdk.version }
if ($AutomaticSdkCompilerReuse -and ([version]$frameworkSdk).Major -notin 10,11) {
    throw 'The automatic SDK generator benchmark requires a .NET 10 or 11 SDK.'
}

$source = Join-Path $OutputRoot 'source'
$feed = Join-Path $OutputRoot 'feed'
$packages = Join-Path $OutputRoot 'packages'
$logs = Join-Path $OutputRoot 'logs'
$artifacts = Join-Path $OutputRoot 'artifacts'
$temp = Join-Path $OutputRoot 'tmp'
foreach ($path in @($source, $feed, $packages, $logs, $temp)) { [void][IO.Directory]::CreateDirectory($path) }
$localArchive = Join-Path $feed (Split-Path $archive -Leaf)
Copy-Item -LiteralPath $archive -Destination $localArchive
if ((Get-FileHash -LiteralPath $localArchive -Algorithm SHA256).Hash -cne $packageHash) {
    throw 'The benchmark feed copy differs from the verified archive.'
}
$config = Join-Path $source 'NuGet.Config'
'<configuration><packageSources><clear /></packageSources><fallbackPackageFolders><clear /></fallbackPackageFolders></configuration>' |
    Set-Content -LiteralPath $config
if ($SdkVersion) {
    @{ sdk = @{ version = $SdkVersion; rollForward = 'disable' } } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $source 'global.json')
} else {
    Copy-Item -LiteralPath $defaultSdk -Destination $source
}

$targetFramework = "net$(([version]$frameworkSdk).Major).0-windows"
$legacyPackage = $receipt.ProjectSettingsContract -cne 'TypedXaml' -and
    [version]($packageVersion.Split('-')[0]) -lt [version]'0.2.0'
$fixtures = @(
    [pscustomobject]@{ Mode = 'Stock'; Name = 'StockBuildBenchmark' }
    [pscustomobject]@{ Mode = 'Native'; Name = 'NativeBuildBenchmark' }
)
foreach ($fixture in $fixtures) {
    $directory = Join-Path $source $fixture.Name
    [void][IO.Directory]::CreateDirectory($directory)
    $fixture | Add-Member -NotePropertyName Directory -NotePropertyValue $directory
    $fixture | Add-Member -NotePropertyName Project -NotePropertyValue (Join-Path $directory "$($fixture.Name).csproj")
    $packageReference = if ($fixture.Mode -eq 'Native') {
        @"
  <ItemGroup>
    <PackageReference Include="$packageId" Version="$packageVersion" />
  </ItemGroup>
"@
    }
    $legacyOptions = if ($fixture.Mode -eq 'Native' -and $legacyPackage) {
        @'
    <WpfXsgEnabled>true</WpfXsgEnabled>
    <WpfXsgBackend>Native</WpfXsgBackend>
'@
    }
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>$targetFramework</TargetFramework>
    <UseWPF>true</UseWPF>
$legacyOptions
  </PropertyGroup>
$packageReference
</Project>
"@ | Set-Content -LiteralPath $fixture.Project
    @'
using System.ComponentModel;
using System.Windows.Controls;

namespace BuildBenchmark;

public sealed partial class Model : INotifyPropertyChanged
{
    public string Name => "Example";
    public int Count => 2;
    public event PropertyChangedEventHandler PropertyChanged { add { } remove { } }
}

// A reference from each view ensures both projects exercise WPF's local-type pass.
public sealed class Caption : TextBlock { }
'@ | Set-Content -LiteralPath (Join-Path $directory 'Model.cs')
    if ($AutomaticSdkCompilerReuse) {
        # Both the typed view and final C# compilation need generated members.
        @'
using System.Text.Json.Serialization;
namespace BuildBenchmark;
public sealed record Loan(string Code);
[JsonSerializable(typeof(Loan))]
public partial class LoanContext : JsonSerializerContext { }
public sealed partial class Model
{
    public LoanContext Contract => LoanContext.Default;
}
'@ | Set-Content -LiteralPath (Join-Path $directory 'LoanContext.cs')
    }
    if ($WithPageWarning -and $fixture.Mode -eq 'Native') {
        @'
namespace BuildBenchmark;
public sealed partial class Model
{
    public bool Show => true;
    public string Draft { get; set; } = "";
}
'@ | Set-Content -LiteralPath (Join-Path $directory 'Draft.cs')
    }
    if ($ExtraSourceFiles) {
        $models = [IO.Directory]::CreateDirectory((Join-Path $directory 'Models')).FullName
        for ($number = 1; $number -le $ExtraSourceFiles; $number++) {
            $code = "namespace BuildBenchmark.Models; public sealed class Item$number { public int Id {get;set;} public string Name {get; set;} public string Description {get; set;} public override string ToString() => Name; }"
            [IO.File]::WriteAllText((Join-Path $models "Item$number.cs"), $code)
        }
    }
}

function Write-UnrelatedMethod($Fixture, [int]$Value) {
    "namespace BuildBenchmark; internal static class Unrelated { internal static int Read() => $Value; }" |
        Set-Content -LiteralPath (Join-Path $Fixture.Directory 'Unrelated.cs')
}

function Write-View($Fixture, [int]$Number, [string]$Tag) {
    $name = 'View{0:D4}' -f $Number
    $declaration = ''
    $pendingEditor = ''
    $binding = 'Binding'
    $value = if ($AutomaticSdkCompilerReuse) { 'Contract.Loan.Type.FullName, Mode=OneTime' } else { 'Count, Mode=OneWay' }
    if ($Fixture.Mode -eq 'Native') {
        $uri = if ($legacyPackage) { 'urn:wxsg' } else { 'urn:typed-xaml' }
        $declaration = 'xmlns:tx="' + $uri + '" x:DataType="local:Model"'
        $binding = 'tx:Bind'
        if ($WithPageWarning -and $Number -eq 1) {
            $pendingEditor = '<tx:If When="{tx:Bind Show}"><TextBox Text="{tx:Bind Draft}" /></tx:If>'
        }
    }
    @"
<UserControl x:Class="BuildBenchmark.$name"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:local="clr-namespace:BuildBenchmark"
    $declaration Tag="$Tag">
  <StackPanel>
    <local:Caption Text="{$binding Name, Mode=OneWay}" />
    <TextBlock Text="{$binding $value}" />
  $pendingEditor</StackPanel>
</UserControl>
"@ | Set-Content -LiteralPath (Join-Path $Fixture.Directory "$name.xaml")
}

$common = @("-p:ArtifactsPath=$artifacts", '-p:UseArtifactsOutput=true', "-p:RestorePackagesPath=$packages",
    "-p:RestoreSources=$feed", "-p:RestoreConfigFile=$config", '-p:RestoreFallbackFolders=',
    '-p:RestoreAdditionalProjectFallbackFolders=', '-p:RestoreAdditionalProjectSources=', '-p:NuGetAudit=false')
if ($WithPageWarning) { $common += @('-p:BenchPageWarning=true', '-p:TypedXamlBuildProfile=true') }
if ($AgainstStock) { $common += '-p:BenchAgainstStock=true' }
if ($standalone) { $common += '-p:BenchStandalone=true' }
if ($EditCSharp) { $common += '-p:TypedXamlBuildProfile=true' }
if ($AutomaticCompilerReuse) {
    # This synthetic project needs no generated members. Keep both legs peer-free.
    $common += @('-p:BenchAutomatic=true', '-p:TypedXamlSkipGenerators=*')
} elseif ($AutomaticSdkCompilerReuse) {
    $common += '-p:BenchAutomatic=true'
}
if ($AutomaticSdkCompilerReuse -or $AutomaticCompilerReuse) {
    $common += @('-p:ImportDirectoryBuildProps=false', '-p:ImportDirectoryBuildTargets=false')
}
$measurements = [Collections.Generic.List[object]]::new()
$nativePublications = [Collections.Generic.List[object]]::new()
$result = [ordered]@{
    Passed = $false
    Failure = $null
    Package = @{ Id = $packageId; Version = $packageVersion; SHA256 = $packageHash }
    Environment = [ordered]@{
        DotNetSdk = $null
        DotNetInfoLog = (Join-Path $logs 'dotnet-info.log')
        Host = [Runtime.InteropServices.RuntimeInformation]::OSDescription
        OSArchitecture = [string][Runtime.InteropServices.RuntimeInformation]::OSArchitecture
        ProcessArchitecture = [string][Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture
        Processor = $env:PROCESSOR_IDENTIFIER
        LogicalProcessors = [Environment]::ProcessorCount
        PowerShell = $PSVersionTable.PSVersion.ToString()
    }
    TargetFramework = $targetFramework
    Configuration = 'Release'
    ViewCounts = $viewCounts
    Repetitions = $Repetitions
    BindingsPerView = 2
    ExtraBindingsInFirstView = if ($WithPageWarning) { 2 } else { 0 }
    WithPageWarning = $WithPageWarning.IsPresent
    ExtraSourceFiles = $ExtraSourceFiles
    LocalTypePass = $true
    TimerScope = 'Elapsed dotnet build wall-clock time. Restore and Clean excluded. Build servers disabled.'
    Measurements = $measurements
    NativePublications = $nativePublications
    Summary = @()
}

function Invoke-DotNet([string]$Name, [string[]]$Arguments, $Measurement) {
    $log = Join-Path $logs "$Name.log"
    $started = [DateTimeOffset]::UtcNow
    $clock = [Diagnostics.Stopwatch]::StartNew()
    & dotnet @Arguments *> $log
    $exitCode = $LASTEXITCODE
    $clock.Stop()
    if ($null -ne $Measurement) {
        $measurements.Add([pscustomobject]@{
            Views = $Measurement.Views
            Iteration = $Measurement.Iteration
            Mode = $Measurement.Mode
            State = $Measurement.State
            ElapsedMilliseconds = $clock.Elapsed.TotalMilliseconds
            StartedUtc = $started
            ExitCode = $exitCode
            Log = $log
        })
        Write-Host ('{0} {1:N1} ms' -f $Name, $clock.Elapsed.TotalMilliseconds)
    }
    if ($exitCode -ne 0) {
        Get-Content -LiteralPath $log -Tail 25 | Write-Host
        throw "$Name failed with exit code $exitCode."
    }
}

function Measure-Build($Fixture, [int]$Count, [int]$Iteration, [string]$State) {
    Invoke-DotNet "$Count-$Iteration-$($Fixture.Mode)-$State" (
        @('build', $Fixture.Project, '-c', 'Release', '--no-restore', '--disable-build-servers', '--nologo', '-v:quiet') + $common
    ) @{ Views = $Count; Iteration = $Iteration; Mode = $Fixture.Mode; State = $State }
}
function Measure-CompilerReuse($Fixture, [int]$Count, [int]$ChangedView) {
    $page = if ($EditCSharp) { 'Unrelated.cs' } else { 'View{0:D4}.xaml' -f $ChangedView }
    function Write-BenchmarkEdit($Project, [string]$Tag) {
        if ($EditCSharp) {
            $value = switch ($Tag) { 'left' { 1 } 'right' { 2 } default { 0 } }
            Write-UnrelatedMethod $Project $value
        } else {
            Write-View $Project $ChangedView $Tag
        }
    }
    if ($AgainstStock) {
        $stock = $fixtures[0]
        foreach ($tag in 'left', 'right') {
            Write-BenchmarkEdit $stock $tag
            Copy-Item -LiteralPath (Join-Path $stock.Directory $page) -Destination (Join-Path $source "stock-$tag.txt") -Force
        }
        Write-BenchmarkEdit $stock 'initial'
        Invoke-DotNet "$Count-stock-initial" (@('build', $stock.Project, '-c', 'Release', '--no-restore',
            '--disable-build-servers', '-v:quiet') + $common) $null
    }
    foreach ($tag in 'left', 'right') {
        Write-BenchmarkEdit $Fixture $tag
        Copy-Item -LiteralPath (Join-Path $Fixture.Directory $page) -Destination (Join-Path $source "$tag.txt") -Force
    }
    # Compare incremental assemblies only. WPF's initial build starts without
    # generated files and can order compiler inputs differently.
    Write-BenchmarkEdit $Fixture 'initial'
    Invoke-DotNet "$Count-initial" (@('build', $Fixture.Project, '-c', 'Release', '--no-restore',
        '--disable-build-servers', '-v:quiet') + $common) $null
    if ($AutomaticSdkCompilerReuse) {
        $proof = (Read-WxsgPublication $intermediate).Document.DocumentElement
        if ($proof.GetAttribute('SdkReuse') -cne 'true' -or $proof.GetAttribute('PeerFree') -ceq 'true' -or
            $proof.GetAttribute('ToolkitReuse') -ceq 'true') {
            throw 'The initial build did not qualify for automatic SDK generator reuse.'
        }
    }
    $name = "$Count-reuse"
    Invoke-DotNet $name (@('msbuild', 'BuildEdit.csproj', '-restore', '-t:Measure', '-m:1', '-nr:false',
        '-v:minimal', '-p:Configuration=Release', "-p:UseSharedCompilation=$($SharedCSharp.IsPresent)",
        "-p:BenchView=$page", "-p:BenchPairs=$Repetitions") + $common) $null
    $log = Join-Path $logs "$name.log"
    if ($EditCSharp) {
        $expected = if ($AgainstStock) { $Repetitions + 2 } else { 2 * ($Repetitions + 1) }
        $profiles = @(Select-String -LiteralPath $log -SimpleMatch " 0 reused, $Count regenerated |")
        if ($profiles.Count -ne $expected) {
            throw "A C# edit must check all $Count views on every build. See $log."
        }
    }
    if ($WithPageWarning) {
        $regenerated = if ([version]($packageVersion.Split('-')[0]) -ge [version]'3.10.0') { 2 } else { $Count }
        $expected = "$Count pages, $($Count - $regenerated) reused, $regenerated regenerated"
        $profiles = @(Select-String -LiteralPath $log -SimpleMatch $expected)
        if ($profiles.Count -ne 2 * ($Repetitions + 1)) {
            throw "Expected '$expected' on every edited build. See $log."
        }
    }
    $hashes = @{}
    $workerId = $null
    foreach ($line in Get-Content -LiteralPath $log) {
        if ($line -notmatch 'Sample (\d+) (left|right) (true|false|stock) (\d+) (\d+) (\d+|-) ([A-F0-9]{64}) (\d+) (\d+) (\d+) (\d+) (\d+) (\d+)') { continue }
        $pair = [int]$Matches[1]
        $mode = if ($Matches[3] -eq 'stock') { 'Stock' } elseif ($Matches[3] -eq 'true') { 'Reused' } else { 'Fresh' }
        $tag = if ($mode -eq 'Stock') { 'stock-' + $Matches[2] } else { $Matches[2] }
        $hash = $Matches[7]
        if ($hashes.ContainsKey($tag) -and $hashes[$tag] -ne $hash) { throw "Assembly mismatch for $tag." }
        $hashes[$tag] = $hash
        if ($mode -eq 'Reused') {
            if ($workerId -and $workerId -ne $Matches[6]) { throw "Worker changed during measurement." }
            $workerId = $Matches[6]
        }
        if ($pair -gt 0) {
            $measurements.Add([pscustomobject]@{
                Views = $Count; Iteration = $pair; Mode = $mode; State = if ($EditCSharp) { 'EditUnrelatedCSharp' } else { 'EditOneXaml' }
                PrepareMilliseconds = [long]$Matches[4] / 10000.0
                MarkupMilliseconds = [long]$Matches[9] / 10000.0
                CscMilliseconds = [long]$Matches[10] / 10000.0
                TemporaryCscMilliseconds = [long]$Matches[11] / 10000.0
                FinalCscMilliseconds = [long]$Matches[12] / 10000.0
                ReusedMarkupPages = [int]$Matches[13]
                ElapsedMilliseconds = [long]$Matches[5] / 10000.0
                WorkerPid = $Matches[6]; Log = $log
                WorkerPrivateBytes = if ($mode -eq 'Reused' -and [long]$Matches[8] -gt 0) { [long]$Matches[8] } else { $null }
            })
        }
    }
    if ($hashes.left -eq $hashes.right -or ($AgainstStock -and ($hashes.Count -ne 4 -or $hashes['stock-left'] -eq $hashes['stock-right'])) -or
        (!$AgainstStock -and $hashes.Count -ne 2)) { throw "Incomplete or stale build results in $log." }
}

function Get-NativePublicationStamp([string]$Directory) {
    $record = Get-ChildItem -LiteralPath $Directory -Filter 'publication_*.xml' -File |
        Where-Object Name -CMatch '^publication_[0-9A-F]{16}\.xml$' |
        Sort-Object Name -Descending | Select-Object -First 1
    if ($null -eq $record) { $record = Get-Item -LiteralPath (Join-Path $Directory 'outputs.xml') }
    [pscustomobject]@{
        ManifestPath = $record.FullName
        Stamp = "$($record.Name)|$($record.Length)|$($record.LastWriteTimeUtc.Ticks)"
    }
}

$environmentNames = @('TEMP','TMP','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH',
    'NUGET_SCRATCH','DOTNET_CLI_HOME','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','DOTNET_GENERATE_ASPNET_CERTIFICATE',
    'DOTNET_CLI_TELEMETRY_OPTOUT','DOTNET_NOLOGO')
$reuseSettings = @('TypedXamlReuseCompilerProcess', 'TypedXamlNativeReuseCompilerProcess',
    'TypedXamlSkipGenerators', 'TypedXamlNativeSkipPeerAssemblies', '_TypedXamlAutomaticWorker', 'BenchContinuous', 'BenchStandalone')
if ($AutomaticCompilerReuse -or $AutomaticSdkCompilerReuse) { $environmentNames += $reuseSettings }
$previous = @{}
foreach ($name in $environmentNames) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
Push-Location $source
try {
    if ($AutomaticCompilerReuse -or $AutomaticSdkCompilerReuse) {
        foreach ($name in $reuseSettings) { [Environment]::SetEnvironmentVariable($name, [NullString]::Value, 'Process') }
    }
    $env:TEMP = $temp
    $env:TMP = $temp
    $env:NUGET_PACKAGES = $packages
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $OutputRoot 'http-cache'
    $env:NUGET_PLUGINS_CACHE_PATH = Join-Path $OutputRoot 'plugin-cache'
    $env:NUGET_SCRATCH = Join-Path $OutputRoot 'nuget-scratch'
    $env:DOTNET_CLI_HOME = Join-Path $OutputRoot 'dotnet-home'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = 'true'
    $env:DOTNET_NOLOGO = 'true'
    Invoke-DotNet 'sdk' @('--version') $null
    $result.Environment.DotNetSdk = (Get-Content -LiteralPath (Join-Path $logs 'sdk.log') -Raw).Trim()
    Invoke-DotNet 'dotnet-info' @('--info') $null
    foreach ($fixture in $fixtures) {
        Invoke-DotNet "restore-$($fixture.Mode)" (@('restore', $fixture.Project, '--configfile', $config, '-v:quiet') + $common) $null
    }

    $normalizedId = $packageId.ToLowerInvariant()
    $normalizedVersion = $packageVersion.ToLowerInvariant()
    $restored = Join-Path $packages "$normalizedId/$normalizedVersion/$normalizedId.$normalizedVersion.nupkg"
    $result.Package.RestoredSHA256 = (Get-FileHash -LiteralPath $restored -Algorithm SHA256).Hash
    if ($result.Package.RestoredSHA256 -cne $packageHash) {
        throw 'The restored build benchmark package differs from the verified archive.'
    }

    if ($CompilerReuse) {
        foreach ($file in 'BuildEdit.csproj','BuildEdit.cs') {
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot "../tests/NativeCompilerReuseBenchmark/$file") -Destination $source
        }
    }
    $generated = 0
    $native = $fixtures[1]
    $intermediate = Join-Path $artifacts "obj/$($native.Name)/release/wxsg"
    $publicationDirectory = Join-Path $intermediate 'native'
    foreach ($count in $viewCounts) {
        foreach ($fixture in $fixtures) {
            for ($index = $generated + 1; $index -le $count; $index++) {
                $name = 'View{0:D4}' -f $index
                Write-View $fixture $index 'baseline'
                @"
namespace BuildBenchmark;

public partial class $name : System.Windows.Controls.UserControl
{
    public $name() => InitializeComponent();
}
"@ | Set-Content -LiteralPath (Join-Path $fixture.Directory "$name.xaml.cs")
            }
        }
        $generated = $count
        $changedView = [int][Math]::Ceiling($count / 2.0)
        if ($CompilerReuse) {
            Measure-CompilerReuse $native $count $changedView
            continue
        }
        for ($iteration = 1; $iteration -le $Repetitions; $iteration++) {
            # Alternate first build to distribute warm OS cache and machine drift.
            $orderedFixtures = if ($iteration % 2 -eq 1) { $fixtures } else { @($fixtures[1], $fixtures[0]) }
            foreach ($fixture in $orderedFixtures) {
                Write-UnrelatedMethod $fixture 1
                Write-View $fixture $changedView 'baseline'
                Invoke-DotNet "$count-$iteration-$($fixture.Mode)-reset" (
                    @('clean', $fixture.Project, '-c', 'Release', '--nologo', '-v:quiet') + $common
                ) $null
                Measure-Build $fixture $count $iteration 'Clean'
                if ($fixture -eq $native) { $cleanPublication = Get-NativePublicationStamp $publicationDirectory }
                Write-View $fixture $changedView 'modified'
                Measure-Build $fixture $count $iteration 'EditOneXaml'
                if ($fixture -eq $native) { $editedPublication = Get-NativePublicationStamp $publicationDirectory }
                Measure-Build $fixture $count $iteration 'NoOp'
            }

            # Read only manifest metadata between timed builds. Verify the outputs after both fixtures finish.
            $noOpPublication = Get-NativePublicationStamp $publicationDirectory
            $publication = Read-WxsgPublication $intermediate
            if ($cleanPublication.Stamp -ceq $editedPublication.Stamp -or
                $editedPublication.Stamp -cne $noOpPublication.Stamp -or
                $publication.ManifestPath -cne $noOpPublication.ManifestPath) {
                throw ("{0} views, repetition {1}: the single edit must publish new outputs and the no-op must retain them." -f $count, $iteration)
            }
            if ($publication.Document.SelectNodes('/NativeOutputs/Page').Count -ne $count -or
                $publication.Document.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]").Count -ne $count) {
                throw "Native publication did not contain $count prepared views and their compiled bindings."
            }
            $changedPath = Join-Path $native.Directory ('View{0:D4}.xaml' -f $changedView)
            $prepared = @($publication.Document.SelectNodes('/NativeOutputs/Page') |
                Where-Object { $_.GetAttribute('OriginalPath') -ieq $changedPath })
            if ($prepared.Count -ne 1 -or (Read-WxsgPublicationXml ([IO.File]::ReadAllBytes(
                        $prepared[0].GetAttribute('Path')))).DocumentElement.GetAttribute('Tag') -cne 'modified') {
                throw "The Native publication did not reflect the edit to $changedPath."
            }
            foreach ($fixture in $orderedFixtures) {
                $assembly = Join-Path $artifacts "bin/$($fixture.Name)/release/$($fixture.Name).dll"
                $beforeEdit = (Get-FileHash -LiteralPath $assembly).Hash
                Write-UnrelatedMethod $fixture 2
                Measure-Build $fixture $count $iteration 'EditUnrelatedCSharp'
                if ((Get-FileHash -LiteralPath $assembly).Hash -ceq $beforeEdit) {
                    throw "Editing the unrelated method did not change $assembly."
                }
            }
            $bodyEditPublication = Get-NativePublicationStamp $publicationDirectory
            $effectivePublication = Read-WxsgPublication $intermediate
            if ($effectivePublication.ManifestPath -cne $bodyEditPublication.ManifestPath) {
                throw 'The latest Native publication after the C# edit could not be verified.'
            }
            $nativePublications.Add([pscustomobject]@{
                Views = $count; Iteration = $iteration
                CleanStamp = $cleanPublication.Stamp; EditStamp = $editedPublication.Stamp
                NoOpRetained = $true
                BodyEditRetainedPublication = $bodyEditPublication.Stamp -ceq $noOpPublication.Stamp
            })
        }
    }
    if ($CheckBindingReports) {
        # Run outside the timed loop. The edit shifts both authored spans on one page.
        $reportArgs = @('build', $native.Project, '-c', 'Release', '--no-restore', '-v:d', '-tl:off',
            '-warnaserror:TX0241', '-p:TypedXamlDirectBindings=true', '-p:TypedXamlDirectBindingsReport=true') + $common
        $page = Join-Path $native.Directory 'View0001.xaml'
        foreach ($step in 'initial','edit','unchanged') {
            if ($step -eq 'edit') {
                [IO.File]::WriteAllText($page, [Environment]::NewLine + [IO.File]::ReadAllText($page))
            }
            Invoke-DotNet "report-$step" $reportArgs $null
            $log = Join-Path $logs "report-$step.log"
            $rows = @(Select-String -LiteralPath $log -Pattern 'message TX0241: \[' | ForEach-Object { $_.Line.Trim() })
            $summaries = @(Select-String -LiteralPath $log -SimpleMatch 'message TX0241: Direct bindings:')
            $expectedCount = $result.BindingsPerView * $generated + $result.ExtraBindingsInFirstView
            if ($summaries.Count -ne $generated -or $rows.Count -ne $expectedCount -or
                ($rows -notmatch '\(\d+,\d+,\d+,\d+\): message TX0241:')) {
                throw "Incomplete binding summaries, decisions or spans in $log"
            }
            if ($step -eq 'unchanged' -and !(Select-String -LiteralPath $log -Quiet -SimpleMatch "WXSG native preparation is unchanged; reused $generated prepared pages.")) {
                throw "Expected cached binding reports in $log"
            }
            if ($step -eq 'initial') {
                $expected = @($rows | ForEach-Object {
                    $_ -replace 'View0001\.xaml\((\d+),(\d+),(\d+),', {
                        $groups = $_.Groups
                        'View0001.xaml({0},{1},{2},' -f (1 + [int]$groups[1].Value), $groups[2].Value, (1 + [int]$groups[3].Value)
                    }
                })
                continue
            }
            if (Compare-Object $expected $rows) { throw "Stale or missing binding spans in $log" }
            if ($step -eq 'edit' -and $generated -gt 1) {
                $canReuse = !$WithPageWarning -or [version]($packageVersion.Split('-')[0]) -ge [version]'3.10.0'
                $didReuse = Select-String -LiteralPath $log -Quiet -SimpleMatch "Typed XAML reused $($generated-1) of $generated prepared pages."
                if ([bool]$didReuse -ne $canReuse) { throw "Unexpected page reuse with binding reports in $log" }
            }
        }
        $result.BindingReportsChecked = $generated
    }
    if ((Get-FileHash -LiteralPath $localArchive -Algorithm SHA256).Hash -cne $packageHash) {
        throw 'The benchmark feed archive changed.'
    }
    if ($CompilerReuse) {
        $result.CompilerReuse = if ($AutomaticSdkCompilerReuse) { 'AutomaticSdk' }
            elseif ($AutomaticCompilerReuse) { 'AutomaticPeerFree' } else { 'Explicit' }
        $result.SharedCSharp = $SharedCSharp.IsPresent
        $result.Edit = if ($EditCSharp) { 'EditUnrelatedCSharp' } else { 'EditOneXaml' }
        $result.TimerScope = "Alternating same-node MSBuild builds. First pair excluded. Shared C# compilation requested: $($SharedCSharp.IsPresent)."
        $comparison = 'Fresh'
        if ($AgainstStock) {
            $comparison = 'Stock'
            $result.TimerScope = "Same-node stock WPF and automatic compiler reuse. Two warmup pairs excluded. Shared C# compilation requested: $($SharedCSharp.IsPresent)."
        }
        $candidateMode = if ($standalone) { 'Fresh' } else { 'Reused' }
        $result.Summary = @(foreach ($count in $viewCounts) {
            foreach ($mode in $comparison,$candidateMode) {
                $rows = @($measurements | Where-Object { $_.Views -eq $count -and $_.Mode -eq $mode })
                if ($rows.Count -ne $Repetitions) { throw "Incomplete $mode timings for $count views." }
                [pscustomobject]@{
                    Views = $count; Mode = $mode
                    PrepareMedianMs = [Math]::Round((Get-WpfBenchmarkMedian $rows.PrepareMilliseconds), 2)
                    MarkupMedianMs = [Math]::Round((Get-WpfBenchmarkMedian $rows.MarkupMilliseconds), 2)
                    CscMedianMs = [Math]::Round((Get-WpfBenchmarkMedian $rows.CscMilliseconds), 2)
                    TemporaryCscMedianMs = [Math]::Round((Get-WpfBenchmarkMedian $rows.TemporaryCscMilliseconds), 2)
                    FinalCscMedianMs = [Math]::Round((Get-WpfBenchmarkMedian $rows.FinalCscMilliseconds), 2)
                    BuildMedianMs = [Math]::Round((Get-WpfBenchmarkMedian $rows.ElapsedMilliseconds), 2)
                }
            }
        })
        $result.Passed = $true
        $result.Summary | Format-Table
        return
    }
    $result.Summary = @(foreach ($count in $viewCounts) {
        foreach ($fixture in $fixtures) {
            $row = [ordered]@{ Views = $count; Mode = $fixture.Mode }
            foreach ($state in 'Clean', 'EditOneXaml', 'NoOp', 'EditUnrelatedCSharp') {
                $samples = @($measurements | Where-Object {
                    $_.Views -eq $count -and $_.Mode -ceq $fixture.Mode -and $_.State -ceq $state
                })
                if ($samples.Count -ne $Repetitions) {
                    throw "Incomplete measurements for $count $($fixture.Mode) $state."
                }
                $row["${state}MedianMilliseconds"] = [Math]::Round((Get-WpfBenchmarkMedian $samples.ElapsedMilliseconds), 2)
            }
            [pscustomobject]$row
        }
    })
    $result.Passed = $true
    $result.Summary | Format-Table
} catch {
    $result.Failure = $_.Exception.Message
    throw
} finally {
    $result | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    if ($measurements.Count -ne 0) {
        $measurements | Export-Csv -LiteralPath (Join-Path $OutputRoot 'measurements.csv')
    }
    Pop-Location
    foreach ($name in $environmentNames) {
        $value = $previous[$name]
        if ($null -eq $value) { $value = [NullString]::Value }
        [Environment]::SetEnvironmentVariable($name, $value, 'Process')
    }
}
