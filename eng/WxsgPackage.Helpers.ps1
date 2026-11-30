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