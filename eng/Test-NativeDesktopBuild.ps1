#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [Parameter(Mandatory)][string]$MSBuildPath,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$SdkVersion,
    [Parameter(Mandatory)][string]$StrongNameTool,
    [string]$RoslynToolPath,
    [switch]$IncludeToolkitPeer
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'The Native desktop MSBuild smoke requires Windows.' }
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')

if (![IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$run = [IO.Path]::GetFullPath($OutputRoot)
$verifiedRoot = (Resolve-Path -LiteralPath $VerificationRoot).ProviderPath.TrimEnd('\', '/')
if ($run.StartsWith($verifiedRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Use an OutputRoot outside VerificationRoot.'
}
$MSBuildPath = (Get-Item -LiteralPath $MSBuildPath).FullName
$StrongNameTool = (Get-Item -LiteralPath $StrongNameTool).FullName
if (!(Test-Path -LiteralPath $MSBuildPath -PathType Leaf) -or !(Test-Path -LiteralPath $StrongNameTool -PathType Leaf)) {
    throw 'MSBuildPath and StrongNameTool must point to the desktop MSBuild and strong-name executables.'
}
$framework = "net$(([version]$SdkVersion).Major).0"
$targetFramework = "$framework-windows"
$compiler = $null
if ($RoslynToolPath) {
    $RoslynToolPath = (Resolve-Path -LiteralPath $RoslynToolPath).ProviderPath
    $compiler = Join-Path $RoslynToolPath 'csc.exe'
    if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) { throw 'RoslynToolPath must contain the desktop csc.exe.' }
}

$receipt = Get-Content -LiteralPath (Join-Path $verifiedRoot 'result.json') -Raw | ConvertFrom-Json
$packageId = Get-WxsgVerifiedPackageId $receipt
$version = [string]$receipt.PackageVersion
if ($receipt.Passed -ne $true -or $receipt.Published -ne $false -or $packageId -cne 'TypedXaml.Wpf' -or
    $receipt.ProjectSettingsContract -cne 'TypedXaml' -or $version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') {
    throw 'Expected a successful local verification receipt for a Typed XAML development package.'
}
$archive = (Get-Item -LiteralPath $receipt.PackagePath).FullName
$hash = (Get-FileHash -LiteralPath $archive).Hash
if ($hash -cne $receipt.PackageSHA256) { throw 'The verified package archive changed.' }

$guide = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../docs/NativeDevelopment.md') -Raw
$section = [regex]::Match($guide, '(?ms)^### Start with one typed view\r?\n.*?(?=^#{1,3} |\z)')
$xaml = [regex]::Match($section.Value, '(?ms)^~~~xml\r?\n(?<code>.*?)^~~~[ \t]*\r?$').Groups['code'].Value
$code = [regex]::Match($section.Value, '(?ms)^~~~csharp\r?\n(?<code>.*?)^~~~[ \t]*\r?$').Groups['code'].Value
if (!$xaml -or !$code) { throw 'The documented one-view quickstart must supply XAML and C#.' }

$feed = Join-Path $run 'feed'
$packages = Join-Path $run 'packages'
$probe = Join-Path $run 'probe'
$temp = Join-Path $run 'tmp'
$cliHome = Join-Path $run 'cli'
$keyFile = Join-Path $temp 'NameDemo.snk'
New-Item -ItemType Directory -Path $feed, $packages, $probe, $temp, $cliHome | Out-Null
Copy-Item -LiteralPath $archive -Destination $feed
$quickstart = Join-Path $PSScriptRoot '../tests/NativeQuickstartSmoke'
$probeProject = Join-Path $probe 'NativeQuickstartSmoke.csproj'
Copy-WpfFixtureProject (Join-Path $quickstart 'NativeQuickstartSmoke.csproj') $probeProject $targetFramework
Copy-Item -LiteralPath (Join-Path $quickstart 'Program.cs') -Destination $probe
@{ sdk = @{ version = $SdkVersion; rollForward = 'disable' } } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'global.json')
$config = Join-Path $run 'NuGet.Config'
'<configuration><packageSources><clear /></packageSources><fallbackPackageFolders><clear /></fallbackPackageFolders></configuration>' |
    Set-Content -LiteralPath $config

function Invoke-Checked([string]$Step, [string]$Tool, [string[]]$Arguments) {
    $log = Join-Path $run "$Step.log"
    $PSNativeCommandUseErrorActionPreference = $false
    & $Tool @Arguments *> $log
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $log -Tail 35 | Write-Host
        throw "$Step failed. See $log."
    }
}

function Assert-EmbeddedBaml([string]$Assembly) {
    $image = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($Assembly))
    try {
        $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($image)
        $resources = @(foreach ($handle in $metadata.ManifestResources) {
            $resource = $metadata.GetManifestResource($handle)
            if ($resource.Implementation.IsNil -and $metadata.GetString($resource.Name) -ceq 'NameDemo.g.resources') {
                $resource
            }
        })
        if ($resources.Count -ne 1) { throw 'The final assembly must embed NameDemo.g.resources.' }

        $start = $image.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress + [int]$resources[0].Offset
        $section = $image.GetSectionData($start)
        $length = [BitConverter]::ToInt32([byte[]]$section.GetContent(0,4),0)
        $stream = [IO.MemoryStream]::new([byte[]]$section.GetContent(4,$length),$false)
        try {
            $reader = [Resources.ResourceReader]::new($stream)
            try {
                $entries = $reader.GetEnumerator()
                while ($entries.MoveNext()) {
                    if ($entries.Key -ceq 'mainwindow.baml') { return 'NameDemo.g.resources/mainwindow.baml' }
                }
            } finally { $reader.Dispose() }
        } finally { $stream.Dispose() }
        throw 'The final assembly does not embed the compiled MainWindow BAML.'
    } finally { $image.Dispose() }
}

