#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'The gallery build check requires Windows.' }
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')

if (-not [IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$receipt = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if ($receipt.Passed -ne $true -or $receipt.Published -ne $false -or
    $receipt.ProjectSettingsContract -cne 'TypedXaml' -or
    $receipt.SmokeResult -cne 'Native package smoke: 12 checks passed.') {
    throw 'VerificationRoot must contain a successful local Test-Native receipt for TypedXaml.Wpf.'
}
$packageId = Get-WxsgVerifiedPackageId $receipt
$version = [string]$receipt.PackageVersion
if ($packageId -cne 'TypedXaml.Wpf' -or $version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') {
    throw 'Expected a verified TypedXaml.Wpf package version.'
}
$archive = [IO.Path]::GetFullPath([string]$receipt.PackagePath)
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
if ($hash -cne $receipt.PackageSHA256) { throw 'The verified package archive changed.' }

# Read the text readers copy from the gallery instead of maintaining a second set of examples.
$gallery = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../docs/site/index.html') -Raw
function Read-GallerySnippet([string]$Id) {
    $escaped = [regex]::Escape($Id)
    $blocks = [regex]::Matches($gallery, "(?s)<code id=""$escaped"">(?<text>.*?)</code>")
    $label = [regex]::Match($gallery, "(?s)<figcaption[^>]* id=""$escaped-label"">\s*<span>[^<]+<small>(?<count>\d+) lines?</small>")
    if ($blocks.Count -ne 1 -or !$label.Success) { throw "Expected one gallery snippet and line count for $Id." }
    $text = [regex]::Replace($blocks[0].Groups['text'].Value, '</?span(?:\s[^>]*)?>', '')
    if ($text.Contains('<')) { throw "Unexpected HTML inside the gallery snippet $Id." }
    $decoded = [Net.WebUtility]::HtmlDecode($text)
    if (($decoded -split '\r?\n').Count -ne [int]$label.Groups['count'].Value) {
        throw "The line count for $Id differs from the text readers copy."
    }
    return $decoded
}

$examples = [ordered]@{
    Grid = @{ Section = 'grid'; Root = 'UserControl' }
    Forms = @{ Section = 'forms'; Root = 'UserControl'; Model = 'FormModel'; Variants = @('typed') }
    Expressions = @{ Section = 'expressions'; Root = 'UserControl'; Model = 'TypedExpressionModel' }
    Rows = @{ Section = 'rows'; Root = 'UserControl' }
    Resources = @{ Section = 'resources'; Root = 'UserControl' }
    Visibility = @{ Section = 'visibility'; Root = 'Window' }
}
$snippets = @{}
foreach ($id in 'expressions-stock-cs', 'expressions-typed-cs', 'rows-model-cs', 'visibility-stock-resource', 'bad-binding') {
    $snippets[$id] = Read-GallerySnippet $id
}

$terminal = [regex]::Match($gallery, '(?s)<figure[^>]* id="compile-output">.*?<code>(?<text>.*?)</code>')
$displayed = [Net.WebUtility]::HtmlDecode([regex]::Replace($terminal.Groups['text'].Value, '</?span(?:\s[^>]*)?>', ''))
if ($displayed -cnotmatch '^View\.xaml\(7,14\): error TX0215: .*Did you mean ''EditorTitle''\?$') {
    throw 'The gallery must display the authored binding error and its correction.'
}
if ($snippets['bad-binding'] -cnotmatch '\bEditorTtile\b') { throw 'The gallery must include its misspelled binding.' }

$fixture = Join-Path $OutputRoot 'fixture'
$feed = Join-Path $OutputRoot 'feed'
$packages = Join-Path $OutputRoot 'packages'
$config = Join-Path $OutputRoot 'NuGet.Config'
$project = Join-Path $fixture 'Gallery.csproj'
$environment = @{
    TEMP = (Join-Path $OutputRoot 'tmp')
    TMP = (Join-Path $OutputRoot 'tmp')
    DOTNET_CLI_HOME = (Join-Path $OutputRoot 'cli-home')
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    NUGET_PACKAGES = $packages
    NUGET_HTTP_CACHE_PATH = (Join-Path $OutputRoot 'http-cache')
    NUGET_SCRATCH = (Join-Path $OutputRoot 'nuget-scratch')
    NUGET_PLUGINS_CACHE_PATH = (Join-Path $OutputRoot 'plugins')
}
New-Item -ItemType Directory -Path $fixture, $feed, $environment.TEMP, $environment.DOTNET_CLI_HOME | Out-Null
Copy-Item -LiteralPath $archive -Destination $feed
$escapedFeed = [Security.SecurityElement]::Escape($feed)
@"
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="$escapedFeed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
  <packageSourceMapping>
    <packageSource key="candidate"><package pattern="$packageId" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath $config
'{"sdk":{"version":"8.0.100","rollForward":"latestFeature","allowPrerelease":false}}' |
    Set-Content -LiteralPath (Join-Path $fixture 'global.json')

function Write-GalleryView([string]$Name, [string]$Root, [string]$Fragment, [string]$Model) {
    $annotation = if ($Model) { "x:DataType=""vm:$Model""" } else { '' }
    $content = ($Fragment -split '\r?\n' | ForEach-Object { "  $_" }) -join [Environment]::NewLine
    @"
<$Root x:Class="CheckoutDemo.$Name"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:tx="urn:typed-xaml"
    xmlns:vm="clr-namespace:CheckoutDemo"
    $annotation>
$content
</$Root>
"@ | Set-Content -LiteralPath (Join-Path $fixture "$Name.xaml")
}

$declarations = foreach ($name in $examples.Keys) {
    $example = $examples[$name]
    foreach ($variant in ($example.Variants ?? @('stock', 'typed'))) {
        $className = "$($name)_$variant"
        $model = if ($variant -eq 'typed') { $example.Model }
        $id = "$($example.Section)-$variant"
        $snippets[$id] = Read-GallerySnippet $id
        $fragment = $snippets[$id]
        if ($name -eq 'Visibility' -and $variant -eq 'stock') {
            $converter = $snippets['visibility-stock-resource']
            $fragment = @"
<Window.Resources>
  $converter
</Window.Resources>
$fragment
"@
        }
        Write-GalleryView $className $example.Root $fragment $model
        "public partial class $className : $($example.Root) { public $className() => InitializeComponent(); }"
    }
}
Write-GalleryView 'View' 'UserControl' $snippets['bad-binding'] 'EditorModel'

$stockModel = $snippets['expressions-stock-cs']
$typedModel = $snippets['expressions-typed-cs']
$viewDeclarations = $declarations -join [Environment]::NewLine
$snippets['rows-model-cs'] | Set-Content -LiteralPath (Join-Path $fixture 'CheckoutRows.cs')
@"
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CheckoutDemo;

public partial class StockExpressionModel : ObservableObject
{
$stockModel
}

public partial class TypedExpressionModel : ObservableObject
{
$typedModel
}

public sealed partial class CheckoutViewModel : ObservableObject
{
    [ObservableProperty]
    private bool showDetails;
}

public partial class EditorModel : ObservableObject
{
    [ObservableProperty]
    private string editorTitle = "Checkout";
}

public partial class FormModel : ObservableObject
{
    public string[] Equipment { get; } = { "Camera", "Tripod" };
    [ObservableProperty] private System.DateTime? returnDate;
    [ObservableProperty] private int quantity = 2;
    public IRelayCommand SaveCommand { get; } = new RelayCommand(() => { });
}

$viewDeclarations
public partial class View : UserControl { public View() => InitializeComponent(); }
"@ | Set-Content -LiteralPath (Join-Path $fixture 'Models.cs')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../tests/ExamplesGallery/GalleryRuntime.cs') -Destination $fixture
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0-windows</TargetFramework>
    <OutputType>Exe</OutputType>
    <UseAppHost>false</UseAppHost>
    <UseWPF>true</UseWPF>
    <TypedXamlEnabled>true</TypedXamlEnabled>
    <TypedXamlDefaultCompile>false</TypedXamlDefaultCompile>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="$packageId" Version="$version" PrivateAssets="all" />
    <PackageReference Include="CommunityToolkit.Mvvm" Version="8.4.2" />
    <Page Update="*_typed.xaml;View.xaml" TypedXamlCompile="true" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath $project

function Invoke-GalleryDotNet([string]$Name, [string[]]$Arguments, [switch]$ExpectFailure) {
    Write-Host $Name
    $log = Join-Path $OutputRoot "$Name.log"
    $PSNativeCommandUseErrorActionPreference = $false
    & dotnet @Arguments *> $log
    $succeeded = $LASTEXITCODE -eq 0
    if ($succeeded -eq $ExpectFailure.IsPresent -or
        (Select-String -LiteralPath $log -Pattern 'warning (CS9057|CS8032|CS8784|CS8785|AD0001):' -Quiet)) {
        Get-Content -LiteralPath $log -Tail 30 | Write-Host
        throw "Unexpected result for $Name. See $log."
    }
}

$previous = @{}
Push-Location $fixture
try {
    foreach ($name in $environment.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $environment[$name], 'Process')
    }
    Invoke-GalleryDotNet 'sdk' @('--version')
    $sdk = (Get-Content -LiteralPath (Join-Path $OutputRoot 'sdk.log') -Raw).Trim()
    if ($sdk -notmatch '^8\.0\.\d+$') { throw "Expected a .NET 8 SDK, found $sdk." }

    $common = @('--disable-build-servers', '--verbosity', 'quiet', '-p:UseSharedCompilation=false',
        "-p:RestorePackagesPath=$packages", '-p:RestoreSources=', '-p:RestoreFallbackFolders=',
        '-p:RestoreAdditionalProjectFallbackFolders=', '-p:RestoreAdditionalProjectSources=', '-p:NuGetAudit=false')
    Invoke-GalleryDotNet 'restore' (@('restore', $project, '--configfile', $config) + $common)
    $cacheId = $packageId.ToLowerInvariant()
    $cacheVersion = $version.ToLowerInvariant()
    $cached = Join-Path $packages "$cacheId/$cacheVersion/$cacheId.$cacheVersion.nupkg"
    if ((Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -cne $hash) {
        throw 'The gallery build did not restore the verified package bytes.'
    }

    $build = @('build', $project, '--no-restore', '-c', 'Release') + $common
    Invoke-GalleryDotNet 'typo' $build -ExpectFailure
    $errors = @(Get-Content -LiteralPath (Join-Path $OutputRoot 'typo.log') |
        Where-Object { $_ -match '\berror (?:[A-Z]+\d+:|:)' } | Sort-Object -Unique)
    if ($errors.Count -ne 1 -or !$errors[0].Contains($displayed, [StringComparison]::Ordinal)) {
        $errors | Write-Host
        throw 'The actual authored diagnostic differs from the gallery.'
    }

    Write-GalleryView 'View' 'UserControl' ($snippets['bad-binding'].Replace('EditorTtile', 'EditorTitle')) 'EditorModel'
    Invoke-GalleryDotNet 'corrected' $build

    $publication = Read-WxsgPublication (Join-Path $fixture 'obj/Release/net8.0-windows/wxsg')
    $preparedPages = @($publication.Document.SelectNodes('/NativeOutputs/Page') |
        ForEach-Object { [IO.Path]::GetFileName($_.GetAttribute('OriginalPath')) } | Sort-Object)
    $expectedPages = @(@($examples.Keys | ForEach-Object { "$($_)_typed.xaml" }) + 'View.xaml' | Sort-Object)
    if (($preparedPages -join '|') -cne ($expectedPages -join '|')) {
        throw "Native compilation did not prepare exactly the Typed XAML gallery views. Found $($preparedPages -join ', ')."
    }

    $bin = Join-Path $fixture 'bin/Release/net8.0-windows'
    $binary = Join-Path $bin 'Gallery.dll'
    if (!(Test-Path -LiteralPath $binary) -or
        (Get-ChildItem -LiteralPath $bin -Recurse -File | Where-Object Name -Match '^(TypedXaml|XamlToCSharpGenerator)\..+\.dll$')) {
        throw 'The gallery consumer should build without Typed XAML runtime assemblies.'
    }
    Invoke-GalleryDotNet 'runtime' @($binary)
    $runtime = (Get-Content -LiteralPath (Join-Path $OutputRoot 'runtime.log') -Raw).Trim()
    if ($runtime -cne 'Gallery runtime: 7 checks passed.') {
        throw 'The gallery runtime did not verify all examples.'
    }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -cne $hash) {
        throw 'The source candidate archive changed during the gallery build.'
    }

    [pscustomobject]@{
        Passed = $true
        SdkVersion = $sdk
        PackageId = $packageId
        PackageVersion = $version
        PackageSHA256 = $hash
        Snippets = $snippets.Count
        StockViews = @($snippets.Keys | Where-Object { $_ -like '*-stock' }).Count
        PreparedViews = $preparedPages
        Diagnostic = $displayed
        Runtime = $runtime
        AddedToolAssemblies = 0
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    Get-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
} finally {
    Pop-Location
    foreach ($name in $previous.Keys) {
        $value = $previous[$name]
        if ($null -eq $value) { $value = [NullString]::Value }
        [Environment]::SetEnvironmentVariable($name, $value, 'Process')
    }
}
