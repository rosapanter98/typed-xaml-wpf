#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot,
    # For archived packages that reported a TX0201 point at the attribute name.
    [switch]$LegacyExpressionPoint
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
$fixture = Join-Path $repo 'tests/NativePackageSmoke'
$names = @('NativePackageSmoke.csproj', 'NativeView.xaml', 'NativeView.xaml.cs', 'Program.cs',
    'Resources.xaml', 'SelectedView.xaml', 'SelectedView.xaml.cs', 'SmokeModel.cs', 'ColumnReadProbe.cs', 'DataTriggerReadProbe.cs')
$verified = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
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
$cacheId = $packageId.ToLowerInvariant()
$cacheVersion = $version.ToLowerInvariant()
$cachedArchive = Join-Path $packages "$cacheId/$cacheVersion/$cacheId.$cacheVersion.nupkg"
if (-not (Test-Path -LiteralPath $cachedArchive) -or
    (Get-FileHash -LiteralPath $cachedArchive -Algorithm SHA256).Hash -cne $packageHash) {
    throw 'The verified cache must already contain the exact package; no download fallback is allowed.'
}
New-Item -ItemType Directory -Path $OutputRoot | Out-Null
$source = Join-Path $OutputRoot 'source'
$intermediate = Join-Path $OutputRoot 'intermediate'
$wxsg = Join-Path $intermediate 'wxsg'
$requestPath = Join-Path $OutputRoot 'request.xml'
New-Item -ItemType Directory -Path $source | Out-Null
$result = [ordered]@{ Passed = $false; VerificationRoot = $VerificationRoot; PackageVersion = $version
    PackagePath = $archive; PackageSHA256 = $packageHash; OfflineFeed = $feed; ReusedPackages = $packages
    SourceRoot = $source; Scope = 'Installed CLI preparation/publication only; captured SDK/dependency context; no app build, BAML or runtime qualification.'
    AppBuilt = $false; BamlPerformed = $false; RuntimePerformed = $false; Phases = @(); Failure = $null; Published = $false }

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
function Save-Receipt { $result | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json') }
function Invoke-Cli([string]$Name,[string]$Manifest = $requestPath,[string]$Candidate) {
    Write-Host $Name; $log = Join-Path $OutputRoot ($Name + '.log')
    $arguments = @($cli,$Manifest); if ($Candidate) { $arguments += @('--candidate',$Candidate) }
    & dotnet @arguments *> $log
    $phase = [pscustomobject]@{ Name = $Name; Arguments = $arguments; ExitCode = $LASTEXITCODE; Log = $log; Evidence = $null }
    $result.Phases += $phase
    return $phase
}
function Require-Success($Phase) { if ($Phase.ExitCode -ne 0) { throw "$($Phase.Name) failed; see $($Phase.Log)." } }
function Require-Error($Phase,[string]$Code) {
    $errors = @([regex]::Matches([IO.File]::ReadAllText($Phase.Log),'(?m)^.*:\s+error\s+' + (Get-TypedXamlDiagnosticCodePattern $Code) + ':\s*[^\r\n]*') | ForEach-Object Value | Sort-Object -Unique)
    if ($Phase.ExitCode -eq 0 -or -not $errors.Count) { throw "$($Phase.Name) must fail with $Code; see $($Phase.Log)." }
    return $errors
}
function Logical-Outputs([xml]$Document,[string]$DependencyRoot) {
    $entries = @(); $keys = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($node in $Document.SelectNodes('/NativeOutputs/Page | /NativeOutputs/Source')) {
        $path = [IO.Path]::GetFullPath($node.GetAttribute('Path'))
        if (-not $path.StartsWith($DependencyRoot + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'Generated output escaped its declared dependency directory.' }
        $key = if ($node.Name -eq 'Page') { 'Page:' + $node.GetAttribute('TargetPath') } else { 'Source:' + [IO.Path]::GetFileName($path) }
        if (-not $keys.Add($key)) { throw 'Duplicate logical output identity.' }
        $identity = [ordered]@{}
        if ($node.Name -eq 'Page') { foreach ($attribute in @('OriginalPath','TargetPath','PhysicalTargetPath','SourceItemGroup','NamespaceOnly')) { $identity[$attribute] = $node.GetAttribute($attribute) } }
        else { $identity['Kind'] = $node.GetAttribute('Kind') }
        $entries += [pscustomobject]@{ Key = $key; Identity = $identity; Length = (Get-Item -LiteralPath $path).Length; SHA256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
    }
    return @($entries | Sort-Object Key)
}
function Current-Publication {
    $pub = Read-WxsgPublication $wxsg
    if ($pub.Version -ne 2) { throw 'Default CLI must publish the committed v2 format.' }
    $wanted = @($request.SelectNodes('/NativeCompilation/Pages/Item'))
    $pages = @($pub.Document.SelectNodes('/NativeOutputs/Page')); $sources = @($pub.Document.SelectNodes('/NativeOutputs/Source'))
    if ($pages.Count -ne $wanted.Count) { throw 'Unexpected current CLI page membership.' }
    $sourceNames = @($sources | ForEach-Object { [IO.Path]::GetFileName($_.GetAttribute('Path')) } | Sort-Object)
    Assert-Same $expectedSourceNames $sourceNames 'CLI generated source membership differs from the verified SDK build.'
    foreach ($item in $wanted) {
        $matches = @($pages | Where-Object { $_.GetAttribute('OriginalPath') -ceq $item.GetAttribute('Path') })
        if ($matches.Count -ne 1) { throw 'Published original page identity changed.' }
        foreach ($attribute in @('TargetPath','PhysicalTargetPath','SourceItemGroup','NamespaceOnly')) {
            if ($matches[0].GetAttribute($attribute) -cne $item.GetAttribute($attribute)) { throw "Published $attribute changed." }
        }
    }
    [pscustomobject]@{ ManifestPath = $pub.ManifestPath; Root = $pub.Root; Pages = $pages.Count; InputSignature = $pub.InputSignature; RecordPaths = $pub.RecordPaths
        Owned = @(Snapshot-Files $pub.OwnedFiles $wxsg); Dependencies = @(Snapshot-Files $pub.DependencyFiles $wxsg)
        Logical = @(Logical-Outputs $pub.Document (Join-Path $wxsg 'native-content')) }
}
function Candidate-Comparison([string]$Name,$Current,[string]$Manifest = $requestPath) {
    $candidate = Join-Path $wxsg ('native-staging/' + $Name)
    $phase = Invoke-Cli $Name $Manifest $candidate; Require-Success $phase
    $document = Read-Xml (Join-Path $candidate 'outputs.xml')
    if ($document.DocumentElement.Name -cne 'NativeOutputs' -or $document.DocumentElement.HasAttribute('SchemaVersion')) { throw 'Candidate mode must retain its private v1 output format.' }
    $declared = @(@($document.SelectNodes('/NativeOutputs/Page | /NativeOutputs/Source') | ForEach-Object { $_.GetAttribute('Path') }) + @((Join-Path $candidate 'outputs.xml')) | Sort-Object -Unique)
    Assert-Same $declared @($document.SelectNodes('/NativeOutputs/File') | ForEach-Object { $_.GetAttribute('Path') } | Sort-Object -Unique) 'Candidate ownership entries changed.'
    $logical = @(Logical-Outputs $document $candidate)
    $phase.Evidence = [pscustomobject]@{ Candidate = $candidate; Compared = $logical; ByteAndMetadataExact = $false }
    Save-Receipt
    Assert-Same $Current.Logical $logical 'Candidate and committed CLI generated bytes/resource metadata differ.'
    $phase.Evidence.ByteAndMetadataExact = $true
    Assert-Same $Current (Current-Publication) 'Candidate preparation changed the authoritative publication.'
}
function Private-Files { if (Test-Path -LiteralPath $wxsg -PathType Container) { @(Snapshot-Files @(Get-ChildItem -LiteralPath $wxsg -Recurse -File | ForEach-Object FullName) $wxsg) } else { @() } }
function Write-Request { [IO.File]::WriteAllText($requestPath,$request.OuterXml,[Text.UTF8Encoding]::new($false)) }

function Candidate-Files([string]$Root,[string]$Junction) {
    # Walk explicitly without following the intentional redirect into the sentinel folder.
    $pending = [Collections.Generic.Queue[string]]::new(); $pending.Enqueue($Root); $files = @()
    while ($pending.Count) {
        foreach ($entry in [IO.DirectoryInfo]::new($pending.Dequeue()).GetFileSystemInfos()) {
            $entry.Refresh()
            if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                if ($entry.FullName -ine $Junction) { throw 'Unexpected candidate redirect.' }
            } elseif (($entry.Attributes -band [IO.FileAttributes]::Directory) -ne 0) { $pending.Enqueue($entry.FullName) }
            else { $files += $entry.FullName }
        }
    }
    return @(Snapshot-Files $files $Root)
}
function Candidate-JunctionControl([string]$Name,[string]$Descendant) {
    $candidate = [IO.Path]::GetFullPath((Join-Path $wxsg ('native-staging/' + $Name)))
    $target = [IO.Path]::GetFullPath((Join-Path $OutputRoot ('junction-sentinels/' + $Name)))
    if (-not $candidate.StartsWith((Join-Path $wxsg 'native-staging') + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or
        -not $target.StartsWith($OutputRoot + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or
        (Test-Path -LiteralPath $candidate) -or (Test-Path -LiteralPath $target)) { throw 'Junction control needs fresh task-owned directories.' }
    [void][IO.Directory]::CreateDirectory($candidate); [void][IO.Directory]::CreateDirectory($target)
    [IO.File]::WriteAllText((Join-Path $target 'sentinel.txt'),'Native CLI candidate must not modify this file.',[Text.UTF8Encoding]::new($false))
    $junction = Join-Path $candidate $Descendant
    $null = New-Item -ItemType Junction -Path $junction -Target $target -ErrorAction Stop
    $info = [IO.DirectoryInfo]::new($junction); $info.Refresh()
    $actual = Get-Item -LiteralPath $junction -Force -ErrorAction Stop
    if (-not $info.Exists -or ($info.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0 -or $actual.LinkType -cne 'Junction' -or
        [IO.Path]::GetFullPath([string]@($actual.Target)[0]) -ine $target) { throw 'Junction creation is unsupported or did not create the requested redirect.' }
    $sentinels = @(Snapshot-Files @(Get-ChildItem -LiteralPath $target -Recurse -File | ForEach-Object FullName) $target)
    $before = @(Candidate-Files $candidate $junction); $current = Current-Publication
    $phase = Invoke-Cli $Name $requestPath $candidate; $errors = Require-Error $phase 'TX0306'
    $after = @(Candidate-Files $candidate $junction)
    $sentinelsAfter = @(Snapshot-Files @(Get-ChildItem -LiteralPath $target -Recurse -File | ForEach-Object FullName) $target)
    $info = [IO.DirectoryInfo]::new($junction); $info.Refresh()
    $phase.Evidence = [pscustomobject]@{ Candidate = $candidate; Junction = $junction; Target = $target; Errors = $errors
        BeforeCandidateFiles = $before; AfterCandidateFiles = $after; BeforeSentinels = $sentinels; AfterSentinels = $sentinelsAfter }; Save-Receipt
    if (-not ($errors -match '(?i)reparse') -or -not $info.Exists -or ($info.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) { throw 'Candidate redirect was not rejected by the reparse guard.' }
    Assert-Same $sentinels $sentinelsAfter 'Candidate redirect changed its outside sentinel files or their timestamps.'
    Assert-Same $before $after 'Candidate target preflight wrote another output before rejecting the redirect.'
    Assert-Same $current (Current-Publication) 'Rejected candidate redirect changed current authority.'
}
function Zero-Publication([string]$Root,[xml]$ExpectedRequest) {
    $pub = Read-WxsgPublication $Root
    if ($pub.Version -ne 2 -or @($pub.Document.SelectNodes('/NativeOutputs/Page | /NativeOutputs/Source')).Count -ne 0 -or
        @($pub.Document.SelectNodes('/NativeOutputs/File')).Count -ne 2 -or $pub.DependencyFiles.Count -ne 2) { throw 'Zero-page CLI publication must contain only its context pair.' }
    Assert-Same @($pub.ContextPath,$pub.InputsPath | Sort-Object) @($pub.DependencyFiles | Sort-Object) 'Zero-page publication dependency coverage changed.'
    $inputs = Read-Xml $pub.InputsPath
    if (@($inputs.SelectNodes('/NativeCompilation/Pages/Item')).Count) { throw 'Zero-page publication context retained selected pages.' }
    Assert-Same $ExpectedRequest.NativeCompilation.ContextPages.OuterXml $inputs.NativeCompilation.ContextPages.OuterXml 'Zero-page CLI lost its current context pages.'
    [pscustomobject]@{ ManifestPath = $pub.ManifestPath; InputSignature = $pub.InputSignature
        Owned = @(Snapshot-Files $pub.OwnedFiles $Root); Dependencies = @(Snapshot-Files $pub.DependencyFiles $Root)
        Scope = 'CLI zero-page preparation; no task no-host claim.' }
}

$environmentNames = @('TEMP','TMP','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH','NUGET_SCRATCH',
    'DOTNET_CLI_HOME','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','DOTNET_GENERATE_ASPNET_CERTIFICATE','DOTNET_SKIP_FIRST_TIME_EXPERIENCE','DOTNET_CLI_TELEMETRY_OPTOUT')
$previous = @{}
foreach ($name in $environmentNames) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
Push-Location $repo
try {
    foreach ($name in $names) { Copy-Item -LiteralPath (Join-Path $fixture $name) -Destination (Join-Path $source $name) }
    $originals = @(Snapshot-Files @($names | ForEach-Object { Join-Path $fixture $_ }) $fixture)
    Assert-Same @($originals | Select-Object Path,SHA256,Length) @(Snapshot-Files @($names | ForEach-Object { Join-Path $source $_ }) $source | Select-Object Path,SHA256,Length) 'Fixture copy is not byte-identical.'
    $result.OriginalFixture = $originals
    $protected = @(Snapshot-Files @((Join-Path $VerificationRoot 'result.json'), $archive, $cachedArchive, $config) $VerificationRoot)
    $result.ProtectedInputs = $protected
    $env:TEMP = Join-Path $OutputRoot 'tmp'
    $env:TMP = $env:TEMP
    $env:NUGET_PACKAGES = $packages
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $OutputRoot 'http-cache'
    $env:NUGET_PLUGINS_CACHE_PATH = Join-Path $OutputRoot 'plugin-cache'
    $env:NUGET_SCRATCH = Join-Path $OutputRoot 'nuget-scratch'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:DOTNET_CLI_HOME = Join-Path $OutputRoot 'cli-home'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    New-Item -ItemType Directory -Path $env:TEMP,$env:NUGET_HTTP_CACHE_PATH,$env:NUGET_PLUGINS_CACHE_PATH,$env:NUGET_SCRATCH,$env:DOTNET_CLI_HOME | Out-Null
    # Confirm the actual installed tool payload, not merely the cached archive filename.
    $cacheRoot = Split-Path $cachedArchive
    $toolRoot = Join-Path $cacheRoot 'buildTransitive/native/net8.0'
    $cli = Join-Path $toolRoot 'XamlToCSharpGenerator.Native.WPF.Compiler.dll'
    $zip = [IO.Compression.ZipFile]::OpenRead($archive); $toolProof = @()
    try {
        foreach ($entry in $zip.Entries) {
            if (-not $entry.FullName.StartsWith('buildTransitive/native/net8.0/',[StringComparison]::Ordinal) -or $entry.FullName.EndsWith('/')) { continue }
            $path = Join-Path $cacheRoot $entry.FullName; $stream = $entry.Open(); $algorithm = [Security.Cryptography.SHA256]::Create()
            try { $expected = [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-','') } finally { $algorithm.Dispose(); $stream.Dispose() }
            if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne $expected) { throw 'Installed CLI payload differs from the verified archive.' }
            $toolProof += [pscustomobject]@{ Path = $path; SHA256 = $expected }
        }
    } finally { $zip.Dispose() }
    if (-not $toolProof.Count -or -not (Test-Path -LiteralPath $cli)) { throw 'Verified package has no Native CLI payload.' }
    Assert-Same @($toolProof.Path | Sort-Object) @(Get-ChildItem -LiteralPath $toolRoot -Recurse -File | ForEach-Object FullName | Sort-Object) 'Unexpected installed CLI payload files.'
    $result.InstalledToolPayload = $toolProof
    $folders = @(Get-ChildItem -LiteralPath (Join-Path $VerificationRoot 'smoke/obj/NativePackageSmoke') -Filter wxsg -Recurse -Directory | Where-Object { $_.Parent.Parent.Name -eq 'NativePackageSmoke' })
    if ($folders.Count -ne 1) { throw 'Expected one verified smoke publication.' }
    $template = Read-WxsgPublication $folders[0].FullName
    $expectedSourceNames = @($template.Document.SelectNodes('/NativeOutputs/Source') |
        ForEach-Object { [IO.Path]::GetFileName($_.GetAttribute('Path')) } | Sort-Object)
    $request = Read-Xml $template.InputsPath; $originalProject = [IO.Path]::GetFullPath($request.DocumentElement.GetAttribute('ProjectDirectory'))
    if ($request.DocumentElement.GetAttribute('AssemblyName') -cne 'NativePackageSmoke') { throw 'Unexpected request template assembly.' }
    $borrowed = @($template.OwnedFiles) + @($toolProof.Path)
    foreach ($item in $request.SelectNodes('/NativeCompilation/*/Item')) {
        $path = [IO.Path]::GetFullPath($item.GetAttribute('Path')); $borrowed += $path
        if ($path.StartsWith($originalProject.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
            $relative = [IO.Path]::GetRelativePath($originalProject,$path)
            if ($relative -notin $names -or (Get-FileHash -LiteralPath $path).Hash -cne (Get-FileHash -LiteralPath (Join-Path $source $relative)).Hash) { throw 'Verified authored input differs from the maintained fixture.' }
            $item.SetAttribute('Path',(Join-Path $source $relative))
        }
    }
    $request.DocumentElement.SetAttribute('ProjectDirectory',$source)
    $request.DocumentElement.SetAttribute('IntermediateDirectory',$intermediate)
    $request.DocumentElement.SetAttribute('ContextSourcePath',(Join-Path $wxsg 'native.context.g.cs'))
    $request.DocumentElement.SetAttribute('ProjectName','NativePackageSmoke')
    $request.DocumentElement.RemoveAttribute('PublicationSchemaVersion'); Write-Request
    $protected += @(Snapshot-Files @($borrowed + @((Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1'),$PSCommandPath)) $VerificationRoot)
    $result.ProtectedInputs = $protected
    $result.RequestProvenance = [pscustomobject]@{ Template = $template.InputsPath; VerifiedSourceRoot = $verified.SourceRoot; OriginalProjectDirectory = $originalProject
        CurrentSourceRoot = $source; CapturedSdkDependencies = $true; Rewritten = @('FixtureItemPaths','ProjectDirectory','IntermediateDirectory','ContextSourcePath','ProjectName','PublicationSchemaVersion') }

    $sharing = [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete
    $xamlWriter = [IO.File]::Open((Join-Path $source 'SelectedView.xaml'), 'Open', 'Write', $sharing)
    try {
        $modelWriter = [IO.File]::Open((Join-Path $source 'SmokeModel.cs'), 'Open', 'Write', $sharing)
        try { $phase = Invoke-Cli '01-baseline'; Require-Success $phase }
        finally { $modelWriter.Dispose() }
    }
    finally { $xamlWriter.Dispose() }
    $result.SharedWriterBaseline = @('SelectedView.xaml', 'SmokeModel.cs')
    $baseline = Current-Publication; $phase.Evidence = $baseline
    $phase = Invoke-Cli '02-identical-rerun'; Require-Success $phase; $same = Current-Publication; $phase.Evidence = $same
    Assert-Same $baseline $same 'Identical one-argument CLI rerun changed current record/owned bytes or timestamps.'
    Candidate-Comparison '03-baseline-candidate' $baseline

    $selected = Join-Path $source 'SelectedView.xaml'; $original = [IO.File]::ReadAllText($selected)
    if ([regex]::Matches($original,[regex]::Escape('Count > 0')).Count -ne 1) { throw 'Expected one expression to edit.' }
    $edited = $original.Replace('Count > 0','Count >=1')
    [IO.File]::WriteAllText($selected,$edited,[Text.UTF8Encoding]::new($false))
    $extra = Join-Path $source 'Extra.xaml'
    [IO.File]::WriteAllText($extra,'<ResourceDictionary><SolidColorBrush x:Key="CliAccent" Color="#FF8844CC" /></ResourceDictionary>',[Text.UTF8Encoding]::new($false))
    foreach ($group in @('Pages','ContextPages','AdditionalFiles')) {
        $node = @($request.SelectNodes('/NativeCompilation/' + $group + '/Item') | Where-Object { $_.GetAttribute('Path') -ceq (Join-Path $source 'Resources.xaml') })
        if ($node.Count -ne 1) { throw "Expected one Resources.xaml in $group." }
        $copy = $node[0].CloneNode($true)
        foreach ($attribute in $copy.Attributes) {
            if ($attribute.Name -eq 'Path' -or $attribute.Value -ceq (Join-Path $source 'Resources.xaml')) { $attribute.Value = $extra }
            elseif ($attribute.Value -ceq 'Resources.xaml') { $attribute.Value = 'Extra.xaml' }
        }
        [void]$node[0].ParentNode.AppendChild($copy)
    }
    Write-Request
    $phase = Invoke-Cli '04-valid-change'; Require-Success $phase; $changed = Current-Publication; $phase.Evidence = $changed
    $factoryChanges = @($changed.Logical | Where-Object {
        $candidate = $_
        $previous = @($baseline.Logical | Where-Object Key -ceq $candidate.Key)
        $candidate.Key.StartsWith('Source:') -and $candidate.Identity.Kind -cne 'BindingSupport' -and
            $previous.Count -eq 1 -and $candidate.SHA256 -cne $previous[0].SHA256
    })
    if ($changed.ManifestPath -ceq $baseline.ManifestPath -or $changed.InputSignature -ceq $baseline.InputSignature -or $changed.Pages -ne 3 -or -not $factoryChanges.Count) { throw 'Valid source/membership changes did not publish a new signature, record and factory.' }
    Candidate-Comparison '05-changed-candidate' $changed

    $goodTime = (Get-Item -LiteralPath $selected).LastWriteTimeUtc
    $bad = $edited.Replace('!IsBusy','!NoSuchBusy'); [IO.File]::WriteAllText($selected,$bad,[Text.UTF8Encoding]::new($false))
    $phase = Invoke-Cli '06-invalid-expression'; $errors = Require-Error $phase 'TX0201'; $retained = Current-Publication
    $lines = $bad -split "`n"; $row = @(0..($lines.Length - 1) | Where-Object { $lines[$_].Contains('!NoSuchBusy') })
    if ($row.Count -ne 1) { throw 'Expected one invalid expression attribute.' }
    $line = $row[0] + 1
    $evidence = [ordered]@{ Errors = $errors; Before = $changed; After = $retained; OriginalPath = $selected; Line = $line }
    if ($LegacyExpressionPoint) {
        $column = $lines[$row[0]].IndexOf('Tag="', [StringComparison]::Ordinal) + 1
        $evidence.Column = $column
        $location = "$line,$column"
    } else {
        $column = $lines[$row[0]].IndexOf('!NoSuchBusy', [StringComparison]::Ordinal) + 2
        $endColumn = $column + 'NoSuchBusy'.Length
        $evidence.Column = $column
        $evidence.EndLine = $line
        $evidence.EndColumn = $endColumn
        # The standalone worker emits start and end coordinates as four fields.
        $location = "$line,$column,$line,$endColumn"
    }
    $owner = '^' + [regex]::Escape($selected) + "\($location\):\s+error " + (Get-TypedXamlDiagnosticCodePattern 'TX0201') + ':'
    $phase.Evidence = [pscustomobject]$evidence
    Save-Receipt
    if (-not ($errors -cmatch $owner)) { throw "Missing TX0201 at the copied original XAML location ($location)." }
    Assert-Same $changed $retained 'Invalid expression changed the authoritative publication.'
    [IO.File]::WriteAllText($selected,$edited,[Text.UTF8Encoding]::new($false)); (Get-Item -LiteralPath $selected).LastWriteTimeUtc = $goodTime

    # A second valid source change must commit; a directory blocks that exact next record.
    [IO.File]::WriteAllText($selected,$original,[Text.UTF8Encoding]::new($false))
    $ordinal = 0UL
    foreach ($record in $retained.RecordPaths) { $match = [regex]::Match([IO.Path]::GetFileName($record),'^publication_([0-9A-F]{16})\.xml$'); if (-not $match.Success) { throw 'Invalid publication ordinal.' }; $value = [Convert]::ToUInt64($match.Groups[1].Value,16); if ($value -gt $ordinal) { $ordinal = $value } }
    if ($ordinal -eq [ulong]::MaxValue) { throw 'Publication ordinal exhausted.' }
    $blocker = [IO.Path]::GetFullPath((Join-Path $retained.Root ('publication_' + ($ordinal + 1UL).ToString('X16',[Globalization.CultureInfo]::InvariantCulture) + '.xml')))
    if (-not $blocker.StartsWith($retained.Root + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $blocker)) { throw 'Invalid task-owned blocker.' }
    [void][IO.Directory]::CreateDirectory($blocker)
    try {
        $phase = Invoke-Cli '07-blocked-commit'; $errors = Require-Error $phase 'TX0306'; $after = Current-Publication
        $ioEvidence = @($errors | Where-Object { $_.IndexOf($blocker,[StringComparison]::OrdinalIgnoreCase) -ge 0 -or $_ -match '(?i)IOException|UnauthorizedAccess|access.*denied|already exists|being used by another process|cannot (?:create|access).*file' })
        $unreferenced = @(Snapshot-Files @(Get-ChildItem -LiteralPath (Join-Path $wxsg 'native-content') -Recurse -File | Where-Object { [IO.Path]::GetRelativePath($wxsg,$_.FullName) -notin $after.Dependencies.Path } | ForEach-Object FullName) $wxsg)
        $phase.Evidence = [pscustomobject]@{ Blocker = $blocker; Errors = $errors; IoEvidence = $ioEvidence; Before = $retained; After = $after; UnreferencedContent = $unreferenced }; Save-Receipt
        if (-not $ioEvidence.Count) { throw 'Blocked commit did not report a destination path or recognizable I/O error.' }
        Assert-Same $retained $after 'Blocked CLI commit changed last-good authority or owned files.'
    } finally {
        $full = [IO.Path]::GetFullPath($blocker)
        if (-not $full.StartsWith((Join-Path $wxsg 'native') + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($full) -cnotmatch '^publication_[0-9A-F]{16}\.xml$' -or
            ([IO.File]::GetAttributes($full) -band [IO.FileAttributes]::ReparsePoint) -ne 0 -or @([IO.Directory]::EnumerateFileSystemEntries($full)).Count) { throw 'Refusing to remove an unowned, redirected or nonempty blocker.' }
        [IO.Directory]::Delete($full,$false)
    }
    $phase = Invoke-Cli '08-retry'; Require-Success $phase; $retried = Current-Publication; $phase.Evidence = $retried
    if ($retried.ManifestPath -ceq $retained.ManifestPath -or $retried.InputSignature -ceq $retained.InputSignature) { throw 'Unblocked retry did not publish the changed input.' }
    Candidate-Comparison '09-retry-candidate' $retried

    $withoutName = [xml]$request.OuterXml; $withoutName.DocumentElement.RemoveAttribute('ProjectName')
    $withoutNamePath = Join-Path $OutputRoot 'request-no-project-name.xml'; [IO.File]::WriteAllText($withoutNamePath,$withoutName.OuterXml,[Text.UTF8Encoding]::new($false))
    $before = @(Private-Files); $phase = Invoke-Cli '10-missing-project-name' $withoutNamePath; $errors = Require-Error $phase 'TX0306'; $after = @(Private-Files)
    $phase.Evidence = [pscustomobject]@{ Errors = $errors; Before = $before; After = $after }; Save-Receipt
    if (-not ($errors -match 'ProjectName')) { throw 'Missing ProjectName was not the reported rejection.' }
    Assert-Same $before $after 'Missing ProjectName wrote private publication files.'
    Assert-Same $retried (Current-Publication) 'Missing ProjectName changed existing authority.'
    Candidate-Comparison '11-candidate-no-project-name' $retried $withoutNamePath

    $outside = Join-Path $OutputRoot 'rejected-candidate'; $before = @(Private-Files)
    $phase = Invoke-Cli '12-candidate-outside-staging' $requestPath $outside; $errors = Require-Error $phase 'TX0306'; $after = @(Private-Files)
    $phase.Evidence = [pscustomobject]@{ Target = $outside; Errors = $errors; Before = $before; After = $after }; Save-Receipt
    if ((Test-Path -LiteralPath $outside) -or -not ($errors -match 'candidate.*(?:beneath|staging)|native-staging')) { throw 'Outside-staging candidate was not rejected at its ownership boundary.' }
    Assert-Same $before $after 'Rejected outside candidate changed private publication files.'
    $phase = Invoke-Cli '13-final-rerun'; Require-Success $phase; $final = Current-Publication; $phase.Evidence = $final
    Assert-Same $retried $final 'Final identical CLI request changed current record/owned output bytes or timestamps.'
    Candidate-JunctionControl '14-prepared-junction' 'prepared'
    Candidate-JunctionControl '15-bindings-junction' 'bindings'
    $zeroIntermediate = Join-Path $OutputRoot 'zero-intermediate'
    if (Test-Path -LiteralPath $zeroIntermediate) { throw 'Zero-page control needs a fresh intermediate directory.' }
    $zeroRequest = [xml]$request.OuterXml
    $zeroRequest.NativeCompilation.Pages.RemoveAll()
    $zeroRequest.DocumentElement.SetAttribute('IntermediateDirectory',$zeroIntermediate)
    $zeroRoot = Join-Path $zeroIntermediate 'wxsg'
    $zeroRequest.DocumentElement.SetAttribute('ContextSourcePath',(Join-Path $zeroRoot 'native.context.g.cs'))
    $zeroPath = Join-Path $OutputRoot 'request-zero-pages.xml'; [IO.File]::WriteAllText($zeroPath,$zeroRequest.OuterXml,[Text.UTF8Encoding]::new($false))
    $phase = Invoke-Cli '16-zero-pages' $zeroPath; Require-Success $phase
    $zero = Zero-Publication $zeroRoot $zeroRequest; $phase.Evidence = $zero
    $phase = Invoke-Cli '17-zero-pages-rerun' $zeroPath; Require-Success $phase
    $zeroRerun = Zero-Publication $zeroRoot $zeroRequest; $phase.Evidence = $zeroRerun
    Assert-Same $zero $zeroRerun 'Identical zero-page CLI rerun changed its record or context dependencies.'

    # Exercise the private input snapshot used by the MSBuild task through the actual packaged compiler.
    $stamped = [xml]$request.OuterXml
    $snapshotNamespace = 'urn:typed-xaml:native-input-snapshot'
    $stamped.SelectSingleNode('/NativeCompilation/AdditionalFiles/Item').SetAttribute('nativeinputsha256', 'Custom metadata')
    $groups = @('Sources', 'AdditionalFiles', 'AnalyzerConfigs', 'Pages', 'ContextPages')
    foreach ($group in $groups) {
        foreach ($item in $stamped.SelectNodes("/NativeCompilation/$group/Item")) {
            $null = $item.SetAttribute('NativeInputSHA256', $snapshotNamespace, (Get-FileHash -LiteralPath $item.GetAttribute('Path')).Hash)
        }
    }
    $stampedPath = Join-Path $OutputRoot 'request-stamped.xml'
    [IO.File]::WriteAllText($stampedPath, $stamped.OuterXml)
    Candidate-Comparison '18-stamped-candidate' $final $stampedPath

    $selectedInput = @{
        Sources = 'SmokeModel.cs'
        AdditionalFiles = 'SelectedView.xaml'
        AnalyzerConfigs = 'NativePackageSmoke.GeneratedMSBuildEditorConfig.editorconfig'
        Pages = 'SelectedView.xaml'
        ContextPages = 'NativeView.xaml'
    }
    foreach ($group in $groups) {
        $node = @($stamped.SelectNodes("/NativeCompilation/$group/Item") | Where-Object {
            [IO.Path]::GetFileName($_.GetAttribute('Path')) -ceq $selectedInput[$group]
        })
        if ($node.Count -ne 1) { throw "Expected one stamped $group input for the mismatch control." }

        $sourcePath = $node[0].GetAttribute('Path')
        $digest = $node[0].GetAttribute('NativeInputSHA256', $snapshotNamespace)
        $null = $node[0].SetAttribute('NativeInputSHA256', $snapshotNamespace, '0' * 64)
        [IO.File]::WriteAllText($stampedPath, $stamped.OuterXml)
        $null = $node[0].SetAttribute('NativeInputSHA256', $snapshotNamespace, $digest)
        $candidate = Join-Path $wxsg ("native-staging/rejected-snapshot-$group")
        $phase = Invoke-Cli "stale-snapshot-$group" $stampedPath $candidate
        $errors = Require-Error $phase 'TX0306'
        $owner = [regex]::Escape($sourcePath) + '\(1,1\):\s+error TX0306: This input changed'
        if (-not ($errors -match $owner) -or (Test-Path -LiteralPath $candidate)) {
            throw "A stale $group snapshot must report its input path and leave no candidate outputs."
        }
        Assert-Same $final (Current-Publication) "A stale $group snapshot changed the last good publication."
        $phase.Evidence = [pscustomobject]@{ Input = $sourcePath; Errors = $errors; PublicationPreserved = $true }
    }
    $additional = $stamped.SelectSingleNode('/NativeCompilation/AdditionalFiles/Item')
    $absentPath = Join-Path $source 'UnseenAdditionalInput.txt'
    if (Test-Path -LiteralPath $absentPath) { throw 'Expected a fresh absent input path.' }
    foreach ($state in 'appeared', 'disappeared') {
        $expected = if ($state -eq 'appeared') { 'missing' } else { '0' * 64 }
        $message = if ($state -eq 'appeared') { 'was missing' } else { 'disappeared' }
        if ($state -eq 'disappeared') { $additional.SetAttribute('Path', $absentPath) }
        $inputPath = $additional.GetAttribute('Path')
        $null = $additional.SetAttribute('NativeInputSHA256', $snapshotNamespace, $expected)
        [IO.File]::WriteAllText($stampedPath, $stamped.OuterXml)
        $candidate = Join-Path $wxsg ("native-staging/rejected-snapshot-$state")
        $phase = Invoke-Cli "stale-snapshot-$state" $stampedPath $candidate
        $errors = Require-Error $phase 'TX0306'
        $owner = [regex]::Escape($inputPath) + "\(1,1\):\s+error TX0306: This input $message"
        if (-not ($errors -match $owner) -or (Test-Path -LiteralPath $candidate)) {
            throw "An $state input must report its path and leave no candidate outputs."
        }
        Assert-Same $final (Current-Publication) "An $state input changed the last good publication."
        $phase.Evidence = [pscustomobject]@{ Input = $inputPath; Errors = $errors; PublicationPreserved = $true }
    }
    $result.Passed = $true
} catch { $result.Failure = $_.Exception.Message; throw }
finally {
    $result.MaintainedFixtureUnchanged = (($originals | ConvertTo-Json -Depth 8 -Compress) -ceq (@(Snapshot-Files @($names | ForEach-Object { Join-Path $fixture $_ }) $fixture) | ConvertTo-Json -Depth 8 -Compress))
    $changedInputs = @($protected | Where-Object { $absolute = [IO.Path]::GetFullPath($_.Path,$VerificationRoot); (Get-FileHash -LiteralPath $absolute -Algorithm SHA256).Hash -cne $_.SHA256 -or (Get-Item -LiteralPath $absolute).Length -ne $_.Length -or (Get-Item -LiteralPath $absolute).LastWriteTimeUtc.Ticks -ne $_.UtcTicks })
    $result.ProtectedInputsUnchanged = ($changedInputs.Count -eq 0); $result.ChangedInputs = $changedInputs
    if (-not $result.MaintainedFixtureUnchanged -or -not $result.ProtectedInputsUnchanged) { $result.Passed = $false; if (-not $result.Failure) { $result.Failure = 'Borrowed verified/compiler/fixture inputs changed.' } }
    Save-Receipt; Pop-Location
    foreach ($name in $environmentNames) {
        $restoreValue = $previous[$name]
        if ($null -eq $restoreValue) { $restoreValue = [NullString]::Value }
        [Environment]::SetEnvironmentVariable($name,$restoreValue,'Process')
    }
}
if (-not $result.Passed) { throw $result.Failure }
Write-Host "Native CLI publication: $($result.Phases.Count) phases passed; preparation only."
