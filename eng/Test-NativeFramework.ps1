#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [ValidatePattern('^1[01]\.0\.\d+$')][string]$SdkVersion,
    [string]$MSBuildPath
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'The .NET Framework WPF smoke requires Windows.' }
if (![IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh, absolute OutputRoot.'
}
$run = [IO.Path]::GetFullPath($OutputRoot)
$verifiedRoot = (Resolve-Path -LiteralPath $VerificationRoot).ProviderPath.TrimEnd('\', '/')
if ($run.StartsWith($verifiedRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Use an OutputRoot outside VerificationRoot.'
}

$verified = Get-Content -LiteralPath (Join-Path $verifiedRoot 'result.json') -Raw | ConvertFrom-Json
$version = [string]$verified.PackageVersion
$archive = [string]$verified.PackagePath
if ($verified.Passed -ne $true -or $verified.PackageId -cne 'TypedXaml.Wpf' -or
    $version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or
    (Get-FileHash -LiteralPath $archive).Hash -cne $verified.PackageSHA256) {
    throw 'Expected the original verified TypedXaml.Wpf package.'
}

$packages = Join-Path $run 'packages'
$temp = Join-Path $run 'tmp'
$source = Join-Path $run 'source'
New-Item -ItemType Directory -Path $packages,$temp,$source | Out-Null
$fixtureFiles = @('NativeFrameworkSmoke.csproj','Program.cs','Editor.xaml')
$checkNumbers = [version]($version.Split('-')[0]) -ge [version]'3.5.0'
if ($checkNumbers) { $fixtureFiles += 'NumberEditor.xaml','NumberEditor.xaml.cs' }
$checkMessages = [version]($version.Split('-')[0]) -ge [version]'3.7.0'
if ($checkMessages) { $fixtureFiles += 'LocalizedLabel.xaml','LocalizedLabel.xaml.cs' }
foreach ($file in $fixtureFiles) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "../tests/NativeFrameworkSmoke/$file") -Destination $source
}
$sdkPolicy = if ($SdkVersion) {
    @{ version = $SdkVersion; rollForward = 'disable' }
} else {
    @{ version = '10.0.100'; rollForward = 'major'; allowPrerelease = $false }
}
@{ sdk = $sdkPolicy } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'global.json')

# The SDK restores its build-only reference assemblies when no net481 targeting pack is installed.
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
$config = Join-Path $run 'NuGet.Config'
Write-WpfConsumerConfig $config (Split-Path -LiteralPath $archive) $verified.PackageId @('Microsoft.NETFramework.ReferenceAssemblies*')

$settings = @{
    DOTNET_CLI_HOME = Join-Path $run 'home'
    DOTNET_NOLOGO = 'true'
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    NUGET_PACKAGES = $packages
    NUGET_HTTP_CACHE_PATH = Join-Path $run 'http-cache'
    NUGET_SCRATCH = Join-Path $run 'nuget-scratch'
    TEMP = $temp
    TMP = $temp
}
$previous = @{}
Push-Location -LiteralPath $source
try {
    foreach ($name in $settings.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
    }
    $sdk = (& dotnet --version | Out-String).Trim()
    if ($LASTEXITCODE -or $sdk -notmatch '^1[01]\.0\.\d+$' -or ($SdkVersion -and $sdk -cne $SdkVersion)) {
        throw "Expected a compatible .NET 10 or 11 SDK, found $sdk."
    }

    & dotnet restore --configfile $config "-p:PackageUnderTest=$version" -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw 'Could not restore the net481 WPF consumer.' }
    $id = 'typedxaml.wpf'
    $cached = Join-Path $packages "$id/$version/$id.$version.nupkg"
    if ((Get-FileHash -LiteralPath $cached).Hash -cne $verified.PackageSHA256) {
        throw 'The restored package differs from the verified package.'
    }

    $editor = $null
    if ($MSBuildPath) {
        # Use the same reference resolution as the Visual Studio XAML editor.
        $references = & $MSBuildPath NativeFrameworkSmoke.csproj -nologo -v:quiet -nr:false `
            "-p:PackageUnderTest=$version" -p:DesignTimeBuild=true -p:SkipCompilerExecution=true `
            -t:ResolveAssemblyReferences '-getItem:ReferencePath,ReferenceCopyLocalPaths' `
            '-getProperty:MSBuildVersion,MSBuildRuntimeType,NETCoreSdkVersion,TargetFramework'
        if ($LASTEXITCODE) { throw "Desktop design-time reference resolution failed. $references" }
        $resolved = ($references -join [Environment]::NewLine) | ConvertFrom-Json
        $editor = $resolved.Properties
        $schema = 'TypedXaml.Wpf.DesignTime'
        $expected = Join-Path $packages "$id/$version/tools/design-time/net48/$schema.dll"
        $schemaReferences = @($resolved.Items.ReferencePath | Where-Object Filename -eq $schema)
        if ($editor.MSBuildRuntimeType -ne 'Full' -or $editor.NETCoreSdkVersion -ne $sdk -or
            $editor.TargetFramework -ne 'net481' -or $schemaReferences.Count -ne 1 -or
            $schemaReferences[0].FullPath -ine $expected -or
            !(Test-Path -LiteralPath ([IO.Path]::ChangeExtension($expected, '.xml')) -PathType Leaf) -or
            @($resolved.Items.ReferenceCopyLocalPaths | Where-Object Filename -eq $schema).Count) {
            throw 'The desktop editor must resolve only the packaged .NET Framework schema and exclude it from Copy Local.'
        }
    }

    & dotnet build -c Release --no-restore --disable-build-servers "-p:PackageUnderTest=$version" -p:UseSharedCompilation=false
    if ($LASTEXITCODE) { throw 'Could not build the net481 WPF consumer.' }
    $bin = Join-Path $source 'bin/Release/net481'
    $dlls = @(Get-ChildItem -LiteralPath $bin -Filter '*.dll' -File -Recurse)
    if ($dlls.Count) { throw "Unexpected runtime DLLs in the net481 application: $($dlls.Name -join ', ')" }
    $runtime = @(& (Join-Path $bin 'NativeFrameworkSmoke.exe'))
    $expected = 'Detached net481 binding and guarded async save passed.'
    if ($checkMessages) { $expected = "Formatted net481 localized messages passed.`n$expected" }
    if ($checkNumbers) { $expected = "Formatted net481 numeric edits passed.`n$expected" }
    if ($LASTEXITCODE -or ($runtime -join "`n") -cne $expected) {
        throw 'The net481 runtime checks failed or returned incomplete results.'
    }

    [pscustomobject]@{
        Passed = $true; PackageId = $verified.PackageId; PackageVersion = $version; PackageSHA256 = $verified.PackageSHA256
        DesktopDesignTime = $editor
        SdkVersion = $sdk; TargetFramework = 'net481'; RuntimeDlls = $dlls.Count; Runtime = $runtime[-1]
        FormattedNumericEditing = $checkNumbers
        FormattedMessages = $checkMessages
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'result.json')
    Write-Host $runtime
} finally {
    Pop-Location
    foreach ($name in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
    }
}
