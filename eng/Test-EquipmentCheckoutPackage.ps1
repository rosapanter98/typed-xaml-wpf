#requires -Version 7.0
[CmdletBinding(DefaultParameterSetName = 'Candidate')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Candidate')][string]$VerificationRoot,
    [Parameter(ParameterSetName = 'Candidate')][string]$ControlsRoot,
    [Parameter(Mandatory, ParameterSetName = 'Published')][switch]$Published,
    [Parameter(Mandatory)][string]$OutputRoot,
    [string]$MySqlHome
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Equipment Checkout verification requires Windows.' }
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')

if (-not [IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
if ($MySqlHome) { $MySqlHome = (Resolve-Path -LiteralPath $MySqlHome).ProviderPath }
$sample = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../samples/EquipmentCheckout'))
$project = Join-Path $sample 'EquipmentCheckout.csproj'
$packages = Join-Path $OutputRoot 'packages'
$artifacts = Join-Path $OutputRoot 'artifacts'
$runtime = Join-Path $OutputRoot 'runtime'
$nugetOrg = 'https://api.nuget.org/v3/index.json'
if ($Published) {
    $packageId = 'TypedXaml.Wpf'
    $config = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../NuGet.Config'))
} else {
    $receipt = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
    if ($receipt.Passed -ne $true -or $receipt.Published -ne $false -or
        $receipt.ProjectSettingsContract -cne 'TypedXaml' -or
        $receipt.SmokeResult -cne 'Native package smoke: 12 checks passed.') {
        throw 'VerificationRoot must contain a successful local Test-Native receipt for the Typed XAML public settings.'
    }
    $packageId = Get-WxsgVerifiedPackageId $receipt
    $version = [string]$receipt.PackageVersion
    if ($packageId -cne 'TypedXaml.Wpf' -or $version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') {
        throw 'Expected a verified TypedXaml.Wpf package version.'
    }
    $archive = [IO.Path]::GetFullPath([string]$receipt.PackagePath)
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
    if ($hash -cne $receipt.PackageSHA256) { throw 'The verified package archive changed.' }

    $feed = Join-Path $OutputRoot 'feed'
    $config = Join-Path $OutputRoot 'NuGet.Config'
    New-Item -ItemType Directory -Path $feed | Out-Null
    Copy-Item -LiteralPath $archive -Destination $feed
    $controlsMapping = ''
    if ($ControlsRoot) {
        $controls = Get-Content -LiteralPath (Join-Path $ControlsRoot 'result.json') -Raw | ConvertFrom-Json
        if ($controls.Passed -ne $true -or $controls.PackageId -cne 'TypedXaml.Wpf.Controls' -or
            $controls.PackageVersion -cne $version -or $controls.CoreSHA256 -cne $hash -or
            (Get-FileHash -LiteralPath $controls.PackagePath).Hash -cne $controls.PackageSHA256) {
            throw 'ControlsRoot must contain a verified controls package for this core build.'
        }
        Copy-Item -LiteralPath $controls.PackagePath -Destination $feed
        $controlsMapping = '<package pattern="TypedXaml.Wpf.Controls" />'
    }
    $escapedFeed = [Security.SecurityElement]::Escape($feed)
    @"
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="$escapedFeed" />
    <add key="nuget.org" value="$nugetOrg" />
  </packageSources>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
  <packageSourceMapping>
    <clear />
    <packageSource key="candidate"><package pattern="$packageId" />$controlsMapping</packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath $config
}

New-Item -ItemType Directory -Path $runtime | Out-Null

$settings = @{
    CHECKOUT_MYSQL = ''
    CheckoutIncludeVerification = ''
    CheckoutIncludeControls = ''
    TEMP = (Join-Path $OutputRoot 'tmp')
    TMP = (Join-Path $OutputRoot 'tmp')
    DOTNET_CLI_HOME = (Join-Path $OutputRoot 'cli-home')
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    NUGET_PACKAGES = $packages
    NUGET_HTTP_CACHE_PATH = (Join-Path $OutputRoot 'http-cache')
    NUGET_PLUGINS_CACHE_PATH = (Join-Path $OutputRoot 'plugins')
    NUGET_SCRATCH = (Join-Path $OutputRoot 'nuget-scratch')
}
$previous = @{}
foreach ($name in $settings.Keys) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }

function Invoke-CheckoutStep([string]$Step, [string[]]$DotNetArguments) {
    Write-Host $Step
    $log = Join-Path $OutputRoot "$Step.log"
    & dotnet @DotNetArguments *> $log
    if ($LASTEXITCODE -ne 0 -or
        (Select-String -LiteralPath $log -Pattern 'warning (CS9057|CS8032|CS8784|CS8785|AD0001):' -Quiet)) {
        Get-Content -LiteralPath $log -Tail 35 | Write-Host
        throw "$Step failed. See $log"
    }
}

function Invoke-CheckoutRuntime([string]$Name, [string]$Directory, [string]$Provider, [bool]$ExpectExtendedProbes,
    [string]$ConnectionString = '') {
    Write-Host $Name
    New-Item -ItemType Directory -Path $Directory -Force | Out-Null
    $dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $start = [Diagnostics.ProcessStartInfo]::new($dotnet)
    $start.WorkingDirectory = $Directory
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.Environment['CHECKOUT_MYSQL'] = $ConnectionString
    foreach ($argument in @($binary, '--verify', $Directory)) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    $log = Join-Path $OutputRoot "$Name.log"
    try {
        $finished = $process.WaitForExit(120000)
        if (!$finished) { $process.Kill($true) }
        if (!$process.WaitForExit(5000)) { throw 'Could not stop the owned checkout smoke process.' }
        $output = $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult()
        if ($ConnectionString -cmatch '(?:^|;)Pwd=([^;]+)') {
            $output = $output.Replace($Matches[1], '[redacted]')
        }
        $output | Set-Content -LiteralPath $log
        if (!$finished -or $process.ExitCode -ne 0) {
            Get-Content -LiteralPath $log -Tail 35 | Write-Host
            throw "Equipment Checkout runtime failed or timed out. See $log."
        }
    } finally {
        $process.Dispose()
    }

    $lines = Get-Content -LiteralPath $log
    $database = @($lines | Where-Object { $_ -cmatch '^Database: \S+ \S+' })
    $workflow = @($lines | Where-Object { $_ -cmatch '^Checkout workflow: [1-9]\d* assertions passed\.$' })
    $sqliteExists = Test-Path -LiteralPath (Join-Path $Directory 'checkout.sqlite') -PathType Leaf
    if ($database.Count -ne 1 -or $database[0] -cnotmatch "^Database: $Provider \S+" -or $workflow.Count -ne 1 -or
        $sqliteExists -ne ($Provider -ceq 'SQLite')) {
        throw "The detached checkout smoke did not prove its $Provider workflow. See $log."
    }
    if ($ControlsRoot -and $lines -cnotcontains 'Controls workspace smoke passed.') {
        throw "The optional Checkout workspace was not verified. See $log."
    }
    if ($releaseVersion -ge [version]'3.7.0' -and $lines -cnotcontains 'PASS  Nested filters, lookup search and calculated totals.') {
        throw "Missing the 3.7 grid checks. See $log."
    }
    if ($releaseVersion -ge [version]'3.5.0' -and $lines -cnotcontains 'PASS  Typed column filters, live totals, formatted copy and form dirty reset.') {
        throw "Missing the 3.5 grid and form checks. See $log."
    }
    if ($releaseVersion -ge [version]'3.4.0') {
        foreach ($proof in 'Grid enum, calendar, time, nested editing', 'PASS  DataGrid typed lookups',
            'PASS  DataGrid restores layout', 'PASS  Independent column filters') {
            if (!($lines -clike "$proof*")) { throw "Missing the 3.4 grid check for $proof. See $log." }
        }
    }
    if ($releaseVersion -ge [version]'2.0.0' -and !($lines -clike 'PASS  Inferred view, synchronized selection and deferred summary.*')) {
        throw "Missing Checkout verification for compact selection. See $log."
    }
    if ($releaseVersion -ge [version]'1.9.0' -and !($lines -clike 'PASS  Editable compact columns match WPF*')) {
        throw "Missing Checkout verification for editable columns. See $log."
    }
    if ($releaseVersion -ge [version]'1.8.0' -and !($lines -clike 'PASS  Compact inventory columns and grouped scrolling.*')) {
        throw "Missing Checkout verification for the compact inventory grid. See $log."
    }
    if ($releaseVersion -ge [version]'2.4.0' -and !($lines -clike 'PASS  Independent search*')) {
        throw "Missing the 2.4 collection checks. See $log."
    }
    if ($releaseVersion -ge [version]'2.3.0' -and !($lines -clike 'PASS  Adaptive editor*')) {
        throw "Missing 2.3 editor and validation navigation checks. See $log."
    }
    if ($releaseVersion -ge [version]'2.2.0' -and !($lines -clike 'PASS  Responsive checkout form*')) {
        throw "Missing Checkout form and shortcut verification. See $log."
    }
    if ($checkCompactSyntax) {
        foreach ($proof in 'Prefix-free layout,', 'Stock theme:', 'Compiled theme:', 'Implicit theme:') {
            if (!($lines -clike "PASS  $proof*")) { throw "Missing Checkout verification for $proof See $log." }
        }
    }
    if ($checkControls12) {
        foreach ($proof in 'Prefix-free Bind, Visible and Call ', 'Enter submit and multi-selection ', 'Loan actions clear text, ') {
            if (!($lines -clike "PASS  $proof*")) { throw "Missing Checkout verification for $proof See $log." }
        }
    }
    if ($checkSharedRow -and !($lines -clike 'PASS  shared checkout row matches the stock dashboard*')) {
        throw "Missing Checkout shared row verification. See $log."
    }
    if ($checkControls14 -and (!($lines -clike 'PASS  searchable ComboBox*') -or !($lines -clike 'PASS  selectable receipt*'))) {
        throw "Missing Checkout search, text selection or window placement verification. See $log."
    }
    if ($checkTreeNavigation -and !($lines -clike 'PASS  two-way tree selection matches stock removal and appended history respects manual scrolling*')) {
        throw "Missing Checkout tree and scroll verification. See $log."
    }
    $lockResult = @($lines | Where-Object { $_ -ceq 'PASS  both editors block input during real MySQL saves and removes.' })
    if ($lockResult.Count -ne [int]($Provider -ceq 'MySQL')) {
        throw "Checkout MySQL lock probe completion did not match the database provider. See $log."
    }
    $extended = @($lines | Where-Object { $_ -ceq 'Checkout extended binding probes passed.' })
    if ($extended.Count -ne [int]$ExpectExtendedProbes) {
        throw "Checkout extended binding probe completion did not match the evaluated package settings. See $log."
    }

    [pscustomobject]@{
        Database = $database[0]
        CheckoutWorkflow = $workflow[0]
        ExtendedBindingProbes = $ExpectExtendedProbes
        LockProbe = $lockResult | Select-Object -First 1
    }
}

function Test-CheckoutLoopback([Diagnostics.Process]$Server, [int]$Port) {
    if ($Server.HasExited -or $Port -lt 1 -or $Port -gt 65535) { return $false }
    # netstat reads the local TCP tables without requiring a privileged CIM provider.
    $netstat = Join-Path ([Environment]::SystemDirectory) 'netstat.exe'
    $rows = @(& $netstat -ano)
    if ($LASTEXITCODE -ne 0) { throw 'Could not read local TCP listeners.' }
    $pattern = '^\s*TCP\s+(\S+)\s+(?:0\.0\.0\.0:0|\[::\]:0)\s+\S.*?\s+' + $Server.Id + '\s*$'
    $listeners = @(foreach ($row in $rows) { if ($row -cmatch $pattern) { $Matches[1] } })
    !$Server.HasExited -and $listeners.Count -eq 1 -and $listeners[0] -ceq "127.0.0.1:$Port"
}

function Stop-CheckoutDatabase([Diagnostics.Process]$Server, [int]$Port, [string]$DatabaseDirectory) {
    $admin = $null
    try {
        if (Test-CheckoutLoopback $Server $Port) {
            $config = Join-Path $DatabaseDirectory 'admin-client.cnf'
            $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $MySqlHome 'bin/mysqladmin.exe'))
            $start.UseShellExecute = $false
            $start.CreateNoWindow = $true
            foreach ($argument in @("--defaults-file=$config", '--no-login-paths', '--connect-timeout=2', 'shutdown')) {
                $start.ArgumentList.Add($argument)
            }
            $admin = [Diagnostics.Process]::Start($start)
            if ($admin.WaitForExit(8000) -and $admin.ExitCode -eq 0) { [void]$Server.WaitForExit(4000) }
        }
    } catch {
        Write-Verbose 'MySQL graceful shutdown failed. Stopping the owned server process.'
    } finally {
        try {
            if (!$Server.HasExited) {
                try { $Server.Kill() } catch [InvalidOperationException] { if (!$Server.HasExited) { throw } }
                if (!$Server.WaitForExit(5000)) { throw 'Could not stop the owned checkout MySQL process.' }
            }
        } finally {
            $Server.Dispose()
            if ($admin) {
                try {
                    if (!$admin.HasExited) {
                        try { $admin.Kill() } catch [InvalidOperationException] { if (!$admin.HasExited) { throw } }
                        if (!$admin.WaitForExit(5000)) { throw 'Could not stop the owned mysqladmin process.' }
                    }
                } finally { $admin.Dispose() }
            }
        }
    }
}

