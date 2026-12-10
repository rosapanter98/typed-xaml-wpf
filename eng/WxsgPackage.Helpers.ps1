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
function Get-WpfBenchmarkMedian([double[]]$Values) {
    if ($Values.Count -eq 0) { throw 'The benchmark group has no measurements.' }
    $sorted = @($Values | Sort-Object)
    $middle = [int][Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2) { return $sorted[$middle] }
    return ($sorted[$middle - 1] + $sorted[$middle]) / 2
}
