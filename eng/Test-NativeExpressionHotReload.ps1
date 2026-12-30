#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')
$verified = Get-Content (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
$packageId = Get-WxsgVerifiedPackageId $verified
if (!$IsWindows -or !$verified.Passed -or $verified.Published -or
    $verified.PackageVersion -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or
    (Get-FileHash -LiteralPath $verified.PackagePath).Hash -cne $verified.PackageSHA256) {
    throw 'Use a verified local Typed XAML package on Windows.'
}
if (![IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute output path.'
}
$run = [IO.Path]::GetFullPath($OutputRoot)
$name = 'NativeExpressionHotReloadSmoke'
$source = Join-Path $run 'source'
$project = Join-Path $source "$name.csproj"
$session = Join-Path $run 'session'
$xaml = Join-Path $source 'ProbeView.xaml'
$plain = Join-Path $source 'Plain.xaml'
$driver = Join-Path $PSScriptRoot 'Watch-TypedXamlExpression.ps1'
$states = Join-Path $run 'states.jsonl'
$log = Join-Path $run 'watch.log'
$errors = Join-Path $run 'watch-errors.log'
New-Item -ItemType Directory -Path $source,"$run/tmp","$run/home","$run/feed" | Out-Null
foreach ($file in "$name.csproj",'Program.cs','ProbeView.xaml') {
    Copy-Item -LiteralPath "$PSScriptRoot/../tests/$name/$file" -Destination $source
}
Copy-Item -LiteralPath "$PSScriptRoot/../global.json" -Destination $source
$dictionary = '<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><SolidColorBrush x:Key="Accent" Color="Orange" /></ResourceDictionary>'
[IO.File]::WriteAllText($plain, $dictionary)
Copy-Item -LiteralPath $verified.PackagePath -Destination "$run/feed"
Write-WpfConsumerConfig "$source/NuGet.Config" "$run/feed" $packageId @('Microsoft.NETCore.App.Ref', 'Microsoft.WindowsDesktop.App.Ref')

$settings = @{
    DOTNET_CLI_HOME = "$run/home"; DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'; DOTNET_NOLOGO = 'true'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'; DOTNET_WATCH_SUPPRESS_EMOJIS = '1'
    MSBUILDDISABLENODEREUSE = '1'; TEMP = "$run/tmp"; TMP = "$run/tmp"
    NUGET_PACKAGES = "$run/packages"; NUGET_HTTP_CACHE_PATH = "$run/http"
    NUGET_SCRATCH = "$run/scratch"; NUGET_PLUGINS_CACHE_PATH = "$run/plugins"
    TYPED_XAML_EXPRESSION_PROBE = $run
    TypedXamlTestUnsafeOutput = 'false'
    WxsgPackageVersion = [string]$verified.PackageVersion; WxsgPackageId = $packageId
}
$previous = @{}
$watcher = $null
$checkBranches = [version]($verified.PackageVersion.Split('-')[0]) -ge [version]'3.10.0'
if ($checkBranches) {
    $settings.TypedXamlActiveBranches = $null
    $settings.TypedXamlHotReload = $null
}

function Test-BranchOptions {
    $root = Join-Path $run 'branches'
    $consumer = Join-Path $root 'source'
    $app = Join-Path $consumer "$name.csproj"
    $artifacts = Join-Path $root 'capture'
    New-Item -ItemType Directory -Path $consumer | Out-Null
    Copy-Item -LiteralPath $project,"$source/NuGet.Config","$source/global.json" -Destination $consumer
    foreach ($file in 'Program.cs','ProbeView.xaml') {
        Copy-Item -LiteralPath "$PSScriptRoot/../tests/$name/Branches/$file" -Destination $consumer
    }
    $watch = @("-p:CustomBeforeMicrosoftCommonTargets=$PSScriptRoot/ExpressionHotReload/Watch.targets",
        "-p:TypedXamlWatchProject=$app", "-p:TypedXamlWatchRoot=$root")
    $enable = '-p:TypedXamlActiveBranches=true'
    # Keep the same obj, source, and app output. Only the property changes.
    $cases = @(
        @{ Name = 'default'; Configuration = 'Release'; Mode = 'ordinary'; Flags = @() }
        @{ Name = 'enabled'; Configuration = 'Release'; Mode = 'selective'; Flags = @($enable) }
        @{ Name = 'reverted'; Configuration = 'Release'; Mode = 'ordinary'; Flags = @('-p:TypedXamlActiveBranches=false') }
        @{ Name = 'debug'; Configuration = 'Debug'; Mode = 'selective'; Flags = @($enable) }
        @{ Name = 'hot-reload'; Configuration = 'Debug'; Mode = 'ordinary'; Flags = @($enable, '-p:TypedXamlHotReload=true') }
        @{ Name = 'expression-watch'; Configuration = 'Debug'; Mode = 'ordinary'; Flags = @($enable) + $watch }
    )
    $results = [ordered]@{}
    foreach ($case in $cases) {
        $flags = $case.Flags
        if ($case.Name -ne 'default') { $flags += '--no-restore' }
        $config = $case.Configuration
        $buildLog = Join-Path $root "$($case.Name).log"
        & dotnet build $app -c $config --artifacts-path $artifacts --disable-build-servers --nologo -v:q -p:TypedXamlDirectBindings=true @flags *> $buildLog
        if ($LASTEXITCODE) {
            Get-Content $buildLog -Tail 18 | Write-Host
            throw "The $($case.Name) branch consumer failed to build."
        }
        if ($case.Name -eq 'hot-reload') {
            $publication = Read-WxsgPublication "$artifacts/obj/$name/$config/wxsg"
            if (!$publication.Document.SelectSingleNode('/NativeOutputs/Source[@Kind="HotReloadSupport"]')) {
                throw 'The Hot Reload consumer did not include Hot Reload support.'
            }
        }
        if ($case.Name -eq 'expression-watch' -and !(Test-Path -LiteralPath "$root/inputs.txt")) {
            throw 'The expression watch capture target did not run.'
        }
        $output = & dotnet "$artifacts/bin/$name/$config/$name.dll" $case.Mode
        if ($LASTEXITCODE -or !$output) { throw "The $($case.Name) branch probe failed." }
        $results[$case.Name] = $output | ConvertFrom-Json
        if ($results[$case.Name].Mode -cne $case.Mode) { throw "Missing $($case.Name) runtime evidence." }
    }
    return $results
}

function Wait-ExpressionState([string]$Label, [decimal]$Amount, [int]$Notifications, [int]$Timeout = 60) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Timeout)
    do {
        if (Test-Path -LiteralPath $states) {
            foreach ($line in Get-Content -LiteralPath $states) {
                try { $state = ConvertFrom-Json -InputObject $line }
                catch [ArgumentException] { continue }
                if ([string]::Equals($state.Label, $Label, [StringComparison]::Ordinal) -and
                    $state.Amount -eq $Amount -and $state.Notifications -eq $Notifications -and
                    [string]::Equals($state.Unchanged, "Loan $Notifications", [StringComparison]::Ordinal)) { return $state }
            }
        }
        if ($watcher.HasExited -or ((Test-Path -LiteralPath $errors) -and
            (Select-String -LiteralPath $errors -SimpleMatch 'Fix the error to continue' -Quiet))) { break }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    foreach ($file in $log,$errors,$states) {
        if (Test-Path $file) { Get-Content $file -Tail 18 | Write-Host }
    }
    throw "The detached expression probe did not reach '$Label' and $Amount."
}

try {
    foreach ($key in $settings.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
        [Environment]::SetEnvironmentVariable($key, $settings[$key], 'Process')
    }
    $branchResults = if ($checkBranches) {
        Test-BranchOptions
        # The running watch probe uses WPF MultiBindings and must keep its
        # original observers even when the project also requests this option.
        $env:TypedXamlActiveBranches = 'true'
    }
    $watcher = Start-Process -FilePath "$PSHOME/pwsh.exe" -WindowStyle Hidden -PassThru -WorkingDirectory $source -ArgumentList @(
        '-NoProfile', '-File', ('"{0}"' -f $driver), '-Project', ('"{0}"' -f $project), '-Session', ('"{0}"' -f $session)
    ) -RedirectStandardOutput $log -RedirectStandardError $errors
    $before = Wait-ExpressionState 'Loan 0!' 8 0 120
    $id = $packageId.ToLowerInvariant()
    $version = $verified.PackageVersion.ToLowerInvariant()
    if ((Get-FileHash "$run/packages/$id/$version/$id.$version.nupkg").Hash -cne $verified.PackageSHA256) {
        throw 'The app restored a different package.'
    }
    $dll = Join-Path $session "live/bin/$name/debug/$name.dll"
    $usings = Join-Path $session "live/obj/$name/debug/$name.GlobalUsings.g.cs"
    if (!(Select-String -LiteralPath $usings -SimpleMatch 'System.Windows.Forms;' -Quiet)) {
        throw 'The mixed desktop probe did not import Windows Forms.'
    }
    $hash = (Get-FileHash -LiteralPath $dll).Hash
    $original = [IO.File]::ReadAllText($xaml)
    $edit = $original.Replace('Caption + "!"', 'Caption + "?"').Replace('Quantity * Price', 'Quantity * Price * 1.25m')
    [IO.File]::WriteAllText($xaml, $edit)
    & $driver -Project $project -Session $session -Apply
    $after = Wait-ExpressionState 'Loan 0?' 10 0
    # U+200B is ignored by PowerShell's culture-aware string equality.
    # This update changes only that character in the generated method.
    $zeroWidth = [char]0x200b
    $edit = $edit.Replace('Caption + "?"', 'Caption + "' + $zeroWidth + '?"')
    [IO.File]::WriteAllText($xaml, $edit)
    & $driver -Project $project -Session $session -Apply
    $unicode = Wait-ExpressionState "Loan 0$($zeroWidth)?" 10 0
    $watchFile = Join-Path $session 'managed/Expressions.cs'
    $accepted = (Get-FileHash $watchFile).Hash
    foreach ($override in 'bin', 'generated') {
        $env:TypedXamlTestUnsafeOutput = $override
        try {
            & $driver -Project $project -Session $session -Apply 6> "$run/unsafe-output.log"
            throw 'A project with an external build output path was accepted.'
        } catch {
            if ($_.Exception.Message -notlike 'The candidate did not compile.*' -or
                !(Select-String -LiteralPath "$run/unsafe-output.log" -SimpleMatch 'requires isolated build outputs' -Quiet) -or
                (Test-Path -LiteralPath "$run/custom-bin") -or (Test-Path -LiteralPath "$run/custom-usings.g.cs")) { throw }
        } finally { $env:TypedXamlTestUnsafeOutput = 'false' }
    }
    $invalid = @(
        @{ Text = $original; MoveDictionary = $true; Error = 'Rebuild required.*' }
        @{ Text = $original; Dictionary = $dictionary.Replace('Orange', 'Green'); Error = 'Rebuild required.*' }
        @{ Text = $edit.Replace('Caption +', 'OtherCaption +'); Error = 'Rebuild required.*' }
        @{ Text = $edit.Replace('Language="en-US"', 'Language="fr-FR"'); Error = 'Rebuild required.*' }
        @{ Text = $edit.Replace('Quantity * Price', 'Quantity * MissingPrice'); Error = 'The candidate did not compile.*' }
    )
    foreach ($bad in $invalid) {
        [IO.File]::WriteAllText($xaml, $bad.Text)
        if ($bad.MoveDictionary) {
            # Only the resource path should change. A redundant file write
            # immediately before the move races dotnet watch reading the old path.
            if (![string]::Equals([IO.File]::ReadAllText($plain), $dictionary, [StringComparison]::Ordinal)) {
                throw 'The dictionary relocation requires the unchanged resource.'
            }
            $folder = New-Item -ItemType Directory -Path "$source/Themes"
            $moved = Join-Path $folder.FullName 'Plain.xaml'
            Move-Item -LiteralPath $plain -Destination $moved
        } else {
            $content = $bad.Dictionary ?? $dictionary
            if (![string]::Equals([IO.File]::ReadAllText($plain), $content, [StringComparison]::Ordinal)) {
                [IO.File]::WriteAllText($plain, $content)
            }
        }
        try {
            & $driver -Project $project -Session $session -Apply 6> "$run/rejection.log"
            throw 'A change outside the supported expression body was accepted.'
        } catch {
            if ($_.Exception.Message -notlike $bad.Error) { throw }
        } finally {
            if ($bad.MoveDictionary) { Move-Item -LiteralPath $moved -Destination $plain }
        }
        if ((Get-FileHash $watchFile).Hash -cne $accepted) { throw 'A rejected edit modified the live source.' }
    }
    if (!(Select-String -LiteralPath "$run/rejection.log" -SimpleMatch 'TX0201' -Quiet)) {
        throw 'The invalid member did not reach the expression compiler.'
    }
    [IO.File]::WriteAllText($xaml, $edit)
    [IO.File]::WriteAllText("$run/notify.command", '')
    $next = Wait-ExpressionState "Loan 1$($zeroWidth)?" 15 1
    [IO.File]::WriteAllText($xaml, $original)
    & $driver -Project $project -Session $session -Apply
    $reverted = Wait-ExpressionState 'Loan 1!' 12 1
    foreach ($state in $after, $unicode, $next, $reverted) {
        if ($state.Pid -ne $before.Pid -or $state.Instance -cne $before.Instance -or (Get-FileHash $dll).Hash -cne $hash) {
            throw 'The application restarted, rebuilt or created a new view.'
        }
    }
    # The running probe used WinForms global usings. Also compile the same
    # external evaluators and refresh helper at the package's C# 9 baseline.
    $legacy = Join-Path $run 'csharp9'
    New-Item -ItemType Directory -Path "$legacy/managed" | Out-Null
    Copy-Item -LiteralPath $watchFile -Destination "$legacy/managed"
    $compatibility = @(
        "-p:CustomBeforeMicrosoftCommonTargets=$PSScriptRoot/ExpressionHotReload/Watch.targets"
        "-p:TypedXamlWatchProject=$project"
        "-p:TypedXamlWatchRoot=$legacy"
        '-p:TypedXamlWatchLive=true', '-p:LangVersion=9.0', '-p:ImplicitUsings=disable'
    )
    & dotnet build $project -c Debug --nologo --disable-build-servers -v:q --artifacts-path "$legacy/live" @compatibility
    if ($LASTEXITCODE) { throw 'C# 9 watch-source compatibility build failed.' }
    $reader = [System.Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead("$legacy/live/bin/$name/debug/$name.dll"))
    try {
        $metadata = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($reader)
        $types = $metadata.TypeDefinitions | ForEach-Object { $metadata.GetString($metadata.GetTypeDefinition($_).Name) }
        if ('ExpressionRefresh' -notin $types) { throw 'C# 9 build omitted the refresh helper.' }
    } finally { $reader.Dispose() }
    [pscustomobject]@{
        Passed = $true; PackageVersion = $verified.PackageVersion; PackageSHA256 = $verified.PackageSHA256
        Before = $before; After = $after; Unicode = $unicode; NextNotification = $next; Reverted = $reverted
        AppDllUnchanged = $true; RejectedChanges = $invalid.Count; ExternalOutputRejected = $true
        WindowsFormsImplicitUsings = $true; CSharp9Compiled = $true
        ActiveBranches = $branchResults
    } | ConvertTo-Json -Depth 4 | Set-Content "$run/result.json"
    Get-Content "$run/result.json"
} finally {
    try {
        if ($watcher) {
            [IO.File]::WriteAllText("$run/stop.command", '')
            if (!$watcher.WaitForExit(1500)) {
                try { $watcher.Kill($true) } catch [InvalidOperationException] {}
                if (!$watcher.WaitForExit(5000)) { throw 'The Hot Reload watcher did not exit.' }
            }
            $watcher.Dispose()
        }
    } finally {
        foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key], 'Process') }
    }
}
