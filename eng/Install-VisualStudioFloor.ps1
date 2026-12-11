#Requires -Version 7.0

$ErrorActionPreference = 'Stop'
if (!$IsWindows -or $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    [string]::IsNullOrWhiteSpace($env:RUNNER_TEMP)) {
    throw 'Install the pinned Visual Studio floor only in the opt-in GitHub-hosted Windows job.'
}

$releaseVersion = '17.8.23'
$installationVersion = '17.8.36227.8'
$productId = 'Microsoft.VisualStudio.Product.Professional'
$desktopWorkload = 'Microsoft.VisualStudio.Workload.ManagedDesktop'
$targetingPack = 'Microsoft.Net.Component.4.8.TargetingPack'
# Fixed Professional bootstrapper from the Microsoft Visual Studio 2022 release history.
$bootstrapperUri = 'https://download.visualstudio.microsoft.com/download/pr/bd2300cc-5700-4b59-955d-4e5ef66b964a/e871574bc080fcc51d8b9530995849f1eb8ff3b194f37ffbb9d6fa509a5cc364/vs_Professional.exe'
$expectedSha256 = 'E871574BC080FCC51D8B9530995849F1EB8FF3B194F37FFBB9D6FA509A5CC364'

$outputRoot = Join-Path $env:RUNNER_TEMP 'typed-xaml-vs-floor'
$installPath = Join-Path "$env:SystemDrive\" 'TypedXamlVS178'
$logPath = Join-Path $outputRoot 'setup-logs'
$bootstrapper = Join-Path $outputRoot 'vs_Professional.exe'
if (Test-Path -LiteralPath $installPath) {
    throw "The dedicated Visual Studio install path already exists: $installPath"
}
New-Item -ItemType Directory -Path $logPath -Force | Out-Null

Invoke-WebRequest -Uri $bootstrapperUri -OutFile $bootstrapper -TimeoutSec 120
$hash = (Get-FileHash -LiteralPath $bootstrapper -Algorithm SHA256).Hash
if ($hash -cne $expectedSha256) {
    throw "The Visual Studio $releaseVersion bootstrapper has an unexpected SHA-256: $hash"
}
$signature = Get-AuthenticodeSignature -LiteralPath $bootstrapper
if ($signature.Status -ne 'Valid' -or !$signature.SignerCertificate -or
    $signature.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false) -cne 'Microsoft Corporation') {
    throw "The Visual Studio $releaseVersion bootstrapper needs a valid Microsoft Authenticode signature. Status: $($signature.Status)"
}

$installDrive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($installPath))
Write-Host ('Installing Visual Studio Professional {0} with {1:F1} GiB available on {2}. Setup logs are in {3}.' -f
    $releaseVersion, ($installDrive.AvailableFreeSpace / 1GB), $installDrive.Name, $logPath)
$setup = [Diagnostics.ProcessStartInfo]::new()
$setup.FileName = $bootstrapper
$setup.UseShellExecute = $false
$setup.CreateNoWindow = $true
$setup.Environment['TEMP'] = $logPath
$setup.Environment['TMP'] = $logPath
$arguments = @(
    '--quiet', '--wait', '--norestart', '--nocache',
    '--installPath', $installPath,
    '--addProductLang', 'en-US',
    '--add', $desktopWorkload,
    '--add', $targetingPack
)
foreach ($argument in $arguments) {
    $setup.ArgumentList.Add($argument)
}
$process = [Diagnostics.Process]::Start($setup)
try {
    $process.WaitForExit()
    $exitCode = $process.ExitCode
}
finally {
    $process.Dispose()
}
if ($exitCode -in 3010, 1641) {
    throw "Visual Studio $releaseVersion setup requested a reboot (exit code $exitCode). See $logPath"
}
if ($exitCode -ne 0) {
    throw "Visual Studio $releaseVersion setup failed with exit code $exitCode. See $logPath"
}

$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$discovery = & $vswhere -products $productId -version '[17.8,17.9)' -requires $desktopWorkload $targetingPack -format json
if ($LASTEXITCODE -ne 0) {
    throw "Visual Studio discovery failed with exit code $LASTEXITCODE. See $logPath"
}
$instances = @($discovery | ConvertFrom-Json | Where-Object { $_.installationPath -ieq $installPath })
$instance = $instances[0]
if ($instances.Count -ne 1 -or $instance.installationVersion -cne $installationVersion -or
    $instance.catalog.productDisplayVersion -cne $releaseVersion -or
    !$instance.isComplete -or !$instance.isLaunchable -or $instance.isRebootRequired -or
    !$instance.productPath -or [IO.Path]::GetFileName($instance.productPath) -ine 'devenv.exe' -or
    !(Test-Path -LiteralPath $instance.productPath -PathType Leaf)) {
    throw "Expected a complete, launchable Visual Studio Professional $releaseVersion ($installationVersion) with WPF tooling at $installPath. See $logPath"
}

[pscustomobject]@{
    Passed = $true
    ReleaseVersion = $releaseVersion
    InstallationVersion = $instance.installationVersion
    InstallationPath = $instance.installationPath
    ProductId = $instance.productId
    BootstrapperSHA256 = $hash
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $outputRoot 'result.json') -Encoding utf8
