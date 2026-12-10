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
foreach ($path in @($VerificationRoot,$OutputRoot)) {
    if (-not [IO.Path]::IsPathFullyQualified($path)) { throw 'Both roots must be absolute paths.' }
}
$VerificationRoot = (Resolve-Path -LiteralPath $VerificationRoot).Path
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot).TrimEnd('\','/')
if (Test-Path -LiteralPath $OutputRoot) { throw 'Use a fresh OutputRoot.' }
if ($OutputRoot.StartsWith($VerificationRoot.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar,
        [StringComparison]::OrdinalIgnoreCase)) { throw 'OutputRoot must be separate from VerificationRoot.' }
$verified = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if ($verified.Passed -ne $true -or $verified.SmokeResult -cne 'Native package smoke: 12 checks passed.') {
    throw 'VerificationRoot must be a successful Test-Native run.'
}
$version = [string]$verified.PackageVersion
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
$packageId = Get-WxsgVerifiedPackageId $verified
if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid verified package version.' }
$archive = [IO.Path]::GetFullPath([string]$verified.PackagePath)
$packages = [IO.Path]::GetFullPath([string]$verified.IsolatedPackages)
$feed = Join-Path $VerificationRoot 'feed'
$config = Join-Path $VerificationRoot 'Consumer.NuGet.Config'
foreach ($path in @($archive,$packages,$feed,$config)) {
    if (-not $path.StartsWith($VerificationRoot.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar,
            [StringComparison]::OrdinalIgnoreCase) -or -not (Test-Path -LiteralPath $path)) {
        throw 'Archive, package cache and feed must belong to VerificationRoot.'
    }
}
$packageRoot = Join-Path $packages "$packageId/$($version.ToLowerInvariant())"
$cachedArchive = Join-Path $packageRoot "$packageId.$($version.ToLowerInvariant()).nupkg"
$packageHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
if ($packageHash -cne $verified.PackageSHA256 -or -not (Test-Path -LiteralPath $cachedArchive) -or
    (Get-FileHash -LiteralPath $cachedArchive -Algorithm SHA256).Hash -cne $packageHash) {
    throw 'The exact sealed archive and restored package are required.'
}
$dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
$compilerName = 'XamlToCSharpGenerator.Native.WPF.Compiler'
$portable = Join-Path $packageRoot 'buildTransitive/native/net8.0'
$readyToRun = Join-Path $packageRoot 'buildTransitive/native/win-x64/net8.0'
$fixture = Join-Path $repo 'tests/NativePackageSmoke'
$names = @('NativePackageSmoke.csproj','NativeView.xaml','NativeView.xaml.cs','Program.cs',
    'Resources.xaml','SelectedView.xaml','SelectedView.xaml.cs','SmokeModel.cs','ColumnReadProbe.cs', 'DataTriggerReadProbe.cs')

function Snapshot-Files([string[]]$Paths) {
    @($Paths | Sort-Object -Unique | ForEach-Object {
        $file = Get-Item -LiteralPath $_
        [pscustomobject]@{ Path=$file.FullName; SHA256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash
            Length=$file.Length; UtcTicks=$file.LastWriteTimeUtc.Ticks }
    })
}
function Assert-Same($Expected,$Actual,[string]$Message) {
    if (($Expected | ConvertTo-Json -Depth 12 -Compress) -cne ($Actual | ConvertTo-Json -Depth 12 -Compress)) { throw $Message }
}
function Read-PE([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $reader = [Reflection.PortableExecutable.PEReader]::new($stream)
    try {
        $header = $reader.PEHeaders.CorHeader
        [pscustomobject]@{ Path=$Path; Machine=$reader.PEHeaders.CoffHeader.Machine.ToString()
            NativeRva=$(if ($header) { $header.ManagedNativeHeaderDirectory.RelativeVirtualAddress } else { 0 })
            NativeSize=$(if ($header) { $header.ManagedNativeHeaderDirectory.Size } else { 0 }) }
    } finally { $reader.Dispose(); $stream.Dispose() }
}
function Compiler-PayloadFiles([IO.Compression.ZipArchive]$Archive,[string]$Prefix) {
    $files = [Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
    foreach ($entry in $Archive.Entries) {
        $name = $entry.FullName.Replace('\','/')
        if ($name.EndsWith('/') -or -not $name.StartsWith($Prefix,[StringComparison]::Ordinal)) { continue }
        $relative = $name.Substring($Prefix.Length)
        if ($relative.Length -eq 0 -or $relative -match '(^|/)\.{1,2}(/|$)|//' -or -not $files.Add($relative)) {
            throw "Invalid or duplicate compiler payload identity: $name"
        }
    }
    return ,$files
}
function Assert-Closure([string]$Folder) {
    foreach ($name in @("$compilerName.dll","$compilerName.deps.json","$compilerName.runtimeconfig.json",
            'Microsoft.CodeAnalysis.dll','Microsoft.CodeAnalysis.CSharp.dll','System.Reflection.Metadata.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $Folder $name) -PathType Leaf)) { throw "Incomplete compiler runtime closure: $Folder/$name" }
    }
    $deps = Get-Content -LiteralPath (Join-Path $Folder "$compilerName.deps.json") -Raw | ConvertFrom-Json
    $assets = @($deps.targets.PSObject.Properties | ForEach-Object { $_.Value.PSObject.Properties } |
        ForEach-Object { @($_.Value.runtime.PSObject.Properties) + @($_.Value.native.PSObject.Properties) } | Where-Object Name)
    foreach ($asset in $assets) {
        if (-not (Test-Path -LiteralPath (Join-Path $Folder $asset.Name) -PathType Leaf) -and
            -not (Test-Path -LiteralPath (Join-Path $Folder ([IO.Path]::GetFileName($asset.Name))) -PathType Leaf)) {
            throw "Missing declared compiler runtime asset: $Folder/$($asset.Name)"
        }
    }
    [pscustomobject]@{ Folder=$Folder; RuntimeAssets=$assets.Count }
}
function Run-DotNet([string]$Name,[string[]]$Arguments) {
    Write-Host $Name
    $log = Join-Path $OutputRoot ($Name+'.log')
    & $dotnet @Arguments *> $log
    if ($LASTEXITCODE -ne 0) { Get-Content -LiteralPath $log -Tail 25; throw "$Name failed; see $log" }
}
function Logical-Outputs([xml]$Document) {
    @($Document.SelectNodes('/NativeOutputs/Page | /NativeOutputs/Source') | ForEach-Object {
        $entry = $_
        $key = $entry.Name + ':' + $(if ($entry.Name -eq 'Page') { $entry.GetAttribute('TargetPath') } else { [IO.Path]::GetFileName($entry.GetAttribute('Path')) })
        [pscustomobject]@{ Key=$key; SHA256=(Get-FileHash -LiteralPath $entry.GetAttribute('Path') -Algorithm SHA256).Hash
            Attributes=@($entry.Attributes | Where-Object Name -ne 'Path' | Sort-Object Name | ForEach-Object { $_.Name+'='+$_.Value }) }
    } | Sort-Object Key)
}
function Restore-SelectedViewCache([string]$Text,[bool]$Required) {
    if ($Text.Contains('// WXSG-CSHARP-LINE:') -or $Text -cmatch '(?m)^[ \t]*#line[ \t]+\(') {
        throw 'The local-control SelectedView must retain stock line directives without enhanced mappings.'
    }
    $markers = [regex]::Matches($Text,'// WXSG-CSHARP-STAMP:')
    if ($markers.Count -eq 0 -and -not $Required) {
        return [pscustomobject]@{ Text=$Text; Identity=$null }
    }
    $stamps = [regex]::Matches($Text,'(?m)^[ \t]*// WXSG-CSHARP-STAMP:1:(?<identity>[A-F0-9]{64}):(?<original>[A-Za-z0-9+/]*={0,2})(?=\r?$)')
    if ($markers.Count -ne 1 -or $stamps.Count -ne 1) { throw 'Expected exactly one standalone SelectedView comment-cache stamp.' }
    $stamp = $stamps[0]
    $original = [Text.UTF8Encoding]::new($false,$true).GetString([Convert]::FromBase64String($stamp.Groups['original'].Value))
    if ($original -cnotmatch '^[ \t]*$') { throw 'The SelectedView stamp must restore only the SDK header whitespace.' }
    foreach ($line in [regex]::Split($Text.Substring(0,$stamp.Index),'\r\n|\r|\n')) {
        $trimmed = $line.TrimStart([char[]]@([char]0xfeff,[char]32,[char]9))
        if ($trimmed.Length -ne 0 -and -not $trimmed.StartsWith('//') -and -not $trimmed.StartsWith('#')) {
            throw 'The SelectedView comment stamp must precede all C# code.'
        }
    }
    $restored = $Text.Substring(0,$stamp.Index) + $original + $Text.Substring($stamp.Index+$stamp.Length)
    $pattern = '(?m)^[\uFEFF \t]*#(?:pragma[ \t]+checksum|line)\b[^\r\n]*'
    Assert-Same @([regex]::Matches($Text,$pattern) | ForEach-Object Value) @([regex]::Matches($restored,$pattern) | ForEach-Object Value) 'Comment-cache restoration changed stock checksum or line metadata.'
    if ([regex]::Split($Text,'\r\n|\r|\n').Count -ne [regex]::Split($restored,'\r\n|\r|\n').Count) {
        throw 'Comment-cache restoration changed physical C# lines.'
    }
    [pscustomobject]@{ Text=$restored; Identity=$stamp.Groups['identity'].Value }
}
function Build-Phase([string]$Name,[ValidateSet('Auto','ForcedIL','BarePath')][string]$Mode,[bool]$Reuse,[bool]$Runtime) {
    $capture = Join-Path $OutputRoot ($Name+'.capture.txt')
    $captureStock = @($result.Phases | Where-Object Mode -eq $Mode).Count -eq 0
    $stockRoot = Join-Path $OutputRoot ($Name+'.stock')
    $buildProperties = @("-p:WxsgPackageVersion=$version","-p:WxsgPackageId=$packageId","-p:RestorePackagesPath=$packages","-p:RestoreConfigFile=$config",
        "-p:RestoreSources=$feed",'-p:RestoreFallbackFolders=','-p:RestoreAdditionalProjectFallbackFolders=',
        '-p:RestoreAdditionalProjectSources=','-p:NuGetAudit=false','-p:UseSharedCompilation=false','-nr:false','-m:1',
        "-p:CustomAfterMicrosoftCommonTargets=$captureTargets","-p:WxsgR2RCapturePath=$capture")
    if ($captureStock) { $buildProperties += "-p:WxsgR2RStockCaptureRoot=$stockRoot" }
    if ($Mode -eq 'ForcedIL') { $buildProperties += '-p:TypedXamlNativeReadyToRun=false' }
    if ($Mode -eq 'BarePath') {
        # Bypass the SDK CLI forwarder which supplies DOTNET_HOST_PATH; retain the same SDK and artifacts.
        $arguments = @($msbuild,$project,'-t:Build',"-p:ArtifactsPath=$artifacts",'-p:UseArtifactsOutput=true',
            '-p:Configuration=Release','-p:TargetFramework=net10.0-windows','-p:DotNetHostPath=','-verbosity:quiet') + $buildProperties
        $hostBefore = [Environment]::GetEnvironmentVariable('DOTNET_HOST_PATH','Process')
        try { $env:DOTNET_HOST_PATH = $null; Run-DotNet $Name $arguments }
        finally {
            if ($null -eq $hostBefore) { $hostBefore = [NullString]::Value }
            [Environment]::SetEnvironmentVariable('DOTNET_HOST_PATH',$hostBefore,'Process')
        }
    } else {
        $arguments = @('build',$project,'-c','Release','-f','net10.0-windows','--artifacts-path',$artifacts,'--verbosity','quiet') + $buildProperties
        if ($result.Phases.Count) { $arguments += '--no-restore' }
        Run-DotNet $Name $arguments
    }
    $properties = @{}
    foreach ($line in [IO.File]::ReadAllLines($capture)) {
        $parts = $line.Split('=',2)
        if ($parts.Length -ne 2 -or $properties.ContainsKey($parts[0])) { throw 'Invalid task-output capture.' }
        $properties.Add($parts[0],$parts[1])
    }
    $useReadyToRun = $Mode -eq 'Auto'
    foreach ($prefix in @('Prepare','Map')) {
        $expectedCompiler = Join-Path $(if ($useReadyToRun) { $readyToRun } else { $portable }) "$compilerName.dll"
        $expectedHost = if ($Mode -eq 'BarePath') { 'dotnet' } else { $dotnet }
        if ($properties[$prefix+'ReadyToRun'] -ine $useReadyToRun.ToString() -or
            [IO.Path]::GetFullPath($properties[$prefix+'Compiler']) -ine [IO.Path]::GetFullPath($expectedCompiler) -or
            $properties[$prefix+'Host'] -ine $expectedHost) {
            throw "$Name did not use the expected task-resolved compiler/host for $prefix."
        }
    }
    if ($properties['PreparationSkipped'] -ine $Reuse.ToString()) { throw "$Name has the wrong preparation reuse result." }
    if ($Reuse) {
        if ($properties['MapHelperInvoked'] -ine 'false' -or $properties['MappingSkipped'] -ine 'true') { throw "$Name reran the unchanged C# mapping helper." }
    } elseif (-not $result.Phases.Count -or $result.Phases[-1].Mode -cne $Mode) {
        if ($properties['MapHelperInvoked'] -ine 'true' -or [int]$properties['MappedHookups'] -lt 1) {
            throw "$Name did not exercise the C# mapping helper and its event hookup after initial preparation or a host switch."
        }
    }
    $publication = Read-WxsgPublication (Join-Path $artifacts 'obj/NativePackageSmoke/release/wxsg')
    $outputs = @(Logical-Outputs $publication.Document)
    if (@($outputs | Where-Object Key -Like 'Page:*').Count -ne 3 -or $publication.Document.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]").Count -ne 1) {
        throw 'Unexpected package smoke Page/Source membership.'
    }
    $mapped = @(Get-ChildItem -LiteralPath (Join-Path $artifacts 'obj/NativePackageSmoke/release') -Filter '*.g.cs' -File -Recurse |
        Where-Object { $_.Name -in @('NativeView.g.cs') -or $_.Name -like 'view_*.g.cs' } | ForEach-Object FullName)
    if ($mapped.Count -ne 3) { throw 'Expected the three stock WPF generated C# files.' }
    $probeGenerated = @($mapped | Where-Object { [IO.File]::ReadAllText($_).Contains('public partial class Probe ') })
    if ($probeGenerated.Count -ne 1 -or -not [IO.File]::ReadAllText($probeGenerated[0]).Contains('// WXSG-CSHARP-LINE:1:')) {
        throw 'The framework-only Probe event was not mapped.'
    }
    $selectedGenerated = @($mapped | Where-Object { [IO.File]::ReadAllText($_).Contains('public partial class SelectedView ') })
    if ($selectedGenerated.Count -ne 1) { throw 'Expected one SDK-generated local-control SelectedView.' }
    # Strict UTF-8 keeps the BOM as text, so restored-byte comparisons also cover the encoding preamble.
    $selectedText = [Text.UTF8Encoding]::new($false,$true).GetString([IO.File]::ReadAllBytes($selectedGenerated[0]))
    if (-not $selectedText.Contains('internal System.Delegate _CreateDelegate(System.Type delegateType, string handler)') -or
        $selectedText -cnotmatch '(?m)^using Wxsg\.NativePackageSmoke\.Models;') {
        throw 'SelectedView no longer exercises the observed SDK helper and local-control import layout.'
    }
    $selectedRestored = Restore-SelectedViewCache $selectedText $true
    $metadata = @([regex]::Matches($selectedRestored.Text,'(?m)^[\uFEFF \t]*#(?:pragma[ \t]+checksum|line)\b[^\r\n]*') | ForEach-Object Value)
    if (-not @($metadata | Where-Object { $_ -cmatch '#pragma[ \t]+checksum' }).Count -or
        -not @($metadata | Where-Object { $_ -cmatch '#line[ \t]+[0-9]+' }).Count) {
        throw 'SelectedView must retain the SDK checksum and classic line directives.'
    }
    $stockPath = $null
    if ($captureStock) {
        $stockPath = Join-Path $stockRoot ([IO.Path]::GetFileName($selectedGenerated[0]))
        if (-not (Test-Path -LiteralPath $stockPath -PathType Leaf)) { throw 'The pre-mapper SelectedView capture is missing.' }
        $stockText = [Text.UTF8Encoding]::new($false,$true).GetString([IO.File]::ReadAllBytes($stockPath))
        $stockRestored = Restore-SelectedViewCache $stockText $false
        if ($selectedRestored.Text -cne $stockRestored.Text) { throw 'SelectedView comment caching changed SDK-generated bytes after restoration.' }
    }
    $selectedCache = [pscustomobject]@{ GeneratedPath=$selectedGenerated[0]; StampIdentity=$selectedRestored.Identity
        EnhancedMarkers=0; RestoredByteSHA256=(Get-WxsgPublicationHash -Bytes ([Text.UTF8Encoding]::new($false,$true).GetBytes($selectedRestored.Text)))
        StockMetadata=$metadata; StockCapture=$stockPath; StockBytesVerified=$captureStock }
    $phase = [pscustomobject]@{ Name=$Name; Mode=$Mode; Reused=$Reuse; TaskOutputs=$properties; SelectedViewCache=$selectedCache
        InputSignature=$publication.InputSignature; ManifestPath=$publication.ManifestPath
        Outputs=$outputs; OwnedFiles=@(Snapshot-Files $publication.OwnedFiles); MappedFiles=@(Snapshot-Files $mapped); RuntimeChecks=0 }
    if ($result.Phases.Count) {
        $previous = $result.Phases[-1]
        if ($Reuse) {
            Assert-Same $previous.OwnedFiles $phase.OwnedFiles 'A no-change build rewrote publication files or timestamps.'
            Assert-Same $previous.MappedFiles $phase.MappedFiles 'A no-change build rewrote generated C# mappings or timestamps.'
            if ($phase.InputSignature -cne $previous.InputSignature -or $phase.ManifestPath -cne $previous.ManifestPath) { throw 'A no-change build replaced its publication.' }
        } elseif ($phase.InputSignature -ceq $previous.InputSignature) { throw 'A mode/source change incorrectly reused its preparation signature.' }
    }
    $result.Phases += $phase
    if ($Runtime) {
        Run-DotNet ($Name+'-runtime') @((Join-Path $artifacts 'bin/NativePackageSmoke/release/NativePackageSmoke.dll'))
        if ((Get-Content -LiteralPath (Join-Path $OutputRoot ($Name+'-runtime.log')) -Raw).Trim() -cne 'Native package smoke: 12 checks passed.') { throw 'Unexpected package smoke runtime result.' }
        $phase.RuntimeChecks = 12
    }
    return $phase
}

New-Item -ItemType Directory -Path $OutputRoot | Out-Null
$result = [ordered]@{ Passed=$false; VerificationRoot=$VerificationRoot; PackageVersion=$version; PackageSHA256=$packageHash
    PayloadFiles=0; PayloadLayout=$null; Headers=@(); RuntimeClosure=@(); Phases=@(); ProtectedFiles=0; AppBuilt=$false; Failure=$null }
$environmentNames = @('TEMP','TMP','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH','NUGET_SCRATCH',
    'DOTNET_CLI_HOME','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','DOTNET_GENERATE_ASPNET_CERTIFICATE','DOTNET_CLI_TELEMETRY_OPTOUT','MSBUILDDISABLENODEREUSE')
$previousEnvironment = @{}
foreach ($name in $environmentNames) { $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable($name,'Process') }
Push-Location $repo
try {
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        # Compare archive identities, not installed directories: recursive culture copies must fail.
        $portableFiles = Compiler-PayloadFiles $zip 'buildTransitive/native/net8.0/'
        $r2rFiles = Compiler-PayloadFiles $zip 'buildTransitive/native/win-x64/net8.0/'
        $result.PayloadLayout = [pscustomobject]@{ ExpectedFiles=46; PortableFiles=$portableFiles.Count
            ReadyToRunFiles=$r2rFiles.Count; MatchingFileSet=$portableFiles.SetEquals($r2rFiles) }
        if ($portableFiles.Count -ne 46 -or $r2rFiles.Count -ne 46 -or -not $result.PayloadLayout.MatchingFileSet) {
            throw "Compiler payload layout differs: portable $($portableFiles.Count), R2R $($r2rFiles.Count); expected exactly 46 identical relative file identities. Reject missing, extra or recursively copied culture files."
        }
        foreach ($entry in $zip.Entries | Where-Object { $_.Name.Length -ne 0 -and $_.FullName -notin @('[Content_Types].xml','_rels/.rels') -and $_.FullName -notlike 'package/*' }) {
            $installed = Join-Path $packageRoot $entry.FullName
            $stream = $entry.Open()
            try { $expectedHash = Get-WxsgPublicationHash -Stream $stream } finally { $stream.Dispose() }
            if (-not (Test-Path -LiteralPath $installed -PathType Leaf) -or (Get-FileHash -LiteralPath $installed -Algorithm SHA256).Hash -cne $expectedHash) { throw "Installed package entry differs: $($entry.FullName)" }
            $result.PayloadFiles++
        }
    } finally { $zip.Dispose() }
    $il = Read-PE (Join-Path $portable "$compilerName.dll")
    $r2r = Read-PE (Join-Path $readyToRun "$compilerName.dll")
    if ($il.NativeRva -ne 0 -or $il.NativeSize -ne 0 -or $r2r.NativeRva -le 0 -or $r2r.NativeSize -le 0 -or $r2r.Machine -ne 'Amd64') {
        throw 'Expected portable IL and genuine Windows x64 ReadyToRun compiler payloads.'
    }
    $hostPE = Read-PE $dotnet
    if ($hostPE.Machine -ne 'Amd64') { throw 'This gate requires an actual Windows x64 dotnet host.' }
    $result.Headers = @($il,$r2r,$hostPE)
    $result.RuntimeClosure = @((Assert-Closure $portable),(Assert-Closure $readyToRun))
    $protectedPaths = @($archive,$cachedArchive,$config,(Join-Path $VerificationRoot 'result.json'),$PSCommandPath,
        (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')) + @($names | ForEach-Object { Join-Path $fixture $_ }) +
        @(Get-ChildItem -LiteralPath $packageRoot -File -Recurse | ForEach-Object FullName)
    $protected = @(Snapshot-Files $protectedPaths)
    $env:TEMP = Join-Path $OutputRoot 'tmp'; $env:TMP = $env:TEMP
    $env:NUGET_PACKAGES = $packages
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $OutputRoot 'http-cache'
    $env:NUGET_PLUGINS_CACHE_PATH = Join-Path $OutputRoot 'plugin-cache'
    $env:NUGET_SCRATCH = Join-Path $OutputRoot 'scratch'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:DOTNET_CLI_HOME = Join-Path $OutputRoot 'cli-home'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:MSBUILDDISABLENODEREUSE = '1'
    $source = Join-Path $OutputRoot 'source'; $artifacts = Join-Path $OutputRoot 'artifacts'
    New-Item -ItemType Directory -Path $source,$env:TEMP,$env:DOTNET_CLI_HOME | Out-Null
    foreach ($name in $names) { Copy-Item -LiteralPath (Join-Path $fixture $name) -Destination (Join-Path $source $name) }
    $project = Join-Path $source 'NativePackageSmoke.csproj'
    # Framework-only event page follows the supported diagnostic fixture; it is never instantiated.
    $projectXml = Read-WxsgPublicationXml ([IO.File]::ReadAllBytes($project))
    $projectXml.SelectSingleNode('/Project/PropertyGroup/RootNamespace').InnerText = 'NativeReadyToRunProbe'
    $probePage = $projectXml.CreateElement('Page')
    $probePage.SetAttribute('Include','Probe.xaml')
    $probePage.SetAttribute('TypedXamlCompile','true')
    [void]$projectXml.SelectSingleNode('/Project/ItemGroup[Page]').AppendChild($probePage)
    [IO.File]::WriteAllText($project,$projectXml.OuterXml,[Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText((Join-Path $source 'Probe.xaml'),@'
<UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             x:Class="NativeReadyToRunProbe.Probe">
  <Button x:Name="Action" Click="OnProbeAction" />
</UserControl>
'@,[Text.UTF8Encoding]::new($false))
    # The SDK's existing default Compile glob includes this code-behind.
    [IO.File]::WriteAllText((Join-Path $source 'Probe.xaml.cs'),@'
using System.Windows;
using System.Windows.Controls;

namespace NativeReadyToRunProbe;

public partial class Probe : UserControl
{
    public Probe() => InitializeComponent();
    private void OnProbeAction(object sender, RoutedEventArgs args)
        => throw new System.InvalidOperationException("Unexpected probe Click.");
}
'@,[Text.UTF8Encoding]::new($false))
    $view = Join-Path $source 'SelectedView.xaml'
    $selectedSource = [IO.File]::ReadAllText($view)
    if ([regex]::Matches($selectedSource,'  </StackPanel>').Count -ne 1 -or
        -not $selectedSource.Contains('<MappedText x:Name="Caption"')) { throw 'The copied local-control fixture changed.' }
    [IO.File]::WriteAllText($view,$selectedSource.Replace('  </StackPanel>',@'
    <Button x:Name="ProbeMapAction" Click="OnProbeAction" />
  </StackPanel>
'@),[Text.UTF8Encoding]::new($false))
    $selectedCodePath = Join-Path $source 'SelectedView.xaml.cs'
    $selectedCode = [IO.File]::ReadAllText($selectedCodePath)
    $constructor = '    public SelectedView() => InitializeComponent();'
    if ([regex]::Matches($selectedCode,[regex]::Escape($constructor)).Count -ne 1) { throw 'The copied SelectedView constructor changed.' }
    [IO.File]::WriteAllText($selectedCodePath,$selectedCode.Replace($constructor,@'
    public SelectedView() => InitializeComponent();
    private void OnProbeAction(object sender, System.Windows.RoutedEventArgs args)
        => throw new System.InvalidOperationException("Unexpected copied SelectedView Click.");
'@),[Text.UTF8Encoding]::new($false))
    $sdkLines = @(& $dotnet --version)
    if ($LASTEXITCODE -ne 0 -or $sdkLines.Count -eq 0) { throw 'Cannot resolve the repository SDK.' }
    $sdk = $sdkLines[-1].Trim()
    if ($sdk -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid selected SDK version.' }
    $msbuild = Join-Path (Split-Path $dotnet) "sdk/$sdk/MSBuild.dll"
    if (-not (Test-Path -LiteralPath $msbuild)) { throw 'Selected SDK MSBuild.dll was not found beside the host.' }
    $captureTargets = Join-Path $OutputRoot 'Capture.targets'
    [IO.File]::WriteAllText($captureTargets,@'
<Project>
  <Target Name="CaptureWxsgReadyToRunStockCSharp" BeforeTargets="_WxsgMapNativeCSharp"
          Condition="'$(MSBuildProjectName)' == 'NativePackageSmoke' and '$(WxsgR2RStockCaptureRoot)' != ''">
    <Copy SourceFiles="@(_GeneratedCodeFiles)" DestinationFolder="$(WxsgR2RStockCaptureRoot)" />
  </Target>
  <Target Name="CaptureWxsgReadyToRun" AfterTargets="Build" Condition="'$(MSBuildProjectName)' == 'NativePackageSmoke'">
    <ItemGroup>
      <_R2RCapture Include="PrepareReadyToRun=$(_WxsgNativeUsedReadyToRun)" />
      <_R2RCapture Include="PrepareCompiler=$(_WxsgNativeResolvedCompilerAssembly)" />
      <_R2RCapture Include="PrepareHost=$(_WxsgNativeResolvedDotNetHost)" />
      <_R2RCapture Include="MapReadyToRun=$(_WxsgNativeCSharpUsedReadyToRun)" />
      <_R2RCapture Include="MapCompiler=$(_WxsgNativeCSharpResolvedCompilerAssembly)" />
      <_R2RCapture Include="MapHost=$(_WxsgNativeCSharpResolvedDotNetHost)" />
      <_R2RCapture Include="PreparationSkipped=$(_WxsgNativePreparationSkipped)" />
      <_R2RCapture Include="MappingSkipped=$(_WxsgCSharpLineMappingSkipped)" />
      <_R2RCapture Include="MapHelperInvoked=$(_WxsgCSharpLineHelperInvoked)" />
      <_R2RCapture Include="MappedHookups=$(_WxsgCSharpLineMappedHookups)" />
    </ItemGroup>
    <WriteLinesToFile File="$(WxsgR2RCapturePath)" Lines="@(_R2RCapture)" Overwrite="true" />
  </Target>
</Project>
'@,[Text.UTF8Encoding]::new($false))
    $original = [IO.File]::ReadAllText($view)
    if ([regex]::Matches($original,'Count > 0').Count -ne 1) { throw 'The copied expression anchor changed.' }
    $auto = Build-Phase 'auto-initial' Auto $false $true
    $null = Build-Phase 'auto-repeat' Auto $true $false
    [IO.File]::WriteAllText($view,$original.Replace('Count > 0','Count >= 1'),[Text.UTF8Encoding]::new($false))
    $edited = Build-Phase 'auto-edited' Auto $false $false
    $originalFactory = @($auto.Outputs | Where-Object { $_.Key -like 'Source:*' -and $_.Attributes -cnotcontains 'Kind=BindingSupport' })[0].SHA256
    if (@($edited.Outputs | Where-Object { $_.Key -like 'Source:*' -and $_.Attributes -cnotcontains 'Kind=BindingSupport' })[0].SHA256 -ceq $originalFactory) { throw 'The equivalent expression edit did not change its factory.' }
    $ilEdited = Build-Phase 'il-edited' ForcedIL $false $true
    Assert-Same $edited.Outputs $ilEdited.Outputs 'IL and R2R changed prepared bytes, metadata or source maps for the edited expression.'
    $null = Build-Phase 'il-repeat' ForcedIL $true $false
    [IO.File]::WriteAllText($view,$original,[Text.UTF8Encoding]::new($false))
    $ilRestored = Build-Phase 'il-restored' BarePath $false $false
    Assert-Same $auto.Outputs $ilRestored.Outputs 'Restored expression did not recover original prepared bytes and source maps.'
    $autoRestored = Build-Phase 'auto-restored' Auto $false $true
    Assert-Same $auto.Outputs $autoRestored.Outputs 'Returning to Auto changed prepared bytes, metadata or source maps.'
    $null = Build-Phase 'auto-restored-repeat' Auto $true $false
    $toolNames = @(Get-ChildItem -LiteralPath $portable,$readyToRun,(Join-Path $packageRoot 'buildTransitive/tasks/net8.0') -Filter '*.dll' -File | ForEach-Object Name | Sort-Object -Unique)
    if (@(Get-ChildItem -LiteralPath (Join-Path $artifacts 'bin') -File -Recurse | Where-Object { $_.Name -in $toolNames }).Count) { throw 'Compiler/task package payload leaked into consumer output.' }
    Assert-Same $protected @(Snapshot-Files $protectedPaths) 'A sealed package, installed tool or maintained fixture changed.'
    $result.ProtectedFiles = $protected.Count
    $result.Passed = $true
} catch {
    $result.Failure = $_.Exception.Message
    throw
} finally {
    $result | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    Pop-Location
    foreach ($name in $environmentNames) {
        $value = $previousEnvironment[$name]
        if ($null -eq $value) { $value = [NullString]::Value }
        [Environment]::SetEnvironmentVariable($name,$value,'Process')
    }
}
Get-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
