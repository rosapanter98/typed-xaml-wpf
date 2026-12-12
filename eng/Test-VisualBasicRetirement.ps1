#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false # The unsupported configurations must fail.
if (-not $IsWindows) { throw 'The WPF package checks require Windows.' }
if (![IO.Path]::IsPathFullyQualified($OutputRoot)) { throw 'OutputRoot must be an absolute path.' }
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
if (Test-Path -LiteralPath $OutputRoot) { throw 'Use a fresh OutputRoot.' }
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')

$receipt = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
$packageId = Get-WxsgVerifiedPackageId $receipt
$version = [string]$receipt.PackageVersion
if ($receipt.Passed -ne $true -or $packageId -cne 'TypedXaml.Wpf' -or
    $version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') {
    throw 'A successful TypedXaml.Wpf package verification is required.'
}
$archive = [IO.Path]::GetFullPath([string]$receipt.PackagePath)
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
if ($hash -cne $receipt.PackageSHA256) { throw 'The archive differs from the verified package.' }

$sdk = '8.0.100'
$framework = 'net8.0-windows'
$source = Join-Path $OutputRoot 'sample'
$packages = Join-Path $OutputRoot 'packages'
$temp = Join-Path $OutputRoot 'tmp'
New-Item -ItemType Directory -Path $source,$packages,$temp | Out-Null
$project = Join-Path $source 'Editor.vbproj'
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>$framework</TargetFramework>
    <UseWPF>true</UseWPF>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="$packageId" Version="$version" PrivateAssets="all" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath $project
@"
<Window x:Class="Editor" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Button x:Name="SaveButton" />
</Window>
"@ | Set-Content -LiteralPath (Join-Path $source 'Editor.xaml')
@"
Partial Public Class Editor
    Public Sub New()
        InitializeComponent()
        SaveButton.Content = "Save"
    End Sub
End Class
"@ | Set-Content -LiteralPath (Join-Path $source 'Editor.xaml.vb')
@{ sdk = @{ version = $sdk; rollForward = 'disable' } } | ConvertTo-Json |
    Set-Content -LiteralPath (Join-Path $source 'global.json')

$settings = @{
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_CLI_HOME = (Join-Path $OutputRoot 'cli-home')
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    TEMP = $temp
    TMP = $temp
}
$previous = @{}
foreach ($name in $settings.Keys) {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
}
Push-Location -LiteralPath $source
try {
    $actualSdk = (& dotnet --version | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $actualSdk -cne $sdk) { throw "Expected SDK $sdk, got $actualSdk." }

    $feed = Split-Path -LiteralPath $archive
    & dotnet restore $project --source $feed --packages $packages -p:NuGetAudit=false `
        -p:RestoreFallbackFolders= -p:RestoreAdditionalProjectFallbackFolders= -p:RestoreAdditionalProjectSources=
    if ($LASTEXITCODE -ne 0) { throw 'Could not restore the verified package.' }

    $cachedId = $packageId.ToLowerInvariant()
    $cachedVersion = $version.ToLowerInvariant()
    $cached = Join-Path $packages "$cachedId/$cachedVersion/$cachedId.$cachedVersion.nupkg"
    if ((Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -cne $hash) {
        throw 'The restored package differs from the verified archive.'
    }

    $build = @('build', $project, '--no-restore', '--disable-build-servers', '-p:UseSharedCompilation=false')
    foreach ($mode in 'Default','SourceGen') {
        $options = if ($mode -eq 'SourceGen') {
            '-p:TypedXamlEnabled=true', '-p:TypedXamlBackend=SourceGen', '-p:TypedXamlTargetLanguage=VisualBasic'
        }
        $log = Join-Path $OutputRoot "$mode.log"
        & dotnet @build @options *> $log
        if ($LASTEXITCODE -eq 0 -or !(Select-String -LiteralPath $log -Pattern 'TX0318.*0\.7\.x' -Quiet) -or
            (Select-String -LiteralPath $log -SimpleMatch 'TX0317' -Quiet)) {
            Get-Content -LiteralPath $log -Tail 20 | Write-Host
            throw "Expected the Visual Basic migration error for $mode."
        }
    }

    # A solution-wide package reference can opt out in its VB project and keep WPF-generated code.
    & dotnet @build -p:TypedXamlEnabled=false
    if ($LASTEXITCODE -ne 0) { throw 'Stock Visual Basic WPF compilation failed after disabling Typed XAML.' }

    $result = [pscustomobject]@{
        Passed = $true; PackageId = $packageId; PackageVersion = $version; PackageSHA256 = $hash
        SdkVersion = $actualSdk; TargetFramework = $framework
    }
    $result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    Write-Host "Visual Basic migration and stock WPF opt-out passed on SDK $actualSdk ($framework)."
}
finally {
    Pop-Location
    foreach ($name in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
    }
}