function Assert-DesktopBaml([string]$Application, [string[]]$ExpectedDlls, [string]$SignatureStep) {
    $publication = Read-WxsgPublication (Join-Path $Application "obj/Release/$targetFramework/wxsg")
    $view = Join-Path $Application 'MainWindow.xaml'
    $prepared = @($publication.Document.SelectNodes('/NativeOutputs/Page') | Where-Object {
        $_.GetAttribute('OriginalPath') -ieq $view -and
        $_.GetAttribute('TargetPath') -ceq 'MainWindow.xaml' -and
        $_.GetAttribute('SourceItemGroup') -ceq 'Page' -and
        $_.GetAttribute('NamespaceOnly') -ceq 'false'
    })
    $factories = @($publication.Document.SelectNodes('/NativeOutputs/Source') | Where-Object {
        [IO.Path]::GetFileName($_.GetAttribute('Path')) -ceq 'NameDemo_MainWindow.native-bindings.g.cs'
    })
    if ($prepared.Count -ne 1 -or $factories.Count -ne 1) {
        throw 'The desktop build did not publish the prepared MainWindow and its generated binding source.'
    }

    $bin = Join-Path $Application "bin/Release/$targetFramework"
    $assembly = Join-Path $bin 'NameDemo.dll'
    $dlls = @(Get-ChildItem -LiteralPath $bin -Recurse -File -Filter '*.dll')
    $deps = Get-Content -LiteralPath (Join-Path $bin 'NameDemo.deps.json') -Raw | ConvertFrom-Json -AsHashtable
    $toolingAssets = @(
        foreach ($target in $deps.targets.Values) {
            foreach ($entry in $target.GetEnumerator()) {
                if ($entry.Key -notmatch '^(TypedXaml(?:\.[^/]+)?|XamlToCSharpGenerator(?:\.[^/]+)?)/') { continue }
                foreach ($kind in 'runtime', 'runtimeTargets', 'native', 'resources') {
                    foreach ($asset in $entry.Value[$kind].Keys) {
                        "$($entry.Key)/$kind/$asset"
                    }
                }
            }
        }
    )
    $expectedPaths = @($ExpectedDlls | ForEach-Object { Join-Path $bin $_ } | Sort-Object)
    if (($dlls.FullName | Sort-Object) -join '|' -cne ($expectedPaths -join '|') -or $toolingAssets.Count -ne 0) {
        throw "Expected exactly $($ExpectedDlls -join ', ') and no Typed XAML runtime assets. DLLs: $($dlls.Name -join ', '). Tooling assets: $($toolingAssets -join ', ')."
    }
    $identity = [Reflection.AssemblyName]::GetAssemblyName($assembly)
    if ($identity.GetPublicKeyToken().Length -eq 0) { throw 'The desktop compiler did not strong-name the WPF assembly.' }
    Invoke-Checked $SignatureStep $StrongNameTool @('-vf',$assembly)
    [pscustomobject]@{
        Assembly = $assembly
        BamlResource = Assert-EmbeddedBaml $assembly
        PublicKeyToken = [Convert]::ToHexString($identity.GetPublicKeyToken())
        InputsPath = $publication.InputsPath
        RuntimeDlls = @($dlls.Name | Sort-Object)
    }
}

