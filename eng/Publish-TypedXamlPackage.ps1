#requires -Version 7.0
# Push one verified package. A rerun succeeds when nuget.org already serves the same contents.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackagePath,
    [Parameter(Mandatory)][ValidatePattern('^TypedXaml\.Wpf(\.[A-Za-z]+)*$')][string]$PackageId,
    [Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$')][string]$Version,
    [string]$FlatContainer = 'https://api.nuget.org/v3-flatcontainer',
    [switch]$CheckOnly
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

function Get-PackageEntries([string]$Path) {
    $archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Path).ProviderPath)
    try {
        $entries = [Collections.Generic.SortedDictionary[string, string]]::new([StringComparer]::Ordinal)
        foreach ($entry in $archive.Entries) {
            # nuget.org adds its repository signature. Every other file must match.
            if ($entry.FullName -ceq '.signature.p7s') { continue }
            $stream = $entry.Open()
            try { $entries.Add($entry.FullName, [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))) }
            finally { $stream.Dispose() }
        }
        return ,$entries
    } finally { $archive.Dispose() }
}

$id = $PackageId.ToLowerInvariant()
$name = $Version.ToLowerInvariant()
$download = Join-Path ([IO.Path]::GetTempPath()) "$id.$name.$([Guid]::NewGuid().ToString('N')).nupkg"
try {
    $response = Invoke-WebRequest -Uri "$FlatContainer/$id/$name/$id.$name.nupkg" -OutFile $download -PassThru -SkipHttpErrorCheck
    if ($response.StatusCode -eq 200) {
        $local = Get-PackageEntries $PackagePath
        $published = Get-PackageEntries $download
        $different = @($local.Keys + $published.Keys | Sort-Object -Unique -CaseSensitive |
            Where-Object { $local[$_] -cne $published[$_] })
        if ($different.Count) {
            throw "$PackageId $Version is already published with different contents: $($different -join ', ')."
        }
        Write-Host "$PackageId $Version is already published with the verified contents."
        return
    }
    if ($response.StatusCode -ne 404) { throw "Could not check $PackageId $Version on nuget.org (HTTP $($response.StatusCode))." }
} finally {
    if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download }
}

if ($CheckOnly) { Write-Host "$PackageId $Version is not published."; return }
if (!$env:NUGET_API_KEY) { throw 'Trusted Publishing did not return a NuGet API key.' }
& dotnet nuget push $PackagePath --source https://api.nuget.org/v3/index.json --no-symbols
if ($LASTEXITCODE -ne 0) {
    throw "Could not push $PackageId $Version. If nuget.org accepted it, rerun this job after the package is indexed."
}
