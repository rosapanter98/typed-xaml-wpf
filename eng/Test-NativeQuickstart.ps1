#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [ValidatePattern('^1[01]\.0\.\d+$')][string]$SdkVersion,
    [switch]$Toolkit
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
if (!$IsWindows) { throw 'The WPF quickstart verification requires Windows.' }
if (![IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$run = [IO.Path]::GetFullPath($OutputRoot)
$verifiedRoot = (Resolve-Path -LiteralPath $VerificationRoot).ProviderPath.TrimEnd('\', '/')
if ($run.StartsWith($verifiedRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Use an OutputRoot outside VerificationRoot.'
}
$verified = Get-Content -LiteralPath (Join-Path $verifiedRoot 'result.json') -Raw | ConvertFrom-Json
$packageId = 'TypedXaml.Wpf'
$version = [string]$verified.PackageVersion
$archive = [string]$verified.PackagePath
if ($verified.Passed -ne $true -or $verified.Published -ne $false -or
    $verified.PackageId -cne $packageId -or $verified.ProjectSettingsContract -cne 'TypedXaml' -or
    $version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or
    (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -cne $verified.PackageSHA256) {
    throw 'Expected a successful verification receipt for the unchanged Typed XAML development package.'
}

$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    $nuspec = $zip.GetEntry("$packageId.nuspec")
    if ($null -eq $nuspec) { throw 'The verified package is missing its NuGet manifest.' }
    $reader = [IO.StreamReader]::new($nuspec.Open())
    try { [xml]$manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
    $readmePath = [string]$manifest.package.metadata.readme
    $readmeEntries = @($zip.Entries | Where-Object FullName -CEQ $readmePath)
    if ($readmePath -cne 'README.md' -or $readmeEntries.Count -ne 1) {
        throw 'The NuGet manifest must declare one README.md at the archive root.'
    }
    $reader = [IO.StreamReader]::new($readmeEntries[0].Open())
    try { $readme = $reader.ReadToEnd() } finally { $reader.Dispose() }
} finally {
    $zip.Dispose()
}

function Read-QuickstartSnippet([string]$Markdown, [string]$Language, [string]$Source) {
    $languagePattern = [regex]::Escape($Language)
    $block = [regex]::Match($Markdown, "(?ms)^(?<fence>~~~|\x60{3})$languagePattern\r?\n(?<code>.*?)^\k<fence>[ \t]*\r?$")
    $code = $block.Groups['code'].Value
    if ([string]::IsNullOrWhiteSpace($code)) {
        throw "$Source must supply a nonempty $Language quickstart snippet."
    }
    return $code
}

$readmeSection = [regex]::Match($readme, '(?ms)^## Start with one typed view\r?\n.*?(?=^#{1,2} |\z)')
$xaml = Read-QuickstartSnippet $readmeSection.Value 'xml' 'The packaged README'
$code = Read-QuickstartSnippet $readmeSection.Value 'csharp' 'The packaged README'
$guide = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../docs/Quickstart.md') -Raw
$guideSection = [regex]::Match($guide, '(?ms)^## Start with one typed view\r?\n.*?(?=^#{1,2} |\z)')
$guideXaml = Read-QuickstartSnippet $guideSection.Value 'xml' 'The quickstart'
$guideCode = Read-QuickstartSnippet $guideSection.Value 'csharp' 'The quickstart'
$lf = [string][char]10
$crlf = [string][char]13 + $lf
if ($xaml.Replace($crlf, $lf) -cne $guideXaml.Replace($crlf, $lf) -or
    $code.Replace($crlf, $lf) -cne $guideCode.Replace($crlf, $lf)) {
    throw 'The packaged README snippets differ from docs/Quickstart.md.'
}

if (!$SdkVersion) { $SdkVersion = (Get-Content -LiteralPath (Join-Path $verifiedRoot 'sdk.log') -Raw).Trim() }
if ($SdkVersion -notmatch '^1[01]\.0\.\d+$') { throw 'The quickstart requires a .NET 10 or 11 SDK.' }
$targetFramework = "net$(([version]$SdkVersion).Major).0-windows"
$projectName = 'NameDemo'
$member = 'Name'
$typo = 'Naem'
if ($Toolkit) {
    $quickstart = [regex]::Match($guide, '(?ms)^## Use the MVVM Toolkit\r?\n.*?(?=^#{1,2} |\z)').Value
    $xaml = Read-QuickstartSnippet $quickstart 'xml' 'The MVVM Toolkit quickstart'
    $code = Read-QuickstartSnippet $quickstart 'csharp' 'The MVVM Toolkit quickstart'
    $toolkitVersion = [regex]::Match($quickstart, '(?m)^dotnet add package CommunityToolkit\.Mvvm --version ([\d.]+)\r?$').Groups[1].Value
    if (!$toolkitVersion) { throw 'The repository quickstart must specify the MVVM Toolkit version.' }
    $projectName = 'CheckoutDemo'
    $member = 'EditorTitle'
    $typo = 'EditorTtile'
}
$feed = Join-Path $run 'feed'
$packages = Join-Path $run 'packages'
$probe = Join-Path $run 'probe'
$temp = Join-Path $run 'tmp'
$cliHome = Join-Path $run 'cli'
New-Item -Path $feed, $packages, $probe, $temp, $cliHome -ItemType Directory | Out-Null
Copy-Item -LiteralPath $archive -Destination $feed
$quickstartProbe = Join-Path $PSScriptRoot '../tests/NativeQuickstartSmoke'
$probeProject = Join-Path $probe 'NativeQuickstartSmoke.csproj'
Copy-WpfFixtureProject (Join-Path $quickstartProbe 'NativeQuickstartSmoke.csproj') $probeProject $targetFramework
Copy-Item -LiteralPath (Join-Path $quickstartProbe 'Program.cs') -Destination $probe
@{ sdk = @{ version = $sdkVersion; rollForward = 'disable' } } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'global.json')
'<configuration><packageSources><clear /></packageSources><fallbackPackageFolders><clear /></fallbackPackageFolders></configuration>' |
    Set-Content -LiteralPath (Join-Path $run 'NuGet.Config')

$settings = @{
    DOTNET_CLI_HOME = $cliHome
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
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
foreach ($name in $settings.Keys) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }

function Invoke-QuickstartDotNet([string]$Step, [string[]]$Arguments, [switch]$ExpectFailure) {
    $log = Join-Path $run "$Step.log"
    $PSNativeCommandUseErrorActionPreference = $false
    & dotnet @Arguments *> $log
    if (($LASTEXITCODE -ne 0) -ne $ExpectFailure.IsPresent -or
        (Select-String -LiteralPath $log -Pattern 'warning (CS9057|CS8032|CS8784|CS8785|AD0001):' -Quiet)) {
        Get-Content -LiteralPath $log -Tail 30 | Write-Host
        throw "The quickstart $Step step returned an unexpected result. See $log."
    }
}

function Read-BindingDiagnostic([string]$Step, [string]$Source, [string]$Binding, [string]$Pattern, [switch]$LineOnly) {
    $location = @(Select-String -LiteralPath $Source -SimpleMatch $Binding)
    if ($location.Count -ne 1) { throw "Expected one '$Binding' in the Toolkit fixture." }
    $line = $location[0].LineNumber
    $column = $location[0].Line.IndexOf($Binding, [StringComparison]::Ordinal) + 1
    $lines = @(Get-Content -LiteralPath (Join-Path $run "$Step.log") |
        Where-Object { $_ -match '\b(?:error|warning) TX\d+:' } | ForEach-Object Trim | Sort-Object -Unique)
    $locationPattern = if ($LineOnly) { "\($line,[1-9]\d*(?:,$line,[1-9]\d*)?\)" }
        else { "\($line,$column,$line,$($column + $Binding.Length)\)" }
    $expected = [regex]::Escape($Source) + $locationPattern + ": $Pattern"
    if ($lines.Count -ne 1 -or $lines[0] -notmatch $expected) {
        $lines | Write-Host
        throw "Expected one diagnostic covering '$Binding' in the authored XAML. See $Step.log."
    }
    $lines[0]
}

function Test-CheckoutView {
    # This guide replaces both window files in the Toolkit example. Run it
    # before the separate picker fixtures introduce their own Loan model.
    $example = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../docs/CheckoutView.md') -Raw
    try {
        [IO.File]::WriteAllText($view, (Read-QuickstartSnippet $example 'xml' 'The checkout guide'))
        [IO.File]::WriteAllText("$view.cs", (Read-QuickstartSnippet $example 'csharp' 'The checkout guide'))
        Invoke-QuickstartDotNet 'checkout' @('build', '--no-restore', '--disable-build-servers', '-p:UseSharedCompilation=false')
        Invoke-QuickstartDotNet 'runtime-checkout' @($probeDll, $appAssembly, 'checkout')
        (Get-Content -LiteralPath (Join-Path $run 'runtime-checkout.log') -Raw).Trim()
    } finally {
        [IO.File]::WriteAllText($view, $xaml)
        [IO.File]::WriteAllText("$view.cs", $code)
    }
}

function Test-ToolkitBindings {
    $fixture = Join-Path $quickstartProbe 'Toolkit'
    $loanView = Join-Path (Get-Location).ProviderPath 'LoanView.xaml'
    $model = "$loanView.cs"
    $markup = [IO.File]::ReadAllText((Join-Path $fixture 'LoanView.xaml'))
    $codeBehind = [IO.File]::ReadAllText((Join-Path $fixture 'LoanView.xaml.cs'))
    $build = @('build', '--no-restore', '--disable-build-servers', '-tl:off', '-p:UseSharedCompilation=false')

    [IO.File]::WriteAllText($model, $codeBehind)
    [IO.File]::WriteAllText($loanView, $markup.Replace('Selected="{Bind Customer}"', 'Selected="{Bind Supplier}"'))
    Invoke-QuickstartDotNet 'wrong-customer' $build -ExpectFailure
    $mismatch = Read-BindingDiagnostic 'wrong-customer' $loanView '{Bind Supplier}' 'error TX0248:(?=.*\bSupplier\b)(?=.*\bCustomer\b)'

    [IO.File]::WriteAllText($loanView, $markup)
    [IO.File]::WriteAllText($model, $codeBehind.Replace('[NotifyPropertyChangedFor(nameof(Total))]', ''))
    Invoke-QuickstartDotNet 'missing-notification' $build
    $warning = Read-BindingDiagnostic 'missing-notification' $loanView '{Bind Total}' 'warning TX0247:(?=.*\bQuantity\b)(?=.*\bTotal\b)'
    Invoke-QuickstartDotNet 'runtime-stale' @($probeDll, $appAssembly, 'LoanView', 'missing')
    Invoke-QuickstartDotNet 'replay-notification' ($build + '-warnaserror:TX0247') -ExpectFailure
    $replay = Read-BindingDiagnostic 'replay-notification' $loanView '{Bind Total}' 'error TX0247:'
    if ($replay -cne $warning.Replace(': warning TX0247:', ': error TX0247:')) {
        throw 'Rebuilding unchanged inputs must preserve the TX0247 span and message under warning promotion.'
    }

    # Only MainWindow changes. LoanView must still report the warning in a
    # partial build, including when this invocation promotes it to an error.
    try {
        [IO.File]::WriteAllText($view, $xaml + [Environment]::NewLine)
        Invoke-QuickstartDotNet 'other-page-notification' ($build + '-warnaserror:TX0247') -ExpectFailure
        $other = Read-BindingDiagnostic 'other-page-notification' $loanView '{Bind Total}' 'error TX0247:'
        if ($other -cne $replay) { throw 'An edit to another page changed the Toolkit diagnostic.' }
    } finally {
        [IO.File]::WriteAllText($view, $xaml)
    }

    # A C#-only repair must remove the warning without touching XAML or clearing the build cache.
    [IO.File]::WriteAllText($model, $codeBehind)
    Invoke-QuickstartDotNet 'notification-repaired' $build
    if (Select-String -LiteralPath (Join-Path $run 'notification-repaired.log') -Pattern '\bwarning TX\d+:' -Quiet) {
        throw 'The corrected Toolkit bindings must build without Typed XAML warnings.'
    }
    Invoke-QuickstartDotNet 'runtime-notified' @($probeDll, $appAssembly, 'LoanView', 'repaired')
    [ordered]@{
        IncompatibleBinding = $mismatch
        MissingNotification = $warning
        PromotedNotification = $replay
        Before = (Get-Content -LiteralPath (Join-Path $run 'runtime-stale.log') -Raw).Trim()
        After = (Get-Content -LiteralPath (Join-Path $run 'runtime-notified.log') -Raw).Trim()
    }
}

function Assert-TrackedMarkupFile([string]$Configuration) {
    $obj = Join-Path (Get-Location).ProviderPath "obj/$Configuration/$targetFramework"
    $metadata = Join-Path $obj "$projectName.TypedXaml.Markup.g.cs"
    $cleanList = Join-Path $obj "$projectName.csproj.FileListAbsolute.txt"
    if (!(Test-Path -LiteralPath $metadata -PathType Leaf) -or
        !(@(Get-Content -LiteralPath $cleanList | ForEach-Object { [IO.Path]::GetFullPath($_) }) -contains [IO.Path]::GetFullPath($metadata))) {
        throw "The $Configuration temporary markup input was not generated and tracked for Clean."
    }
}

function Test-TemporaryMarkupSigning([string[]]$Build) {
    # A fresh configuration has no successful build's Clean list to mask a
    # temporary compiler failure. The response file hides signing from MSBuild.
    $keyFile = Join-Path $run 'sample.snk'
    $response = Join-Path $run 'sign.rsp'
    [IO.File]::WriteAllText($response, '/keyfile:"' + $keyFile + '"')
    $signed = $Build + @('-c', 'Release', "-p:CompilerResponseFile=$response")
    Invoke-QuickstartDotNet 'missing-key' $signed -ExpectFailure
    if (!(Select-String -LiteralPath (Join-Path $run 'missing-key.log') -Pattern 'error CS7027:.*_wpftmp\.csproj' -Quiet)) {
        throw 'Expected the temporary compiler to report the missing signing key.'
    }
    Assert-TrackedMarkupFile 'Release'

    $csp = [Security.Cryptography.CspParameters]::new()
    $csp.Flags = [Security.Cryptography.CspProviderFlags]::CreateEphemeralKey
    $key = [Security.Cryptography.RSACryptoServiceProvider]::new(2048, $csp)
    try { [IO.File]::WriteAllBytes($keyFile, $key.ExportCspBlob($true)) } finally { $key.Dispose() }
    Invoke-QuickstartDotNet 'key-repaired' $signed
    $assembly = Join-Path (Get-Location).ProviderPath "bin/Release/$targetFramework/$projectName.dll"
    if ([Reflection.AssemblyName]::GetAssemblyName($assembly).GetPublicKeyToken().Length -ne 8) {
        throw 'The application did not honor response-file signing after fixing the key.'
    }
}

function Test-GenericPickers {
    $fixture = Join-Path $quickstartProbe 'Toolkit'
    foreach ($file in 'PickerView.xaml', 'PickerView.xaml.cs', 'RepeatPickerView.xaml') {
        Copy-Item -LiteralPath (Join-Path $fixture $file) -Destination (Get-Location).ProviderPath
    }
    $picker = Join-Path (Get-Location).ProviderPath 'PickerView.xaml'
    $markup = [IO.File]::ReadAllText($picker)
    $build = @('build', '--no-restore', '--disable-build-servers', '-tl:off', '-p:UseSharedCompilation=false')
    # A reference-only WPF pass must keep local internal members and accept
    # embedded sources. The application must still be a normal executable.
    Invoke-QuickstartDotNet 'generic-pickers' ($build + '-p:EmbedAllSources=true')
    Invoke-QuickstartDotNet 'runtime-pickers' @($probeDll, $appAssembly, 'PickerView', 'initial')
    $store = Join-Path (Get-Location).ProviderPath "obj/Debug/$targetFramework/wxsg"
    Assert-TrackedMarkupFile 'Debug'
    $signature = (Read-WxsgPublication $store).InputSignature
    $assembly = (Get-FileHash -LiteralPath $appAssembly).Hash

    # A bad edit to one page must leave both pages' shared control usable.
    [IO.File]::WriteAllText($picker, $markup.Replace('{Bind Supplier}', '{tx:Bind Customer}'))
    Invoke-QuickstartDotNet 'generic-selection' $build -ExpectFailure
    $selection = Read-BindingDiagnostic 'generic-selection' $picker '{tx:Bind Customer}' 'error TX0248:(?=.*\bSupplier\b)(?=.*\bCustomer\b)'
    [IO.File]::WriteAllText($picker, $markup.Replace('{Bind Suppliers}', '{tx:Bind Customers}'))
    Invoke-QuickstartDotNet 'generic-options' $build -ExpectFailure
    $options = Read-BindingDiagnostic 'generic-options' $picker '{tx:Bind Customers}' 'error TX0249:(?=.*\bSupplier\b)(?=.*\bCustomer\b)'
    [IO.File]::WriteAllText($picker, $markup.Replace('{Bind Name}', '{Bind Nmae}'))
    Invoke-QuickstartDotNet 'generic-template' $build -ExpectFailure
    $template = Read-BindingDiagnostic 'generic-template' $picker '{Bind Nmae}' 'error TX0215:.*\bNmae\b' -LineOnly
    if ((Read-WxsgPublication $store).InputSignature -cne $signature -or
        (Get-FileHash -LiteralPath $appAssembly).Hash -cne $assembly) {
        throw 'A failed generic picker build replaced the last valid compilation.'
    }
    Invoke-QuickstartDotNet 'runtime-pickers-retained' @($probeDll, $appAssembly, 'PickerView', 'initial')
    [IO.File]::WriteAllText($picker, $markup.Replace('Tag="Initial"', 'Tag="Repaired"'))
    Invoke-QuickstartDotNet 'generic-repaired' ($build + '-p:TypedXamlMarkupReferenceAssembly=false')
    Invoke-QuickstartDotNet 'runtime-pickers-repaired' @($probeDll, $appAssembly, 'PickerView', 'repaired')
    Test-TemporaryMarkupSigning $build
    [ordered]@{
        IncompatibleSelection = $selection
        IncompatibleOptions = $options
        ItemTemplateTypo = $template
        RetainedPreviousBuild = $true
        RecoveredResponseFileSigning = $true
        Runtime = (Get-Content -LiteralPath (Join-Path $run 'runtime-pickers-repaired.log') -Raw).Trim()
    }
}

Push-Location $run
try {
    foreach ($name in $settings.Keys) { [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process') }
    Invoke-QuickstartDotNet 'sdk' @('--version')
    $actualSdk = (Get-Content -LiteralPath (Join-Path $run 'sdk.log') -Raw).Trim()
    if ($actualSdk -cne $sdkVersion) { throw "Expected SDK $sdkVersion, found $actualSdk." }

    Invoke-QuickstartDotNet 'new' @('new', 'wpf', '-n', $projectName)
    Push-Location $projectName
    try {
        $project = (Resolve-Path -LiteralPath "$projectName.csproj").ProviderPath
        $template = Get-Content -LiteralPath $project -Raw
        Invoke-QuickstartDotNet 'add-package' @('add', 'package', $packageId, '--version', $version, '--no-restore')
        [xml]$withPackage = Get-Content -LiteralPath $project -Raw
        $references = @($withPackage.SelectNodes('/Project/ItemGroup/PackageReference'))
        if ($references.Count -ne 1 -or $references[0].GetAttribute('Include') -cne $packageId -or
            $references[0].GetAttribute('Version') -cne $version) {
            throw 'The quickstart must add only the verified package reference.'
        }
        $group = $references[0].ParentNode
        [void]$group.RemoveChild($references[0])
        if (!$group.HasChildNodes) { [void]$group.ParentNode.RemoveChild($group) }
        if ($withPackage.OuterXml -cne ([xml]$template).OuterXml) {
            throw 'The quickstart changed the stock WPF project outside the package reference.'
        }

        if ($withPackage.Project.PropertyGroup.TargetFramework -cne $targetFramework) {
            throw "The stock WPF template did not target $targetFramework."
        }
        if ($Toolkit) {
            Invoke-QuickstartDotNet 'add-toolkit' @('add', 'package', 'CommunityToolkit.Mvvm', '--version', $toolkitVersion, '--no-restore')
            $toolkitConfig = Join-Path $run 'Toolkit.NuGet.Config'
            Write-WpfConsumerConfig $toolkitConfig $feed $packageId @('CommunityToolkit.Mvvm')
            Invoke-QuickstartDotNet 'restore-toolkit' @('restore', '--configfile', $toolkitConfig)
        } else {
            Invoke-QuickstartDotNet 'restore' @('restore', '--source', $feed)
        }
        $package = $packageId.ToLowerInvariant()
        $cached = Join-Path $packages "$package/$version/$package.$version.nupkg"
        if ((Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -cne $verified.PackageSHA256) {
            throw 'The quickstart restored different package bytes.'
        }

        $view = Join-Path (Get-Location).ProviderPath 'MainWindow.xaml'
        [IO.File]::WriteAllText($view, $xaml)
        [IO.File]::WriteAllText((Join-Path (Get-Location).ProviderPath 'MainWindow.xaml.cs'), $code)
        Invoke-QuickstartDotNet 'build' @('build', '--no-restore', '--disable-build-servers', '-p:UseSharedCompilation=false')
        $prefix = "Typed XAML ($targetFramework)"
        if (Select-String -LiteralPath (Join-Path $run 'build.log') -SimpleMatch "$prefix prepared", "$prefix generated C#" -Quiet) {
            throw 'The default quickstart build printed opt-in generated file paths.'
        }
        Invoke-QuickstartDotNet 'inspect' @('build', '--no-restore', '--disable-build-servers', '-p:UseSharedCompilation=false', '-p:TypedXamlEmitGeneratedFiles=true')
        $publication = Read-WxsgPublication (Join-Path (Get-Location).ProviderPath "obj/Debug/$targetFramework/wxsg")
        $expectedPaths = @(
            foreach ($page in $publication.Document.SelectNodes('/NativeOutputs/Page')) {
                "$prefix prepared $($page.GetAttribute('OriginalPath')) -> $($page.GetAttribute('Path'))"
            }
            foreach ($source in $publication.Document.SelectNodes('/NativeOutputs/Source')) {
                "$prefix generated C# -> $($source.GetAttribute('Path'))"
            }
        )
        $reportedPaths = @(Get-Content -LiteralPath (Join-Path $run 'inspect.log') | ForEach-Object Trim |
            Where-Object { $_.StartsWith("$prefix prepared ") -or $_.StartsWith("$prefix generated C# ") })
        if ($expectedPaths.Count -lt 2 -or !$reportedPaths.Count -or
            (Compare-Object $expectedPaths $reportedPaths -CaseSensitive)) {
            throw 'Opt-in build output must identify every authored page, prepared XAML file and generated source in the active publication.'
        }
        $bin = Join-Path (Get-Location).ProviderPath "bin/Debug/$targetFramework"
        $dlls = @(Get-ChildItem -LiteralPath $bin -Filter '*.dll' -Recurse -File)
        $appAssembly = Join-Path $bin "$projectName.dll"
        $expectedDlls = @("$projectName.dll")
        if ($Toolkit) { $expectedDlls += 'CommunityToolkit.Mvvm.dll' }
        if (Compare-Object $expectedDlls $dlls.Name) {
            throw "Unexpected runtime DLLs in $projectName. Found $($dlls.Name -join ', ')."
        }

        Invoke-QuickstartDotNet 'build-probe' @('build', $probeProject, '--disable-build-servers', '-p:UseSharedCompilation=false')
        $probeDll = Join-Path $probe "bin/Debug/$targetFramework/NativeQuickstartSmoke.dll"
        Invoke-QuickstartDotNet 'runtime' @($probeDll, $appAssembly)
        $runtime = (Get-Content -LiteralPath (Join-Path $run 'runtime.log') -Raw).Trim()
        if ($runtime -cne 'Detached typed edit, writeback, and conditional label passed.') {
            throw 'The detached quickstart runtime did not report a successful binding check.'
        }

        $binding = "tx:Bind $member"
        $location = @(Select-String -LiteralPath $view -SimpleMatch $binding)
        if ($location.Count -ne 1 -or [regex]::Matches($xaml, [regex]::Escape($binding)).Count -ne 1) {
            throw "Expected one documented $member binding for the typo check."
        }
        try {
            [IO.File]::WriteAllText($view, $xaml.Replace($binding, "tx:Bind $typo"))
            Invoke-QuickstartDotNet 'typo' @('build', '--no-restore', '--disable-build-servers', '-p:UseSharedCompilation=false') -ExpectFailure
        } finally {
            [IO.File]::WriteAllText($view, $xaml)
        }

        $errors = @(Get-Content -LiteralPath (Join-Path $run 'typo.log') |
            Where-Object { $_ -match '\berror (?:[A-Z]+\d+:|:)' } | ForEach-Object Trim | Sort-Object -Unique)
        $expected = [regex]::Escape($view) + "\($($location[0].LineNumber),[1-9]\d*\): error TX0215:.*\b$typo\b"
        if ($errors.Count -ne 1 -or $errors[0] -notmatch $expected) {
            $errors | Write-Host
            throw 'The misspelled binding did not report TX0215 at the authored XAML line.'
        }
        Invoke-QuickstartDotNet 'repair' @('build', '--no-restore', '--disable-build-servers', '-p:UseSharedCompilation=false')
        Invoke-QuickstartDotNet 'runtime-repaired' @($probeDll, $appAssembly)
        $checkout = if ($Toolkit) { Test-CheckoutView }
        $toolkitBindings = if ($Toolkit -and [version]($version.Split('-')[0]) -ge [version]'3.10.0') {
            Test-ToolkitBindings
        }
        $genericPickers = if ($toolkitBindings) { Test-GenericPickers }
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -cne $verified.PackageSHA256) {
            throw 'The verified package archive changed during the quickstart smoke.'
        }
    } finally {
        Pop-Location
    }

    [pscustomobject]@{
        Passed = $true
        PackageId = $packageId
        PackageVersion = $version
        PackageSHA256 = $verified.PackageSHA256
        SdkVersion = $actualSdk
        PackageReadme = $readmePath
        DeveloperGuideSnippetsMatch = $true
        ProjectOnlyAddsPackageReference = $true
        TargetFramework = $targetFramework
        Project = $projectName
        RepairWithoutClean = $true
        InspectedOutputPaths = $reportedPaths.Count
        AddedRuntimeDlls = 0
        Runtime = $runtime
        TypoDiagnostic = $errors[0]
        Checkout = $checkout
        ToolkitBindings = $toolkitBindings
        GenericPickers = $genericPickers
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'result.json')
    Get-Content -LiteralPath (Join-Path $run 'result.json')
} finally {
    Pop-Location
    foreach ($name in $settings.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
}

# The documented typo must fail to build. Return success after verification and cleanup.
exit 0