function Test-DesktopToolkitPeer([string[]]$BuildOptions, [string]$CompilerVersion) {
    $application = Join-Path $run 'toolkit'
    New-Item -ItemType Directory -Path $application | Out-Null
    $source = Join-Path $PSScriptRoot '../tests/NativeDesktopToolkitSmoke'
    foreach ($file in 'MainWindow.xaml','Program.cs') {
        Copy-Item -LiteralPath (Join-Path $source $file) -Destination $application
    }

    $project = Join-Path $application 'NameDemo.csproj'
    Copy-WpfFixtureProject (Join-Path $source 'NameDemo.csproj') $project $targetFramework
    $toolkitVersion = '8.4.2'
    $toolkitConfig = Join-Path $application 'NuGet.Config'
    $escapedFeed = [Security.SecurityElement]::Escape($feed)
    @"
<configuration>
  <packageSources><clear /><add key="verified" value="$escapedFeed" /><add key="toolkit" value="https://api.nuget.org/v3/index.json" /></packageSources>
  <packageSourceMapping>
    <packageSource key="verified"><package pattern="TypedXaml.Wpf" /></packageSource>
    <packageSource key="toolkit"><package pattern="CommunityToolkit.Mvvm" /></packageSource>
  </packageSourceMapping>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
</configuration>
"@ | Set-Content -LiteralPath $toolkitConfig

    $packageOption = "-p:TypedXamlFixtureVersion=$version"
    Invoke-Checked 'toolkit-restore' dotnet @('restore',$project,'--configfile',$toolkitConfig,'-p:NuGetAudit=false',$packageOption)
    $toolkitRoot = Join-Path $packages "communitytoolkit.mvvm/$toolkitVersion"
    $toolkitArchive = Join-Path $toolkitRoot "communitytoolkit.mvvm.$toolkitVersion.nupkg"
    $toolkitHash = (Get-FileHash -LiteralPath $toolkitArchive).Hash
    $prepareLog = Join-Path $run 'toolkit-native-prepare.txt'
    $options = @($project) + $BuildOptions + @($packageOption,"-p:ToolkitProbeLog=$prepareLog")
    $compilerFloor = $compiler -and $CompilerVersion -match '^4\.8\.'
    if ($compilerFloor) { $options += '-p:CompilerApiVersion=roslyn4.8' }
    Invoke-Checked 'toolkit-build' $MSBuildPath $options
    $buildLog = Join-Path $run 'toolkit-build.log'
    if (Select-String -LiteralPath $buildLog -Pattern 'warning (CS9057|CS8032|CS8784|CS8785|AD0001):' -Quiet) {
        throw 'The Toolkit desktop build reported an analyzer load or execution failure.'
    }

    $preparations = @(Get-Content -LiteralPath $prepareLog)
    if ($preparations.Count -ne 1 -or $preparations[0] -ine 'NameDemo|false') {
        throw 'Expected exactly one cold Native Toolkit preparation in the owning project.'
    }
    $temporaryStart = @(Select-String -LiteralPath $buildLog -Pattern 'is building ".*_wpftmp\.csproj".*\(_CompileTemporaryAssembly target\(s\)\)')
    $temporaryEnd = @(Select-String -LiteralPath $buildLog -Pattern '^Done Building Project ".*_wpftmp\.csproj" \(_CompileTemporaryAssembly target\(s\)\)')
    $csc = @(Select-String -LiteralPath $buildLog -Pattern '[\\/]csc(?:\.exe|\.dll)"?\s+/noconfig(?:\s|$)')
    if ($csc.Count -ne 2 -or $temporaryStart.Count -ne 1 -or $temporaryEnd.Count -ne 1 -or
        $csc[0].LineNumber -le $temporaryStart[0].LineNumber -or $csc[0].LineNumber -ge $temporaryEnd[0].LineNumber -or
        $csc[1].LineNumber -le $temporaryEnd[0].LineNumber) {
        throw 'Expected exactly one real Csc invocation in the WPF temporary build and one in the final project.'
    }
    $generator = 'CommunityToolkit.Mvvm.SourceGenerators.dll'
    $compilerAssets = @(foreach ($invocation in $csc) {
        if ($compiler -and $invocation.Line.IndexOf($compiler, [StringComparison]::OrdinalIgnoreCase) -lt 0) {
            throw 'A Toolkit Csc invocation did not use the requested desktop compiler.'
        }
        $allAnalyzers = @([regex]::Matches($invocation.Line, '/analyzer:(?:"(?<path>[^"]+)"|(?<path>[^\s"]+))') |
            ForEach-Object { $_.Groups['path'].Value })
        $packageAnalyzer = @($allAnalyzers | Where-Object { [IO.Path]::GetFileName($_) -eq 'XamlToCSharpGenerator.Generator.WPF.dll' })
        if ($packageAnalyzer.Count -ne [int]($invocation.LineNumber -gt $temporaryEnd[0].LineNumber)) {
            throw 'Only the final Csc invocation should receive the Typed XAML analyzer, exactly once.'
        }
        $analyzers = @($allAnalyzers | Where-Object { [IO.Path]::GetFileName($_) -ceq $generator })
        if ($analyzers.Count -ne 1) { throw 'Each Csc invocation must receive the Toolkit generator exactly once.' }
        $asset = [IO.Path]::GetFullPath($analyzers[0])
        $relative = [IO.Path]::GetRelativePath($toolkitRoot,$asset).Replace('\','/')
        if ($relative -cnotmatch '^analyzers/dotnet/roslyn[0-9.]+/cs/CommunityToolkit\.Mvvm\.SourceGenerators\.dll$' -or
            ($compilerFloor -and $relative -cne "analyzers/dotnet/roslyn4.3/cs/$generator") -or
            !(Test-Path -LiteralPath $asset -PathType Leaf)) {
            throw "Unexpected Toolkit analyzer asset for the chosen Csc: $asset."
        }
        $asset
    })
    if ($compilerAssets[0] -ine $compilerAssets[1]) {
        throw 'The WPF temporary and final projects did not use the same Toolkit generator.'
    }

    $output = Assert-DesktopBaml $application @('NameDemo.dll','CommunityToolkit.Mvvm.dll') 'toolkit-signature'
    [xml]$manifest = Get-Content -LiteralPath $output.InputsPath -Raw
    $analyzers = @($manifest.SelectNodes('/NativeCompilation/Analyzers/Item') | Where-Object {
        [IO.Path]::GetFileName($_.GetAttribute('Path')) -ceq $generator
    })
    if ($analyzers.Count -ne 1 -or $analyzers[0].GetAttribute('Path') -ine $compilerAssets[0]) {
        throw 'The Native preparation must receive the same Toolkit generator as Csc exactly once.'
    }

    Invoke-Checked 'toolkit-runtime' dotnet @($output.Assembly)
    $runtime = (Get-Content -LiteralPath (Join-Path $run 'toolkit-runtime.log') -Raw).Trim()
    if ($runtime -cne 'Desktop Toolkit view passed typed property writeback, expression, and command.' -or
        (Get-FileHash -LiteralPath $toolkitArchive).Hash -cne $toolkitHash) {
        throw 'The signed Toolkit BAML app failed its runtime check or the restored Toolkit archive changed.'
    }
    # The model member exists only after the peer generator runs. Change just
    # that generator input first, leaving both authored XAML uses untouched.
    $model = Join-Path $application 'Program.cs'
    $view = Join-Path $application 'MainWindow.xaml'
    $updated = [IO.File]::ReadAllText($model).Replace('private string name =', 'private string displayName =')
    [IO.File]::WriteAllText($model, ($updated -creplace '\bName\b', 'DisplayName'))
    $staleLog = Join-Path $run 'toolkit-stale.log'
    $PSNativeCommandUseErrorActionPreference = $false
    & $MSBuildPath @options *> $staleLog
    if ($LASTEXITCODE -eq 0 -or
        !(Select-String -LiteralPath $staleLog -Pattern 'MainWindow\.xaml\(.+error TX0215:' -Quiet) -or
        !(Select-String -LiteralPath $staleLog -Pattern 'MainWindow\.xaml\(.+error TX0201:' -Quiet)) {
        throw "Expected errors for both the stale typed path and expression. See $staleLog."
    }
    [IO.File]::WriteAllText($view, ([IO.File]::ReadAllText($view) -creplace '\bName\b', 'DisplayName'))
    Invoke-Checked 'toolkit-repair' $MSBuildPath $options
    Invoke-Checked 'toolkit-repair-runtime' dotnet @($output.Assembly)
    if ((Get-Content -LiteralPath (Join-Path $run 'toolkit-repair-runtime.log') -Raw).Trim() -cne $runtime) {
        throw 'The incremental Toolkit repair did not restore the generated property and command.'
    }

    [pscustomobject]@{
        Passed = $true
        PackageVersion = $toolkitVersion
        PackageSHA256 = $toolkitHash
        GeneratorAsset = [IO.Path]::GetRelativePath($toolkitRoot,$compilerAssets[0]).Replace('\','/')
        TemporaryCscLine = $csc[0].LineNumber
        FinalCscLine = $csc[1].LineNumber
        NativePreparationRuns = $preparations.Count
        NativeGeneratorInputs = $analyzers.Count
        BamlResource = $output.BamlResource
        StrongNameVerified = $true
        RuntimeDlls = $output.RuntimeDlls
        ToolingRuntimeAssets = 0
        Runtime = $runtime
    }
}

$environment = @{
    DOTNET_CLI_HOME = $cliHome
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = 'true'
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
Push-Location $run
try {
    foreach ($name in $environment.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $environment[$name], 'Process')
    }

    Invoke-Checked 'sdk' dotnet @('--version')
    $sdk = (Get-Content -LiteralPath (Join-Path $run 'sdk.log') -Raw).Trim()
    if ($sdk -cne $SdkVersion) { throw "dotnet selected SDK $sdk, expected $SdkVersion." }
    Invoke-Checked 'new' dotnet @('new','wpf','-n','NameDemo','--framework',$framework,'--no-restore')

    $application = Join-Path $run 'NameDemo'
    $project = Join-Path $application 'NameDemo.csproj'
    Invoke-Checked 'add-package' dotnet @('add',$project,'package',$packageId,'--version',$version,'--no-restore')
    [IO.File]::WriteAllText((Join-Path $application 'MainWindow.xaml'), $xaml)
    [IO.File]::WriteAllText((Join-Path $application 'MainWindow.xaml.cs'), $code)
    Invoke-Checked 'restore' dotnet @('restore',$project,'--configfile',$config,'--source',$feed,'-p:NuGetAudit=false')

    $id = $packageId.ToLowerInvariant()
    $normalizedVersion = $version.ToLowerInvariant()
    $cached = Join-Path $packages "$id/$normalizedVersion/$id.$normalizedVersion.nupkg"
    if ((Get-FileHash -LiteralPath $cached).Hash -cne $hash) { throw 'The project restored different package bytes.' }

    Invoke-Checked 'desktop' $MSBuildPath @($project,'-nologo',
        '-getProperty:MSBuildRuntimeType,MSBuildVersion,NETCoreSdkVersion,TargetFramework,TypedXamlEnabled')
    $hostInfo = (Get-Content -LiteralPath (Join-Path $run 'desktop.log') -Raw | ConvertFrom-Json).Properties
    if ($hostInfo.MSBuildRuntimeType -cne 'Full' -or $hostInfo.NETCoreSdkVersion -cne $SdkVersion -or
        $hostInfo.TargetFramework -cne $targetFramework -or
        $hostInfo.TypedXamlEnabled -cne 'true') {
        throw "Expected Full desktop MSBuild, SDK $SdkVersion and the Native $targetFramework project. See desktop.log."
    }

    $csp = [Security.Cryptography.CspParameters]::new()
    $csp.Flags = [Security.Cryptography.CspProviderFlags]::CreateEphemeralKey
    $key = [Security.Cryptography.RSACryptoServiceProvider]::new(2048, $csp)
    try { [IO.File]::WriteAllBytes($keyFile, $key.ExportCspBlob($true)) } finally { $key.Dispose() }

    $build = @('-t:Build','-nologo','-m:1','-nr:false','-v:normal','-p:Configuration=Release',
        '-p:UseSharedCompilation=false','-p:SignAssembly=true','-p:DelaySign=false','-p:PublicSign=false',
        "-p:AssemblyOriginatorKeyFile=$keyFile")
    $compilerVersion = $null
    if ($compiler) {
        Invoke-Checked 'compiler' $compiler @('/version')
        $compilerVersion = (Get-Content -LiteralPath (Join-Path $run 'compiler.log') -Raw).Trim()
        $build += @("-p:CscToolPath=$RoslynToolPath",'-p:CscToolExe=csc.exe')
    }
    Invoke-Checked 'build' $MSBuildPath (@($project) + $build)
    $buildLog = Join-Path $run 'build.log'
    if ((Select-String -LiteralPath $buildLog -Pattern 'warning (CS9057|CS8032|CS8784|CS8785|AD0001):' -Quiet) -or
        ($compiler -and !(Select-String -LiteralPath $buildLog -SimpleMatch $compiler -Quiet))) {
        throw "The desktop build did not verify healthy compiler execution. See $buildLog."
    }

    $output = Assert-DesktopBaml $application @('NameDemo.dll') 'signature'

    Invoke-Checked 'build-probe' dotnet @('build',$probeProject,'-c','Release',
        '--disable-build-servers','-p:UseSharedCompilation=false')
    Invoke-Checked 'runtime' dotnet @((Join-Path $probe "bin/Release/$targetFramework/NativeQuickstartSmoke.dll"),$output.Assembly)
    $runtime = (Get-Content -LiteralPath (Join-Path $run 'runtime.log') -Raw).Trim()
    $toolkitPeer = if ($IncludeToolkitPeer) { Test-DesktopToolkitPeer $build $compilerVersion }
    if ($runtime -cne 'Detached typed edit, writeback, and conditional label passed.' -or
        (Get-FileHash -LiteralPath $archive).Hash -cne $hash -or (Get-FileHash -LiteralPath $cached).Hash -cne $hash) {
        throw 'The signed Native BAML probe failed or the verified package bytes changed.'
    }

    $result = [ordered]@{
        Passed = $true; PackageId = $packageId; PackageVersion = $version; PackageSHA256 = $hash
        MSBuildPath = $MSBuildPath; MSBuildRuntimeType = $hostInfo.MSBuildRuntimeType; MSBuildVersion = $hostInfo.MSBuildVersion
        SdkVersion = $sdk; CompilerVersion = $compilerVersion; TargetFramework = $hostInfo.TargetFramework
        BamlResource = $output.BamlResource; StrongNameVerified = $true
        PublicKeyToken = $output.PublicKeyToken
        AddedRuntimeDlls = 0; ToolingRuntimeAssets = 0; Runtime = $runtime
    }
    if ($IncludeToolkitPeer) { $result.ToolkitPeer = $toolkitPeer }
    $result | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $run 'result.json')
    Get-Content -LiteralPath (Join-Path $run 'result.json')
} finally {
    try {
        if (Test-Path -LiteralPath $keyFile -PathType Leaf) { Remove-Item -LiteralPath $keyFile }
    } finally {
        Pop-Location
        foreach ($name in $previous.Keys) {
            $value = $previous[$name]
            if ($null -eq $value) { $value = [NullString]::Value }
            [Environment]::SetEnvironmentVariable($name, $value, 'Process')
        }
    }
}
