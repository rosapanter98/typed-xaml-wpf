#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')
if (!$IsWindows) { throw 'The WPF quickstart verification requires Windows.' }
if (![IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$run = [IO.Path]::GetFullPath($OutputRoot)
$verifiedRoot = (Resolve-Path -LiteralPath $VerificationRoot).ProviderPath.TrimEnd('\', '/')
if ($run.StartsWith($verifiedRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Use an OutputRoot outside VerificationRoot.'
}
$verified = Get-Content -LiteralPath (Join-Path $verifiedRoot 'result.json') -Raw | ConvertFrom-Json
$packageId = 'TypedXaml.Wpf'
$version = [string]$verified.PackageVersion
$archive = [string]$verified.PackagePath
if ($verified.Passed -ne $true -or $verified.Published -ne $false -or
    $verified.PackageId -cne $packageId -or $verified.ProjectSettingsContract -cne 'TypedXaml' -or
    $version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or
    (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -cne $verified.PackageSHA256) {
    throw 'Expected a successful verification receipt for the unchanged Typed XAML development package.'
}

$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    $nuspec = $zip.GetEntry("$packageId.nuspec")
    if ($null -eq $nuspec) { throw 'The verified package is missing its NuGet manifest.' }
    $reader = [IO.StreamReader]::new($nuspec.Open())
    try { [xml]$manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
    $readmePath = [string]$manifest.package.metadata.readme
    $readmeEntries = @($zip.Entries | Where-Object FullName -CEQ $readmePath)
    if ($readmePath -cne 'README.md' -or $readmeEntries.Count -ne 1) {
        throw 'The NuGet manifest must declare one README.md at the archive root.'
    }
    $reader = [IO.StreamReader]::new($readmeEntries[0].Open())
    try { $readme = $reader.ReadToEnd() } finally { $reader.Dispose() }
} finally {
    $zip.Dispose()
}

function Read-QuickstartSnippet([string]$Markdown, [string]$Language, [string]$Source) {
    $fence = [regex]::Escape($Language)
    $block = [regex]::Match($Markdown, "(?ms)^~~~$fence\r?\n(?<code>.*?)^~~~[ \t]*\r?$")
    $code = $block.Groups['code'].Value
    if ([string]::IsNullOrWhiteSpace($code)) {
        throw "$Source must supply a nonempty $Language quickstart snippet."
    }
    return $code
}

$readmeSection = [regex]::Match($readme, '(?ms)^## Start with one typed view\r?\n.*?(?=^#{1,2} |\z)')
$xaml = Read-QuickstartSnippet $readmeSection.Value 'xml' 'The packaged README'
$code = Read-QuickstartSnippet $readmeSection.Value 'csharp' 'The packaged README'
$guide = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../docs/NativeDevelopment.md') -Raw
$guideSection = [regex]::Match($guide, '(?ms)^### Start with one typed view\r?\n.*?(?=^#{1,3} |\z)')
$guideXaml = Read-QuickstartSnippet $guideSection.Value 'xml' 'The development guide'
$guideCode = Read-QuickstartSnippet $guideSection.Value 'csharp' 'The development guide'
$lf = [string][char]10
$crlf = [string][char]13 + $lf
if ($xaml.Replace($crlf, $lf) -cne $guideXaml.Replace($crlf, $lf) -or
    $code.Replace($crlf, $lf) -cne $guideCode.Replace($crlf, $lf)) {
    throw 'The packaged README quickstart snippets differ from the development guide.'
}

$sdkVersion = '8.0.100'
$feed = Join-Path $run 'feed'
$packages = Join-Path $run 'packages'
$probe = Join-Path $run 'probe'
$temp = Join-Path $run 'tmp'
$cliHome = Join-Path $run 'cli'
New-Item -Path $feed, $packages, $probe, $temp, $cliHome -ItemType Directory | Out-Null
Copy-Item -LiteralPath $archive -Destination $feed
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../tests/NativeQuickstartSmoke/NativeQuickstartSmoke.csproj'),
    (Join-Path $PSScriptRoot '../tests/NativeQuickstartSmoke/Program.cs') -Destination $probe
@{ sdk = @{ version = $sdkVersion; rollForward = 'disable' } } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'global.json')
'<configuration><packageSources><clear /></packageSources><fallbackPackageFolders><clear /></fallbackPackageFolders></configuration>' |
    Set-Content -LiteralPath (Join-Path $run 'NuGet.Config')

$settings = @{
    DOTNET_CLI_HOME = $cliHome
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_NOLOGO = 'true'
    MSBUILDDISABLENODEREUSE = '1'
    NUGET_PACKAGES = $packages
    NUGET_HTTP_CACHE_PATH = Join-Path $run 'http-cache'
    NUGET_PLUGINS_CACHE_PATH = Join-Path $run 'plugin-cache'
    NUGET_SCRATCH = Join-Path $run 'nuget-scratch'
    TEMP = $temp
    TMP = $temp
}
$previous = @{}
foreach ($name in $settings.Keys) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }

function Invoke-QuickstartDotNet([string]$Step, [string[]]$Arguments, [switch]$ExpectFailure) {
    $log = Join-Path $run "$Step.log"
    $PSNativeCommandUseErrorActionPreference = $false
    & dotnet @Arguments *> $log
    if (($LASTEXITCODE -ne 0) -ne $ExpectFailure.IsPresent -or
        (Select-String -LiteralPath $log -Pattern 'warning (CS9057|CS8032|CS8784|CS8785|AD0001):' -Quiet)) {
        Get-Content -LiteralPath $log -Tail 30 | Write-Host
        throw "The quickstart $Step step returned an unexpected result. See $log."
    }
}

Push-Location $run
try {
    foreach ($name in $settings.Keys) { [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process') }
    Invoke-QuickstartDotNet 'sdk' @('--version')
    $actualSdk = (Get-Content -LiteralPath (Join-Path $run 'sdk.log') -Raw).Trim()
    if ($actualSdk -cne $sdkVersion) { throw "Expected SDK $sdkVersion, found $actualSdk." }

    Invoke-QuickstartDotNet 'new' @('new', 'wpf', '-n', 'NameDemo')
    Push-Location 'NameDemo'
    try {
        $project = (Resolve-Path -LiteralPath 'NameDemo.csproj').ProviderPath
        $template = Get-Content -LiteralPath $project -Raw
        Invoke-QuickstartDotNet 'add-package' @('add', 'package', $packageId, '--version', $version, '--no-restore')
        [xml]$withPackage = Get-Content -LiteralPath $project -Raw
        $references = @($withPackage.SelectNodes('/Project/ItemGroup/PackageReference'))
        if ($references.Count -ne 1 -or $references[0].GetAttribute('Include') -cne $packageId -or
            $references[0].GetAttribute('Version') -cne $version) {
            throw 'The quickstart must add only the verified package reference.'
        }
        $group = $references[0].ParentNode
        [void]$group.RemoveChild($references[0])
        if (!$group.HasChildNodes) { [void]$group.ParentNode.RemoveChild($group) }
        if ($withPackage.OuterXml -cne ([xml]$template).OuterXml) {
            throw 'The quickstart changed the stock WPF project outside the package reference.'
        }

        Invoke-QuickstartDotNet 'restore' @('restore', '--source', $feed)
        $package = $packageId.ToLowerInvariant()
        $cached = Join-Path $packages "$package/$version/$package.$version.nupkg"
        if ((Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -cne $verified.PackageSHA256) {
            throw 'The quickstart restored different package bytes.'
        }

        $view = Join-Path (Get-Location).ProviderPath 'MainWindow.xaml'
        [IO.File]::WriteAllText($view, $xaml)
        [IO.File]::WriteAllText((Join-Path (Get-Location).ProviderPath 'MainWindow.xaml.cs'), $code)
        Invoke-QuickstartDotNet 'build' @('build', '--no-restore', '--disable-build-servers', '-p:UseSharedCompilation=false')
        $prefix = 'Typed XAML (net8.0-windows)'
        if (Select-String -LiteralPath (Join-Path $run 'build.log') -SimpleMatch "$prefix prepared", "$prefix generated C#" -Quiet) {
            throw 'The default quickstart build printed opt-in generated file paths.'
        }
        Invoke-QuickstartDotNet 'inspect' @('build', '--no-restore', '--disable-build-servers', '-p:UseSharedCompilation=false', '-p:TypedXamlEmitGeneratedFiles=true')
        $publication = Read-WxsgPublication (Join-Path (Get-Location).ProviderPath 'obj/Debug/net8.0-windows/wxsg')
        $expectedPaths = @(
            foreach ($page in $publication.Document.SelectNodes('/NativeOutputs/Page')) {
                "$prefix prepared $($page.GetAttribute('OriginalPath')) -> $($page.GetAttribute('Path'))"
            }
            foreach ($source in $publication.Document.SelectNodes('/NativeOutputs/Source')) {
                "$prefix generated C# -> $($source.GetAttribute('Path'))"
            }
        )
        $reportedPaths = @(Get-Content -LiteralPath (Join-Path $run 'inspect.log') | ForEach-Object Trim |
            Where-Object { $_.StartsWith("$prefix prepared ") -or $_.StartsWith("$prefix generated C# ") })
        if ($expectedPaths.Count -lt 2 -or !$reportedPaths.Count -or
            (Compare-Object $expectedPaths $reportedPaths -CaseSensitive)) {
            throw 'Opt-in build output must identify every authored page, prepared XAML file and generated source in the active publication.'
        }
        $bin = Join-Path (Get-Location).ProviderPath 'bin/Debug/net8.0-windows'
        $dlls = @(Get-ChildItem -LiteralPath $bin -Filter '*.dll' -Recurse -File)
        $appAssembly = Join-Path $bin 'NameDemo.dll'
        if ($dlls.Count -ne 1 -or $dlls[0].FullName -cne $appAssembly) {
            throw 'The quickstart application must have no additional runtime DLLs.'
        }

        $probeProject = Join-Path $probe 'NativeQuickstartSmoke.csproj'
        Invoke-QuickstartDotNet 'build-probe' @('build', $probeProject, '--disable-build-servers', '-p:UseSharedCompilation=false')
        Invoke-QuickstartDotNet 'runtime' @((Join-Path $probe 'bin/Debug/net8.0-windows/NativeQuickstartSmoke.dll'), $appAssembly)
        $runtime = (Get-Content -LiteralPath (Join-Path $run 'runtime.log') -Raw).Trim()
        if ($runtime -cne 'Detached typed edit, writeback, and conditional label passed.') {
            throw 'The detached quickstart runtime did not report a successful binding check.'
        }

        $binding = 'tx:Bind Name'
        $location = @(Select-String -LiteralPath $view -SimpleMatch $binding)
        if ($location.Count -ne 1 -or [regex]::Matches($xaml, [regex]::Escape($binding)).Count -ne 1) {
            throw 'Expected one documented Name binding for the typo check.'
        }
        try {
            [IO.File]::WriteAllText($view, $xaml.Replace($binding, 'tx:Bind Naem'))
            Invoke-QuickstartDotNet 'typo' @('build', '--no-restore', '--disable-build-servers', '-p:UseSharedCompilation=false') -ExpectFailure
        } finally {
            [IO.File]::WriteAllText($view, $xaml)
        }

        $errors = @(Get-Content -LiteralPath (Join-Path $run 'typo.log') |
            Where-Object { $_ -match '\berror (?:[A-Z]+\d+:|:)' } | ForEach-Object Trim | Sort-Object -Unique)
        $expected = [regex]::Escape($view) + "\($($location[0].LineNumber),[1-9]\d*\): error TX0215:.*\bNaem\b"
        if ($errors.Count -ne 1 -or $errors[0] -notmatch $expected) {
            $errors | Write-Host
            throw 'The misspelled binding did not report TX0215 at the authored XAML line.'
        }
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -cne $verified.PackageSHA256) {
            throw 'The verified package archive changed during the quickstart smoke.'
        }
    } finally {
        Pop-Location
    }

    [pscustomobject]@{
        Passed = $true
        PackageId = $packageId
        PackageVersion = $version
        PackageSHA256 = $verified.PackageSHA256
        SdkVersion = $actualSdk
        PackageReadme = $readmePath
        DeveloperGuideSnippetsMatch = $true
        ProjectOnlyAddsPackageReference = $true
        InspectedOutputPaths = $reportedPaths.Count
        AddedRuntimeDlls = 0
        Runtime = $runtime
        TypoDiagnostic = $errors[0]
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'result.json')
    Get-Content -LiteralPath (Join-Path $run 'result.json')
} finally {
    Pop-Location
    foreach ($name in $settings.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
}

# The documented typo must fail to build. Return success after verification and cleanup.
exit 0
