#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputRoot,
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$')][string]$PackageVersion,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$ConsumerSdk,
    [string]$LibraryPackage,
    [string]$LegacyLibraryPackage,
    [string]$ConsumerDotNetRoot
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'The WPF migration smoke requires Windows.' }
if ($LegacyLibraryPackage -and !$LibraryPackage) { throw 'LegacyLibraryPackage requires LibraryPackage.' }
if (![IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh, absolute OutputRoot.'
}
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$dotnet = 'dotnet'
$consumerDotNet = $null
if ($PSBoundParameters.ContainsKey('ConsumerDotNetRoot')) {
    if (!$ConsumerSdk -or ![IO.Path]::IsPathFullyQualified($ConsumerDotNetRoot)) {
        throw 'ConsumerDotNetRoot requires an absolute .NET installation directory and an explicit ConsumerSdk.'
    }
    $ConsumerDotNetRoot = [IO.Path]::GetFullPath($ConsumerDotNetRoot)
    $consumerDotNet = Join-Path $ConsumerDotNetRoot 'dotnet.exe'
    if (!(Test-Path -LiteralPath $consumerDotNet -PathType Leaf)) {
        throw "ConsumerDotNetRoot does not contain dotnet.exe: $ConsumerDotNetRoot"
    }
}
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (!$PackageVersion) {
    [xml]$releaseProperties = Get-Content -LiteralPath (Join-Path $repo 'Directory.Build.props') -Raw
    $PackageVersion = [string]$releaseProperties.Project.PropertyGroup.WxsgReleaseVersion
    if ($PackageVersion -cnotmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid Typed XAML release version.' }
}
$toolProject = Join-Path $repo 'src/TypedXaml.Wpf.Tool/TypedXaml.Wpf.Tool.csproj'
$fixture = Join-Path $repo 'tests/WpfMigrationSmoke'
$workspace = Join-Path $OutputRoot 'stock solution'
$feed = Join-Path $OutputRoot 'feed'
$installedTools = Join-Path $OutputRoot 'tools'
$scratch = Join-Path $OutputRoot 'tool scratch'
$config = Join-Path $OutputRoot 'Tool.NuGet.Config'
New-Item -ItemType Directory -Path $workspace,$feed,$installedTools,$scratch | Out-Null

function Run-DotNet([string]$Step, [string[]]$Arguments, [int]$ExpectedExit = 0) {
    Write-Host $Step
    $log = Join-Path $OutputRoot "$Step.log"
    & $dotnet @Arguments *> $log
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne $ExpectedExit) {
        Get-Content -LiteralPath $log -Tail 35 | Write-Host
        throw "$Step returned $exitCode instead of $ExpectedExit. See $log."
    }
    return (Get-Content -LiteralPath $log -Raw)
}

function Read-SourceSnapshot {
    @(Get-ChildItem -LiteralPath $workspace -Recurse -File | Sort-Object FullName | ForEach-Object {
        [pscustomobject]@{ Path = $_.FullName; SHA256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
            Modified = $_.LastWriteTimeUtc.Ticks }
    }) | ConvertTo-Json -Depth 3 -Compress
}

function Assert-Findings([string]$Report, [int]$Projects) {
    $expected = @(
        'Editor\.xaml\(10,20\).*Convertible . Name:',
        'Editor\.xaml\(11,20\).*Broken . Nmae:',
        'Editor\.xaml\(12,18\).*Valid . Name:',
        'Editor\.xaml\(13,20\).*Unverified . Tag:',
        'Editor\.xaml\(14,18\).*Unverified . ReadOnlyName:.*runtime source type',
        'Templates\.xaml\(5,20\).*Valid . Title:'
    )
    foreach ($finding in $expected) {
        if ([regex]::Matches($Report, '(?m)' + $finding).Count -ne $Projects) {
            Write-Host $Report
            throw "The migration report did not contain $Projects authored finding(s) matching $finding."
        }
    }
    $checkedCount = $Projects * 2
    if ($Report -notmatch "Valid: $checkedCount  Broken: $Projects  Convertible: $Projects  Unverified: $checkedCount") {
        Write-Host $Report
        throw 'The summary counts did not match the stock binding fixtures.'
    }
    if (Get-ChildItem -LiteralPath $scratch -Force | Select-Object -First 1) {
        throw 'The tool left outputs in its scratch directory.'
    }
}

function Test-SourceGenSwitch([string]$LibraryVersion) {
    $folder = New-Item -ItemType Directory -Path (Join-Path $workspace 'Switch')
    $project = Join-Path $folder.FullName 'Switch.csproj'
    $page = Join-Path $folder.FullName 'Editor.xaml'
    $original = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <!-- Preserve this SourceGen project comment -->
    <TypedXamlBackend>SourceGen</TypedXamlBackend>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="TypedXaml.Wpf" Version="LIBRARY_VERSION" PrivateAssets="all" />
  </ItemGroup>
</Project>
'@
    $original = $original.Replace('LIBRARY_VERSION', $LibraryVersion).Replace("`r`n", "`n").Replace("`n", "`r`n")
    $view = @'
<UserControl x:Class="Example.Editor"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <TextBlock Text="Ready" />
</UserControl>
'@
    $encoding = [Text.UTF8Encoding]::new($true)
    [IO.File]::WriteAllText($project, $original, $encoding)
    [IO.File]::WriteAllText($page, $view)
    $arguments = @('typed-xaml','migrate',$project,'--sourcegen','--scratch',$scratch)
    $before = Read-SourceSnapshot
    $preview = Run-DotNet 'preview-sourcegen-switch' $arguments
    if ($preview -notmatch 'TypedXamlBackend.*SourceGen.*Native' -or (Read-SourceSnapshot) -cne $before) {
        throw "SourceGen preview was inaccurate or changed the project. $preview"
    }

    foreach ($case in @(
        @{ Name = 'child'; Xaml = $view.Replace('<TextBlock ', '<TextBlock x:TypeArguments="Label" '); Reason = 'x:TypeArguments' }
        @{ Name = 'classless'; Xaml = '<ResourceDictionary />'; Reason = 'class-backed' }
        @{ Name = 'inference'; Setting = '<TypedXamlInferClassFromPath>true</TypedXamlInferClassFromPath>'; Reason = 'TypedXamlInferClassFromPath' }
        @{ Name = 'merge'; Setting = '<TypedXamlAutoMergeClasslessResources>true</TypedXamlAutoMergeClasslessResources>'; Reason = 'TypedXamlAutoMergeClasslessResources' }
        @{ Name = 'release'; Setting = '<TypedXamlAutoMergeClasslessResources Condition="''$(Configuration)'' == ''Release''">true</TypedXamlAutoMergeClasslessResources>'; Reason = 'TypedXamlAutoMergeClasslessResources' }
        @{ Name = 'duplicate'; Setting = '<TypedXamlBackend>SourceGen</TypedXamlBackend>'; Reason = 'one unconditional' }
        @{ Name = 'conditional'; Xml = $original.Replace('<PropertyGroup>', '<PropertyGroup Condition="true">'); Reason = 'one unconditional' }
        @{ Name = 'native-release'; Xml = $original.Replace('</ItemGroup>', '<Page Remove="Editor.xaml" Condition="''$(Configuration)'' == ''Release'' and ''$(TypedXamlBackend)'' == ''Native''" /></ItemGroup>'); Reason = 'same XAML inputs' }
        @{ Name = 'empty'; Xml = $original.Replace('</ItemGroup>', '<Page Remove="Editor.xaml" /></ItemGroup>'); Reason = 'Automatic switching' }
        @{ Name = 'missing'; Xml = $original.Replace('</ItemGroup>', '<Page Include="Missing.xaml" /></ItemGroup>'); Reason = 'Missing.xaml' }
    )) {
        $content = $case.Xml ?? $original.Replace('</PropertyGroup>', [string]$case.Setting + '</PropertyGroup>')
        [IO.File]::WriteAllText($project, $content, $encoding)
        [IO.File]::WriteAllText($page, ($case.Xaml ?? $view))
        $before = Read-SourceSnapshot
        if ($case.Name -eq 'native-release') {
            $null = Run-DotNet 'reject-native-release-preview' $arguments 1
        }
        $message = Run-DotNet "reject-sourcegen-$($case.Name)" ($arguments + '--apply') 1
        if ($message -notmatch $case.Reason -or (Read-SourceSnapshot) -cne $before) {
            throw "Unsafe switch for $($case.Name). $message"
        }
    }
    [IO.File]::WriteAllText($project, $original, $encoding)
    $broken = Join-Path $folder.FullName 'Broken.cs'
    [IO.File]::WriteAllText($broken, '#error Native verification must fail')
    $hash = (Get-FileHash -LiteralPath $project).Hash
    $failure = Run-DotNet 'rollback-sourcegen-switch' ($arguments + '--apply') 1
    if ($failure -notmatch 'Native verification must fail' -or (Get-FileHash -LiteralPath $project).Hash -cne $hash) {
        throw "Failed Native build did not restore the original project. $failure"
    }
    Remove-Item -LiteralPath $broken
    $result = Run-DotNet 'apply-sourcegen-switch' ($arguments + '--apply')
    $expected = $original.Replace('>SourceGen<', '>Native<')
    $bytes = [IO.File]::ReadAllBytes($project)
    if ($result -notmatch 'Switched to Native' -or [IO.File]::ReadAllText($project) -cne $expected -or
        ($bytes[0..2] -join ',') -cne '239,187,191' -or [IO.File]::ReadAllText($page) -cne $view -or
        (Get-ChildItem -LiteralPath $folder.FullName -Force -Filter '.typed-xaml-*')) {
        throw "Backend switch changed more than the literal SourceGen value. $result"
    }
}

function Test-NativeMigrationOwners([string]$LibraryVersion) {
    $nativeOwner = Join-Path $workspace 'MigrationOwners/Native'
    $stockOwner = Join-Path $workspace 'MigrationOwners/Stock'
    New-Item -ItemType Directory -Path $nativeOwner,$stockOwner | Out-Null
    $nativeProject = Join-Path $nativeOwner 'NativeOwner.csproj'
    $sharedPage = Join-Path $nativeOwner 'Shared.xaml'
    @'
<UserControl x:Class="MigrationOwners.Shared"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
             xmlns:tx="urn:typed-xaml" xmlns:local="clr-namespace:MigrationOwners"
             mc:Ignorable="tx" tx:Scope.DataType="local:Model">
  <TextBlock Text="{Binding Name, Mode=OneWay}" />
</UserControl>
'@ | Set-Content -LiteralPath $sharedPage
    @'
using System.ComponentModel;
using System.Windows.Controls;

namespace MigrationOwners;

public partial class Shared : UserControl { }

public sealed class Model : INotifyPropertyChanged
{
    public string Name => "Shared";
    public event PropertyChangedEventHandler PropertyChanged { add { } remove { } }
}
'@ | Set-Content -LiteralPath (Join-Path $nativeOwner 'Shared.xaml.cs')
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net8.0-windows</TargetFramework><UseWPF>true</UseWPF></PropertyGroup>
  <ItemGroup>
    <Page Include="../Native/Shared.xaml" Link="StockLink.xaml" />
    <Compile Include="../Native/Shared.xaml.cs" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath (Join-Path $stockOwner 'StockOwner.csproj')
    $nativeXml = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net8.0-windows</TargetFramework><UseWPF>true</UseWPF></PropertyGroup>
  <ItemGroup><PackageReference Include="TypedXaml.Wpf" Version="$LibraryVersion" /></ItemGroup>
  OWNER_ITEM
</Project>
"@
    $mixedReference = '<ItemGroup><ProjectReference Include="../Stock/StockOwner.csproj" ReferenceOutputAssembly="false" /></ItemGroup>'
    [IO.File]::WriteAllText($nativeProject, $nativeXml.Replace('OWNER_ITEM', $mixedReference))
    $beforeMixed = Read-SourceSnapshot
    $mixed = Run-DotNet 'migrate-native-mixed-owners' @('typed-xaml','migrate',$nativeProject,'--apply','--scratch',$scratch)
    if ($mixed -notmatch 'NativeOwner\.csproj.*1 XAML file' -or $mixed -notmatch 'StockOwner\.csproj.*1 XAML file' -or
        $mixed -notmatch 'Convertible . Name:' -or $mixed -notmatch 'Skipping Shared\.xaml because it is not compiled by Native' -or
        $mixed -notmatch 'Converted 0 binding\(s\)' -or (Read-SourceSnapshot) -cne $beforeMixed) {
        throw "Mixed stock and Native ownership did not protect the shared authored page. $mixed"
    }

    $optOut = '<ItemGroup><Page Update="Shared.xaml" TypedXamlCompile="false" /></ItemGroup>'
    [IO.File]::WriteAllText($nativeProject, $nativeXml.Replace('OWNER_ITEM', $optOut))
    $beforeOnlyOptOut = Read-SourceSnapshot
    $onlyOptOut = Run-DotNet 'migrate-native-only-opted-out' @('typed-xaml','migrate',$nativeProject,'--apply','--scratch',$scratch)
    if ($onlyOptOut -notmatch 'Convertible . Name:' -or $onlyOptOut -notmatch 'Skipping Shared\.xaml because it is not compiled by Native' -or
        $onlyOptOut -notmatch 'Converted 0 binding\(s\)' -or (Read-SourceSnapshot) -cne $beforeOnlyOptOut) {
        throw "An active Native project with no eligible pages modified its stock XAML. $onlyOptOut"
    }

    @'
<Project>
  <Target Name="OmitNativeOwnershipReceipt" AfterTargets="_TypedXamlRecordMigrationOwnership">
    <Delete Files="$(_TypedXamlMigrationScanFile).native" />
  </Target>
</Project>
'@ | Set-Content -LiteralPath (Join-Path $nativeOwner 'Directory.Build.targets')
    $noOwnership = Run-DotNet 'analyze-native-without-ownership' @('typed-xaml','analyze',$nativeProject,'--scratch',$scratch)
    if ($noOwnership -notmatch '1 XAML file\(s\)' -or $noOwnership -notmatch 'Convertible . Name:') {
        throw "Read-only analysis should report ordinary bindings without an ownership receipt. $noOwnership"
    }
}

$environment = @{
    DOTNET_CLI_HOME = (Join-Path $OutputRoot 'cli-home')
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = 'true'
    DOTNET_NOLOGO = 'true'
    MSBUILDDISABLENODEREUSE = '1'
    NUGET_PACKAGES = (Join-Path $OutputRoot 'packages')
    NUGET_HTTP_CACHE_PATH = (Join-Path $OutputRoot 'http-cache')
    NUGET_PLUGINS_CACHE_PATH = (Join-Path $OutputRoot 'plugin-cache')
    NUGET_SCRATCH = (Join-Path $OutputRoot 'nuget-scratch')
    TEMP = (Join-Path $OutputRoot 'tmp')
    TMP = (Join-Path $OutputRoot 'tmp')
    PATH = "$installedTools$([IO.Path]::PathSeparator)$env:PATH"
}
$previous = @{}
Push-Location $repo
try {
    New-Item -ItemType Directory -Path $environment.DOTNET_CLI_HOME,$environment.TEMP | Out-Null
    foreach ($name in $environment.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $environment[$name], 'Process')
    }

    $null = Run-DotNet 'pack-tool' @('pack', $toolProject, '-c', 'Release', '--artifacts-path', (Join-Path $OutputRoot 'tool-build'),
        '-o', $feed, '--disable-build-servers', '-m:1', '-nr:false', '-p:UseSharedCompilation=false',
        '-p:NuGetAudit=false', "-p:Version=$PackageVersion", "-p:PackageVersion=$PackageVersion")
    $archive = Join-Path $feed "TypedXaml.Wpf.Tool.$PackageVersion.nupkg"
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
    $toolPackage = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $required = @('TypedXaml.Wpf.Tool.nuspec', 'LICENSE', 'notices/XamlToCSharpGenerator/LICENSE',
            'notices/dotnet-wpf-LICENSE.txt')
        foreach ($dependency in @('System.Text.Json', 'System.Text.Encodings.Web', 'Microsoft.Bcl.AsyncInterfaces')) {
            $required += "notices/$dependency/LICENSE.TXT", "notices/$dependency/THIRD-PARTY-NOTICES.TXT"
        }
        foreach ($name in $required) {
            if ($null -eq $toolPackage.GetEntry($name)) { throw "The CLI package is missing $name." }
        }
        $reader = [IO.StreamReader]::new($toolPackage.GetEntry('TypedXaml.Wpf.Tool.nuspec').Open())
        try { [xml]$manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $metadata = $manifest.package.metadata
        if ($metadata.id -cne 'TypedXaml.Wpf.Tool' -or $metadata.version -cne $PackageVersion -or
            $metadata.license.InnerText -cne 'MIT' -or $metadata.packageTypes.packageType.name -cne 'DotnetTool') {
            throw 'The CLI archive did not have the expected ID, version, license, and tool package type.'
        }
    } finally { $toolPackage.Dispose() }
    $escapedFeed = [Security.SecurityElement]::Escape($feed)
    "<configuration><packageSources><clear/><add key='local' value='$escapedFeed'/></packageSources></configuration>" |
        Set-Content -LiteralPath $config
    $null = Run-DotNet 'install-tool' @('tool','install','TypedXaml.Wpf.Tool','--version',$PackageVersion,
        '--tool-path',$installedTools,'--configfile',$config)

    $primary = Join-Path $workspace 'Primary'
    $companion = Join-Path $workspace 'Companion'
    $plain = Join-Path $workspace 'Plain'
    New-Item -ItemType Directory -Path $primary,$companion,$plain | Out-Null
    foreach ($copy in $primary,$companion) {
        Get-ChildItem -LiteralPath $fixture -File | Copy-Item -Destination $copy
    }
    $primaryProject = Join-Path $primary 'WpfMigrationSmoke.csproj'
    $companionProject = Join-Path $companion 'Companion.csproj'
    Move-Item -LiteralPath (Join-Path $companion 'WpfMigrationSmoke.csproj') -Destination $companionProject
    $plainProject = Join-Path $plain 'Plain.csproj'
    '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>' |
        Set-Content -LiteralPath $plainProject
    $solution = Join-Path $workspace 'Migration.sln'
    $null = Run-DotNet 'create-solution' @('new','sln','--format','sln','--name','Migration','--output',$workspace)
    $null = Run-DotNet 'add-projects' @('sln',$solution,'add',$primaryProject,$companionProject,$plainProject)
    $caseOwner = New-Item -ItemType Directory -Path (Join-Path $workspace 'CaseOwner')
    $caseProject = Join-Path $caseOwner.FullName 'CaseOwner.csproj'
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFrameworks>net8.0-windows;net8.0-windows8.0</TargetFrameworks>
    <UseWPF>true</UseWPF>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../Primary/WpfMigrationSmoke.csproj" ReferenceOutputAssembly="false" />
    <PackageReference Include="CommunityToolkit.Mvvm" Version="8.4.2" />
    <Compile Include="../Primary/Editor.xaml.cs" />
    <Page Include="../Primary/Editor.xaml" Link="Editor.xaml" Condition="'$(TargetFramework)' == 'net8.0-windows'" />
    <Page Include="../PRIMARY/Editor.xaml" Link="Editor.xaml" Condition="'$(TargetFramework)' != 'net8.0-windows'" />
    <Page Include="../Primary/Templates.xaml" Link="Templates.xaml" />
    <Page Remove="InventoryUse.xaml" Condition="'$(TargetFramework)' != 'net8.0-windows'" />
  </ItemGroup>
  <Target Name="OmitResourceInventoryRequest" BeforeTargets="GenerateMSBuildEditorConfigFileCore"
          Condition="'$(TypedXamlMigrationSmokeSuppressResourceInventory)' == 'true'">
    <ItemGroup><CompilerVisibleProperty Remove="TypedXamlAnalyzeResources" /></ItemGroup>
  </Target>
</Project>
'@ | Set-Content -LiteralPath $caseProject
    $custom = Join-Path $workspace 'Custom'
    New-Item -ItemType Directory -Path $custom | Out-Null
    $customProject = Join-Path $custom 'Custom.csproj'
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFrameworks>net8.0-windows;net8.0-windows10.0.19041.0</TargetFrameworks>
    <UseWPF>true</UseWPF>
    <CustomAfterMicrosoftCommonTargets Condition="'$([char]36)(TargetFramework)' == 'net8.0-windows10.0.19041.0'">$([char]36)(MSBuildProjectDirectory)/User.targets</CustomAfterMicrosoftCommonTargets>
  </PropertyGroup>
</Project>
"@ | Set-Content -LiteralPath $customProject
    '<Project />' | Set-Content -LiteralPath (Join-Path $custom 'User.targets')
    $conflictSolution = Join-Path $workspace 'Conflict.sln'
    $null = Run-DotNet 'create-conflict-solution' @('new','sln','--format','sln','--name','Conflict','--output',$workspace)
    $null = Run-DotNet 'add-conflict-projects' @('sln',$conflictSolution,'add',$primaryProject,$customProject)
    # This project includes the same physical XAML file and is unchecked in Solution Configuration.
    $hidden = Join-Path $workspace 'Hidden'
    New-Item -ItemType Directory -Path $hidden | Out-Null
    $hiddenProject = Join-Path $hidden 'Hidden.vbproj'
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
  </PropertyGroup>
  <ItemGroup>
    <Page Include="../Primary/Editor.xaml" Link="Editor.xaml" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath $hiddenProject
    $sharedSolution = Join-Path $workspace 'Shared.sln'
    $null = Run-DotNet 'create-shared-solution' @('new','sln','--format','sln','--name','Shared','--output',$workspace)
    $null = Run-DotNet 'add-shared-projects' @('sln',$sharedSolution,'add',$primaryProject,$hiddenProject)
    $sharedSource = [IO.File]::ReadAllText($sharedSolution)
    $hiddenMatch = [regex]::Match($sharedSource, '(?im)^Project\("[^"]+"\) = "Hidden", "[^"]+", "(?<id>\{[A-F0-9-]+\})"')
    if (!$hiddenMatch.Success) { throw 'The shared solution has no Hidden project ID.' }
    $buildLine = '(?im)^[ \t]*' + [regex]::Escape($hiddenMatch.Groups['id'].Value) + '\.[^\r\n]*\.Build\.0[^\r\n]*\r?\n'
    if (![regex]::IsMatch($sharedSource,$buildLine)) { throw 'The shared solution has no Hidden build configuration.' }
    [IO.File]::WriteAllText($sharedSolution,[regex]::Replace($sharedSource,$buildLine,''))
    if ($ConsumerSdk) {
        @{ sdk = @{ version = $ConsumerSdk; rollForward = 'disable' } } | ConvertTo-Json |
            Set-Content -LiteralPath (Join-Path $workspace 'global.json')
    }
    @'
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <SolidColorBrush x:Key="AcrossFrameworks" Color="Gold" />
  <SolidColorBrush x:Key="InventoryCandidate" Color="Coral" />
</ResourceDictionary>
'@ | Set-Content -LiteralPath (Join-Path $primary 'Inventory.xaml')
    @'
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
  <Style TargetType="TextBlock">
    <Setter Property="Foreground" Value="{DynamicResource AcrossFrameworks}" />
  </Style>
</ResourceDictionary>
'@ | Set-Content -LiteralPath (Join-Path $caseOwner.FullName 'InventoryUse.xaml')
    @'
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:local="clr-namespace:WpfMigrationSmoke">
  <Style TargetType="TextBlock">
    <Setter Property="Foreground" Value="{DynamicResource ResourceKey={x:Static local:InventoryKeys.Runtime}}" />
  </Style>
</ResourceDictionary>
'@ | Set-Content -LiteralPath (Join-Path $companion 'InventoryUnresolved.xaml')
    'namespace WpfMigrationSmoke; public static class InventoryKeys { public static string Runtime => "InventoryCandidate"; }' |
        Set-Content -LiteralPath (Join-Path $companion 'InventoryKeys.cs')

    # Exercise the CLI before restore. Only one evaluated framework uses SourceGen.
    $legacy = New-Item -ItemType Directory -Path (Join-Path $workspace 'SourceGen')
    $sourceGenProject = Join-Path $legacy.FullName 'Legacy.csproj'
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFrameworks>net8.0-windows;net8.0-windows8.0</TargetFrameworks>
    <UseWPF>true</UseWPF>
    <TypedXamlBackend>Native</TypedXamlBackend>
    <TypedXamlBackend Condition="'$(TargetFramework)' == 'net8.0-windows'">SourceGen</TypedXamlBackend>
    <TypedXamlInferClassFromPath>true</TypedXamlInferClassFromPath>
    <TypedXamlAutoMergeClasslessResources>true</TypedXamlAutoMergeClasslessResources>
    <TypedXamlDefaultCompile>false</TypedXamlDefaultCompile>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="TypedXaml.Wpf" Version="0.7.0" />
    <ProjectReference Include="../Primary/WpfMigrationSmoke.csproj" />
    <Page Update="Generic.xaml" TypedXamlCompile="true" />
  </ItemGroup>
  <Target Name="NoBuild" BeforeTargets="Build;Restore">
    <Error Text="SourceGen inspection must only evaluate this project." />
  </Target>
</Project>
'@ | Set-Content -LiteralPath $sourceGenProject
    @'
<Window x:Class="Legacy.Window" x:TypeArguments="TextBlock" xmlns:g="http://schemas.microsoft.com/winfx/2006/xaml">
  <StackPanel>
    <local:Panel g:TypeArguments="Label" />
    <local:Panel xmlns:g="urn:other" g:TypeArguments="Label" />
  </StackPanel>
</Window>
'@ | Set-Content -LiteralPath (Join-Path $legacy.FullName 'Generic.xaml')
    '<ResourceDictionary />' | Set-Content -LiteralPath (Join-Path $legacy.FullName 'Colors.xaml')
    '<Window x:Class="Legacy.Stock"><local:Panel x:TypeArguments="Label" /></Window>' |
        Set-Content -LiteralPath (Join-Path $legacy.FullName 'Stock.xaml')

    $primaryXaml = Join-Path $primary 'Editor.xaml'
    $companionXaml = Join-Path $companion 'Editor.xaml'
    # Exercise UTF-8 BOM preservation in addition to the original BOM-free fixture.
    [IO.File]::WriteAllText($companionXaml, [IO.File]::ReadAllText($companionXaml), [Text.UTF8Encoding]::new($true))
    $before = Read-SourceSnapshot

    if ($consumerDotNet) {
        foreach ($name in 'DOTNET_ROOT', 'DOTNET_ROOT_ARM64', 'DOTNET_ROOT_X64', 'DOTNET_ROOT_X86', 'DOTNET_ROOT(x86)') {
            $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
            [Environment]::SetEnvironmentVariable($name, $ConsumerDotNetRoot, 'Process')
        }
        $previous.DOTNET_HOST_PATH = $env:DOTNET_HOST_PATH
        $env:DOTNET_HOST_PATH = $consumerDotNet
        $env:PATH = @($installedTools, $ConsumerDotNetRoot, $previous.PATH) -join [IO.Path]::PathSeparator
        $resolvedHost = Get-Command dotnet -CommandType Application | Select-Object -First 1
        if ([IO.Path]::GetFullPath($resolvedHost.Source) -ine $consumerDotNet) {
            throw "The consumer PATH did not resolve the requested .NET host: $consumerDotNet"
        }
        $dotnet = $consumerDotNet
    }

    Push-Location $workspace
    try {
        $sdk = (Run-DotNet 'consumer-sdk' @('--version')).Trim()
        if ($ConsumerSdk -and $sdk -cne $ConsumerSdk) {
            throw "Expected consumer SDK $ConsumerSdk, found $sdk."
        }
        $dependencies = Run-DotNet 'analyze-sourcegen' @('typed-xaml','analyze',$sourceGenProject,'--sourcegen')
        if ($dependencies -notmatch 'Legacy\.csproj \[net8\.0-windows\].*TypedXamlBackend=SourceGen' -or
            $dependencies -notmatch 'TypedXamlInferClassFromPath.*x:Class' -or
            $dependencies -notmatch 'TypedXamlAutoMergeClasslessResources' -or
            $dependencies -notmatch 'Colors\.xaml\(1,\d+\).*automatic merging' -or
            $dependencies -notmatch 'Generic\.xaml\(3,\d+\).*x:TypeArguments.*subclass' -or
            [regex]::Matches($dependencies,'x:TypeArguments').Count -ne 1 -or
            $dependencies -match 'Stock\.xaml|WpfMigrationSmoke\.csproj|net8\.0-windows8\.0') {
            throw "The SourceGen review missed a dependency or flagged stock markup. $dependencies"
        }
        $stockReport = Run-DotNet 'analyze-sourcegen-stock' @('typed-xaml','analyze',$solution,'--sourcegen')
        if ($stockReport -notmatch 'No C# WPF projects selecting SourceGen') { throw $stockReport }
        $null = Run-DotNet 'reject-apply-sourcegen' @('typed-xaml','analyze',$sourceGenProject,'--sourcegen','--apply') 2
        $null = Run-DotNet 'reject-sourcegen-solution' @('typed-xaml','migrate',$solution,'--sourcegen','--apply') 2
        $null = Run-DotNet 'reject-sourcegen-multitarget' @('typed-xaml','migrate',$sourceGenProject,'--sourcegen','--apply') 1
        $null = Run-DotNet 'reject-mixed-sourcegen' @('typed-xaml','analyze',$sourceGenProject,'--resources','--sourcegen') 2
        if ((Read-SourceSnapshot) -cne $before) { throw 'The SourceGen report changed the solution.' }
        $invalidProject = Join-Path $legacy.FullName 'Invalid.csproj'
        try {
            (Get-Content -LiteralPath $sourceGenProject -Raw).Replace('<TypedXamlDefaultCompile>false', '<TypedXamlDefaultCompile>auto') |
                Set-Content -LiteralPath $invalidProject
            $errorText = Run-DotNet 'reject-sourcegen-auto' @('typed-xaml','analyze',$invalidProject,'--sourcegen') 1
            if ($errorText -notmatch 'TypedXamlDefaultCompile') { throw "Expected a SourceGen selection error. $errorText" }
        } finally { Remove-Item -LiteralPath $invalidProject -ErrorAction SilentlyContinue }
        $report = Run-DotNet 'analyze-project' @('typed-xaml','analyze',$primaryProject,'--scratch',$scratch)
        Assert-Findings $report 1
        $report = Run-DotNet 'analyze-solution' @('typed-xaml','analyze',$solution,'--scratch',$scratch)
        Assert-Findings $report 2
        if ($report -match 'Resource inventory:') { throw 'Resource inventory must be opt-in.' }
        $inventoryReport = Run-DotNet 'analyze-resources-multitarget' @('typed-xaml','analyze',$caseProject,'--resources','--scratch',$scratch)
        if ($inventoryReport -notmatch 'Resource inventory: 2 declaration\(s\), 1 referenced key\(s\)\.' -or
            [regex]::Matches($inventoryReport, '(?m)Inventory\.xaml\(4,\d+\) "InventoryCandidate"').Count -ne 1 -or
            $inventoryReport -match '"AcrossFrameworks"|Resource candidates withheld') {
            throw "The inventory lost a declaration, authoring location, or reference from another project or target framework. $inventoryReport"
        }
        $unresolvedInventory = Run-DotNet 'analyze-resources-unresolved' @('typed-xaml','analyze',$solution,'--resources','--scratch',$scratch)
        if ($unresolvedInventory -notmatch 'Resource candidates withheld' -or $unresolvedInventory -match '"InventoryCandidate"') {
            throw "A runtime resource key must suppress inventory candidates across the scanned projects. $unresolvedInventory"
        }
        $previousInventorySetting = $env:TypedXamlMigrationSmokeSuppressResourceInventory
        try {
            $env:TypedXamlMigrationSmokeSuppressResourceInventory = 'true'
            $missingInventory = Run-DotNet 'analyze-resources-missing-coverage' @('typed-xaml','analyze',$caseProject,'--resources','--scratch',$scratch) 1
            if ($missingInventory -notmatch 'No Typed XAML resource inventory for .*CaseOwner\.csproj' -or
                $missingInventory -match 'Resource inventory:|"InventoryCandidate"') {
                throw "The tool treated missing analyzer coverage as an empty inventory. $missingInventory"
            }
        } finally {
            $env:TypedXamlMigrationSmokeSuppressResourceInventory = $previousInventorySetting
        }
        $null = Run-DotNet 'reject-migrate-resources' @('typed-xaml','migrate',$caseProject,'--resources','--scratch',$scratch) 2
        if ((Read-SourceSnapshot) -cne $before -or (Get-ChildItem -LiteralPath $scratch -Force | Select-Object -First 1)) {
            throw 'The resource report changed authored source or left temporary outputs.'
        }
        # Keep the stock inventory fixtures out of the migration and ejection cases below.
        foreach ($inventoryFile in @(
            (Join-Path $primary 'Inventory.xaml'),
            (Join-Path $caseOwner.FullName 'InventoryUse.xaml'),
            (Join-Path $companion 'InventoryUnresolved.xaml'),
            (Join-Path $companion 'InventoryKeys.cs')
        )) {
            Remove-Item -LiteralPath $inventoryFile
        }
        $before = Read-SourceSnapshot
        $caseReport = Run-DotNet 'analyze-multitarget-linked-path-case' @('typed-xaml','analyze',$caseProject,'--scratch',$scratch)
        Assert-Findings $caseReport 2
        if ($caseReport -notmatch '(?i)Editor\.xaml\(10,20\) \[net8\.0-windows, net8\.0-windows8\.0\] Convertible') {
            throw 'The multi-target project did not group both spellings of its linked binding.'
        }
        $null = Run-DotNet 'reject-no-wpf-project' @('typed-xaml','analyze',$plainProject,'--scratch',$scratch) 1
        foreach ($inputCase in @(
            @{ Name = 'reject-custom-project-hook'; Path = $customProject }
            @{ Name = 'reject-custom-solution-hook'; Path = $conflictSolution }
        )) {
            $conflict = Run-DotNet $inputCase.Name @('typed-xaml','analyze',$inputCase.Path,'--scratch',$scratch) 1
            if ($conflict -notmatch 'CustomAfterMicrosoftCommonTargets' -or $conflict -notmatch 'Custom\.csproj' -or
                $conflict -match 'Valid:\s+\d+') {
                throw "The tool did not report the framework-specific import conflict. $conflict"
            }
        }
        $skippedShared = Run-DotNet 'skip-unscanned-shared-page' @('typed-xaml','migrate',$sharedSolution,'--apply','--scratch',$scratch)
        if ($skippedShared -notmatch 'Skipping .*Editor\.xaml because an evaluated WPF project or framework that includes it was not scanned' -or
            $skippedShared -notmatch 'Converted 0 binding\(s\) in 0 XAML file\(s\)') {
            throw $skippedShared
        }
        $preview = Run-DotNet 'migrate-preview' @('typed-xaml','migrate',$solution,'--scratch',$scratch)
        if ($preview -notmatch 'Would convert 2 binding\(s\) in 2 XAML file\(s\)' -or
            $preview -notmatch 'tx:Scope\.DataType="local:EditorModel"' -or
            $preview -notmatch '\{Binding Name, Mode=OneWay\} . \{tx:Bind Name, Mode=OneWay\}') {
            throw $preview
        }

        $locked = [IO.File]::Open($primaryXaml, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        try {
            $failed = Run-DotNet 'migrate-rollback' @('typed-xaml','migrate',$solution,'--apply','--scratch',$scratch) 1
            if ($failed -notmatch 'Could not write migrated XAML .*Primary[\\/]Editor\.xaml' -or $failed -match 'Converted \d+' -or
                $failed -match 'retained backups') { throw $failed }
        } finally { $locked.Dispose() }
    } finally { Pop-Location }

    if ((Read-SourceSnapshot) -cne $before -or (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -cne $hash) {
        throw 'The tool changed a fixture file, created local build outputs, or changed its packed tool.'
    }
    if (Get-ChildItem -LiteralPath $scratch -Force | Select-Object -First 1) {
        throw 'The failed analysis left outputs in its scratch directory.'
    }

    $editorSnapshots = @{}
    foreach ($file in $primaryXaml,$companionXaml) {
        $editorSnapshots[$file] = [IO.File]::ReadAllText($file)
    }
    $otherSourcesBefore = @(Get-ChildItem -LiteralPath $workspace -Recurse -File |
        Where-Object FullName -NotIn $editorSnapshots.Keys | Get-FileHash | Sort-Object Path)
    Push-Location $workspace
    try {
        $applied = Run-DotNet 'migrate-apply' @('typed-xaml','migrate',$solution,'--scratch',$scratch,'--apply')
        if ($applied -notmatch 'Converted 2 binding\(s\) in 2 XAML file\(s\)') { throw $applied }
    } finally { Pop-Location }

    foreach ($file in $primaryXaml,$companionXaml) {
        $updated = [IO.File]::ReadAllText($file)
        [xml]$view = $updated
        if ($view.DocumentElement.GetAttribute('Scope.DataType', 'urn:typed-xaml') -cne 'local:EditorModel' -or
            $view.DocumentElement.GetNamespaceOfPrefix('tx') -cne 'urn:typed-xaml' -or
            $updated -cnotmatch '\{tx:Bind (?:Path=)?Name, Mode=OneWay\}') { throw "Incorrect migration of $file." }
        $restored = $updated.Replace(' xmlns:tx="urn:typed-xaml"', '').Replace(" xmlns:tx='urn:typed-xaml'", '')
        $restored = $restored.Replace(' tx:Scope.DataType="local:EditorModel"', '').Replace(" tx:Scope.DataType='local:EditorModel'", '')
        $restored = $restored -creplace '\{tx:Bind (?:Path=)?Name, Mode=OneWay\}', '{Binding Name, Mode=OneWay}'
        if ($restored -cne $editorSnapshots[$file]) { throw "The migration made unrelated changes to $file." }
    }
    $bom = [Text.UTF8Encoding]::new($true).GetPreamble()
    $companionBytes = [IO.File]::ReadAllBytes($companionXaml)
    if (($companionBytes[0..2] -join ',') -cne ($bom -join ',')) { throw 'Migration changed the UTF-8 BOM.' }
    $otherSourcesAfter = @(Get-ChildItem -LiteralPath $workspace -Recurse -File |
        Where-Object FullName -NotIn $editorSnapshots.Keys | Get-FileHash | Sort-Object Path)
    if (Compare-Object $otherSourcesBefore $otherSourcesAfter -Property Path,Hash) {
        throw 'Migration changed unrelated files or left temporary files in the solution.'
    }
    if (Get-ChildItem -LiteralPath $scratch -Force | Select-Object -First 1) {
        throw 'The migration left outputs in its scratch directory.'
    }

    $runtimeChecked = $false
    $nativeAnalysisChecked = $false
    $renamePreviewChecked = $false
    $nativeMigrationChecked = $false
    $ejectionChecked = $false
    $libraryHash = $null
    $legacyLibraryHash = $null
    if ($LibraryPackage) {
        $library = Get-Item -LiteralPath $LibraryPackage
        if ($library.Name -notmatch '^TypedXaml\.Wpf\.(?<version>\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)\.nupkg$') {
            throw 'Use a local TypedXaml.Wpf package archive for the migrated app.'
        }
        $libraryVersion = $Matches.version
        $libraryFeed = Join-Path $OutputRoot 'verified-library'
        $null = New-Item -ItemType Directory -Path $libraryFeed
        Copy-Item -LiteralPath $library.FullName -Destination $libraryFeed
        $libraryHash = (Get-FileHash -LiteralPath $library.FullName).Hash
        if ((Get-FileHash -LiteralPath (Join-Path $libraryFeed $library.Name)).Hash -cne $libraryHash) {
            throw 'The local library feed does not contain the verified archive.'
        }
        if ($LegacyLibraryPackage) {
            $legacyLibrary = Get-Item -LiteralPath $LegacyLibraryPackage
            if ($legacyLibrary.Name -cnotmatch '^TypedXaml\.Wpf\.(?<version>[^/\\]+)\.nupkg$' -or $Matches.version -eq $libraryVersion) {
                throw 'Use a different local TypedXaml.Wpf package archive that predates migration edit proof.'
            }
            $legacyVersion = $Matches.version
            $legacyLibraryHash = (Get-FileHash -LiteralPath $legacyLibrary.FullName).Hash
            Copy-Item -LiteralPath $legacyLibrary.FullName -Destination $libraryFeed
            if ((Get-FileHash -LiteralPath (Join-Path $libraryFeed $legacyLibrary.Name)).Hash -cne $legacyLibraryHash) {
                throw 'The local library feed does not contain the verified legacy archive.'
            }
        }
        $escapedLibraryFeed = [Security.SecurityElement]::Escape($libraryFeed)
        $runtimeConfig = Join-Path $OutputRoot 'Runtime.NuGet.Config'
        @"
<configuration>
  <packageSources>
    <clear />
    <add key="verified" value="$escapedLibraryFeed" />
    <add key="nuget" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="verified"><package pattern="TypedXaml.Wpf" /></packageSource>
    <packageSource key="nuget"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath $runtimeConfig
        Copy-Item -LiteralPath $runtimeConfig -Destination (Join-Path $workspace 'NuGet.Config')
        $runtimeProjectText = [IO.File]::ReadAllText($primaryProject)
        $runtimeProjectText = $runtimeProjectText.Replace('<UseWPF>true</UseWPF>', @'
<UseWPF>true</UseWPF><OutputType>Exe</OutputType>
    <EnableDefaultCompileItems Condition="'$(Configuration)' == 'Release'">false</EnableDefaultCompileItems>
'@)
        $runtimeProjectText = $runtimeProjectText.Replace('</ItemGroup>', "<PackageReference Include='TypedXaml.Wpf' Version='$libraryVersion' PrivateAssets='all' /></ItemGroup>")
        $explicitCompileItems = @'
  <ItemGroup Condition="'$(EnableDefaultCompileItems)' == 'false'">
    <Compile Include="Editor.xaml.cs;Program.cs" />
  </ItemGroup>
  <ItemGroup>
    <Page Update="OptedOut.xaml" TypedXamlCompile="false" />
  </ItemGroup>
</Project>
'@
        [IO.File]::WriteAllText($primaryProject, $runtimeProjectText.Replace('</Project>', $explicitCompileItems))
        $optedOut = Join-Path $primary 'OptedOut.xaml'
        @'
<UserControl x:Class="WpfMigrationSmoke.OptedOut"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
             xmlns:tx="urn:typed-xaml"
             xmlns:local="clr-namespace:WpfMigrationSmoke"
             mc:Ignorable="tx" tx:Scope.DataType="local:EditorModel" Tag="Café">
    <TextBlock Text="{Binding Name, Mode=OneWay}" />
</UserControl>
'@ | Set-Content -LiteralPath $optedOut
        # The analysis fixture deliberately includes a stock TwoWay binding to a read-only property.
        # Make this binding legal before instantiating the migrated view; the earlier assertion
        # verifies the migration left the authored binding untouched.
        $runtimeXaml = [IO.File]::ReadAllText($primaryXaml).Replace('{Binding ReadOnlyName}', '{Binding ReadOnlyName, Mode=OneWay}')
        $runtimeXaml = $runtimeXaml.Replace('<TextBlock Text="{tx:Bind Name, Mode=OneWay}"', '<TextBlock x:Name="NameDisplay" Text="{tx:Bind Name, Mode=OneWay}"')
        $runtimeXaml = $runtimeXaml.Replace('<TextBox Text="{Binding Name, Mode=TwoWay}"', '<TextBox x:Name="EditableName" Text="{Binding Name, Mode=TwoWay}"')
        $runtimeXaml = $runtimeXaml.Replace('mc:Ignorable="d"', 'mc:Ignorable="d" mc:ProcessContent="d:StackPanel"')
        $extraControls = @(
            '        <TextBlock x:Name="RemainingStock" Text="{Binding Name, Mode=OneWay}" />',
            '        <TextBlock x:Name="RenamePreviewMarker" Text="{tx:Bind Path=ReadOnlyName, Mode=OneWay}" />',
            '        <TextBlock x:Name="RenamePreviewNested" Text="{tx:Bind Owner.ReadOnlyName, Mode=OneWay}" />',
            '        <TextBlock x:Name="RenamePreviewExpression" Text=''{= Owner.ReadOnlyName + "ReadOnlyName"}'' />',
            '        <TextBlock x:Name="VisibilityMarker" Visibility="{tx:Visible IsBusy, Hidden=True}" />',
            '        <TextBlock x:Name="ExpressionMarker" Text=''{= Name + " checkout"}'' d:Text="Preview &amp; checkout" />',
            '        <d:TextBlock x:Name="DesignOnlyPreview" Text="Designer layout guide" />',
            '        <StackPanel xmlns:preview="http://schemas.microsoft.com/expression/blend/2008" mc:Ignorable="preview" mc:ProcessContent="preview:Border">',
            '            <preview:StackPanel><TextBlock x:Name="ScopedDesignerChild" Text="Scoped preview" /></preview:StackPanel>',
            '            <preview:Border><TextBlock x:Name="PromotedDesignerChild" Text="Must not leak" /></preview:Border>',
            '        </StackPanel>',
            '        <TextBlock x:Name="DirectNamesMarker" Text=''{= DefaultEditor.Text + "|" + OneWayEditor.Text}'' />',
            '        <TextBox x:Name="DefaultEditor" Text="{tx:Bind Name, UpdateSourceTrigger=Explicit}" />',
            '        <TextBox x:Name="OneWayEditor" Text="{tx:Bind Name, Mode=OneWay}" />',
            '        <TextBlock x:Name="NamedMirror" Text="{tx:Bind Text, ElementName=DefaultEditor, Mode=OneWay}" />',
            '        <TextBlock x:Name="SelfMarker" Text="{tx:Bind Name, RelativeSource={RelativeSource Self}, Mode=OneWay}" />',
            '        <TextBlock x:Name="FallbackMarker" Text="{tx:Bind Name, Mode=OneWay, FallbackValue=Unavailable}" />',
            '        <StackPanel x:Name="PolymorphicScope" x:DataType="local:BaseEditorModel">',
            '            <TextBlock x:Name="BaseDisplay" Text="{tx:Bind Display, Mode=OneWay}" />',
            '            <TextBlock x:Name="StockDisplay" Text="{Binding Display, Mode=OneWay}" />',
            '        </StackPanel>'
        ) -join [Environment]::NewLine
        [IO.File]::WriteAllText($primaryXaml, $runtimeXaml.Replace('    </StackPanel>',
            $extraControls + [Environment]::NewLine + '    </StackPanel>'))
        $modelSource = Join-Path $primary 'Editor.xaml.cs'
        $modelText = [IO.File]::ReadAllText($modelSource).Replace(
            '    public string ReadOnlyName => Name;', '    [ObservableProperty] private bool isBusy;' + [Environment]::NewLine +
            '    public EditorModel Owner => this;' + [Environment]::NewLine + '    public string ReadOnlyName => Name;')
        $polymorphicModel = @"
public partial class OptedOut : UserControl { }

public class BaseEditorModel : ObservableObject
{
    public string Display => "Base label";
}

public sealed class HiddenEditorModel : BaseEditorModel
{
    public new string Display => "Derived label";
}
"@
        [IO.File]::WriteAllText($modelSource, $modelText + [Environment]::NewLine + $polymorphicModel)
        @"
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using WpfMigrationSmoke;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var editor = new Editor();
        var stock = new OptedOut();
        stock.InitializeComponent();
        if (!Equals(stock.Tag, "Caf\u00e9"))
            throw new InvalidOperationException("The stock WPF view lost its authored text.");
        if (editor.FindName("DesignOnlyPreview") is not null ||
            editor.FindName("ScopedDesignerChild") is not null ||
            editor.FindName("PromotedDesignerChild") is not null)
            throw new InvalidOperationException("The designer-only control leaked into the runtime view.");
        var first = (TextBlock)((StackPanel)editor.Content).Children[0];
        var remaining = (TextBlock)editor.FindName("RemainingStock");
        var editable = (TextBox)editor.FindName("EditableName");
        var visible = (TextBlock)editor.FindName("VisibilityMarker");
        var expression = (TextBlock)editor.FindName("ExpressionMarker");
        var defaultEditor = (TextBox)editor.FindName("DefaultEditor");
        var oneWayEditor = (TextBox)editor.FindName("OneWayEditor");
        var fallback = (TextBlock)editor.FindName("FallbackMarker");
        var namedMirror = (TextBlock)editor.FindName("NamedMirror");
        var directNames = (TextBlock)editor.FindName("DirectNamesMarker");
        var selfMarker = (TextBlock)editor.FindName("SelfMarker");
        var polymorphicScope = (StackPanel)editor.FindName("PolymorphicScope");
        var baseDisplay = (TextBlock)editor.FindName("BaseDisplay");
        polymorphicScope.DataContext = new HiddenEditorModel();
        var model = (EditorModel)editor.DataContext;
        var defaultBinding = defaultEditor.GetBindingExpression(TextBox.TextProperty);
        var legacyBinding = oneWayEditor.GetBindingExpression(TextBox.TextProperty);
        var migratedBinding = remaining.GetBindingExpression(TextBlock.TextProperty);
        var editableBinding = editable.GetBindingExpression(TextBox.TextProperty);
        var expectedPath = args is ["--remaining-typed"] ? "(0)" : "Name";
        if (migratedBinding?.ParentBinding.Mode != BindingMode.OneWay ||
            migratedBinding.ParentBinding.Path.Path != expectedPath)
            throw new InvalidOperationException("Batch migration did not preserve the expected one-way binding behavior.");
        if (editableBinding?.ParentBinding.Mode != BindingMode.TwoWay ||
            editableBinding.ParentBinding.UpdateSourceTrigger != UpdateSourceTrigger.Default ||
            editableBinding.ParentBinding.Path.Path != expectedPath)
            throw new InvalidOperationException("Batch migration changed the editable binding path, mode or trigger.");
        if (defaultBinding?.ParentBinding.Mode != BindingMode.Default ||
            defaultBinding.ParentBinding.UpdateSourceTrigger != UpdateSourceTrigger.Explicit ||
            legacyBinding?.ParentBinding.Mode != BindingMode.OneWay)
            throw new InvalidOperationException("Native and stock modes did not retain their declared behavior.");

        Verify("Equipment", Visibility.Hidden);
        model.Name = "Camera";
        model.IsBusy = true;
        Verify("Camera", Visibility.Visible);
        editable.SetCurrentValue(TextBox.TextProperty, "Lens");
        FlushBindings();
        if (model.Name != "Camera" || remaining.Text != "Camera")
            throw new InvalidOperationException("The editable binding wrote to the source before focus loss.");
        editable.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
        Verify("Lens", Visibility.Visible);

        defaultEditor.SetCurrentValue(TextBox.TextProperty, "Projector");
        FlushBindings();
        if (model.Name != "Lens") throw new InvalidOperationException("The explicit editor wrote before UpdateSource.");
        if (namedMirror.Text != "Projector") throw new InvalidOperationException("ElementName did not follow the uncommitted text.");
        if (directNames.Text != "Projector|Lens")
            throw new InvalidOperationException("The named-control expression did not follow the first editor independently.");
        defaultBinding.UpdateSource();
        Verify("Projector", Visibility.Visible);

        oneWayEditor.SetCurrentValue(TextBox.TextProperty, "Ignored");
        remaining.SetCurrentValue(TextBlock.TextProperty, "Ignored");
        FlushBindings();
        if (model.Name != "Projector") throw new InvalidOperationException("The OneWay editor wrote to the source.");
        if (directNames.Text != "Projector|Ignored")
            throw new InvalidOperationException("The named-control expression did not follow the second editor independently.");
        model.Name = "Tripod";
        model.IsBusy = false;
        Verify("Tripod", Visibility.Hidden);

        editor.DataContext = null;
        FlushBindings();
        if (fallback.Text != "Unavailable") throw new InvalidOperationException("The binding fallback did not survive ejection.");
        if (baseDisplay.Text != "Base label") throw new InvalidOperationException("The stock export changed which CLR property is read.");
        var stockDisplay = (TextBlock)editor.FindName("StockDisplay");
        if (stockDisplay.Text != "Derived label") throw new InvalidOperationException("Migration changed which CLR property the stock binding reads.");
        Console.WriteLine("WPF binding, visibility, and expression updated through MVVM Toolkit.");
        return 0;

        void Verify(string expected, Visibility visibility)
        {
            FlushBindings();
            if (model.Name != expected || editable.Text != expected || first.Text != expected || remaining.Text != expected ||
                expression.Text != expected + " checkout" || visible.Visibility != visibility ||
                defaultEditor.Text != expected || oneWayEditor.Text != expected || fallback.Text != expected ||
                namedMirror.Text != expected || selfMarker.Text != "SelfMarker" ||
                directNames.Text != expected + "|" + expected)
                throw new InvalidOperationException($"Expected {expected} / {expected} checkout / {visibility}; got {first.Text} / {expression.Text} / {visible.Visibility}.");
        }

        void FlushBindings() => editor.Dispatcher.Invoke(static () => { }, DispatcherPriority.DataBind);
    }
}
"@ | Set-Content -LiteralPath (Join-Path $primary 'Program.cs')
        Push-Location $workspace
        try {
            $runtimeArtifacts = Join-Path $OutputRoot 'migrated-build'
            $null = Run-DotNet 'build-migrated' @('build',$primaryProject,'-c','Release','--artifacts-path',$runtimeArtifacts,
                '--disable-build-servers','-m:1','-nr:false','-p:UseSharedCompilation=false',"-p:RestoreConfigFile=$runtimeConfig")
            $runtimeDll = Join-Path $runtimeArtifacts 'bin/WpfMigrationSmoke/release/WpfMigrationSmoke.dll'
            $runtime = Run-DotNet 'run-migrated' @($runtimeDll)
            if ($runtime -notmatch 'WPF binding, visibility, and expression updated through MVVM Toolkit') { throw $runtime }
            $beforeEjection = Read-SourceSnapshot
            $nativeReport = Run-DotNet 'analyze-migrated-native' @('typed-xaml','analyze',$primaryProject,'--scratch',$scratch)
            foreach ($name in 'RemainingStock','EditableName') {
                $site = Select-String -LiteralPath $primaryXaml -SimpleMatch ('x:Name="' + $name + '"')
                $finding = '(?m)^' + [regex]::Escape($primaryXaml) + '\(' + $site.LineNumber + ',\d+\).*Convertible . Name:'
                if ($nativeReport -notmatch $finding) { throw "Missing convertible site $name. $nativeReport" }
            }
            if ($nativeReport -notmatch '3 XAML file\(s\)' -or
                $nativeReport -notmatch 'OptedOut\.xaml\(8,\d+\).*Convertible . Name:' -or
                [regex]::Matches($nativeReport, '(?m)^.+ Convertible . Name:').Count -ne 3 -or
                (Read-SourceSnapshot) -cne $beforeEjection) {
                throw "Analysis of a partially migrated Native project did not report its authored stock binding. $nativeReport"
            }
            $nativeAnalysisChecked = $true

            # Only the property tokens are references. Exclude the stock binding and the string literal.
            $renameSites = @(Select-String -LiteralPath $primaryXaml -SimpleMatch 'x:Name="RenamePreview')
            $renameArguments = @('typed-xaml','analyze',$primaryProject,'--rename-preview',
                'WpfMigrationSmoke.EditorModel.ReadOnlyName','DisplayName','--scratch',$scratch)
            $renamePreview = Run-DotNet 'rename-preview-native' $renameArguments
            $renameEdits = @($renamePreview -split '\r?\n' | Where-Object { $_ -cmatch '\(\d+,\d+\) \[[^\]]+\] .+ -> .+$' })
            if ($renameSites.Count -ne 3 -or $renameEdits.Count -ne 3 -or
                $renamePreview -cnotmatch 'XAML rename preview: 3 candidate edit\(s\)\.' -or
                (Read-SourceSnapshot) -cne $beforeEjection -or
                (Get-ChildItem -LiteralPath $scratch -Force | Select-Object -First 1)) {
                throw "The rename preview did not report three edits or left changes behind. $renamePreview"
            }
            for ($index = 0; $index -lt $renameSites.Count; $index++) {
                $site = $renameSites[$index]
                $column = $site.Line.IndexOf('ReadOnlyName', [StringComparison]::Ordinal) + 1
                $expected = [regex]::Escape($primaryXaml) + '\(' + $site.LineNumber + ',' + $column +
                    '\) \[[^\]]+\] ReadOnlyName -> DisplayName$'
                if ($renameEdits[$index] -cnotmatch $expected) {
                    throw "Unexpected XAML rename location. $renamePreview"
                }
            }
            $null = Run-DotNet 'reject-rename-preview-resources' ($renameArguments + '--resources') 2
            if ((Read-SourceSnapshot) -cne $beforeEjection -or
                (Get-ChildItem -LiteralPath $scratch -Force | Select-Object -First 1)) {
                throw 'Rejecting the conflicting rename preview and resource options left changes behind.'
            }
            $renamePreviewChecked = $true

            $nativeArgs = @('typed-xaml','migrate',$primaryProject,'--scratch',$scratch)
            $stockDisplaySite = Select-String -LiteralPath $primaryXaml -SimpleMatch 'x:Name="StockDisplay"'
            $displayLocation = '(?m)^' + [regex]::Escape($primaryXaml) + '\(' + $stockDisplaySite.LineNumber + ',\d+\)'
            if ($nativeReport -notmatch ($displayLocation + '.*Valid . Display:')) {
                throw "Analysis did not retain the polymorphic display as a stock binding. $nativeReport"
            }

            if ($legacyLibraryHash) {
                $projectText = [IO.File]::ReadAllText($primaryProject)
                $legacyProject = $projectText.Replace("Version='$libraryVersion' PrivateAssets='all'", "Version='$legacyVersion' PrivateAssets='all'")
                if ($legacyProject -ceq $projectText) { throw 'Could not select the legacy analyzer for the migration fixture.' }
                [IO.File]::WriteAllText($primaryProject, $legacyProject)
                try {
                    $legacyBefore = Read-SourceSnapshot
                    $legacyPreview = Run-DotNet 'migrate-legacy-native-preview' $nativeArgs
                    $legacyApply = Run-DotNet 'migrate-legacy-native-apply' ($nativeArgs + '--apply')
                    $legacyFinding = $displayLocation + '.*Unverified .*Upgrade it to preview or apply this conversion'
                    if ($legacyPreview -notmatch $legacyFinding -or $legacyApply -notmatch $legacyFinding -or
                        $legacyPreview -notmatch 'Would convert 0 binding\(s\) in 0 XAML file\(s\)' -or
                        $legacyApply -notmatch 'Converted 0 binding\(s\) in 0 XAML file\(s\)' -or
                        (Read-SourceSnapshot) -cne $legacyBefore) {
                        throw "Migration used unproven edits from the legacy package. $legacyPreview $legacyApply"
                    }
                } finally {
                    [IO.File]::WriteAllText($primaryProject, $projectText)
                }
                $beforeEjection = Read-SourceSnapshot
            }

            $nativePreview = Run-DotNet 'migrate-native-preview' $nativeArgs
            if ($nativePreview -notmatch 'Would convert 2 binding\(s\) in 1 XAML file\(s\)' -or
                $nativePreview -notmatch 'Skipping OptedOut\.xaml because it is not compiled by Native' -or
                (Read-SourceSnapshot) -cne $beforeEjection) {
                throw "Native preview did not select exactly the two owned sites. $nativePreview"
            }

            $nativeRollbackTargets = Join-Path $primary 'Directory.Build.targets'
            @'
<Project>
  <Target Name="RefuseMigratedNativeView" BeforeTargets="PrepareForBuild">
    <XmlPeek XmlInputPath="$(MSBuildProjectDirectory)/Editor.xaml"
             Query="//*[@*[local-name()='Name' and namespace-uri()='http://schemas.microsoft.com/winfx/2006/xaml']='RemainingStock']/@Text">
      <Output TaskParameter="Result" ItemName="_RemainingStockBinding" />
    </XmlPeek>
    <Error Condition="'@(_RemainingStockBinding)' == '{tx:Bind Name, Mode=OneWay}'"
           Text="Intentional Native migration verification failure." />
  </Target>
</Project>
'@ | Set-Content -LiteralPath $nativeRollbackTargets
            $rollbackSnapshot = Read-SourceSnapshot
            $rollback = Run-DotNet 'migrate-native-rollback' ($nativeArgs + '--apply') 1
            if ($rollback -notmatch 'Intentional Native migration verification failure' -or
                (Read-SourceSnapshot) -cne $rollbackSnapshot) {
                throw "A failed Native rebuild did not restore the authored files. $rollback"
            }
            Remove-Item -LiteralPath $nativeRollbackTargets

            $expectedNativeXaml = [IO.File]::ReadAllText($primaryXaml).Replace(
                'x:Name="RemainingStock" Text="{Binding Name, Mode=OneWay}"',
                'x:Name="RemainingStock" Text="{tx:Bind Name, Mode=OneWay}"').Replace(
                'x:Name="EditableName" Text="{Binding Name, Mode=TwoWay}"',
                'x:Name="EditableName" Text="{tx:Bind Name, Mode=TwoWay}"')
            $unchanged = @(Get-ChildItem -LiteralPath $workspace -Recurse -File |
                Where-Object FullName -ne $primaryXaml | Get-FileHash | Sort-Object Path)
            $nativeApply = Run-DotNet 'migrate-native-apply' ($nativeArgs + '--apply')
            if ($nativeApply -notmatch 'Converted 2 binding\(s\) in 1 XAML file\(s\)' -or
                [IO.File]::ReadAllText($primaryXaml) -cne $expectedNativeXaml -or
                (Compare-Object $unchanged @(Get-ChildItem -LiteralPath $workspace -Recurse -File |
                    Where-Object FullName -ne $primaryXaml | Get-FileHash | Sort-Object Path) -Property Path,Hash)) {
                throw "Native apply modified files or bindings outside the verified plan. $nativeApply"
            }
            $null = Run-DotNet 'build-native-applied' @('build',$primaryProject,'-c','Release','--artifacts-path',$runtimeArtifacts,
                '--disable-build-servers','-m:1','-nr:false','-p:UseSharedCompilation=false',"-p:RestoreConfigFile=$runtimeConfig")
            $nativeRuntime = Run-DotNet 'run-native-applied' @($runtimeDll,'--remaining-typed')
            if ($nativeRuntime -notmatch 'WPF binding, visibility, and expression updated through MVVM Toolkit') { throw $nativeRuntime }
            $beforeEjection = Read-SourceSnapshot
            $nativeRepeat = Run-DotNet 'migrate-native-idempotent' ($nativeArgs + '--apply')
            if ($nativeRepeat -notmatch 'Converted 0 binding\(s\) in 0 XAML file\(s\)' -or (Read-SourceSnapshot) -cne $beforeEjection) {
                throw "Repeating Native migration changed the source snapshot. $nativeRepeat"
            }
            Test-SourceGenSwitch $libraryVersion
            Test-NativeMigrationOwners $libraryVersion
            $link = '<Page Include="../Primary/Editor.xaml" Link="Editor.xaml" />'
            $releaseLink = '<Page Include="../Primary/Editor.xaml" Link="Editor.xaml" Condition="''$(Configuration)'' == ''Release''" />'
            $hiddenXml = [IO.File]::ReadAllText($hiddenProject)
            $hiddenXml = $hiddenXml.Replace('<Project Sdk=', '<Project InitialTargets="DoNotBuildSibling" Sdk=').Replace(
                '</Project>', '<Target Name="DoNotBuildSibling"><Error Text="Unexpected sibling build during ejection." /></Target></Project>')
            if (!$hiddenXml.Contains($link)) { throw 'The sibling fixture has no shared page.' }
            [IO.File]::WriteAllText($hiddenProject, $hiddenXml.Replace($link, $releaseLink))
            $beforeSharedEjection = Read-SourceSnapshot
            $sharedEjection = Run-DotNet 'reject-eject-shared-sibling' @('typed-xaml','eject',$primaryProject,'--apply','--scratch',$scratch) 1
            if ($sharedEjection -notmatch 'Editor\.xaml' -or $sharedEjection -notmatch 'Hidden\.vbproj' -or
                (Read-SourceSnapshot) -cne $beforeSharedEjection) {
                throw "Ejection did not preserve the page linked by the other solution project. $sharedEjection"
            }
            # Remove the fixture link so the remaining cases can eject the now-private page.
            [IO.File]::WriteAllText($hiddenProject, $hiddenXml.Replace($link, ''))
            # Legacy WPF pages can use a code page without any Typed XAML processing.
            [Text.Encoding]::RegisterProvider([Text.CodePagesEncodingProvider]::Instance)
            $stockMarkup = '<?xml version="1.0" encoding="windows-1252"?>' + [Environment]::NewLine + [IO.File]::ReadAllText($optedOut)
            [IO.File]::WriteAllText($optedOut, $stockMarkup, [Text.Encoding]::GetEncoding(1252))
            $stockMarkupHash = (Get-FileHash -LiteralPath $optedOut).Hash
            $beforeEjection = Read-SourceSnapshot
            $nativeMigrationChecked = $true
            $preview = Run-DotNet 'eject-preview' @('typed-xaml','eject',$primaryProject,'--scratch',$scratch)
            if ($preview -notmatch 'Add TypedXaml\.Ejected\.' -or $preview -notmatch 'Update Editor\.xaml' -or
                $preview -notmatch 'Use eject --apply' -or (Read-SourceSnapshot) -cne $beforeEjection) {
                throw "Ejection preview failed or changed authored sources. $preview"
            }

            $blockingTargets = Join-Path $primary 'Directory.Build.targets'
            @"
<Project>
  <Target Name="RefuseStockEjectionProbe" BeforeTargets="PrepareForBuild" Condition="'$([char]36)(TypedXamlEjectProject)' == ''">
    <Error Text="Intentional stock rebuild failure for ejection rollback." />
  </Target>
</Project>
"@ | Set-Content -LiteralPath $blockingTargets
            $beforeBlocked = Read-SourceSnapshot
            $blocked = Run-DotNet 'eject-rollback' @('typed-xaml','eject',$primaryProject,'--apply','--scratch',$scratch) 1
            if ($blocked -notmatch 'Intentional stock rebuild failure for ejection rollback' -or
                $blocked -notmatch 'Reverting the ejection edits' -or (Read-SourceSnapshot) -cne $beforeBlocked) {
                throw "Stock rebuild failure did not restore the project, XAML, and generated files. $blocked"
            }
            Remove-Item -LiteralPath $blockingTargets

            $lateCompile = Join-Path $workspace 'LateCompile'
            $null = New-Item -ItemType Directory -Path $lateCompile
            Get-ChildItem -LiteralPath $primary -File | Copy-Item -Destination $lateCompile
            $lateProject = Join-Path $lateCompile 'WpfMigrationSmoke.csproj'
            $optional = Join-Path $lateCompile 'Optional/Views'
            $null = New-Item -ItemType Directory -Path $optional -Force
            $optionalPage = Join-Path $optional 'OptionalCard.xaml'
            @'
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:local="clr-namespace:WpfMigrationSmoke">
    <DataTemplate x:Key="OptionalCard" x:DataType="local:OptionalCardModel">
        <TextBlock Text='{= Name + " card"}' />
    </DataTemplate>
</ResourceDictionary>
'@ | Set-Content -LiteralPath $optionalPage
            @'
using System.ComponentModel;

namespace WpfMigrationSmoke;

public sealed class OptionalCardModel : INotifyPropertyChanged
{
    public string Name => "Optional";
    public event PropertyChangedEventHandler PropertyChanged { add { } remove { } }
}
'@ | Set-Content -LiteralPath (Join-Path $lateCompile 'Optional/OptionalCardModel.cs')
            @'
<Project>
  <ItemGroup Condition="'$(TypedXamlSmokeIncludeOptionalView)' != 'true'">
    <Page Remove="Optional\**\*.xaml" />
    <Compile Remove="Optional\**\*.cs" />
  </ItemGroup>
  <ItemGroup Condition="'$(EnableDefaultCompileItems)' == 'false'">
    <Compile Include="TypedXaml.Ejected.*.cs">
      <Link>ImportedAdapters/%(Filename)%(Extension)</Link>
    </Compile>
  </ItemGroup>
  <ItemGroup Condition="'$(EnableDefaultCompileItems)' == 'false' and '$(TypedXamlSmokeIncludeOptionalView)' == 'true'">
    <Compile Include="Optional\OptionalCardModel.cs" />
    <Compile Include="Optional\**\TypedXaml.Ejected.*.cs">
      <Link>ImportedAdapters/%(Filename)%(Extension)</Link>
    </Compile>
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath (Join-Path $lateCompile 'Directory.Build.targets')

            $ejected = Run-DotNet 'eject-apply' @('typed-xaml','eject',$primaryProject,'--apply','--scratch',$scratch)
            if ($ejected -notmatch 'Ejected the project and verified its package-free WPF build' -or
                [IO.File]::ReadAllText($primaryProject) -match 'PackageReference\s+Include=.TypedXaml\.Wpf' -or
                [IO.File]::ReadAllText($primaryXaml) -match '\{(?:tx|wx):|\{=') {
                throw "The applied project still requires typed authoring. $ejected"
            }
            if ((Get-FileHash -LiteralPath $optedOut).Hash -cne $stockMarkupHash) {
                throw 'Ejection changed the bytes of the opted-out Windows-1252 page.'
            }
            [xml]$ejectedMarkup = [IO.File]::ReadAllText($primaryXaml)
            if ($ejectedMarkup.DocumentElement.GetAttribute('DataContext', 'http://schemas.microsoft.com/expression/blend/2008') -cnotmatch 'DesignInstance Type=local:EditorModel') {
                throw 'Ejection discarded the root Blend design-time DataContext.'
            }
            $designNamespace = 'http://schemas.microsoft.com/expression/blend/2008'
            $xamlNamespace = 'http://schemas.microsoft.com/winfx/2006/xaml'
            $expressionView = $ejectedMarkup.SelectSingleNode('//*[@*[local-name()="Name" and namespace-uri()="http://schemas.microsoft.com/winfx/2006/xaml"]="ExpressionMarker"]')
            if (!$expressionView -or $expressionView.GetAttribute('Text', $designNamespace) -cne 'Preview & checkout') {
                throw 'Ejection discarded the nested Blend design-time text.'
            }
            $designOnly = @($ejectedMarkup.GetElementsByTagName('TextBlock', $designNamespace) | Where-Object {
                $_.GetAttribute('Name', $xamlNamespace) -ceq 'DesignOnlyPreview'
            })
            if ($designOnly.Count -ne 1 -or $designOnly[0].GetAttribute('Text') -cne 'Designer layout guide') {
                throw 'Ejection discarded the authored design-only control.'
            }
            $scopedDesigner = @($ejectedMarkup.GetElementsByTagName('StackPanel', $designNamespace))
            if ($scopedDesigner.Count -ne 1 -or
                $scopedDesigner[0].FirstChild.GetAttribute('Name', $xamlNamespace) -cne 'ScopedDesignerChild') {
                throw 'Ejection discarded a designer wrapper suppressed by the nearer compatibility scope.'
            }
            if ($ejectedMarkup.GetElementsByTagName('Border', $designNamespace).Count -ne 0) {
                throw 'Ejection retained a wrapper that would promote a designer child into the runtime view.'
            }
            if ($ejectedMarkup.SelectSingleNode('//@*[local-name()="Scope.DataType" and namespace-uri()="urn:typed-xaml"]')) {
                throw 'Ejection kept a Typed XAML source annotation.'
            }
            $stockBindings = @{}
            foreach ($element in $ejectedMarkup.SelectNodes('//*')) {
                $name = $element.GetAttribute('Name', 'http://schemas.microsoft.com/winfx/2006/xaml')
                if ($name) { $stockBindings[$name] = $element.GetAttribute('Text') }
            }
            if ($stockBindings.NameDisplay -cne '{Binding Path=Name, Mode=OneWay}' -or
                $stockBindings.EditableName -cne '{Binding Path=Name, Mode=TwoWay}' -or
                $stockBindings.DefaultEditor -cne '{Binding Path=Name, Mode=Default, UpdateSourceTrigger=Explicit}' -or
                $stockBindings.OneWayEditor -cne '{Binding Path=Name, Mode=OneWay}' -or
                $stockBindings.NamedMirror -cne '{Binding Path=Text, Mode=OneWay, ElementName=DefaultEditor}' -or
                $stockBindings.SelfMarker -cne '{Binding Path=Name, Mode=OneWay, RelativeSource={RelativeSource Self}}') {
                throw "Ejection did not write the expected stock modes. $($stockBindings | ConvertTo-Json -Compress)"
            }
            if ($stockBindings.FallbackMarker -notmatch ':__WXSG_Binding_.*Extension' -or
                $stockBindings.BaseDisplay -notmatch ':__WXSG_Binding_.*Extension' -or
                $stockBindings.ExpressionMarker -notmatch ':__WXSG_Binding_.*MultiExtension' -or
                $stockBindings.DirectNamesMarker -notmatch ':__WXSG_Binding_.*MultiExtension') {
                throw "Ejection lost a generated binding or expression adapter. $($stockBindings | ConvertTo-Json -Compress)"
            }
            if (Get-ChildItem -LiteralPath $scratch -Force | Select-Object -First 1) {
                throw 'Ejection left compiler outputs in its scratch directory.'
            }
            $generated = @(Get-ChildItem -LiteralPath $primary -File -Filter 'TypedXaml.Ejected.*.cs')
            if ($generated.Count -eq 0) { throw 'Ejection did not leave the expected generated C# adapters.' }
            foreach ($configuration in 'Debug','Release') {
                $projectInfo = Run-DotNet "ejected-compile-items-$configuration" @(
                    'msbuild',$primaryProject,'-nologo','-nr:false',"-p:Configuration=$configuration",'-getItem:Compile')
                $compileItems = ($projectInfo | ConvertFrom-Json).Items.Compile
                foreach ($source in $generated) {
                    if (@($compileItems | Where-Object FullPath -EQ $source.FullName).Count -ne 1) {
                        throw "Expected one Compile item for $($source.Name) in $configuration."
                    }
                }
            }
            $stockArtifacts = Join-Path $OutputRoot 'ejected-app-build'
            $null = Run-DotNet 'build-ejected' @('build',$primaryProject,'-c','Release','--artifacts-path',$stockArtifacts,
                '--disable-build-servers','-m:1','-nr:false','-p:UseSharedCompilation=false')
            $stockBin = Join-Path $stockArtifacts 'bin/WpfMigrationSmoke/release'
            if (Get-ChildItem -LiteralPath $stockBin -File -Filter '*.dll' |
                Where-Object Name -Match '^(TypedXaml|XamlToCSharpGenerator)') {
                throw 'The ejected app carries a Typed XAML runtime assembly.'
            }
            $stockRuntime = Run-DotNet 'run-ejected' @((Join-Path $stockBin 'WpfMigrationSmoke.dll'))
            if ($stockRuntime -notmatch 'WPF binding, visibility, and expression updated through MVVM Toolkit') { throw $stockRuntime }
            $previousOptionalView = $env:TypedXamlSmokeIncludeOptionalView
            try {
                $env:TypedXamlSmokeIncludeOptionalView = 'true'
                $lateOutput = Run-DotNet 'eject-late-compile-import' @('typed-xaml','eject',$lateProject,'--apply','--scratch',$scratch)
            } finally {
                $env:TypedXamlSmokeIncludeOptionalView = $previousOptionalView
            }
            if ($lateOutput -notmatch 'Ejected the project and verified its package-free WPF build' -or
                (Get-Content -LiteralPath $lateProject -Raw) -match 'PackageReference\s+Include=.TypedXaml\.Wpf|<Compile Include="[^"]*TypedXaml\.Ejected\.') {
                throw "Ejection kept the package or added a redundant Compile item to a project with a late import. $lateOutput"
            }
            $lateSources = @(Get-ChildItem -LiteralPath $lateCompile -File -Filter 'TypedXaml.Ejected.*.cs')
            $optionalSources = @(Get-ChildItem -LiteralPath $optional -File -Filter 'TypedXaml.Ejected.*.cs')
            if ($lateSources.Count -eq 0 -or $optionalSources.Count -ne 1 -or
                [IO.File]::ReadAllText($optionalPage) -notmatch ':__WXSG_Binding_.*MultiExtension') {
                throw 'Ejection did not put the optional dictionary adapter beside its owning XAML.'
            }

            foreach ($includeOptional in 'true','false') {
                $optionalSettings = @('-p:Configuration=Release', "-p:TypedXamlSmokeIncludeOptionalView=$includeOptional")
                $lateInfo = Run-DotNet "ejected-late-items-$includeOptional" (@(
                    'msbuild',$lateProject,'-nologo','-nr:false','-getItem:Page,Compile') + $optionalSettings)
                $items = ($lateInfo | ConvertFrom-Json).Items
                $expectedOptionalCount = [int]($includeOptional -eq 'true')
                $optionalCompiles = @($items.Compile | Where-Object FullPath -EQ $optionalSources[0].FullName)
                if (@($items.Page | Where-Object FullPath -EQ $optionalPage).Count -ne $expectedOptionalCount -or
                    $optionalCompiles.Count -ne $expectedOptionalCount) {
                    throw "The optional page and adapter have different ownership with TypedXamlSmokeIncludeOptionalView=$includeOptional."
                }
                $presentAdapters = @($items.Compile | Where-Object { $_.Filename -like 'TypedXaml.Ejected.*' })
                if ($presentAdapters.Count -ne ($lateSources.Count + $expectedOptionalCount)) {
                    throw "Ejection compiled unexpected adapters with TypedXamlSmokeIncludeOptionalView=$includeOptional."
                }
                $expectedAdapters = $lateSources
                if ($expectedOptionalCount) { $expectedAdapters += $optionalSources }
                foreach ($source in $expectedAdapters) {
                    $owned = @($presentAdapters | Where-Object FullPath -EQ $source.FullName)
                    if ($owned.Count -ne 1 -or $owned[0].Link -cne "ImportedAdapters/$($source.Name)") {
                        throw "Ejection did not preserve the existing Compile item and metadata for $($source.Name)."
                    }
                }

                $optionalArtifacts = Join-Path $OutputRoot "ejected-optional-view-$includeOptional"
                $null = Run-DotNet "build-ejected-optional-$includeOptional" (@(
                    'build',$lateProject,'--artifacts-path',$optionalArtifacts,'--disable-build-servers',
                    '-m:1','-nr:false','-p:UseSharedCompilation=false') + $optionalSettings)
                $optionalAssets = Get-Content -LiteralPath (Join-Path $optionalArtifacts 'obj/WpfMigrationSmoke/project.assets.json') -Raw |
                    ConvertFrom-Json
                if ($optionalAssets.libraries.PSObject.Properties.Name -match '^TypedXaml\.Wpf/') {
                    throw "The ejected optional build restored TypedXaml.Wpf with TypedXamlSmokeIncludeOptionalView=$includeOptional."
                }
            }
            $ejectionChecked = $true
        } finally { Pop-Location }
        if ((Get-FileHash -LiteralPath $library.FullName).Hash -cne $libraryHash) {
            throw 'The runtime smoke changed its input library package.'
        }
        $runtimeChecked = $true
    }

    $result = [pscustomobject]@{ Passed = $true; PackageVersion = $PackageVersion; PackageSHA256 = $hash
        ToolPackage = $archive; LibraryPackageSHA256 = $libraryHash
        ConsumerSdk = $sdk; ProjectReport = $true; SolutionReport = $true; ResourceInventoryReport = $true; NativeProjectAnalysis = $nativeAnalysisChecked
        NativeRenamePreview = $renamePreviewChecked
        NativeProjectMigration = $nativeMigrationChecked; EjectionSharedSiblingProtected = $nativeMigrationChecked
        PreviewAndRollbackPreservedSources = $true; CustomImportRejected = $true; SharedPageProtected = $true; Applied = $true; MigratedAppRan = $runtimeChecked; EjectedAppRan = $ejectionChecked; LiteralBindingsVerified = $ejectionChecked; GeneratedCompileItemsVerified = $ejectionChecked; ImportedCompileMetadataPreserved = $ejectionChecked; EjectionOptionalPageMembershipVerified = $ejectionChecked; NestedDesignHintsPreserved = $ejectionChecked; ScopedDesignHintsPreserved = $ejectionChecked }
    if ($consumerDotNet) {
        $result | Add-Member -NotePropertyName ConsumerDotNet -NotePropertyValue $consumerDotNet
    }
    if ($legacyLibraryHash) {
        $result | Add-Member -NotePropertyName LegacyLibraryPackageSHA256 -NotePropertyValue $legacyLibraryHash
        $result | Add-Member -NotePropertyName LegacyNativePlansLeftUnchanged -NotePropertyValue $true
    }
    $result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
} finally {
    Pop-Location
    foreach ($name in $previous.Keys) {
        $value = $previous[$name]
        if ($null -eq $value) { $value = [NullString]::Value }
        [Environment]::SetEnvironmentVariable($name, $value, 'Process')
    }
}
