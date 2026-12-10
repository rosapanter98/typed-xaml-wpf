#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$DodbmsRepository,
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'The DODBMS WPF release gate requires Windows.' }
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')

if (-not [IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$requestedRoot = (Resolve-Path -LiteralPath $DodbmsRepository).ProviderPath
$prefix = & git -C $requestedRoot rev-parse --show-prefix
if ($LASTEXITCODE -or $prefix) { throw 'DodbmsRepository must be the repository root.' }
$gitRoot = & git -C $requestedRoot rev-parse --show-toplevel
if ($LASTEXITCODE -or !$gitRoot) { throw 'Cannot resolve the DODBMS worktree.' }
# Git reports the physical worktree for directory junctions such as a Codex checkout.
$repository = [IO.Path]::GetFullPath($gitRoot.Trim())
$revision = (& git -C $repository rev-parse --verify HEAD).Trim()
if ($LASTEXITCODE -or $revision -cnotmatch '^[0-9a-f]{40,64}$') { throw 'Cannot resolve the DODBMS revision.' }
foreach ($root in $requestedRoot, $repository) {
    if ($OutputRoot.StartsWith($root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Place the disposable pilot outside the DODBMS repository.'
    }
}

$receipt = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if ($receipt.Passed -ne $true -or $receipt.Published -ne $false -or
    $receipt.SmokeResult -cne 'Native package smoke: 12 checks passed.') {
    throw 'VerificationRoot must contain a successful local Test-Native.ps1 result.'
}
$packageId = Get-WxsgVerifiedPackageId $receipt
$packageVersion = [string]$receipt.PackageVersion
if ($packageVersion -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid verified package version.' }
$archive = [IO.Path]::GetFullPath([string]$receipt.PackagePath)
$packageHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
if ($packageHash -cne $receipt.PackageSHA256) { throw 'The verified package archive hash changed.' }

$source = Join-Path $OutputRoot 'source'
$temp = Join-Path $OutputRoot 'tmp'
$feed = Join-Path $OutputRoot 'feed'
$artifacts = Join-Path $OutputRoot 'outputs'
$logs = Join-Path $OutputRoot 'logs'
foreach ($directory in $source, $temp, $feed, $logs) {
    [void][IO.Directory]::CreateDirectory($directory)
}
Copy-Item -LiteralPath $archive -Destination $feed
$snapshot = Join-Path $OutputRoot 'dodbms-source.zip'
$paths = @(
    'global.json', 'Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props',
    'src/Tools/DODBMS.Docking.Sandbox', 'src/Shared/DODBMS.Docking.Wpf', 'src/Shared/DODBMS.Common.WPF',
    'src/Shared/DODBMS.Common', 'src/Shared/DODBMS.CoordinateSystem', 'src/Shared/Wpf'
)
& git -C $repository archive --format=zip "--output=$snapshot" $revision -- @paths
if ($LASTEXITCODE) { throw 'Cannot export the tracked DODBMS pilot sources.' }
Expand-Archive -LiteralPath $snapshot -DestinationPath $source
Remove-Item -LiteralPath $snapshot -Force

function Replace-Once([string]$Text, [string]$Old, [string]$New) {
    $index = $Text.IndexOf($Old, [StringComparison]::Ordinal)
    if ($index -lt 0 -or $Text.IndexOf($Old, $index + $Old.Length, [StringComparison]::Ordinal) -ge 0) {
        throw 'The pinned pilot source does not have the expected single edit point.'
    }
    $Text.Remove($index, $Old.Length).Insert($index, $New)
}
function Add-Item([string]$Path, [string]$Element, [hashtable]$Attributes) {
    $document = [xml](Get-Content -LiteralPath $Path -Raw)
    $group = $document.CreateElement('ItemGroup')
    $item = $document.CreateElement($Element)
    foreach ($attribute in $Attributes.GetEnumerator()) { $item.SetAttribute($attribute.Key, $attribute.Value) }
    [void]$group.AppendChild($item)
    [void]$document.DocumentElement.AppendChild($group)
    $document.Save($Path)
}

$projectRoot = Join-Path $source 'src/Tools/DODBMS.Docking.Sandbox'
$project = Join-Path $projectRoot 'DODBMS.Docking.Sandbox.csproj'
$view = Join-Path $projectRoot 'MainWindow.xaml'
$app = Join-Path $projectRoot 'App.xaml.cs'
$stockBinding = 'Command="{Binding ToggleVideoCommand}"'
$compiledBinding = 'Command="{tx:Bind ToggleVideoCommand}"'
$caption = 'Title="DODBMS flexible workspace sandbox"'
$editedTitle = 'DODBMS flexible workspace sandbox (pilot edit)'
$editedCaption = 'Title="' + $editedTitle + '"'
$probeNames = Replace-Once ([IO.File]::ReadAllText($view)) 'AutomationProperties.AutomationId="ToggleVideo"' (
    'x:Name="PilotVideoMenu" Tag="{StaticResource PilotAccent}" AutomationProperties.AutomationId="ToggleVideo"')
@"
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <SolidColorBrush x:Key="PilotAccent" Color="SteelBlue" />
</ResourceDictionary>
"@ | Set-Content -LiteralPath (Join-Path $projectRoot 'PilotAccent.xaml')
$appMarkup = Join-Path $projectRoot 'App.xaml'
$mergedEnd = '</ResourceDictionary.MergedDictionaries>'
$appText = Replace-Once ([IO.File]::ReadAllText($appMarkup)) $mergedEnd (
    '<ResourceDictionary Source="PilotAccent.xaml" />' + $mergedEnd)
[IO.File]::WriteAllText($appMarkup, $appText)
$probe = @"
        var window = _services.GetRequiredService<MainWindow>();
        if (window.Title != "$editedTitle")
            throw new InvalidOperationException("The pilot did not load the edited title from WPF markup.");
        var menu = window.FindName("PilotVideoMenu") as System.Windows.Controls.MenuItem
            ?? throw new InvalidOperationException("The real Video menu was not created.");
        if (menu.Tag is not System.Windows.Media.SolidColorBrush accent ||
            accent.Color != System.Windows.Media.Colors.SteelBlue)
            throw new InvalidOperationException("The Video menu did not load the brush from the ordinary merged dictionary.");
        var model = _services.GetRequiredService<WorkspaceViewModel>();
        Pump();
        var binding = System.Windows.Data.BindingOperations.GetBinding(menu, System.Windows.Controls.MenuItem.CommandProperty);
        var expectedPath = System.Environment.GetEnvironmentVariable("TYPED_XAML_PILOT_MODE") == "Native"
            ? "(0)" : "ToggleVideoCommand";
        if (binding?.Path.Path != expectedPath || !ReferenceEquals(menu.Command, model.ToggleVideoCommand) ||
            !menu.IsChecked || !model.IsVideoOpen)
            throw new InvalidOperationException("The Video menu did not bind to its generated Toolkit command.");
        var command = menu.Command ?? throw new InvalidOperationException("The Video menu has no command.");
        command.Execute(null);
        Pump();
        if (menu.IsChecked || model.IsVideoOpen)
            throw new InvalidOperationException("The compiled or stock command did not update the real docking workspace.");
        command.Execute(null);
        Pump();
        if (!menu.IsChecked || !model.IsVideoOpen)
            throw new InvalidOperationException("The Video menu failed to track the reopened document.");

        static void Pump() => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
            static () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);

        var templateKey = new DataTemplateKey(typeof(SurveyNavigatorPaneViewModel));
        var navigatorTemplate = window.TryFindResource(templateKey) as DataTemplate
            ?? throw new InvalidOperationException("The navigator DataTemplate was not loaded by its WPF type key.");
        var navigator = (System.Windows.Controls.Grid)navigatorTemplate.LoadContent();
        var sections = navigator.Children.OfType<System.Windows.Controls.ListBox>().Single();
        sections.DataContext = model.SurveyNavigator;
        Pump();
        if (!ReferenceEquals(sections.ItemsSource, model.SurveyNavigator.Sections) || sections.Items.Count == 0)
            throw new InvalidOperationException("The navigator ItemsSource did not bind to the actual model collection. " +
                $"Binding status={sections.GetBindingExpression(System.Windows.Controls.ItemsControl.ItemsSourceProperty)?.Status}, " +
                $"source type={sections.ItemsSource?.GetType().Name}, expected item count={model.SurveyNavigator.Sections.Count}.");

        var row = (System.Windows.Controls.Grid)sections.ItemTemplate.LoadContent();
        var label = row.Children.OfType<System.Windows.Controls.StackPanel>().Single()
            .Children.OfType<System.Windows.Controls.TextBlock>().First();
        label.DataContext = sections.Items[0];
        Pump();
        var nameBinding = System.Windows.Data.BindingOperations.GetBinding(label, System.Windows.Controls.TextBlock.TextProperty);
        var expectedRowPath = expectedPath == "(0)" ? "(0)" : "Name";
        if (nameBinding?.Path.Path != expectedRowPath || label.Text != model.SurveyNavigator.Sections[0].Name)
            throw new InvalidOperationException("The inline row template did not resolve the existing item-name binding.");
        if (window.IsVisible || window.IsActive)
            throw new InvalidOperationException("The pilot window must stay hidden and inactive.");

        Shutdown(0);
"@
# The snapshot creates the real Window and its resources but never shows or activates it.
$appText = Replace-Once ([IO.File]::ReadAllText($app)) '        _services.GetRequiredService<MainWindow>().Show();' $probe
[IO.File]::WriteAllText($app, $appText)

$config = Join-Path $source 'NuGet.Config'
$escapedFeed = [Security.SecurityElement]::Escape($feed)
@"
<configuration>
    <packageSources>
        <clear />
        <add key="candidate" value="$escapedFeed" />
        <add key="public" value="https://api.nuget.org/v3/index.json" />
    </packageSources>
    <packageSourceMapping>
        <packageSource key="candidate">
            <package pattern="$packageId" />
        </packageSource>
        <packageSource key="public">
            <package pattern="*" />
        </packageSource>
    </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath $config

$common = @('-p:UseSharedCompilation=false', '-nr:false')
$measurements = [Collections.Generic.List[object]]::new()
$result = [ordered]@{
    DodbmsRevision = $revision
    Package = @{ Id = $packageId; Version = $packageVersion; SHA256 = $packageHash }
    DotNetSdk = $null
    Measurements = $measurements
    Passed = $false
}
function Invoke-DotNet([string]$Step, [string[]]$Arguments, [switch]$Timed) {
    $log = Join-Path $logs "$Step.log"
    $timer = [Diagnostics.Stopwatch]::StartNew()
    & dotnet @Arguments *> $log
    $code = $LASTEXITCODE
    $timer.Stop()
    if ($code -ne 0) {
        Get-Content -LiteralPath $log -Tail 22 | Write-Host
        throw "$Step failed with exit code $code. See $log"
    }
    if ($Timed) {
        $measurements.Add([pscustomobject]@{ Step = $Step; ElapsedMilliseconds = $timer.Elapsed.TotalMilliseconds })
        Write-Host ('{0} {1:N1} ms' -f $Step, $timer.Elapsed.TotalMilliseconds)
    }
}

$envNames = @('TEMP','TMP','DOTNET_CLI_HOME','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH',
    'DOTNET_GENERATE_ASPNET_CERTIFICATE','DOTNET_CLI_TELEMETRY_OPTOUT','DOTNET_NOLOGO',
    'NUGET_PACKAGES','NUGET_SCRATCH','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH',
    'TYPED_XAML_PILOT_MODE')
$saved = @{}
foreach ($name in $envNames) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
Push-Location $source
try {
    $env:TEMP = $temp
    $env:TMP = $temp
    $env:DOTNET_CLI_HOME = Join-Path $OutputRoot 'cli'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = 'true'
    $env:DOTNET_NOLOGO = 'true'
    $env:NUGET_PACKAGES = Join-Path $OutputRoot 'packages'
    $env:NUGET_SCRATCH = Join-Path $OutputRoot 'nuget-scratch'
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $OutputRoot 'http-cache'
    $env:NUGET_PLUGINS_CACHE_PATH = Join-Path $OutputRoot 'plugin-cache'
    $dll = Join-Path $artifacts 'bin/DODBMS.Docking.Sandbox/release/DODBMS.Docking.Sandbox.dll'
    Invoke-DotNet 'sdk' @('--version')
    $result.DotNetSdk = (Get-Content -LiteralPath (Join-Path $logs 'sdk.log') -Raw).Trim()

    foreach ($mode in 'Stock', 'Native') {
        $text = $probeNames
        if ($mode -eq 'Native') {
            Add-Item (Join-Path $source 'Directory.Packages.props') 'PackageVersion' @{
                Include = $packageId; Version = $packageVersion
            }
            Add-Item $project 'PackageReference' @{ Include = $packageId }
            $text = Replace-Once $text $stockBinding $compiledBinding
            $text = Replace-Once $text 'Tag="{StaticResource PilotAccent}"' 'Tag="{tx:Resource PilotAccent}"'
            $text = Replace-Once $text 'ItemsSource="{Binding Sections}"' 'ItemsSource="{tx:Bind Sections}"'
            $text = Replace-Once $text 'Text="{Binding Name}" FontWeight="SemiBold"' (
                'Text="{tx:Bind Name, Mode=OneTime}" FontWeight="SemiBold"')
            $text = Replace-Once $text '<Window x:Class=' (
                '<Window xmlns:tx="urn:typed-xaml" x:DataType="vm:WorkspaceViewModel" x:Class=')
        }
        [IO.File]::WriteAllText($view, $text)
        Invoke-DotNet "$mode-restore" (@('restore', $project, '--configfile', $config,
            "--artifacts-path", $artifacts, '-v:quiet') + $common)
        if ($mode -eq 'Native') {
            $id = $packageId.ToLowerInvariant()
            $version = $packageVersion.ToLowerInvariant()
            $restored = Join-Path $env:NUGET_PACKAGES "$id/$version/$id.$version.nupkg"
            if ((Get-FileHash -LiteralPath $restored -Algorithm SHA256).Hash -cne $packageHash) {
                throw 'The restored Typed XAML package differs from the verified archive.'
            }
        }
        Invoke-DotNet "$mode-reset" (@('clean', $project, '-c', 'Release', "--artifacts-path", $artifacts, '-v:quiet') + $common)
        $build = @('build', $project, '-c', 'Release', '--no-restore', '--disable-build-servers',
            "--artifacts-path", $artifacts, '-v:quiet') + $common
        Invoke-DotNet "$mode-Clean" $build -Timed
        $nativeRoot = Join-Path $artifacts 'obj/DODBMS.Docking.Sandbox/release/wxsg'
        $firstPublication = if ($mode -eq 'Native') { Read-WxsgPublication $nativeRoot }
        [IO.File]::WriteAllText($view, (Replace-Once $text $caption $editedCaption))
        Invoke-DotNet "$mode-EditOneXaml" $build -Timed
        $editedPublication = if ($mode -eq 'Native') { Read-WxsgPublication $nativeRoot }
        Invoke-DotNet "$mode-NoOp" $build -Timed
        $env:TYPED_XAML_PILOT_MODE = $mode
        $layout = Join-Path $OutputRoot "$mode-layout.json"
        Invoke-DotNet "$mode-smoke" @($dll, '--layout-file', $layout)
        if ($mode -eq 'Native') {
            $appOutput = Split-Path -Parent $dll
            $toolAssemblies = @(Get-ChildItem -LiteralPath $appOutput -Recurse -File -Filter '*.dll' |
                Where-Object Name -Match '^(TypedXaml|XamlToCSharpGenerator)\..+\.dll$')
            $depsPath = [IO.Path]::ChangeExtension($dll, '.deps.json')
            $deps = Get-Content -LiteralPath $depsPath -Raw | ConvertFrom-Json -AsHashtable
            $toolDependencyPattern = '^(?:' + [regex]::Escape($packageId) + '|XamlToCSharpGenerator(?:\.[^/]+)?)/'
            $toolDependencies = @($deps.libraries.Keys | Where-Object { $_ -match $toolDependencyPattern })
            $result.AddedToolAssemblies = $toolAssemblies.Count
            $result.ToolingRuntimeDependencies = $toolDependencies.Count
            if ($toolAssemblies.Count -ne 0) {
                throw "Typed XAML tooling leaked into the DODBMS runtime output: $($toolAssemblies.FullName -join ', ')"
            }
            if ($toolDependencies.Count -ne 0) {
                throw "Typed XAML tooling dependencies in $($depsPath): $($toolDependencies -join ', ')"
            }
            if (Select-String -LiteralPath (Join-Path $logs 'Native-Clean.log') -Pattern 'TX0228.*PilotAccent' -Quiet) {
                throw 'The probe resource must be verified from the ordinary merged Page at build time.'
            }
            $publication = Read-WxsgPublication $nativeRoot
            if ($firstPublication.InputSignature -ceq $editedPublication.InputSignature -or
                $editedPublication.InputSignature -cne $publication.InputSignature -or
                $editedPublication.ManifestPath -cne $publication.ManifestPath -or
                $editedPublication.RecordPaths.Count -ne $publication.RecordPaths.Count) {
                throw 'The XAML edit must publish a new signature and the no-op build must retain that publication.'
            }
            $result.NativePublication = @{
                CleanSignature = $firstPublication.InputSignature
                EditSignature = $editedPublication.InputSignature
                NoOpRetained = $true
            }
            if ($publication.Document.SelectNodes('/NativeOutputs/Page').Count -ne 1 -or
                $publication.Document.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]").Count -ne 1) {
                throw 'The candidate must prepare the opted-in real view and generate its binding factory.'
            }
        }
    }
    $result.Passed = $true
} catch {
    $result.Failure = $_.Exception.Message
    throw
} finally {
    $result | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    Pop-Location
    foreach ($name in $envNames) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}
