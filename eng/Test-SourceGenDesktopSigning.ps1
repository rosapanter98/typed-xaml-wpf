#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [Parameter(Mandatory)][string]$MSBuildPath,
    [Parameter(Mandatory)][string]$StrongNameTool,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$SdkVersion,
    [string]$RoslynToolPath,
    [ValidateSet('net8.0-windows','net48')][string]$TargetFramework = 'net8.0-windows'
)
$ErrorActionPreference = 'Stop'
$TargetFramework = $TargetFramework.ToLowerInvariant()
$isFrameworkApp = $TargetFramework -ceq 'net48'
$targetFile = if ($isFrameworkApp) { 'SourceGenDesktopSigningSmoke.exe' } else { 'SourceGenDesktopSigningSmoke.dll' }
if (-not $IsWindows) { throw 'The signing smoke requires Windows.' }
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')

if (-not [IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$MSBuildPath = (Resolve-Path -LiteralPath $MSBuildPath).Path
$StrongNameTool = (Resolve-Path -LiteralPath $StrongNameTool).Path
$compiler = $null
if ($RoslynToolPath) {
    $RoslynToolPath = (Resolve-Path -LiteralPath $RoslynToolPath).Path
    $compiler = Join-Path $RoslynToolPath 'csc.exe'
    if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) { throw 'RoslynToolPath must contain the desktop csc.exe.' }
}
$receipt = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if ($receipt.Passed -ne $true -or $receipt.Published -ne $false) {
    throw 'VerificationRoot must contain a successful local package verification.'
}
$packageId = Get-WxsgVerifiedPackageId $receipt
$version = [string]$receipt.PackageVersion
if ($version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid verified package version.' }
$archive = [IO.Path]::GetFullPath([string]$receipt.PackagePath)
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
if ($hash -cne $receipt.PackageSHA256) { throw 'The verified package archive changed.' }

$source = Join-Path $OutputRoot 'source'
$temp = Join-Path $OutputRoot 'tmp'
$packages = Join-Path $OutputRoot 'packages'
$feed = Join-Path $OutputRoot 'feed'
foreach ($path in $source, $temp, $packages, $feed) { [void][IO.Directory]::CreateDirectory($path) }
Copy-Item -LiteralPath $archive -Destination $feed
$fixture = Join-Path $PSScriptRoot '../tests/SourceGenDesktopSigningSmoke'
# An authored project can use WPF's temporary suffix without being a temporary build.
$projectName = 'SourceGenDesktopSigningSmoke_wpftmp'
$project = Join-Path $source "$projectName.csproj"
Copy-Item -LiteralPath (Join-Path $fixture 'SourceGenDesktopSigningSmoke.csproj') -Destination $project
foreach ($file in 'View.xaml','Palette.xaml','Program.cs','xaml-sourcegen.config.json') {
    Copy-Item -LiteralPath (Join-Path $fixture $file) -Destination $source
}
if ($SdkVersion) {
    @{ sdk = @{ version = $SdkVersion; rollForward = 'disable' } } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $source 'global.json')
} else {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../global.json') -Destination $source
}
$config = Join-Path $source 'NuGet.Config'
'<configuration><packageSources><clear /></packageSources><fallbackPackageFolders><clear /></fallbackPackageFolders></configuration>' |
    Set-Content -LiteralPath $config

function Invoke-Checked([string]$LogName, [string]$Tool, [string[]]$Arguments) {
    $log = Join-Path $OutputRoot "$LogName.log"
    & $Tool @Arguments *> $log
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $log -Tail 35 | Write-Host
        throw "$LogName failed. See $log"
    }
}

function Invoke-FixtureRuntime([string]$LogName, [string]$Assembly) {
    if ($isFrameworkApp) {
        Invoke-Checked $LogName $Assembly @()
    } else {
        Invoke-Checked $LogName dotnet @($Assembly)
    }
    $result = (Get-Content -LiteralPath (Join-Path $OutputRoot "$LogName.log") -Raw).Trim()
    if ($result -cne 'SourceGen view and deferred BAML passed.') {
        throw "$LogName did not verify the SourceGen view and deferred BAML."
    }
}

