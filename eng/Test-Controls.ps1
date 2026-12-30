#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerificationRoot,
    [Parameter(Mandatory)][string]$OutputRoot
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'WPF control tests require Windows.' }
if (-not [IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$receipt = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
if (!$receipt.Passed -or $receipt.PackageId -ne 'TypedXaml.Wpf' -or
    (Get-FileHash -LiteralPath $receipt.PackagePath).Hash -ne $receipt.PackageSHA256) {
    throw 'Run Test-Native.ps1 first and use the verified package without modifying it.'
}

$version = $receipt.PackageVersion
$feed = (New-Item -ItemType Directory -Path (Join-Path $OutputRoot feed)).FullName
Copy-Item -LiteralPath $receipt.PackagePath -Destination $feed
$previous = @{}
foreach ($key in @('NUGET_PACKAGES','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','TYPEDXAML_GALLERY')) {
    $previous[$key] = [Environment]::GetEnvironmentVariable($key)
}
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:NUGET_PACKAGES = Join-Path $OutputRoot packages
    $env:TYPEDXAML_GALLERY = Join-Path $OutputRoot images
    $common = @('-c','Release','--disable-build-servers','-p:UseSharedCompilation=false',
        "-p:RestoreSources=$feed",'-p:NuGetAudit=false',"-p:TypedXamlVersion=$version")
    # Use plain pack. The metadata walks must be able to revisit the same intermediate folder.
    dotnet pack src/TypedXaml.Wpf.Controls/TypedXaml.Wpf.Controls.csproj @common --artifacts-path "$OutputRoot/library" -o $feed "-p:Version=$version" "-p:PackageVersion=$version"
    if ($LASTEXITCODE) { throw 'Controls package failed.' }

    $archive = Join-Path $feed "TypedXaml.Wpf.Controls.$version.nupkg"
    $hash = (Get-FileHash -LiteralPath $archive).Hash
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $reader = [IO.StreamReader]::new($zip.GetEntry('TypedXaml.Wpf.Controls.nuspec').Open())
        try { $metadata = ([xml]$reader.ReadToEnd()).package.metadata }
        finally { $reader.Dispose() }
        $dependencies = @($metadata.dependencies.group.dependency)
        if ($metadata.id -cne 'TypedXaml.Wpf.Controls' -or $metadata.version -cne $version -or
            $dependencies.Count -ne 1 -or $dependencies[0].id -cne 'TypedXaml.Wpf' -or
            $dependencies[0].version -cne $version -or !$zip.GetEntry('README.md')) {
            throw 'Controls package identity, README or compiler dependency mismatch.'
        }
    }
    finally { $zip.Dispose() }

    $project = 'tests/ControlsSmoke/ControlsSmoke.csproj'
    dotnet build $project @common --artifacts-path "$OutputRoot/bad" -p:CheckInvalidField=true *> "$OutputRoot/invalid.log"
    if (!$LASTEXITCODE -or !(Select-String -LiteralPath "$OutputRoot/invalid.log" -Pattern "InvalidField.xaml.*error TX0215:.*Field.Bind.*Quantty.*Quantity" -Quiet) -or
        !(Select-String -LiteralPath "$OutputRoot/invalid.log" -Pattern "InvalidField.xaml.*error TX0215:.*Field.Bind 'Quantty'.*DraftModel.*Quantity" -Quiet) -or
        !(Select-String -LiteralPath "$OutputRoot/invalid.log" -Pattern "InvalidField.xaml.*error TX0215:.*Editor.For.*Quantty.*Quantity" -Quiet) -or
        !(Select-String -LiteralPath "$OutputRoot/invalid.log" -Pattern "InvalidField.xaml.*error TX0215:.*Duplicate Editor.For.*Quantity" -Quiet) -or
        !(Select-String -LiteralPath "$OutputRoot/invalid.log" -Pattern "InvalidField.xaml.*error TX0215:.*Duplicate Editor.For.*Unverified" -Quiet) -or
        !(Select-String -LiteralPath "$OutputRoot/invalid.log" -Pattern "InvalidField.xaml.*error TX0215:.*Editor.For.*single property" -Quiet) -or
        !(Select-String -LiteralPath "$OutputRoot/invalid.log" -Pattern "InvalidField.xaml.*error TX0215:.*Field.Bind.*dotted property" -Quiet)) {
        throw "Expected Field.Bind and Editor.For typo suggestions and a duplicate editor diagnostic. See $OutputRoot/invalid.log."
    }
    foreach ($expected in 'TX0238:.*PART_ClearButton', 'TX0239:.*WrongStyle', 'TX0240:.*Open.*Closed') {
        if (!(Select-String -LiteralPath "$OutputRoot/invalid.log" -Pattern "InvalidField.xaml.*error $expected" -Quiet)) {
            throw "Missing packaged XAML diagnostic $expected. See $OutputRoot/invalid.log."
        }
    }
    dotnet build $project @common --artifacts-path "$OutputRoot/consumer"
    if ($LASTEXITCODE) { throw 'The package-only consumer failed to build.' }
    $bin = Join-Path $OutputRoot 'consumer/bin/ControlsSmoke/release'
    $runtime = @(Get-ChildItem -LiteralPath $bin -Filter '*.dll' -File | Where-Object Name -ne 'ControlsSmoke.dll')
    if ($runtime.Count -ne 1 -or $runtime[0].Name -ne 'TypedXaml.Wpf.Controls.dll') {
        throw "Unexpected runtime dependencies in $bin."
    }
    & ./samples/EquipmentCheckout/eng/Test-CheckoutPopups.ps1 -AppDll "$bin/ControlsSmoke.dll" -OutputDirectory $OutputRoot -Probe Controls
    if ([version]($version.Split('-')[0]) -ge [version]'3.10.0') {
        dotnet build tests/LatestSnapshotSmoke/LatestSnapshotSmoke.csproj @common --artifacts-path "$OutputRoot/snapshots"
        if ($LASTEXITCODE) { throw 'The snapshot package consumer failed to build.' }
        dotnet "$OutputRoot/snapshots/bin/LatestSnapshotSmoke/release/LatestSnapshotSmoke.dll" --verify
        if ($LASTEXITCODE) { throw 'The hidden WPF snapshot checks failed.' }
    }
    if ((Get-FileHash -LiteralPath $archive).Hash -cne $hash -or
        (Get-FileHash -LiteralPath (Join-Path $feed (Split-Path $receipt.PackagePath -Leaf))).Hash -cne $receipt.PackageSHA256) {
        throw 'Package contents changed during verification.'
    }
    [ordered]@{
        Passed = $true
        PackageId = 'TypedXaml.Wpf.Controls'
        PackageVersion = $version
        PackagePath = $archive
        PackageSHA256 = $hash
        CoreSHA256 = $receipt.PackageSHA256
        Gallery = "$bin/ControlsSmoke.dll"
        Published = $false
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json') -Encoding utf8NoBOM
}
finally {
    Pop-Location
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
}
