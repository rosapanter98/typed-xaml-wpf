#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BeforeDll,
    [Parameter(Mandatory)][string]$AfterDll,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateSet('compiled','stock','light','native','lookup','enum','live-columns','workflow')][string]$Variant = 'compiled',
    [ValidateRange(1,100)][int]$Pairs = 4,
    [switch]$IncludeStock,
    [ValidateSet('Immediate','Deferred')][string]$BaselineRoute = 'Immediate',
    [switch]$ValidateOnly
)

$ErrorActionPreference = 'Stop'
$apps = @{
    Before = (Resolve-Path -LiteralPath $BeforeDll).Path
    After = (Resolve-Path -LiteralPath $AfterDll).Path
}
if ($apps.Before -eq $apps.After) { throw 'Supply separate build outputs.' }
$gridNames = @{ compiled = 'GridStressTyped'; stock = 'GridStressStock'; light = 'GridStressLight'; native = 'GridStressNative' }
$liveColumns = $Variant -eq 'live-columns'
if ($liveColumns) { $gridNames[$Variant] = 'GridStressLiveColumns' }
$choiceGrid = $Variant -in 'lookup','enum'
$workflow = $Variant -eq 'workflow'
if ($ValidateOnly -and !$workflow) { throw 'Use -ValidateOnly with workflow.' }
if ($PSBoundParameters.ContainsKey('BaselineRoute') -and !$workflow) { throw 'Use -BaselineRoute with workflow.' }
if ($IncludeStock) {
    if ($Variant -notin 'compiled','light','lookup','enum','workflow') { throw 'Use -IncludeStock with compiled, light, lookup, enum or workflow.' }
    if (!$PSBoundParameters.ContainsKey('Pairs')) { $Pairs = 6 }
    $apps.Stock = $apps.After
    $stockVariant = if ($Variant -eq 'light') { 'native' } else { 'stock' }
}
if ($workflow) {
    $stockVariant = 'workflow-stock'
    $gridNames[$Variant] = 'GridWorkflow'
    $gridNames[$stockVariant] = 'GridWorkflowStock'
    $routes = @{ Before = $BaselineRoute; After = 'Deferred'; Stock = 'Wpf' }
    if ($ValidateOnly -and !$PSBoundParameters.ContainsKey('Pairs')) { $Pairs = 1 }
}

function Read-WorkflowMeasurement($run, $side, $pair, $out) {
    if ($run.Route -ne $routes[$side] -or $run.ValidateOnly -ne $ValidateOnly.IsPresent) {
        throw "Expected $($routes[$side]) in $out. Use -BaselineRoute Deferred for a 3.8 or newer baseline. Enable Controls in both builds."
    }
    foreach ($key in 'Warmup','Width','Height','RowHeight') {
        if ($null -eq $run.$key -or $reference.$key -ne $run.$key) { throw "Inconsistent $key in $out." }
    }
    $names = @('FilterApply','FilterReset','Edit')
    if ($side -ne 'Stock') { $names += 'Replace','ReplaceFiltered' }
    if ($run.Route -eq 'Deferred') { $names += 'HeaderApply','HeaderReset','Paste','RejectPaste' }
    foreach ($name in $names) {
        $op = $run.Operations.$name
        if (!$op -or $op.Iterations -ne $run.Steps) { throw "Missing or incomplete $name in $out." }
        if ($name -match '(Filter|Header)(Apply|Reset)') {
            $expected = if ($run.Route -eq 'Immediate') { 2 * $run.Steps } else { $run.Steps }
            if ($op.Resets -ne $expected) { throw "Expected $expected view resets for $name in $out." }
        }
        if ($name -like 'Replace*' -and ($op.Resets -or $op.OtherChanges -or $op.Replaces -ne $run.Steps)) {
            throw "Expected one in-view Replace per iteration for $name in $out."
        }
        $time = $op.Timing
        if ($ValidateOnly) {
            if ($null -ne $time) { throw "Unexpected timing during validation in $out." }
        }
        elseif ($time.Count -ne $run.Steps -or $null -eq $time.MedianMs -or
                $null -eq $time.P95Ms -or $null -eq $time.UiBytesPerBatch) {
            throw "Missing measurements for $name in $out."
        }
        [pscustomobject]@{
            Pair = $pair; Build = $side; Route = $run.Route; Operation = $name
            Rows = $run.Rows; Steps = $run.Steps; Seed = $run.Seed; Warmup = $run.Warmup
            MedianMs = $time.MedianMs; P95Ms = $time.P95Ms; UiBytesPerBatch = $time.UiBytesPerBatch
            Resets = $op.Resets; Replaces = $op.Replaces; OtherChanges = $op.OtherChanges
            PeakRows = $run.PeakRealized; ValidateOnly = $run.ValidateOnly
        }
    }
}

