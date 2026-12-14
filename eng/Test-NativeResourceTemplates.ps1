#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [switch]$IncludeExpressions,
    [switch]$IncludeVisibility,
    [switch]$IncludeFormatting,
    [switch]$IncludeOneTime,
    [switch]$IncludeStyles,
    [switch]$IncludeStyleContexts,
    [switch]$IncludeStyleBindings,
    [switch]$IncludeSharedTemplates
)
$ErrorActionPreference = 'Stop'
if ($IncludeVisibility) { $IncludeExpressions = $true }
if (-not $IsWindows) { throw 'Native WPF verification requires Windows.' }
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')
foreach ($path in @($VerificationRoot,$OutputRoot)) {
    if (-not [IO.Path]::IsPathFullyQualified($path)) { throw 'Both roots must be absolute paths.' }
}
$VerificationRoot = (Resolve-Path -LiteralPath $VerificationRoot).Path
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
if (Test-Path -LiteralPath $OutputRoot) { throw 'Use a fresh OutputRoot.' }
if ($OutputRoot.StartsWith($VerificationRoot.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar,
        [StringComparison]::OrdinalIgnoreCase)) { throw 'OutputRoot must be separate from VerificationRoot.' }
$verified = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if ($verified.Passed -ne $true -or $verified.SmokeResult -cne 'Native package smoke: 12 checks passed.') {
    throw 'VerificationRoot must be a successful Test-Native run.'
}
$version = [string]$verified.PackageVersion
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
$packageId = Get-WxsgVerifiedPackageId $verified
if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid verified package version.' }
$archive = [IO.Path]::GetFullPath([string]$verified.PackagePath)
$packages = [IO.Path]::GetFullPath([string]$verified.IsolatedPackages)
$feed = Join-Path $VerificationRoot 'feed'
$config = Join-Path $VerificationRoot 'Consumer.NuGet.Config'
foreach ($path in @($archive,$packages,$feed,$config)) {
    if (-not $path.StartsWith($VerificationRoot.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar,
            [StringComparison]::OrdinalIgnoreCase) -or -not (Test-Path -LiteralPath $path)) {
        throw 'Archive, package cache and feed must belong to VerificationRoot.'
    }
}
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
$cached = Join-Path $packages "$packageId/$($version.ToLowerInvariant())/$packageId.$($version.ToLowerInvariant()).nupkg"
if ($hash -cne $verified.PackageSHA256 -or -not (Test-Path -LiteralPath $cached) -or
    (Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -cne $hash) { throw 'Exact verified package archive required.' }
$fixture = Join-Path $repo 'tests/NativeResourceTemplateSmoke'
$sharedInputs = @(if ($IncludeSharedTemplates) { Get-ChildItem -LiteralPath (Join-Path $repo 'tests/NativeSharedTemplateSmoke') -File | ForEach-Object FullName })
$protected = @(@($archive,$cached,$config) + $sharedInputs + @(Get-ChildItem -LiteralPath $fixture -File -Recurse | ForEach-Object FullName) |
    Sort-Object -Unique | ForEach-Object { [pscustomobject]@{ Path=$_; SHA256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash } })
New-Item -ItemType Directory -Path $OutputRoot | Out-Null
$names = @('TEMP','TMP','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH','NUGET_SCRATCH',
    'DOTNET_CLI_HOME','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','DOTNET_GENERATE_ASPNET_CERTIFICATE','DOTNET_CLI_TELEMETRY_OPTOUT')
$previous = @{}
foreach ($name in $names) { $previous[$name] = [Environment]::GetEnvironmentVariable($name,'Process') }
function Run-DotNet([string]$Step,[string[]]$Arguments) {
    $log = Join-Path $OutputRoot ($Step + '.log')
    & dotnet @Arguments *> $log
    if ($LASTEXITCODE -ne 0) { Get-Content -LiteralPath $log -Tail 25; throw "$Step failed. See $log" }
}
function Test-SharedTemplateEdits {
    $source = Join-Path $OutputRoot 'shared'
    New-Item -ItemType Directory -Path $source | Out-Null
    Copy-Item -LiteralPath $sharedInputs -Destination $source
    $project = Join-Path $source 'NativeSharedTemplateSmoke.csproj'
    $rows = Join-Path $source 'Rows.xaml'
    $model = Join-Path $source 'Model.cs'
    $other = Join-Path $source 'Other.xaml'
    $dictionary = [IO.File]::ReadAllText($rows)
    $types = [IO.File]::ReadAllText($model)
    $buildRoot = Join-Path $OutputRoot 'shared-incremental'

    function Build-Shared([string]$Name, [switch]$Clean, [switch]$Invalid) {
        $output = if ($Clean) { Join-Path $OutputRoot $Name } else { $buildRoot }
        $log = Join-Path $OutputRoot "$Name.log"
        $argsBuild = @('build', $project, '-c', 'Release', '--artifacts-path', $output, '-v:q',
            "-p:WxsgPackageVersion=$version", "-p:WxsgPackageId=$packageId",
            "-p:RestoreConfigFile=$config", "-p:RestoreSources=$feed", '-p:NuGetAudit=false')
        if (!$Clean -and $Name -ne 'shared-initial') { $argsBuild += '--no-restore' }
        & dotnet @argsBuild *> $log
        if (($LASTEXITCODE -ne 0) -ne $Invalid.IsPresent) {
            Get-Content -LiteralPath $log -Tail 20 | Write-Host
            throw "Unexpected shared template build outcome. See $log"
        }
        if ($Invalid) { return [IO.File]::ReadAllText($log) }

        $publication = Read-WxsgPublication (Join-Path $output 'obj/NativeSharedTemplateSmoke/release/wxsg')
        if ($publication.Document.SelectNodes('/NativeOutputs/Page').Count -ne 4) { throw "Missing page in $Name" }
        $files = foreach ($file in $publication.Document.SelectNodes('/NativeOutputs/Page | /NativeOutputs/Source')) {
            $path = $file.GetAttribute('Path')
            [IO.Path]::GetFileName($path) + '=' + (Get-FileHash -LiteralPath $path).Hash
        }
        return ($files | Sort-Object) -join "`n"
    }

    function Assert-TemplateError([string]$Log, [string]$File, [string]$Attribute, [string]$Pattern) {
        $match = Select-String -LiteralPath (Join-Path $source $File) -SimpleMatch "$Attribute=" | Select-Object -First 1
        $column = $match.Line.IndexOf("$Attribute=", [StringComparison]::Ordinal) + 1
        $location = [regex]::Escape("$File($($match.LineNumber),$column")
        if ($Log -notmatch "$location(?:,\d+,\d+)?\):\s+error $Pattern") {
            throw "Expected $Pattern at $File($($match.LineNumber),$column). $Log"
        }
    }

    $initial = Build-Shared 'shared-initial'
    # Keep both length and timestamp unchanged. Only the dictionary's content has changed.
    $stamp = [IO.File]::GetLastWriteTimeUtc($rows)
    [IO.File]::WriteAllText($rows, $dictionary.Replace('row:Loan', 'row:Part'))
    [IO.File]::SetLastWriteTimeUtc($rows, $stamp)
    foreach ($log in @((Build-Shared 'shared-mismatch' -Invalid), (Build-Shared 'shared-mismatch-clean' -Invalid -Clean))) {
        Assert-TemplateError $log 'ListView.xaml' 'ItemTemplate' 'TX0234:.*requires.*Part.*Loan'
        Assert-TemplateError $log 'Details.xaml' 'ContentTemplate' 'TX0234:.*requires.*Part.*Loan'
    }

    [IO.File]::WriteAllText($rows, $dictionary.Replace('Bind Name', 'Bind Missing'))
    $log = Build-Shared 'shared-bad-member' -Invalid
    Assert-TemplateError $log 'Rows.xaml' 'Text' 'TX0215:.*Missing'

    [IO.File]::WriteAllText($rows, $dictionary)
    [IO.File]::SetLastWriteTimeUtc($rows, $stamp)
    [IO.File]::WriteAllText($model, $types.Replace('Loan Selection => Rows[0]', 'Part Selection => new("Pump", "P1")'))
    $log = Build-Shared 'shared-model' -Invalid
    Assert-TemplateError $log 'Details.xaml' 'ContentTemplate' 'TX0234:.*requires.*Loan.*Part'
    if ($log -match 'ListView\.xaml\(.*TX0234') { throw 'A valid list was rejected after only the selection type changed.' }

    [IO.File]::WriteAllText($model, $types)
    [IO.File]::WriteAllText($rows, $dictionary.Replace('Bind Name', 'Bind Code'))
    $repaired = Build-Shared 'shared-repaired'
    if ($initial -ceq $repaired) { throw 'The new template binding was not compiled.' }
    [IO.File]::WriteAllText($other, [IO.File]::ReadAllText($other).Replace('Tag="initial"', 'Tag="edited"'))
    $incremental = Build-Shared 'shared-unrelated'
    if ($incremental -ceq $repaired -or $incremental -cne (Build-Shared 'shared-clean' -Clean)) {
        throw 'Editing an unrelated view did not yield the same Native pages and C# as a clean build.'
    }
}
Push-Location $repo
try {
    $env:TEMP = Join-Path $OutputRoot 'tmp'; $env:TMP = $env:TEMP
    $env:NUGET_PACKAGES = $packages
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $OutputRoot 'http-cache'
    $env:NUGET_PLUGINS_CACHE_PATH = Join-Path $OutputRoot 'plugin-cache'
    $env:NUGET_SCRATCH = Join-Path $OutputRoot 'scratch'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:DOTNET_CLI_HOME = Join-Path $OutputRoot 'cli-home'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    New-Item -ItemType Directory -Path $env:TEMP,$env:DOTNET_CLI_HOME | Out-Null
    $artifacts = Join-Path $OutputRoot 'artifacts'
    $expressionFlag = if ($IncludeExpressions) { 'true' } else { 'false' }
    $visibilityFlag = if ($IncludeVisibility) { 'true' } else { 'false' }
    $formattingFlag = if ($IncludeFormatting) { 'true' } else { 'false' }
    $oneTimeFlag = if ($IncludeOneTime) { 'true' } else { 'false' }
    $stylesFlag = if ($IncludeStyles) { 'true' } else { 'false' }
    $styleContextsFlag = if ($IncludeStyleContexts) { 'true' } else { 'false' }
    $styleBindingsFlag = if ($IncludeStyleBindings) { 'true' } else { 'false' }
    Run-DotNet 'build' @('build',(Join-Path $fixture 'NativeResourceTemplateSmoke.csproj'),'-c','Release','-f','net10.0-windows',
        '--artifacts-path',$artifacts,"-p:WxsgPackageVersion=$version","-p:WxsgPackageId=$packageId","-p:TestClasslessExpressions=$expressionFlag","-p:TestClasslessVisibility=$visibilityFlag","-p:TestClasslessFormatting=$formattingFlag","-p:TestClasslessOneTime=$oneTimeFlag","-p:TestClasslessStyles=$stylesFlag","-p:TestClasslessStyleContexts=$styleContextsFlag","-p:TestClasslessStyleBindings=$styleBindingsFlag","-p:RestorePackagesPath=$packages",
        "-p:RestoreConfigFile=$config","-p:RestoreSources=$feed",'-p:RestoreFallbackFolders=',
        '-p:RestoreAdditionalProjectFallbackFolders=','-p:RestoreAdditionalProjectSources=','-p:NuGetAudit=false','--verbosity','quiet')
    $runtimeArguments = @((Join-Path $artifacts 'bin/NativeResourceTemplateSmoke/release/NativeResourceTemplateSmoke.dll'))
    if ($IncludeExpressions) { $runtimeArguments += '--expressions' }
    if ($IncludeVisibility) { $runtimeArguments += '--visibility' }
    if ($IncludeFormatting) { $runtimeArguments += '--formatting' }
    if ($IncludeOneTime) { $runtimeArguments += '--one-time' }
    if ($IncludeStyles) { $runtimeArguments += '--styles' }
    if ($IncludeStyleContexts) { $runtimeArguments += '--style-contexts' }
    if ($IncludeStyleBindings) { $runtimeArguments += '--style-bindings' }
    Run-DotNet 'runtime' $runtimeArguments
    $runtime = (Get-Content -LiteralPath (Join-Path $OutputRoot 'runtime.log') -Raw).Trim()
    $expectedChecks = 17 + $(if ($IncludeExpressions) { 12 } else { 0 }) + $(if ($IncludeVisibility) { 13 } else { 0 }) + $(if ($IncludeFormatting) { 7 } else { 0 }) + $(if ($IncludeOneTime) { 7 } else { 0 }) + $(if ($IncludeStyles) { 10 } else { 0 }) + $(if ($IncludeStyleContexts) { 6 } else { 0 }) + $(if ($IncludeStyleBindings) { 8 } else { 0 })
    $expectedPages = 2 + $(if ($IncludeExpressions) { 1 } else { 0 }) + $(if ($IncludeVisibility) { 1 } else { 0 }) + $(if ($IncludeFormatting) { 1 } else { 0 }) + $(if ($IncludeOneTime) { 1 } else { 0 }) + $(if ($IncludeStyles) { 1 } else { 0 }) + $(if ($IncludeStyleContexts) { 1 } else { 0 }) + $(if ($IncludeStyleBindings) { 1 } else { 0 })
    if ($runtime -cne "Native resource template smoke: $expectedChecks checks passed.") { throw 'Unexpected runtime check count.' }
    $publication = Read-WxsgPublication (Join-Path $artifacts 'obj/NativeResourceTemplateSmoke/release/wxsg')
    $pages = @($publication.Document.SelectNodes('/NativeOutputs/Page'))
    $sources = @($publication.Document.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]"))
    if ($pages.Count -ne $expectedPages -or $sources.Count -ne $expectedPages -or
        @($sources | ForEach-Object { $_.GetAttribute('Path') } | Sort-Object -Unique).Count -ne $expectedPages) {
        throw 'Unexpected classless dictionary or distinct factory count.'
    }
    foreach ($page in $pages) {
        if ($page.GetAttribute('NamespaceOnly') -cne 'true') { throw 'Dictionary must retain its classless route.' }
        [xml]$prepared = Get-Content -LiteralPath $page.GetAttribute('Path') -Raw
        if ($prepared.DocumentElement.NamespaceURI -cne 'http://schemas.microsoft.com/winfx/2006/xaml/presentation' -or
            $prepared.DocumentElement.LocalName -cne 'ResourceDictionary' -or
            $prepared.DocumentElement.HasAttribute('Class','http://schemas.microsoft.com/winfx/2006/xaml')) {
            throw 'Prepared dictionary gained a class or changed its root.'
        }
    }
    if ($IncludeSharedTemplates) { Test-SharedTemplateEdits }
    $changed = @($protected | Where-Object { (Get-FileHash -LiteralPath $_.Path -Algorithm SHA256).Hash -cne $_.SHA256 })
    if ($changed.Count) { throw 'A package/config/fixture input changed.' }
    [pscustomobject]@{ Passed=$true; PackageVersion=$version; PackageSHA256=$hash; RuntimeChecks=$expectedChecks; IncludesExpressions=$IncludeExpressions.IsPresent; IncludesVisibility=$IncludeVisibility.IsPresent; IncludesFormatting=$IncludeFormatting.IsPresent; IncludesOneTime=$IncludeOneTime.IsPresent; IncludesStyles=$IncludeStyles.IsPresent; IncludesStyleContexts=$IncludeStyleContexts.IsPresent; IncludesStyleBindings=$IncludeStyleBindings.IsPresent
        IncludesSharedTemplates=$IncludeSharedTemplates.IsPresent; ClasslessPages=$expectedPages; Factories=$expectedPages; InputFilesUnchanged=$protected.Count; AppBuilt=$false; PresentedUi=$false; Published=$false
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    Get-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
} finally {
    Pop-Location
    foreach ($name in $names) {
        $restoreValue = $previous[$name]
        if ($null -eq $restoreValue) { $restoreValue = [NullString]::Value }
        [Environment]::SetEnvironmentVariable($name,$restoreValue,'Process')
    }
}
