# Equipment Checkout

Edit a loan in Typed XAML, then open the same record in stock WPF. Both
editors use the same [view model](CheckoutViewModel.cs), theme and embedded
SQLite database. The app and its EF Core dependencies belong to this sample.

[Run the demo](#run-the-demo) · [Check both editors](#compare-both-editors) · [Try local 3.11](#try-a-local-library-build) · [Run benchmarks](#benchmarks)

## Run the demo

On Windows, install the .NET 11 SDK. In PowerShell 7, switch from the
repository root to this folder so the sample's [SDK selection](global.json)
takes effect. Run the remaining commands here unless stated otherwise.

~~~powershell
Set-Location .\samples\EquipmentCheckout
dotnet run
~~~

The [project](EquipmentCheckout.csproj) uses **TypedXaml.Wpf 3.10.0** for
both the demo and CLI verification. The first launch creates four example
loans in `%LOCALAPPDATA%\TypedXaml\EquipmentCheckout\checkout.sqlite`.
You don't need a database server.

1. Select **Tripod kit**. Enter `oops` in **Quantity**. The field shows an
   error and disables **Save checkout**. Press **Escape** to cancel.
2. Change the quantity to `4` and press **Ctrl+S**. Close the window.
3. Run `dotnet run -- --stock`. Select the same loan to see the saved value.
   To restore the example, change the quantity back to `3` and save.

| [Typed XAML editor](Views/CompiledEditor.xaml) | [Stock WPF editor](Views/StockEditor.xaml) |
| --- | --- |
| `Text="{Bind EditorTitle}"` | `Text="{Binding EditorTitle}"` |
| `LiveEditing="True"` on the view | `Mode=TwoWay, UpdateSourceTrigger=PropertyChanged` on each text input |

If another window changes the loan, **Save checkout** and **Remove** keep
your draft open and leave the newer record intact. Copy any edits you want
to keep before reopening the app or using **Reload** in the loan workspace.

![Equipment Checkout showing the loan list and the selected checkout editor](checkout.png)

## Try the optional controls workspace

~~~powershell
dotnet run -p:CheckoutIncludeControls=true -- --controls
~~~

This adds `TypedXaml.Wpf.Controls` at the same version as the compiler.
In the [workspace](Views/LoanWorkspace.xaml), try these actions.

1. Press **Ctrl+F**, search for `tripod`, then clear the search.
2. Edit both the borrower and quantity. Search pauses while the form has
   unsaved changes. In **Unsaved changes**, follow a field link or revert
   just one change.
3. Select another loan and choose **Keep editing**. Press **Ctrl+N** to
   try the same guard from **New checkout**. **Save** waits for SQLite
   before opening the next draft. **Discard** drops the pending edits.
4. On a saved loan, press **Ctrl+K** and choose **Copy checkout ID**, or
   press **Ctrl+Shift+C**. New drafts have no ID.

## Search loans and group returns

Run `dotnet run -- --collections`. Search for an item or borrower, then
try a term with no matches. The [loan browser](Views/LoanBrowser.xaml)
filters the grid while keeping the grouped returns list intact.

## Open the typed checkout lookup

Run `dotnet run -p:CheckoutIncludeCall=true -- --call-demo` to try
[`tx:Call` on keyboard and button events](../../docs/SimpleXaml.md#call-a-view-model-method-from-a-wpf-event).

## Build a standalone Windows app

~~~powershell
dotnet publish -c Release -p:PublishProfile=Standalone -o .\artifacts\standalone
~~~

Copy `artifacts\standalone\EquipmentCheckout.exe` to a Windows x64 PC.
The [publish profile](Properties/PublishProfiles/Standalone.pubxml) bundles
the desktop runtime and SQLite. The SDK may report `NETSDK1244` because the
app extracts all files at first launch so WPF can load `DirectWriteForwarder.dll`
from disk. Replacing the executable preserves the per-user database.

## Compare both editors

Choose the CLI for one save scenario in two binding modes. Use the
private desktop runner for the stock and typed dashboards, screenshots
and workspace checks. Both keep test records separate from your own loans.

### Verify an edit and save in 3.10

If `dotnet typed-xaml` 3.10.0 is already installed, run this command.

~~~powershell
dotnet typed-xaml verify EquipmentCheckout.csproj --scenario EquipmentCheckout.Verification.LoanBindingScenario.EditAndSave
~~~

Otherwise, install the matching tool in a temporary folder. Stay in the
sample directory when you run it.

~~~powershell
$tools = Join-Path ([IO.Path]::GetTempPath()) ("checkout-cli-" + [guid]::NewGuid())
dotnet tool install TypedXaml.Wpf.Tool --version 3.10.0 --tool-path $tools
if ($LASTEXITCODE) { throw "Tool installation failed" }
& "$tools/dotnet-typed-xaml.exe" verify EquipmentCheckout.csproj --scenario EquipmentCheckout.Verification.LoanBindingScenario.EditAndSave
~~~

The [scenario](Verification/LoanBindingScenario.cs) opens a hidden workspace
with a fresh in-memory SQLite database per process. It clears the borrower,
checks why Save is disabled, corrects the name, saves and reads it back.
[CLI verification](../../docs/BindingProfiler.md#verify-a-wpf-interaction)
builds the typed project twice, first with WPF binding transfers and then
with eligible direct transfers. Both runs must pass and agree.

<a id="check-the-39-form-and-binding-modes"></a>

### Check the workflow on a private desktop

Set up a fresh output folder and the flags for the verification views.
The local build and benchmarks reuse these variables in the same PowerShell
session.

~~~powershell
$work = Join-Path ([IO.Path]::GetTempPath()) ("checkout-" + [guid]::NewGuid())
$checks = @(
    '-p:CheckoutIncludeVerification=true'
    '-p:CheckoutIncludeControls=true'
    '-p:TypedXamlImplicitProperties=true'
    '-p:TypedXamlImplicitExtensions=true'
)
~~~

Build Checkout against 3.10.0 with direct bindings enabled, then test it.

~~~powershell
dotnet build -c Release --artifacts-path "$work/direct" @checks -p:TypedXamlDirectBindings=true
if ($LASTEXITCODE) { throw "Checkout build failed" }
$dll = "$work/direct/bin/EquipmentCheckout/release/EquipmentCheckout.dll"
./eng/Test-CheckoutPopups.ps1 -AppDll $dll -Probe Workflow -OutputDirectory "$work/check"
~~~

The [workflow](Verification/AppSmoke.cs) saves and reloads both editors,
compares their pixels and exercises the optional workspace. Inspect
`$work/check/workflow` for `stock.png`, `compiled.png` and `checkout.sqlite`.
The [runner](eng/Test-CheckoutPopups.ps1) keeps a log beside that directory.

Checkout enables direct two-way edits automatically when you set
`TypedXamlDirectBindings=true`. [Other apps opt into both settings](../../docs/Upgrade3.md#opt-in-direct-bindings).
To check the default WPF binding path, build into a separate folder.

~~~powershell
dotnet build -c Release --artifacts-path "$work/wpf" @checks -p:TypedXamlDirectBindings=false
if ($LASTEXITCODE) { throw "WPF binding build failed" }
$wpf = "$work/wpf/bin/EquipmentCheckout/release/EquipmentCheckout.dll"
./eng/Test-CheckoutPopups.ps1 -AppDll $wpf -Probe Workflow -OutputDirectory "$work/check-wpf"
~~~

| Runner probe | Coverage |
| --- | --- |
| `Workflow` | `--verify-workflow` with isolated SQLite and a capture folder |
| `Extended` | `--verify` adds [binding](Verification/BindingSmoke.cs), template, command, validation and lifetime checks |
| `KeyboardFocus`, `WindowLifetime`, `Composition`, `Popups` | One desktop interaction per probe |
| `Stress` | [Recycling, model changes, memory and mixed edits](#stress-the-editor-on-a-private-desktop) |
| `Suite` | Extended, the four desktop probes and default stress cases |

~~~powershell
./eng/Test-CheckoutPopups.ps1 -AppDll $dll -Probe Suite -OutputDirectory "$work/suite"
~~~

The harness's `-Probe Controls` expects the separate ControlsSmoke executable.
Enable Checkout's workspace with `CheckoutIncludeControls=true` as above.

## Try a local library build

**3.11.0 is a local candidate.** Use an explicit version and a feed
containing both `TypedXaml.Wpf.3.11.0.nupkg` and
`TypedXaml.Wpf.Controls.3.11.0.nupkg`. If you built the
[controls gallery](../../docs/Controls.md#run-the-interactive-gallery),
both packages are in `$controls/feed`. The library uses the repository's
.NET 10 SDK and the sample uses .NET 11.

Set `$work` and `$checks` in the [verification setup](#check-the-workflow-on-a-private-desktop)
and replace the example feed path below. A fresh package directory keeps
an earlier build of the same version out of this run.

~~~powershell
$feed = (Resolve-Path 'C:\path\to\local-feed').Path
$local = @(
    '-p:CheckoutPackageVersion=3.11.0'
    "-p:CheckoutLocalFeed=$feed"
    "-p:RestorePackagesPath=$work/packages"
)
dotnet build -c Release --artifacts-path "$work/candidate" @checks @local -p:TypedXamlDirectBindings=true
if ($LASTEXITCODE) { throw "Candidate build failed" }
$candidate = "$work/candidate/bin/EquipmentCheckout/release/EquipmentCheckout.dll"
./eng/Test-CheckoutPopups.ps1 -AppDll $candidate -Probe Workflow -OutputDirectory "$work/check311"
~~~

Run `dotnet $candidate --controls` to open the candidate against your usual
loans. On a conflicting save, the form links to the changed fields. If a
write succeeds but the list fails to reload, **Retry refresh** reads the
saved row without repeating the write. The [workspace checks](Verification/LoanWorkspaceSmoke.cs)
simulate these failures and verify that an insert happens only once.

### Other package versions

Use `-p:CheckoutPackageVersion=<version>` on the build to reproduce an
older comparison. For a local package also pass `-p:CheckoutLocalFeed=<absolute path>`.
The [project](EquipmentCheckout.csproj) selects compatible [views](Compatibility)
and probes by version. A plain build returns to 3.10.0.

## Explore the verification views

The default build leaves these examples out. The [workflow](#check-the-workflow-on-a-private-desktop)
includes the compact inventory, form and [loan filter](Verification/LoanFilterProbe.xaml).
The extended run adds the shared row, [Enter-to-search](Verification/CompiledLoanSearchProbe.xaml)
and [button commands](Verification/CompiledButtonCallProbe.xaml).

### Try compact inventory columns

The [inventory view](Verification/CompactInventoryProbe.xaml) infers a
checkbox and follows a nested borrower path. Its [test](Verification/CheckoutInventorySmoke.cs)
compares stock WPF and checks recycling in grouped lists. The
[editable version](Verification/CompactLoanEditorProbe.xaml) saves to a
separate SQLite database and [reopens it](Verification/CheckoutLoanEditorSmoke.cs)
to check the other records. The [selection example](Verification/CompactSelectionProbe.xaml)
shares selected loans between a list and a grid.

### Reuse the checkout row

[CheckoutRow.xaml](Verification/CheckoutRow.xaml) sets
`tx:Scope.DefaultBindMode="OneTime"` for immutable checkout records.
The [list](Verification/CheckoutListView.xaml) and
[detail view](Verification/CheckoutDetailView.xaml) each import the same
resource dictionary. A selection change or recycled container gives the
template a new data context.

~~~xml
<ListBox ItemsSource="{tx:Bind Checkouts}" SelectedItem="{tx:Bind Selection, Mode=TwoWay}"
         ItemTemplate="{StaticResource CheckoutRow}" />
<ContentControl Content="{tx:Bind Selection}" ContentTemplate="{StaticResource CheckoutRow}" />
~~~

For one default layout per type, keep the template's `DataType` and
remove `x:Key`, `ItemTemplate` and `ContentTemplate`. The
[shared row test](Verification/CheckoutRowSmoke.cs) checks recycling,
selection and view release. Compare `stock-row.png` and `shared-row.png`
in the extended run's `workflow` folder.

### Stress the editor on a private desktop

Use the [verification build](#check-the-workflow-on-a-private-desktop).
Each case gets its own process, private desktop and log. Add
`-StressCase grid,swap` to run just those cases.

~~~powershell
./eng/Test-CheckoutPopups.ps1 -AppDll $dll -Probe Stress -OutputDirectory "$work/stress"
~~~

| Default case | What it checks |
| --- | --- |
| `grid` | Cancellation, commits and recycling among 50,000 rows |
| `swap` | 2,048 model changes per path, delayed writes, worker updates and reattachment |
| `memory` | Weak references to mounted and never-mounted editors while models stay alive |
| `mixed` | Seeded edits, collections, tabs, drop-downs, resizing and transitions |

For a mixed replay, set `$env:CHECKOUT_STRESS_SEED` and
`$env:CHECKOUT_STRESS_STEPS` to the logged values. Dispatcher timing can vary.
For longer memory checks, use `$env:CHECKOUT_MEMORY_BATCHES = '50'` and
`$env:CHECKOUT_MEMORY_VARIANT = 'stock'` or `'compiled'` in separate runs.
Batch zero warms caches. The pass criterion is collection of retired objects.

## Benchmarks

Use the [Release verification build](#check-the-workflow-on-a-private-desktop)
with direct bindings enabled. Run one command per process. For a comparison,
use the same source, SDK, inputs and settings for both packages. Alternate
which build runs first. Local measurements depend on your machine.

### Compare reactive models with MVVM Toolkit

~~~powershell
dotnet $dll --benchmark-reactive
dotnet $dll --benchmark-reactive-work
dotnet $dll --benchmark-reactive-progress
dotnet $dll --benchmark-reactive-items
~~~

Compare medians for the same operation and count. The JSON reports elapsed
milliseconds and current-thread allocations. These loops exclude rendering
and database I/O.

| Probe | Work per measured round |
| --- | --- |
| [Reactive](Verification/ReactiveBenchmark.cs) | Notifications, commands, completed saves, email validation and a form alternating email and note edits |
| [Work](Verification/ReactiveWorkBenchmark.cs) | 2,000 suspended commands completed and 2,000 cancelled, 10,000 collection events and 10,000 source replacements |
| [Progress](Verification/ReactiveProgressBenchmark.cs) | 2,000 warmed calls per command, 2,000 command lifetimes and 100,000 same-thread progress reports |
| [Items](Verification/ReactiveItemsBenchmark.cs) | 1,024 individual selection reads and one batched read after clearing them |

### Compare selection and validation

~~~powershell
dotnet $dll --benchmark-selection
dotnet $dll --benchmark-validation
~~~

Selection checks late loading, removals, 1,000 edit pairs and 100 reattachments.
Validation measures 500 message refreshes and 2,000 edits per case, alternating
editor order across six passes. Compare the same validation settings. The
opt-out editor has no native error display. Allocations cover the UI thread.

### Measure layout and worker text

`dotnet $dll --benchmark-layout` counts dirty layouts, measures and arrangements
for unchanged and alternating values. It also queues 1,024 worker notifications
while the UI waits. Rebuild with `-p:TypedXamlBatchWorkerText=true` to compare
batching. Separate checks cover live producers and retired listeners.

### Compare worker notifications

`dotnet $dll --benchmark-worker-paths` measures 64 bursts of 128 changes with a
live dispatcher. Times are per burst and allocations cover the full pass.
Compare named and all-property changes on recycled rows. `Pending` checks
old models before and after the dispatcher drains. The loan snapshot variant
publishes only the final name, so it gives subscribers fewer inputs.

### Measure shared binding paths

`dotnet $dll --benchmark-shared-paths` swaps contacts 10,000 times per pass
in narrow and wide layouts. It counts listeners and checks write-back,
nulls, queued changes, reentrancy and detachment. Discard the first timing
per layout as warmup.

### Compare independent template instances

`dotnet $dll --benchmark-template-paths` compares 128 stock and typed template
instances with shared rows, shared contacts or independent sources. The
`replace-contact` case checks 16,384 reads and detached listeners.

### Measure controls and virtualization

| Command | Measured work |
| --- | --- |
| `dotnet $dll --benchmark-browser` | First layout of 4,096 returns in 64 groups after a smaller warmup |
| `dotnet $dll --benchmark-browser scroll` | 64 small steps and 64 distant jumps through the browser and workspace |
| `dotnet $dll --benchmark-controls` | Selection changes, chip reuse and 256 filter refinements on a property grid |
| `dotnet $dll --benchmark-virtualization` | 24 jumps in a list of 4,096 loans with eight resizes per jump |
| `dotnet $dll --benchmark-virtualization scroll` | 256 jumps at fixed width |

### Replay a live virtualized DataGrid

The extra `grid-live` case runs separately from the stress suite. Use a fresh
PowerShell session for each comparison or clear the environment settings
afterward. The defaults are 250,000 rows, 256 steps and both templates.

~~~powershell
$env:CHECKOUT_GRID_ROWS = '1000000'
$env:CHECKOUT_GRID_STEPS = '256'
$env:CHECKOUT_STRESS_SEED = '72931'
$env:CHECKOUT_GRID_VARIANT = 'both'
./eng/Test-CheckoutPopups.ps1 -AppDll $dll -Probe Stress -StressCase grid-live -OutputDirectory "$work/grid-live"
~~~

Each step scrolls and updates two properties on 16 visible and 16 offscreen
rows. Every fourth step commits an edit. After 16 warmups, the `GRID` line
reports median and p95 milliseconds and mean UI-thread bytes per batch.
`Setters` measures writes. `Updates` also waits for the dispatcher. `Edits`
includes opening the editor, programmatic input and commit through layout.
These timings exclude GPU presentation.

For two builds, set `$before` and `$after` to their DLL paths. For example,
after [building the candidate](#try-a-local-library-build), compare the
stable and local direct builds.

~~~powershell
$before = $dll
$after = $candidate
./eng/Compare-CheckoutGrid.ps1 -BeforeDll $before -AfterDll $after -Variant compiled -Pairs 4 -OutputDirectory "$work/paired"
~~~

The [runner](eng/Compare-CheckoutGrid.ps1) alternates order, checks rows,
steps and seed, and saves one log per process. Add `-IncludeStock` and set
`-Pairs 6` to cover all six launch orders. `compiled` compares templates with
per-keystroke edits against `stock`. The [`light` grid](Verification/GridStressLight.xaml)
commits text on demand and uses `native` WPF text columns as its reference.

Checkout enables [lower-allocation weak events](../../docs/SimpleXaml.md#reduce-weak-event-allocations-on-net-11)
for every variant, including stock WPF. Rebuild with `-p:CheckoutWeakEventMemory=false`
for runtime defaults or `-p:CheckoutCleanupScheduling=true` to test scheduling.
Check `WeakEventMemory` and `CleanupScheduling` in each process's `GRID` record.

### Compare a visible grid with four direct columns

Use [two direct builds](#build-a-package-pair). The original summary
comparison used 3.6.0 and 3.7.0. To isolate scheduling, use two separate
3.7.0 outputs and enable `-p:TypedXamlSharedDispatcherQueue=true` only on
the second build.

~~~powershell
$env:CHECKOUT_GRID_STEPS = '64'
try {
    $env:CHECKOUT_GRID_WORKER = '1'
    ./eng/Compare-CheckoutGrid.ps1 @pair -Variant live-columns -Pairs 8 -OutputDirectory "$pairDir/backlog"
    $env:CHECKOUT_GRID_WORKER = 'live'
    ./eng/Compare-CheckoutGrid.ps1 @pair -Variant live-columns -Pairs 8 -OutputDirectory "$pairDir/live"
} finally {
    $env:CHECKOUT_GRID_WORKER = $null
}
~~~

The [four-column grid](Verification/GridStressLiveColumns.xaml) includes
two strings, a calculated label and a quantity total. `Add1Ms` and `Add64Ms`
include notifications, layout and dispatcher work after each batch, excluding
row construction. `InputP95Ms` measures input-priority callback delay. The
probe checks displayed and accessible totals and races worker writes against
row reuse outside the timings.

For the [longer edit comparison](../../docs/BindingComparison.md#visible-direct-grids-in-37),
use 256 steps, `live` and eight pairs. `EditMs` and `EditP95Ms` cover whole
edits. `BeginCallMs` and `CommitCallMs` time synchronous WPF calls.
`BeginPumpMs` and `CommitPumpMs` include the wait for `ContextIdle`.
`EditInputMs` includes finding the editor and changing its text. Each
phase has its own median, so the values need not add up to `EditMs`.

### Measure updates from a worker

Set `$env:CHECKOUT_GRID_WORKER` before the paired `compiled` or `light`
replay. Keep the same mode on both builds. The separate `live-columns`
case above accepts only `1` and `live`.

| Worker setting | Warmup / measured bursts | UI behavior |
| --- | ---: | --- |
| `1` or `live` | 16 / 64 | Wait for the producer or drain updates concurrently |
| `sustained` or `sustained-live` | 1,024 / 256 | Same two schedules with a longer warmup |
| `recycled` | 16 / 64 | Time the first update after switching to disjoint rows |

A normal burst updates two properties on 16 visible rows eight times.
`recycled` changes each property once and excludes scrolling. Compare
`WorkerTotalMs` for end-to-end latency and keep UI and worker allocations
separate. `WorkerPosts` counts posts during an untimed backlog burst.
`WorkerNormalPosts` and `WorkerIdlePosts` separate direct and idle delivery.

To isolate forced layout, set `$env:CHECKOUT_GRID_LAYOUT = '1'` on both
sides. `PumpMs` includes forced layout (`LayoutMs`) and the remaining
dispatcher work (`AfterLayoutMs`). Set both environment variables to
`$null` before a normal replay.

## Reproduce historical comparisons

The numbers below describe particular Windows x64 runs on .NET 11. They
are historical measurements of the listed versions. For later results
see [Binding comparison](../../docs/BindingComparison.md#performance-measurements).

### Build a package pair

Use `$checks` and `$work` from the [verification setup](#check-the-workflow-on-a-private-desktop).
Choose the two versions for the workload. For a local package, also pass
`"-p:CheckoutLocalFeed=$feed"` to the build with its matching Controls package
in the feed. Start with a fresh pair directory and no worker or layout overrides.

~~~powershell
$versions = '3.7.0', '3.8.0'
$pairDir = Join-Path $work ("pair-" + [guid]::NewGuid())
foreach ($version in $versions) {
    dotnet build -c Release --artifacts-path "$pairDir/$version" @checks `
        "-p:CheckoutPackageVersion=$version" "-p:RestorePackagesPath=$pairDir/packages" `
        -p:TypedXamlDirectBindings=true -p:TypedXamlDirectTwoWayBindings=true
    if ($LASTEXITCODE) { throw "Checkout build failed for $version" }
}
$before, $after = foreach ($version in $versions) {
    "$pairDir/$version/bin/EquipmentCheckout/release/EquipmentCheckout.dll"
}
$pair = @{ BeforeDll = $before; AfterDll = $after }
$env:CHECKOUT_GRID_ROWS = '250000'
$env:CHECKOUT_GRID_STEPS = '32'
$env:CHECKOUT_STRESS_SEED = '72931'
~~~

### Compare 3.7 and 3.8 grid interactions

Use the 3.7.0 and 3.8.0 pair above. Check the operations before timing
all six launch orders on a quiet machine.

~~~powershell
./eng/Compare-CheckoutGrid.ps1 @pair -Variant workflow -IncludeStock -ValidateOnly -OutputDirectory "$pairDir/check"
./eng/Compare-CheckoutGrid.ps1 @pair -Variant workflow -IncludeStock -Pairs 6 -OutputDirectory "$pairDir/runs" |
    Export-Csv "$pairDir/workflow.csv"
~~~

The [runner](Verification/GridStressWorkflow.cs) validates two iterations
per operation without timing. Expect 17 records across three processes.
Timed runs use eight warmups and 32 measurements per operation through
dispatcher idle with 250,000 rows and 24 realized rows.

- [3.7](Verification/GridWorkflow37.xaml) refreshes twice for two bound
  filters. [3.8](Verification/GridWorkflow38.xaml) batches them with
  `DeferFilterRefresh`. WPF uses one handwritten `ListCollectionView.Filter`.
- Row replacement checks [Count, Sum and Max](Verification/GridWorkflowSummaries.xaml)
  with one WPF replacement notification. The filtered view retains half
  the rows. These summaries have no stock baseline.

The table shows medians of the six per-process **median / p95 times in ms**.
The last column counts rounds with a lower median in the local 3.8.0 build.

| Operation | WPF | 3.7.0 | 3.8.0 | Faster in 3.8 |
| --- | ---: | ---: | ---: | ---: |
| Apply both bound filters | 81.63 / 101.91 | 89.54 / 141.86 | 88.03 / 133.27 | 4/6 |
| Clear both bound filters | 49.31 / 67.84 | 65.41 / 86.13 | 61.65 / 109.32 | 4/6 |
| Open and commit a numeric edit | 2.91 / 3.37 | 2.53 / 3.01 | 2.50 / 3.67 | 4/6 |
| Replace a row with summaries | — | 3.16 / 3.94 | 0.50 / 0.63 | 6/6 |
| Replace a row in a filtered view with summaries | — | 5.47 / 6.34 | 3.87 / 6.11 | 5/6 |

Replacing an unfiltered row cost an extra 120 UI-thread bytes. Batching
saved about 2 MB per filter apply or clear. WPF had lower filter medians.
The higher p95 times for clearing filters and editing reversed in a second
run of six pairs with 64 iterations and no stock process. Clearing fell
from 75.83 to 72.94 ms and editing from 2.74 to 2.22 ms in that run.

Six fresh 3.8 processes repeated 32 measurements after paste fixes. The
[header controls](Verification/GridWorkflowHeaders.xaml) use different
inputs from the bound filters. `GridPaste.TryPaste` receives a 16 × 2 block
directly. A negative final value must leave all rows unchanged. Allocations
are medians of per-process mean UI-thread bytes per operation.

| 3.8.0 operation | Median / p95 (ms) | Allocated |
| --- | ---: | ---: |
| Apply both header filters | 36.24 / 54.15 | 6,737.0 KiB |
| Clear both header filters | 31.97 / 59.59 | 6,825.0 KiB |
| Paste a 16 × 2 block | 1.01 / 1.49 | 303.2 KiB |
| Reject the final cell | 0.07 / 0.10 | 8.1 KiB |

### Recheck the 3.8 workflows

For [3.8.0 versus 3.9.0](../../docs/BindingComparison.md#grids-and-forms-in-39),
rerun the [pair setup](#build-a-package-pair) with those versions. Any
baseline from 3.8 onward requires `-BaselineRoute Deferred`. Both builds
then check one refresh, header filters and paste. Expect 21 records per
round with stock included.

~~~powershell
./eng/Compare-CheckoutGrid.ps1 @pair -Variant workflow -BaselineRoute Deferred -IncludeStock -ValidateOnly -OutputDirectory "$pairDir/check39"
./eng/Compare-CheckoutGrid.ps1 @pair -Variant workflow -BaselineRoute Deferred -IncludeStock -Pairs 6 -OutputDirectory "$pairDir/runs39" |
    Export-Csv "$pairDir/workflow39.csv"
$env:CHECKOUT_GRID_STEPS = '64'
./eng/Compare-CheckoutGrid.ps1 @pair -Variant workflow -BaselineRoute Deferred -Pairs 6 -OutputDirectory "$pairDir/repeat39" |
    Export-Csv "$pairDir/repeat39.csv"
~~~

### Measure header typing

With the 3.8.0 and 3.9.0 builds, alternate process order over six rounds.
Reuse this loop for [save and switch](#measure-switching-between-edited-loans)
by changing the first two lines.

~~~powershell
$env:CHECKOUT_GRID_VARIANT = 'header-typing'
$env:CHECKOUT_GRID_STEPS = '16'
foreach ($round in 1..6) {
    $order = if ($round % 2) { $before, $after } else { $after, $before }
    foreach ($app in $order) {
        $side = if ($app -eq $before) { 'before' } else { 'after' }
        $out = "$pairDir/$env:CHECKOUT_GRID_VARIANT-$round-$side"
        ./eng/Test-CheckoutPopups.ps1 -AppDll $app -OutputDirectory $out -Probe Stress -StressCase grid-live
    }
}
~~~

Six synthetic updates spell `camera` at 70 ms intervals after three warmups.
[3.9](Verification/GridHeader39.xaml) sets a 120 ms delay and
[3.8](Verification/GridWorkflowHeaders.xaml) keeps its original timing.
Compare resets, UI bytes per burst, input callback wait and time from final
input to settled results. This excludes physical keystrokes and presentation.

### Find a row while keeping the current draft

Run the 3.9.0 side of the same pair. The [Find view](Verification/Grid39Probe.xaml)
checks supplier labels, nested customer names, the marker, accessibility,
selection, totals and inclusive quantity bounds. The [large-grid probe](Verification/GridFind39.xaml.cs)
interrupts a scan, finds the last row and checks a missing term. `LastRow`
and `Missing` include dispatcher work through context idle. `InputWait`
times a synthetic input-priority callback.

~~~powershell
$env:CHECKOUT_GRID_VARIANT = 'find'
$env:CHECKOUT_GRID_STEPS = '16'
./eng/Test-CheckoutPopups.ps1 -AppDll $after -OutputDirectory "$pairDir/find" -Probe Stress -StressCase grid-live
~~~

### Measure switching between edited loans

Run the [alternating loop](#measure-header-typing) with
`$env:CHECKOUT_GRID_VARIANT = 'save-switch'` and `$env:CHECKOUT_GRID_STEPS = '32'`
on the same 250,000-row pair. The [selection test](Verification/GridStressSelection.cs)
edits the borrower and switches between the first two sorted loans.
After eight warmups it times the selection request through dispatcher idle.
Each switch must save once and open the requested draft. The handler completes
immediately. Use the [SQLite workflow](#check-the-workflow-on-a-private-desktop)
for persistence and reloading.

### Compare supplier lookups and enum columns

Rebuild the [pair](#build-a-package-pair) with **3.3.0 and 3.5.0**. These
routes require the older resource-based baseline. The 3.5 candidate used a
bound supplier list and inferred enum editor. Stock used `DataGridComboBoxColumn`.
Each step scrolls and updates 16 visible rows, with a selection commit every
fourth step. The runner checks the actual editor route, labels and stored values.

~~~powershell
$env:CHECKOUT_GRID_STEPS = '128'
./eng/Compare-CheckoutGrid.ps1 @pair -Variant lookup -IncludeStock -Pairs 12 -OutputDirectory "$pairDir/lookup"
./eng/Compare-CheckoutGrid.ps1 @pair -Variant enum -IncludeStock -Pairs 12 -OutputDirectory "$pairDir/enum"
~~~

Both typed builds enabled direct reads and edits with the shared queue off.
Each workload ran twice per launch order. Times are medians of 12 process
medians and allocations are medians of per-process UI-thread means per update.

| Workload | Stock WPF | 3.3.0 | 3.5.0 candidate |
| --- | ---: | ---: | ---: |
| Enum update | 3.43 ms | 3.55 ms | 1.68 ms |
| Enum update allocations | 292 KiB | 293 KiB | 156 KiB |
| Enum scroll | 1.67 ms | 1.69 ms | 1.19 ms |
| Enum full edit | 4.69 ms | 4.75 ms | 4.44 ms |
| Supplier update | 6.52 ms | 6.50 ms | 4.12 ms |
| Supplier update allocations | 782 KiB | 785 KiB | 458 KiB |
| Supplier scroll | 2.38 ms | 2.38 ms | 1.90 ms |
| Supplier enter edit | 1.94 ms | 2.01 ms | 2.09 ms |
| Supplier full edit | 5.21 ms | 5.45 ms | 4.78 ms |

Supplier edit entry took 0.15 ms longer than stock, while a full edit took
0.44 ms less, using unrounded medians. The probe changes selection
programmatically. Timings include layout and dispatcher work and exclude
opening the popup and GPU presentation.
