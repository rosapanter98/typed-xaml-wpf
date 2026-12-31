#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$ToolRoot,
    [Parameter(Mandatory)][string]$OutputRoot
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
if (!$IsWindows -or ![IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use Windows and a fresh absolute output folder.'
}
$library = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
$tool = Get-Content -LiteralPath (Join-Path $ToolRoot 'result.json') -Raw | ConvertFrom-Json
$packageId = Get-WxsgVerifiedPackageId $library
$version = [string]$library.PackageVersion
if (!$library.Passed -or $library.PackedOnly -or $library.Published -or !$tool.Passed -or
    $version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or $tool.PackageVersion -cne $version -or
    $tool.LibraryPackageSHA256 -cne $library.PackageSHA256 -or
    (Get-FileHash -LiteralPath $library.PackagePath).Hash -cne $library.PackageSHA256 -or
    (Get-FileHash -LiteralPath $tool.ToolPackage).Hash -cne $tool.PackageSHA256) {
    throw 'Use matching verified local library and CLI packages.'
}

$run = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($OutputRoot))
$name = 'NativeBindingVerifySmoke'
$source = Join-Path $run 'Loan App'
$scratch = Join-Path $run 'verify scratch'
$project = Join-Path $source "$name.csproj"
New-Item -ItemType Directory -Path $source,$scratch,"$run/tmp","$run/home","$run/feed","$run/tools" | Out-Null
foreach ($file in "$name.csproj",'App.xaml','LoanView.xaml','LiveStatus.xaml','Program.cs','Checks.cs') {
    Copy-Item -LiteralPath "$PSScriptRoot/../tests/$name/$file" -Destination $source
}
Copy-Item -LiteralPath "$PSScriptRoot/../global.json" -Destination $source
Copy-Item -LiteralPath $library.PackagePath,$tool.ToolPackage -Destination "$run/feed"
Write-WpfConsumerConfig "$source/NuGet.Config" "$run/feed" $packageId @('Microsoft.NETCore.App.Ref', 'Microsoft.WindowsDesktop.App.Ref')
$inputs = Get-ChildItem -LiteralPath $source -File -Force | Get-FileHash
$feed = [Security.SecurityElement]::Escape("$run/feed")
"<configuration><packageSources><clear/><add key='local' value='$feed'/></packageSources></configuration>" |
    Set-Content "$run/Tool.NuGet.Config"
$settings = @{
    DOTNET_CLI_HOME = "$run/home"; DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'; DOTNET_NOLOGO = 'true'; DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    MSBUILDDISABLENODEREUSE = '1'; TEMP = "$run/tmp"; TMP = "$run/tmp"
    NUGET_PACKAGES = "$run/packages"; NUGET_HTTP_CACHE_PATH = "$run/http"
    NUGET_SCRATCH = "$run/scratch"; NUGET_PLUGINS_CACHE_PATH = "$run/plugins"
    PATH = "$run\tools;$env:PATH"; WxsgPackageVersion = $version; WxsgPackageId = $packageId
    VERIFY_PROBE_STARTUP = "$run/unexpected-startup"
    VERIFY_PROBE_CAPTURE = "$run/disabled-save.json"
}
$suite = $null
if ([version]($version.Split('-')[0]) -ge [version]'3.11.0') {
    # A WPF app commonly references a platform-neutral domain assembly.
    # The app's selected framework must not override that library's restore.
    $shared = Join-Path $run 'Loan Library'
    New-Item -ItemType Directory -Path $shared | Out-Null
    Copy-Item -LiteralPath "$source/NuGet.Config" -Destination $shared
    $settings.VERIFY_PROBE_REFERENCE = Join-Path $shared 'Loans.csproj'
    '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>' |
        Set-Content -LiteralPath $settings.VERIFY_PROBE_REFERENCE
    $settings.VERIFY_PROBE_BUILDS = "$run/builds.txt"
    $settings.VERIFY_PROBE_ISOLATION = '1'
}

