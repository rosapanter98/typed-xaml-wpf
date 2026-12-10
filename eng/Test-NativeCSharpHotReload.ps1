#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [ValidatePattern('^8\.0\.\d+$')][string]$SdkVersion = '8.0.428'
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'The detached WPF Hot Reload probe requires Windows.' }
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
if (![IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$run = [IO.Path]::GetFullPath($OutputRoot)
$verified = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
$packageId = Get-WxsgVerifiedPackageId $verified
if ($verified.Passed -ne $true -or $verified.Published -ne $false -or
    $verified.PackageVersion -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or
    (Get-FileHash -LiteralPath $verified.PackagePath).Hash -cne $verified.PackageSHA256) {
    throw 'Expected the verified local package.'
}

$project = 'NativeCSharpHotReloadSmoke'
$fixture = Join-Path $PSScriptRoot "../tests/$project"
$source = Join-Path $run 'source'
$watchLog = Join-Path $run 'watch.log'
$errorLog = Join-Path $run 'watch-errors.log'
$states = Join-Path $run 'states.jsonl'
New-Item -Path $source,"$run/feed","$run/tmp","$run/cli" -ItemType Directory | Out-Null
foreach ($name in "$project.csproj",'ProbeView.xaml','Program.cs','Model.cs') {
    Copy-Item -LiteralPath (Join-Path $fixture $name) -Destination $source
}
Copy-Item -LiteralPath $verified.PackagePath -Destination "$run/feed"
@{ sdk = @{ version = $SdkVersion; rollForward = 'disable' } } |
    ConvertTo-Json | Set-Content -LiteralPath "$source/global.json"
$escapedFeed = [Security.SecurityElement]::Escape("$run/feed")
@"
<configuration>
  <packageSources><clear /><add key="candidate" value="$escapedFeed" /></packageSources>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
</configuration>
"@ | Set-Content -LiteralPath "$source/NuGet.Config"

$settings = @{
    DOTNET_CLI_HOME = "$run/cli"
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER = '1'
    DOTNET_WATCH_SUPPRESS_BROWSER_REFRESH = '1'
    DOTNET_WATCH_SUPPRESS_EMOJIS = '1'
    DOTNET_WATCH_RESTART_ON_RUDE_EDIT = '1'
    MSBUILDDISABLENODEREUSE = '1'
    NUGET_PACKAGES = "$run/packages"
    NUGET_HTTP_CACHE_PATH = "$run/http-cache"
    NUGET_PLUGINS_CACHE_PATH = "$run/plugin-cache"
    NUGET_SCRATCH = "$run/nuget-scratch"
    TEMP = "$run/tmp"
    TMP = "$run/tmp"
    TYPED_XAML_WATCH_OUTPUT = $run
    WxsgPackageId = $packageId
    WxsgPackageVersion = [string]$verified.PackageVersion
}
$previous = @{}
$watcher = $null

function Wait-ProbeState([int]$Timeout, [scriptblock]$Condition, [string]$Phase) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Timeout)
    do {
        if (Test-Path -LiteralPath $states) {
            foreach ($line in Get-Content -LiteralPath $states) {
                # The latest line can still be getting written by the child.
                try { $state = ConvertFrom-Json -InputObject $line }
                catch [ArgumentException] { continue }
                if ($state -and (& $Condition $state)) { return $state }
            }
        }
        if ($watcher.HasExited) { break }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    foreach ($log in $watchLog,$errorLog,$states) {
        if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 24 | Write-Host }
    }
    throw "The watcher did not reach $Phase."
}

try {
    foreach ($name in $settings.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
    }
    $dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
    $watch = @{
        FilePath = $dotnet
        ArgumentList = @('watch','--non-interactive','--project',"$project.csproj",'run','--no-launch-profile')
        WorkingDirectory = $source
        WindowStyle = 'Hidden'
        PassThru = $true
        RedirectStandardOutput = $watchLog
        RedirectStandardError = $errorLog
    }
    $watcher = Start-Process @watch

    $before = Wait-ProbeState 90 {
        param($state)
        $state.Stock -ceq 'Initial' -and $state.Typed -ceq 'Initial' -and $state.Expression -ceq 'Initial!' -and !$state.GetterExists
    } 'the initial detached view'
    $id = $packageId.ToLowerInvariant()
    $version = $verified.PackageVersion.ToLowerInvariant()
    $restored = Join-Path "$run/packages" "$id/$version/$id.$version.nupkg"
    if ((Get-FileHash -LiteralPath $restored).Hash -cne $verified.PackageSHA256) {
        throw 'The watcher did not restore the verified package.'
    }
    $dll = Join-Path $source "bin/Debug/net8.0-windows/$project.dll"
    $builtHash = (Get-FileHash -LiteralPath $dll).Hash
    $model = Join-Path $source 'Model.cs'
    $initial = '    public string Caption => "Initial";'
    $updated = @(
        '    public string Caption => ReloadedCaption;'
        '    public string ReloadedCaption => "Reloaded";'
    ) -join [Environment]::NewLine
    $original = [IO.File]::ReadAllText($model)
    if (!$original.Contains($initial)) { throw 'Expected the original bound ViewModel property.' }
    [IO.File]::WriteAllText($model, $original.Replace($initial, $updated))

    $after = Wait-ProbeState 45 {
        param($state)
        $state.Stock -ceq 'Reloaded' -and $state.Typed -ceq 'Reloaded' -and $state.Expression -ceq 'Reloaded!' -and $state.GetterExists
    } 'the new getter and refreshed bindings'
    if ($after.Pid -ne $before.Pid -or $after.Instance -cne $before.Instance -or
        (Get-FileHash -LiteralPath $dll).Hash -cne $builtHash) {
        throw 'The update restarted or rebuilt the app instead of applying a C# delta.'
    }
    [pscustomobject]@{
        Passed = $true
        PackageVersion = $verified.PackageVersion
        PackageSHA256 = $verified.PackageSHA256
        SdkVersion = $SdkVersion
        Before = $before
        After = $after
        AppDllUnchanged = $true
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$run/result.json"
    Get-Content -LiteralPath "$run/result.json"
} finally {
    try {
        if ($null -ne $watcher) {
            try { [IO.File]::WriteAllText((Join-Path $run 'stop'), 'stop') }
            finally {
                if (!$watcher.HasExited) {
                    try { $watcher.Kill($true) } catch [InvalidOperationException] {}
                }
                if (!$watcher.WaitForExit(5000)) { throw 'The Hot Reload watcher did not exit.' }
            }
        }
    } finally {
        if ($null -ne $watcher) { $watcher.Dispose() }
        foreach ($name in $previous.Keys) {
            [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
        }
    }
}
