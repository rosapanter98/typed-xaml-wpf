#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [string]$MSBuildPath,
    [switch]$Stress,
    [switch]$IncludeWindowsForms,
    [switch]$SdkOnly,
    [ValidateSet(10,11)][int]$SdkMajor
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if (!$IsWindows) { throw 'Native WPF verification requires Windows.' }
if ($SdkOnly -and $IncludeWindowsForms) { throw 'Use the Toolkit fixture for Windows Forms.' }
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')

if (![IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$receipt = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
$version = [string]$receipt.PackageVersion
if ($receipt.Passed -ne $true -or $receipt.PackageId -cne 'TypedXaml.Wpf' -or
    $version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or
    (Get-FileHash -LiteralPath $receipt.PackagePath).Hash -cne $receipt.PackageSHA256) {
    throw 'Expected an intact TypedXaml.Wpf package from Test-Native.ps1 (including -PackOnly).'
}

$feed = Join-Path $OutputRoot 'feed'
$artifacts = Join-Path $OutputRoot 'artifacts'
$source = Join-Path $OutputRoot 'source'
$app = Join-Path $source 'NativeBuildBenchmark'
$project = Join-Path $app 'NativeBuildBenchmark.csproj'
$view = Join-Path $app 'MainWindow.xaml'
$peer = Join-Path $source 'NativePeerConfigGenerator'
$temp = Join-Path $OutputRoot 'tmp'
New-Item -ItemType Directory -Path $feed,$app,$peer,$temp | Out-Null
Copy-Item -LiteralPath $receipt.PackagePath -Destination $feed
$configuration = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../global.json') -Raw | ConvertFrom-Json
if ($SdkMajor) { $configuration.sdk.version = "$SdkMajor.0.100" }
$configuration | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $source 'global.json')
Write-WpfConsumerConfig (Join-Path $source 'NuGet.Config') $feed $receipt.PackageId @('*')

$tests = Join-Path $PSScriptRoot '../tests'
foreach ($file in 'BuildEdit.csproj','BuildEdit.cs') {
    Copy-Item -LiteralPath (Join-Path $tests "NativeCompilerReuseBenchmark/$file") -Destination $source
}
Copy-Item -LiteralPath (Join-Path $tests 'NativePeerConfigGenerator/NativePeerConfigGenerator.csproj') -Destination $peer
Copy-Item -LiteralPath (Join-Path $tests 'NativePeerDiagnosticAnalyzer/ProbeLabelAnalyzer.cs') -Destination $peer
$fixture = Join-Path $tests 'NativeDesktopToolkitSmoke'
$major = ([version]$configuration.sdk.version).Major
Copy-WpfFixtureProject (Join-Path $fixture 'NameDemo.csproj') $project "net$major.0-windows"
$model = Join-Path $app 'Program.cs'
$xaml = [IO.File]::ReadAllText((Join-Path $fixture 'MainWindow.xaml'))
if ($SdkOnly) {
    [xml]$sdk = Get-Content -LiteralPath $project -Raw
    $toolkit = $sdk.SelectSingleNode("//PackageReference[@Include='CommunityToolkit.Mvvm']")
    [void]$toolkit.ParentNode.RemoveChild($toolkit)
    $sdk.Save($project)
    Copy-Item -LiteralPath (Join-Path $tests 'NativeCompilerReuseBenchmark/SdkProgram.cs') -Destination $model
    $xaml = $xaml.Replace('<Button Content="Reset" Command="{tx:Bind ResetNameCommand}" />',
        '<TextBlock Text="{tx:Bind Contract.Loan.Type.FullName, Mode=OneTime}" />')
} else {
    Copy-Item -LiteralPath (Join-Path $fixture 'Program.cs') -Destination $model
}
if ($IncludeWindowsForms) {
    # Use the SDK's real configuration inputs. Keep Forms' implicit Button and
    # Application imports out of the WPF fixture.
    [xml]$mixed = Get-Content -LiteralPath $project -Raw
    $mixed.Project.PropertyGroup.ImplicitUsings = 'disable'
    $forms = $mixed.CreateElement('UseWindowsForms')
    $forms.InnerText = 'true'
    [void]$mixed.Project.PropertyGroup.AppendChild($forms)
    $mixed.Save($project)

    # Two selected pages make Native fingerprint its in-memory peer output in
    # BindingContext, independently of the final Csc assembly.
    $program = [IO.File]::ReadAllText($model).Replace('var app = new Application',
        "ApplicationConfiguration.Initialize();`n        var app = new Application")
    [IO.File]::WriteAllText($model, "using System;`n$program`npublic partial class CommandProbe : UserControl { }`n")
    @'
<UserControl x:Class="NameDemo.CommandProbe"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:local="clr-namespace:NameDemo" xmlns:tx="urn:typed-xaml" tx:Scope.DataType="local:NameEditor">
    <Button Command="{tx:Bind ResetNameCommand}"/>
</UserControl>
'@ | Set-Content -LiteralPath (Join-Path $app 'CommandProbe.xaml')
}
[IO.File]::WriteAllText((Join-Path $source 'left.txt'), $xaml)
[IO.File]::WriteAllText((Join-Path $source 'right.txt'), $xaml.Replace('Name.Length is > 0', 'Name.Length is > 1'))

$environment = @{
    TEMP = $temp; TMP = $temp; NUGET_PACKAGES = Join-Path $OutputRoot 'packages'
    NUGET_HTTP_CACHE_PATH = Join-Path $OutputRoot 'http-cache'
    NUGET_SCRATCH = Join-Path $OutputRoot 'nuget-scratch'
    DOTNET_CLI_HOME = Join-Path $OutputRoot 'cli'
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'; DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = 'true'; DOTNET_NOLOGO = 'true'
    CI = 'false'; ContinuousIntegrationBuild = 'false'
}
$common = @('-m:1','-nr:false','-tl:off','-p:Configuration=Release','-p:UseSharedCompilation=false',
    "-p:ArtifactsPath=$artifacts",'-p:UseArtifactsOutput=true','-p:NuGetAudit=false',"-p:TypedXamlFixtureVersion=$version")

if ($MSBuildPath) { $MSBuildPath = (Get-Item -LiteralPath $MSBuildPath).FullName }
function Invoke-Probe([string[]]$Arguments) {
    if ($MSBuildPath -and $Arguments[0] -eq 'msbuild') {
        $remaining = $Arguments[1..($Arguments.Length - 1)]
        & $MSBuildPath @remaining
    } else { & dotnet @Arguments }
}

function Invoke-Step([string]$Step, [string[]]$Arguments) {
    $log = Join-Path $OutputRoot "$Step.log"
    Invoke-Probe $Arguments *> $log
    if ($LASTEXITCODE -ne 0 -or (Select-String -LiteralPath $log -Pattern 'warning (CS9057|CS8032|CS8784|CS8785|AD0001):' -Quiet)) {
        Get-Content -LiteralPath $log -Tail 20 | Write-Host
        throw "$Step failed. See $log"
    }
    Get-Content -LiteralPath $log -Raw
}

function Assert-FreshBuild([string]$Step, [string[]]$Options, [switch]$KeepXaml, [switch]$NewWorker) {
    if (!$KeepXaml) { [IO.File]::WriteAllText($view, $xaml.Replace('<StackPanel>', "<StackPanel Tag=""$Step"">")) }
    $probe = Join-Path $OutputRoot "$Step.txt"
    $log = Invoke-Step $Step (@('msbuild',$project,'-v:normal',"-p:ToolkitProbeLog=$probe") + $common + $Options)
    $expected = if ($NewWorker) { $log -match 'Native compiler worker pid=\d+ reused=false' }
        else { $log -notmatch 'Native compiler worker pid=' }
    if (!$expected -or (Get-Content -LiteralPath $probe -Raw).Trim() -ine 'NativeBuildBenchmark|false') {
        throw "Expected one fresh Native preparation in $Step."
    }
}

$previous = @{}
Push-Location $source
try {
    foreach ($name in $environment.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $environment[$name], 'Process')
    }
    $null = Invoke-Step 'restore' (@('msbuild',$project,'-t:Restore') + $common)
    $restored = Join-Path $env:NUGET_PACKAGES "typedxaml.wpf/$version/typedxaml.wpf.$version.nupkg"
    if ((Get-FileHash -LiteralPath $restored).Hash -cne $receipt.PackageSHA256) { throw 'Restored package mismatch.' }
    if ($SdkOnly -and !$MSBuildPath -and [version]($version.Split('-')[0]) -ge [version]'3.11.0') {
        Copy-Item -LiteralPath (Join-Path $tests 'NativeCompilerReuseBenchmark/MarkupEdit.cs') -Destination $source
        $library = [IO.Directory]::CreateDirectory((Join-Path $source 'MarkupLibrary')).FullName
        $libraryProject = Join-Path $library 'MarkupLibrary.csproj'
        @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net$major.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="TypedXaml.Wpf" Version="$version" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath $libraryProject
        $null = Invoke-Step 'markup-restore' (@('msbuild',$libraryProject,'-t:Restore') + $common)
        $null = Invoke-Step 'markup-edits' (@('msbuild','BuildEdit.csproj','-restore','-t:CheckMarkup','-v:minimal') + $common)
    }
    # Both the compiler host and the analyzer directory can supply a dependency.
    $siblings = if ($SdkOnly) {
        Join-Path (Split-Path -Parent $restored) 'buildTransitive/native/net8.0/ProbeDependency.dll'
    } else {
        Get-ChildItem (Join-Path $env:NUGET_PACKAGES 'communitytoolkit.mvvm') -Recurse -Filter 'CommunityToolkit.Mvvm.SourceGenerators.dll' |
            ForEach-Object { Join-Path $_.DirectoryName 'ProbeDependency.dll' }
    }
    if (!$siblings) { throw 'No generator dependency directory was found.' }
    foreach ($path in $siblings) { [IO.File]::WriteAllBytes($path, @(1,2,3)) }
    $assembly = Join-Path $artifacts 'bin/NativeBuildBenchmark/release/NativeBuildBenchmark.dll'
    Assert-FreshBuild 'cold'
    $store = Join-Path $artifacts 'obj/NativeBuildBenchmark/release/wxsg'
    if ($SdkOnly) {
        $baseline = Read-WxsgPublication $store
        [xml]$inputs = Get-Content -LiteralPath $baseline.InputsPath -Raw
        if ($baseline.Document.DocumentElement.GetAttribute('SdkReuse') -cne 'true' -or
            $baseline.Document.DocumentElement.HasAttribute('ToolkitReuse') -or
            ([version]$inputs.NativeCompilation.SdkVersion).Major -ne $major -or
            $inputs.NativeCompilation.TargetFramework -cne "net$major.0-windows") {
            throw "SDK worker not eligible. Blocker $($baseline.Document.DocumentElement.GetAttribute('ReuseBlockedBy'))."
        }
        # A changed compilation environment forces fresh preparation without a page edit.
        Assert-FreshBuild 'hot-on' @('-p:TypedXamlHotReload=true') -KeepXaml
        if (!(Read-WxsgPublication $store).Document.SelectSingleNode("//Source[@Kind='HotReloadSupport']")) {
            throw 'Hot Reload support was not generated.'
        }
        Assert-FreshBuild 'hot-off' -KeepXaml
        if ((Read-WxsgPublication $store).Document.SelectSingleNode("//Source[@Kind='HotReloadSupport']")) {
            throw 'Hot Reload support survived disabling it.'
        }
        $config = Join-Path $app '.editorconfig'
        [IO.File]::WriteAllText($config, "[*.cs]`nprobe = one")
        Assert-FreshBuild 'editorconfig-added' -KeepXaml
        $stamp = [IO.File]::GetLastWriteTimeUtc($config)
        [IO.File]::WriteAllText($config, "[*.cs]`nprobe = two")
        [IO.File]::SetLastWriteTimeUtc($config, $stamp)
        Assert-FreshBuild 'editorconfig-changed' -KeepXaml
    }
    if ($IncludeWindowsForms) {
        # Change just the SDK setting between two builds of the same page.
        Copy-Item -LiteralPath (Join-Path $source 'right.txt') -Destination $view -Force
        Assert-FreshBuild 'forms-baseline' @('-p:ApplicationVisualStyles=true','-p:TypedXamlReuseCompilerProcess=false') -KeepXaml
        $baseline = Read-WxsgPublication $store
        [xml]$inputs = Get-Content -LiteralPath $baseline.InputsPath -Raw
        $forms = @($inputs.NativeCompilation.Analyzers.Item |
            Where-Object { [IO.Path]::GetFileName($_.Path) -ceq 'System.Windows.Forms.Analyzers.CSharp.dll' })
        if ($forms.Count -ne 1) { throw 'Expected the Windows Forms analyzer in the compiler inputs.' }
        if ($baseline.Document.DocumentElement.GetAttribute('ToolkitReuse') -cne 'true') {
            throw "Mixed WPF and WinForms compiler reuse blocked by $($baseline.Document.DocumentElement.GetAttribute('ReuseBlockedBy'))."
        }
        $originalHash = (Get-FileHash -LiteralPath $assembly).Hash
        $originalContext = $baseline.Document.DocumentElement.GetAttribute('BindingContext')
        $common += '-p:ApplicationVisualStyles=false'
        Assert-FreshBuild 'forms-setting' -KeepXaml
        $changed = Read-WxsgPublication $store
        $changedContext = $changed.Document.DocumentElement.GetAttribute('BindingContext')
        $changedHash = (Get-FileHash -LiteralPath $assembly).Hash
        if (!$originalContext -or !$changedContext -or $originalContext -ceq $changedContext -or $originalHash -ceq $changedHash) {
            throw "Changing ApplicationVisualStyles must change both Native peer output and the compiled application. True context=$originalContext assembly=$originalHash. False context=$changedContext assembly=$changedHash."
        }
    }
    Assert-FreshBuild 'ci' @('-p:CI=true')
    Assert-FreshBuild 'continuous' @('-p:ContinuousIntegrationBuild=true')
    if ($IncludeWindowsForms) {
        # A generator configuration change rewrites both pages. Stock WPF
        # produces a different GeneratedInternalTypeHelper.g.cs for a single
        # page edit, so compare DLLs after the same single-page transition.
        Copy-Item -LiteralPath (Join-Path $source 'right.txt') -Destination $view -Force
        Assert-FreshBuild 'disabled' @('-p:TypedXamlReuseCompilerProcess=false') -KeepXaml
        $freshEditHash = (Get-FileHash -LiteralPath $assembly).Hash
    } else { Assert-FreshBuild 'disabled' @('-p:TypedXamlReuseCompilerProcess=false') }

    # BuildEdit asserts worker markers for each build, including initial launch and warm reuse.
    $samples = Invoke-Step 'edits' (@('msbuild','BuildEdit.csproj','-restore','-t:Measure','-v:minimal',
        '-p:BenchView=MainWindow.xaml','-p:BenchPairs=2','-p:BenchAutomatic=true') + $common)
    $rows = [regex]::Matches($samples, 'Sample [012] (left|right) (True|False) \d+ \d+ (\d+|-) ([A-F0-9]{64})')
    $hashes = @{}
    $workers = @(foreach ($row in $rows) {
        $tag = $row.Groups[1].Value
        $hash = $row.Groups[4].Value
        if ($hashes[$tag] -and $hashes[$tag] -cne $hash) { throw "Fresh and automatic assemblies differ for $tag. Previous=$($hashes[$tag]) current=$hash." }
        $hashes[$tag] = $hash
        if ($row.Groups[2].Value -eq 'True') { $row.Groups[3].Value }
    })
    if ($rows.Count -ne 6 -or $hashes.Count -ne 2 -or $workers.Count -ne 3 -or
        @($workers | Sort-Object -Unique).Count -ne 1 -or $hashes.left -eq $hashes.right) {
        throw 'Expected two different page versions and a single automatic worker across edits.'
    }
    if ($IncludeWindowsForms) {
        $warm = Read-WxsgPublication $store
        $warmContext = $warm.Document.DocumentElement.GetAttribute('BindingContext')
        if ($warmContext -cne $changedContext -or $hashes.right -cne $freshEditHash) {
            throw "The warm worker and fresh build disagree after changing ApplicationVisualStyles. Fresh context=$changedContext assembly=$freshEditHash. Warm context=$warmContext assembly=$($hashes.right)."
        }
    }
    $null = Invoke-Step 'runtime' @($assembly)
    $rotation = $null
    if ($Stress) {
        # Exercise retirement, a fresh start and another warm edit in the same MSBuild node.
        # Keep Csc isolated too so its server cannot pin the scratch directory.
        $session = Invoke-Step 'continuous' (@('msbuild','BuildEdit.csproj','-t:Measure','-v:minimal',
            '-p:BenchView=MainWindow.xaml','-p:BenchPairs=16','-p:BenchAutomatic=true','-p:BenchContinuous=true') + $common)
        $edits = [regex]::Matches($session, 'Sample \d+ (left|right) True \d+ \d+ (\d+) ([A-F0-9]{64}) (\d+)')
        if ($edits.Count -ne 34) { throw 'Expected 34 consecutive compiler requests.' }
        foreach ($edit in $edits) {
            if ($hashes[$edit.Groups[1].Value] -cne $edit.Groups[3].Value) { throw 'Assembly changed during continuous edits.' }
        }
        $rotation = [pscustomobject]@{
            Requests = $edits.Count
            FirstWorker = $edits[0].Groups[2].Value
            NextWorker = $edits[32].Groups[2].Value
            PeakSampledPrivateBytes = ($edits | ForEach-Object { [long]$_.Groups[4].Value } | Measure-Object -Maximum).Maximum
        }
    }

    $sourceReuse = [version]($version.Split('-')[0]) -ge [version]'3.11.0'
    if ($sourceReuse) {
        # Alternate in-process worker requests with fresh compiler processes.
        # Each source version must produce the same DLL on both paths.
        $original = [IO.File]::ReadAllText($model)
        [IO.File]::WriteAllText((Join-Path $source 'left.txt'), $original + "`ninternal class EditProbe { public int Value => 1; }`n")
        [IO.File]::WriteAllText((Join-Path $source 'right.txt'), $original + "`ninternal class EditProbe { public int Value => 2; }`n")
        $samples = Invoke-Step 'source-edits' (@('msbuild','BuildEdit.csproj','-t:Measure','-v:minimal',
            '-p:BenchView=Program.cs','-p:BenchPairs=1','-p:BenchAutomatic=true','-p:TypedXamlBuildProfile=true') + $common)
        $rows = [regex]::Matches($samples, 'Sample [01] (left|right) (True|False) \d+ \d+ (\d+|-) ([A-F0-9]{64})')
        $sourceHashes = @{}
        foreach ($row in $rows) {
            $tag = $row.Groups[1].Value
            $hash = $row.Groups[4].Value
            if ($sourceHashes[$tag] -and $sourceHashes[$tag] -cne $hash) { throw "Compiler reuse changed the C# edit result for $tag." }
            $sourceHashes[$tag] = $hash
        }
        $pages = if ($IncludeWindowsForms) { 2 } else { 1 }
        if ($rows.Count -ne 4 -or $sourceHashes.left -ceq $sourceHashes.right -or
            [regex]::Matches($samples, " 0 reused, $pages regenerated \|").Count -ne 4) {
            throw 'C# edits must revalidate all pages with both fresh and warm compilers.'
        }
    }

    foreach ($path in $siblings) {
        $stamp = [IO.File]::GetLastWriteTimeUtc($path)
        [IO.File]::WriteAllBytes($path, @(3,2,1))
        [IO.File]::SetLastWriteTimeUtc($path, $stamp)
    }
    Assert-FreshBuild 'same-stamp-replacement'

    # A C# rename invalidates the shared inputs even with unchanged XAML.
    $updated = [IO.File]::ReadAllText($model)
    if ($SdkOnly) {
        # Change a member that only exists in SDK generator output as well.
        $updated = $updated.Replace('[JsonSerializable(typeof(Loan))]',
            '[JsonSerializable(typeof(Loan), TypeInfoPropertyName = "LoanRecord")]')
    } else {
        $updated = $updated.Replace('private string name =', 'private string displayName =')
    }
    [IO.File]::WriteAllText($model, ($updated -creplace '\bName\b', 'DisplayName'))
    $stale = Join-Path $OutputRoot 'stale.log'
    Invoke-Probe (@('msbuild',$project,'-v:normal') + $common) *> $stale
    if ($LASTEXITCODE -eq 0 -or
        [bool](Select-String -LiteralPath $stale -Pattern 'Native compiler worker pid=\d+ reused=false' -Quiet) -ne $sourceReuse -or
        !(Select-String -LiteralPath $stale -Pattern 'MainWindow\.xaml\(.+error TX0215:' -Quiet) -or
        !(Select-String -LiteralPath $stale -Pattern 'MainWindow\.xaml\(.+error TX0201:' -Quiet)) {
        throw "Expected fresh diagnostics on the stale binding and expression. See $stale."
    }
    $xaml = $xaml -creplace '\bName\b', 'DisplayName'
    if ($SdkOnly) {
        if (!(Select-String -LiteralPath $stale -Pattern 'error TX0215:.*Contract\.Loan\.Type\.FullName' -Quiet)) {
            throw "The stale JSON context member escaped validation. See $stale."
        }
        $xaml = $xaml.Replace('Contract.Loan.Type', 'Contract.LoanRecord.Type')
    }
    Assert-FreshBuild 'repair' -NewWorker:$sourceReuse
    $null = Invoke-Step 'repaired-runtime' @($assembly)

    # Build two versions of the same assembly. Only the second contains a C# generator.
    $peerBuild = @('msbuild','NativePeerConfigGenerator/NativePeerConfigGenerator.csproj','-p:NoWarn=RS2008') + $common
    $peerOutput = Join-Path $artifacts 'bin/NativePeerConfigGenerator/release/NativePeerConfigGenerator.dll'
    $null = Invoke-Step 'analyzer' ($peerBuild + '-restore')
    $analyzerBytes = [IO.File]::ReadAllBytes($peerOutput)
    Copy-Item -LiteralPath (Join-Path $tests 'NativePeerConfigGenerator/PeerConfigGenerator.cs') -Destination $peer
    $null = Invoke-Step 'peer' ($peerBuild + '-t:Rebuild')
    $generatorBytes = [IO.File]::ReadAllBytes($peerOutput)
    # PE readers ignore trailing zeroes. Keep the path, size and write time identical.
    $length = [Math]::Max($analyzerBytes.Length, $generatorBytes.Length)
    [Array]::Resize([ref]$analyzerBytes, $length)
    [Array]::Resize([ref]$generatorBytes, $length)
    $installed = Join-Path $artifacts 'NativePeerConfigGenerator.dll'
    [IO.File]::WriteAllBytes($installed, $analyzerBytes)
    @'
<Project>
  <ItemGroup>
    <Analyzer Include="$(ArtifactsPath)/NativePeerConfigGenerator.dll" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath (Join-Path $app 'Directory.Build.targets')
    Assert-FreshBuild 'analyzer-added'
    [IO.File]::WriteAllText($view, $xaml)
    $eligible = Invoke-Step 'analyzer-edit' (@('msbuild',$project,'-v:normal') + $common)
    if ($eligible -notmatch 'Native compiler worker pid=') { throw 'Analyzer-only peer prevented automatic reuse.' }
    $unchanged = Join-Path $OutputRoot 'analyzer-unchanged.txt'
    $null = Invoke-Step 'analyzer-unchanged' (@('msbuild',$project,"-p:ToolkitProbeLog=$unchanged") + $common)
    if ((Get-Content -LiteralPath $unchanged -Raw).Trim() -ine 'NativeBuildBenchmark|true') {
        throw 'The analyzer-only build did not stabilize before replacement.'
    }

    # Replay a captured request after replacement to exercise the gap between
    # the task's signature pass and Roslyn's generator metadata scan.
    $publication = Read-WxsgPublication (Join-Path $artifacts 'obj/NativeBuildBenchmark/release/wxsg')
    [xml]$request = Get-Content -LiteralPath $publication.InputsPath -Raw
    foreach ($item in $request.SelectNodes('/NativeCompilation/Analyzers/Item')) {
        $file = $request.CreateElement('PeerFile', 'urn:typed-xaml:native-input-snapshot')
        $file.SetAttribute('Path', $item.Path)
        $file.SetAttribute('SHA256', (Get-FileHash -LiteralPath $item.Path).Hash)
        [void]$request.DocumentElement.AppendChild($file)
    }
    $captured = Join-Path $OutputRoot 'captured.xml'
    $request.Save($captured)
    $stamp = [IO.File]::GetLastWriteTimeUtc($installed)
    [IO.File]::WriteAllBytes($installed, $generatorBytes)
    [IO.File]::SetLastWriteTimeUtc($installed, $stamp)
    $compiler = Join-Path (Split-Path -Parent $restored) 'buildTransitive/native/net8.0/TypedXaml.Wpf.Compiler.dll'
    $replay = Join-Path $OutputRoot 'replay.log'
    $candidate = Join-Path $request.NativeCompilation.IntermediateDirectory 'wxsg/native-staging/captured/candidate'
    & dotnet $compiler $captured --candidate $candidate *> $replay
    if ($LASTEXITCODE -eq 0 -or !(Select-String -LiteralPath $replay -Pattern 'NativePeerConfigGenerator\.dll.*TX0306.*input changed' -Quiet)) {
        throw "Changed generator was not rejected during discovery. See $replay."
    }
    Assert-FreshBuild 'peer-replaced' -KeepXaml
    Assert-FreshBuild 'peer-edit'
    [pscustomobject]@{ Passed = $true; PackageVersion = $version; WorkerPid = $workers[0]; AssemblyHashes = $hashes;
        WindowsForms = $IncludeWindowsForms.IsPresent; SdkOnly = $SdkOnly.IsPresent; SdkMajor = $major; Rotation = $rotation } |
        ConvertTo-Json | Tee-Object -FilePath (Join-Path $OutputRoot 'result.json')
} finally {
    Pop-Location
    foreach ($name in $previous.Keys) {
        $value = $previous[$name]
        if ($null -eq $value) { $value = [NullString]::Value }
        [Environment]::SetEnvironmentVariable($name, $value, 'Process')
    }
}
