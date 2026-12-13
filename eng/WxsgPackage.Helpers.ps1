#requires -Version 7.0

function Get-WxsgVerifiedPackageId($Receipt) {
    $packageId = [string]$Receipt.PackageId
    if (-not $packageId) {
        # Receipts from the original package name did not record an ID.
        return 'XamlToCSharpGenerator.Generator.WPF'
    }
    if ($packageId -notmatch '^[A-Za-z0-9][A-Za-z0-9_.-]*$') {
        throw 'Invalid package ID in the verification receipt.'
    }
    return $packageId
}
# Set the framework before restore. A TargetFramework command-line override can
# leave the assets file targeting the checked-in fixture's original framework.
function Copy-WpfFixtureProject([string]$Source, [string]$Destination, [string]$TargetFramework) {
    [xml]$fixture = Get-Content -LiteralPath $Source -Raw
    $fixture.Project.PropertyGroup.TargetFramework = $TargetFramework
    $fixture.Save($Destination)
}

function Write-WpfConsumerConfig([string]$Path, [string]$Feed, [string]$PackageId, [string[]]$ExternalPackages) {
    # Never fall back to a published Typed XAML version when testing a local archive.
    [xml]$config = @'
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
  <packageSourceMapping>
    <clear />
    <packageSource key="candidate"><package pattern="" /></packageSource>
    <packageSource key="nuget.org" />
  </packageSourceMapping>
</configuration>
'@
    $config.configuration.packageSources.add[0].SetAttribute('value', $Feed)
    $sources = $config.configuration.packageSourceMapping.packageSource
    $sources[0].package.SetAttribute('pattern', $PackageId)
    foreach ($pattern in $ExternalPackages) {
        $package = $config.CreateElement('package')
        $package.SetAttribute('pattern', $pattern)
        [void]$sources[1].AppendChild($package)
    }
    $config.Save($Path)
}

function Get-WpfBenchmarkMedian([double[]]$Values) {
    if ($Values.Count -eq 0) { throw 'The benchmark group has no measurements.' }
    $sorted = @($Values | Sort-Object)
    $middle = [int][Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2) { return $sorted[$middle] }
    return ($sorted[$middle - 1] + $sorted[$middle]) / 2
}
