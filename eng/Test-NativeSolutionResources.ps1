#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Native WPF verification requires Windows.' }
foreach ($path in @($VerificationRoot, $OutputRoot)) {
    if (-not [IO.Path]::IsPathFullyQualified($path)) { throw 'Both roots must be absolute paths.' }
}
$VerificationRoot = (Resolve-Path -LiteralPath $VerificationRoot).Path.TrimEnd('\','/')
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
if (Test-Path -LiteralPath $OutputRoot) { throw 'Use a fresh OutputRoot.' }
$verificationPrefix = $VerificationRoot + [IO.Path]::DirectorySeparatorChar
if ($OutputRoot.StartsWith($verificationPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'OutputRoot must be separate from VerificationRoot.'
}

. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
$receipt = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if ($receipt.Passed -ne $true -or $receipt.SmokeResult -cne 'Native package smoke: 12 checks passed.') {
    throw 'VerificationRoot must be a successful Test-Native run.'
}
$version = [string]$receipt.PackageVersion
if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid verified package version.' }
$packageId = Get-WxsgVerifiedPackageId $receipt
$archive = [IO.Path]::GetFullPath([string]$receipt.PackagePath)
$packages = Join-Path $OutputRoot 'packages'
$feed = Join-Path $OutputRoot 'feed'
$config = Join-Path $OutputRoot 'NuGet.Config'
if (-not $archive.StartsWith($verificationPrefix, [StringComparison]::OrdinalIgnoreCase) -or
    -not (Test-Path -LiteralPath $archive -PathType Leaf)) { throw 'The verified archive must belong to VerificationRoot.' }
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
$cacheId = $packageId.ToLowerInvariant()
$cacheVersion = $version.ToLowerInvariant()
$cached = Join-Path $packages "$cacheId/$cacheVersion/$cacheId.$cacheVersion.nupkg"
if ($hash -cne $receipt.PackageSHA256) { throw 'Exact verified package archive required.' }

$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$fixtureSource = Join-Path $repo 'tests/NativeSolutionResourceSmoke'
$fixture = Join-Path $OutputRoot 'fixture'
$app = Join-Path $fixture 'App/App.csproj'
$stock = Join-Path $fixture 'IndirectConsumer/IndirectConsumer.csproj'
$projectGraph = [ordered]@{
    App = @{ Framework = 'net10.0-windows'; Reference = 'FeatureLib'; DirectPackage = $true }
    FeatureLib = @{ Framework = 'net10.0-windows'; Reference = 'SharedControlsLib'; DirectPackage = $true }
    SharedControlsLib = @{ Framework = 'net8.0-windows'; Reference = 'SharedThemesLib'; DirectPackage = $false }
    SharedThemesLib = @{ Framework = 'net8.0-windows'; Reference = ''; DirectPackage = $false }
    IndirectConsumer = @{ Framework = 'net10.0-windows'; Reference = 'FeatureLib'; DirectPackage = $false; TransitivePackage = $true }
}
$runtimeCheckCount = 19
New-Item -ItemType Directory -Path $OutputRoot | Out-Null
foreach ($file in Get-ChildItem -LiteralPath $fixtureSource -File -Recurse) {
    $relative = [IO.Path]::GetRelativePath($fixtureSource, $file.FullName)
    if ($relative -match '(^|[\\/])(bin|obj)([\\/]|$)' -or $file.Extension -notin '.csproj', '.props', '.targets', '.cs', '.xaml') { continue }
    $target = Join-Path $fixture $relative
    New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
    Copy-Item -LiteralPath $file.FullName -Destination $target
}
$settings = @{
    TEMP = (Join-Path $OutputRoot 'tmp')
    TMP = (Join-Path $OutputRoot 'tmp')
    NUGET_PACKAGES = $packages
    NUGET_HTTP_CACHE_PATH = (Join-Path $OutputRoot 'http-cache')
    NUGET_PLUGINS_CACHE_PATH = (Join-Path $OutputRoot 'plugins')
    NUGET_SCRATCH = (Join-Path $OutputRoot 'nuget-scratch')
    DOTNET_CLI_HOME = (Join-Path $OutputRoot 'cli-home')
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    MSBUILDDISABLENODEREUSE = '1'
}
$previous = @{}
foreach ($name in $settings.Keys) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }

function Build-Fixture([string]$Project, [string]$Artifacts, [string]$Step, [string]$Probe = '',
    [string[]]$AdditionalArguments = @(), [string]$Configuration = 'Release', [string]$UnverifiedKey = '') {
    $log = Join-Path $OutputRoot "$Step.log"
    $arguments = @('build', $Project, '-c', $Configuration, '--artifacts-path', $Artifacts,
        '--disable-build-servers', "-p:SolutionResourceProbe=$Probe", "-p:WxsgPackageId=$packageId",
        "-p:WxsgPackageVersion=$version", "-p:RestorePackagesPath=$packages", "-p:RestoreConfigFile=$config",
        "-p:RestoreSources=$feed", '-p:RestoreFallbackFolders=', '-p:RestoreAdditionalProjectFallbackFolders=',
        '-p:RestoreAdditionalProjectSources=', '-p:NuGetAudit=false', '-p:UseSharedCompilation=false', '--verbosity', 'quiet')
    $arguments += $AdditionalArguments
    & dotnet @arguments *> $log
    if (-not $Probe) {
        if ($LASTEXITCODE -ne 0) { Get-Content -LiteralPath $log -Tail 30 | Write-Host; throw "$Step failed." }
        $unverified = Select-String -LiteralPath $log -Pattern '\bTX0228\b' -Quiet
        if ($unverified -ne [bool]$UnverifiedKey) {
            Get-Content -LiteralPath $log -Tail 30 | Write-Host
            throw "$Step did not produce the expected resource verification outcome."
        }
        if ($UnverifiedKey) {
            $pattern = 'AppView\.xaml\(\d+,\d+\):\s+warning TX0228:.*' + [regex]::Escape($UnverifiedKey)
            if (!(Select-String -LiteralPath $log -Pattern $pattern -Quiet)) {
                throw "$Step did not defer the authored resource on AppView.xaml."
            }
        }
        return
    }

    if ($LASTEXITCODE -eq 0) { throw "$Probe compiled despite the invalid typed resource." }
    $text = Get-Content -LiteralPath $log -Raw
    $diagnostic = '(?im)^.*' + [regex]::Escape($Probe + 'Resource.xaml') + '\(\d+,\d+\):\s+error TX0227:'
    $reason = if ($Probe -eq 'Missing') { 'MissingSharedAccent.*was not found' } else { 'SharedAccent.*cannot be assigned.*Thickness' }
    if ($text -notmatch ($diagnostic + '.*' + $reason) -or $text -match '\bTX0228\b' -or
        ($Probe -eq 'Incompatible' -and $text -notmatch ($diagnostic + '.*SharedPadding.*Thickness.*cannot be assigned.*CornerRadius'))) {
        Get-Content -LiteralPath $log -Tail 30 | Write-Host
        throw "$Probe did not fail with the expected authored resource diagnostic."
    }
}

function Assert-ProjectGraphAndIsolation([string]$Artifacts, [string]$Project, [hashtable]$Expected) {
    $obj = Join-Path $Artifacts "obj/$Project"
    $assets = Get-Content -LiteralPath (Join-Path $obj 'project.assets.json') -Raw | ConvertFrom-Json
    $target = @($assets.project.restore.frameworks.PSObject.Properties)
    if ($target.Count -ne 1 -or $target[0].Value.targetAlias -cne $Expected.Framework) {
        throw "$Project did not restore for the expected target framework $($Expected.Framework)."
    }
    $references = @($target[0].Value.projectReferences.PSObject.Properties | ForEach-Object {
        [IO.Path]::GetFullPath($_.Value.projectPath)
    })
    $expectedReferences = @(if ($Expected.Reference) {
        Join-Path $fixture "$($Expected.Reference)/$($Expected.Reference).csproj"
    })
    if (($references -join '|') -ine ($expectedReferences -join '|')) {
        throw "$Project restored unexpected direct project references: $($references -join ', ')."
    }
    $direct = @($assets.project.frameworks.PSObject.Properties.Value.dependencies.PSObject.Properties.Name) -contains $packageId
    $resolved = $assets.libraries.PSObject.Properties.Name -contains "$packageId/$version"
    if ($direct -ne $Expected.DirectPackage -or $resolved -ne ($Expected.DirectPackage -or $Expected.TransitivePackage)) {
        throw "$Project has unexpected direct or transitive Typed XAML package resolution."
    }
    foreach ($extension in 'props', 'targets') {
        $import = Select-String -LiteralPath (Join-Path $obj "$Project.csproj.nuget.g.$extension") -SimpleMatch "$packageId.$extension" -Quiet
        if ($import -ne $direct) { throw "$Project has unexpected Typed XAML $extension imports." }
    }
    if ($resolved) {
        $folders = @($assets.packageFolders.PSObject.Properties.Name)
        if ($folders.Count -ne 1 -or [IO.Path]::GetFullPath($folders[0]).TrimEnd('\','/') -ine $packages.TrimEnd('\','/')) {
            throw "$Project resolved packages outside this run's isolated cache."
        }
    }
    if (-not $direct -and (Test-Path -LiteralPath (Join-Path $obj 'release/wxsg'))) {
        throw "$Project created Typed XAML compiler outputs without directly referencing the package."
    }
    [pscustomobject]@{
        Project = $Project
        TargetFramework = $target[0].Value.targetAlias
        ProjectReferences = $references
        DirectPackage = $direct
        TransitivePackage = $resolved -and -not $direct
    }
}

function Assert-CompiledView([string]$Artifacts, [string]$Project, [string]$View, [string[]]$Models,
    [string]$ExpectedKey = 'SharedAccent') {
    $publication = Read-WxsgPublication (Join-Path $Artifacts "obj/$Project/release/wxsg")
    $pages = @($publication.Document.SelectNodes('/NativeOutputs/Page'))
    $sources = @($publication.Document.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]"))
    if ($pages.Count -ne 1 -or $sources.Count -ne 1) { throw "$Project should publish one typed page and one helper." }
    $source = $sources[0].GetAttribute('Path')
    if (-not $source.EndsWith("$View.native-bindings.g.cs", [StringComparison]::OrdinalIgnoreCase)) {
        throw "$Project did not publish its own compiled binding helper."
    }
    foreach ($model in $Models) {
        if (!(Select-String -LiteralPath $source -Pattern $model -SimpleMatch -Quiet)) {
            throw "The $Project compiled binding helper did not reference $model."
        }
    }
    $markup = Get-Content -LiteralPath $pages[0].GetAttribute('Path') -Raw
    $resourcePattern = '\{StaticResource ResourceKey=' + [regex]::Escape($ExpectedKey) + '\}'
    if ($markup -notmatch $resourcePattern -or $markup -match '\{tx:Resource') {
        throw "$Project did not lower its typed resource to a stock StaticResource."
    }
}

function Assert-DetachedRuntime([string]$Artifacts, [string]$Configuration, [string]$Step) {
    $log = Join-Path $OutputRoot "$Step.log"
    $bin = Join-Path $Artifacts "bin/App/$Configuration"
    $output = Join-Path $bin 'Wxsg.SolutionResources.App.dll'
    $toolDlls = @(Get-ChildItem -LiteralPath $bin -File -Filter '*.dll' -Recurse |
        Where-Object Name -Match '^(TypedXaml|XamlToCSharpGenerator)\..+\.dll$')
    if ($toolDlls.Count -ne 0) { throw "Unexpected tooling in the app runtime output: $($toolDlls.Name -join ', ')." }
    & dotnet $output *> $log
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0 -or (Get-Content -LiteralPath $log -Raw).Trim() -cne "Native solution resources: $runtimeCheckCount runtime checks passed.") {
        Get-Content -LiteralPath $log -Tail 30 | Write-Host
        throw "The detached WPF runtime smoke failed for $Configuration."
    }
}

function Invoke-EditorResourceReplay([string]$Compiler, [string[]]$Arguments, [string]$AssemblyName,
    [string]$Step, [string]$ExpectedError = '') {
    $response = Join-Path $OutputRoot "$Step.rsp"
    $replay = Join-Path $OutputRoot $Step
    New-Item -ItemType Directory -Path $replay | Out-Null
    $assembly = Join-Path $replay "$AssemblyName.dll"
    $Arguments + @('-target:library', ('-out:"{0}"' -f $assembly)) | Set-Content -LiteralPath $response -Encoding utf8
    $log = Join-Path $OutputRoot "$Step.log"
    & dotnet $Compiler '-noconfig' "@$response" *> $log
    $code = $LASTEXITCODE
    $diagnostics = @(Select-String -LiteralPath $log -Pattern '\b(?:error|warning) [A-Z]+\d+:')
    $ok = if ($ExpectedError) {
        $code -ne 0 -and $diagnostics.Count -eq 1 -and $diagnostics[0].Line -match $ExpectedError
    } else {
        $code -eq 0 -and $diagnostics.Count -eq 0
    }
    if (!$ok) {
        Get-Content -LiteralPath $log -Tail 30 | Write-Host
        throw "Unexpected design-time resource diagnostics in $Step."
    }
}

function Assert-EditorResourceDiagnostics([string]$Project, [string]$Artifacts) {
    $sdk = (& dotnet --version).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'The SDK version could not be read.' }
    $sdkPattern = '^' + [regex]::Escape($sdk) + ' \[(.+)\]$'
    $sdkInstall = & dotnet --list-sdks | Select-String $sdkPattern | Select-Object -First 1
    if (!$sdkInstall) { throw "Cannot locate the compiler for SDK $sdk." }
    $compiler = Join-Path $sdkInstall.Matches[0].Groups[1].Value "$sdk/Roslyn/bincore/csc.dll"
    $appOutput = Join-Path $Artifacts 'bin/App/release/Wxsg.SolutionResources.App.dll'
    $assemblyName = [Reflection.AssemblyName]::GetAssemblyName($appOutput).Name
    $themeOutput = Join-Path $Artifacts 'bin/SharedThemesLib/release/Wxsg.SolutionResources.SharedThemesLib.dll'
    $normalEditorConfig = Join-Path $Artifacts 'obj/App/release/App.GeneratedMSBuildEditorConfig.editorconfig'
    $normalOutputs = @($appOutput, $themeOutput, $normalEditorConfig)
    $hashes = @(Get-FileHash -LiteralPath $normalOutputs -Algorithm SHA256 | ForEach-Object Hash)
    $capture = Join-Path $OutputRoot 'editor-reference-inputs.json'
    $msbuild = @('msbuild', $Project, '-nologo', '-v:quiet', '-t:Compile', '-p:Configuration=Release',
        '-p:DesignTimeBuild=true', '-p:SkipCompilerExecution=true', '-p:ProvideCommandLineArgs=true',
        '-p:UseSharedCompilation=false', '-nr:false', '-p:UseArtifactsOutput=true', "-p:ArtifactsPath=$Artifacts",
        "-p:WxsgPackageId=$packageId", "-p:WxsgPackageVersion=$version", "-p:RestorePackagesPath=$packages",
        '-getItem:CscCommandLineArgs,ReferencePath,ReferencePathWithRefAssemblies')
    & dotnet @msbuild *> $capture
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $capture -Tail 30 | Write-Host
        throw 'The SDK did not capture the multi-project design-time compiler arguments.'
    }
    $items = (Get-Content -LiteralPath $capture -Raw | ConvertFrom-Json).Items
    $resolved = @($items.ReferencePath | Where-Object FullPath -eq ([IO.Path]::GetFullPath($themeOutput)))
    $refAssembly = [IO.Path]::GetFullPath((Join-Path $Artifacts 'obj/SharedThemesLib/release/ref/Wxsg.SolutionResources.SharedThemesLib.dll'))
    if ($resolved.Count -ne 1 -or $resolved[0].ReferenceSourceTarget -cne 'ProjectReference' -or
        @($items.ReferencePathWithRefAssemblies | Where-Object FullPath -eq $refAssembly).Count -ne 1) {
        throw 'The design-time build did not separate the physical theme implementation from its compiler reference.'
    }

    $arguments = @($items.CscCommandLineArgs | ForEach-Object Identity | Where-Object {
        $_ -notmatch '^[-/](?:noconfig$|(?:target|main|out|refout|pdb|doc|errorlog|generatedfilesout):)'
    })
    $view = Join-Path (Split-Path -Parent $Project) 'AppView.xaml'
    $original = [IO.File]::ReadAllBytes($view)
    $authored = [IO.File]::ReadAllText($view)
    $literal = '{tx:Resource SharedAccent}'
    $background = 'Background="' + $literal + '"'
    if (!$authored.Contains($background) -or $arguments.Count -lt 20) {
        throw 'The fixture no longer has the resource assignment and full compiler arguments needed for editor replay.'
    }
    $missing = 'AppView\.xaml\(15,56\): error TX0227:.*MissingSharedAccent.*was not found'
    $incompatible = 'AppView\.xaml\(15,53\): error TX0227:.*SharedAccent.*SolidColorBrush.*Thickness'
    Push-Location (Split-Path -Parent $Project)
    try {
        Invoke-EditorResourceReplay $compiler $arguments $assemblyName 'editor-reference-valid'
        [IO.File]::WriteAllText($view, $authored.Replace('Padding="{tx:Resource EditorPadding}"', 'CornerRadius="{tx:Resource EditorPadding}"'))
        Invoke-EditorResourceReplay $compiler $arguments $assemblyName 'editor-reference-key-type' 'AppView\.xaml\(\d+,\d+\): error TX0227:.*EditorPadding.*Thickness.*CornerRadius'
        [IO.File]::WriteAllText($view, $authored.Replace($literal, '{tx:Resource MissingSharedAccent}'))
        Invoke-EditorResourceReplay $compiler $arguments $assemblyName 'editor-reference-missing' $missing
        [IO.File]::WriteAllText($view, $authored.Replace($background, 'Padding="' + $literal + '"'))
        Invoke-EditorResourceReplay $compiler $arguments $assemblyName 'editor-reference-incompatible' $incompatible
        [IO.File]::WriteAllText($view, $authored.Replace('{tx:Resource SharedCorners}', '{tx:Resource SharedPadding}'))
        Invoke-EditorResourceReplay $compiler $arguments $assemblyName 'editor-reference-layout' 'AppView\.xaml\(\d+,\d+\): error TX0227:.*SharedPadding.*Thickness.*CornerRadius'
    }
    finally {
        [IO.File]::WriteAllBytes($view, $original)
        Pop-Location
    }
    $after = @(Get-FileHash -LiteralPath $normalOutputs -Algorithm SHA256 | ForEach-Object Hash)
    if (($hashes -join ':') -cne ($after -join ':')) {
        throw 'The editor replay modified the normal build or its compiled theme.'
    }
}