function Get-OutputIdentity([string]$Path) {
    "$((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash)/$([IO.File]::GetLastWriteTimeUtc($Path).Ticks)"
}

function Assert-PortablePdbPair([string]$Assembly, [string]$Pdb) {
    $image = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($Assembly))
    try {
        $provider = [Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream(
            [IO.File]::OpenRead($Pdb), [Reflection.Metadata.MetadataStreamOptions]::Default, 0)
        try {
            $entry = @($image.ReadDebugDirectory() | Where-Object Type -EQ CodeView)
            $id = [byte[]]$provider.GetMetadataReader().DebugMetadataHeader.Id
            if ($entry.Length -ne 1 -or $id.Length -ne 20 -or
                $image.ReadCodeViewDebugDirectoryData($entry[0]).Guid -ne [Guid]::new([byte[]]$id[0..15]) -or
                $entry[0].Stamp -ne [BitConverter]::ToUInt32($id, 16)) {
                throw 'The recovered signed assembly and portable PDB do not match.'
            }
        } finally { $provider.Dispose() }
    } finally { $image.Dispose() }
}

function Test-InterruptedBamlPublication([string]$Assembly, [string]$BeforeRewrite, [string[]]$Options) {
    $intermediate = Split-Path -Parent $BeforeRewrite
    $intermediateAssembly = Join-Path $intermediate (Split-Path -Leaf $Assembly)
    $intermediatePdb = [IO.Path]::ChangeExtension($intermediateAssembly, '.pdb')
    $pdb = [IO.Path]::ChangeExtension($Assembly, '.pdb')
    $stamp = Join-Path $intermediate 'wxsg/baml-injected.stamp'
    $marker = Join-Path $intermediate 'wxsg/baml-injection.pending'
    if (Test-Path -LiteralPath $marker) { throw 'A successful SourceGen rewrite left a pending marker.' }
    $priorAssembly = Get-OutputIdentity $Assembly
    $priorPdb = Get-OutputIdentity $pdb

    # Hold only the existing intermediate DLL. Markup pass 2 can read it, but the
    # rewriter cannot finish publication. Retire the stamp to exercise the actual rewriter.
    [IO.File]::Delete($stamp)
    $lock = [IO.File]::Open($intermediateAssembly, 'Open', 'Read', 'Read')
    $failedLog = Join-Path $OutputRoot 'Full-interrupted-build.log'
    try {
        & $MSBuildPath @Options *> $failedLog
        $failedExit = $LASTEXITCODE
    } finally { $lock.Dispose() }
    if ($failedExit -eq 0 -or
        !(Select-String -LiteralPath $failedLog -SimpleMatch -Pattern 'could not publish or restore the original assembly/PDB pair' -Quiet) -or
        !(Test-Path -LiteralPath $marker -PathType Leaf)) {
        throw "The failed SourceGen publication did not retain its recovery marker. See $failedLog"
    }
    if ((Get-OutputIdentity $Assembly) -cne $priorAssembly -or (Get-OutputIdentity $pdb) -cne $priorPdb) {
        throw 'The interrupted intermediate rewrite changed a successful prior build output.'
    }
    Invoke-FixtureRuntime 'Full-prior-runtime' $Assembly

    # Model the partial bytes that can remain when the process cannot run its rollback.
    $record = [IO.File]::ReadAllText($marker)
    [IO.File]::WriteAllBytes($intermediateAssembly, [byte[]]@(0x4d, 0x5a))
    [IO.File]::WriteAllBytes($intermediatePdb, [byte[]]@(0x42, 0x53))

    $partialAssembly = Get-OutputIdentity $intermediateAssembly
    $partialPdb = Get-OutputIdentity $intermediatePdb
    $foreignRecord = @((Join-Path $source 'different.csproj'), $intermediateAssembly, '1')
    [IO.File]::WriteAllLines($marker, $foreignRecord)
    $foreignLog = Join-Path $OutputRoot 'Full-foreign-marker.log'
    & $MSBuildPath @Options *> $foreignLog
    if ($LASTEXITCODE -eq 0 -or
        !(Select-String -LiteralPath $foreignLog -SimpleMatch -Pattern 'error TX0316:' -Quiet) -or
        (Get-OutputIdentity $intermediateAssembly) -cne $partialAssembly -or
        (Get-OutputIdentity $intermediatePdb) -cne $partialPdb -or
        [IO.File]::ReadAllText($marker).TrimEnd() -cne ($foreignRecord -join [Environment]::NewLine)) {
        throw "The recovery did not reject a foreign marker and preserve its existing outputs. See $foreignLog"
    }

    # A raw CoreClean can encounter recovery before the standard Clean targets
    # take the lease. Model a preceding writer leaving its record before acquisition.
    [IO.File]::Delete($marker)
    $lateRecord = Join-Path $OutputRoot 'late-recovery.record'
    [IO.File]::WriteAllLines($lateRecord, $foreignRecord)
    $lateLog = Join-Path $OutputRoot 'Full-late-marker-coreclean.log'
    & $MSBuildPath @Options '-t:CoreClean' "-p:FixtureLateRecoveryRecord=$lateRecord" *> $lateLog
    if ($LASTEXITCODE -eq 0 -or
        !(Select-String -LiteralPath $lateLog -SimpleMatch -Pattern 'Staged the SourceGen recovery record after acquiring the lease.' -Quiet) -or
        !(Select-String -LiteralPath $lateLog -SimpleMatch -Pattern 'error TX0316:' -Quiet) -or
        (Get-OutputIdentity $intermediateAssembly) -cne $partialAssembly -or
        (Get-OutputIdentity $intermediatePdb) -cne $partialPdb -or
        (Get-OutputIdentity $Assembly) -cne $priorAssembly -or (Get-OutputIdentity $pdb) -cne $priorPdb -or
        [IO.File]::ReadAllText($marker).TrimEnd() -cne ($foreignRecord -join [Environment]::NewLine)) {
        throw "CoreClean did not reject a recovery record that arrived during lease acquisition. See $lateLog"
    }

    [IO.File]::WriteAllText($marker, $record)
    Invoke-Checked 'Full-recovery-build' $MSBuildPath $Options
    $recoveryLog = Join-Path $OutputRoot 'Full-recovery-build.log'
    if (!(Select-String -LiteralPath $recoveryLog -SimpleMatch -Pattern 'Recovered interrupted SourceGen BAML publication' -Quiet) -or
        !(Select-String -LiteralPath $recoveryLog -SimpleMatch -Pattern 'WxsgInjectBaml: assembly rewritten successfully' -Quiet) -or
        !(Test-Path -LiteralPath $stamp -PathType Leaf) -or (Test-Path -LiteralPath $marker)) {
        throw "A normal Build did not recover and publish a full deferred BAML rewrite. See $recoveryLog"
    }
    Assert-PortablePdbPair $Assembly $pdb
    Invoke-Checked 'Full-recovery-signature' $StrongNameTool @('-vf', $Assembly)
    Invoke-FixtureRuntime 'Full-recovery-runtime' $Assembly

    $healthyOutputs = @($intermediateAssembly, $intermediatePdb, $stamp, $Assembly, $pdb)
    $healthyBefore = $healthyOutputs | ForEach-Object { Get-OutputIdentity $_ }
    Invoke-Checked 'Full-incremental-build' $MSBuildPath $Options
    $healthyAfter = $healthyOutputs | ForEach-Object { Get-OutputIdentity $_ }
    if (Compare-Object -ReferenceObject $healthyBefore -DifferenceObject $healthyAfter -SyncWindow 0) {
        throw 'A healthy incremental build rewrote the recovered outputs.'
    }

    [IO.File]::WriteAllText($marker, $record)
    $unowned = Join-Path $intermediate 'wxsg/test-unowned.txt'
    [IO.File]::WriteAllText($unowned, 'preserve')
    Invoke-Checked 'Full-recovery-clean' $MSBuildPath ($Options + '-t:Clean')
    if ((Test-Path -LiteralPath $marker) -or (Test-Path -LiteralPath $stamp) -or
        (Test-Path -LiteralPath $intermediateAssembly) -or (Test-Path -LiteralPath $intermediatePdb) -or
        (Test-Path -LiteralPath $Assembly) -or [IO.File]::ReadAllText($unowned) -cne 'preserve') {
        throw 'Clean failed to clear the interrupted publication and preserve unrelated files.'
    }
}

