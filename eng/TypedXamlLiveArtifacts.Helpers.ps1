function Resolve-ReceiptArchive([string]$Root, $Archive) {
    if ($Archive -isnot [string] -or [string]::IsNullOrWhiteSpace($Archive)) {
        throw 'The verification receipt must name its archive.'
    }
    if ([IO.Path]::IsPathFullyQualified($Archive)) {
        $path = [IO.Path]::GetFullPath($Archive)
    } else {
        if ($Archive -in '.', '..' -or $Archive.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0 -or
            $Archive.EndsWith('.') -or $Archive.EndsWith(' ')) {
            throw 'A relative verification archive must be a filename in its receipt directory.'
        }
        $path = [IO.Path]::GetFullPath($Archive, $Root)
    }
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "The verification archive is missing: $path"
    }
    $path
}

function Read-TypedXamlLiveArtifacts([string]$PackageVerificationRoot, [string]$VsixVerificationRoot) {
    $PackageVerificationRoot = (Resolve-Path -LiteralPath $PackageVerificationRoot).ProviderPath
    $VsixVerificationRoot = (Resolve-Path -LiteralPath $VsixVerificationRoot).ProviderPath
    $package = Get-Content -LiteralPath (Join-Path $PackageVerificationRoot 'result.json') -Raw | ConvertFrom-Json
    $vsix = Get-Content -LiteralPath (Join-Path $VsixVerificationRoot 'result.json') -Raw | ConvertFrom-Json
    $packageArchive = Resolve-ReceiptArchive $PackageVerificationRoot $package.PackagePath
    $vsixArchive = Resolve-ReceiptArchive $VsixVerificationRoot $vsix.Vsix
    if ($package.Passed -ne $true -or $package.PackageId -cne 'TypedXaml.Wpf' -or
        $package.ProjectSettingsContract -cne 'TypedXaml' -or $package.PackageVersion -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or
        $vsix.Passed -ne $true -or $vsix.PackageVersion -cne $package.PackageVersion -or $vsix.VsixVersion -notmatch '^\d+\.\d+\.\d+\.\d+$' -or
        (Get-FileHash -LiteralPath $packageArchive).Hash -cne $package.PackageSHA256 -or
        (Get-FileHash -LiteralPath $vsixArchive).Hash -cne $vsix.VsixSHA256) {
        throw 'The package and VSIX must come from successful, matching verification runs.'
    }

    [pscustomobject]@{
        PackageReceipt = $package
        VsixReceipt = $vsix
        PackageArchive = $packageArchive
        VsixArchive = $vsixArchive
    }
}
