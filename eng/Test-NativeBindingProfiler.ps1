#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
$verified = Get-Content (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
$packageId = Get-WxsgVerifiedPackageId $verified
if (!$IsWindows -or !$verified.Passed -or $verified.Published -or
    $verified.PackageVersion -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or
    (Get-FileHash -LiteralPath $verified.PackagePath).Hash -cne $verified.PackageSHA256) {
    throw 'Use a verified local Typed XAML package on Windows.'
}
if (![IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute output path.'
}
$run = [IO.Path]::GetFullPath($OutputRoot)
$name = 'NativeBindingProfilerSmoke'
$source = Join-Path $run 'source'
$project = Join-Path $source "$name.csproj"
New-Item -ItemType Directory -Path $source,"$run/tmp","$run/home","$run/feed" | Out-Null
foreach ($file in "$name.csproj",'Program.cs','ProbeView.xaml') {
    Copy-Item -LiteralPath "$PSScriptRoot/../tests/$name/$file" -Destination $source
}
Copy-Item -LiteralPath "$PSScriptRoot/../global.json" -Destination $source
Copy-Item -LiteralPath $verified.PackagePath -Destination "$run/feed"
Write-WpfConsumerConfig "$source/NuGet.Config" "$run/feed" $packageId @('Microsoft.NETCore.App.Ref', 'Microsoft.WindowsDesktop.App.Ref')

$settings = @{
    DOTNET_CLI_HOME = "$run/home"; DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'; DOTNET_NOLOGO = 'true'; DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    MSBUILDDISABLENODEREUSE = '1'; TEMP = "$run/tmp"; TMP = "$run/tmp"
    NUGET_PACKAGES = "$run/packages"; NUGET_HTTP_CACHE_PATH = "$run/http"
    NUGET_SCRATCH = "$run/scratch"; NUGET_PLUGINS_CACHE_PATH = "$run/plugins"
    WxsgPackageVersion = [string]$verified.PackageVersion; WxsgPackageId = $packageId
}
$previous = @{}
try {
    foreach ($key in $settings.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
        [Environment]::SetEnvironmentVariable($key, $settings[$key], 'Process')
    }
    $sourceText = [IO.File]::ReadAllText("$source/ProbeView.xaml").Replace("`r`n", "`n").Replace("`r", "`n")
    $sourceHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($sourceText))).ToLowerInvariant()
    $cases = @(
        @{ Label = 'enabled'; Config = 'Debug'; Flags = @('-p:TypedXamlBindingProfiler=true'); Report = 'bindings.json' }
        @{ Label = 'queued'; Config = 'Debug'; Flags = @('-p:TypedXamlBindingProfiler=true', '-p:TypedXamlSharedDispatcherQueue=true'); Report = 'queued.json' }
        @{ Label = 'default'; Config = 'Debug'; Flags = @() }
        @{ Label = 'release'; Config = 'Release'; Flags = @('-p:TypedXamlBindingProfiler=true', '-p:DefineConstants=DEBUG') }
    )
    foreach ($case in $cases) {
        $artifacts = Join-Path $run $case.Label
        $config = $case.Config
        $flags = $case.Flags
        & dotnet build $project -c $config --artifacts-path $artifacts --disable-build-servers --nologo -v:q @flags
        if ($LASTEXITCODE) { throw "$($case.Label) fixture did not compile." }
        $id = $packageId.ToLowerInvariant()
        $version = $verified.PackageVersion.ToLowerInvariant()
        if ((Get-FileHash "$run/packages/$id/$version/$id.$version.nupkg").Hash -cne $verified.PackageSHA256) {
            throw 'The app restored a different package.'
        }
        $app = "$artifacts/bin/$name/$config/$name.dll"
        $mode = if ($case.Report) { 'enabled' } else { 'disabled' }
        if (!$case.Report) {
            $generated = Get-ChildItem -LiteralPath "$artifacts/obj/$name/$config/wxsg" -Filter '*.g.cs' -Recurse
            if (!$generated -or (Select-String -LiteralPath $generated.FullName -SimpleMatch 'Diagnostics.BindingProfiler',
                    'partial class BindingProfiler','__txSample' -Quiet)) {
                throw "$($case.Label) emitted profiler code or had no generated source."
            }
        }
        & dotnet $app $mode "$run/$($case.Report)"
        if ($LASTEXITCODE) { throw "$($case.Label) runtime profiler checks failed." }
        if ($case.Report) {
            $capture = Get-Content -LiteralPath "$run/$($case.Report)" -Raw | ConvertFrom-Json
            if (!$capture.bindings -or @($capture.bindings | Where-Object { $_.documentHash -cne $sourceHash }).Count) {
                throw "$($case.Label) profile does not match the authored XAML."
            }
            if ($case.Label -eq 'enabled') { $baseline = $capture.bindings.siteId }
            elseif (Compare-Object $baseline $capture.bindings.siteId) {
                throw 'Enabling the shared queue changed the identity of a binding.'
            }
        }
    }
    $scenarios = $cases.Label
    if ([version]($verified.PackageVersion.Split('-')[0]) -ge [version]'3.10.0') {
        # A selected page can have a named control and no generated binding file.
        # Compile and execute the same call the editor puts in Watch.
        $staticSource = New-Item -ItemType Directory -Path "$run/static-source"
        Copy-Item -LiteralPath $project,"$source/NuGet.Config","$source/global.json" -Destination $staticSource.FullName
        @'
<UserControl x:Class="ProfileProbe.ProbeView"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:tx="urn:typed-xaml">
    <Button x:Name="Save" IsEnabled="False" Content="private-value" />
</UserControl>
'@ | Set-Content -LiteralPath "$run/static-source/ProbeView.xaml"
        @'
namespace ProfileProbe;

public partial class ProbeView : System.Windows.Controls.UserControl
{
    [STAThread]
    public static int Main()
    {
        var view = new ProbeView();
        view.InitializeComponent();
        var state = global::TypedXaml.Wpf.Diagnostics.BindingProfiler.Describe(
            view.Save, global::System.Windows.UIElement.IsEnabledProperty);
        return state.Contains("Save.IsEnabled = false") && !state.Contains("private-value") ? 0 : 1;
    }
}
'@ | Set-Content -LiteralPath "$run/static-source/Program.cs"
        & dotnet build "$run/static-source/$name.csproj" -c Debug --artifacts-path "$run/static" --disable-build-servers --nologo -v:q -p:TypedXamlBindingProfiler=true
        if ($LASTEXITCODE) { throw 'A selected page with no bindings could not compile the Watch expression.' }
        & dotnet "$run/static/bin/$name/debug/$name.dll"
        if ($LASTEXITCODE) { throw 'A static named control did not report its disabled state.' }
        $scenarios += 'static'
    }
    [pscustomobject]@{
        Passed = $true; PackageVersion = $verified.PackageVersion; PackageSHA256 = $verified.PackageSHA256
        Scenarios = $scenarios; Report = "$run/bindings.json"
    } | ConvertTo-Json | Set-Content "$run/result.json"
    Get-Content "$run/result.json"
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key], 'Process') }
}
