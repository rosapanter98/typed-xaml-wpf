#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    [ValidateSet('valid','valid-linked','valid-codepage','classed-setter','classless-setter','linked-setter','builtin-attribute','ordinary-attribute','mixed-property-text','classless-event','unknown-type','unknown-type-classed','unknown-type-authored-prefix','expression-member')]
    [string[]]$CaseFilter = @()
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Native WPF verification requires Windows.' }
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')
foreach ($path in @($VerificationRoot, $OutputRoot)) {
    if (-not [IO.Path]::IsPathFullyQualified($path)) { throw 'Both roots must be absolute paths.' }
}
$VerificationRoot = (Resolve-Path -LiteralPath $VerificationRoot).Path
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot).TrimEnd('\','/')
if (Test-Path -LiteralPath $OutputRoot) { throw 'Use a fresh OutputRoot; previous outputs are never overwritten.' }
if ($OutputRoot.StartsWith($VerificationRoot.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'OutputRoot must be separate from the verified run.'
}
$fixture = Join-Path $repo 'tests/NativeDiagnosticSmoke'
$names = @('NativeDiagnosticSmoke.csproj','View.xaml','View.xaml.cs','Flags.cs','Styles.xaml','Builtin.xaml','Ordinary.xaml')
$verified = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw -Encoding utf8 | ConvertFrom-Json
if ($verified.Passed -ne $true -or $verified.Published -ne $false -or $verified.SmokeResult -ne 'Native package smoke: 12 checks passed.') {
    throw 'VerificationRoot must contain a successful eng/Test-Native.ps1 result.'
}
$version = [string]$verified.PackageVersion
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
$packageId = Get-WxsgVerifiedPackageId $verified
if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid verified package version.' }
$archive = [IO.Path]::GetFullPath([string]$verified.PackagePath)
$packages = [IO.Path]::GetFullPath([string]$verified.IsolatedPackages)
$config = Join-Path $VerificationRoot 'Consumer.NuGet.Config'
$feed = Join-Path $VerificationRoot 'feed'
foreach ($path in @($archive, $packages, $config, $feed)) {
    if (-not $path.StartsWith($VerificationRoot.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
        -not (Test-Path -LiteralPath $path)) { throw 'Verified package, cache and config must belong to VerificationRoot.' }
}
$packageHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
if ($packageHash -cne [string]$verified.PackageSHA256) { throw 'The verified package archive hash changed.' }
$cachedArchive = Join-Path $packages "$packageId/$($version.ToLowerInvariant())/$packageId.$($version.ToLowerInvariant()).nupkg"
if (-not (Test-Path -LiteralPath $cachedArchive) -or
    (Get-FileHash -LiteralPath $cachedArchive -Algorithm SHA256).Hash -cne $packageHash) {
    throw 'The verified cache must already contain the exact package; no download fallback is allowed.'
}
New-Item -ItemType Directory -Path $OutputRoot | Out-Null
$result = [ordered]@{ Passed = $false; VerificationRoot = $VerificationRoot; PackageVersion = $version; PackageSHA256 = $packageHash
    Cases = @(); Failure = $null; ApplicationBuilt = $false; FixtureBamlCompiled = $false; RuntimePerformed = $false; Published = $false
    Scope = 'Real SDK WPF fixture builds verify structured Native diagnostic ranges and stock Pass1/Pass2 metadata, including embedded prepared coordinates in Message.' }

function Read-Xml([string]$Path) {
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $reader = [Xml.XmlReader]::Create($Path, $settings)
    try { $document = [Xml.XmlDocument]::new(); $document.XmlResolver = $null; $document.Load($reader); return ,$document }
    finally { $reader.Dispose() }
}
function Snapshot-Files([string[]]$Paths, [string]$RelativeTo) {
    @($Paths | Sort-Object -Unique | ForEach-Object {
        $item = Get-Item -LiteralPath $_
        [pscustomobject]@{ Path = [IO.Path]::GetRelativePath($RelativeTo, $item.FullName)
            SHA256 = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
            Length = $item.Length; UtcTicks = $item.LastWriteTimeUtc.Ticks }
    })
}
function Assert-Same($Before, $After, [string]$Message) {
    if (($Before | ConvertTo-Json -Depth 8 -Compress) -cne ($After | ConvertTo-Json -Depth 8 -Compress)) { throw $Message }
}
function Save-Receipt { $result | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json') -Encoding utf8 }
function Invoke-DotNet([string]$Name,[string[]]$Arguments) {
    Write-Host $Name; $log = Join-Path $OutputRoot ($Name + '.log')
    & dotnet @Arguments *> $log
    [pscustomobject]@{ ExitCode = $LASTEXITCODE; Log = $log; Arguments = $Arguments }
}
function Attribute-Location([string]$Path,[string]$Name,[string]$Value) {
    $text = [IO.File]::ReadAllText($Path,[Text.Encoding]::UTF8)
    $matches = [regex]::Matches($text,'\b' + [regex]::Escape($Name) + '\s*=\s*"' + [regex]::Escape($Value) + '"')
    if ($matches.Count -ne 1) { throw 'Expected one independently located diagnostic attribute.' }
    $index = $matches[0].Index; $before = $text.Substring(0,$index)
    [pscustomobject]@{ File = [IO.Path]::GetFullPath($Path); Line = [regex]::Matches($before,"`n").Count + 1
        Column = $index - $before.LastIndexOf("`n"); Attribute = $Name; Value = $Value }
}
function Token-Location([string]$Path,[string]$Token,[switch]$Element) {
    $text = [IO.File]::ReadAllText($Path,[Text.Encoding]::UTF8)
    $pattern = if ($Element) { '<(?:(?<prefix>[A-Za-z_][A-Za-z0-9_.-]*):)?' + [regex]::Escape($Token) + '(?=[\s/>])' } else { [regex]::Escape($Token) }
    $matches = [regex]::Matches($text,$pattern)
    if ($matches.Count -ne 1) { throw 'Expected one independently located diagnostic text/QName token.' }
    $index = $matches[0].Index + $(if ($Element) { 1 } else { 0 }); $before = $text.Substring(0,$index)
    [pscustomobject]@{ File = [IO.Path]::GetFullPath($Path); Line = [regex]::Matches($before,"`n").Count + 1
        Column = $index - $before.LastIndexOf("`n"); Token = $Token
        Prefix = $(if ($Element) { $matches[0].Groups['prefix'].Value } else { '' })
        LocalNameColumn = $index - $before.LastIndexOf("`n") + $(if ($Element -and $matches[0].Groups['prefix'].Success) { $matches[0].Groups['prefix'].Length + 1 } else { 0 }) }
}
function Prepared-Pages([string]$Artifacts) {
    $roots = @(Get-ChildItem -LiteralPath (Join-Path $Artifacts 'obj/NativeDiagnosticSmoke') -Filter wxsg -Recurse -Directory |
        Where-Object { $_.Parent.Parent.Name -eq 'NativeDiagnosticSmoke' })
    if ($roots.Count -ne 1) { throw 'Expected one current Native diagnostic publication.' }
    $pub = Read-WxsgPublication $roots[0].FullName
    @($pub.Document.SelectNodes('/NativeOutputs/Page') | ForEach-Object {
        $path = $_.GetAttribute('Path')
        [pscustomobject]@{ OriginalPath = $_.GetAttribute('OriginalPath'); TargetPath = $_.GetAttribute('TargetPath')
            PhysicalTargetPath = $_.GetAttribute('PhysicalTargetPath'); SourceItemGroup = $_.GetAttribute('SourceItemGroup'); NamespaceOnly = $_.GetAttribute('NamespaceOnly')
            SHA256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash; Length = (Get-Item -LiteralPath $path).Length }
    } | Sort-Object TargetPath)
}
function Baml-Entries([string]$Artifacts) {
    $paths = @(Get-ChildItem -LiteralPath (Join-Path $Artifacts 'obj/NativeDiagnosticSmoke') -Filter NativeDiagnosticSmoke.g.resources -Recurse -File)
    if ($paths.Count -ne 1) { throw 'Expected actual compiled WPF resources.' }
    $reader = [Resources.ResourceReader]::new($paths[0].FullName); $entries = @()
    try {
        foreach ($entry in $reader) {
            if ($entry.Key -isnot [string] -or -not $entry.Key.EndsWith('.baml',[StringComparison]::OrdinalIgnoreCase)) { continue }
            if ($entry.Value -isnot [IO.Stream] -or $entry.Value.Length -eq 0) { throw 'A compiled BAML resource is missing or empty.' }
            $algorithm = [Security.Cryptography.SHA256]::Create()
            try { $hash = [BitConverter]::ToString($algorithm.ComputeHash($entry.Value)).Replace('-','') } finally { $algorithm.Dispose() }
            $entries += [pscustomobject]@{ Key = $entry.Key.Replace('\','/').ToLowerInvariant(); SHA256 = $hash; Length = $entry.Value.Length }
        }
    } finally { $reader.Dispose() }
    return @($entries | Sort-Object Key)
}
function Run-Route($Case,[bool]$Map,[string]$CaseRoot,[string]$Project,[string]$LinkedFile,[string]$HeldAuthoredXaml) {
    $name = $Case.Name + $(if ($Map) { '-mapped' } else { '-stock' }); $json = Join-Path $CaseRoot ($name + '.json')
    $artifacts = Join-Path $CaseRoot 'artifacts'
    $arguments = @('build',$Project,'-c','Release','-f','net10.0-windows','--artifacts-path',$artifacts,'--disable-build-servers','-m:1','-nr:false','-p:UseSharedCompilation=false',
        "-p:WxsgPackageVersion=$version","-p:WxsgPackageId=$packageId","-p:DiagnosticCase=$($Case.Select)","-p:DiagnosticLinkedFile=$LinkedFile","-p:TypedXamlMapDiagnostics=$($Map.ToString().ToLowerInvariant())",
        "-p:RestorePackagesPath=$packages","-p:RestoreConfigFile=$config","-p:RestoreSources=$feed",'-p:RestoreFallbackFolders=','-p:RestoreAdditionalProjectFallbackFolders=','-p:RestoreAdditionalProjectSources=','-p:NuGetAudit=false',
        "-logger:Wxsg.NativeDiagnosticLogger.DiagnosticLogger,$loggerDll;$json",'--verbosity','diagnostic')
    if ($Case.Select -ceq 'CodePage') { $arguments += '-p:CodePage=1252' }
    # Keep restore outside the logged build: dotnet's restore/main logger lifetimes differ.
    $restore = $null
    if (-not $Map) {
        $restore = Invoke-DotNet ($name + '-restore') @('msbuild',$Project,'-t:Restore','-m:1','-nr:false','-verbosity:minimal',
            '-p:Configuration=Release','-p:TargetFramework=net10.0-windows',"-p:ArtifactsPath=$artifacts",'-p:UseArtifactsOutput=true',
            "-p:WxsgPackageVersion=$version","-p:WxsgPackageId=$packageId","-p:DiagnosticCase=$($Case.Select)","-p:DiagnosticLinkedFile=$LinkedFile",'-p:TypedXamlMapDiagnostics=false',
            "-p:RestorePackagesPath=$packages","-p:RestoreConfigFile=$config","-p:RestoreSources=$feed",'-p:RestoreFallbackFolders=','-p:RestoreAdditionalProjectFallbackFolders=','-p:RestoreAdditionalProjectSources=','-p:NuGetAudit=false')
        if ($restore.ExitCode -ne 0) { throw "Diagnostic fixture restore failed; see $($restore.Log)." }
    }
    # Rebuild the SAME prepared source identity after the unwrapped oracle, forcing real stock tasks.
    $arguments += '--no-restore'
    if ($Map) { $arguments += '-t:Rebuild' }
    # Model an editor keeping its writable handle open throughout the child build.
    $writer = if ($HeldAuthoredXaml) {
        [IO.File]::Open($HeldAuthoredXaml, [IO.FileMode]::Open, [IO.FileAccess]::Write,
            [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
    }
    try { $build = Invoke-DotNet $name $arguments }
    finally { if ($writer) { $writer.Dispose() } }
    if ($HeldAuthoredXaml -and $build.ExitCode -ne 0) { throw "Build with an open authored XAML writer failed. See $($build.Log)." }
    $events = Get-Content -LiteralPath $json -Raw -Encoding utf8 | ConvertFrom-Json
    $baml = if ($Case.Positive -and $build.ExitCode -eq 0) { @(Baml-Entries $artifacts) } else { @() }
    $prepared = if ($Case.Pass -ne 'WxsgPrepareNativeXaml') { Prepared-Pages $artifacts }
    [pscustomobject]@{ MapEnabled = $Map; Restore = $restore; Build = $build; Events = $events; Prepared = @($prepared); Baml = $baml; HeldAuthoredXaml = $HeldAuthoredXaml }
}
$environmentNames = @('TEMP','TMP','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH','NUGET_SCRATCH',
    'DOTNET_CLI_HOME','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','DOTNET_GENERATE_ASPNET_CERTIFICATE','DOTNET_SKIP_FIRST_TIME_EXPERIENCE','DOTNET_CLI_TELEMETRY_OPTOUT')
$previous = @{}; foreach ($name in $environmentNames) { $previous[$name] = [Environment]::GetEnvironmentVariable($name,'Process') }
Push-Location $repo
try {
    foreach ($name in @('tmp','http-cache','plugin-cache','nuget-scratch','cli-home')) { [void][IO.Directory]::CreateDirectory((Join-Path $OutputRoot $name)) }
    $env:TEMP = Join-Path $OutputRoot 'tmp'; $env:TMP = $env:TEMP; $env:NUGET_PACKAGES = $packages
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $OutputRoot 'http-cache'; $env:NUGET_PLUGINS_CACHE_PATH = Join-Path $OutputRoot 'plugin-cache'; $env:NUGET_SCRATCH = Join-Path $OutputRoot 'nuget-scratch'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:DOTNET_CLI_HOME = Join-Path $OutputRoot 'cli-home'; $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $loggerProject = Join-Path $repo 'tests/NativeDiagnosticLogger/NativeDiagnosticLogger.csproj'
    $protectedPaths = @((Join-Path $VerificationRoot 'result.json'),$archive,$cachedArchive,$config,$PSCommandPath,(Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')) +
        @($names | ForEach-Object { Join-Path $fixture $_ }) + @(Get-ChildItem -LiteralPath (Split-Path $loggerProject) -File | ForEach-Object FullName)
    $zip = [IO.Compression.ZipFile]::OpenRead($archive); $payload = @()
    try {
        $buildFiles = if ($zip.GetEntry('build/XamlToCSharpGenerator.Build.WPF.targets')) {
            @("build/$packageId.targets", 'build/XamlToCSharpGenerator.Build.WPF.targets',
                'build/XamlToCSharpGenerator.Build.WPF.Native.targets')
        } else {
            @("buildTransitive/$packageId.targets", 'buildTransitive/XamlToCSharpGenerator.Build.WPF.Native.targets')
        }
        $toolFiles = @('buildTransitive/native/net8.0/XamlToCSharpGenerator.Native.WPF.Compiler.dll',
            'buildTransitive/tasks/net8.0/XamlToCSharpGenerator.Build.Tasks.dll')
        foreach ($relative in ($toolFiles + $buildFiles)) {
            $entry = $zip.GetEntry($relative); if (-not $entry) { throw "Missing package entry $relative." }
            $stream = $entry.Open(); $algorithm = [Security.Cryptography.SHA256]::Create()
            try { $hash = [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-','') } finally { $algorithm.Dispose(); $stream.Dispose() }
            $path = Join-Path (Split-Path $cachedArchive) $relative
            if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne $hash) { throw 'Installed compiler/task/targets differ from the verified archive.' }
            $payload += [pscustomobject]@{ Path = $path; SHA256 = $hash }; $protectedPaths += $path
        }
    } finally { $zip.Dispose() }
    $protected = @(Snapshot-Files $protectedPaths $VerificationRoot); $result.ProtectedInputs = $protected; $result.VerifiedPayload = $payload
    $loggerArtifacts = Join-Path $OutputRoot 'logger'
    $build = Invoke-DotNet 'logger-build' @('build',$loggerProject,'-c','Release','-f','net10.0','--artifacts-path',$loggerArtifacts,'--disable-build-servers','-m:1','-nr:false','-p:UseSharedCompilation=false',
        "-p:RestorePackagesPath=$packages","-p:RestoreConfigFile=$config","-p:RestoreSources=$feed",'-p:RestoreFallbackFolders=','-p:RestoreAdditionalProjectFallbackFolders=','-p:RestoreAdditionalProjectSources=','-p:NuGetAudit=false','--verbosity','minimal')
    if ($build.ExitCode -ne 0) { throw 'Structured diagnostic test logger did not build.' }
    $loggerDll = Join-Path $loggerArtifacts 'bin/NativeDiagnosticLogger/release/Wxsg.NativeDiagnosticLogger.dll'
    $result.Logger = [pscustomobject]@{ Path = $loggerDll; SHA256 = (Get-FileHash -LiteralPath $loggerDll).Hash; Build = $build }
    $cases = @(
        [pscustomobject]@{Name='valid';Select='Valid';Positive=$true;Target='';Code='';Pass=''},
        [pscustomobject]@{Name='valid-linked';Select='Linked';Positive=$true;Target='';Code='';Pass=''},
        [pscustomobject]@{Name='valid-codepage';Select='CodePage';Positive=$true;Target='';Code='';Pass=''},
        [pscustomobject]@{Name='classed-setter';Select='Valid';Positive=$false;Target='View.xaml';Code='MC4005';Pass='MarkupCompilePass2'},
        [pscustomobject]@{Name='classless-setter';Select='Valid';Positive=$false;Target='Styles.xaml';Code='MC4005';Pass='MarkupCompilePass2'},
        [pscustomobject]@{Name='linked-setter';Select='Linked';Positive=$false;Target='View.xaml';Code='MC4005';Pass='MarkupCompilePass2'},
        [pscustomobject]@{Name='builtin-attribute';Select='Builtin';Positive=$false;Target='Builtin.xaml';Code='MC3072';Pass='MarkupCompilePass1'},
        [pscustomobject]@{Name='ordinary-attribute';Select='Ordinary';Positive=$false;Target='Ordinary.xaml';Code='MC3072';Pass='MarkupCompilePass1'},
        [pscustomobject]@{Name='mixed-property-text';Select='Builtin';Positive=$false;Target='Builtin.xaml';Code='MC3069';Pass='MarkupCompilePass1'},
        [pscustomobject]@{Name='classless-event';Select='Builtin';Positive=$false;Target='Builtin.xaml';Code='MC6024';Pass='MarkupCompilePass1'},
        [pscustomobject]@{Name='unknown-type';Select='Builtin';Positive=$false;Target='Builtin.xaml';Code='MC3074';Pass='MarkupCompilePass1'},
        [pscustomobject]@{Name='unknown-type-classed';Select='Valid';Positive=$false;Target='View.xaml';Code='MC3074';Pass='MarkupCompilePass1'},
        [pscustomobject]@{Name='unknown-type-authored-prefix';Select='Builtin';Positive=$false;Target='Builtin.xaml';Code='MC3074';Pass='MarkupCompilePass1'},
        [pscustomobject]@{Name='expression-member';Select='Valid';Positive=$false;Target='View.xaml';Code='TX0201';Pass='WxsgPrepareNativeXaml'})
    if ($CaseFilter.Count) { $cases = @($cases | Where-Object { $_.Name -in $CaseFilter }) }
    $result.SelectedCaseNames = @($cases.Name)
    foreach ($case in $cases) {
        $caseRoot = Join-Path $OutputRoot $case.Name; $source = Join-Path $caseRoot 'source'; [void][IO.Directory]::CreateDirectory($source)
        foreach ($name in $names) { Copy-Item -LiteralPath (Join-Path $fixture $name) -Destination (Join-Path $source $name) }
        $linked = ''; if ($case.Select -eq 'Linked') { $linkedDir = Join-Path $caseRoot 'linked'; [void][IO.Directory]::CreateDirectory($linkedDir); $linked = Join-Path $linkedDir 'View.xaml'; Copy-Item -LiteralPath (Join-Path $source 'View.xaml') -Destination $linked }
        if ($case.Select -ceq 'CodePage') {
            $view = Join-Path $source 'View.xaml'
            $xaml = [IO.File]::ReadAllText($view).Replace('x:Class=',
                'xmlns:tx="urn:typed-xaml" xmlns:local="clr-namespace:NativeDiagnosticSmoke" tx:Scope.DataType="local:CodePageModel" x:Class=')
            $xaml = $xaml.Replace('<Border Style=', '<Border Tag="{tx:Bind Résumé, Mode=OneTime}" Style=')
            [IO.File]::WriteAllText($view, $xaml)
            $model = Join-Path $source 'CodePageModel.cs'
            $code = 'namespace NativeDiagnosticSmoke; public sealed class CodePageModel { public string Résumé => "Café"; }'
            [Text.Encoding]::RegisterProvider([Text.CodePagesEncodingProvider]::Instance)
            [IO.File]::WriteAllText($model, $code, [Text.Encoding]::GetEncoding(1252))
        }
        $expected = $null
        if (-not $case.Positive) {
            $target = if ($case.Select -eq 'Linked') { $linked } else { Join-Path $source $case.Target }
            $text = [IO.File]::ReadAllText($target,[Text.Encoding]::UTF8)
            $token = ''; $element = $false
            if ($case.Name -eq 'expression-member') {
                $anchor = '<Border Style="{StaticResource ClassedStyle}" />'
                if ([regex]::Matches($text,[regex]::Escape($anchor)).Count -ne 1) { throw 'Expected one classed fixture child.' }
                $expression = @"
<Border Style="{StaticResource ClassedStyle}">
        <TextBlock Tag="😀" Text='{tx:Expression Code="ItemCoutn is > 0 ? \"Items ready\" : \"No items\""}' />
    </Border>
"@
                $text = $text.Replace('x:Class=', 'xmlns:tx="urn:typed-xaml" xmlns:local="clr-namespace:NativeDiagnosticSmoke" tx:Scope.DataType="local:DiagnosticExpressionModel" x:Class=').Replace($anchor,$expression)
                $model = @"
namespace NativeDiagnosticSmoke;
public sealed class DiagnosticExpressionModel : System.ComponentModel.INotifyPropertyChanged
{
    public int ItemCount => 1;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
}
"@
                [IO.File]::WriteAllText((Join-Path $source 'DiagnosticExpressionModel.cs'),$model)
                $token = 'ItemCoutn'
            } elseif ($case.Name -eq 'mixed-property-text') {
                $pattern = '<Border x:Key="Builtin"\s+Tag="valid" />'
                if ([regex]::Matches($text,$pattern).Count -ne 1) { throw 'Expected one original scalar-content fixture control.' }
                $text = [regex]::Replace($text,$pattern,"<Border x:Key=`"Builtin`">`n        <Border.Child><Button />bad</Border.Child>`n    </Border>")
                $token = 'bad'
            } elseif ($case.Name -eq 'classless-event') {
                $text = $text.Replace('<Border','<Button').Replace('Tag="valid"','Click="MissingHandler"'); $attribute='Click'; $value='MissingHandler'
            } elseif ($case.Name -like 'unknown-type*') {
                if ($case.Name -eq 'unknown-type-classed') {
                    if ([regex]::Matches($text,'<Border Style=').Count -ne 1) { throw 'Expected one classed fixture child.' }
                    $text = $text.Replace('<Border Style=','<DoesNotExist Style=')
                } elseif ($case.Name -eq 'unknown-type-authored-prefix') {
                    if ([regex]::Matches($text,'<ResourceDictionary>').Count -ne 1) { throw 'Expected one concise dictionary root.' }
                    $text = $text.Replace('<ResourceDictionary>','<ResourceDictionary xmlns:p="http://schemas.microsoft.com/winfx/2006/xaml/presentation">').Replace('<Border','<p:DoesNotExist')
                } else { $text = $text.Replace('<Border','<DoesNotExist') }
                $token='DoesNotExist'; $element=$true
            } elseif ($case.Select -in @('Builtin','Ordinary')) { $text = $text.Replace('Tag="valid"','DefinitelyMissing="valid"'); $attribute='DefinitelyMissing'; $value='valid' }
            else { $text = $text.Replace('Flags.Enabled','Flags.Missing'); $attribute='Property'; $value='Flags.Missing' }
            [IO.File]::WriteAllText($target,$text,[Text.UTF8Encoding]::new($false))
            $expected = if ($token) { Token-Location $target $token -Element:$element } else { Attribute-Location $target $attribute $value }
        }
        $project = Join-Path $source 'NativeDiagnosticSmoke.csproj'
        $row = [pscustomobject]@{ Case=$case.Name; Positive=$case.Positive; Expected=$expected; Passed=$false; Stock=$null; Mapped=$null; Checks=$null }
        $result.Cases += $row
        if ($case.Pass -eq 'WxsgPrepareNativeXaml') {
            $expected | Add-Member NoteProperty EndLine $expected.Line
            $expected | Add-Member NoteProperty EndColumn ($expected.Column + $expected.Token.Length)
            $row.Stock = Run-Route $case $false $caseRoot $project $linked
            $errors = @($row.Stock.Events.Diagnostics | Where-Object { $_.Severity -ceq 'Error' })
            $one = $errors.Count -eq 1 -and $errors[0].Code -ceq $case.Code
            $event = if ($one) { $errors[0] }
            $lineAndRange = $one -and $event.File -ieq $expected.File -and
                $event.Line -eq $expected.Line -and $event.Column -eq $expected.Column -and
                $event.EndLine -eq $expected.EndLine -and $event.EndColumn -eq $expected.EndColumn
            $owned = $one -and $event.Task -match '(?:^|\.)WxsgPrepareNativeXaml$'
            $beforeBaml = @($row.Stock.Events.Tasks | Where-Object { $_.Name -match '(?:^|\.)MarkupCompilePass[12]$' }).Count -eq 0
            $row.Checks = [pscustomobject]@{ SingleNativeError=$one; AuthoredRange=$lineAndRange; NativePreparationTask=$owned; BeforeBaml=$beforeBaml }
            $row.Passed = $row.Stock.Build.ExitCode -ne 0 -and $row.Stock.Events.Succeeded -eq $false -and $one -and $lineAndRange -and $owned -and $beforeBaml
            Save-Receipt
            continue
        }
        $row.Stock = Run-Route $case $false $caseRoot $project $linked; Save-Receipt
        $heldAuthoredXaml = if ($case.Positive) {
            if ($linked) { $linked } else { Join-Path $source 'View.xaml' }
        }
        $row.Mapped = Run-Route $case $true $caseRoot $project $linked $heldAuthoredXaml; Save-Receipt
        $preparedSame = (($row.Stock.Prepared | ConvertTo-Json -Depth 8 -Compress) -ceq ($row.Mapped.Prepared | ConvertTo-Json -Depth 8 -Compress))
        if ($case.Positive) {
            $keys = @('builtin.baml','styles.baml',$(if($case.Select -eq 'Linked'){'views/linkedview.baml'}else{'view.baml'}) | Sort-Object)
            $bamlSame = (($row.Stock.Baml | ConvertTo-Json -Depth 5 -Compress) -ceq ($row.Mapped.Baml | ConvertTo-Json -Depth 5 -Compress))
            $membership = (($keys | ConvertTo-Json -Compress) -ceq (@($row.Mapped.Baml.Key | Sort-Object) | ConvertTo-Json -Compress))
            $passes = @('MarkupCompilePass1','MarkupCompilePass2')
            $stockTasks = @($row.Stock.Events.Tasks | Where-Object {$_.Succeeded} | ForEach-Object {($_.Name -split '\.')[-1]})
            $mappedTasks = @($row.Mapped.Events.Tasks | Where-Object {$_.Succeeded} | ForEach-Object {($_.Name -split '\.')[-1]})
            $tasksRan = @($passes | Where-Object {$_ -notin $stockTasks -or $_ -notin $mappedTasks}).Count -eq 0
            $preparedFromOpenFile = @($row.Mapped.Prepared | Where-Object { $_.OriginalPath -ieq $row.Mapped.HeldAuthoredXaml }).Count -eq 1 -and
                (Select-String -LiteralPath $row.Mapped.Build.Log -Pattern 'WXSG native preparation completed for 3 pages.' -SimpleMatch -Quiet)
            $row.Checks = [pscustomobject]@{PreparedWhileAuthoredXamlOpenForWrite=$preparedFromOpenFile
                PreparedBytesAndIdentity=$preparedSame; BamlBytes=$bamlSame; BamlMembership=$membership; RealPass1And2=$tasksRan}
            $row.Passed = $row.Stock.Build.ExitCode -eq 0 -and $row.Mapped.Build.ExitCode -eq 0 -and
                $preparedFromOpenFile -and $preparedSame -and $bamlSame -and $membership -and $tasksRan
        } else {
            $stock = @($row.Stock.Events.Diagnostics | Where-Object {$_.Code -eq $case.Code}); $mapped = @($row.Mapped.Events.Diagnostics | Where-Object {$_.Code -eq $case.Code})
            $unselected = $case.Select -eq 'Ordinary'; $unknownType = $case.Code -eq 'MC3074'
            $fallback = $unselected
            $one = $stock.Count -eq 1 -and $mapped.Count -eq 1; $preserved=$false; $located=$false; $phase=$false; $raw=$false; $textPoint=$false; $qnamePoint=$false; $anchor=$null
            if ($one) {
                $fields = @('Code','Severity','Message','Subcategory','HelpKeyword','HelpLink','ProjectFile','SenderName','EndLine','EndColumn')
                # Unselected files must keep the complete stock location.
                if ($fallback) { $fields += @('File','Line','Column') }
                $preserved = (($stock[0] | Select-Object $fields | ConvertTo-Json -Compress) -ceq ($mapped[0] | Select-Object $fields | ConvertTo-Json -Compress))
                $located = [IO.Path]::GetFullPath($mapped[0].File,$source) -ieq $expected.File -and $mapped[0].Line -eq $expected.Line -and $mapped[0].Column -eq $expected.Column
                $phase = $stock[0].Task -match ([regex]::Escape($case.Pass)+'$') -and $mapped[0].Task -match ([regex]::Escape($case.Pass)+'$')
                $raw = [IO.Path]::GetFullPath($stock[0].File,$source) -ine $expected.File -and $stock[0].Severity -ceq 'Error'
                if ($unselected) {
                    $raw = [IO.Path]::GetFullPath($stock[0].File,$source) -ieq $expected.File -and $stock[0].Line -eq $expected.Line -and $stock[0].Column -eq $expected.Column -and $stock[0].Severity -ceq 'Error'
                } elseif ($unknownType) {
                    $anchor = Token-Location ([IO.Path]::GetFullPath($stock[0].File,$source)) $expected.Token -Element
                    $qnamePoint = $stock[0].Line -eq $anchor.Line -and $stock[0].Column -eq $anchor.Column
                    $raw = $raw -and $qnamePoint
                } elseif ($case.Name -eq 'mixed-property-text') {
                    $anchor = Token-Location ([IO.Path]::GetFullPath($stock[0].File,$source)) $expected.Token
                    $textPoint = $stock[0].Line -eq $anchor.Line -and $stock[0].Column -eq $anchor.Column
                    $raw = $raw -and $textPoint
                }
            }
            $row.Checks = [pscustomobject]@{PreparedBytesAndIdentity=$preparedSame;OneStockDiagnostic=$one;StockMetadataPreserved=$preserved;ActualExpectedPass=$phase}
            $row.Checks | Add-Member NoteProperty AuthoredLocation $located
            if ($unknownType) {
                $row.Checks | Add-Member NoteProperty StockPreparedQNamePoint $qnamePoint
                $row.Checks | Add-Member NoteProperty PreparedQName $anchor
            }
            if ($case.Name -eq 'mixed-property-text') { $row.Checks | Add-Member NoteProperty StockPreparedTextTokenPoint $textPoint }
            if ($unselected) {
                $expectedPages = @('Builtin.xaml','Styles.xaml','View.xaml')
                $nativeMembership = @($row.Stock.Prepared).Count -eq 3 -and @($row.Mapped.Prepared).Count -eq 3 -and
                    (($expectedPages | ConvertTo-Json -Compress) -ceq (@($row.Mapped.Prepared.TargetPath | Sort-Object) | ConvertTo-Json -Compress))
                $row.Checks | Add-Member NoteProperty UnselectedAuthoredLocationUnchanged $raw
                $row.Checks | Add-Member NoteProperty SelectedNativePagesStillPublished $nativeMembership
            } else {
                $nativeMembership = $true
                $row.Checks | Add-Member NoteProperty UnwrappedPreparedLocation $raw
            }
            $row.Passed = $row.Stock.Build.ExitCode -ne 0 -and $row.Mapped.Build.ExitCode -ne 0 -and $preparedSame -and $one -and $preserved -and $located -and $phase -and $raw -and $nativeMembership
        }
        Save-Receipt
    }
    $result.FixtureBamlCompiled = @($result.Cases | Where-Object {$_.Positive -and $_.Stock.Build.ExitCode -eq 0 -and $_.Mapped.Build.ExitCode -eq 0 -and $_.Mapped.Baml.Count -gt 0}).Count -eq 2
    $result.Passed = @($result.Cases | Where-Object {-not $_.Passed}).Count -eq 0
} catch {$result.Failure=$_.Exception.Message;throw}
finally {
    try {
        $changed = @($protected | Where-Object {$path=[IO.Path]::GetFullPath($_.Path,$VerificationRoot);(Get-FileHash -LiteralPath $path).Hash -cne $_.SHA256 -or (Get-Item -LiteralPath $path).Length -ne $_.Length -or (Get-Item -LiteralPath $path).LastWriteTimeUtc.Ticks -ne $_.UtcTicks})
        $result.ProtectedInputsUnchanged=$changed.Count -eq 0;$result.ChangedInputs=$changed
        if ($changed.Count) {$result.Passed=$false}
    } finally {try {Save-Receipt} finally {Pop-Location;foreach($name in $environmentNames){[Environment]::SetEnvironmentVariable($name,$previous[$name],'Process')}}}
}
if (-not $result.Passed) {throw 'Native diagnostic mapping gate failed; inspect per-case structured events/checks in result.json.'}
Write-Host ("Native diagnostics: {0} selected cases passed; BAML compilation only, no runtime/presentation." -f $result.Cases.Count)