Push-Location $repo
try {
    New-Item -ItemType Directory -Path $settings.TEMP, $settings.DOTNET_CLI_HOME | Out-Null
    foreach ($name in $settings.Keys) {
        [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
    }
    New-Item -ItemType Directory -Path $feed | Out-Null
    Copy-Item -LiteralPath $archive -Destination $feed
    $escapedFeed = [Security.SecurityElement]::Escape($feed)
    @"
<configuration>
  <packageSources><clear /><add key="candidate" value="$escapedFeed" /></packageSources>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
</configuration>
"@ | Set-Content -LiteralPath $config
    $positive = Join-Path $OutputRoot 'positive'
    # A cold build reads the authored resource marker and the implicit project-root configuration.
    $authoredView = Join-Path $fixture 'App/AppView.xaml'
    $authoredConfig = Join-Path $fixture 'App/xaml-sourcegen.config.json'
    [IO.File]::WriteAllText($authoredConfig, '{"schemaVersion": 1}')
    $share = [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete
    $configWriter = $null
    $viewWriter = [IO.File]::Open($authoredView, [IO.FileMode]::Open, [IO.FileAccess]::Write, $share)
    try {
        $configWriter = [IO.File]::Open($authoredConfig, [IO.FileMode]::Open, [IO.FileAccess]::Write, $share)
        Build-Fixture $app $positive 'build-app'
    }
    finally {
        if ($configWriter) { $configWriter.Dispose() }
        $viewWriter.Dispose()
    }
    if ((Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -cne $hash) {
        throw 'The restored package differs from the verified archive.'
    }
    Build-Fixture $stock $positive 'build-indirect-consumer'
    if (!(Test-Path -LiteralPath (Join-Path $positive 'obj/IndirectConsumer/release/StockView.baml'))) {
        throw 'The indirect consumer did not compile its stock WPF page.'
    }
    $verifiedGraph = @(foreach ($project in $projectGraph.Keys) {
        Assert-ProjectGraphAndIsolation $positive $project $projectGraph[$project]
    })
    Assert-CompiledView $positive 'App' 'AppView' @('AppModel', 'Wxsg.SolutionResources.FeatureLib.FeatureModel')
    Assert-CompiledView $positive 'FeatureLib' 'FeatureView' 'FeatureModel'

    Assert-EditorResourceDiagnostics $app $positive
    Assert-DetachedRuntime $positive 'release' 'runtime'
    $debug = Join-Path $OutputRoot 'debug'
    Build-Fixture $app $debug 'build-debug-resources' -Configuration Debug -AdditionalArguments @('-p:XamlDebuggingInformation=true')
    Assert-DetachedRuntime $debug 'debug' 'debug-runtime'

    # Keep the already-built stock assembly and its compiled brush. A changed
    # source file with the same timestamp must not change the catalog verdict.
    $themeAssembly = Join-Path $positive 'bin/SharedThemesLib/release/Wxsg.SolutionResources.SharedThemesLib.dll'
    $themeHash = (Get-FileHash -LiteralPath $themeAssembly -Algorithm SHA256).Hash
    $publicationRoot = Join-Path $positive 'obj/App/release/wxsg'
    $publication = Read-WxsgPublication $publicationRoot
    $priorInput = $publication.Document.DocumentElement.GetAttribute('InputSignature')
    [xml]$savedInputs = Get-Content -LiteralPath $publication.InputsPath -Raw
    if (!$savedInputs.DocumentElement.GetAttribute('ResourceConstantDigest') -or
        $savedInputs.SelectNodes('//@*[local-name()="ResourceConstantFingerprints"]').Count) {
        throw 'Saved inputs must retain only a digest of the direct project resource constants.'
    }
    $compiler = Join-Path $packages "$cacheId/$cacheVersion/buildTransitive/native/net8.0/XamlToCSharpGenerator.Native.WPF.Compiler.dll"
    $replay = Join-Path $publicationRoot 'native-staging/standalone-resource-replay/candidate'
    $replayLog = Join-Path $OutputRoot 'standalone-resource-replay.log'
    & dotnet $compiler $publication.InputsPath --candidate $replay *> $replayLog
    if ($LASTEXITCODE -ne 0 -or !(Select-String -LiteralPath $replayLog -Pattern 'warning TX0228:.*EditorPadding' -Quiet)) {
        throw 'A detached replay must defer a shared constant whose runtime assembly it cannot verify.'
    }
    if ((Read-WxsgPublication $publicationRoot).ManifestPath -cne $publication.ManifestPath) {
        throw 'The detached replay changed the active Native publication.'
    }
    $palette = Join-Path $fixture 'SharedThemesLib/Themes/Generic.xaml'
    $original = [IO.File]::ReadAllBytes($palette)
    $originalText = [IO.File]::ReadAllText($palette)
    $timestamp = [IO.File]::GetLastWriteTimeUtc($palette)
    try {
        $edited = [regex]::Replace($originalText, '<SolidColorBrush\s+x:Key="SharedAccent"[^>]*/>',
            '<Color x:Key="SharedAccent">Red</Color>')
        if ($edited -ceq $originalText) { throw 'The stale-source fixture no longer contains the stock brush.' }
        [IO.File]::WriteAllText($palette, $edited)
        [IO.File]::SetLastWriteTimeUtc($palette, $timestamp)
        Build-Fixture $app $positive 'build-compiled-resource-with-stale-source' '' @(
            '-p:BuildProjectReferences=false', '-p:DefineConstants=TYPED_XAML_COMPILED_RESOURCE_PROBE')
        $newInput = (Read-WxsgPublication $publicationRoot).Document.DocumentElement.GetAttribute('InputSignature')
        if ($newInput -ceq $priorInput -or (Get-FileHash -LiteralPath $themeAssembly -Algorithm SHA256).Hash -cne $themeHash) {
            throw 'Expected Native preparation to rerun against the unchanged compiled theme assembly.'
        }
    }
    finally {
        [IO.File]::WriteAllBytes($palette, $original)
        [IO.File]::SetLastWriteTimeUtc($palette, $timestamp)
    }

    Build-Fixture $app (Join-Path $OutputRoot 'missing') 'build-missing-resource' 'Missing'
    Build-Fixture $app (Join-Path $OutputRoot 'incompatible') 'build-incompatible-resource' 'Incompatible'

    # x:Static can return a string key at runtime. Keep that key unverified
    # without losing the declared SharedAccent in the same compiled dictionary.
    $authoredViewBytes = [IO.File]::ReadAllBytes($authoredView)
    $runtimeKey = Join-Path $OutputRoot 'runtime-key'
    try {
        $resource = '<SolidColorBrush x:Key="{x:Static local:ThemeMarker.RuntimeAccentKey}" Color="#FF2B6DA8" />'
        [IO.File]::WriteAllText($palette, $originalText.Replace('</ResourceDictionary>', "  $resource`n</ResourceDictionary>"))
        $viewText = [IO.File]::ReadAllText($authoredView)
        [IO.File]::WriteAllText($authoredView, $viewText.Replace('{tx:Resource SharedAccent}', '{tx:Resource RuntimeAccent}'))
        Build-Fixture $app $runtimeKey 'build-runtime-resource-key' -UnverifiedKey RuntimeAccent
        if (Select-String -LiteralPath (Join-Path $OutputRoot 'build-runtime-resource-key.log') -Pattern 'TX0228:.*SharedAccent' -Quiet) {
            throw 'The declared key should remain verifiable beside the runtime resource key.'
        }
        Assert-CompiledView $runtimeKey 'App' 'AppView' @('AppModel', 'Wxsg.SolutionResources.FeatureLib.FeatureModel') -ExpectedKey RuntimeAccent
        Assert-DetachedRuntime $runtimeKey 'release' 'runtime-resource-key'
    }
    finally {
        [IO.File]::WriteAllBytes($authoredView, $authoredViewBytes)
        [IO.File]::WriteAllBytes($palette, $original)
    }

    # Place one ordinary dictionary in a stock WPF satellite and leave the
    # deliberately incompatible palette in the invariant implementation.
    $themeProject = Join-Path $fixture 'SharedThemesLib/SharedThemesLib.csproj'
    $localizedPage = Join-Path $fixture 'SharedThemesLib/Themes/Localized.xaml'
    $themeProjectSource = [IO.File]::ReadAllText($themeProject)
    $localized = Join-Path $OutputRoot 'localized'
    try {
        $invariantPage = '<Page Include="Themes/Generic.xaml" Localizable="false" />'
        $satellitePage = '<Page Include="Themes/Localized.xaml" />'
        $localizedProject = $themeProjectSource.Replace('<Page Include="Themes/Generic.xaml" />', $invariantPage + $satellitePage)
        if ($localizedProject -ceq $themeProjectSource) { throw 'The stock theme fixture no longer contains the expected Page.' }
        [IO.File]::WriteAllText($themeProject, $localizedProject.Replace('</Project>',
            '<PropertyGroup><UICulture>fr-FR</UICulture></PropertyGroup></Project>'))
        [IO.File]::WriteAllText($palette, $edited)
        [IO.File]::WriteAllText($localizedPage, $originalText)
        Build-Fixture $app $localized 'build-resource-with-satellite' -UnverifiedKey SharedAccent
        $satellite = Join-Path $localized 'bin/SharedThemesLib/release/fr-FR/Wxsg.SolutionResources.SharedThemesLib.resources.dll'
        if (-not (Test-Path -LiteralPath $satellite -PathType Leaf)) { throw 'Stock WPF did not emit the localized satellite.' }
    }
    finally {
        [IO.File]::WriteAllText($themeProject, $themeProjectSource)
        [IO.File]::WriteAllBytes($palette, $original)
        if (Test-Path -LiteralPath $localizedPage) { Remove-Item -LiteralPath $localizedPage }
    }

    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -cne $hash -or
        (Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -cne $hash) { throw 'The verified package changed.' }
    [pscustomobject]@{
        Passed = $true
        PackageVersion = $version
        PackageSHA256 = $hash
        DirectPackageConsumers = 2
        IsolatedStockProjects = 3
        ProjectGraph = $verifiedGraph
        BuiltWithAuthoredResourceXamlAndProjectConfigOpenForWrite = $true
        RuntimeChecks = $runtimeCheckCount
        DebugRuntimeChecks = $runtimeCheckCount
        AddedRuntimeDlls = 0
        FriendAssemblyRuntimeParity = $true
        EditorReferenceDiagnostics = $true
        SatelliteResourceDiagnostic = 'TX0228'
        RuntimeStringKeyDiagnostic = 'TX0228'
        CheckedCompiledResourceWithStaleSource = $true
        MissingKeyDiagnostic = 'TX0227'
        IncompatibleValueDiagnostic = 'TX0227'
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    Get-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
}
finally {
    Pop-Location
    foreach ($name in $settings.Keys) {
        $restore = $previous[$name]
        if ($null -eq $restore) { $restore = [NullString]::Value }
        [Environment]::SetEnvironmentVariable($name, $restore, 'Process')
    }
}