function Invoke-ScenarioSuite {
    $names = 'Run','Mismatch','Wrong','Skipped','Recover'
    $arguments = foreach ($name in $names) { '--scenario'; "VerifyProbe.Checks.$name" }
    & dotnet typed-xaml verify $project @arguments --framework net10.0-windows --scratch $scratch --json `
        --capture "$run/profiles" > "$run/suite.json" 2> "$run/suite.log"
    if ($LASTEXITCODE -ne 1 -or (Test-Path -LiteralPath $env:VERIFY_PROBE_STARTUP)) {
        throw 'The mixed suite should fail verification without running the application entry point.'
    }
    $text = [IO.File]::ReadAllText("$run/suite.json")
    $reports = @(Get-ChildItem -LiteralPath "$run/profiles" -File)
    if (($text + [IO.File]::ReadAllText("$run/suite.log")) -match 'private-|"(nonce|digest)"' -or
        $reports.Count -ne 2 * $names.Count -or
        ($reports | Select-String -Pattern 'private-|"(nonce|digest|checks)"')) {
        throw 'Expected two redacted profiles for each scenario and no private data in the output.'
    }
    $result = $text | ConvertFrom-Json
    if ($result.schemaVersion -ne 2 -or $result.passed -ne $false -or
        ($result.scenarios.scenario -join ',') -cne (($names | ForEach-Object { "VerifyProbe.Checks.$_" }) -join ',') -or
        ((Get-Content -LiteralPath $env:VERIFY_PROBE_BUILDS) -join ',') -cne 'Wpf,Direct') {
        throw 'Expected one WPF and one direct build for the full ordered suite.'
    }
    $recovery = $result.scenarios[-1]
    if (!$recovery.passed -or $recovery.direct.assertions -ne 8 -or $recovery.captures.direct -cne '005-direct.json' -or
        !($recovery.sites | Where-Object { $_.status -ceq 'untouched' -and $_.evaluations -eq 0 }) -or
        !($recovery.sites | Where-Object { $_.status -ceq 'measured' -and $_.file -ceq 'LoanView.xaml' -and $_.line -gt 0 -and $_.failures -gt 0 })) {
        throw 'The last scenario must pass and distinguish untouched bindings from recovered evaluations.'
    }
    & dotnet typed-xaml profile "$run/profiles/005-direct.json" --sort skipped --json > "$run/direct-profile.json"
    if ($LASTEXITCODE) { throw 'Cannot profile the direct scenario.' }
    $profile = Get-Content -LiteralPath "$run/direct-profile.json" -Raw | ConvertFrom-Json
    $branch = $profile.bindings | Where-Object { $_.file -ceq 'LoanView.xaml' -and $_.engine -ceq 'direct' -and $_.branchSignals }
    $active = $profile.bindings | Where-Object { $_.file -ceq 'LiveStatus.xaml' -and $_.branchSignals }
    if ($branch.activeBranches -ne $false -or $branch.skippedSignals -lt 1 -or
        $branch.recommendation -cne 'try-active-branches' -or $branch.branchSignals -lt $branch.skippedSignals) {
        throw 'Missing the measured inactive-input recommendation on the saved-label expression.'
    }
    if ($active.activeBranches -ne $true -or $active.recommendation -or
        $active.skippedSignals -ne $branch.skippedSignals -or $active.branchSignals -ne $branch.branchSignals -or
        $active.evaluations -ne ($branch.evaluations - $active.skippedSignals)) {
        throw 'Only LiveStatus.xaml should skip the inactive input and preserve the same labels.'
    }
    $trigger = $profile.bindings | Where-Object engine -CEQ 'direct-trigger'
    if ($trigger.activeBranches -ne $false -or $trigger.skippedSignals -lt 1 -or
        $trigger.recommendation -cne 'try-active-branches' -or $trigger.transitions -ne 1) {
        throw 'Expected a recommendation for the inactive trigger input before its first transition.'
    }
    return $result
}

function Test-Scenario([string]$Scenario, [string[]]$ExpectedFailures) {
    Write-Host "Checking VerifyProbe.Checks.$Scenario"
    $passed = $ExpectedFailures.Count -eq 0
    if ($null -ne $suite) {
        $report = $suite.scenarios | Where-Object scenario -CEQ "VerifyProbe.Checks.$Scenario"
    } else {
        $json = "$run/$Scenario.json"
        $log = "$run/$Scenario.log"
        & dotnet typed-xaml verify $project --scenario "VerifyProbe.Checks.$Scenario" --framework net10.0-windows --scratch $scratch --json > $json 2> $log
        $code = $LASTEXITCODE
        if (Test-Path -LiteralPath $env:VERIFY_PROBE_STARTUP) { throw 'The normal application entry point ran.' }
        $text = [IO.File]::ReadAllText($json)
        if (($text + [IO.File]::ReadAllText($log)) -match 'private-|"(nonce|digest)"') {
            throw "The $Scenario command exposed private evidence or application output."
        }
        $report = $text | ConvertFrom-Json
        if ($code -ne [int](!$passed) -or $report.schemaVersion -ne 1) { throw "Unexpected $Scenario exit code or schema." }
    }
    $failures = @($report.failures | ForEach-Object { "$($_.mode)/$($_.code)/$($_.label)" })
    if ($report.passed -ne $passed -or
        $failures.Count -ne $ExpectedFailures.Count -or ($failures -join ',') -cne ($ExpectedFailures -join ',')) {
        throw "Unexpected $Scenario result. See the reports in $run."
    }
    if ($passed -and ($report.baseline.checks -ne 14 -or $report.direct.checks -ne 14 -or
        $report.baseline.assertions -ne 13 -or $report.direct.assertions -ne 13 -or
        $report.baseline.wpfSites -lt 1 -or $report.baseline.directSites -ne 0 -or $report.direct.exercisedSites -lt 1)) {
        throw 'The form scenario did not complete both binding paths.'
    }
    return $report
}

$previous = @{}
Push-Location $source
try {
    foreach ($key in $settings.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
        [Environment]::SetEnvironmentVariable($key, $settings[$key], 'Process')
    }
    $sdk = & dotnet --version
    if ($LASTEXITCODE -or $sdk -notmatch '^10\.\d+\.\d+$') { throw 'Use the repository .NET 10 SDK.' }
    & dotnet tool install TypedXaml.Wpf.Tool --version $version --tool-path "$run/tools" --configfile "$run/Tool.NuGet.Config"
    if ($LASTEXITCODE -or (Get-Command dotnet-typed-xaml.exe -CommandType Application | Select-Object -First 1).Source -ne "$run\tools\dotnet-typed-xaml.exe") {
        throw 'The local Typed XAML command was not installed or resolved.'
    }
    $installed = Get-ChildItem -LiteralPath "$run/tools" -Recurse -Force -Filter "typedxaml.wpf.tool.$version.nupkg"
    if (!$installed -or (Get-FileHash -LiteralPath $installed.FullName).Hash -cne $tool.PackageSHA256) {
        throw 'The installed CLI differs from the verified package.'
    }
    if ($settings.VERIFY_PROBE_BUILDS) { $suite = Invoke-ScenarioSuite }
    $success = Test-Scenario Run @()
    & dotnet typed-xaml explain $env:VERIFY_PROBE_CAPTURE --json > "$run/explanation.json"
    if ($LASTEXITCODE) { throw 'The installed CLI could not read the generated control capture.' }
    $text = [IO.File]::ReadAllText("$run/explanation.json")
    $explanation = $text | ConvertFrom-Json
    if ($text -match 'private-' -or $explanation.kind -cne 'control' -or $explanation.name -cne 'Save' -or
        $explanation.property -cne 'IsEnabled' -or $explanation.enabled -ne $false -or !$explanation.causes.Count) {
        throw 'Expected a redacted explanation of the disabled Save button.'
    }
    $null = Test-Scenario Mismatch @('compare/mismatch/route')
    $null = Test-Scenario Wrong @('baseline/assertion-failed/wrong caption','direct/assertion-failed/wrong caption')
    $null = Test-Scenario Skipped @('direct/missing-coverage/')
    $after = Get-ChildItem -LiteralPath $source -File -Force | Get-FileHash
    if ((Compare-Object $inputs $after -Property Path,Hash) -or (Get-ChildItem -LiteralPath $source -Directory -Force) -or
        ($settings.VERIFY_PROBE_REFERENCE -and (Get-ChildItem -LiteralPath $shared -Directory -Force)) -or
        (Get-ChildItem -LiteralPath $scratch -Force)) {
        throw 'Verification changed the consumer project or left build artifacts behind.'
    }
    $id = $packageId.ToLowerInvariant()
    if ((Get-FileHash -LiteralPath "$run/packages/$id/$version/$id.$version.nupkg").Hash -cne $library.PackageSHA256) {
        throw 'The app restored a different package.'
    }
    [pscustomobject]@{
        Passed = $true; PackageVersion = $version; ConsumerSdk = $sdk
        LibraryPackageSHA256 = $library.PackageSHA256; ToolPackageSHA256 = $tool.PackageSHA256
        Baseline = $success.baseline; Direct = $success.direct; ControlExplanation = $true
        Rejected = @('Mismatch','Wrong','Skipped')
    } | ConvertTo-Json | Set-Content "$run/result.json"
    Get-Content "$run/result.json"
} finally {
    Pop-Location
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key], 'Process') }
}

# Skipped must fail in the CLI. Report success to the workflow only after
# the expected failures, receipt and cleanup have all been verified.
exit 0
