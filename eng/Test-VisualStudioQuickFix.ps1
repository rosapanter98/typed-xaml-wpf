#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputRoot,
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$')][string]$PackageVersion
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'The Visual Studio quick fix smoke requires Windows.' }
if (![IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh, absolute OutputRoot.'
}
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$msbuild = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\amd64\MSBuild.exe' | Select-Object -First 1
if (!$msbuild) { throw 'Visual Studio desktop MSBuild was not found.' }
$build = Join-Path $OutputRoot 'build'
$temp = Join-Path $OutputRoot 'tmp'
$cliHome = Join-Path $OutputRoot 'cli'
New-Item -ItemType Directory -Path $temp,$cliHome | Out-Null
$environment = @{
    DOTNET_CLI_HOME = $cliHome
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = 'true'
    DOTNET_NOLOGO = 'true'
    MSBUILDDISABLENODEREUSE = '1'
    TEMP = $temp
    TMP = $temp
    NUGET_PACKAGES = (Join-Path $OutputRoot 'packages')
    NUGET_HTTP_CACHE_PATH = (Join-Path $OutputRoot 'http-cache')
    NUGET_PLUGINS_CACHE_PATH = (Join-Path $OutputRoot 'plugin-cache')
    NUGET_SCRATCH = (Join-Path $OutputRoot 'nuget-scratch')
}
$previous = @{}
$extensionProject = 'src/TypedXaml.Wpf.VisualStudio/TypedXaml.Wpf.VisualStudio.csproj'
# Match a local Test-Native candidate without editing the repository release version.
$versionOverride = @()
if ($PackageVersion) { $versionOverride += "-p:WxsgReleaseVersion=$PackageVersion" }
$versionQuery = @($extensionProject,'-nologo','-nr:false','-v:q',
    '-getProperty:PackageVersion','-getTargetResult:GetVsixVersion')

function Assert-EditorCapabilities([string]$Config, [string]$Phase) {
    # The VSIX reads GlobalOptions. A per-file entry must not satisfy the contract.
    $globalLines = ($Config -split '(?m)^\[', 2)[0] -split '\r?\n'
    if (!($globalLines -match '^is_global\s*=\s*true\s*$')) {
        throw "The $Phase editorconfig must be global."
    }
    foreach ($name in '_TypedXamlSupportsSelectionShorthand', '_TypedXamlSupportsForms',
        '_TypedXamlSupportsAdvancedForms', '_TypedXamlSupportsCollectionViews', '_TypedXamlSupportsCollections25',
        '_TypedXamlSupportsColumnEditors', '_TypedXamlSupportsEditableColumns', '_TypedXamlSupportsButtonStyles',
        '_TypedXamlSupportsGrid34', '_TypedXamlSupportsGrid35', '_TypedXamlSupportsEditor36',
        '_TypedXamlSupportsGrid37', '_TypedXamlSupportsEditor37',
        '_TypedXamlSupportsGrid38', '_TypedXamlSupportsEditor38',
        '_TypedXamlSupportsGrid39', '_TypedXamlSupportsEditor39', '_TypedXamlSupportsEditor310') {
        $entries = @($globalLines -match "^build_property\.$name\s*=")
        if ($entries.Count -ne 1 -or $entries[0] -notmatch '=\s*true\s*$') {
            throw "Expected one global build_property.$name = true in the $Phase editorconfig."
        }
    }
}

Push-Location $repo
try {
    foreach ($name in $environment.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,$environment[$name],'Process')
    }

    $versionLog = Join-Path $OutputRoot 'vsix-version.log'
    & $msbuild @versionQuery @versionOverride > $versionLog
    if ($LASTEXITCODE -ne 0) { throw "Could not resolve the VSIX version. See $versionLog." }
    $version = Get-Content -LiteralPath $versionLog -Raw | ConvertFrom-Json
    $resolvedVersion = [string]$version.Properties.PackageVersion
    $expectedIdentity = [string]$version.TargetResults.GetVsixVersion.Items[0].Identity
    if (!$resolvedVersion -or !$expectedIdentity) { throw 'MSBuild did not return both package and VSIX versions.' }
    if ($PackageVersion -and $resolvedVersion -cne $PackageVersion) {
        throw "Expected package version $PackageVersion, but MSBuild resolved $resolvedVersion."
    }
    if ($resolvedVersion -match '^\d+\.\d+\.\d+$' -and $expectedIdentity -cne "$resolvedVersion.40000") {
        throw "Expected stable VSIX identity $resolvedVersion.40000, got $expectedIdentity."
    }

    # Verify upgrade order, including the boundary between prerelease stages and
    # the previously built three-part identity.
    $previousIdentity = [version]'0.2.0'
    $versions = @('0.2.0-alpha','0.2.0-alpha.0','0.2.0-alpha.9998',
        '0.2.0-beta','0.2.0-preview','0.2.0-rc','0.2.0-rc.9998','0.2.0','0.2.1-alpha')
    foreach ($prerelease in $versions) {
        $caseLog = Join-Path $OutputRoot "vsix-version-$prerelease.log"
        & $msbuild @versionQuery "-p:PackageVersion=$prerelease" > $caseLog
        if ($LASTEXITCODE -ne 0) { throw "Could not convert $prerelease. See $caseLog." }
        $case = Get-Content -LiteralPath $caseLog -Raw | ConvertFrom-Json
        $identity = [version]$case.TargetResults.GetVsixVersion.Items[0].Identity
        if ($identity.Revision -lt 0 -or $identity -le $previousIdentity) {
            throw "VSIX version $identity for $prerelease does not sort after $previousIdentity."
        }
        $previousIdentity = $identity
    }

    $log = Join-Path $OutputRoot 'build-vsix.log'
    $project = 'tests/VisualStudioQuickFixSmoke/VisualStudioQuickFixSmoke.csproj'
    $arguments = @($project,'-restore','-t:Build','-m:1','-nr:false','-nologo',
        '-p:Configuration=Release','-p:UseArtifactsOutput=true',"-p:ArtifactsPath=$build",
        '-p:UseSharedCompilation=false','-p:DeployExtension=false')
    & $msbuild @arguments @versionOverride *> $log
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $log -Tail 40 | Write-Host
        throw "The Visual Studio quick fix build failed. See $log."
    }

    $archive = Join-Path $build 'bin/TypedXaml.Wpf.VisualStudio/release/TypedXaml.Wpf.VisualStudio.vsix'
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $required = @('extension.vsixmanifest','[Content_Types].xml','TypedXaml.Wpf.VisualStudio.dll',
            'TypedXaml.Wpf.Core.VisualStudio.dll','XamlToCSharpGenerator.Compiler.VisualStudio.dll','XamlToCSharpGenerator.Core.VisualStudio.dll',
            'XamlToCSharpGenerator.ExpressionSemantics.VisualStudio.dll','XamlToCSharpGenerator.Framework.Abstractions.VisualStudio.dll',
            'XamlToCSharpGenerator.MiniLanguageParsing.VisualStudio.dll','System.Text.Json.dll','System.Text.Encodings.Web.dll',
            'Microsoft.Bcl.AsyncInterfaces.dll','LICENSE','package-icon.png','notices/LICENSE')
        foreach ($name in $required) {
            $entry = $zip.GetEntry($name)
            if ($null -eq $entry) { throw "The VSIX is missing $name." }
            if ($name -clike '*.VisualStudio.dll') {
                $payload = Join-Path $temp $name
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $payload)
                if ([Reflection.AssemblyName]::GetAssemblyName($payload).Name -cne [IO.Path]::GetFileNameWithoutExtension($name)) {
                    throw "The VSIX contains a shared compiler assembly under the isolated file name $name."
                }
            }
        }
        $hostFiles = @($zip.Entries | Where-Object {
            $_.Name -match '^Microsoft\.(?:CodeAnalysis|VisualStudio)(?:\..+)?\.dll$' -or
            $_.Name -match '^(?:XamlToCSharpGenerator|TypedXaml\.Wpf\.Core)\..*(?<!\.VisualStudio)\.dll$'
        })
        if ($hostFiles.Count -gt 0) {
            throw "The VSIX contains host or app build binaries. $($hostFiles.FullName -join ', ')"
        }

        $reader = [IO.StreamReader]::new($zip.GetEntry('extension.vsixmanifest').Open())
        try { [xml]$manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $identity = $manifest.PackageManifest.Metadata.Identity
        $vsixVersion = [string]$identity.Version
        if ($identity.Id -cne 'TypedXaml.Wpf.VisualStudio' -or $vsixVersion -cne $expectedIdentity) {
            throw "The VSIX archive identity did not match the computed $expectedIdentity for $resolvedVersion."
        }
        $metadata = $manifest.PackageManifest.Metadata
        if ($identity.Publisher -cne 'rosapanter98' -or $metadata.License -cne 'LICENSE' -or
            $metadata.MoreInfo -cne 'https://github.com/rosapanter98/typed-xaml-wpf' -or
            !$metadata.DisplayName -or !$metadata.Description -or !$metadata.Tags) {
            throw 'The packaged VSIX is missing its publisher, project link, license or listing details.'
        }
        $assets = @($manifest.PackageManifest.Assets.Asset)
        $targets = @($manifest.PackageManifest.Installation.InstallationTarget)
        $editor = @($manifest.PackageManifest.Prerequisites.Prerequisite | Where-Object Id -ceq 'Microsoft.VisualStudio.Component.CoreEditor')
        $framework = @($manifest.PackageManifest.Dependencies.Dependency | Where-Object Id -ceq 'Microsoft.Framework.NDP')
        if ($assets.Count -ne 1 -or $assets[0].Type -cne 'Microsoft.VisualStudio.MefComponent' -or
            $assets[0].Path -cne 'TypedXaml.Wpf.VisualStudio.dll' -or $targets.Count -ne 2 -or
            $editor.Count -ne 1 -or $editor[0].Version -cne '[17.8,)' -or
            $framework.Count -ne 1 -or $framework[0].Version -cne '[4.8,)' -or
            @($targets | Where-Object Id -cne 'Microsoft.VisualStudio.Community').Count -ne 0 -or
            @($targets | Where-Object Version -cne '[17.8,19.0)').Count -ne 0 -or
            (($targets.ProductArchitecture | Sort-Object) -join ',') -cne 'amd64,arm64') {
            throw 'The VSIX does not register its XAML editor component with the expected Visual Studio targets.'
        }
    } finally { $zip.Dispose() }

    $probe = Join-Path $build 'bin/VisualStudioQuickFixSmoke/release/VisualStudioQuickFixSmoke.exe'
    $probeLog = Join-Path $OutputRoot 'editor-probe.log'
    $analyzer = Join-Path $build 'bin/TypedXaml.Wpf.Generator/release/TypedXaml.Wpf.Generator.dll'
    & $probe $analyzer *> $probeLog
    if ($LASTEXITCODE -ne 0 -or
        !(Select-String -LiteralPath $probeLog -Pattern '^Visual Studio quick-fix smoke passed\.$' -CaseSensitive -Quiet)) {
        Get-Content -LiteralPath $probeLog -Tail 35 | Write-Host
        throw "The headless Roslyn workspace probe failed. See $probeLog."
    }
    Get-Content -LiteralPath $probeLog | Write-Host

    $taskBuild = Join-Path $OutputRoot 'selection-task'
    $taskProject = 'src/TypedXaml.Wpf.Build.Tasks/TypedXaml.Wpf.Build.Tasks.csproj'
    $taskLog = Join-Path $OutputRoot 'build-selection-task.log'
    & dotnet build $taskProject -c Release -f net8.0 --artifacts-path $taskBuild --disable-build-servers -m:1 -nr:false -p:UseSharedCompilation=false *> $taskLog
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $taskLog -Tail 35 | Write-Host
        throw "The Native design-time selection task did not build. See $taskLog."
    }
    $tasks = @(Get-ChildItem -LiteralPath (Join-Path $taskBuild 'bin') -Recurse -File -Filter 'TypedXaml.Wpf.Build.Tasks.dll')
    if ($tasks.Count -ne 1) { throw 'Expected one .NET 8 Native selection task.' }

    $fixture = Join-Path $OutputRoot 'design-time fixture'
    New-Item -ItemType Directory -Path $fixture | Out-Null
    $fixtureProject = Join-Path $fixture 'DesignTime.csproj'
    Copy-Item -LiteralPath 'tests/VisualStudioQuickFixSmoke/DesignTime.proj' -Destination $fixtureProject
    foreach ($name in 'Eligible','OptedOut','AnalyzerInput','ExplicitSelected') {
        $view = [IO.File]::ReadAllText((Join-Path $repo 'tests/WpfMigrationSmoke/Editor.xaml'))
        [IO.File]::WriteAllText((Join-Path $fixture "$name.xaml"),$view.Replace('WpfMigrationSmoke.Editor',"WpfMigrationSmoke.$name"))
    }
    [IO.File]::WriteAllText((Join-Path $fixture 'StockDictionary.xaml'), @(
        '<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" />'
    ) -join "`n")
    $nativeTargets = (Resolve-Path -LiteralPath 'src/TypedXaml.Wpf.Build/buildTransitive/TypedXaml.Wpf.Build.Native.targets').Path
    $metadataLog = Join-Path $OutputRoot 'design-time-msbuild.json'
    $arguments = @('msbuild',$fixtureProject,'-t:GenerateMSBuildEditorConfigFile','-nologo','-v:q','-nr:false',
        '-p:TargetFramework=net8.0-windows','-p:DesignTimeBuild=true','-p:SkipCompilerExecution=true',
        "-p:SelectionTaskPath=$($tasks[0].FullName)","-p:NativeTargetsPath=$nativeTargets",
        '-p:BuildingInsideVisualStudio=true','-getItem:Page,AdditionalFiles,_TypedXamlMigrationContext,None',
        '-getProperty:GeneratedMSBuildEditorConfigFile')
    & dotnet @arguments *> $metadataLog
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $metadataLog -Tail 30 | Write-Host
        throw 'The Native target could not generate the editor metadata.'
    }
    $metadata = Get-Content -LiteralPath $metadataLog -Raw | ConvertFrom-Json
    $pages = @($metadata.Items.Page)
    $additional = @($metadata.Items.AdditionalFiles)
    $previewPath = Join-Path $fixture 'obj/wxsg/designer/DesignTime.preview.xaml'
    $preview = @($metadata.Items.None | Where-Object FullPath -eq $previewPath)
    if ($preview.Count -ne 1 -or $preview[0].SubType -cne 'Designer' -or $preview[0].Visible -ne 'false' -or
        $preview[0].CopyToOutputDirectory -ne 'Never' -or $preview[0].CopyToPublishDirectory -ne 'Never' -or
        $preview[0].Pack -ne 'false' -or @($pages + $additional | Where-Object FullPath -eq $previewPath).Count) {
        throw 'The generated Designer snapshot must stay a hidden project item outside app compilation and publishing.'
    }
    $candidate = @($additional | Where-Object SourceItemGroup -ceq 'TypedXamlMigrationPage')
    $external = @($additional | Where-Object Filename -ceq 'AnalyzerInput')
    $dictionary = @($additional | Where-Object SourceItemGroup -ceq 'TypedXamlMigrationResourceDictionary')
    if ($pages.Count -ne 4 -or $dictionary.Count -ne 1 -or $dictionary[0].Filename -cne 'StockDictionary' -or
        $candidate.Count -ne 1 -or $candidate[0].Filename -cne 'Eligible' -or
        $candidate[0].TargetPath.Replace('\','/') -cne 'Views/Eligible.xaml' -or $external.Count -ne 1 -or
        $external[0].VendorMetadata -cne 'preserved' -or $external[0].SourceItemGroup -or
        $external[0].TargetPath -cne 'Vendor/AnalyzerInput.data' -or
        $additional.Count -ne 4 -or
        @($metadata.Items._TypedXamlMigrationContext | Where-Object {
            $_.Filename -ceq 'AnalyzerInput' -and $_.SourceItemGroup -ceq 'TypedXamlMigrationPage' -and
            $_.TargetPath.Replace('\','/') -ceq 'Views/LinkedAnalyzerInput.xaml'
        }).Count -ne 1) {
        throw 'The design-time target changed stock Page membership, ignored opt-outs, or replaced analyzer metadata.'
    }
    $configPath = $metadata.Properties.GeneratedMSBuildEditorConfigFile
    if (![IO.Path]::IsPathFullyQualified($configPath)) { $configPath = Join-Path $fixture $configPath }
    $config = Get-Content -LiteralPath $configPath -Raw
    $vendorHeader = '[' + $external[0].FullPath.Replace('\','/') + ']'
    $vendorSections = [regex]::Matches($config, '(?ms)^' + [regex]::Escape($vendorHeader) + '\r?\n(?<body>.*?)(?=^\[|\z)')
    if ($vendorSections.Count -ne 1) { throw "Expected one editorconfig section for $vendorHeader." }
    $vendorLines = $vendorSections[0].Groups['body'].Value -split '\r?\n'
    Assert-EditorCapabilities $config 'initial'
    if ($config -notmatch '(?m)^build_property\.TypedXamlDesignTimeTargetFramework = net8\.0-windows\s*$' -or
        $config -notmatch '(?m)^build_property\.TypedXamlDesignTimeTargetFrameworks = net8\.0-windows,net10\.0-windows\s*$' -or
        $vendorLines -cnotcontains 'build_metadata.AdditionalFiles.TargetPath = Vendor/AnalyzerInput.data' -or
        $vendorLines -cnotcontains 'build_metadata._TypedXamlMigrationContext.SourceItemGroup = TypedXamlMigrationPage' -or
        $vendorLines -cnotcontains 'build_metadata._TypedXamlMigrationContext.TargetPath = Views/LinkedAnalyzerInput.xaml') {
        throw 'The design-time editorconfig lost a target framework or linked Page metadata.'
    }

    $eligiblePath = Join-Path $fixture 'Eligible.xaml'
    $markedXaml = [IO.File]::ReadAllText($eligiblePath).Replace('<UserControl ', '<UserControl xmlns:tx="urn:typed-xaml" ')
    [IO.File]::WriteAllText($eligiblePath, $markedXaml)
    $selectedLog = Join-Path $OutputRoot 'design-time-msbuild-selected.json'
    & dotnet @arguments *> $selectedLog
    if ($LASTEXITCODE -ne 0) { throw "Could not collect automatically selected editor metadata. See $selectedLog." }
    $selected = Get-Content -LiteralPath $selectedLog -Raw | ConvertFrom-Json
    $selectedPages = @($selected.Items.AdditionalFiles | Where-Object SourceItemGroup -ceq 'WxsgNativePage')
    $auto = @($selectedPages | Where-Object Filename -ceq 'Eligible')
    $explicit = @($selectedPages | Where-Object Filename -ceq 'ExplicitSelected')
    $selectedPath = $selected.Properties.GeneratedMSBuildEditorConfigFile
    if (![IO.Path]::IsPathFullyQualified($selectedPath)) { $selectedPath = Join-Path $fixture $selectedPath }
    $selectedConfig = Get-Content -LiteralPath $selectedPath -Raw
    Assert-EditorCapabilities $selectedConfig 'automatic selection'
    if ($auto.Count -ne 1 -or $auto[0].TypedXamlAutomaticSelection -cne 'true' -or
        $explicit.Count -ne 1 -or $explicit[0].TypedXamlAutomaticSelection -or
        @($selected.Items.Page | Where-Object Filename -in @('Eligible','ExplicitSelected')).Count -ne 0 -or
        $selectedConfig -notmatch '(?m)^build_metadata\.AdditionalFiles\.TypedXamlAutomaticSelection = true\s*$') {
        throw 'Actual editor inputs failed to distinguish automatic selection from explicit selection.'
    }

    [pscustomobject]@{ Passed = $true; Vsix = $archive; VsixSHA256 = (Get-FileHash -LiteralPath $archive).Hash
        VsixVersion = $vsixVersion; PackageVersion = $resolvedVersion
        EditorContract = '17.8'; ManifestVerified = $true; HeadlessWorkspaceVerified = $true; NativeDesignTimeMetadataVerified = $true } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
} finally {
    Pop-Location
    foreach ($name in $previous.Keys) {
        $value = $previous[$name]
        if ($null -eq $value) { $value = [NullString]::Value }
        [Environment]::SetEnvironmentVariable($name,$value,'Process')
    }
}