$environment = @{
    TEMP = $temp
    TMP = $temp
    DOTNET_CLI_HOME = Join-Path $OutputRoot 'cli'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    NUGET_HTTP_CACHE_PATH = Join-Path $OutputRoot 'http-cache'
    NUGET_SCRATCH = Join-Path $OutputRoot 'nuget-scratch'
    UseSharedCompilation = 'false'
    MSBUILDDISABLENODEREUSE = '1'
}
$previous = @{}
$privateKey = Join-Path $OutputRoot 'fixture private.snk'
$publicKey = Join-Path $OutputRoot 'fixture public.snk'
Push-Location -LiteralPath $source
try {
    foreach ($name in $environment.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $environment[$name], 'Process')
    }
    Invoke-Checked 'desktop' $MSBuildPath @($project, '-nologo', "-p:TargetFramework=$TargetFramework",
        '-getProperty:MSBuildRuntimeType,MSBuildVersion,NETCoreSdkVersion,TargetFramework,MSBuildProjectName,_TargetAssemblyProjectName')
    $hostInfo = (Get-Content -LiteralPath (Join-Path $OutputRoot 'desktop.log') -Raw | ConvertFrom-Json).Properties
    if ($hostInfo.MSBuildRuntimeType -cne 'Full') { throw 'MSBuildPath must point to desktop MSBuild.' }
    if ($hostInfo.MSBuildProjectName -cne $projectName -or $hostInfo._TargetAssemblyProjectName) {
        throw 'The signing fixture must be an authored project with the WPF temporary suffix.'
    }
    if ($hostInfo.TargetFramework -cne $TargetFramework) {
        throw "Desktop MSBuild selected $($hostInfo.TargetFramework), expected $TargetFramework."
    }
    if ($SdkVersion -and $hostInfo.NETCoreSdkVersion -cne $SdkVersion) {
        throw "Desktop MSBuild selected SDK $($hostInfo.NETCoreSdkVersion), expected $SdkVersion."
    }
    $compilerVersion = $null
    if ($compiler) {
        Invoke-Checked 'compiler' $compiler @('/version')
        $compilerVersion = (Get-Content -LiteralPath (Join-Path $OutputRoot 'compiler.log') -Raw).Trim()
    }

    $csp = [Security.Cryptography.CspParameters]::new()
    $csp.Flags = [Security.Cryptography.CspProviderFlags]::CreateEphemeralKey
    $key = [Security.Cryptography.RSACryptoServiceProvider]::new(2048, $csp)
    try {
        [IO.File]::WriteAllBytes($privateKey, $key.ExportCspBlob($true))
        [IO.File]::WriteAllBytes($publicKey, $key.ExportCspBlob($false))
    } finally { $key.Dispose() }

    $addedRuntimeDlls = 0
    $identities = foreach ($mode in 'Full', 'Delay', 'Public') {
        $artifacts = Join-Path $OutputRoot $mode
        $keyFile = if ($mode -eq 'Full') { $privateKey } else { $publicKey }
        $options = @($project, '-nologo', '-m:1', '-nr:false', '-v:normal', '-p:Configuration=Release',
            "-p:TargetFramework=$TargetFramework", "-p:ArtifactsPath=$artifacts", '-p:UseArtifactsOutput=true', "-p:WxsgPackageId=$packageId",
            "-p:WxsgPackageVersion=$version", "-p:FixtureSigningKey=$keyFile", "-p:DelaySign=$($mode -eq 'Delay')",
            "-p:PublicSign=$($mode -eq 'Public')", "-p:RestorePackagesPath=$packages", "-p:RestoreConfigFile=$config",
            "-p:RestoreSources=$feed", '-p:RestoreFallbackFolders=', '-p:RestoreAdditionalProjectFallbackFolders=',
            '-p:RestoreAdditionalProjectSources=', '-p:NuGetAudit=false', '-p:ImportDirectoryBuildProps=false',
            '-p:ImportDirectoryBuildTargets=false', '-p:ImportDirectoryPackagesProps=false')
        if ($compiler) { $options += @("-p:CscToolPath=$RoslynToolPath", '-p:CscToolExe=csc.exe') }
        # Use the selected SDK for restore so the desktop toolset only needs to build.
        Invoke-Checked "$mode-restore" dotnet (@('msbuild', '-t:Restore') + $options)
        if ($mode -eq 'Full') {
            $jsonPath = Join-Path $source 'xaml-sourcegen.config.json'
            $validJson = [IO.File]::ReadAllText($jsonPath)
            $jsonLog = Join-Path $OutputRoot 'invalid-json.log'
            try {
                [IO.File]::WriteAllText($jsonPath, '{ invalid')
                & $MSBuildPath @options *> $jsonLog
                if ($LASTEXITCODE -eq 0 -or
                    !(Select-String -LiteralPath $jsonLog -Pattern 'error TX0916:.*Invalid JSON' -Quiet)) {
                    throw "Desktop SourceGen did not parse and report invalid JSON. See $jsonLog"
                }
            } finally {
                [IO.File]::WriteAllText($jsonPath, $validJson)
            }
        }
        Invoke-Checked "$mode-build" $MSBuildPath $options
        $buildLog = Join-Path $OutputRoot "$mode-build.log"
        if (Select-String -LiteralPath $buildLog -Pattern 'warning CS(8032|8784|8785):' -Quiet) {
            throw "$mode build reported an analyzer load or generator failure. See $buildLog"
        }
        if ($compiler -and !(Select-String -LiteralPath $buildLog -SimpleMatch -Pattern $compiler -Quiet)) {
            throw "$mode build did not run the requested compiler."
        }
        if (!(Select-String -LiteralPath $buildLog -Pattern 'WxsgInjectBaml: assembly rewritten successfully' -Quiet)) {
            throw "$mode build did not exercise the SourceGen BAML rewrite."
        }
        $assembly = Join-Path $artifacts "bin/$projectName/release/$targetFile"
        if ($isFrameworkApp) {
            $runtimeDlls = @(Get-ChildItem -LiteralPath (Split-Path -Parent $assembly) -Recurse -File -Filter '*.dll')
            $addedRuntimeDlls += $runtimeDlls.Count
            if ($runtimeDlls.Count -ne 0) {
                throw "$mode .NET Framework fixture copied unexpected runtime DLLs: $($runtimeDlls.Name -join ', ')."
            }
        }
        $identity = [Reflection.AssemblyName]::GetAssemblyName($assembly)
        $beforeRewrite = Join-Path $artifacts "obj/$projectName/release/before-baml-rewrite.dll"
        $original = [Reflection.AssemblyName]::GetAssemblyName($beforeRewrite)
        if ($identity.GetPublicKey().Length -eq 0 -or $original.FullName -cne $identity.FullName -or
            [Convert]::ToHexString($original.GetPublicKey()) -cne [Convert]::ToHexString($identity.GetPublicKey())) {
            throw "$mode build changed the C# compiler's signed assembly identity."
        }
        $image = [Reflection.PortableExecutable.PEReader]::new(
            [IO.File]::OpenRead($assembly), [Reflection.PortableExecutable.PEStreamOptions]::Default)
        try {
            $header = $image.PEHeaders.CorHeader
            $signature = $header.StrongNameSignatureDirectory
            $signed = $header.Flags.HasFlag([Reflection.PortableExecutable.CorFlags]::StrongNameSigned)
            if ($signed -ne ($mode -ne 'Delay') -or $signature.Size -ne 256) {
                throw "$mode build changed the signing flag or signature reservation."
            }
            $signatureBytes = $image.GetSectionData($signature.RelativeVirtualAddress).GetContent(0, $signature.Size)
            if ($mode -ne 'Full' -and ($signatureBytes | Where-Object { $_ -ne 0 } | Select-Object -First 1)) {
                throw "$mode build unexpectedly wrote a private signature."
            }
        } finally { $image.Dispose() }
        # .NET Framework strong-name policy can block a partial signature.
        # Exercise all three rewrite modes, but only launch full signing on net48.
        $runRuntime = !$isFrameworkApp -or $mode -eq 'Full'
        if ($runRuntime) { Invoke-FixtureRuntime "$mode-runtime" $assembly }
        if ($mode -eq 'Full') {
            Invoke-Checked 'Full-signature' $StrongNameTool @('-vf', $assembly)
            Test-InterruptedBamlPublication $assembly $beforeRewrite $options
            $legacySettingsLog = Join-Path $OutputRoot 'legacy-settings.log'
            & $MSBuildPath @options '-t:_TypedXamlRejectLegacySettings' '-p:WpfXsgEnabled=true' *> $legacySettingsLog
            if ($LASTEXITCODE -eq 0 -or
                !(Select-String -LiteralPath $legacySettingsLog -Pattern 'error TX0302: Replace WpfXsg\* project settings' -Quiet)) {
                throw 'The authored project did not reject legacy settings.'
            }
        }
        [pscustomobject]@{
            Mode = $mode; Assembly = $identity.FullName; StrongNameSigned = $signed; RuntimeVerified = $runRuntime
        }
    }
    $idFolder = $packageId.ToLowerInvariant()
    $versionFolder = $version.ToLowerInvariant()
    $restored = Join-Path $packages "$idFolder/$versionFolder/$idFolder.$versionFolder.nupkg"
    if ((Get-FileHash -LiteralPath $restored -Algorithm SHA256).Hash -cne $hash) {
        throw 'The restored package differs from the verified archive.'
    }
    $result = [ordered]@{
        Passed = $true
        MSBuildVersion = $hostInfo.MSBuildVersion
        MSBuildRuntimeType = $hostInfo.MSBuildRuntimeType
        SdkVersion = $hostInfo.NETCoreSdkVersion
        TargetFramework = $hostInfo.TargetFramework
        ProjectName = $hostInfo.MSBuildProjectName
        CompilerVersion = $compilerVersion
        PackageVersion = $version
        PackageSHA256 = $hash
        Modes = $identities
        InterruptedPublicationRecovery = $true
        LateRecoveryRecordOnCoreClean = $true
    }
    if ($isFrameworkApp) { $result['AddedRuntimeDlls'] = $addedRuntimeDlls }
    $result | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    if ($isFrameworkApp) {
        Write-Host 'Desktop SourceGen signing: all three .NET Framework BAML builds and the fully signed runtime load passed.'
    } else {
        Write-Host 'Desktop SourceGen signing: all three BAML builds and runtime loads passed.'
    }
} finally {
    foreach ($keyPath in $privateKey, $publicKey) {
        if (Test-Path -LiteralPath $keyPath -PathType Leaf) { Remove-Item -LiteralPath $keyPath -Force }
    }
    foreach ($name in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
    }
    Pop-Location
}
