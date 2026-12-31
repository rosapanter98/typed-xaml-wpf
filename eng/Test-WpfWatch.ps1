#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputRoot,
    [Parameter(Mandatory)][ValidatePattern('^10\.\d+\.\d+$')][string]$ConsumerSdk,
    [Parameter(Mandatory)][string]$LibraryPackage,
    [Parameter(Mandatory)][string]$ToolPackage,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$')][string]$PackageVersion,
    [ValidateRange(0, 20)][int]$MeasureSaves = 0
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
if (!$IsWindows -or ![IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use Windows and a fresh absolute output folder.'
}

$run = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($OutputRoot))
$source = Join-Path $run 'Loans App'
$session = Join-Path $run 'watch session'
$fixture = Join-Path $PSScriptRoot '../tests/NativeExpressionHotReloadSmoke'
$log = Join-Path $run 'watch.log'
$errors = Join-Path $run 'watch-errors.log'
$states = Join-Path $run 'states.jsonl'
$managed = Join-Path $session 'managed/Expressions.cs'
$xaml = Join-Path $source 'ProbeView.xaml'
$model = Join-Path $source 'Program.cs'
$original = [IO.File]::ReadAllText("$fixture/ProbeView.xaml")
$checkWarm = [version]($PackageVersion.Split('-')[0]) -ge [version]'3.11.0'
$libraryHash = (Get-FileHash -LiteralPath $LibraryPackage).Hash
$toolHash = (Get-FileHash -LiteralPath $ToolPackage).Hash
New-Item -ItemType Directory -Path $source,"$source/obj","$run/tmp","$run/home","$run/feed","$run/tools" | Out-Null
Copy-Item -LiteralPath $LibraryPackage -Destination "$run/feed/TypedXaml.Wpf.$PackageVersion.nupkg"
Copy-Item -LiteralPath $ToolPackage -Destination "$run/feed/TypedXaml.Wpf.Tool.$PackageVersion.nupkg"
Copy-Item -LiteralPath "$fixture/NativeExpressionHotReloadSmoke.csproj" -Destination "$source/Loans.csproj"
Copy-Item -LiteralPath "$fixture/Program.cs","$fixture/ProbeView.xaml" -Destination $source
Write-WpfConsumerConfig "$source/NuGet.Config" "$run/feed" 'TypedXaml.Wpf' @('Microsoft.NETCore.App.Ref', 'Microsoft.WindowsDesktop.App.Ref')
@{ sdk = @{ version = $ConsumerSdk; rollForward = 'disable' } } | ConvertTo-Json | Set-Content "$source/global.json"
$feed = [Security.SecurityElement]::Escape("$run/feed")
"<configuration><packageSources><clear/><add key='local' value='$feed'/></packageSources></configuration>" |
    Set-Content "$run/Tool.NuGet.Config"

[IO.File]::WriteAllText("$run/external.txt", 'initial')
# Arm only for the last save. Cancellation must also stop the in-flight
# candidate build, including its child process, without touching the live file.
@'
<Project>
  <ItemGroup>
    <AdditionalFiles Include="$(TYPED_XAML_EXPRESSION_PROBE)/external.txt" />
  </ItemGroup>
  <Target Name="RecordCandidateCompile" BeforeTargets="CoreCompile"
          Condition="'$(TypedXamlWatchLive)' != 'true' and Exists('$(TYPED_XAML_EXPRESSION_PROBE)/warm')">
    <WriteLinesToFile File="$(TYPED_XAML_EXPRESSION_PROBE)/rebuilt" Lines="unexpected" />
  </Target>
  <Target Name="HoldCandidate" BeforeTargets="PrepareForBuild"
          Condition="'$(TypedXamlWatchLive)' != 'true' and Exists('$(TYPED_XAML_EXPRESSION_PROBE)/hold')">
    <Exec Command="pwsh -NoProfile -NonInteractive -Command &quot;[IO.File]::WriteAllText([IO.Path]::Combine($env:TYPED_XAML_EXPRESSION_PROBE, 'held.pid'), $PID.ToString()); Start-Sleep -Seconds 90&quot;" />
  </Target>
</Project>
'@ | Set-Content "$source/Directory.Build.targets"

