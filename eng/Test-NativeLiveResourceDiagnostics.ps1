#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$SdkVersion
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'The Native WPF design-time gate requires Windows.' }
if (-not [IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$run = [IO.Path]::GetFullPath($OutputRoot)
$sample = Join-Path $run 'consumer'
$receipt = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if ($receipt.Passed -ne $true -or $receipt.Published -ne $false -or
    $receipt.PackageId -cne 'TypedXaml.Wpf' -or $receipt.PackageVersion -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or
    (Get-FileHash -LiteralPath $receipt.PackagePath -Algorithm SHA256).Hash -cne $receipt.PackageSHA256) {
    throw 'Expected the verified local Typed XAML package.'
}
if (!$SdkVersion) { $SdkVersion = (Get-Content -LiteralPath (Join-Path $VerificationRoot 'sdk.log') -Raw).Trim() }
if ($SdkVersion -notmatch '^\d+\.\d+\.\d+$') { throw 'Could not determine the SDK to use for the design-time build.' }

New-Item -Path $sample,"$sample/Views","$sample/Palettes","$run/feed","$run/cli-home","$run/tmp" -ItemType Directory | Out-Null
Copy-Item -LiteralPath $receipt.PackagePath -Destination "$run/feed"
$escapedFeed = [Security.SecurityElement]::Escape("$run/feed")
@{ sdk = @{ version = $SdkVersion; rollForward = 'disable' } } |
    ConvertTo-Json | Set-Content -LiteralPath "$sample/global.json"
@"
<configuration>
  <packageSources><clear /><add key="candidate" value="$escapedFeed" /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
  <packageSourceMapping><clear />
    <packageSource key="candidate"><package pattern="TypedXaml.Wpf" /></packageSource>
    <packageSource key="nuget.org"><package pattern="CommunityToolkit.Mvvm" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath "$sample/NuGet.Config"
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType><UseWPF>true</UseWPF><TargetFramework>net8.0-windows</TargetFramework>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="TypedXaml.Wpf" Version="$($receipt.PackageVersion)" />
    <PackageReference Include="CommunityToolkit.Mvvm" Version="8.4.2" />
    <Page Update="Palettes/Accent.xaml" Link="Theme/Accent.xaml" TypedXamlCompile="false" />
  </ItemGroup>
  <Import Project="OtherAnalyzer.props" />
</Project>
"@ | Set-Content -LiteralPath "$sample/LiveResources.csproj"
@'
<Project>
  <ItemGroup>
    <AdditionalFiles Include="$(MSBuildThisFileDirectory)AnalyzerInput.txt" SourceItemGroup="OtherAnalyzer" />
    <AdditionalFiles Include="$(MSBuildThisFileDirectory)palettes/accent.xaml" SourceItemGroup="UserAnalyzer" TargetPath="keep-me" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath "$sample/OtherAnalyzer.props"
'User-owned analyzer input' | Set-Content -LiteralPath "$sample/AnalyzerInput.txt"
@'
<Application x:Class="LiveResources.ProbeApp"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             ShutdownMode="OnExplicitShutdown">
    <Application.Resources>
        <ResourceDictionary>
            <ResourceDictionary.MergedDictionaries>
                <ResourceDictionary Source="Theme/Accent.xaml" />
            </ResourceDictionary.MergedDictionaries>
        </ResourceDictionary>
    </Application.Resources>
</Application>
'@ | Set-Content -LiteralPath "$sample/App.xaml"
@'
<UserControl x:Class="LiveResources.ProbeView"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:tx="urn:typed-xaml"
             xmlns:local="clr-namespace:LiveResources"
             x:DataType="local:ProbeModel">
    <UserControl.Resources>
        <Style x:Key="ProbeButtonStyle" TargetType="Button">
            <Setter Property="Template" Value="{tx:Resource ButtonChrome}" />
        </Style>
    </UserControl.Resources>
    <Border Background="{tx:Resource Accent}">
        <StackPanel>
            <TextBlock Text="{tx:Bind Caption}" />
            <Button Style="{StaticResource ProbeButtonStyle}" />
        </StackPanel>
    </Border>
</UserControl>
'@ | Set-Content -LiteralPath "$sample/Views/ProbeView.xaml"
@'
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <SolidColorBrush x:Key="Accent" Color="Blue" />
    <ControlTemplate x:Key="ButtonChrome" TargetType="Control"><Border /></ControlTemplate>
</ResourceDictionary>
'@ | Set-Content -LiteralPath "$sample/Palettes/Accent.xaml"
@'
using CommunityToolkit.Mvvm.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace LiveResources;

public partial class ProbeApp : Application { }
public partial class ProbeView : UserControl
{
    public ProbeView() => InitializeComponent();
}

public sealed partial class ProbeModel : ObservableObject
{
    [ObservableProperty]
    private string caption = "ready";
}
'@ | Set-Content -LiteralPath "$sample/Model.cs"

$settings = @{
    DOTNET_CLI_HOME = "$run/cli-home"
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    NUGET_PACKAGES = "$run/packages"
    NUGET_HTTP_CACHE_PATH = "$run/http-cache"
    NUGET_PLUGINS_CACHE_PATH = "$run/plugins"
    NUGET_SCRATCH = "$run/nuget-scratch"
    TEMP = "$run/tmp"
    TMP = "$run/tmp"
}
$previous = @{}
foreach ($name in $settings.Keys) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }

function Invoke-DesignReplay([string]$Step, [string]$ExpectedDiagnostic = '') {
    $output = Join-Path $run $Step
    New-Item -ItemType Directory -Path $output,"$output/generated" | Out-Null
    $response = Join-Path $output 'csc.rsp'
    @($editorArguments) + @('-target:library', ('-out:"{0}/DesignReplay.dll"' -f $output),
        ('-generatedfilesout:"{0}/generated"' -f $output)) |
        Set-Content -LiteralPath $response -Encoding utf8
    $log = Join-Path $run "$Step.log"
    & dotnet $compiler '-noconfig' "@$response" *> $log
    $code = $LASTEXITCODE
    $diagnostics = @(Select-String -LiteralPath $log -Pattern '\b(?:error|warning) [A-Z]+\d+:')
    if ($ExpectedDiagnostic) {
        $ok = $code -ne 0 -and $diagnostics.Count -eq 1 -and $diagnostics[0].Line -match $ExpectedDiagnostic
    } else {
        $ok = $code -eq 0 -and $diagnostics.Count -eq 0
    }
    if (!$ok) {
        Get-Content -LiteralPath $log -Tail 25 | Write-Host
        throw "Unexpected design-time diagnostics in $Step."
    }
}

Push-Location $sample
try {
    foreach ($name in $settings.Keys) { [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process') }
    & dotnet build LiveResources.csproj -c Release -p:NuGetAudit=false -p:UseSharedCompilation=false --disable-build-servers --verbosity quiet *> "$run/build.log"
    if ($LASTEXITCODE -ne 0 -or (Select-String -LiteralPath "$run/build.log" -Pattern '\bTX022[78]\b' -Quiet)) {
        Get-Content -LiteralPath "$run/build.log" -Tail 30 | Write-Host
        throw 'The normal package build failed to resolve the linked stock dictionary.'
    }
    $runtimeOutput = Join-Path $sample 'bin/Release/net8.0-windows/LiveResources.dll'
    $runtimeHash = (Get-FileHash -LiteralPath $runtimeOutput -Algorithm SHA256).Hash
    $buildEditorConfig = Join-Path $sample 'obj/Release/net8.0-windows/LiveResources.GeneratedMSBuildEditorConfig.editorconfig'
    $buildEditorConfigHash = (Get-FileHash -LiteralPath $buildEditorConfig -Algorithm SHA256).Hash

    & dotnet msbuild LiveResources.csproj -nologo -v:quiet -t:Compile -p:Configuration=Release -p:DesignTimeBuild=true -p:SkipCompilerExecution=true -p:ProvideCommandLineArgs=true -p:UseSharedCompilation=false -nr:false -getItem:CscCommandLineArgs,AdditionalFiles,Page,ApplicationDefinition,_TypedXamlResourceContext *> "$run/editor-inputs.json"
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath "$run/editor-inputs.json" -Tail 32 | Write-Host
        throw 'The SDK did not capture the design-time compiler arguments.'
    }
    $items = (Get-Content -LiteralPath "$run/editor-inputs.json" -Raw | ConvertFrom-Json).Items
    $editorArguments = @($items.CscCommandLineArgs | ForEach-Object Identity | Where-Object {
        $_ -notmatch '^[-/](?:noconfig$|(?:target|main|out|refout|pdb|doc|errorlog|generatedfilesout):)'
    })
    if ($editorArguments.Count -lt 20) { throw 'The SDK did not provide the complete compiler command line.' }
    $paletteFile = [IO.Path]::GetFullPath((Join-Path $sample 'Palettes/Accent.xaml'))
    $appFile = [IO.Path]::GetFullPath((Join-Path $sample 'App.xaml'))
    $viewFile = [IO.Path]::GetFullPath((Join-Path $sample 'Views/ProbeView.xaml'))
    $paletteInput = @($items.AdditionalFiles | Where-Object FullPath -eq $paletteFile)
    $appInput = @($items.AdditionalFiles | Where-Object FullPath -eq $appFile)
    $viewInput = @($items.AdditionalFiles | Where-Object FullPath -eq $viewFile)
    $unrelated = [IO.Path]::GetFullPath((Join-Path $sample 'AnalyzerInput.txt'))
    $importedOwner = [IO.Path]::GetFullPath((Join-Path $sample 'OtherAnalyzer.props'))
    $paletteContext = @($items._TypedXamlResourceContext | Where-Object FullPath -eq $paletteFile)
    $appContext = @($items._TypedXamlResourceContext | Where-Object FullPath -eq $appFile)
    $unrelatedInput = @($items.AdditionalFiles | Where-Object FullPath -eq $unrelated)
    if ($unrelatedInput.Count -ne 1 -or $unrelatedInput[0].SourceItemGroup -cne 'OtherAnalyzer' -or
        $unrelatedInput[0].DefiningProjectFullPath -ine $importedOwner -or
        $paletteInput.Count -ne 1 -or $paletteInput[0].SourceItemGroup -cne 'UserAnalyzer' -or
        $paletteInput[0].TargetPath -cne 'keep-me' -or $paletteInput[0].DefiningProjectFullPath -ine $importedOwner -or
        $paletteInput[0].FullPath -ceq $paletteFile -or $paletteContext[0].FullPath -cne $paletteInput[0].FullPath -or
        $paletteContext.Count -ne 1 -or $paletteContext[0].TargetPath -cne 'Theme/Accent.xaml' -or
        $appInput.Count -ne 1 -or $appContext.Count -ne 1 -or $appContext[0].TargetPath -cne 'App.xaml' -or
        $viewInput.Count -ne 1 -or $viewInput[0].SourceItemGroup -cne 'WxsgNativePage' -or
        @($items.Page | Where-Object FullPath -eq $paletteFile).Count -ne 1 -or
        @($items.ApplicationDefinition | Where-Object FullPath -eq $appFile).Count -ne 1) {
        throw 'Resource context did not coexist with stock WPF items and the user-owned AdditionalFiles metadata.'
    }
    $sdkPattern = '^' + [regex]::Escape($SdkVersion) + ' \[(.+)\]$'
    $sdkInstall = & dotnet --list-sdks | Select-String $sdkPattern | Select-Object -First 1
    if (!$sdkInstall) { throw "The requested SDK could not be located: $SdkVersion." }
    $compiler = Join-Path $sdkInstall.Matches[0].Groups[1].Value "$SdkVersion/Roslyn/bincore/csc.dll"

    Invoke-DesignReplay 'editor-valid'
    if (!(Get-ChildItem -LiteralPath "$run/editor-valid/generated" -Recurse -File -Filter '*.cs' |
            Select-String -SimpleMatch 'public string Caption' -Quiet)) {
        throw 'The replay did not generate Caption through MVVM Toolkit.'
    }

    $paletteText = [IO.File]::ReadAllText($paletteFile)
    $paletteHash = (Get-FileHash -LiteralPath $paletteFile -Algorithm SHA256).Hash
    $modelPath = Join-Path $sample 'Model.cs'
    $modelText = [IO.File]::ReadAllText($modelPath)
    $modelHash = (Get-FileHash -LiteralPath $modelPath -Algorithm SHA256).Hash
    $viewHash = (Get-FileHash -LiteralPath $viewFile -Algorithm SHA256).Hash
    try {
        [IO.File]::WriteAllText($paletteFile, $paletteText.Replace('<SolidColorBrush x:Key="Accent" Color="Blue" />', '<Color x:Key="Accent">Blue</Color>'))
        Invoke-DesignReplay 'editor-incompatible-resource' 'ProbeView\.xaml\(12,38\): error TX0227:.*Color.*Brush'
        [IO.File]::WriteAllText($paletteFile, $paletteText.Replace('x:Key="Accent"', 'x:Key="RenamedAccent"'))
        Invoke-DesignReplay 'editor-missing-resource' 'ProbeView\.xaml\(12,38\): error TX0227:.*Accent.*was not found'
        [IO.File]::WriteAllText($paletteFile, $paletteText.Replace(
            'x:Key="ButtonChrome" TargetType="Control"', 'x:Key="ButtonChrome" TargetType="TextBox"'))
        Invoke-DesignReplay 'editor-incompatible-template-setter' (
            'ProbeView\.xaml\(9,61\): error TX0227: Resource ''ButtonChrome'' is a ControlTemplate targeting ' +
            '''System\.Windows\.Controls\.TextBox'', which cannot be used by a Template setter in a Style targeting ''System\.Windows\.Controls\.Button''\.')
        [IO.File]::WriteAllText($paletteFile, $paletteText)
        Invoke-DesignReplay 'editor-template-setter-restored'
        [IO.File]::WriteAllText($modelPath, $modelText.Replace('private string caption =', 'private string title ='))
        Invoke-DesignReplay 'editor-peer-member-renamed' 'ProbeView\.xaml\(14,39\): error TX0215:.*Caption'
    } finally {
        [IO.File]::WriteAllText($paletteFile, $paletteText)
        [IO.File]::WriteAllText($modelPath, $modelText)
    }

    $cacheId = $receipt.PackageId.ToLowerInvariant()
    $cacheVersion = $receipt.PackageVersion.ToLowerInvariant()
    $cached = Join-Path $settings.NUGET_PACKAGES "$cacheId/$cacheVersion/$cacheId.$cacheVersion.nupkg"
    if ((Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -cne $receipt.PackageSHA256 -or
        (Get-FileHash -LiteralPath $runtimeOutput -Algorithm SHA256).Hash -cne $runtimeHash -or
        (Get-FileHash -LiteralPath $buildEditorConfig -Algorithm SHA256).Hash -cne $buildEditorConfigHash -or
        (Get-FileHash -LiteralPath $viewFile -Algorithm SHA256).Hash -cne $viewHash -or
        (Get-FileHash -LiteralPath $paletteFile -Algorithm SHA256).Hash -cne $paletteHash -or
        (Get-FileHash -LiteralPath $modelPath -Algorithm SHA256).Hash -cne $modelHash) {
        throw 'The editor replay changed the runtime artifacts, restored authored files, or verified package.'
    }

    [pscustomobject]@{
        Passed = $true
        PackageVersion = $receipt.PackageVersion
        PackageSHA256 = $receipt.PackageSHA256
        SdkVersion = $SdkVersion
        ValidResourceAndGeneratedProperty = $true
        ResourceTypeAndMissingKeyDiagnostics = $true
        StyleTemplateSetterDiagnosticAndRecovery = $true
        PeerMemberRenameDiagnostic = $true
        StockItemsAndUserMetadataPreserved = $true
        RuntimeOutputsUnchanged = $true
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'result.json')
    Get-Content -LiteralPath (Join-Path $run 'result.json')
} finally {
    Pop-Location
    foreach ($name in $settings.Keys) {
        $value = $previous[$name]
        if ($null -eq $value) { $value = [NullString]::Value }
        [Environment]::SetEnvironmentVariable($name, $value, 'Process')
    }
}

# The last replay deliberately breaks a peer property. Return success
# after the resulting diagnostic and unchanged output hashes pass.
exit 0