$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
if ($choiceGrid) {
    $stockVariant = "$Variant-stock"
    $gridNames[$Variant] = if ($Variant -eq 'enum') { 'GridEnum' } else { 'GridLookup' }
    $gridNames[$stockVariant] = $gridNames[$Variant] + 'Stock'
    $routes = @{ Before = 'Resource'; After = 'Bound'; Stock = 'Stock' }
    if ($Variant -eq 'enum') { $routes.After = 'Inferred' }
}
$previous = $env:CHECKOUT_GRID_VARIANT
$previousValidation = $env:CHECKOUT_GRID_VALIDATE_ONLY
$reference = $null
$referenceBurst = $null
try {
    if ($workflow) { $env:CHECKOUT_GRID_VALIDATE_ONLY = if ($ValidateOnly) { '1' } else { '0' } }
    for ($pair = 1; $pair -le $Pairs; $pair++) {
        $order = if ($pair % 2) { 'Before','After' } else { 'After','Before' }
        if ($IncludeStock) {
            # Six rounds cover every launch order, balancing the middle slot too.
            $order = [System.Collections.Generic.List[string]]$order
            $order.Insert(($pair - 1) % 3, 'Stock')
        }
        foreach ($side in $order) {
            $env:CHECKOUT_GRID_VARIANT = if ($side -eq 'Stock') { $stockVariant } else { $Variant }
            $out = Join-Path $folder "$pair-$side"
            $lines = & "$PSScriptRoot/Test-CheckoutPopups.ps1" -AppDll $apps[$side] -Probe Stress -StressCase grid-live -OutputDirectory $out
            $results = @($lines | Where-Object { $_ -like 'GRID *' })
            if ($results.Count -ne 1) { throw "Expected one grid measurement in $out." }
            $run = $results[0].Substring(5) | ConvertFrom-Json
            if (!$reference) { $reference = $run }
            if ($run.Grid -ne $gridNames[$env:CHECKOUT_GRID_VARIANT]) { throw "Unexpected grid $($run.Grid) in $out." }
            foreach ($key in 'Rows','Steps','Seed') {
                if ($null -eq $run.$key -or $reference.$key -ne $run.$key) { throw "Inconsistent $key in $out." }
            }
            if ($workflow) {
                Read-WorkflowMeasurement $run $side $pair $out
                continue
            }
            $measurements = [ordered]@{
                Pair = $pair
                Build = $side
                Grid = $run.Grid
                Rows = $run.Rows
                Steps = $run.Steps
                Seed = $run.Seed
                WeakEventMemory = $run.WeakEventMemory
                CleanupScheduling = $run.CleanupScheduling
                SetterMs = $run.Setters.MedianMs
                PumpMs = $run.UpdatePump.MedianMs
                UpdateMs = $run.Updates.MedianMs
                UpdateP95Ms = $run.Updates.P95Ms
                UpdateBytes = $run.Updates.UiBytesPerBatch
                BeginMs = $run.BeginEdit.MedianMs
                BeginBytes = $run.BeginEdit.UiBytesPerBatch
                CommitMs = $run.Commit.MedianMs
                CommitBytes = $run.Commit.UiBytesPerBatch
                EditMs = $run.Edits.MedianMs
                EditP95Ms = $run.Edits.P95Ms
                EditBytes = $run.Edits.UiBytesPerBatch
                PeakRows = $run.PeakRealized
            }
            if ($choiceGrid) {
                if ($run.Route -ne $routes[$side]) {
                    throw "Expected $($routes[$side]) for $side, got '$($run.Route)' in $out. Use a 3.3 resource build before and a 3.4 or newer build after."
                }
                if ($run.Scroll.Count -ne $run.Steps -or $run.Updates.Count -ne $run.Steps -or
                    $run.Edits.Count -ne [Math]::Floor($run.Steps / 4)) {
                    throw "Expected the $Variant workload in $out."
                }
                $measurements.Route = $run.Route
                $measurements.ScrollMs = $run.Scroll.MedianMs
                $measurements.ScrollP95Ms = $run.Scroll.P95Ms
                $measurements.ScrollBytes = $run.Scroll.UiBytesPerBatch
                foreach ($field in 'WeakEventMemory','CleanupScheduling','SetterMs','PumpMs') { $measurements.Remove($field) }
                [pscustomobject]$measurements
                continue
            }
            $measurements.NearbyMs = $run.Nearby.MedianMs
            $measurements.JumpMs = $run.Jump.MedianMs
            $measurements.UiBytesPerStep = $run.UiBytesPerStep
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
            if ($liveColumns -or $env:CHECKOUT_GRID_WORKER -cin '1','live','sustained','sustained-live','recycled') {
                $bursts = @($lines | Where-Object { $_ -like 'GRID-WORKER *' })
                if ($bursts.Count -ne 1) { throw "Expected one worker measurement in $out." }
                $burst = $bursts[0].Substring('GRID-WORKER '.Length) | ConvertFrom-Json
                if ($burst.Grid -ne $run.Grid -or !$burst.Changes -or !$burst.Updates.Count) {
                    throw "Unexpected worker workload in $out."
                }
                # Legacy probes only supported the backlog workload with 16 warmup bursts.
                $mode = $burst.Mode ?? 'backlog'
                $warmup = $burst.Warmup ?? 16
                $expectedMode = if (!$env:CHECKOUT_GRID_WORKER -or $env:CHECKOUT_GRID_WORKER -ceq '1') { 'backlog' } else { $env:CHECKOUT_GRID_WORKER }
                if ($mode -cne $expectedMode) {
                    throw "Unexpected worker mode in $out."
                }
                if (!$referenceBurst) { $referenceBurst = $burst }
                if ($burst.Changes -ne $referenceBurst.Changes -or $burst.Updates.Count -ne $referenceBurst.Updates.Count -or
                    $warmup -ne ($referenceBurst.Warmup ?? 16)) {
                    throw "Inconsistent worker workload in $out."
                }
                $measurements.WorkerMode = $mode
                $measurements.WorkerWarmup = $warmup
                $measurements.WorkerBursts = $burst.Updates.Count
                $measurements.WorkerLayoutUpdates = $burst.LayoutUpdates
                $measurements.WorkerNormalPosts = $burst.ProducerPosts.Normal
                $measurements.WorkerIdlePosts = $burst.ProducerPosts.ContextIdle
                $measurements.WorkerSetterMs = $burst.Setters.MedianMs
                $measurements.WorkerPumpMs = $burst.Pump.MedianMs
                $measurements.WorkerTotalMs = $burst.Updates.MedianMs
                $measurements.WorkerBytes = $burst.Setters.WorkerBytesPerBatch
                $measurements.WorkerUiBytes = $burst.Updates.UiBytesPerBatch
                if ($null -ne $burst.ProducerPosts) {
                    $measurements.WorkerPosts = $burst.ProducerPosts.Normal + $burst.ProducerPosts.ContextIdle + $burst.ProducerPosts.Other
                }
            }
            if ($liveColumns) {
                # A wait for the next dispatcher turn can dominate the row edit.
                # Keep the synchronous call separate from its dispatcher and layout work.
                if (!$run.Edits.Count -or $run.Edits.Count -ne [Math]::Floor($run.Steps / 4)) {
                    throw "Unexpected edit workload in $out."
                }
                $measurements.Edits = $run.Edits.Count
                foreach ($phase in 'BeginCall','BeginPump','Input','CommitCall','CommitPump') {
                    $timing = $run.$phase
                    if ($timing.Count -ne $run.Edits.Count -or $null -eq $timing.MedianMs -or $null -eq $timing.P95Ms) {
                        throw "Incomplete $phase timing in $out."
                    }
                    $name = if ($phase -eq 'Input') { 'EditInput' } else { $phase }
                    $measurements["${name}Ms"] = $timing.MedianMs
                    $measurements["${name}P95Ms"] = $timing.P95Ms
                }
                $latency = @($lines | Where-Object { $_ -like 'GRID-INPUT *' })
                $additions = @($lines | Where-Object { $_ -like 'GRID-TAIL *' })
                if ($latency.Count -ne 1 -or $additions.Count -ne 1) { throw "Missing live-column measurements in $out." }
                $delay = $latency[0].Substring('GRID-INPUT '.Length) | ConvertFrom-Json
                $tail = $additions[0].Substring('GRID-TAIL '.Length) | ConvertFrom-Json
                $batches = [Math]::Min([int]$run.Steps, 64)
                if ($delay.Grid -ne $run.Grid -or $delay.Count -ne 32 -or $tail.Grid -ne $run.Grid -or
                    $tail.Rows -ne $run.Rows -or $tail.Add1.Count -ne $batches -or $tail.Add64.Count -ne $batches -or
                    $tail.FinalRows -ne $run.Rows + ($tail.Warmup + $batches) * 65 -or !$tail.Total) {
                    throw "Unexpected live-column workload in $out."
                }
                $measurements.JumpP95Ms = $run.Jump.P95Ms
                $measurements.NearbyP95Ms = $run.Nearby.P95Ms
                $measurements.WorkerTotalP95Ms = $burst.Updates.P95Ms
                $measurements.InputMedianMs = $delay.MedianMs
                $measurements.InputP95Ms = $delay.P95Ms
                foreach ($size in 'Add1','Add64') {
                    $measurements["${size}Ms"] = $tail.$size.MedianMs
                    $measurements["${size}P95Ms"] = $tail.$size.P95Ms
                    $measurements["${size}Bytes"] = $tail.$size.UiBytesPerBatch
                }
            }
            [pscustomobject]$measurements
        }
    }
}
finally {
    $env:CHECKOUT_GRID_VARIANT = $previous
    if ($workflow) { $env:CHECKOUT_GRID_VALIDATE_ONLY = $previousValidation }
}
