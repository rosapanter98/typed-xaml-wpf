#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot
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
$cachedArchive = Join-Path $packages "$packageId/$($version.ToLowerInvariant())/$packageId.$($version.ToLowerInvariant()).nupkg"
if (-not (Test-Path -LiteralPath $cachedArchive) -or
    (Get-FileHash -LiteralPath $cachedArchive -Algorithm SHA256).Hash -cne $packageHash) {
    throw 'The verified cache must already contain the exact package; no download fallback is allowed.'
}
New-Item -ItemType Directory -Path $OutputRoot | Out-Null
$source = Join-Path $OutputRoot 'source'; $artifacts = Join-Path $OutputRoot 'artifacts'
$loggerSource = Join-Path $OutputRoot 'logger-source'
[void][IO.Directory]::CreateDirectory($source); [void][IO.Directory]::CreateDirectory($loggerSource)
$result = [ordered]@{ Passed=$false; VerificationRoot=$VerificationRoot; PackageVersion=$version; PackageSHA256=$packageHash
    Phases=@(); BuildAttempts=@(); Failure=$null; FixtureBamlCompiled=$false; ApplicationBuilt=$false; RuntimePerformed=$false; Published=$false
    Scope='Installed Native package; SDK-generated C# event line maps, real library BAML/Csc builds and portable-PDB checks only. No application or presentation.' }