$settings = @{
    DOTNET_CLI_HOME = "$run/home"; DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'; DOTNET_NOLOGO = 'true'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'; DOTNET_WATCH_SUPPRESS_EMOJIS = '1'
    MSBUILDDISABLENODEREUSE = '1'; UseSharedCompilation = 'false'; TEMP = "$run/tmp"; TMP = "$run/tmp"
    NUGET_PACKAGES = "$run/packages"; NUGET_HTTP_CACHE_PATH = "$run/http"
    NUGET_SCRATCH = "$run/scratch"; NUGET_PLUGINS_CACHE_PATH = "$run/plugins"
    TYPED_XAML_EXPRESSION_PROBE = $run; TypedXamlTestUnsafeOutput = 'false'
    WxsgPackageVersion = $PackageVersion; WxsgPackageId = 'TypedXaml.Wpf'
    PATH = "$run\tools;$env:PATH"
}
$previous = @{}
$watcher = $null
$children = @{}
$pollMilliseconds = 150

function Wait-Watch([string]$Description, [scriptblock]$Check, [int]$Seconds = 90) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        $result = & $Check
        if ($result) { return $result }
        if ($watcher.HasExited) { break }
        Start-Sleep -Milliseconds $pollMilliseconds
    } while ([DateTime]::UtcNow -lt $deadline)
    foreach ($file in $log, $errors, $states) {
        if (Test-Path -LiteralPath $file) { Get-Content -LiteralPath $file -Tail 15 | Write-Host }
    }
    throw "The installed watcher did not reach $Description."
}

function Assert-OriginalModel($State) {
    if ($State.Label -like 'Unexpected *' -or $State.Unchanged -like 'Unexpected *' -or $State.Amount -gt 18) {
        throw 'An unrelated C# edit changed the running model.'
    }
}

function Wait-Value([string]$Label, [decimal]$Amount, [int]$Notifications) {
    Wait-Watch "label '$Label' and amount $Amount" {
        if (Test-Path -LiteralPath $states) {
            $line = Get-Content -LiteralPath $states -Tail 1
            if (!$line) { return }
            try { $state = ConvertFrom-Json -InputObject $line }
            catch [ArgumentException] { return }
            Assert-OriginalModel $state
            if ($state.Label -ceq $Label -and $state.Amount -eq $Amount -and
                $state.Notifications -eq $Notifications -and $state.Unchanged -ceq "Loan $Notifications") { $state }
        }
    }
}

function Get-StatusCount([string]$Message) {
    if (!(Test-Path -LiteralPath $log)) { return 0 }
    $contents = [string](Get-Content -LiteralPath $log -Raw)
    return [regex]::Matches($contents, [regex]::Escape($Message)).Count
}

function Save-View([string]$Text) {
    [IO.File]::WriteAllText("$run/edit.tmp", $Text)
    [IO.File]::Move("$run/edit.tmp", $xaml, $true)
}

function Wait-Revision([string]$File, [string]$Message, [int]$PreviousCount) {
    Wait-Watch $Message {
        $path = Join-Path $session $File
        if ((Get-StatusCount $Message) -gt $PreviousCount -and (Test-Path -LiteralPath $path)) {
            $revision = [IO.File]::ReadAllText($path)
            if ($revision -cmatch '^[A-F0-9]{64}$' -and [IO.File]::ReadAllText($managed).Contains($revision)) { $revision }
        }
    } 150
}

function Track-Process([int]$Id) {
    $process = Get-Process -Id $Id
    $branch = @()
    while ($process -and $process.Id -ne $watcher.Id -and !$children.ContainsKey($process.Id)) {
        if ($process.StartTime -lt $watcher.StartTime) { throw 'Unexpected watch process ancestry.' }
        $branch += $process
        $process = $process.Parent
    }
    if (!$process) { throw 'The detached process is outside the watch process tree.' }
    foreach ($child in $branch) { $children[$child.Id] = $child }
}