# Resolve the SDK from the sample's global.json, including its roll-forward policy.
Push-Location $sample
try {
    New-Item -ItemType Directory -Path $settings.TEMP, $settings.DOTNET_CLI_HOME | Out-Null
    foreach ($name in $settings.Keys) { [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process') }
    Invoke-CheckoutStep 'sdk' @('--version')
    $sdk = (Get-Content -LiteralPath (Join-Path $OutputRoot 'sdk.log') -Raw).Trim()
    if ($sdk -notmatch '^11\.\d+\.\d+$') { throw "Expected the sample's .NET 11 SDK, found $sdk." }

    $restoreSources = if ($Published) { $nugetOrg } else { '' }
    $common = @('--disable-build-servers', '--verbosity', 'quiet',
        "-p:RestorePackagesPath=$packages", "-p:RestoreSources=$restoreSources",
        '-p:RestoreFallbackFolders=', '-p:RestoreAdditionalProjectFallbackFolders=', '-p:RestoreAdditionalProjectSources=',
        '-p:NuGetAudit=false', '-p:UseSharedCompilation=false')
    if ($Published) {
        # The SDK otherwise appends its installed workload feed even when RestoreSources is explicit.
        $common += '-p:DisableImplicitLibraryPacksFolder=true'
        Invoke-CheckoutStep 'package-settings' @('msbuild', $project,
            '-getProperty:CheckoutPackageVersion,CheckoutUsesPublishedSettings')
        $properties = (Get-Content -LiteralPath (Join-Path $OutputRoot 'package-settings.log') -Raw | ConvertFrom-Json).Properties
        $version = [string]$properties.CheckoutPackageVersion
        if ($version -notmatch '^\d+\.\d+\.\d+$') {
            throw "The sample must default to a stable TypedXaml.Wpf version, found '$version'."
        }
        $expectExtendedProbes = $properties.CheckoutUsesPublishedSettings -ine 'true'
    } else {
        # The verified package uses the current settings even when stamped with the published version.
        $common += @("-p:CheckoutPackageVersion=$version", '-p:CheckoutUsesPublishedSettings=false')
        $expectExtendedProbes = $true
    }

    $leanArtifacts = Join-Path $OutputRoot 'lean-artifacts'
    $leanOptions = @('--artifacts-path', $leanArtifacts) + $common
    Invoke-CheckoutStep 'lean-restore' (@('restore', $project, '--configfile', $config) + $leanOptions)
    Invoke-CheckoutStep 'lean-items' @('msbuild', $project, "-p:ArtifactsPath=$leanArtifacts", '-p:Configuration=Release',
        '-getProperty:CheckoutIncludeVerification', '-getItem:Compile,Page', "-p:CheckoutPackageVersion=$version")
    $leanInputs = Get-Content -LiteralPath (Join-Path $OutputRoot 'lean-items.log') -Raw | ConvertFrom-Json
    $probeRoot = (Join-Path $sample 'Verification') + [IO.Path]::DirectorySeparatorChar
    $probeItems = @((@($leanInputs.Items.Compile) + @($leanInputs.Items.Page)) |
        Where-Object { ([string]$_.FullPath).StartsWith($probeRoot, [StringComparison]::OrdinalIgnoreCase) })
    if ($leanInputs.Properties.CheckoutIncludeVerification -ieq 'true' -or $probeItems.Count) {
        throw 'The default checkout project must exclude verification source and markup.'
    }

    Invoke-CheckoutStep 'lean-build' (@('build', $project, '-c', 'Release', '--no-restore') + $leanOptions)
    $leanObjects = Join-Path $leanArtifacts 'obj/EquipmentCheckout'
    $leanStock = Get-ChildItem -LiteralPath $leanObjects -Recurse -File -Filter 'StockEditor.baml' | Select-Object -First 1
    $leanTyped = Get-ChildItem -LiteralPath $leanObjects -Recurse -File -Filter 'EquipmentCheckout_Views_CompiledEditor.native-bindings.g.cs' |
        Select-Object -First 1
    if (!$leanStock -or !$leanTyped) { throw 'The default checkout build must compile both editors.' }

    $common = @('--artifacts-path', $artifacts, '-p:CheckoutIncludeVerification=true') + $common
    $releaseVersion = [version]($version.Split('-')[0])
    $checkCompactSyntax = $releaseVersion -ge [version]'1.1.0'
    $checkControls12 = $releaseVersion -ge [version]'1.2.0'
    $checkTreeNavigation = $releaseVersion -ge [version]'1.3.0'
    $checkControls14 = $releaseVersion -ge [version]'1.4.0'
    $checkSharedRow = $releaseVersion -ge [version]'1.5.0'
    if (!$Published) { $common += '-p:CheckoutVerifyShortcutMove=true' }
    if ($ControlsRoot) { $common += '-p:CheckoutIncludeControls=true' }
    if ($checkCompactSyntax) { $common += '-p:TypedXamlImplicitProperties=true' }
    if ($checkControls12) { $common += '-p:TypedXamlImplicitExtensions=true' }
    Invoke-CheckoutStep 'restore' (@('restore', $project, '--configfile', $config) + $common)
    $assets = Get-Content -LiteralPath (Join-Path $artifacts 'obj/EquipmentCheckout/project.assets.json') -Raw | ConvertFrom-Json
    if ($assets.libraries.PSObject.Properties.Name -notcontains "$packageId/$version") {
        throw "The checkout sample did not restore $packageId $version."
    }
    if ($Published) {
        $sources = @($assets.project.restore.sources.PSObject.Properties.Name)
        if ($sources.Count -ne 1 -or $sources[0] -cne $nugetOrg) {
            throw 'The published checkout restore must use NuGet.org as its only source.'
        }
    }
    $cacheId = $packageId.ToLowerInvariant()
    $cacheVersion = $version.ToLowerInvariant()
    $cached = Join-Path $packages "$cacheId/$cacheVersion/$cacheId.$cacheVersion.nupkg"
    $restoredHash = (Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash
    if ($Published) {
        $hash = $restoredHash
    } elseif ($restoredHash -cne $hash) {
        throw 'The checkout sample did not restore the verified package bytes.'
    }

    if ($ControlsRoot) {
        $cachedControls = Join-Path $packages "typedxaml.wpf.controls/$cacheVersion/typedxaml.wpf.controls.$cacheVersion.nupkg"
        if ((Get-FileHash -LiteralPath $cachedControls).Hash -cne $controls.PackageSHA256) {
            throw 'Checkout did not restore the verified controls package bytes.'
        }
    }

    Invoke-CheckoutStep 'build' (@('build', $project, '-c', 'Release', '--no-restore') + $common)
    $objectFolder = Join-Path $artifacts 'obj/EquipmentCheckout'
    $factory = Get-ChildItem -LiteralPath $objectFolder -Recurse -File -Filter 'EquipmentCheckout_Views_CompiledEditor.native-bindings.g.cs' |
        Select-Object -First 1
    if (-not $factory) { throw 'The checkout sample did not compile the Typed XAML editor.' }
    $binary = Join-Path $artifacts 'bin/EquipmentCheckout/release/EquipmentCheckout.dll'
    # The lean app stays tooling-only even when the verification app exercises the optional controls.
    foreach ($root in $leanArtifacts, $artifacts) {
        $output = Join-Path $root 'bin/EquipmentCheckout/release'
        $deps = Get-Content -LiteralPath "$output/EquipmentCheckout.deps.json" -Raw | ConvertFrom-Json -AsHashtable
        $assemblies = @(Get-ChildItem -LiteralPath $output -Recurse -File |
            Where-Object Name -Match '^(TypedXaml|XamlToCSharpGenerator)\..+\.dll$')
        $dependencies = @($deps.libraries.Keys | Where-Object { $_ -match '^(?:TypedXaml|XamlToCSharpGenerator)(?:\.[^/]+)?/' })
        if ($ControlsRoot -and $root -eq $artifacts) {
            if ($assemblies.Count -ne 1 -or $assemblies[0].Name -cne 'TypedXaml.Wpf.Controls.dll' -or
                $dependencies.Count -ne 1 -or $dependencies[0] -cne "TypedXaml.Wpf.Controls/$version") {
                throw "Only the verified controls runtime should be present in $output."
            }
        } elseif ($assemblies.Count -or $dependencies.Count) {
            throw "Typed XAML tooling leaked into $output."
        }
    }

    # Both providers use the same package-built assembly and detached WPF probes.
    $sqlite = Invoke-CheckoutRuntime 'runtime' $runtime 'SQLite' $expectExtendedProbes
    $mySql = if ($MySqlHome) {
        $databaseDirectory = Join-Path $OutputRoot 'mysql-db'
        $dbLauncher = Join-Path $sample 'eng/Start-CheckoutDb.ps1'
        $server = & $dbLauncher -MySqlHome $MySqlHome -RunDirectory $databaseDirectory -PassThru
        $port = 0
        try {
            $connection = (Get-Content -LiteralPath (Join-Path $databaseDirectory 'checkout.connection') -Raw).Trim()
            $endpoint = [regex]::Match($connection, '^Server=127\.0\.0\.1;Port=([0-9]{1,5});Database=checkout_demo;')
            if (!$endpoint.Success) { throw 'The disposable MySQL connection did not use the expected loopback endpoint.' }
            $port = [int]$endpoint.Groups[1].Value
            if (!(Test-CheckoutLoopback $server $port)) { throw 'The MySQL loopback listener is not owned by this run.' }
            $verified = Invoke-CheckoutRuntime 'mysql-runtime' (Join-Path $OutputRoot 'mysql-runtime') 'MySQL' $expectExtendedProbes $connection
        } finally {
            Stop-CheckoutDatabase $server $port $databaseDirectory
            foreach ($file in 'checkout.connection', 'checkout-client.cnf', 'admin-client.cnf', 'first-start.sql') {
                $generated = Join-Path $databaseDirectory $file
                if (Test-Path -LiteralPath $generated -PathType Leaf) { Remove-Item -LiteralPath $generated -Force }
            }
        }
        [pscustomobject]@{
            Passed = $true
            Database = $verified.Database
            CheckoutWorkflow = $verified.CheckoutWorkflow
            ExtendedBindingProbes = $verified.ExtendedBindingProbes
            LockProbe = $verified.LockProbe
        }
    }
    if ((Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -cne $hash -or
        (-not $Published -and (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -cne $hash)) {
        throw 'The verified package changed during the checkout smoke.'
    }

    $result = [ordered]@{
        Passed = $true
        PackageId = $packageId
        PackageVersion = $version
        PackageSHA256 = $hash
        SdkVersion = $sdk
        Database = $sqlite.Database
        CheckoutWorkflow = $sqlite.CheckoutWorkflow
        ExtendedBindingProbes = $sqlite.ExtendedBindingProbes
        AddedToolAssemblies = 0
        ToolingRuntimeDependencies = 0
        ControlsWorkspace = [bool]$ControlsRoot
    }
    $result.LeanDefaultBuild = $true
    if ($MySqlHome) { $result.MySql = $mySql }
    $result | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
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
