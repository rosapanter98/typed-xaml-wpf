#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [switch]$CompareCompilerTimings
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Native WPF verification requires Windows.' }
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')

if (-not [IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$VerificationRoot = (Resolve-Path -LiteralPath $VerificationRoot).Path.TrimEnd('\','/')
if ($OutputRoot.StartsWith($VerificationRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Use an OutputRoot outside VerificationRoot.'
}
$receipt = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if ($receipt.Passed -ne $true -or $receipt.SmokeResult -cne 'Native package smoke: 12 checks passed.') {
    throw 'VerificationRoot must contain a successful Test-Native result.'
}
$version = [string]$receipt.PackageVersion
if ($version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid verified package version.' }
$packageId = Get-WxsgVerifiedPackageId $receipt
$archive = [IO.Path]::GetFullPath([string]$receipt.PackagePath)
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
if ($hash -cne $receipt.PackageSHA256) { throw 'The verified package archive changed.' }

$fixtureName = 'NativeReactiveUiPeerSmoke'
$analyzerName = 'NativePeerDiagnosticAnalyzer'
$analyzerSource = Join-Path $OutputRoot 'analyzer-source'
$source = Join-Path $OutputRoot 'source'
$feed = Join-Path $OutputRoot 'feed'
$packages = Join-Path $OutputRoot 'packages'
$artifacts = Join-Path $OutputRoot 'artifacts'
$project = Join-Path $source "$fixtureName.csproj"
$obj = Join-Path $artifacts "obj/$fixtureName"
$intermediate = Join-Path $obj 'release'
$config = Join-Path $OutputRoot 'NuGet.Config'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
New-Item -ItemType Directory -Path $source, $analyzerSource, $feed | Out-Null
foreach ($name in @("$fixtureName.csproj", 'PeerView.xaml', 'Theme.xaml', 'Program.cs', 'PeerLabel.cs.txt')) {
    Copy-Item -LiteralPath (Join-Path $repo "tests/$fixtureName/$name") -Destination $source
}
foreach ($name in "$analyzerName.csproj", 'ProbeLabelAnalyzer.cs') {
    Copy-Item -LiteralPath (Join-Path $repo "tests/$analyzerName/$name") -Destination $analyzerSource
}
$configGenerator = Join-Path $OutputRoot 'NativePeerConfigGenerator'
[void][IO.Directory]::CreateDirectory($configGenerator)
foreach ($name in 'NativePeerConfigGenerator.csproj', 'PeerConfigGenerator.cs') {
    Copy-Item -LiteralPath (Join-Path $repo "tests/NativePeerConfigGenerator/$name") -Destination $configGenerator
}
Copy-Item -LiteralPath $archive -Destination $feed
# Exact package-ID mapping reserves the candidate for the verified local feed.
$escapedFeed = [Security.SecurityElement]::Escape($feed)
@"
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="$escapedFeed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="candidate"><package pattern="$packageId" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath $config

$settings = @{
    TEMP = (Join-Path $OutputRoot 'tmp')
    TMP = (Join-Path $OutputRoot 'tmp')
    DOTNET_CLI_HOME = (Join-Path $OutputRoot 'cli-home')
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_CLI_UI_LANGUAGE = 'en-US'
    DOTNET_NOLOGO = 'true'
    DOTNET_CLI_USE_MSBUILD_SERVER = '0'
    MSBUILDDISABLENODEREUSE = '1'
    _WxsgPackagedTaskAssembly = ''
    NUGET_PACKAGES = $packages
    NUGET_HTTP_CACHE_PATH = (Join-Path $OutputRoot 'http-cache')
    NUGET_PLUGINS_CACHE_PATH = (Join-Path $OutputRoot 'plugins')
    NUGET_SCRATCH = (Join-Path $OutputRoot 'nuget-scratch')
}
$previous = @{}
foreach ($name in $settings.Keys) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }

function Run-Step([string]$Step, [string]$Command, [string[]]$Arguments) {
    $log = Join-Path $OutputRoot "$Step.log"
    & $Command @Arguments *> $log
    if ($LASTEXITCODE -ne 0 -or
        (Select-String -LiteralPath $log -Pattern 'warning (CS9057|CS8032|CS8784|CS8785|AD0001):' -Quiet)) {
        Get-Content -LiteralPath $log -Tail 35 | Write-Host
        throw "$Step failed. See $log"
    }
}

function Read-CscPeerDiagnostics([string]$Program, [string[]]$Projects) {
    $authored = @(Select-String -LiteralPath $Program -Pattern '^public sealed class (?<name>ProbeLabel)\b')
    if ($authored.Count -ne 1) { throw 'Expected one authored ProbeLabel declaration.' }
    $identifier = $authored[0].Matches[0].Groups['name']
    $column = $identifier.Index + 1
    foreach ($name in $Projects) {
        $path = Join-Path $OutputRoot "$name.sarif"
        $report = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -Depth 20
        $warnings = @($report.runs.results | Where-Object ruleId -CEQ 'PEER0001')
        if ($report.version -cne '2.1.0' -or @($report.runs).Count -ne 1 -or $warnings.Count -ne 1 -or
            $warnings[0].level -cne 'warning' -or @($warnings[0].locations).Count -ne 1) {
            throw "$name did not report one diagnostic-only analyzer warning. See $path."
        }
        $location = $warnings[0].locations[0].physicalLocation
        $uri = [uri]::new([string]$location.artifactLocation.uri, [UriKind]::Absolute)
        $region = $location.region
        if (!$uri.IsFile -or $uri.LocalPath -ine $Program -or
            $region.startLine -ne $authored[0].LineNumber -or $region.endLine -ne $authored[0].LineNumber -or
            $region.startColumn -ne $column -or $region.endColumn -ne ($column + $identifier.Length)) {
            throw "$name did not report PEER0001 on the authored ProbeLabel identifier. See $path."
        }
        [pscustomobject]@{
            Project = $name
            DiagnosticId = $warnings[0].ruleId
            Severity = $warnings[0].level
            File = $uri.LocalPath
            Line = $region.startLine
            Column = $region.startColumn
        }
    }
}

function Test-ResourceAuditAnalyzerReuse {
    $audit = Join-Path $OutputRoot 'resource-audit'
    New-Item -ItemType Directory -Path $audit | Out-Null
    $project = Join-Path $audit 'Audit.proj'
    $page = Join-Path $audit 'Palette.xaml'
    $sourceFile = Join-Path $audit 'Audit.cs'
    'internal sealed class AuditMarker { }' | Set-Content -LiteralPath $sourceFile
    '<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><SolidColorBrush x:Key="Accent" Color="Coral" /></ResourceDictionary>' |
        Set-Content -LiteralPath $page
    $peer = Join-Path $audit 'NativePeerConfigGenerator.dll'
    $originalPeer = @($manifest.SelectNodes('/NativeCompilation/Analyzers/Item') | Where-Object {
        [IO.Path]::GetFileName($_.GetAttribute('Path')) -ceq 'NativePeerConfigGenerator.dll'
    })
    if ($originalPeer.Count -ne 1) { throw 'Expected the built peer generator in the real compilation.' }
    Copy-Item -LiteralPath $originalPeer[0].GetAttribute('Path') -Destination $peer
    $task = Join-Path (Split-Path -Parent $cached) 'buildTransitive/tasks/net8.0/XamlToCSharpGenerator.Build.Tasks.dll'
    $references = $manifest.SelectNodes('/NativeCompilation/References/Item').GetAttribute('Path') -join ';'
    @'
<Project>
  <UsingTask TaskName="WxsgPrepareNativeXaml" AssemblyFile="__TASK__" />
  <ItemGroup>
    <Palette Include="__PAGE__" TargetPath="Palette.xaml" WxsgPhysicalTargetPath="Palette.xaml" SourceItemGroup="Page" WxsgNamespaceOnly="true" />
    <Selected Include="@(Palette)" Condition="'$(Selection)' == 'selected'" />
    <AuditReference Include="__REFERENCES__" />
  </ItemGroup>
  <Target Name="Audit">
    <WxsgPrepareNativeXaml Pages="@(Selected)" ContextPages="@(Palette)" ValidateResourceKeys="true"
        Sources="__SOURCE__" Analyzers="__PEER__" References="@(AuditReference)" CompilerAssembly="__COMPILER__"
        ProjectDirectory="$(MSBuildProjectDirectory)" IntermediateDirectory="$(MSBuildProjectDirectory)/$(Selection)"
        ProjectName="Audit" AssemblyName="NativePeerResourceAudit" />
  </Target>
</Project>
'@.Replace('__TASK__', [Security.SecurityElement]::Escape($task)).
        Replace('__PAGE__', [Security.SecurityElement]::Escape($page)).
        Replace('__SOURCE__', [Security.SecurityElement]::Escape($sourceFile)).
        Replace('__REFERENCES__', [Security.SecurityElement]::Escape($references)).
        Replace('__PEER__', [Security.SecurityElement]::Escape($peer)).
        Replace('__COMPILER__', [Security.SecurityElement]::Escape($compiler)) | Set-Content -LiteralPath $project

    function Read-Audit([string]$Mode, [string]$Phase, [int]$PageCount) {
        Run-Step "audit-$Mode-$Phase" 'dotnet' @('msbuild', $project, '-t:Audit', "-p:Selection=$Mode", '-nr:false', '-v:quiet')
        $publication = Read-WxsgPublication (Join-Path $audit "$Mode/wxsg")
        [xml]$context = Get-Content -LiteralPath $publication.InputsPath -Raw
        if ($publication.Document.SelectNodes('/NativeOutputs/Page').Count -ne $PageCount -or
            $context.SelectSingleNode('/NativeCompilation/Analyzers/Item')?.GetAttribute('Path') -cne $peer) {
            throw 'The publication did not retain the expected page selection and analyzer identity.'
        }
        $publication
    }
    $stock = Read-Audit 'stock' 'seed' 0
    $selected = Read-Audit 'selected' 'seed' 1
    $originalTimestamp = [IO.File]::GetLastWriteTimeUtc($peer)
    [IO.File]::SetLastWriteTimeUtc($peer, $originalTimestamp.AddSeconds(2))
    if ([IO.File]::GetLastWriteTimeUtc($peer) -eq $originalTimestamp) { throw 'The peer timestamp did not change.' }

    $stockEdit = Read-Audit 'stock' 'touch' 0
    $selectedEdit = Read-Audit 'selected' 'touch' 1
    if ($stockEdit.ManifestPath -cne $stock.ManifestPath -or $stockEdit.InputsPath -cne $stock.InputsPath -or
        $selectedEdit.InputSignature -ceq $selected.InputSignature -or $selectedEdit.ManifestPath -ceq $selected.ManifestPath) {
        throw 'An analyzer change must preserve an audit-only publication and refresh selected-page preparation.'
    }
}

Push-Location $repo
try {
    New-Item -ItemType Directory -Path $settings.TEMP, $settings.DOTNET_CLI_HOME | Out-Null
    foreach ($name in $settings.Keys) { [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process') }
    Run-Step 'sdk' 'dotnet' @('--version')
    $sdk = (Get-Content -LiteralPath (Join-Path $OutputRoot 'sdk.log') -Raw).Trim()
    $buildSettings = @("-p:RestorePackagesPath=$packages", '-p:RestoreFallbackFolders=',
        '-p:RestoreAdditionalProjectFallbackFolders=', '-p:RestoreAdditionalProjectSources=', '-p:NuGetAudit=false',
        '-p:UseSharedCompilation=false')
    $analyzerProject = Join-Path $analyzerSource "$analyzerName.csproj"
    Run-Step 'analyzer-build' 'dotnet' (@('build', $analyzerProject, '-c', 'Release', '--artifacts-path', $artifacts,
        '--disable-build-servers', "--property:RestoreConfigFile=$config", '--verbosity', 'quiet') + $buildSettings)
    $analyzer = Join-Path $artifacts "bin/$analyzerName/release/$analyzerName.dll"

    $common = @("-p:WxsgPackageId=$packageId", "-p:WxsgPackageVersion=$version", "-p:NativePeerSmokeRoot=$OutputRoot",
        "-p:NativePeerSmokeAnalyzer=$analyzer") + $buildSettings
    Run-Step 'restore' 'dotnet' (@('restore', $project, '--artifacts-path', $artifacts, '--configfile', $config,
        '--disable-build-servers', '--verbosity', 'quiet') + $common)
    $assets = Get-Content -LiteralPath (Join-Path $obj 'project.assets.json') -Raw | ConvertFrom-Json
    foreach ($dependency in @("$packageId/$version", 'ReactiveUI/26.0.1', 'ReactiveUI.SourceGenerators/4.2.0', 'CommunityToolkit.Mvvm/8.4.2')) {
        if ($assets.libraries.PSObject.Properties.Name -notcontains $dependency) { throw "Missing locked fixture dependency $dependency." }
    }
    $cacheId = $packageId.ToLowerInvariant()
    $cacheVersion = $version.ToLowerInvariant()
    $cached = Join-Path $packages "$cacheId/$cacheVersion/$cacheId.$cacheVersion.nupkg"
    if ((Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -cne $hash) { throw 'Restore did not use the verified package.' }

    $buildOptions = if ($CompareCompilerTimings) {
        @('-m:1', '-p:ReportAnalyzer=true', '-p:PreferredUILang=en-US', '--verbosity', 'detailed')
    } else {
        @('--verbosity', 'normal')
    }
    # The explicit MSBuild prefix list takes precedence over assembly metadata.
    # Let the authored and peer-generated attributes supply the two TextBlock prefixes.
    $buildArguments = @('build', $project, '-p:TypedXamlGlobalXmlnsPrefixes=', '-c', 'Release', '--artifacts-path', $artifacts,
        '--no-restore', '--disable-build-servers') + $buildOptions + $common
    Run-Step 'build' 'dotnet' $buildArguments
    if (Select-String -LiteralPath (Join-Path $OutputRoot 'build.log') -Pattern "TX0228: Resource key 'Accent'" -Quiet) {
        throw 'Native could not check the type of the brush in the dictionary using the peer namespace.'
    }
    $temporary = @(Get-Content -LiteralPath (Join-Path $OutputRoot 'temporary-compile.txt'))
    $preparations = @(Get-Content -LiteralPath (Join-Path $OutputRoot 'native-prepare.txt'))
    if ($temporary.Count -ne 1 -or $temporary[0] -notmatch ('^' + $fixtureName + '_\w+_wpftmp$') -or
        $preparations.Count -ne 1) {
        throw 'Expected one WPF temporary project compilation and one Native preparation.'
    }
    $owner, $skipped, $dotnetHost, $compiler = $preparations[0].Split('|')
    if ($owner -cne $fixtureName -or $skipped -ine 'false' -or -not $dotnetHost -or -not $compiler) {
        throw 'The normal project did not perform the cold Native preparation.'
    }

    $cscDiagnostics = @(Read-CscPeerDiagnostics (Join-Path $source 'Program.cs') @($temporary[0], $fixtureName))
    $bin = Join-Path $artifacts "bin/$fixtureName/release"
    if (Get-ChildItem -LiteralPath $bin -File -Recurse | Where-Object Name -in "$analyzerName.dll", 'NativePeerConfigGenerator.dll') {
        throw 'A test analyzer or generator leaked into the WPF runtime output.'
    }
    $binary = Join-Path $bin "$fixtureName.dll"
    $runtimeMessage = 'Native ReactiveUI peer smoke passed.'
    Run-Step 'runtime' 'dotnet' @($binary)
    if ((Get-Content -LiteralPath (Join-Path $OutputRoot 'runtime.log') -Raw).Trim() -cne $runtimeMessage) {
        throw 'The detached WPF ReactiveUI smoke did not pass.'
    }

    # Replay the exact published inputs with the same compiler to obtain its opt-in generator timing.
    # Candidate mode leaves the active WPF publication untouched.
    $wxsg = Join-Path $intermediate 'wxsg'
    $publication = Read-WxsgPublication $wxsg
    $publicationHash = (Get-FileHash -LiteralPath $publication.ManifestPath).Hash
    [xml]$manifest = Get-Content -LiteralPath $publication.InputsPath -Raw
    $analyzerInputs = @($manifest.SelectNodes('/NativeCompilation/Analyzers/Item') | Where-Object {
        $_.GetAttribute('Path') -ieq $analyzer
    })
    if ($analyzerInputs.Count -ne 1) { throw 'The Native manifest must contain the diagnostic-only analyzer once.' }
    $candidate = Join-Path $wxsg 'native-staging/peer-timing/candidate'
    Run-Step 'native-peer-timing' $dotnetHost @($compiler, $publication.InputsPath, '--timings', '--candidate', $candidate)
    if (Select-String -LiteralPath (Join-Path $OutputRoot 'native-peer-timing.log') -SimpleMatch 'PEER0001' -Quiet) {
        throw 'The Native source-generator replay ran the diagnostic-only analyzer.'
    }
    $report = Get-Content -LiteralPath (Join-Path $wxsg 'diagnostics/native-preparation.json') -Raw | ConvertFrom-Json
    $phase = @($report.Phases | Where-Object Name -ceq 'run-peer-generators')
    $reactive = @($report.Generators | Where-Object Name -clike 'ReactiveUI.*')
    $toolkit = @($report.Generators | Where-Object Name -clike 'CommunityToolkit.Mvvm.SourceGenerators.*')
    $configPeer = 'NativePeerConfigGenerator.PeerConfigGenerator'
    $configPeerTiming = @($report.Generators | Where-Object Name -ceq $configPeer)
    if ($report.Succeeded -ne $true -or $phase.Count -ne 1 -or
        $configPeerTiming.Count -ne 1 -or
        $reactive.Name -cnotcontains 'ReactiveUI.SourceGenerators.ReactiveGenerator' -or
        $reactive.Name -cnotcontains 'ReactiveUI.SourceGenerators.ReactiveCommandGenerator' -or
        $toolkit.Name -cnotcontains 'CommunityToolkit.Mvvm.SourceGenerators.ObservablePropertyGenerator' -or
        $toolkit.Name -cnotcontains 'CommunityToolkit.Mvvm.SourceGenerators.RelayCommandGenerator') {
        throw 'The Native timing replay did not report both libraries'' property and command generators.'
    }
    $afterReplay = Read-WxsgPublication $wxsg
    if ($afterReplay.ManifestPath -cne $publication.ManifestPath -or
        (Get-FileHash -LiteralPath $afterReplay.ManifestPath).Hash -cne $publicationHash) {
        throw 'The timing replay changed the active publication.'
    }
    $csc = @(if ($CompareCompilerTimings) {
        $log = Join-Path $OutputRoot 'build.log'
        Get-CscPeerTimings $log @("$($temporary[0]).csproj", "$fixtureName.csproj") @($reactive.Name + $toolkit.Name + $configPeer)
    })
    # Change only the additional file. The next build must update the value seen by the real view.
    $peerInput = Join-Path $source 'PeerLabel.cs.txt'
    $updatedLabel = 'Updated peer metadata'
    $original = [IO.File]::ReadAllText($peerInput)
    [IO.File]::WriteAllText($peerInput, $original.Replace('From peer metadata', $updatedLabel))
    Run-Step 'metadata-edit-build' 'dotnet' $buildArguments
    Run-Step 'metadata-edit-runtime' 'dotnet' @($binary, $updatedLabel)

    # Only a method body changes. A peer reads the literal and removes OldLabel.
    # The incremental error must point at the same XAML as a fresh compilation.
    $model = Join-Path $source 'Program.cs'
    $view = Join-Path $source 'PeerView.xaml'
    $line = (Select-String -LiteralPath $view -SimpleMatch 'tx:Bind OldLabel').LineNumber
    [IO.File]::WriteAllText($model, [IO.File]::ReadAllText($model).Replace('"OldLabel"', '"NewLabel"'))
    $errors = foreach ($mode in 'incremental', 'rebuild') {
        $log = Join-Path $OutputRoot "body-edit-$mode.log"
        $arguments = $buildArguments
        if ($mode -eq 'rebuild') { $arguments += '-t:Rebuild' }
        & dotnet @arguments *> $log
        if (!$LASTEXITCODE) { throw "Expected $mode to reject the missing peer property." }
        $failure = Select-String -LiteralPath $log -Pattern "PeerView\.xaml\($line,\d+\).*error TX0215.*OldLabel" |
            Select-Object -First 1
        if (!$failure) { throw "Missing TX0215 for OldLabel. See $log." }
        $failure.Matches[0].Value
    }
    if ($errors[0] -cne $errors[1]) { throw 'Incremental and clean peer diagnostics differ.' }
    [IO.File]::WriteAllText($view, [IO.File]::ReadAllText($view).Replace('tx:Bind OldLabel', 'tx:Bind NewLabel'))
    Run-Step 'body-edit-repair' 'dotnet' $buildArguments
    Run-Step 'body-edit-runtime' 'dotnet' @($binary, $updatedLabel)

    Test-ResourceAuditAnalyzerReuse

    # Move both prefix declarations into ordinary C# so generation no longer changes the parser's
    # XML namespaces. Only the peer can resolve this compact view's short type.
    $prefix, $declarations = [IO.File]::ReadAllText($peerInput) -split '\r?\n(?=namespace )', 2
    [IO.File]::WriteAllText((Join-Path $source 'Prefix.cs'), $prefix)
    $generated = $declarations + "`npublic sealed class GeneratedModel { public string Caption => `"Ready`"; }"
    [IO.File]::WriteAllText($peerInput, $generated)
    [IO.File]::WriteAllText((Join-Path $source 'GeneratedView.xaml'), @'
<UserControl x:Class="NativeReactiveUiPeerSmoke.GeneratedView" DataType="GeneratedModel">
    <TextBlock Text="{Binding Caption}" />
</UserControl>
'@)
    $compact = $buildArguments + @('-p:TypedXamlCompact=true', '-p:TypedXamlValidateBindings=true')
    Run-Step 'compact-peer' 'dotnet' $compact
    if (Select-String -LiteralPath (Join-Path $OutputRoot 'compact-peer.log') -Pattern 'GeneratedView\.xaml.*TX0210' -Quiet) {
        throw 'Ordinary binding validation rejected the generated Caption property.'
    }
    [IO.File]::WriteAllText($peerInput, $generated.Replace('string Caption', 'string Title'))
    Run-Step 'compact-peer-rename' 'dotnet' $compact
    if (!(Select-String -LiteralPath (Join-Path $OutputRoot 'compact-peer-rename.log') -Pattern 'GeneratedView\.xaml\(2,\d+\).*warning TX0210.*Caption' -Quiet)) {
        throw 'Renaming a generated property must warn at the original compact binding.'
    }

    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -cne $hash -or
        (Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -cne $hash) {
        throw 'The verified package or restored package changed.'
    }

    [pscustomobject]@{
        Passed = $true
        PackageVersion = $version
        PackageSHA256 = $hash
        DotNetSdk = $sdk
        ReactiveUI = '26.0.1'
        CommunityToolkitMvvm = '8.4.2'
        ReactiveUISourceGenerators = '4.2.0'
        TemporaryProject = $temporary[0]
        NativePreparationRuns = $preparations.Count
        NativePeerReplayMilliseconds = $phase[0].Milliseconds
        NativeGeneratorDriverMilliseconds = $report.GeneratorDriverMilliseconds
        BodyEditDiagnostic = $errors[0]
        ConfigurationGenerator = $configPeer
        NativeConfigurationGeneratorMilliseconds = $configPeerTiming[0].Milliseconds
        NativeReactiveUIGenerators = $reactive
        NativeToolkitGenerators = $toolkit
        CscPasses = $csc
        CustomAnalyzerCscDiagnostics = $cscDiagnostics
        CustomAnalyzerNativeDiagnostics = 0
        CustomAnalyzerRuntimeDlls = 0
        RuntimeResult = $runtimeMessage
        ResourceAuditAnalyzerReuse = $true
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