Push-Location $source
try {
    foreach ($key in $settings.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
        [Environment]::SetEnvironmentVariable($key, $settings[$key], 'Process')
    }
    if ((& dotnet --version) -cne $ConsumerSdk) { throw 'The requested consumer SDK was not selected.' }
    & dotnet tool install TypedXaml.Wpf.Tool --version $PackageVersion --tool-path "$run/tools" --configfile "$run/Tool.NuGet.Config"
    if ($LASTEXITCODE -or (Get-Command dotnet-typed-xaml.exe -CommandType Application | Select-Object -First 1).Source -ne "$run\tools\dotnet-typed-xaml.exe") {
        throw 'The local Typed XAML command was not installed or resolved.'
    }
    $installed = Get-ChildItem -LiteralPath "$run/tools" -Recurse -Force -Filter "typedxaml.wpf.tool.$PackageVersion.nupkg"
    if (!$installed -or (Get-FileHash -LiteralPath $installed.FullName).Hash -cne $toolHash) {
        throw 'The installed tool is not the supplied package.'
    }

    if ($checkWarm) {
        $checkOnly = $original.Replace('</StackPanel>', '<Button Content="{= Quantity * Price}" /></StackPanel>')
        try {
            [IO.File]::WriteAllText($xaml, $checkOnly)
            & dotnet typed-xaml watch Loans.csproj --check *> "$run/check.log"
            $report = Get-Content -LiteralPath "$run/check.log" -Raw
            if ($LASTEXITCODE -or (Test-Path -LiteralPath $states) -or
                $report -notmatch 'ProbeView.xaml\(8,\d+\): Eligible\.' -or
                $report -notmatch 'ProbeView.xaml\(9,\d+\): Eligible\.' -or
                $report -notmatch 'ProbeView.xaml\(11,\d+\): Rebuild required\. Only TextBlock.Text' -or
                $report -notmatch 'Eligible expressions: 2. Rebuild required: 1.' -or $report.Contains('Quantity * Price')) {
                throw "Expression eligibility or startup check failed. See $run/check.log."
            }
        } finally { [IO.File]::WriteAllText($xaml, $original) }
    }

    # This fixture never shows a window. Its dependency property observer also
    # checks the original view, model, binding instances and keyboard focus.
    $watcher = Start-Process -FilePath dotnet -WindowStyle Hidden -PassThru -WorkingDirectory $source -ArgumentList @(
        'typed-xaml', 'watch', 'Loans.csproj', '--session', ('"{0}"' -f $session)
    ) -RedirectStandardOutput $log -RedirectStandardError $errors
    $ready = Wait-Revision 'ready.txt' 'Watching expressions.' 0
    $initial = Wait-Value 'Loan 0!' 8 0
    Track-Process $initial.Pid
    $version = $PackageVersion.ToLowerInvariant()
    if ((Get-FileHash "$run/packages/typedxaml.wpf/$version/typedxaml.wpf.$version.nupkg").Hash -cne $libraryHash) {
        throw 'The app restored a different library.'
    }
    $dll = Join-Path $session 'live/bin/Loans/debug/Loans.dll'
    $hash = (Get-FileHash -LiteralPath $dll).Hash
    $applied = 'Expression update applied.'
    $edit = $original.Replace('Caption + "!"', 'Caption + "?"').Replace('Quantity * Price', 'Quantity * Price * 1.25m')
    # A new SDK Compile item must block a valid XAML edit. An IDE-generated
    # file in the project's excluded obj tree must not keep blocking it.
    $accepted = (Get-FileHash -LiteralPath $managed).Hash
    $added = Join-Path $source 'AnotherModel.cs'
    [IO.File]::WriteAllText("$source/obj/DesignTime.g.cs", '// IDE output')
    [IO.File]::WriteAllText($added, 'internal class AnotherModel {}')
    Save-View $edit
    $null = Wait-Watch 'a new project input rejection' { (Get-StatusCount 'Rebuild required.') -gt 0 }
    if ((Get-FileHash -LiteralPath $managed).Hash -cne $accepted -or
        (Test-Path -LiteralPath "$session/applied.txt") -or
        (Get-ChildItem -LiteralPath "$session/sources" -Recurse -File -Filter AnotherModel.cs)) {
        throw 'A new project input reached the running app or its frozen source tree.'
    }
    [IO.File]::Delete($added)
    $first = Wait-Revision 'applied.txt' $applied 0
    $updated = Wait-Value 'Loan 0?' 10 0

    if ($checkWarm) {
        # Alter a generator input outside the watcher tree. The next page
        # capture must spot the new bytes even though the project is unchanged.
        [IO.File]::WriteAllText("$run/warm", '')
        [IO.File]::WriteAllText("$run/external.txt", 'changed')
        $count = Get-StatusCount 'Rebuild required.'
        Save-View $edit.Replace('"?"', '"x"')
        $null = Wait-Watch 'a changed generator input' { (Get-StatusCount 'Rebuild required.') -gt $count }
        if ([IO.File]::ReadAllText("$session/applied.txt") -cne $first) { throw 'A changed generator input reached the app.' }
        [IO.File]::WriteAllText("$run/external.txt", 'initial')
    }
    # Exclude startup and the first accepted edit. Use a different literal
    # for every save and wait for the running view to show that exact value.
    if ($MeasureSaves) {
        $pollMilliseconds = 15
        $timings = for ($i = 0; $i -lt $MeasureSaves; $i++) {
            $letter = [char]([int][char]'c' + $i)
            $candidate = $edit.Replace('"?"', ('"' + $letter + '"'))
            $count = Get-StatusCount $applied
            $clock = [Diagnostics.Stopwatch]::StartNew()
            Save-View $candidate
            $null = Wait-Revision 'applied.txt' $applied $count
            $ack = $clock.Elapsed.TotalMilliseconds
            $state = Wait-Value "Loan 0$letter" 10 0
            $clock.Stop()
            if ($state.Instance -cne $initial.Instance -or $state.Pid -ne $initial.Pid -or
                (Get-FileHash -LiteralPath $dll).Hash -cne $hash) { throw 'A timed save restarted or rebuilt the app.' }
            [pscustomobject]@{
                Save = $i + 1; AppliedMs = [math]::Round($ack)
                ObservedMs = [math]::Round($clock.Elapsed.TotalMilliseconds)
            }
        }
        $pollMilliseconds = 150
        ConvertTo-Json -InputObject @($timings) | Set-Content "$run/warm-saves.json"
    }
    $count = Get-StatusCount $applied
    $last = $edit.Replace('1.25m', '1.5m').Replace('"?"', '"#"')
    Save-View $edit.Replace('"?"', '"a"')
    Save-View $edit.Replace('"?"', '"b"')
    Save-View $last
    $rapid = Wait-Value 'Loan 0#' 12 0
    $latest = Wait-Revision 'applied.txt' $applied $count
    if ((Get-StatusCount $applied) -ne $count + 1) { throw 'Rapid saves were not coalesced.' }
    if ($checkWarm) {
        if (Test-Path -LiteralPath "$run/rebuilt") { throw 'A page-only save recompiled the capture executable.' }
        [IO.File]::Delete("$run/warm")
    }

    $accepted = (Get-FileHash -LiteralPath $managed).Hash
    foreach ($case in @(
        @{ Text = $last.Replace('Quantity * Price', 'Quantity * MissingPrice'); Message = 'The candidate did not compile.' }
        @{ Text = $last.Replace('Language="en-US"', 'Language="fr-FR"'); Message = 'Rebuild required.' }
    )) {
        $count = Get-StatusCount $case.Message
        Save-View $case.Text
        $null = Wait-Watch $case.Message { (Get-StatusCount $case.Message) -gt $count }
        if ((Get-FileHash -LiteralPath $managed).Hash -cne $accepted -or [IO.File]::ReadAllText("$session/applied.txt") -cne $latest) {
            throw 'A rejected change replaced the live evaluator.'
        }
    }
    # A C# edit can normally reach dotnet watch without going through a
    # candidate build. Reject it and prove a model notification still reads
    # the original getter while the modified source is on disk.
    $code = [IO.File]::ReadAllText($model)
    $change = $code.Replace('Caption => "Loan "', 'Caption => "Unexpected "').Replace('Quantity => 2 +', 'Quantity => 20 +')
    if ($change -ceq $code) { throw 'The model fixture no longer exercises C# edits.' }
    $count = Get-StatusCount 'Rebuild required.'
    [IO.File]::WriteAllText($model, $change)
    $null = Wait-Watch 'a C# rejection' { (Get-StatusCount 'Rebuild required.') -gt $count }
    $count = Get-StatusCount 'Rebuild required.'
    Save-View $last
    $null = Wait-Watch 'a blocked XAML save after a C# edit' { (Get-StatusCount 'Rebuild required.') -gt $count }
    # Roslyn can apply an unrelated source change after the driver's rejection.
    # Leave it on disk through the .NET watcher debounce and metadata update.
    Start-Sleep -Seconds 2
    [IO.File]::WriteAllText("$run/notify.command", '')
    $next = Wait-Value 'Loan 1#' 18 1
    [IO.File]::WriteAllText($model, $code)
    $count = Get-StatusCount $applied
    Save-View $original
    $revert = Wait-Revision 'applied.txt' $applied $count
    $reverted = Wait-Value 'Loan 1!' 12 1
    if (@($ready, $first, $latest, $revert | Sort-Object -Unique).Count -ne 4 -or
        (Get-StatusCount 'Expression update submitted.') -ne (Get-StatusCount $applied)) {
        throw 'An update reused an acknowledgement or was submitted without confirmation.'
    }
    if ((Get-FileHash -LiteralPath $dll).Hash -cne $hash -or [IO.File]::ReadAllText("$session/ready.txt") -cne $ready) {
        throw 'The running application was rebuilt or restarted.'
    }

    $accepted = (Get-FileHash -LiteralPath $managed).Hash
    [IO.File]::WriteAllText("$run/hold", '')
    Save-View $edit
    $held = Wait-Watch 'an in-flight capture' {
        if (Test-Path -LiteralPath "$run/held.pid") { Get-Content -LiteralPath "$run/held.pid" -Raw }
    }
    Track-Process ([int]$held)
    [IO.File]::WriteAllText("$session/stop.txt", '')
    if (!$watcher.WaitForExit(20000) -or $watcher.ExitCode -ne 0) { throw 'The watch command did not stop cleanly.' }
    foreach ($child in $children.Values) {
        if (!$child.WaitForExit(5000)) { throw "Child process $($child.Id) outlived the watch command." }
    }
    foreach ($state in Get-Content -LiteralPath $states | ConvertFrom-Json) {
        if ($state.Pid -ne $initial.Pid -or $state.Instance -cne $initial.Instance) { throw 'The app or view restarted.' }
        Assert-OriginalModel $state
    }
    if ((Test-Path -LiteralPath "$session/watching.lock") -or (Test-Path -LiteralPath "$session/Expressions.tmp")) {
        throw 'The watcher left an active lease or staged evaluator.'
    }
    if ((Get-FileHash -LiteralPath $managed).Hash -cne $accepted -or [IO.File]::ReadAllText($xaml) -cne $edit) {
        throw 'Cancellation changed a source file or replaced the live evaluator.'
    }
    [pscustomobject]@{
        Passed = $true; PackageVersion = $PackageVersion; ConsumerSdk = $ConsumerSdk
        LibraryPackageSHA256 = $libraryHash; ToolPackageSHA256 = $toolHash
        Before = $initial; After = $updated; Rapid = $rapid; NextNotification = $next; Reverted = $reverted
        RejectedChanges = if ($checkWarm) { 6 } else { 5 }
        CheckedWithoutLaunch = $checkWarm; WarmCapture = $checkWarm
        AppDllUnchanged = $true; CanceledDuringBuild = $true; ProcessesExited = $children.Count
    } | ConvertTo-Json -Depth 4 | Set-Content "$run/result.json"
    Get-Content "$run/result.json"
} finally {
    try {
        if ($watcher -and !$watcher.HasExited) {
            if (Test-Path -LiteralPath $session) { [IO.File]::WriteAllText("$session/stop.txt", '') }
            if (!$watcher.WaitForExit(5000)) { $watcher.Kill($true); $null = $watcher.WaitForExit(5000) }
        }
        foreach ($child in $children.Values) {
            if (!$child.HasExited) { $child.Kill($true); $null = $child.WaitForExit(5000) }
            $child.Dispose()
        }
        if ($watcher) { $watcher.Dispose() }
    } finally {
        foreach ($key in $previous.Keys) {
            $value = $previous[$key]
            if ($null -eq $value) { $value = [NullString]::Value }
            [Environment]::SetEnvironmentVariable($key, $value, 'Process')
        }
        Pop-Location
    }
}
