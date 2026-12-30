# Equipment Checkout

A .NET 11 WPF app that tracks equipment loans with EF Core and embedded SQLite. Open `EquipmentCheckout.exe` to start with four example loans. Both editors share the same ViewModel, local database and theme.

[Run from source](#run-the-demo) · [Build a standalone Windows app](#build-a-standalone-windows-app)

| Stock WPF | Typed XAML |
| --- | --- |
| [Stock editor](Views/StockEditor.xaml) | [Compiled editor](Views/CompiledEditor.xaml) |
| `Text="{Binding EditorTitle}"` | `Text="{Bind EditorTitle}"` |

The app opens the Typed XAML editor by default. Use `--stock` to open the stock editor. Both use the same commands and checkout records.

If another window changes a loan, **Save** and **Remove** check the values
you opened against the SQLite row. A conflict leaves your draft open and
the other window's changes intact. Copy any edits you want to keep before
reopening the app or using **Reload** in the optional loan workspace.

![Equipment Checkout showing the loan list and the selected checkout editor](checkout.png)

### Verify an edit and save in 3.10

With the 3.10 CLI and packages available, run this from the sample folder.

```powershell
dotnet typed-xaml verify EquipmentCheckout.csproj --scenario EquipmentCheckout.Verification.LoanBindingScenario.EditAndSave
```

The [scenario](Verification/LoanBindingScenario.cs) opens the loan
workspace on a hidden presentation source in two processes. Each uses a
fresh in-memory SQLite database. It clears the borrower, confirms that
Save is disabled and checks the command explanation. It then corrects
the name, saves and reads the loan back. The [comparison](../../docs/BindingProfiler.md#verify-a-wpf-interaction)
requires matching observations and successful assertions on both runs.

### Check the 3.9 form and binding modes

The [loan workspace](Views/LoanWorkspace.xaml) uses typed validation and
save handlers. **New checkout**, its command palette entry and **Ctrl+N**
share one guard. With an unsaved draft, choose **Save** to wait for the
SQLite write or **Keep editing** to stay on the current loan. Versions
through 3.8 use the corresponding [compatibility views](Compatibility).

The [loan filter](Verification/LoanFilterProbe.xaml) and [its component](Verification/LoanFilterProbe.xaml.cs) exercise collection replacement, computed text, command availability and explicit checkbox updates. Run the workflow from this directory in a fresh output folder.

```powershell
dotnet run -c Release -p:CheckoutIncludeVerification=true -p:CheckoutIncludeControls=true -p:CheckoutPackageVersion=3.9.0 -p:TypedXamlDirectBindings=true -- --verify-workflow .\checkout-direct
```

Checkout opts into experimental two-way direct bindings when `TypedXamlDirectBindings=true`. In a regular app [enable both switches](../../docs/Upgrade3.md#1-opt-in-direct-bindings) for direct edits. Use `-p:TypedXamlDirectBindings=false` and a second output folder to check the default WPF path. Use `--verify` for the extended suite.

### Compare reactive models with MVVM Toolkit

Build the verification configuration below with the 3.7.0 packages. Run
`dotnet ./bin/Release/net11.0-windows/EquipmentCheckout.dll --benchmark-reactive`
in a fresh process. The [benchmark](Verification/ReactiveBenchmark.cs) alternates
the order across ten measured rounds after warmup. It checks notifications,
command availability, execution counts and validation outcomes. Each JSON line
reports elapsed milliseconds and current-thread allocated bytes. Compare
medians for the same operation and count. The save workload returns an already
completed task. The email workload measures 10,000 alternating invalid and
valid inputs, then 10,000 changes between two valid addresses.
The form workload alternates 5,000 email edits with 5,000 unvalidated note
edits while three other validated fields stay valid. Both models have the
same property and error listeners in that workload. The benchmark excludes
initialization, rendering and I/O. See the [RC1 comparison](../../docs/Roadmap.md#reactive-models-and-mvvm-toolkit).

Run `dotnet ./bin/Release/net11.0-windows/EquipmentCheckout.dll --benchmark-reactive-work`
for the [async and collection comparison](Verification/ReactiveWorkBenchmark.cs).
Each measured round suspends and completes 2,000 commands, cancels another
2,000, then measures 10,000 add/remove events and 10,000 source replacements.
A controlled gate completes inline so current-thread allocation counts include
the command continuation. Both models use the same gate. Toolkit forwards
collection changes with a cached handler and cached count notification.
The separate WPF workflow covers dispatcher delivery, repeated cancellation,
retry and changes to a 1,024-item list.

Run `dotnet ./bin/Release/net11.0-windows/EquipmentCheckout.dll --benchmark-reactive-progress`
for the [progress comparison](Verification/ReactiveProgressBenchmark.cs).
Each round isolates 2,000 warmed `ExecuteAsync` calls for plain and progress
commands (`plainMs` and `progressMs`). It also measures 2,000 complete command
lifetimes (`startMs`) and 100,000 same-thread reports (`reportMs`).
See the [startup comparison](../../docs/Roadmap.md#warm-command-startup).
The Toolkit model implements `IProgress<double>` itself and reuses the reporter.
The WPF workflow checks worker-thread delivery and stale reports after cancellation.

Run `dotnet ./bin/Release/net11.0-windows/EquipmentCheckout.dll --benchmark-reactive-items`
for the [row selection comparison](Verification/ReactiveItemsBenchmark.cs).
Each round changes 1,024 rows individually, then clears them in one batch.
A listener reads the selection count on each notification. Both models must
produce 1,024 live reads and one batched read. Toolkit uses hand-written
listeners for this fixed set of rows. The timed loops exclude setup and UI rendering.

### Compare selection and validation

Build the same verification sources against each local 3.x package with
`CheckoutIncludeVerification=true` and `TypedXamlDirectBindings=true`. The sample
also enables direct edits unless you override `TypedXamlDirectTwoWayBindings`.
Run each executable separately in Release.

```powershell
dotnet ./bin/Release/net11.0-windows/EquipmentCheckout.dll --benchmark-selection
dotnet ./bin/Release/net11.0-windows/EquipmentCheckout.dll --benchmark-validation
```

The selection probe checks the actual route for both the items and the
selection. It compares nullable values and supplier IDs with stock WPF during
late loading, removals, model changes, 1,000 pairs of edits and 100 reattachments.
The validation probe checks multiple errors, worker notifications, rejected
writes and model changes. It times 500 error-message refreshes and 2,000 edits
per case. The edit timings alternate which editor runs first over six measured
passes after warmup. Compare the same validation settings. The opt-out editor
deliberately has no native error display. Both probes use hidden windows and
report elapsed milliseconds and bytes allocated on the UI thread.

### Measure layout and worker text

In a 3.2 Release verification build with direct bindings enabled, run
`dotnet ./bin/Release/net11.0-windows/EquipmentCheckout.dll --benchmark-layout`.
Repeat with `-p:TypedXamlBatchWorkerText=true` on the build command to try
[worker text batching](../../docs/Upgrade3.md#batch-worker-text-updates-in-32-experimental).

The hidden view refreshes unchanged and alternating visibility and width
values. The probe checks local value replacements separately from timing,
then counts dirty layouts and actual measure and arrange passes. The text
test holds the UI thread until a worker finishes 1,024 notifications and
checks the final label. This measures a backlog. Live producers may see
several refreshes while the UI drains their updates. A separate untimed
check lets two producers publish while the UI drains and verifies the
last value after both finish. The retired-listener probe captures 128
handlers, replaces the data context and fires the captured event on a worker.
It checks that the recycled labels still show the new borrower.

### Compare worker notifications

Run this in a Release verification build. Compare the same sources with
`TypedXamlDirectBindings` on and off.

```powershell
dotnet ./bin/Release/net11.0-windows/EquipmentCheckout.dll --benchmark-worker-paths
```

The stream probe runs 64 bursts of 128 changes with the dispatcher active.
It checks the final text after each burst. Times are per burst, while reads
and allocations cover the full pass. Compare the stock label to the typed
label with and without `TypedXamlBatchWorkerText` on a direct build.
The ordered direct path must read every change, even while the dispatcher drains.

The recycled-row probe rebinds 128 labels, then sends one notification per
model. Compare named changes with `all=True`, which refreshes every property.
It measures rebinding, the first worker post and UI delivery separately for
mounted and never-loaded labels.

The `Pending` probe binds 128 mounted labels, queues worker changes and replaces
the models before the dispatcher runs. `first` counts UI bytes for the first
assignment of all 128 data contexts. `paused` and `after` count old models
still alive after forced collection before and after the dispatcher drains.
The probe also checks that every label shows its replacement value.

The separate loan probe sends 256 revisions to both a loan and its contact.
Neither revision counter appears in the UI. The full feed publishes each of
256 contact names. In snapshot mode the producer publishes only the final
name. This is an explicit change to the input stream. Use it only when
intermediate values have no meaning to the other subscribers. Both modes
verify both names and the derived city, then report worker and UI bytes.

### Measure shared binding paths

Use the verification build below with `TypedXamlDirectBindings=true`, then run

```powershell
dotnet ./bin/Release/net11.0-windows/EquipmentCheckout.dll --benchmark-shared-paths
```

The hidden host tests four values from one contact, then a wider layout
with ten readers, one editable field and two more readers. It counts listeners
and swaps contacts 10,000 times per pass. It also checks write-back, queued
changes after swapping back, nulls, reentrant updates and detachment.
Discard the first timing for each layout as warmup.
Use the same command on 3.0.0 and the candidate. Set `TypedXamlDirectBindings=false`
to measure the typed WPF path. No database is needed.

### Compare independent template instances

```powershell
dotnet ./bin/Release/net11.0-windows/EquipmentCheckout.dll --benchmark-template-paths
```

The verification build loads 128 instances sharing a row, sharing only a
contact or using independent sources. The `replace-contact` case alternates
two prebuilt contacts per row for 128 rounds. It checks all 16,384 reads
and verifies that direct listeners leave the previous contact. Each case
compares stock and typed templates, recycles alternate instances and
checks that detached direct listeners are removed.

### Measure controls and virtualization

Use the same Release verification build as the template comparison.
Enable `CheckoutIncludeControls=true` for the controls and loan workspace.
The probes use hidden windows and in-memory data.

```powershell
$app = './bin/Release/net11.0-windows/EquipmentCheckout.dll'
dotnet $app --benchmark-browser
dotnet $app --benchmark-browser scroll
dotnet $app --benchmark-controls
dotnet $app --benchmark-virtualization
```

- **Browser** opens the [loan browser](Views/LoanBrowser.xaml) with 4,096 returns
  in 64 groups after a smaller warmup. Timing stops at first layout. The probe
  then scrolls between groups and checks that a search preserves the selection.
  The grouped list uses `Virtualize="True"` to recycle WPF containers.
- **Browser scroll** measures 64 small steps with a direction change, then
  64 distant jumps in the browser and, with controls enabled, the workspace.
  Each step includes layout and the dispatcher drain through ApplicationIdle.
  The probe checks the visible loan and selection outside the timer, then
  visits both ends of the collection and returns to the selected row. The
  output includes the peak row count and UI-thread allocations in bytes.
- **Controls** keeps 12 items selected through 40 additions and removals.
  It alternates list selection and insertion through the bound collection,
  removes items through their chips and checks order, labels and bindings.
  Each pass checks button reuse 480 times. The next probe refines a
  `PropertyGrid` filter 256 times, always matching the equipment field.
  It counts dispatcher-wide layout events with only that grid mounted.
- **Virtualization** jumps 24 times in a recycling list of 4,096 loans.
  Each jump includes eight separately timed resizes. An unconstrained WPF
  `TextBlock` supplies the reference width outside the timer. Compare passes
  1–5 and 6–10 separately to see how warmup affects layout. Append `scroll`
  to the command to run 256 jumps at a fixed width instead.

For a before-and-after comparison, use the same probes with both packages,
keep the binding settings identical and alternate which build runs first.
The byte counts cover allocations on the UI thread.

### Stress the editor on a private desktop

From this folder, use PowerShell 7 on Windows with the 3.9.0 packages available. If you packed them locally, pass `-p:CheckoutLocalFeed=<absolute-feed-path>` to the build. Choose a fresh output directory for each run.

```powershell
dotnet build -c Release -p:CheckoutPackageVersion=3.9.0 -p:CheckoutIncludeVerification=true -p:CheckoutIncludeControls=true -p:TypedXamlImplicitProperties=true -p:TypedXamlImplicitExtensions=true -p:TypedXamlDirectBindings=true
./eng/Test-CheckoutPopups.ps1 -AppDll ./bin/Release/net11.0-windows/EquipmentCheckout.dll -Probe Stress -OutputDirectory ./artifacts/stress
```

For the full Checkout suite, use the same verification build with `-Probe Suite`.
The suite uses SQLite in the output folder,
runs both editors and the extended binding probes, checks focus, window
lifetime, composition and popups, then runs the stress cases below. Each
probe gets a private desktop and its own log. `-Probe Extended` runs just
the workflow and extended binding probes. The `Controls` probe is for the
separate ControlsSmoke executable.

```powershell
$dll = './bin/Release/net11.0-windows/EquipmentCheckout.dll'
./eng/Test-CheckoutPopups.ps1 -AppDll $dll -Probe Suite -OutputDirectory ./artifacts/suite
```

Keep one Checkout source tree. To compare packages, build into separate
artifact folders with the same SDK, configuration and verification flags.
Pass each build's DLL to the runner with a fresh output directory and the
same seed. Measure the live grid separately to avoid concurrent workloads.

Each case runs in a separate process. Add `-StressCase grid,swap` to select individual cases.

| Case | What it checks |
| --- | --- |
| `grid` | ItemBindingGroup cancellation, row commits, 50,000 rows, viewport recycling, replacement and collection of retired rows |
| `swap` | 2,048 model changes per path with delayed writes, background notifications and reattachment |
| `memory` | Mounted and never-mounted editors, cancellation, validation, and weak references while the models remain alive |
| `mixed` | Seeded edits, collection changes, tabs, drop-downs, resizing, split panes and transitions |

To replay a mixed run, set `$env:CHECKOUT_STRESS_SEED` and `$env:CHECKOUT_STRESS_STEPS` to the logged values before launching the script. The seed reproduces actions. Dispatcher timing can vary. For a longer memory run set `$env:CHECKOUT_MEMORY_BATCHES = 50` and use `$env:CHECKOUT_MEMORY_VARIANT = 'stock'` or `'compiled'` in separate runs. Batch zero warms caches. Collection of retired objects is the pass criterion. Heap and private bytes are informational.

### Replay a live virtualized DataGrid

Use `-Probe Stress -StressCase grid-live` with the verification build above. This extra case runs on 2.10 and later and stays out of the default stress suite. It uses in-memory checkout drafts and a private desktop.

```powershell
$env:CHECKOUT_GRID_ROWS = '1000000'
$env:CHECKOUT_GRID_STEPS = '256'
$env:CHECKOUT_STRESS_SEED = '72931'
$env:CHECKOUT_GRID_VARIANT = 'both'
./eng/Test-CheckoutPopups.ps1 -AppDll ./bin/Release/net11.0-windows/EquipmentCheckout.dll -Probe Stress -StressCase grid-live -OutputDirectory ./artifacts/grid-live
```

To compare two builds of the same source, point the runner at their output DLLs.
It alternates the order of each pair, checks the grid, row count, step count
and seed, and keeps a log per process. Times are per-run medians in milliseconds.
Commit time includes layout of the display cell that replaces the editor.
`EditBytes` is the mean UI thread allocation per edit. Use a fresh folder.

```powershell
./eng/Compare-CheckoutGrid.ps1 -BeforeDll $before -AfterDll $after -Variant compiled -Pairs 4 -OutputDirectory ./artifacts/paired
```

Add `-IncludeStock` to compare both builds with plain WPF from the after
build. The default becomes six rounds so each launch order runs once.
`-Variant compiled` uses stock cell templates as the reference.
`-Variant light` uses native WPF text columns instead. Keep those two
comparisons separate because the latter creates editors only on demand.

### Compare 3.7 and 3.8 grid interactions

From the Checkout directory, set `$work` to a fresh absolute output path
and `$feed` to your local package folder. Include both the main and Controls
packages for a local build. Run the untimed check first, then use a quiet
machine for the six balanced launch orders.

```powershell
foreach ($version in '3.7.0', '3.8.0') {
    dotnet build EquipmentCheckout.csproj -c Release --artifacts-path "$work/$version" `
        -p:CheckoutPackageVersion=$version -p:CheckoutLocalFeed="$feed" -p:RestorePackagesPath="$work/packages" `
        -p:CheckoutIncludeVerification=true -p:CheckoutIncludeControls=true `
        -p:TypedXamlImplicitProperties=true -p:TypedXamlImplicitExtensions=true `
        -p:TypedXamlDirectBindings=true -p:TypedXamlDirectTwoWayBindings=true
    if ($LASTEXITCODE) { throw "Failed to build Checkout with $version" }
}
$before = "$work/3.7.0/bin/EquipmentCheckout/release/EquipmentCheckout.dll"
$after = "$work/3.8.0/bin/EquipmentCheckout/release/EquipmentCheckout.dll"
$env:CHECKOUT_GRID_ROWS = '250000'
$env:CHECKOUT_GRID_STEPS = '32'
$env:CHECKOUT_STRESS_SEED = '72931'
./eng/Compare-CheckoutGrid.ps1 -BeforeDll $before -AfterDll $after -Variant workflow -IncludeStock -ValidateOnly -OutputDirectory "$work/check"
./eng/Compare-CheckoutGrid.ps1 -BeforeDll $before -AfterDll $after -Variant workflow -IncludeStock -Pairs 6 -OutputDirectory "$work/runs" | Export-Csv "$work/workflow.csv"
```

The [runner](Verification/GridStressWorkflow.cs) hosts a hidden virtualized
grid on a private desktop. `-ValidateOnly` runs each operation twice and
checks the results without collecting timings. With `-IncludeStock` this
produces 17 records across three processes. Timed runs warm up each operation
eight times, include dispatcher work through context idle and report the
median, p95 and mean UI-thread bytes per operation in each process.

* `FilterApply` and `FilterReset` change a text filter and an enum filter
  together. [3.7](Verification/GridWorkflow37.xaml) refreshes twice.
  [3.8](Verification/GridWorkflow38.xaml) uses `DeferFilterRefresh` for a
  single refresh. The plain WPF reference sets or removes a single handwritten
  `ListCollectionView.Filter`. `Edit` opens and commits a numeric cell.
* `Replace` and `ReplaceFiltered` replace one row with a new maximum while
  checking `Count`, `Sum` and `Max` in the [headers](Verification/GridWorkflowSummaries.xaml).
  The filtered run keeps every other row. The runner requires one WPF
  `Replace` notification per change. Plain WPF has no built-in summaries.
* `HeaderApply` and `HeaderReset` use the actual [3.8 header controls](Verification/GridWorkflowHeaders.xaml).
  `Paste` and `RejectPaste` pass 16 rows by two columns directly to
  `GridPaste.TryPaste` without accessing the clipboard. The application
  validates the batch before publishing changes. A negative final value
  must leave all rows unchanged. These four operations have no 3.7 baseline.

One Windows x64 machine running .NET 11 completed six balanced rounds with
250,000 rows, 24 realized rows and 32 measured iterations per operation.
Times are **median / p95 in milliseconds**. Each figure is the median of the
six per-process statistics. The last column counts rounds where the local
3.8.0 build had a lower median than 3.7.0.

| Operation | WPF | 3.7.0 | 3.8.0 | Faster in 3.8 |
| --- | ---: | ---: | ---: | ---: |
| Apply both bound filters | 81.63 / 101.91 | 89.54 / 141.86 | 88.03 / 133.27 | 4/6 |
| Clear both bound filters | 49.31 / 67.84 | 65.41 / 86.13 | 61.65 / 109.32 | 4/6 |
| Open and commit a numeric edit | 2.91 / 3.37 | 2.53 / 3.01 | 2.50 / 3.67 | 4/6 |
| Replace a row with summaries | — | 3.16 / 3.94 | 0.50 / 0.63 | 6/6 |
| Replace a row in a filtered view with summaries | — | 5.47 / 6.34 | 3.87 / 6.11 | 5/6 |

The clearest improvement was replacing a row without a filter, at a cost
of 120 extra UI-thread bytes per operation. Batching the two filter changes
saved about 2 MB per apply or clear. The handwritten WPF filter still had
lower medians. Clearing filters and editing had higher p95 times in 3.8.

Those p95 increases did not repeat in a separate check using the same
builds and seed, six alternating pairs, 64 iterations and no stock process.
Clearing filters took 75.83 ms at p95 in 3.7 and 72.94 ms in 3.8. Editing
took 2.74 ms and 2.22 ms respectively. Each 3.8 p95 was lower in five of
six pairs. The two runs give no consistent direction for these tail times.

After the paste validation fixes, six fresh 3.8 processes repeated the
workflow with the same 250,000 rows, seed and 32 measured iterations.
The table below reports those runs. Header filters use different inputs
from the bound-filter comparison. The allocation column shows the median
of the six UI-thread means per operation.

| 3.8.0 operation | Median / p95 (ms) | Allocated |
| --- | ---: | ---: |
| Apply both header filters | 36.24 / 54.15 | 6,737.0 KiB |
| Clear both header filters | 31.97 / 59.59 | 6,825.0 KiB |
| Paste a 16 × 2 block | 1.01 / 1.49 | 303.2 KiB |
| Reject the final cell | 0.07 / 0.10 | 8.1 KiB |

### Recheck the 3.8 workflows

When both builds use 3.8 or newer, add `-BaselineRoute Deferred` to the
workflow comparisons. Both must then exercise header filters and paste,
and both must refresh once per filter change. Including stock WPF produces
21 records per round. With Controls 3.9 the separate Checkout smoke test
runs the same [allocation rules](Verification/CheckoutAllocationPaste.cs)
for paste and fill-down on stock and compiled columns.

To repeat the [3.9 measurements](../../docs/BindingComparison.md#grids-and-forms-in-39),
use the build loop above with `3.8.0` and `3.9.0`. Keep the same row count,
step count and seed. Use a fresh output directory for each command.

```powershell
$before = "$work/3.8.0/bin/EquipmentCheckout/release/EquipmentCheckout.dll"
$after = "$work/3.9.0/bin/EquipmentCheckout/release/EquipmentCheckout.dll"
$replay = @{ BeforeDll = $before; AfterDll = $after; Variant = 'workflow'; BaselineRoute = 'Deferred' }
./eng/Compare-CheckoutGrid.ps1 @replay -IncludeStock -ValidateOnly -OutputDirectory "$work/check39"
./eng/Compare-CheckoutGrid.ps1 @replay -IncludeStock -Pairs 6 -OutputDirectory "$work/runs39" | Export-Csv "$work/workflow39.csv"
$env:CHECKOUT_GRID_STEPS = '64'
./eng/Compare-CheckoutGrid.ps1 @replay -Pairs 6 -OutputDirectory "$work/repeat39" | Export-Csv "$work/repeat39.csv"
```

### Measure header typing

Build the verification project as above with 3.8.0 and 3.9.0 in a fresh
workspace. Run from this directory, alternating the order between rounds.

```powershell
$env:CHECKOUT_GRID_VARIANT = 'header-typing'
$env:CHECKOUT_GRID_ROWS = '250000'
$env:CHECKOUT_GRID_STEPS = '16'
foreach ($round in 1..6) {
    $order = if ($round % 2) { '3.8.0','3.9.0' } else { '3.9.0','3.8.0' }
    foreach ($version in $order) {
        $app = "$work/$version/bin/EquipmentCheckout/release/EquipmentCheckout.dll"
        ./eng/Test-CheckoutPopups.ps1 -AppDll $app -OutputDirectory "$work/typing-$round-$version" -Probe Stress -StressCase grid-live
    }
}
```

On a private desktop the producer queues six updates spelling `camera`,
70 ms apart. The [3.9 grid](Verification/GridHeader39.xaml) opts into a
120 ms delay. The [3.8 grid](Verification/GridWorkflowHeaders.xaml) uses
the original timing. Each process warms up three times. Compare resets,
UI-thread bytes per burst, dispatcher wait for input callbacks and time
from the last input to settled results. These are synthetic inputs. The
test does not measure physical keystrokes or screen presentation.

### Find a row while keeping the current draft

The [Find probe](Verification/Grid39Probe.xaml) searches supplier labels
and nested customer names. It checks the marker, accessible status, current
selection and totals, then applies inclusive quantity bounds. The
[large-grid probe](Verification/GridFind39.xaml.cs) also interrupts a
pending scan, checks the last row and a missing term, and verifies that
input can run before the scan ends. `LastRow` and `Missing` include
dispatcher work through context idle. `InputWait` times a synthetic
callback at input priority. Use the same build and settings as above.

```powershell
$env:CHECKOUT_GRID_VARIANT = 'find'
$app = "$work/3.9.0/bin/EquipmentCheckout/release/EquipmentCheckout.dll"
./eng/Test-CheckoutPopups.ps1 -AppDll $app -OutputDirectory "$work/find" -Probe Stress -StressCase grid-live
```

### Measure switching between edited loans

Reuse the two builds from the header test. Run each pair with the following
settings and a fresh directory for each `$round` and `$version`.

```powershell
$env:CHECKOUT_GRID_VARIANT = 'save-switch'
$env:CHECKOUT_GRID_ROWS = '250000'
$env:CHECKOUT_GRID_STEPS = '32'
$app = "$work/$version/bin/EquipmentCheckout/release/EquipmentCheckout.dll"
./eng/Test-CheckoutPopups.ps1 -AppDll $app -OutputDirectory "$work/switch-$round-$version" -Probe Stress -StressCase grid-live
```

The [selection test](Verification/GridStressSelection.cs) edits the borrower in
the live workspace and alternates between the first two loans in a sorted grid.
It times the selection request through the dispatcher's next idle period,
including the two key checks and opening the new draft. It checks selection,
details, the draft and one save per iteration. The in-memory handler completes
immediately. The separate SQLite workflow checks persistence and reloading.
Eight warmups precede each measured run.

### Compare supplier lookups and enum columns

The 3.4 verification views cover [lookups](Verification/GridLookup34.xaml),
[editors](Verification/GridEditor34Probe.xaml), [search, sort and validation](Verification/GridQuery34.xaml)
and [saved layouts](Verification/GridLayout34Probe.xaml). Build this same
Checkout source twice in separate Release output folders, first with package
3.3.0 and then with your local 3.5 package. Use `-p:CheckoutIncludeVerification=true`
and `-p:CheckoutIncludeControls=true` for both builds. The 3.3 comparison
uses the original supplier resource from the controls example. Keep the same
binding flags in both builds. Point `$before` and `$after` to the respective
`EquipmentCheckout.dll` files. The script checks which columns actually ran.

With 3.7 or later, the [calculated grid](Verification/Grid37Probe.xaml) starts
with a search for North Marine. Changing the camera quantity from two to three
changes the filtered daily total from 85.00 to 110.50. The probe then replaces
the customer and changes the supplier directory while the filter is active.

With 3.5 or later, the workflow also runs the [grid and form probe](Verification/Grid35Probe.xaml).
It edits the original number behind a formatted label and checks the displayed
and copied values. It also verifies filtered totals after edits and model
changes, the header's accessible name and the form's save and revert cycle.

```powershell
$env:CHECKOUT_GRID_ROWS = '250000'
$env:CHECKOUT_GRID_STEPS = '128'
$env:CHECKOUT_STRESS_SEED = '72931'
./eng/Compare-CheckoutGrid.ps1 -BeforeDll $before -AfterDll $after -Variant lookup -IncludeStock -Pairs 6 -OutputDirectory ./artifacts/lookup
./eng/Compare-CheckoutGrid.ps1 -BeforeDll $before -AfterDll $after -Variant enum -IncludeStock -Pairs 6 -OutputDirectory ./artifacts/enum
```

The lookup replay has a key, a whole supplier and a read-only key column.
The 3.3 grid reads its choices from a static resource. The 3.5 grid binds to
the view model. Stock WPF uses native `DataGridComboBoxColumn` instances.
The enum replay uses a single status column. It compares the
[3.3 resource](Verification/GridStatusResource.xaml) with the inferred 3.5
editor and a stock WPF combo box column. It also checks that the 3.5 grid
uses a text label outside edit mode.

Both replays scroll, change 16 visible rows per step and commit a selection
every fourth step. They check the labels, stored value and number of realized
rows. Use `-Variant light` for the worker and layout measurements below.

These results are from one Windows x64 machine using .NET 11. Both Typed
XAML builds used `-p:TypedXamlDirectBindings=true` and
`-p:TypedXamlDirectTwoWayBindings=true` with the shared queue off.
Each workload ran 12 rounds, two for each launch order. Times are medians
of the 12 per-process medians. Allocation figures are medians of each
process's mean UI-thread allocations per update.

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

Compared with stock WPF, median updates took 51% less time for enum cells
and 37% less for supplier cells. Entering a supplier edit took 0.15 ms longer,
while a full edit took 0.44 ms less. Differences use unrounded medians.
The probe sets the selection programmatically. Timings include layout and
dispatcher work and exclude opening the popup and GPU presentation.

### Compare a visible grid with four direct columns

Build the same Checkout source twice in Release with verification enabled
and `TypedXamlDirectBindings=true`. Use `CheckoutPackageVersion=3.6.0`
and `3.7.0` for the summary comparison. To isolate scheduling, use
`3.7.0` twice and set `TypedXamlSharedDispatcherQueue=true` on the second
build only. Point `$before` and `$after` at separate output DLLs.

```powershell
$env:CHECKOUT_GRID_ROWS = '250000'
$env:CHECKOUT_GRID_STEPS = '64'
$env:CHECKOUT_STRESS_SEED = '72931'
$env:CHECKOUT_GRID_WORKER = '1'
./eng/Compare-CheckoutGrid.ps1 -BeforeDll $before -AfterDll $after -Variant live-columns -Pairs 8 -OutputDirectory ./artifacts/columns-backlog
$env:CHECKOUT_GRID_WORKER = 'live'
./eng/Compare-CheckoutGrid.ps1 -BeforeDll $before -AfterDll $after -Variant live-columns -Pairs 8 -OutputDirectory ./artifacts/columns-live
$env:CHECKOUT_GRID_WORKER = $null
```

The [four-column grid](Verification/GridStressLiveColumns.xaml) includes two
strings, a calculated label and a quantity total. `Add1Ms` and `Add64Ms`
include individual collection notifications, layout and a dispatcher drain
after each batch. They exclude row construction. The probe checks the
displayed and accessible total, then races worker writes against row reuse
outside the timings. `InputP95Ms` measures the wait for an input-priority
callback between two bursts of property changes. `WorkerPosts` always uses
a separate burst with the UI thread blocked, even in the live run.
For the longer [edit comparison](../../docs/BindingComparison.md#visible-direct-grids-in-37),
use `CHECKOUT_GRID_STEPS=256`, `CHECKOUT_GRID_WORKER=live`, eight pairs and
a fresh output folder. The replay edits every fourth step.

Use `EditMs` and `EditP95Ms` for the entire edit. The `live-columns` comparison
also reports the edit count and the median and 95th percentile for each phase.
`BeginCallMs` and `CommitCallMs` time the synchronous WPF calls. `EditInputMs`
includes finding the editor and changing its text. `BeginPumpMs` and
`CommitPumpMs` include the wait for the dispatcher to reach `ContextIdle`.
The latter includes the final `UpdateLayout()` as well. These are elapsed
times, so a slow dispatcher turn can affect an edit even when the call
returns quickly. Each median comes from its own samples and the phase
medians need not add up to `EditMs`.

### Measure updates from a worker

For updates posted from another thread, set `$env:CHECKOUT_GRID_WORKER = '1'`
before the comparison. Build both packages against the same version of the
probe. After the normal replay, the producer changes two properties on 16
visible rows eight times per batch. The extra 64 batches report posting time,
dispatcher time and end-to-end latency. Worker and UI allocations are separate.
With `'1'` the UI waits for the producer, measuring a backlog. Set
`$env:CHECKOUT_GRID_WORKER = 'live'` to let the dispatcher process updates
while the producer runs. In this mode `WorkerPumpMs` measures only the time
after the UI continuation resumes. Use `WorkerTotalMs` to compare builds
in the same mode.

Use `$env:CHECKOUT_GRID_WORKER = 'sustained'` for a long-running backlog
or `'sustained-live'` to run the UI and producer together with the same warmup.
Both warm up with 1,024 bursts and measure 256. The shorter backlog and
live runs warm up with 16 bursts and measure 64. After every timed burst,
the probe checks the final producer values against both the model and the cells.

Use `$env:CHECKOUT_GRID_WORKER = 'recycled'` to measure the first worker
update after each scroll. The grid alternates between two disjoint sets of
rows before timing a single change to each of the two properties on 16 rows.
It excludes scrolling and initial binding, warms up for 16 bursts and measures
64. Compare this 32-change workload only with the same mode on the other build.

All modes use a separate untimed backlog burst to count producer posts.
`WorkerPosts` gives the total. `WorkerNormalPosts` and `WorkerIdlePosts`
separate direct delivery from WPF's `ContextIdle` work. `WorkerLayoutUpdates`
counts dispatcher-wide `LayoutUpdated` notifications while draining that
burst. Older builds leave that field blank. The template probes check the
text between two updates at `Normal` priority and again at `Input`, while
the WPF display column is still pending. With ordered direct bindings, the
first callback sees only the first row's direct updates. With
`TypedXamlSharedDispatcherQueue`, it sees the direct updates for both rows
because the producer finishes before the dispatcher starts draining.
The probes also verify that Undo cannot
restore different text from a worker refresh or a previous row.
These checks run after timing. To test direct labels with WPF editors, build with
`-p:TypedXamlDirectBindings=true -p:TypedXamlDirectTwoWayBindings=false`.
Set `$env:CHECKOUT_GRID_WORKER = $null` to return to the normal replay.

For a separate layout investigation, set `$env:CHECKOUT_GRID_LAYOUT = '1'`
before calling `Compare-CheckoutGrid.ps1`. `LayoutMs` measures a forced
`UpdateLayout()` after each UI batch and `AfterLayoutMs` measures the
remaining dispatcher work. `PumpMs` includes both. Forcing layout changes
scheduling, so keep both sides in the same mode. Clear the setting with
`$env:CHECKOUT_GRID_LAYOUT = $null` before a normal replay.

The defaults for a single `grid-live` run are 250,000 rows, 256 steps and both grids. For timing comparisons run `stock` and `compiled` in separate processes with matching seeds, alternate order and use fresh log folders. For 2.10 set `CheckoutPackageVersion=2.10.2` and disable direct bindings. For 3.3 compare both values of `TypedXamlDirectBindings`. The probe checks the actual cell binding paths. The text column still uses WPF even in direct mode.

On a v3 verification build with editable compact columns, set `$env:CHECKOUT_GRID_VARIANT = 'light'` and rerun the command with a fresh output directory. Compare `light` against `compiled` with the same seed and direct binding setting. Both time the same three columns. Use `native` for the matching stock WPF `DataGridTextColumn` layout with ordinary bindings. The template grid keeps a rename box in every realized row and writes on each keystroke. [The lightweight grid](Verification/GridStressLight.xaml) uses native text columns and defers text edits until commit. A separate untimed check includes numeric validation and the return checkbox. `both` still runs the original stock and compiled templates.

Checkout enables [WPF's weak-event memory optimization](../../docs/SimpleXaml.md#reduce-weak-event-allocations-on-net-11) for its .NET 11 process, including the stock comparison. To isolate its effect keep the same grid and rebuild with each setting below. Run each build in a fresh process and use the same row count, steps and seed.

| Build options | WPF cleanup |
| --- | --- |
| `-p:CheckoutWeakEventMemory=false` | Runtime defaults |
| No additional options | Lower-allocation weak-event cleanup |
| `-p:CheckoutCleanupScheduling=true` | Also change when WPF schedules cleanup, for experiments only |

The `GRID` result records the requested switches as `WeakEventMemory` and `CleanupScheduling`. `BeginCall` and `CommitCall` measure the synchronous WPF calls. `BeginPump` and `CommitPump` measure the dispatcher work immediately after each call. The combined intervals are `BeginEdit` and `Commit`. Compare `UiBytesPerStep` as well. It covers the full measured replay, including test assertions and value setup, divided by steps. Scheduled cleanup can run in later steps or after the replay.

Each step scrolls and changes two properties on 16 visible and 16 offscreen rows. Every fourth step commits an edit. After 16 warmup steps the `GRID` line reports median and p95 milliseconds and mean UI-thread bytes per batch. `Edits` covers one borrower edit from `BeginEdit` through row commit. `BeginEdit`, `Input` and `Commit` split that interval, including dispatcher work. `Input` uses a programmatic text change. The numeric and checkbox checks run outside the timer. `Setters` measures the writes alone. `Updates` includes those writes and dispatcher work through idle. These timings exclude GPU presentation. Separate checks cover worker notifications during recycling, live editing, validation recovery, cancel, filtering, sorting and collection of replaced models.

### Other package versions

The sample pins [TypedXaml.Wpf 3.0.0](https://www.nuget.org/packages/TypedXaml.Wpf/3.0.0)
so plain builds also work before a new release reaches NuGet. Use
`-p:CheckoutPackageVersion=3.9.0` for the current checks,
`-p:CheckoutPackageVersion=3.8.0` for the previous grid comparison or
`-p:CheckoutPackageVersion=2.10.2` to compare with the last 2.x release.
Versions 0.10 through 2.2 use the [previous editor](Compatibility/CompiledEditor21.xaml).
Earlier versions use the [original view](Compatibility/CompiledEditor.xaml).
The stock editor builds with ordinary WPF.

With 2.3 or later and compact syntax enabled, the
[project](EquipmentCheckout.csproj) selects the current editor. It declares
`LiveEditing="True"` once, checks label targets and uses `HasError(EditorForm)`
to guard Save. Escape cancels the draft and Ctrl+S saves it. The ViewModel
compares the draft with the saved values to show “Unsaved changes”.

~~~xml
<TextBox x:Name="EquipmentField" Label="_Equipment" MaxLength="100" Text="{Bind Draft.Equipment}" />
~~~

The [adaptive form check](Verification/CheckoutProductivityProbe.xaml) resizes
the editor while a field is invalid and exercises both summary navigation and
the first-error button. The [fixed breakpoint check](Verification/CheckoutFormProbe.xaml)
compares the positions of the inputs with explicit WPF.

## Search loans and group returns

Run `dotnet run -p:CheckoutPackageVersion=2.8.0 -- --collections`. Search for a borrower or
equipment, clear the query, then try a term with no matches. The grid
changes while the grouped list of returned equipment stays intact.
[LoanBrowser.xaml](Views/LoanBrowser.xaml) binds both to the same collection.
The workflow check compares results with a separate WPF collection view
and exercises loading and empty messages.

## Try the optional controls workspace

Run this command from the sample directory. For a local candidate, add
`-p:CheckoutLocalFeed=<absolute-feed-path>` before `--` and include both packages in the feed.

```powershell
dotnet run -p:CheckoutIncludeControls=true -p:CheckoutPackageVersion=3.9.0 -- --controls
```

Try searching for `tripod`, then clear the search. Select a row and change its quantity. Search stays disabled until you save or discard the draft. The default sample and stock comparison do not reference the optional package.

In [LoanWorkspace](Views/LoanWorkspace.xaml), press Ctrl+F to find a loan. Escape clears the search. Ctrl+K opens Commands. Type `copy` and press Enter, or use Ctrl+Shift+C to copy the saved loan ID. A message beside Copy ID confirms success or asks you to retry if the clipboard is busy. New drafts have no ID. Save and Discard use the same validation and confirmation as the form buttons.

With Controls 3.9, press **Ctrl+N** to start a new checkout. If the current
draft has edits, the shortcut and the **New checkout** button both ask
whether to save, discard or keep editing.
Change the borrower or quantity and use the links in **Unsaved changes** to
return to the edited fields. With Controls 3.8 or later, revert one field without
discarding the other edits. Select another loan to save, discard or keep
editing. Saving waits for the database write, then selects the matching loan
in the refreshed list. Controls 3.7 offers discard or keep editing.
Older packages use the [previous workspace](Compatibility/LoanWorkspace27.xaml).

To try the draft guard, edit the borrower and select another row. Choose **Keep editing**, then press Escape to discard. Ctrl+S validates the draft before saving. If someone changed the saved loan, **Reload** offers to replace your draft. The [grid probe](Verification/LoanColumns26.xaml) exercises supplier and quantity editors during verification.

## Try compact inventory columns

With verification enabled on 1.8.0 or later,
[CompactInventoryProbe.xaml](Verification/CompactInventoryProbe.xaml) uses a short
model name, a nested borrower path and an inferred checkbox. The
[verification code](Verification/CheckoutInventorySmoke.cs) compares the grid with
stock WPF, scrolls to distant rows, then counts realized containers in two
grouped lists of 2,000 items. The default demo excludes this probe.

With a [local 2.0 build](#try-a-local-library-build), the [loan editor](Verification/CompactLoanEditorProbe.xaml)
also opts two columns into editing. Its [offscreen check](Verification/CheckoutLoanEditorSmoke.cs)
compares native and compact edits, then reopens a dedicated SQLite database
to confirm the other records are unchanged. The [selection example](Verification/CompactSelectionProbe.xaml)
shares selected loans between a ListBox and a DataGrid, then shows a conditional summary.

## Run the demo

Install the .NET 11 SDK on Windows. From the repository root, switch to the
sample directory so its SDK selection takes effect.

~~~powershell
Set-Location samples/EquipmentCheckout
dotnet run
~~~

Installing `TypedXaml.Wpf` in your own project adds the build tooling. The checkout
app, EF Core and SQLite belong to this sample. Here, `dotnet run`
builds the dashboard, both editors, and their shared theme. To build and run the
sample's verification views in one command, see [Compare both editors](#compare-both-editors).

The app seeds a local SQLite database on first run at
`%LOCALAPPDATA%\TypedXaml\EquipmentCheckout\checkout.sqlite`.
Run `dotnet run -- --stock` to open the stock editor against the same records.

Windows CI runs the checkout workflow and extended binding probes against
fresh SQLite using both the published and candidate packages. It checks the
built app for Typed XAML tooling DLLs. [Package smoke script](../../eng/Test-EquipmentCheckoutPackage.ps1)

## Build a standalone Windows app

Run this command in the sample directory with the .NET 11 SDK on Windows.

~~~powershell
dotnet publish -c Release -p:PublishProfile=Standalone -o .\artifacts\standalone
~~~

Copy just `artifacts\standalone\EquipmentCheckout.exe` to a Windows x64 PC.
It includes the .NET desktop runtime and SQLite. The person opening the app
needs no SDK, runtime download, database install or server connection.
The first launch unpacks the bundled files under the user's temporary folder.
Loans stay in the [per-user database](#run-the-demo) when you replace the executable.

The .NET 11 SDK reports `NETSDK1244` when building this profile. It uses full
extraction so WPF can load `DirectWriteForwarder.dll` from disk.

## Reuse the checkout row

In the 1.5 verification views, [CheckoutRow.xaml](Verification/CheckoutRow.xaml)
defines the [dashboard](Views/Dashboard.xaml) row once. The dictionary sets
`tx:Scope.DefaultBindMode="OneTime"` because checkout records are immutable.
A recycled row or a new selection gives the template a new data context.

Both views import the dictionary with `<ResourceDictionary Source="CheckoutRow.xaml" />`
in their resources. The [list](Verification/CheckoutListView.xaml) supplies
checkouts and the [detail view](Verification/CheckoutDetailView.xaml) supplies
one selected checkout.

~~~xml
<ListBox ItemsSource="{tx:Bind Checkouts}" SelectedItem="{tx:Bind Selection, Mode=TwoWay}"
         ItemTemplate="{StaticResource CheckoutRow}" />
<ContentControl Content="{tx:Bind Selection}" ContentTemplate="{StaticResource CheckoutRow}" />
~~~

For a single default layout per type, remove `x:Key="CheckoutRow"`, `ItemTemplate`
and `ContentTemplate`. Keep the dictionary imports and the template's WPF
`DataType`. WPF will pick the row for each `Checkout` at runtime. Use the explicit
key when choosing between layouts for the same type or when you want the
compiler to check a particular template reference.

The [shared row check](Verification/CheckoutRowSmoke.cs) compares the rendered
pixels against stock WPF and verifies recycling, selection, replacing the model
and releasing both views. It writes `stock-row.png` and `shared-row.png` to
the [verification folder](#compare-both-editors).

## Open the typed checkout lookup

The checkout history lookup uses `tx:Call` for keyboard and button events.
Run `dotnet run -p:CheckoutIncludeCall=true -- --call-demo` from the sample directory. [Typed event example and command](../../docs/SimpleXaml.md#call-a-view-model-method-from-a-wpf-event)

## Try a local library build

Install the .NET 10 and .NET 11 SDKs on Windows and use PowerShell 7. The repository builds the library with .NET 10 and the sample uses .NET 11. From the repository root:

~~~powershell
git submodule update --init
$version = '2.8.0-local'
$feed = Join-Path (Get-Location).Path 'artifacts/local-packages'
dotnet pack src/TypedXaml.Wpf.Generator/TypedXaml.Wpf.Generator.csproj -c Release -o $feed -p:Version=$version -p:PackageVersion=$version
$packages = Join-Path (Get-Location).Path 'artifacts/checkout-packages'

Set-Location samples/EquipmentCheckout
dotnet restore --packages $packages -p:CheckoutPackageVersion=$version "-p:CheckoutLocalFeed=$feed"
dotnet build --no-restore -p:CheckoutPackageVersion=$version -p:CheckoutIncludeVerification=true
dotnet run --no-build -- --verify-grid
~~~

To include the prefix-free verification views, add
`-p:TypedXamlImplicitProperties=true` to the build command. Then run
`dotnet run --no-build -- --verify-workflow <folder>` to compare the
[prefix-free editor](Verification/ImplicitPropertiesProbe.xaml) and the
[prefixed editor](Verification/CompiledValidationProbe.xaml) against stock WPF.
The same verification build runs the [prefix-free theme](Verification/ImplicitCompactTheme.xaml),
[prefixed theme](Verification/CompiledCompactTheme.xaml) and
[stock theme](Verification/StockCompactTheme.xaml) through the same button
and row states, including simultaneous selection and disabled triggers.

This build includes the individual grid, template, supplier, and async probes.
The [compiled grid](Verification/CompiledGridProbes.xaml) shares one typed
`QuantityDisplay` template between two columns with different editing
policies. Use `--verify-grid` and `--verify-grid stock` to exercise both versions.
Use `--verify <folder>` to run the checkout workflow and extended binding probes together.
With 0.9.0 or newer, this also compares [stock WPF buttons](Verification/StockButtonCallProbe.xaml)
with [tx:Call buttons](Verification/CompiledButtonCallProbe.xaml). Two queued Save clicks
start one save. The button becomes available again when the save finishes.

Each loan has a Return button. Stock WPF binds to the parent draft's `ReturnCommand`
and passes the loan with `CommandParameter="{Binding}"`. Typed XAML calls
`Parent.Return(Item)` when both `Parent.CanEdit` and `Item.CanReturn` are true.
The probe changes both permissions and returns the second loan, then repeats with
a replacement draft.

With 1.2 or later, compare the [stock search](Verification/StockLoanSearchProbe.xaml)
with [Enter-to-submit and multi-selection](Verification/CompiledLoanSearchProbe.xaml).
Enter commits the pending text before calling Search. Both the list and grid share
one `ObservableCollection<LoanResult>` through sorting, scrolling and reloading.

~~~xml
<TextBox Text="{tx:Bind Equipment, Mode=TwoWay, UpdateSourceTrigger=LostFocus}"
         tx:TextBox.Submit="{tx:Call Search(), When='CanSearch'}" />
<ListBox ItemsSource="{tx:Bind Results}" SelectionMode="Multiple"
         tx:ListBox.SelectedItems="{tx:Bind SelectedLoans}" />
<DataGrid ItemsSource="{tx:Bind Results}" SelectionMode="Extended" SelectionUnit="FullRow"
          tx:DataGrid.SelectedItems="{tx:Bind SelectedLoans}" />
~~~

Compare the [stock loan actions](Verification/StockLoanActionsProbe.xaml) with
[the four control helpers](Verification/CompiledLoanActionsProbe.xaml). Clearing
the field updates the search text. A trimmed description gets a tooltip,
selection reveals a virtualized list item, and a double-click opens the loan
under the pointer. The [checks](Verification/CheckoutLoanActionsSmoke.cs) also
cover a recycled row, column headers and an active cell editor. They reopen
both typed views three times and check that WPF can release them while the
draft and its collections are still alive.

To try the shorter syntax, add `-p:TypedXamlImplicitExtensions=true` to the verification
build and run `--verify <folder>`. The [prefix-free view](Verification/ImplicitButtonCallProbe.xaml)
uses the same draft and tests as the stock and prefixed views. Toggling the checkbox updates
the draft and the return hint. Disabling edits in the draft clears the checkbox and hides the hint.

~~~xml
<CheckBox Content="Allow returns" IsChecked="{Bind CanEdit, Mode=TwoWay}" />
<TextBlock Text="Select a loan to return." Visibility="{Visible CanEdit}" />
<Button Content="Save checkout" Command="{Call SaveAsync(), When='CanSave'}" />
~~~

## Compare both editors

Run the [paired WPF smoke tests](Verification/AppSmoke.cs) with an absolute path
to a scratch folder:

~~~powershell
$render = Join-Path (Get-Location).Path 'artifacts/renders'
dotnet run -p:CheckoutIncludeVerification=true -- --verify $render
~~~

To check only what a user sees and saves, use `--verify-workflow $render` in
the same command. This also works after ejecting the app to stock WPF. The
full `--verify` run additionally checks how the Typed XAML compiler builds
its bindings.

With 1.5 or later, the [search probe](Verification/CompiledSearchProbe.xaml)
filters one ComboBox alongside a stock control using the same source.
The [receipt probe](Verification/CompiledReceiptProbe.xaml) selects bound text,
checks that a cancelled close leaves saved bounds alone and reopens the window
with valid, off-screen and damaged placement records.

With 1.3 or later, the [tree and history probe](Verification/CompiledTreeNavigationProbe.xaml)
selects a nested item, compares removal with stock WPF and checks that a
reader who scrolls up stays in place as history grows.

With 1.1.0 or later, the full run also checks the
[comparison view](Verification/CompiledValidationProbe.xaml) against both
editors. It exercises formatted text, conditional styling, inherited read-only
text fields and four selected DataGrid columns. Typing `oops` leaves the last valid quantity on the model. The
field drives the hint and the surrounding grid guards Save. The probe
compares layout with stock WPF spacer rows and columns, verifies the
view's live editing default and exercises selection with a routed keyboard
event. `lookup-before.png` and `lookup-after.png` show the same search
controls without and with the placeholder and empty template.

The test exercises the checkout workflow in both editors and writes `stock.png` and `compiled.png`.
It creates a separate SQLite database in the output folder. The [binding probes](Verification/BindingSmoke.cs)
cover typed paths, templates, converters and validation.

To run the workflow, popups, keyboard focus or text composition on a private
Windows desktop, build the sample with `-p:CheckoutIncludeVerification=true` and use
[Test-CheckoutPopups.ps1](eng/Test-CheckoutPopups.ps1). These probes use their
own test data. With 2.3 and compact syntax, the keyboard probe also checks
that focus survives resizing and that Tab reaches error links and skips a
cleared summary. Use `-Probe Workflow` with a fresh output directory for the
SQLite checkout workflow. It isolates shortcut tests from the active
desktop's keyboard state and saves the captures in the `workflow` subfolder.

~~~powershell
$appDll = (Resolve-Path bin/Debug/net11.0-windows/EquipmentCheckout.dll).Path
.\eng\Test-CheckoutPopups.ps1 -AppDll $appDll -OutputDirectory (Join-Path (Get-Location).Path 'artifacts/popup-check') -Probe KeyboardFocus
~~~