function Save-Receipt { $result | ConvertTo-Json -Depth 18 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json') }
function Snapshot-Files([string[]]$Paths) {
    @($Paths | Sort-Object -Unique | ForEach-Object {
        $item=Get-Item -LiteralPath $_
        [pscustomobject]@{Path=$item.FullName;SHA256=(Get-FileHash -LiteralPath $item.FullName).Hash;Length=$item.Length;UtcTicks=$item.LastWriteTimeUtc.Ticks}
    })
}
function Assert-Same($Before,$After,[string]$Message) {
    if (($Before | ConvertTo-Json -Depth 10 -Compress) -cne ($After | ConvertTo-Json -Depth 10 -Compress)) { throw $Message }
}
function Invoke-DotNet([string]$Name,[string[]]$Arguments) {
    Write-Host $Name; $log=Join-Path $OutputRoot ($Name+'.log')
    & dotnet @Arguments *> $log
    [pscustomobject]@{ExitCode=$LASTEXITCODE;Log=$log;Arguments=$Arguments}
}
function Event-Span([string]$Handler) {
    $text=[IO.File]::ReadAllText($view)
    $matches=[regex]::Matches($text,'\bClick\s*=\s*"(?<handler>'+[regex]::Escape($Handler)+')"')
    if($matches.Count -ne 1){throw 'Expected one independently located event attribute.'}
    $m=$matches[0];$before=$text.Substring(0,$m.Index);$line=[regex]::Matches($before,"`n").Count+1
    $column=$m.Index-$before.LastIndexOf("`n");$valueColumn=$m.Groups['handler'].Index-$before.LastIndexOf("`n")
    [pscustomobject]@{File=$view;Line=$line;Column=$column;EndLine=$line;EndColumn=$column+$m.Length
        ValueColumn=$valueColumn;ValueEndColumn=$valueColumn+$Handler.Length;Handler=$Handler;RawSHA256=(Get-FileHash -LiteralPath $view).Hash}
}
function Current-Pages {
    $roots=@(Get-ChildItem -LiteralPath (Join-Path $artifacts 'obj/NativeDiagnosticSmoke') -Filter wxsg -Recurse -Directory |
        Where-Object {$_.Parent.Parent.Name -eq 'NativeDiagnosticSmoke'})
    if($roots.Count -ne 1){throw 'Expected one Native publication root.'}
    $publication=Read-WxsgPublication $roots[0].FullName
    $pages=@($publication.Document.SelectNodes('/NativeOutputs/Page')|ForEach-Object{
        $path=$_.GetAttribute('Path');$f=Get-Item -LiteralPath $path
        [pscustomobject]@{Path=$path;OriginalPath=$_.GetAttribute('OriginalPath');TargetPath=$_.GetAttribute('TargetPath');PhysicalTargetPath=$_.GetAttribute('PhysicalTargetPath')
            SourceItemGroup=$_.GetAttribute('SourceItemGroup');NamespaceOnly=$_.GetAttribute('NamespaceOnly');SHA256=(Get-FileHash -LiteralPath $path).Hash;Length=$f.Length;UtcTicks=$f.LastWriteTimeUtc.Ticks}
    }|Sort-Object TargetPath)
    Assert-Same @('Builtin.xaml','Styles.xaml','View.xaml') @($pages.TargetPath) 'Selected Page membership changed.'
    return $pages
}
function Baml-Entries {
    $paths=@(Get-ChildItem -LiteralPath (Join-Path $artifacts 'obj/NativeDiagnosticSmoke') -Filter NativeDiagnosticSmoke.g.resources -Recurse -File)
    if($paths.Count -ne 1){throw 'Expected one compiled WPF resource payload.'}
    $reader=[Resources.ResourceReader]::new($paths[0].FullName);$entries=@()
    try{foreach($entry in $reader){
        if($entry.Key -isnot [string] -or -not $entry.Key.EndsWith('.baml',[StringComparison]::OrdinalIgnoreCase)){continue}
        if($entry.Value -isnot [IO.Stream] -or $entry.Value.Length -eq 0){throw 'Missing or empty BAML.'}
        $hash=[Security.Cryptography.SHA256]::Create()
        try{$entry.Value.Position=0;$value=[Convert]::ToHexString($hash.ComputeHash($entry.Value))}finally{$hash.Dispose()}
        $entries += [pscustomobject]@{Key=$entry.Key.Replace('\','/').ToLowerInvariant();SHA256=$value;Length=$entry.Value.Length}
    }}finally{$reader.Dispose()}
    $entries=@($entries|Sort-Object Key)
    Assert-Same @('builtin.baml','styles.baml','view.baml') @($entries.Key) 'Unexpected BAML membership.'
    return $entries
}
function Read-AuthoredChecksum([bool]$AllowMissing=$false) {
    $paths=@(Get-ChildItem -LiteralPath (Join-Path $artifacts 'bin/NativeDiagnosticSmoke') -Filter NativeDiagnosticSmoke.pdb -Recurse -File)
    if($paths.Count -ne 1){throw 'Expected one parent-assembly portable PDB.'}
    $stream=[IO.File]::OpenRead($paths[0].FullName);$provider=[Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream($stream)
    try{
        $reader=$provider.GetMetadataReader();$found=@()
        foreach($handle in $reader.Documents){$document=$reader.GetDocument($handle);$name=$reader.GetString($document.Name)
            if($name -ieq $view){$found += [pscustomobject]@{Document=$name;Algorithm=$(if($document.HashAlgorithm.IsNil){''}else{$reader.GetGuid($document.HashAlgorithm).ToString()});SHA256=[Convert]::ToHexString($reader.GetBlobBytes($document.Hash))}}
        }
        if($AllowMissing -and $found.Count -eq 0){return $null}
        if($found.Count -ne 1 -or $found[0].Algorithm -cne '8829d00f-11b8-4213-878b-770e8597ac16' -or $found[0].SHA256 -cne (Get-FileHash -LiteralPath $view).Hash){throw 'PDB must contain the authored XAML raw-byte SHA256 checksum.'}
        return $found[0]
    }finally{$provider.Dispose();$stream.Dispose()}
}
function CSharp-Code([string]$Path) {
    # Only line/checksum directives and the documented metadata stamp may differ.
    @([IO.File]::ReadAllLines($Path)|Where-Object{
        $_.Trim().Length -gt 0 -and $_ -notmatch '^\s*#line\b|^\s*#pragma\s+checksum\b|^\s*// WXSG-CSHARP-STAMP:1:'
    })
}
function Capture-Generated([string]$Name) {
    $root=Join-Path $artifacts 'obj/NativeDiagnosticSmoke'
    $views=@(Get-ChildItem -LiteralPath $root -Filter 'view_*.g.cs' -Recurse -File)
    if($views.Count -ne 1){throw 'Expected one current SDK-generated classed view.'}
    $current=$views[0].FullName;$text=[IO.File]::ReadAllText($current)
    $lines=[regex]::Matches($text,'// WXSG-CSHARP-LINE:1:([A-Za-z0-9+/=]+)')
    $stamps=[regex]::Matches($text,'// WXSG-CSHARP-STAMP:1:([A-F0-9]{64}):([A-Za-z0-9+/=]*)')
    $commentStamps=[regex]::Matches($text,'(?m)^[ \t]*// WXSG-CSHARP-STAMP:1:')
    $authoredChecksums=[regex]::Matches($text,'(?m)^[ \t]*#pragma[ \t]+checksum[ \t]+"'+[regex]::Escape($view)+'"[ \t]+')
    $snapshot=Join-Path $OutputRoot ($Name+'.g.cs');Copy-Item -LiteralPath $current -Destination $snapshot
    $owned=@($current)+@(Get-ChildItem -LiteralPath $root -Filter GeneratedInternalTypeHelper.g.cs -Recurse -File|ForEach-Object FullName)
    [pscustomobject]@{Path=$current;SnapshotPath=$snapshot;Files=@(Snapshot-Files $owned);LineMarkers=$lines.Count;Stamps=$stamps.Count
        CommentStamps=$commentStamps.Count;AuthoredChecksumPragmas=$authoredChecksums.Count
        PhysicalLines=[IO.File]::ReadAllLines($current).Length;Code=@(CSharp-Code $current)}
}
function Build-Route([string]$Name,[bool]$Map,[bool]$Rebuild=$false,[bool]$SkipAuthoredChecksum=$false,[string]$TimeoutCompiler,[switch]$MultipleViews) {
    $eventsPath=Join-Path $OutputRoot ($Name+'.events.json');$statusPath=Join-Path $OutputRoot ($Name+'.status.txt')
    $target=if($Rebuild){'-t:Rebuild'}else{'-t:Build'}
    $args=@('build',$project,$target,'-c','Release','-f','net10.0-windows','--artifacts-path',$artifacts,'--no-restore','--disable-build-servers','-m:1','-nr:false','-p:UseSharedCompilation=false',
        "-p:WxsgPackageVersion=$version","-p:WxsgPackageId=$packageId","-p:TypedXamlMapDiagnostics=$($Map.ToString().ToLowerInvariant())",'-p:ErrorEndLocation=true',"-p:RestorePackagesPath=$packages","-p:RestoreConfigFile=$config","-p:RestoreSources=$feed",'-p:RestoreFallbackFolders=','-p:RestoreAdditionalProjectFallbackFolders=','-p:RestoreAdditionalProjectSources=','-p:NuGetAudit=false',
        "-p:CustomAfterMicrosoftCommonTargets=$statusShim","-p:NativeLineMapStatusPath=$statusPath","-logger:Wxsg.NativeDiagnosticLogger.DiagnosticLogger,$loggerDll;$eventsPath",'--verbosity','diagnostic')
    if($TimeoutCompiler){
        $args+=@("-p:NativeLineMapTimeoutCompiler=$TimeoutCompiler","-p:TypedXamlMappingTimeoutSeconds=$mappingTimeoutSeconds")
    }
    $build=Invoke-DotNet $Name $args
    $row=[pscustomobject]@{Name=$Name;MapEnabled=$Map;Rebuild=$Rebuild;SkipAuthoredChecksum=$SkipAuthoredChecksum;Build=$build;EventsPath=$eventsPath;StatusPath=$statusPath;Events=$null;Properties=$null;TaskMessages=@()
        Generated=$null;Pages=@();Baml=@();Checksum=$null;Passed=$false;Checks=$null}
    $result.BuildAttempts+=@($row);Save-Receipt
    if(-not(Test-Path -LiteralPath $eventsPath)){throw "$Name returned exit $($build.ExitCode) without logger events at $eventsPath. See $($build.Log)."}
    $events=Get-Content -LiteralPath $eventsPath -Raw|ConvertFrom-Json;$row.Events=$events
    $log=[IO.File]::ReadAllText($build.Log);$properties=$null
    if(Test-Path -LiteralPath $statusPath){
        $status=@([IO.File]::ReadAllLines($statusPath))
        if($status.Count -ne 2 -or @($status|Where-Object{$_ -notmatch '^(true|false)$'}).Count){throw "Invalid mapping status receipt at $statusPath."}
        $properties=[pscustomobject]@{_WxsgCSharpLineHelperInvoked=$status[0];_WxsgCSharpLineMappingSkipped=$status[1]}
    }
    if($build.ExitCode -eq 0 -and -not $properties){throw "Successful build did not write mapping status at $statusPath. See $($build.Log)."}
    $messages=@([regex]::Matches($log,'(?m)^\s*WXSG native C# line maps (?:are unchanged; reused \d+ generated files \(no helper\)|updated \d+ generated files|restored \d+ generated files)\.(?: \(TaskId:\d+\))?\s*$')|ForEach-Object{$_.Value.Trim()})
    $row.Properties=$properties;$row.TaskMessages=$messages
    if ($MultipleViews) {
        if ($build.ExitCode -ne 0) { throw "Multi-view build failed. See $($build.Log)." }
        $files = @(Get-ChildItem -LiteralPath (Join-Path $artifacts 'obj/NativeDiagnosticSmoke') -Filter 'view_*.g.cs' -Recurse -File)
        if ($files.Count -ne 2) { throw 'Expected two classed views.' }
        $row.Generated = @{}
        foreach ($file in $files) {
            $text = [IO.File]::ReadAllText($file.FullName)
            if ($text -notmatch '// WXSG-CSHARP-LINE:1:' -or $text -notmatch 'partial class (View|Sibling)\b') {
                throw 'Both views must retain their authored event mappings.'
            }
            $row.Generated[$Matches[1]] = Snapshot-Files @($file.FullName)
        }
        if ($row.Generated.Count -ne 2) { throw 'Expected distinct event mappings.' }
        return $row
    }
    $row.Generated=Capture-Generated $Name;$row.Pages=@(Current-Pages)
    Save-Receipt
    if($build.ExitCode -eq 0){$row.Baml=@(Baml-Entries);if($Map -and -not $SkipAuthoredChecksum){$row.Checksum=Read-AuthoredChecksum}}
    return $row
}
function Assert-Success($Row,[bool]$Mapped,[string]$Mode,[bool]$CacheOnly=$false,[int]$ExpectedLineMaps=1) {
    if($Row.Build.ExitCode -ne 0 -or @($Row.Events.Diagnostics|Where-Object Severity -eq 'Error').Count){throw "Unexpected compiler failure in $($Row.Name)."}
    if($CacheOnly){
        if(-not $Mapped -or $Row.Generated.LineMarkers -ne 0 -or $Row.Generated.Stamps -ne 1 -or $Row.Generated.CommentStamps -ne 1 -or $Row.Generated.AuthoredChecksumPragmas -ne 0){throw 'Cache-only mode requires zero line maps and exactly one comment stamp without an authored checksum pragma.'}
        if($null -ne (Read-AuthoredChecksum $true)){throw 'Cache-only mode must not add an authored XAML PDB document.'}
    }elseif($Mapped){if($Row.Generated.LineMarkers -ne $ExpectedLineMaps -or $Row.Generated.Stamps -ne 1){throw "Expected exactly $ExpectedLineMaps proven event maps and one identity stamp."}}
    elseif($Row.Generated.LineMarkers -ne 0 -or $Row.Generated.Stamps -ne 0){throw 'Stock mode retained mapping markers.'}
    if($Row.TaskMessages.Count -ne 1){throw 'Expected one mapping-task lifecycle message.'}
    $invoked=[string]$Row.Properties._WxsgCSharpLineHelperInvoked;$skipped=[string]$Row.Properties._WxsgCSharpLineMappingSkipped
    if($Mode -eq 'reuse'){
        if($invoked -ine 'false' -or $skipped -ine 'true' -or $Row.TaskMessages[0] -notmatch 'are unchanged; reused [1-9][0-9]* generated files \(no helper\)'){throw 'Unchanged mapping did not explicitly skip the helper.'}
    }elseif($Mode -eq 'map'){
        if($invoked -ine 'true' -or $skipped -ine 'false' -or $Row.TaskMessages[0] -notmatch 'updated [1-9][0-9]* generated files'){throw 'Changed mapping did not invoke and publish the helper result.'}
    }elseif($invoked -ine 'false' -or $Row.TaskMessages[0] -notmatch 'restored [0-9]+ generated files'){throw 'Restoration must avoid the helper.'}
    $Row.Passed=$true
}
function Add-Phase([string]$Name,$Builds) {
    $row=[pscustomobject]@{Name=$Name;Builds=@($Builds);Passed=$false;Checks=$null};$result.Phases+=$row;Save-Receipt;return $row
}
function Check-ErrorPair([string]$Name,[string]$Code,[string]$Handler,[bool]$WholeAttribute,[int]$ExpectedLineMaps=1) {
    $expected=Event-Span $Handler;$phase=Add-Phase $Name @();$stock=Build-Route ($Name+'-stock') $false;$phase.Builds+=@($stock);Save-Receipt
    $mapped=Build-Route ($Name+'-mapped') $true;$phase.Builds+=@($mapped);Save-Receipt
    $a=@($stock.Events.Diagnostics|Where-Object Code -eq $Code);$b=@($mapped.Events.Diagnostics|Where-Object Code -eq $Code)
    if($stock.Build.ExitCode -eq 0 -or $mapped.Build.ExitCode -eq 0 -or $a.Count -ne 1 -or $b.Count -ne 1){throw 'Expected one actual Csc error in each route.'}
    $fields=@('Code','Severity','Message','Subcategory','HelpKeyword','HelpLink','SenderName')
    Assert-Same ($a[0]|Select-Object $fields) ($b[0]|Select-Object $fields) 'Stock compiler error metadata changed.'
    foreach($d in @($a[0],$b[0])){
        $owner=[IO.Path]::GetFullPath($d.ProjectFile)
        if($d.Task -cne 'Csc' -or $d.Severity -cne 'Error' -or $d.NodeId -le 0 -or $d.ProjectContextId -le 0 -or
            [IO.Path]::GetDirectoryName($owner) -ine $source -or [IO.Path]::GetFileName($owner) -notmatch '^NativeDiagnosticSmoke_[A-Za-z0-9]+_wpftmp\.csproj$'){throw 'Diagnostic is not owned by this fixture temporary Csc compilation.'}
    }
    if([IO.Path]::GetFullPath($a[0].File) -ieq $view -or $stock.Generated.LineMarkers -ne 0 -or $mapped.Generated.LineMarkers -ne $ExpectedLineMaps){throw 'Stock/mapped event route did not differ as intended.'}
    $sourceLines=[IO.File]::ReadAllLines($stock.Generated.SnapshotPath)
    $hookups=@(for($i=0;$i -lt $sourceLines.Length;$i++){if($sourceLines[$i].Contains(' += new System.Windows.RoutedEventHandler(this.'+$Handler+')')){$i}})
    if($hookups.Count -ne 1){throw 'Expected one actual stock-generated event hookup.'}
    $hook=$hookups[0];$classic=[regex]::Match($sourceLines[$hook-1],'^\s*#line\s+(?<line>[0-9]+)\s+"(?<file>[^"]+)"')
    if(-not $classic.Success){throw 'Stock hookup is not governed by an immediately preceding classic line directive.'}
    $physical=$sourceLines[$hook]
    $generatedStart=if($WholeAttribute){$physical.IndexOf('new ',[StringComparison]::Ordinal)+1}else{$physical.IndexOf($Handler,[StringComparison]::Ordinal)+1}
    $generatedEnd=if($WholeAttribute){$physical.LastIndexOf(';')+1}else{$generatedStart+$Handler.Length}
    $preparedFile=[IO.Path]::GetFullPath($classic.Groups['file'].Value,[IO.Path]::GetDirectoryName($stock.Generated.Path))
    if([IO.Path]::GetFullPath($a[0].File) -ine $preparedFile -or $a[0].Line -ne [int]$classic.Groups['line'].Value -or $a[0].Column -ne $generatedStart -or $a[0].EndLine -ne $a[0].Line -or $a[0].EndColumn -ne $generatedEnd){throw 'Stock diagnostic does not cover the independently located generated C# construct.'}
    $start=if($WholeAttribute){$expected.Column}else{$expected.ValueColumn};$end=if($WholeAttribute){$expected.EndColumn}else{$expected.ValueEndColumn}
    if([IO.Path]::GetFullPath($b[0].File) -ine $view -or $b[0].Line -ne $expected.Line -or $b[0].Column -ne $start -or $b[0].EndLine -ne $expected.Line -or $b[0].EndColumn -ne $end){throw 'Csc error does not cover the independently measured authored event span.'}
    Assert-Same $stock.Generated.Code $mapped.Generated.Code 'Event mapping changed generated C# code.'
    Assert-Same $stock.Pages $mapped.Pages 'Stock/mapped negative routes changed prepared input identity.'
    $stock.Passed=$true;$mapped.Passed=$true;$phase.Checks=[pscustomobject]@{Expected=$expected;Code=$Code;RealCsc=$true;MetadataExact=$true;CodeExact=$true;StockGeneratedSpanExact=$true;AuthoredSpanExact=$true};$phase.Passed=$true;Save-Receipt
}
$environmentNames=@('TEMP','TMP','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH','NUGET_SCRATCH','DOTNET_CLI_HOME','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','DOTNET_SKIP_FIRST_TIME_EXPERIENCE','DOTNET_CLI_TELEMETRY_OPTOUT','DOTNET_GENERATE_ASPNET_CERTIFICATE')
$previous=@{};foreach($name in $environmentNames){$previous[$name]=[Environment]::GetEnvironmentVariable($name,'Process')}
Push-Location $repo
try{
    foreach($name in @('tmp','http-cache','plugin-cache','nuget-scratch','cli-home')){[void][IO.Directory]::CreateDirectory((Join-Path $OutputRoot $name))}
    $env:TEMP=Join-Path $OutputRoot 'tmp';$env:TMP=$env:TEMP;$env:NUGET_PACKAGES=$packages;$env:NUGET_HTTP_CACHE_PATH=Join-Path $OutputRoot 'http-cache';$env:NUGET_PLUGINS_CACHE_PATH=Join-Path $OutputRoot 'plugin-cache';$env:NUGET_SCRATCH=Join-Path $OutputRoot 'nuget-scratch'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:DOTNET_CLI_HOME=Join-Path $OutputRoot 'cli-home';$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1';$env:DOTNET_CLI_TELEMETRY_OPTOUT='1';$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
    $loggerFixture=Join-Path $repo 'tests/NativeDiagnosticLogger'
    $timeoutFixture=Join-Path $repo 'tests/NativeMappingTimeoutProbe'
    $mappingTimeoutSeconds=5
    $statusShim=Join-Path $OutputRoot 'NativeLineMapStatus.targets'
    $shimText=@'
<Project>
  <!-- Swap only the optional mapping compiler. Native preparation has already completed. -->
  <Target Name="UseMappingTimeoutProbe" BeforeTargets="_WxsgMapNativeCSharp"
          Condition="'$(MSBuildProjectName)' == 'NativeDiagnosticSmoke' and '$(NativeLineMapTimeoutCompiler)' != ''">
    <PropertyGroup>
      <_WxsgNativeCompilerAssembly>$(NativeLineMapTimeoutCompiler)</_WxsgNativeCompilerAssembly>
      <_WxsgNativeReadyToRunCompilerAssembly />
    </PropertyGroup>
  </Target>
  <Target Name="CaptureNativeCSharpLineStatus" AfterTargets="_WxsgMapNativeCSharp"
          Condition="'$(MSBuildProjectName)' == 'NativeDiagnosticSmoke' and '$(NativeLineMapStatusPath)' != ''">
    <WriteLinesToFile File="$(NativeLineMapStatusPath)" Lines="$(_WxsgCSharpLineHelperInvoked);$(_WxsgCSharpLineMappingSkipped)" Overwrite="true" Encoding="UTF-8" />
  </Target>
</Project>
'@
    [IO.File]::WriteAllText($statusShim,$shimText,[Text.UTF8Encoding]::new($false));$result.StatusShim=$statusShim
    $protectedPaths=@($PSCommandPath,(Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1'),(Join-Path $VerificationRoot 'result.json'),$archive,$cachedArchive,$config,$statusShim)+@($names|ForEach-Object{Join-Path $fixture $_})+@(Get-ChildItem -LiteralPath $loggerFixture,$timeoutFixture -File|ForEach-Object FullName)
    $zip=[IO.Compression.ZipFile]::OpenRead($archive);$payload=@();$containerMetadata=@()
    try{foreach($entry in $zip.Entries|Where-Object{$_.Name -ne ''}){
        # NuGet omits these OPC container records from its extracted package cache.
        # Every other archive file must exist and match, including all DLLs/targets/nuspec.
        if($entry.FullName -ceq '[Content_Types].xml' -or $entry.FullName.StartsWith('_rels/',[StringComparison]::Ordinal) -or
            $entry.FullName.StartsWith('package/services/metadata/',[StringComparison]::Ordinal)){
            $containerMetadata+=$entry.FullName;continue
        }
        $stream=$entry.Open();$algorithm=[Security.Cryptography.SHA256]::Create()
        try{$hash=[Convert]::ToHexString($algorithm.ComputeHash($stream))}finally{$algorithm.Dispose();$stream.Dispose()}
        $path=Join-Path (Split-Path $cachedArchive) $entry.FullName
        if((Get-FileHash -LiteralPath $path).Hash -cne $hash){throw 'Installed package payload differs from its sealed archive.'}
        $payload+=[pscustomobject]@{Path=$path;SHA256=$hash};$protectedPaths+=$path
    }}finally{$zip.Dispose()}
    $protected=@(Snapshot-Files $protectedPaths);$result.ProtectedInputs=$protected;$result.VerifiedPayload=$payload;$result.ContainerMetadataNotExtracted=$containerMetadata
    foreach($name in $names){Copy-Item -LiteralPath (Join-Path $fixture $name) -Destination (Join-Path $source $name)}
    Get-ChildItem -LiteralPath $loggerFixture -File|ForEach-Object{Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $loggerSource $_.Name)}
    $loggerProject=Join-Path $loggerSource 'NativeDiagnosticLogger.csproj';$loggerArtifacts=Join-Path $OutputRoot 'logger'
    $loggerBuild=Invoke-DotNet 'logger-build' @('build',$loggerProject,'-c','Release','-f','net10.0','--artifacts-path',$loggerArtifacts,'--disable-build-servers','-m:1','-nr:false','-p:UseSharedCompilation=false',"-p:RestorePackagesPath=$packages","-p:RestoreConfigFile=$config","-p:RestoreSources=$feed",'-p:RestoreFallbackFolders=','-p:RestoreAdditionalProjectFallbackFolders=','-p:RestoreAdditionalProjectSources=','-p:NuGetAudit=false','--verbosity','minimal')
    if($loggerBuild.ExitCode -ne 0){throw 'Copied structured logger did not build.'}
    $loggerDll=Join-Path $loggerArtifacts 'bin/NativeDiagnosticLogger/release/Wxsg.NativeDiagnosticLogger.dll'
    $result.Logger=[pscustomobject]@{Path=$loggerDll;SHA256=(Get-FileHash -LiteralPath $loggerDll).Hash;Build=$loggerBuild}
    $timeoutSource=Join-Path $OutputRoot 'timeout source'
    [void][IO.Directory]::CreateDirectory($timeoutSource)
    Get-ChildItem -LiteralPath $timeoutFixture -File|ForEach-Object{Copy-Item -LiteralPath $_.FullName -Destination $timeoutSource}
    $timeoutProject=Join-Path $timeoutSource 'NativeMappingTimeoutProbe.csproj'
    $timeoutArtifacts=Join-Path $OutputRoot 'timeout artifacts'
    $timeoutBuild=Invoke-DotNet 'timeout-probe-build' @('build',$timeoutProject,'-c','Release','-f','net10.0','--artifacts-path',$timeoutArtifacts,'--disable-build-servers','-m:1','-nr:false','-p:UseSharedCompilation=false',"-p:RestorePackagesPath=$packages","-p:RestoreConfigFile=$config","-p:RestoreSources=$feed",'-p:NuGetAudit=false','--verbosity','minimal')
    if($timeoutBuild.ExitCode -ne 0){throw 'Copied mapping timeout probe did not build.'}
    $timeoutCompiler=Join-Path $timeoutArtifacts 'bin/NativeMappingTimeoutProbe/release/NativeMappingTimeoutProbe.dll'
    $timeoutMarker=Join-Path ([IO.Path]::GetDirectoryName($timeoutCompiler)) 'mapping-helper.started'
    $project=Join-Path $source 'NativeDiagnosticSmoke.csproj';$view=Join-Path $source 'View.xaml';$codebehind=Join-Path $source 'View.xaml.cs'
    $validXaml="<UserControl`n    x:Class=`"NativeDiagnosticSmoke.View`" xmlns:d=`"http://schemas.microsoft.com/expression/blend/2008`">`n    <d:TextBlock Text=`"design anchor`" />`n    <!-- The real event attribute is the authored diagnostic owner. -->`n    <Button`n        x:Name=`"Action`"`n        Click=`"OnAction`" />`n</UserControl>`n"
    $validCode="using System.Windows;`nusing System.Windows.Controls;`nnamespace NativeDiagnosticSmoke;`npublic partial class View : UserControl`n{`n    public View() => InitializeComponent();`n    private void OnAction(object sender, RoutedEventArgs args) { }`n}`n"
    [IO.File]::WriteAllText($view,$validXaml,[Text.UTF8Encoding]::new($true));[IO.File]::WriteAllText($codebehind,$validCode,[Text.UTF8Encoding]::new($false))
    $result.InitialSources=@(Snapshot-Files @($view,$codebehind))
    $restore=Invoke-DotNet 'restore' @('msbuild',$project,'-t:Restore','-m:1','-nr:false','-verbosity:minimal','-p:Configuration=Release','-p:TargetFramework=net10.0-windows',"-p:ArtifactsPath=$artifacts",'-p:UseArtifactsOutput=true',"-p:WxsgPackageVersion=$version","-p:WxsgPackageId=$packageId","-p:RestorePackagesPath=$packages","-p:RestoreConfigFile=$config","-p:RestoreSources=$feed",'-p:RestoreFallbackFolders=','-p:RestoreAdditionalProjectFallbackFolders=','-p:RestoreAdditionalProjectSources=','-p:NuGetAudit=false')
    $result.Restore=$restore;if($restore.ExitCode -ne 0){throw 'Fixture restore failed.'}
    $stock=Build-Route '01-stock' $false;$phase=Add-Phase '01-stock' $stock;Assert-Success $stock $false 'restore';$phase.Passed=$true;Save-Receipt
    $mapped=Build-Route '02-mapped' $true;$phase=Add-Phase '02-mapped' $mapped;Assert-Success $mapped $true 'map'
    if($stock.Generated.PhysicalLines -ne $mapped.Generated.PhysicalLines){throw 'Mapping changed generated C# physical line count.'};    Assert-Same $stock.Generated.Code $mapped.Generated.Code 'Mapping changed generated C# code.';Assert-Same $stock.Baml $mapped.Baml 'Mapping changed compiled BAML.';Assert-Same $stock.Pages $mapped.Pages 'Mapping changed prepared Page identity.'
    $phase.Checks=[pscustomobject]@{CodeExact=$true;BamlExact=$true;PreparedIdentityExact=$true;RawAuthoredPdbChecksum=$mapped.Checksum};$phase.Passed=$true;$result.FixtureBamlCompiled=$true;Save-Receipt
    $reuse=Build-Route '03-unchanged' $true;$phase=Add-Phase '03-unchanged' $reuse;Assert-Success $reuse $true 'reuse';Assert-Same $mapped.Generated.Files $reuse.Generated.Files 'Unchanged mapping rewrote SDK-generated source bytes or timestamps.';$phase.Passed=$true;Save-Receipt
    $authoredBeforeTimeout=(Get-FileHash -LiteralPath $view).Hash
    $timedOut=Build-Route '03a-timeout' $true -SkipAuthoredChecksum $true -TimeoutCompiler $timeoutCompiler
    $authoredAfterTimeout=(Get-FileHash -LiteralPath $view).Hash
    if($authoredAfterTimeout -ceq $authoredBeforeTimeout -or [IO.File]::ReadAllText($view) -cne $validXaml.Replace('design anchor','design update')){
        throw 'The mapping helper did not save the expected design-only edit after taking its authored snapshot.'
    }
    $phase=Add-Phase '03a-timeout' $timedOut
    $warnings=@($timedOut.Events.Diagnostics|Where-Object Code -eq 'TX0311')
    if($timedOut.Build.ExitCode -ne 0 -or @($timedOut.Events.Diagnostics|Where-Object Severity -eq 'Error').Count -ne 0 -or
       $warnings.Count -ne 1 -or $warnings[0].Severity -cne 'Warning' -or $warnings[0].Task -notmatch '(?:^|\.)WxsgMapNativeCSharp$' -or
       $warnings[0].Message -notmatch "did not finish within $mappingTimeoutSeconds seconds" -or
       $timedOut.Properties._WxsgCSharpLineHelperInvoked -ne 'true' -or $timedOut.Properties._WxsgCSharpLineMappingSkipped -ne 'true'){
        throw 'A real mapping timeout must warn once and leave the project build successful.'
    }
    $started=[IO.File]::ReadAllText($timeoutMarker)
    if($started -cne (Get-FileHash -LiteralPath $reuse.Generated.SnapshotPath).Hash){
        throw 'The helper did not receive the previously mapped generated C# file.'
    }
    if($timedOut.Generated.LineMarkers -ne 0 -or $timedOut.Generated.Stamps -ne 0 -or
       (Get-FileHash -LiteralPath $timedOut.Generated.SnapshotPath).Hash -cne (Get-FileHash -LiteralPath $stock.Generated.SnapshotPath).Hash -or
       $null -ne (Read-AuthoredChecksum $true)){
        throw 'A timed-out helper must restore pristine stock-generated C# and use stock diagnostic locations.'
    }
    Assert-Same $stock.Baml $timedOut.Baml 'A mapping timeout changed compiled BAML.'
    Assert-Same $reuse.Pages $timedOut.Pages 'A mapping timeout changed prepared Page identity.'
    $timedOut.Passed=$true
    $phase.Checks=[pscustomobject]@{Warning=$warnings[0].Code;TimeoutSeconds=$mappingTimeoutSeconds;PriorMappedInputSHA256=$started;StockSourceExact=$true
        AuthoredChecksumAbsent=$true;AuthoredBefore=$authoredBeforeTimeout;AuthoredAfter=$authoredAfterTimeout}
    $phase.Passed=$true;Save-Receipt

    $recovered=Build-Route '03b-timeout-recovery' $true
    $phase=Add-Phase '03b-timeout-recovery' $recovered;Assert-Success $recovered $true 'map'
    if(@($recovered.Events.Diagnostics|Where-Object Code -eq 'TX0311').Count -ne 0 -or
       $recovered.Checksum.SHA256 -cne $authoredAfterTimeout){
        throw 'A retry after the timeout did not map the saved authored bytes.'
    }
    Assert-Same $mapped.Generated.Code $recovered.Generated.Code 'Recovering line mapping changed generated C# code.'
    Assert-Same $stock.Baml $recovered.Baml 'Recovering line mapping changed compiled BAML.'
    Assert-Same $reuse.Pages $recovered.Pages 'Recovering line mapping changed prepared Page identity.'
    $phase.Checks=[pscustomobject]@{MapRecovered=$true;RawAuthoredPdbChecksum=$recovered.Checksum}
    $phase.Passed=$true;Save-Receipt

    $disabled=Build-Route '04-disabled' $false;$phase=Add-Phase '04-disabled' $disabled;Assert-Success $disabled $false 'restore'
    if((Get-FileHash -LiteralPath $disabled.Generated.SnapshotPath).Hash -cne (Get-FileHash -LiteralPath $stock.Generated.SnapshotPath).Hash){throw 'Disabling mapping did not restore byte-exact pristine SDK directives.'};$phase.Passed=$true;Save-Receipt
    $enabled=Build-Route '05-reenabled' $true;$phase=Add-Phase '05-reenabled' $enabled;Assert-Success $enabled $true 'map';Assert-Same $mapped.Generated.Code $enabled.Generated.Code 'Re-enabling changed code.';$phase.Passed=$true;Save-Receipt
    # Preparation preserves ordinary layout. Insert the newline in a design element that is stripped.
    $oldSpan=Event-Span 'OnAction';$movedXaml=$validXaml.Replace('design anchor',"design`nanchor")
    [IO.File]::WriteAllText($view,$movedXaml,[Text.UTF8Encoding]::new($true));$movedSpan=Event-Span 'OnAction'
    if($movedSpan.Line -ne $oldSpan.Line+1 -or $movedSpan.RawSHA256 -ceq $oldSpan.RawSHA256){throw 'Authored-only location probe did not change line and raw bytes.'}
    $moved=Build-Route '06-authored-line-moved' $true;$phase=Add-Phase '06-authored-line-moved' $moved;Assert-Success $moved $true 'map'
    Assert-Same $enabled.Pages $moved.Pages 'Authored whitespace changed prepared bytes, paths or timestamps.';Assert-Same $enabled.Generated.Code $moved.Generated.Code 'Moving the authored event changed generated C# code.'
    $text=[IO.File]::ReadAllText($moved.Generated.SnapshotPath)
    if($text -notmatch ('#line\s+\('+ $movedSpan.Line+',\s*'+$movedSpan.Column+'\)') -or $moved.Checksum.SHA256 -ceq $enabled.Checksum.SHA256){throw 'Identical prepared text retained stale authored coordinates/checksum.'}
    $phase.Checks=[pscustomobject]@{Before=$oldSpan;After=$movedSpan;PreparedIdentityExact=$true;ChecksumUpdated=$true};$phase.Passed=$true;Save-Receipt
    $regenerated=Build-Route '07-stock-regeneration' $false $true;$phase=Add-Phase '07-stock-regeneration' $regenerated;Assert-Success $regenerated $false 'restore'
    if((Get-FileHash -LiteralPath $regenerated.Generated.SnapshotPath).Hash -cne (Get-FileHash -LiteralPath $stock.Generated.SnapshotPath).Hash){throw 'Stock SDK regeneration did not produce pristine original directives.'};$phase.Passed=$true;Save-Receipt
    $reapplied=Build-Route '08-reapply' $true;$phase=Add-Phase '08-reapply' $reapplied;Assert-Success $reapplied $true 'map';Assert-Same $moved.Generated.Code $reapplied.Generated.Code 'Reapplying after regeneration changed code.';$phase.Passed=$true;Save-Receipt
    [IO.File]::WriteAllText($view,$movedXaml.Replace('Click="OnAction"','Click="MissingHandler"'),[Text.UTF8Encoding]::new($true))
    Check-ErrorPair '09-missing-handler' 'CS1061' 'MissingHandler' $false
    [IO.File]::WriteAllText($view,$movedXaml,[Text.UTF8Encoding]::new($true));[IO.File]::WriteAllText($codebehind,$validCode.Replace('object sender, RoutedEventArgs args','object sender'),[Text.UTF8Encoding]::new($false))
    Check-ErrorPair '10-wrong-signature' 'CS0123' 'OnAction' $true
    $unnamedXaml=$validXaml.Replace("        x:Name=`"Action`"`n",'').Replace('Click="OnAction"','Click="On&#65;ction"')
    if($unnamedXaml.Contains('x:Name="Action"') -or -not $unnamedXaml.Contains('Click="On&#65;ction"')){throw 'Cache-only fixture requires an unnamed button and lossy entity-spelled handler.'}
    [IO.File]::WriteAllText($view,$unnamedXaml,[Text.UTF8Encoding]::new($true));[IO.File]::WriteAllText($codebehind,$validCode,[Text.UTF8Encoding]::new($false))
    $unnamedStock=Build-Route '11-unnamed-stock' $false;$phase=Add-Phase '11-unnamed-stock' $unnamedStock;Assert-Success $unnamedStock $false 'restore'
    if($unnamedStock.Generated.AuthoredChecksumPragmas -ne 0 -or $null -ne (Read-AuthoredChecksum $true)){throw 'Pristine unnamed fixture retained authored checksum metadata.'};$phase.Passed=$true;Save-Receipt
    $cacheOnly=Build-Route '12-cache-only-mapped' $true $false $true;$phase=Add-Phase '12-cache-only-mapped' $cacheOnly;Assert-Success $cacheOnly $true 'map' $true
    if($unnamedStock.Generated.PhysicalLines -ne $cacheOnly.Generated.PhysicalLines){throw 'Cache-only stamping changed generated C# physical line count.'}
    Assert-Same $unnamedStock.Generated.Code $cacheOnly.Generated.Code 'Cache-only stamping changed generated C# code.';Assert-Same $unnamedStock.Baml $cacheOnly.Baml 'Cache-only stamping changed compiled BAML.';Assert-Same $unnamedStock.Pages $cacheOnly.Pages 'Cache-only stamping changed prepared Page identity.'
    $phase.Checks=[pscustomobject]@{CodeExact=$true;BamlExact=$true;PhysicalLinesExact=$true;PreparedIdentityExact=$true;LineMarkers=0;CommentStamps=1;AuthoredChecksumAbsent=$true};$phase.Passed=$true;Save-Receipt
    $cacheReuse=Build-Route '13-cache-only-unchanged' $true $false $true;$phase=Add-Phase '13-cache-only-unchanged' $cacheReuse;Assert-Success $cacheReuse $true 'reuse' $true
    Assert-Same $cacheOnly.Generated.Files $cacheReuse.Generated.Files 'Unchanged cache-only mapping rewrote generated bytes or timestamps.';Assert-Same $unnamedStock.Generated.Code $cacheReuse.Generated.Code 'Cache-only reuse changed generated C# code.';Assert-Same $unnamedStock.Baml $cacheReuse.Baml 'Cache-only reuse changed compiled BAML.'
    if($unnamedStock.Generated.PhysicalLines -ne $cacheReuse.Generated.PhysicalLines){throw 'Cache-only reuse changed generated C# physical line count.'};$phase.Passed=$true;Save-Receipt
    $cacheDisabled=Build-Route '14-cache-only-disabled' $false;$phase=Add-Phase '14-cache-only-disabled' $cacheDisabled;Assert-Success $cacheDisabled $false 'restore'
    if((Get-FileHash -LiteralPath $cacheDisabled.Generated.SnapshotPath).Hash -cne (Get-FileHash -LiteralPath $unnamedStock.Generated.SnapshotPath).Hash){throw 'Disabling cache-only mapping did not restore byte-exact pristine unnamed generated C#.'}
    Assert-Same $unnamedStock.Generated.Code $cacheDisabled.Generated.Code 'Cache-only restoration changed generated C# code.';Assert-Same $unnamedStock.Baml $cacheDisabled.Baml 'Cache-only restoration changed compiled BAML.'
    if($unnamedStock.Generated.PhysicalLines -ne $cacheDisabled.Generated.PhysicalLines){throw 'Cache-only restoration changed generated C# physical line count.'};$phase.Passed=$true;Save-Receipt
    [IO.File]::WriteAllText($view,$validXaml,[Text.UTF8Encoding]::new($true));[IO.File]::WriteAllText($codebehind,$validCode,[Text.UTF8Encoding]::new($false))
    $namedAgain=Build-Route '15-named-mapping-restored' $true;$phase=Add-Phase '15-named-mapping-restored' $namedAgain;Assert-Success $namedAgain $true 'map'
    Assert-Same $mapped.Generated.Code $namedAgain.Generated.Code 'Restoring the named fixture changed its generated C# code.';Assert-Same $stock.Baml $namedAgain.Baml 'Restoring named mapping changed its compiled BAML.'
    if($stock.Generated.PhysicalLines -ne $namedAgain.Generated.PhysicalLines){throw 'Restoring named mapping changed generated C# physical line count.'}
    $phase.Checks=[pscustomobject]@{NamedMappingRecovered=$true;LineMarkers=1;Stamps=1;CodeExact=$true;BamlExact=$true;PhysicalLinesExact=$true;RawAuthoredPdbChecksum=$namedAgain.Checksum};$phase.Passed=$true;Save-Receipt
    $multiXaml="<UserControl`n    x:Class=`"NativeDiagnosticSmoke.View`">`n    <StackPanel>`n        <Button`n            Click=`"OnAction`" />`n        <Menu>`n            <MenuItem Header=`"Item`"`n                Click=`"OnMenu`" />`n        </Menu>`n    </StackPanel>`n</UserControl>`n"
    $multiCode=$validCode.Replace('    private void OnAction(object sender, RoutedEventArgs args) { }',"    private void OnAction(object sender, RoutedEventArgs args) { }`n    private void OnMenu(object sender, RoutedEventArgs args) { }")
    [IO.File]::WriteAllText($view,$multiXaml,[Text.UTF8Encoding]::new($true));[IO.File]::WriteAllText($codebehind,$multiCode,[Text.UTF8Encoding]::new($false))
    $phase=Add-Phase '16-unnamed-button-menu' @();$multiStock=Build-Route '16-unnamed-button-menu-stock' $false;$phase.Builds+=@($multiStock);Save-Receipt;Assert-Success $multiStock $false 'restore'
    $multiMapped=Build-Route '16-unnamed-button-menu-mapped' $true;$phase.Builds+=@($multiMapped);Save-Receipt;Assert-Success $multiMapped $true 'map' $false 2
    Assert-Same $multiStock.Generated.Code $multiMapped.Generated.Code 'Unnamed Button/MenuItem mapping changed generated C# code.';Assert-Same $multiStock.Baml $multiMapped.Baml 'Unnamed Button/MenuItem mapping changed compiled BAML.';Assert-Same $multiStock.Pages $multiMapped.Pages 'Unnamed Button/MenuItem mapping changed prepared Page identity.'
    if($multiStock.Generated.PhysicalLines -ne $multiMapped.Generated.PhysicalLines){throw 'Unnamed Button/MenuItem mapping changed generated C# physical line count.'}
    $phase.Checks=[pscustomobject]@{LineMarkers=2;Stamps=1;CodeExact=$true;BamlExact=$true;PhysicalLinesExact=$true;PreparedIdentityExact=$true;RawAuthoredPdbChecksum=$multiMapped.Checksum};$phase.Passed=$true;Save-Receipt
    [IO.File]::WriteAllText($view,$multiXaml.Replace('Click="OnAction"','Click="MissingButtonHandler"'),[Text.UTF8Encoding]::new($true))
    Check-ErrorPair '17-unnamed-button-missing-handler' 'CS1061' 'MissingButtonHandler' $false 2
    [IO.File]::WriteAllText($view,$multiXaml,[Text.UTF8Encoding]::new($true));[IO.File]::WriteAllText($codebehind,$multiCode.Replace('private void OnMenu(object sender, RoutedEventArgs args)','private void OnMenu(object sender)'),[Text.UTF8Encoding]::new($false))
    Check-ErrorPair '18-unnamed-menu-wrong-signature' 'CS0123' 'OnMenu' $true 2
    # Change the authored checksum without changing the prepared markup.
    [IO.File]::WriteAllText($view, $validXaml, [Text.UTF8Encoding]::new($true))
    [IO.File]::WriteAllText($codebehind, $validCode)
    [IO.File]::WriteAllText((Join-Path $source 'Sibling.xaml'), $validXaml.Replace('NativeDiagnosticSmoke.View','NativeDiagnosticSmoke.Sibling'))
    [IO.File]::WriteAllText((Join-Path $source 'Sibling.xaml.cs'), $validCode.Replace('View','Sibling'))
    $projectXml = [xml][IO.File]::ReadAllText($project)
    $page = $projectXml.CreateElement('Page')
    $page.SetAttribute('Include','Sibling.xaml')
    $page.SetAttribute('TypedXamlCompile','true')
    [void]$projectXml.SelectSingleNode('/Project/ItemGroup[Page]').AppendChild($page)
    $projectXml.Save($project)
    $pair = Build-Route '19-pair' $true -MultipleViews
    [IO.File]::WriteAllText($view, $validXaml.Replace('design anchor','new design anchor'), [Text.UTF8Encoding]::new($true))
    $edited = Build-Route '19-one-edit' $true -MultipleViews
    $phase = Add-Phase '19-independent-mappings' @($pair,$edited)
    Assert-Same $pair.Generated.Sibling $edited.Generated.Sibling 'Editing one view rewrote its unchanged sibling.'
    if ($pair.Generated.View.SHA256 -ceq $edited.Generated.View.SHA256 -or
        $edited.TaskMessages.Count -ne 1 -or $edited.TaskMessages[0] -notmatch 'updated 1 generated files') {
        throw 'Expected only the edited view to receive a new event mapping.'
    }
    $phase.Passed=$true
    if($result.Phases.Count -ne 21){throw 'Expected twenty-one line mapping phases.'}
    $result.Passed=@($result.Phases|Where-Object{-not $_.Passed}).Count -eq 0
}catch{$result.Failure=$_.Exception.Message;throw}
finally{
    try{if($protected){$after=@(Snapshot-Files $protectedPaths);$result.ProtectedInputsUnchanged=(($protected|ConvertTo-Json -Depth 5 -Compress) -ceq ($after|ConvertTo-Json -Depth 5 -Compress));if(-not $result.ProtectedInputsUnchanged){$result.Passed=$false}}}
    finally{try{Save-Receipt}finally{Pop-Location;foreach($name in $environmentNames){[Environment]::SetEnvironmentVariable($name,$previous[$name],'Process')}}}
}
if(-not $result.Passed){throw 'Native C# line-map gate failed; inspect result.json and per-build events.'}
Write-Host "All $($result.Phases.Count) Native C# mapping phases passed for BAML, compiler diagnostics and PDBs."
