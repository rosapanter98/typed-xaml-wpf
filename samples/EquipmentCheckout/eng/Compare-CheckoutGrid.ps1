#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BeforeDll,
    [Parameter(Mandatory)][string]$AfterDll,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateSet('compiled','stock','light','native')][string]$Variant = 'compiled',
    [ValidateRange(1,100)][int]$Pairs = 4
)

$ErrorActionPreference = 'Stop'
$apps = @{
    Before = (Resolve-Path -LiteralPath $BeforeDll).Path
    After = (Resolve-Path -LiteralPath $AfterDll).Path
}
if ($apps.Before -eq $apps.After) { throw 'Supply separate build outputs.' }
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$previous = $env:CHECKOUT_GRID_VARIANT
$reference = $null
$referenceBurst = $null
try {
    $env:CHECKOUT_GRID_VARIANT = $Variant
    for ($pair = 1; $pair -le $Pairs; $pair++) {
        $order = if ($pair % 2) { 'Before','After' } else { 'After','Before' }
        foreach ($side in $order) {
            $out = Join-Path $folder "$pair-$side"
            $lines = & "$PSScriptRoot/Test-CheckoutPopups.ps1" -AppDll $apps[$side] -Probe Stress -StressCase grid-live -OutputDirectory $out
            $results = @($lines | Where-Object { $_ -like 'GRID *' })
            if ($results.Count -ne 1) { throw "Expected one grid measurement in $out." }
            $run = $results[0].Substring(5) | ConvertFrom-Json
            if (!$reference) { $reference = $run }
            foreach ($key in 'Grid','Rows','Steps','Seed') {
                if ($null -eq $run.$key -or $reference.$key -ne $run.$key) { throw "Inconsistent $key in $out." }
            }
            $measurements = [ordered]@{
                Pair = $pair
                Build = $side
                SetterMs = $run.Setters.MedianMs
                PumpMs = $run.UpdatePump.MedianMs
                UpdateMs = $run.Updates.MedianMs
                UpdateBytes = $run.Updates.UiBytesPerBatch
                BeginMs = $run.BeginEdit.MedianMs
                CommitMs = $run.Commit.MedianMs
                EditMs = $run.Edits.MedianMs
                EditBytes = $run.Edits.UiBytesPerBatch
                PeakRows = $run.PeakRealized
            }
            if ($env:CHECKOUT_GRID_LAYOUT -eq '1') {
                $layouts = @($lines | Where-Object { $_ -like 'GRID-LAYOUT *' })
                if ($layouts.Count -ne 1) { throw "Expected one layout measurement in $out." }
                $layout = $layouts[0].Substring('GRID-LAYOUT '.Length) | ConvertFrom-Json
                if ($layout.Grid -ne $run.Grid -or $layout.Layout.Count -ne $run.Steps -or $layout.AfterLayout.Count -ne $run.Steps) {
                    throw "Unexpected layout workload in $out."
                }
                $measurements.LayoutMs = $layout.Layout.MedianMs
                $measurements.AfterLayoutMs = $layout.AfterLayout.MedianMs
                $measurements.LayoutBytes = $layout.Layout.UiBytesPerBatch
                $measurements.AfterLayoutBytes = $layout.AfterLayout.UiBytesPerBatch
            }
            if ($env:CHECKOUT_GRID_WORKER -eq '1') {
                $bursts = @($lines | Where-Object { $_ -like 'GRID-WORKER *' })
                if ($bursts.Count -ne 1) { throw "Expected one worker measurement in $out." }
                $burst = $bursts[0].Substring('GRID-WORKER '.Length) | ConvertFrom-Json
                if ($burst.Grid -ne $run.Grid -or !$burst.Changes -or !$burst.Updates.Count) {
                    throw "Unexpected worker workload in $out."
                }
                if (!$referenceBurst) { $referenceBurst = $burst }
                if ($burst.Changes -ne $referenceBurst.Changes -or $burst.Updates.Count -ne $referenceBurst.Updates.Count) {
                    throw "Inconsistent worker workload in $out."
                }
                $measurements.WorkerSetterMs = $burst.Setters.MedianMs
                $measurements.WorkerPumpMs = $burst.Pump.MedianMs
                $measurements.WorkerTotalMs = $burst.Updates.MedianMs
                $measurements.WorkerBytes = $burst.Setters.WorkerBytesPerBatch
                $measurements.WorkerUiBytes = $burst.Updates.UiBytesPerBatch
                if ($null -ne $burst.ProducerPosts) {
                    $measurements.WorkerPosts = $burst.ProducerPosts.Normal + $burst.ProducerPosts.ContextIdle + $burst.ProducerPosts.Other
                }
            }
            [pscustomobject]$measurements
        }
    }
}
finally {
    $env:CHECKOUT_GRID_VARIANT = $previous
}
