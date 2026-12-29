# Compiled bindings and inline converters for WPF

These approaches all let a WPF view display a calculated value. They differ in when the expression is checked, where it runs, and how it fits into an existing view.

| Approach | What WPF runs | Where it fits | Documentation |
| --- | --- | --- | --- |
| Stock `Binding` | WPF resolves a property path at runtime and can call an `IValueConverter`. | Use ordinary bindings for runtime-selected sources. Put shared or unit-tested calculations in the ViewModel or a converter. | [WPF data binding](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/data/) |
| **TypedXaml.Wpf** | The build checks paths and expressions and generates C# accessors inside the app. Stock WPF still loads BAML and runs the binding. | Add checked paths, inline expressions, and layout shorthand alongside ordinary bindings with no extra runtime DLLs. | [Generated code and runtime behavior](NativePublication.md#read-a-generated-binding) |
| CompiledBindings.WPF | The build generates C# for `{x:Bind}`, one-time `{x:Set}`, event bindings, and awaiting `Task<T>`. | Use WinUI-style `{x:Bind}` syntax in WPF. | [CompiledBindings](https://github.com/levitali/CompiledBindings#xbind-markup-extension) |
| QuickConverter | A markup extension parses and compiles C#-like converter expressions at runtime. | Keep existing WPF bindings and add small converter expressions beside them in XAML. | [QuickConverter](https://github.com/JohannesMoersch/QuickConverter#quick-setup-steps) |

## The same calculation

Each example doubles `CheckoutModel.ItemCount`. With `INotifyPropertyChanged` on the model, the displayed number follows changes to the count.

In stock WPF, expose `DoubleItemCount` on the ViewModel and raise its change notification when `ItemCount` changes:

~~~xml
<TextBlock Text="{Binding DoubleItemCount}" />
~~~

With **TypedXaml.Wpf**, declare `xmlns:tx="urn:typed-xaml"` and set `tx:Scope.DataType="local:CheckoutModel"` on the view (or `DataType="CheckoutModel"` with 2.0 compact syntax):

~~~xml
<TextBlock Text="{= ItemCount * 2}" />
~~~

With **CompiledBindings.WPF**, declare `xmlns:mx="http://compiledbindings.com/x"`, add `mx` to `mc:Ignorable`, and set `mx:DataType="local:CheckoutModel"`:

~~~xml
<TextBlock Text="{x:Bind ItemCount * 2, Mode=OneWay}" />
~~~

With **QuickConverter**, declare `xmlns:qc="http://QuickConverter.CodePlex.com/"` and register `System` with `QuickConverter.EquationTokenizer.AddNamespace(typeof(object))` at startup:

~~~xml
<TextBlock Text="{qc:Binding '$P * 2', P={Binding ItemCount}}" />
~~~

Misspelling `ItemCount` fails at build time on the XAML line in **TypedXaml.Wpf** ([TX0201](Diagnostics.md#tx0201)) and **CompiledBindings.WPF**. In **QuickConverter**, a misspelling in `P={Binding ItemCount}` builds without error and leaves the text empty at runtime.

TypedXaml.Wpf also checks resource keys and value types, infers template and `DataGrid` row types, and expands compact `Grid` and `StackPanel` markup. See [WPF before and after](SimpleXaml.md).

## Performance measurements

### Grids and forms in 3.9

On one Windows x64 machine, the [Checkout selection test](../samples/EquipmentCheckout/README.md#measure-switching-between-edited-loans)
compared the published 3.8.0 packages with a local 3.9 build on .NET 11.
The grid held 250,000 sorted loans and realized five rows. After eight
warmups each process switched drafts 32 times. We alternated launch order
over six pairs and took the median of each process statistic.

| Save and switch | 3.8 | 3.9 |
| --- | ---: | ---: |
| Median time | 38.64 ms | 24.08 ms |
| p95 time | 50.95 ms | 30.54 ms |
| Mean UI-thread allocation per switch | 12,540,566 B | 542,049 B |

All six pairs had a lower median with the generated `Id` comparison. Both
versions check for duplicate keys twice. These times include the WPF view
and editor work with a completed in-memory save. Database latency and a
reload of the full list would add to the cost.

The [header typing test](../samples/EquipmentCheckout/README.md#measure-header-typing)
used the same row count and six alternating pairs. Each process queued the
six letters of `camera` 70 ms apart, three times to warm up and 16 times
for measurement. The 3.9 grid opted into `FilterHeaderDelay="120"`. The
default remains zero.

| Header typing | 3.8, no delay | 3.9, 120 ms delay |
| --- | ---: | ---: |
| View resets per six-letter burst | 6 | 1 |
| Mean UI-thread allocation per burst | 41.57 MB | 6.96 MB |
| p95 dispatcher wait for an input callback | 64.83 ms | 0.28 ms |
| Median time from last input to settled results | 70.42 ms | 160.35 ms |

The delay freed the dispatcher between keys and increased the wait for
the final results. The probe times synthetic callbacks, excluding the
keyboard and screen. Clearing a header still applies immediately.

Use [Find](../samples/EquipmentCheckout/README.md#find-a-row-while-keeping-the-current-draft)
to reveal a match without filtering. Across six 3.9 processes with 16
measured searches of each kind, the median time through dispatcher idle
was 43.40 ms to reveal the last of 250,000 rows and 26.48 ms for a miss.
The view never reset and the grid realized at most 24 rows.

The [fill-down probe](../tests/ControlsSmoke/GridFillBenchmark.cs) used
an offscreen 3.9 grid with 250,000 rows. A 1,000-row, two-column selection
produced 1,998 proposed changes. In six processes with 64 warmups and
32 samples each, preparing them took 5.78 ms and 195,136 bytes with
[fill down](GridPaste.md#fill-down-from-the-top-row-39). Pasting equivalent
text took 0.51 ms and 363,384 bytes. Fill preserves raw values and scans
the view for duplicate row references, even for a small selection. These
medians exclude layout, clipboard I/O and application writes.

The [workflow replay](../samples/EquipmentCheckout/README.md#recheck-the-38-workflows)
also checked existing edits, filters, summaries and paste. It used
250,000 rows, eight warmups and six balanced rounds per run. The first
run included stock WPF alongside both packages. The longer repeat used
the two packages only.

| Operation, p95 | 3.8, 32 iterations | 3.9, 32 iterations | 3.8, 64 iterations | 3.9, 64 iterations |
| --- | ---: | ---: | ---: | ---: |
| Apply header filters without delay | 82.50 ms | 93.78 ms | 36.38 ms | 35.06 ms |
| Replace a row in a filtered view | 4.71 ms | 5.38 ms | 3.07 ms | 3.00 ms |
| Reject a paste | 0.099 ms | 0.137 ms | 0.094 ms | 0.085 ms |

The higher p95 times did not repeat. Median times for all nine shared
operations differed by less than 3% in the longer run. Compare versions
within a run, as absolute times varied substantially between runs.

Separate .NET 10 Release probes measured narrower paths. The figures
below use different workloads and cannot be added to the selection result.

| Operation | 3.8 | 3.9 |
| --- | ---: | ---: |
| Rename one label in 50,000 lookup choices, median | 19.05 ms | 0.45 ms |
| UI bytes per rename | 1,214,376 B | 14,712 B |
| Edit the last field of a 200-field form, median through idle | 2.05 ms | 1.47 ms |
| UI bytes for 120 edits on that form | 9.72 MB | 6.37 MB |
| 10,000 unrelated or unchanged UI-thread direct-cell notifications, sharing off | 320,000 B | 0 B |

The rename probe used four balanced pairs with one realized label and no
active search. A changed **key** still required a rebuild and took about
16.5 ms in both versions. The [mixed form probe](../tests/ControlsSmoke/FormEditingProbe.cs)
kept a change summary visible. Four-field median and 50-field p95 times
were slightly higher in 3.9 (0.4% and 3.4%). The notification result measures
only the callback path, excluding rendering and input.

Six alternating pairs repeated the direct-cell and trigger probes. With
48 compiled template triggers receiving eight worker changes each, the
default in both versions was 48 posts and 18,432 worker bytes per burst.
Opting into `TypedXamlSharedDispatcherQueue` in 3.9 reduced this to one
post and 624 bytes. Fewer posts do not guarantee lower input latency.

See the [200-view build comparison](NativeDevelopment.md#benchmark-wpf-builds)
for compiler reuse with SDK generators.

### Grid filters and summaries in 3.8

In the [Checkout workflow replay](../samples/EquipmentCheckout/README.md#compare-37-and-38-grid-interactions),
replacing one of 250,000 rows with `Count`, `Sum` and `Max` summaries
took 3.16 ms in 3.7 and 0.50 ms in the local 3.8 build. These are medians
across six balanced rounds. The same operation with a filter keeping every
other row took 5.47 ms and 3.87 ms. Both scenarios kept the replacement
at the same view index. A view reset still requires a scan.

Batching two bound filter changes saved about 2 MB per operation. The p95
time for clearing them rose from 86.13 to 109.32 ms in the 32-iteration run,
then fell from 75.83 to 72.94 ms in a separate 64-iteration check without
stock WPF. The replay also covers header inputs, numeric edits and paste.

### Visible direct grids in 3.7

The [Checkout grid](../samples/EquipmentCheckout/Verification/GridStressLiveColumns.xaml)
started with 250,000 rows. It displayed equipment, an editable borrower, a
calculated label and a formatted quantity with a running sum. The window was
visible on a private Windows desktop. The probe checked the displayed and
accessible total, edited rows and recycled cells on every run.

**Appending rows.** With direct bindings enabled and the shared dispatcher
queue off, 3.7 took less time in all 16 pairs for both batch sizes. It reuses
unchanged blocks of the filtered view when a batch changes only the end.
The timings include collection notifications, layout and dispatcher work.
Building the row objects is outside the timed interval.

| Append workload | 3.6 median | 3.7 median | 3.6 p95 | 3.7 p95 | Paired time change |
| --- | ---: | ---: | ---: | ---: | ---: |
| One row | 2.809 ms | 0.444 ms | 3.235 ms | 0.537 ms | −84.2% |
| 64 rows | 3.100 ms | 0.695 ms | 3.509 ms | 0.805 ms | −77.4% |

Each run appended both batch sizes 64 times after four warmups. Each row
raised an individual collection notification, with one dispatcher drain per
batch. Every run finished with 254,420 rows and a total quantity of 12,466,107.
A reset or a change in the middle of a view with value summaries can still
require a scan. Grids with only `Count` summaries track additions, removals
and replacements from the view's collection notifications.

**Optional shared queue.** A separate comparison ran 3.7 with
[`TypedXamlSharedDispatcherQueue`](Upgrade3.md) off and on. A worker changed
two properties eight times on 16 visible rows. Each burst affected 48 cells,
including the calculated labels. All 24 pairs reduced the number of posts
in an untimed, blocked reference burst from 48 to 1.

| Mode | Queue off | Queue on | Worker allocations off / on | Faster with queue |
| --- | ---: | ---: | ---: | ---: |
| UI waits for producer | 3.699 ms | 3.429 ms | 55,424 / 592 B | 8 of 8 |
| UI processes updates concurrently | 3.662 ms | 3.578 ms | 56,973 / 841 B | 10 of 16 |

Worker timings include the UI drain. Allocations cover only the worker
setters. With concurrent updates, the paired median reduction in worker
allocations was 98.5%. The median per-run p95 wait for an input-priority
callback went from 5.06 to 4.77 ms. This tests dispatcher availability
between bursts. It does not measure physical keyboard or rendering latency.
The queue remains off by default.

**Editing and input.** The shorter replay showed a higher median edit time
in 3.7 and with the queue enabled. Most of the variation occurred while
draining the dispatcher and updating layout after `CommitEdit` returned.
We repeated both comparisons with four times as many edits per process.

| Full edit | 16 edits per process | 64 edits per process |
| --- | ---: | ---: |
| 3.6 → 3.7, queue off | 18.02 → 19.96 ms | 21.59 → 20.26 ms |
| 3.7, queue off → on | 15.78 → 18.42 ms | 22.06 → 21.11 ms |

In the longer queue test the input-priority p95 went from 4.52 to 4.89 ms.
Neither edit time nor input delay showed a consistent direction. Use the
queue for its effect on worker allocations and measure actual interaction
latency in your app.

**Method.** The [replay instructions](../samples/EquipmentCheckout/README.md#compare-a-visible-grid-with-four-direct-columns)
use the same sample source, .NET 11 Release builds and alternating process
order. The first 80 launches used 64 steps each. The version comparison
used eight pairs per worker mode. The queue comparison used eight blocked
pairs and 16 concurrent pairs. The 32 extra launches used 256 steps each
and eight concurrent pairs per comparison. Each process measured 64 worker
bursts after 16 warmups and 32 input callbacks after four warmups.
Tables show medians across processes, including the per-run p95s and mean
worker bytes per burst. Percentage changes use the median of the individual
pair differences relative to the earlier build or setting.

### Direct cells and triggers in 3.6

On a 250,000-row grid, 100 scroll jumps on `Customer.Name` took 142.17 ms
with direct cells and 150.48 ms with stock WPF. Repeated notifications for
an unchanged price took 0.46 ms and 0.79 ms per batch, respectively.
When the price changed every time, neither implementation consistently won.

Each test used one column in a detached, recycling DataGrid. An update
batch notified all 19 realized rows 51 times, including layout and
dispatcher work after each sweep. Both decimal tests scrolled through
different prices. In the unchanged price test, the fixture verified that every
visible getter ran at least 51 times during the update batch.

| Workload | Stock scroll (ms) | Direct scroll (ms) | Stock updates (ms) | Direct updates (ms) |
| --- | ---: | ---: | ---: | ---: |
| Cell, `Label` | 147.49 | 141.74 | 24.17 | 23.53 |
| Cell, `Customer.Name` | 150.48 | 142.17 | 24.74 | 23.66 |
| Cell, `Customer.Name` with two labels | 139.62 | 131.02 | 25.28 | 23.28 |
| Decimal, changing price (`N2`) | 154.47 | 147.06 | 26.50 | 25.72 |
| Decimal, unchanged price (`N2`) | 153.08 | 146.74 | 0.79 | 0.46 |
| Enum, `Status` | 143.16 | 135.74 | 27.84 | 26.24 |
| Inline style `DataTrigger` | 71.38 | 68.36 | 0.81 | 0.76 |
| Named template `DataTrigger` | 72.28 | 69.67 | 0.81 | 0.77 |
| Two-condition `MultiDataTrigger` | 75.45 | 70.13 | 0.80 | 0.62 |

The next table counts managed allocations on the UI thread over the same
samples. Scrolling is in MiB and updates are in KiB.

| Workload | Stock scroll (MiB) | Direct scroll (MiB) | Stock updates (KiB) | Direct updates (KiB) |
| --- | ---: | ---: | ---: | ---: |
| Cell, `Label` | 31.8 | 29.0 | 8,914.4 | 8,808.4 |
| Cell, `Customer.Name` | 34.2 | 29.0 | 8,914.4 | 8,808.4 |
| Cell, `Customer.Name` with two labels | 30.4 | 25.2 | 8,915.2 | 8,809.2 |
| Decimal, changing price (`N2`) | 32.4 | 29.5 | 9,124.7 | 8,988.5 |
| Decimal, unchanged price (`N2`) | 32.4 | 29.5 | 247.6 | 65.9 |
| Enum, `Status` | 28.2 | 25.4 | 9,144.3 | 9,015.6 |
| Inline style `DataTrigger` | 14.9 | 12.1 | 202.1 | 88.6 |
| Named template `DataTrigger` | 14.9 | 12.1 | 202.1 | 88.6 |
| Two-condition `MultiDataTrigger` | 17.0 | 12.1 | 190.2 | 76.6 |

- **Nested cells** started with 31 distinct names or two alternating names.
  Every row had its own customer. Updates changed the name on that customer.
  Across 969 changes, setters and synchronous notifications allocated
  22.3 KiB with direct cells and 128.3 KiB with stock WPF. Including layout,
  direct cells saved 1.2% of total update allocations.
- **Unchanged prices** let direct cells reuse the previous display string.
  Setters and synchronous notifications allocated zero bytes in all 48
  direct batches. Layout and dispatcher work still allocated 65.9 KiB
  per batch.
- **Triggers** changed one Boolean per row. Nine of the 19 rows met the
  second condition, so the two-condition test changed opacity 459 times.
  Each single-condition test changed it 969 times.

These are pooled medians from four runs of 12 pairs per workload. Each run
discarded seven warm-up pairs per workload. Both modes went first equally
often. Direct updates took less time in 47 of 48 pairs for unchanged
prices, 42 of 48 for two-condition triggers and 26 of 48 for changing
prices. For changing prices the paired median time difference was 0.6%,
and the faster implementation varied across runs.

We measured a local 3.6.0 Release build on Windows x64 (build 26300),
SDK 10.0.405 and .NET 10.0.16. The fixture checks the binding or trigger
type and displayed values at every scroll position before timing. Window
composition, input and editing are outside the test.
[Repeat the comparison](NativeDevelopment.md#measure-direct-cells-and-triggers)
four times in separate output folders and pool the raw samples for each mode.

### Collections and compilation in the 2.5 preview

The local comparison used 2.4 commit `dc9dbaa` and the 2.5 working tree,
Windows x64, SDK 10.0.405 and .NET 10.0.16. The 500-view project edits one
XAML file. Each cell is the median of three timed edits, in milliseconds.

| Compiler | 2.4 prepare | 2.5 prepare | 2.4 whole build | 2.5 whole build |
| --- | ---: | ---: | ---: | ---: |
| Fresh | 801 | 830 | 5,669 | 5,826 |
| Reused | 240 | 259 | 5,259 | 5,234 |

The fresh compiler took longer. Reused total build times overlapped.
Do not infer an improvement from the 25 ms difference.

The grid test compares the existing query workload with live shaping off.
Each run alternates stock WPF and Typed XAML. We repeated the initial
comparison in both package orders because the stock control varied between
runs. Each cell shows median milliseconds for stock / typed over 15 measurements.

| Version | Rows | Scroll | Update | Search |
| --- | ---: | ---: | ---: | ---: |
| 2.4 | 10,000 | 386 / 360 | 0.80 / 0.75 | 51 / 56 |
| 2.5 | 10,000 | 397 / 374 | 0.95 / 0.74 | 51 / 48 |
| 2.4 | 100,000 | 363 / 401 | 1.11 / 1.13 | 93 / 95 |
| 2.5 | 100,000 | 413 / 404 | 1.15 / 1.09 | 102 / 88 |

Both typed versions realized at most 24 rows and allocated about 73.6 MB
during the 100,000-row scroll. The stock measurements also moved, so treat
the differences as observations on one machine. The optional controls and
the cost of live shaping on changing models are outside this benchmark.

### Collections in 2.4

We tested the [collection options](SimpleXaml.md#search-and-group-a-collection)
on Windows x64 with SDK 10.0.405 and .NET 10.0.16. Times are medians of
three repetitions in milliseconds. Stock and typed grids alternate within
each run. The initial runtime comparison ran 2.4 first, then 2.3 with the
same harness. Use the stock control alongside each result to judge run-to-run
variation.

| Package | Rows | Scroll, stock / typed | Update, stock / typed | Search, stock / candidate |
| --- | ---: | ---: | ---: | ---: |
| 2.3 | 10,000 | 259 / 269 | 0.69 / 0.77 | 38 / 41 |
| 2.4 | 10,000 | 265 / 280 | 0.81 / 0.72 | 34 / 36 |
| 2.3 | 100,000 | 266 / 271 | 0.92 / 0.99 | 61 / 68 |
| 2.4 | 100,000 | 286 / 308 | 1.09 / 0.90 | 66 / 77 |

Scroll covers 100 offsets. Each grid ended with 24 realized rows. At
100,000 rows the typed grid allocated 73.6 MB on the UI thread in both
versions, versus 71.9 MB for stock. Update changes every row once.
Search matches a category, narrows to the last record, then clears the
query, flushing layout after each change. Both 2.3 search cases use a
handwritten WPF view. The 2.4 candidate uses the generated query.
The 2.4 search at 100,000 rows ranged from 61 to 88 ms against stock's
59 to 96 ms. The benefit here is less code. Large searches still scan
the collection on the UI thread.

**Thumbnail experiment.** The same 2.4 package loaded eager and deferred
image templates from BAML in hidden WPF hosts. Each trial simulated four
bursts of six scroll jumps, scaling in-memory 128×128 images to 32×32.
A pixel encodes the expected row. The probe checked 369 slots, including
303 container reuses, per median trial. An image may be blank during
scrolling but must be correct when the dispatcher settles.

| Rows | Eager total | Phase 1 total | Eager / deferred image reads | Eager / deferred UI allocations |
| --- | ---: | ---: | ---: | ---: |
| 10,000 | 97 ms | 59 ms | 636 / 116 | 10.7 / 8.2 MB |
| 100,000 | 136 ms | 49 ms | 636 / 116 | 10.8 / 8.2 MB |

These totals include the last visible thumbnails. The experiment favors
bursty input and expensive getters. It measures neither disk reads nor
frame rate. Keep [Phase](SimpleXaml.md#defer-thumbnail-bindings) opt-in.

**Edit one of 500 views.** The [build benchmark](../eng/Measure-WpfBuild.ps1)
ran 2.3 first, then 2.4. Each pair starts one fresh compiler and reuses
another. Restore is excluded.

| Compiler | 2.3 preparation | 2.4 preparation | 2.3 build | 2.4 build |
| --- | ---: | ---: | ---: | ---: |
| Fresh | 822 | 824 | 5,517 | 5,839 |
| Reused | 251 | 227 | 5,047 | 5,187 |

End-to-end medians increased by 5.8% fresh and 2.8% reused. The smaller
reused preparation time did not translate into a faster build. A separate
parallel reference-loading trial measured 866 ms fresh and 260 ms reused
for preparation, so we kept the original loader.
See [how to reproduce the benchmarks](NativeDevelopment.md#benchmark-wpf-builds).

#### 2.4 review

The compiler now writes the publication record and computes its SHA-256
checksum in one pass. For one 2,028,810-byte record from a 500-view
project, median managed allocations on the writing thread went from
10,172,848 bytes to 90,032 bytes. The isolated test alternated the two
writers for nine measured pairs after two warm-up pairs. Each readback
matched the original record byte for byte. These figures cover writing
an existing XML document, excluding compilation and the rest of MSBuild.

For the 500-view edit comparison we ran the revised package first, then
the original 2.4 package, without concurrent test builds. Times below
are medians of three fresh/reused pairs, in milliseconds.

| Compiler | Original preparation | Revised preparation | Original build | Revised build |
| --- | ---: | ---: | ---: | ---: |
| Fresh | 1,201 | 1,188 | 7,964 | 7,981 |
| Reused | 308 | 361 | 7,302 | 7,252 |

The total build times changed by less than 1%. Reused preparation
ranged from 299–424 ms originally and 275–409 ms after the change.
We kept the lower allocation cost. These timings do not establish a
compilation speedup. Machine throughput varied across sessions, so
compare the two packages within this run.

A generated search now builds the predicate once per term and passes
it directly to WPF. Clearing the search keeps the row type and Boolean
filter checks. During a DataGrid edit, incoming rows use the active
filter until WPF allows the pending query to take effect.

We matched the grids' virtualization settings and repeated the search
workload with the original and revised 2.4 packages. Each time is a
median in milliseconds over nine runs. The filter column replays one
category search outside the UI timer. The full search includes all
three queries and layout. Each package ran alongside its own stock
control. We reversed the package order at 100,000 rows.

| Rows | 2.4 build | Filter only | Full search | Stock full search |
| ---: | --- | ---: | ---: | ---: |
| 10,000 | Original | 2.58 | 54.4 | 60.7 |
| 10,000 | Revised | 2.66 | 40.3 | 45.2 |
| 100,000 | Original | 30.80 | 116.4 | 118.8 |
| 100,000 | Revised | 27.56 | 119.6 | 124.3 |

At 100,000 rows the revised search took 86–142 ms versus 92–183 ms
for stock. Comparing matched pairs, the median typed minus stock time
was +6.7 ms. The overlapping ranges and movement of the stock control
make the end-to-end difference inconclusive.

### Adaptive forms in 2.3

The [build benchmark](../eng/Measure-WpfBuild.ps1) edited one XAML file in
a 500-view project on Windows with SDK 10.0.405. Each value is the median
of three runs in milliseconds. We measured the unreleased 2.2 work first
and the combined 2.3 package second, pairing fresh and reused compiler
processes within each run.

| Compiler | 2.2 preparation | 2.3 preparation | 2.2 build | 2.3 build |
| --- | ---: | ---: | ---: | ---: |
| Fresh | 801 | 761 | 5,105 | 5,058 |
| Reused | 237 | 197 | 4,679 | 4,429 |

The edit times overlap between builds. This small sample shows no obvious
regression on ordinary views. It does not establish a speedup or measure
layout while resizing a running app.

### Build time (500-view project)

Median Release build times on Windows x64 (`net10.0-windows`, two bindings per view, restore excluded, warm Roslyn server):

| Scenario | Stock WPF | TypedXaml.Wpf |
| --- | ---: | ---: |
| Edit one view | 2,542 ms | 4,286 ms |
| Unchanged build | 717 ms | 848 ms |

On unchanged builds, TypedXaml.Wpf reuses its cached outputs and adds ~130 ms of overhead across 500 views.

### DataGrid runtime (10,000 rows)

Median of seven alternating runs on detached WPF `DataGrid` instances (10,000 source rows, 24 realized rows):

| DataGrid workload | Stock WPF | TypedXaml.Wpf |
| --- | ---: | ---: |
| Scroll to 100 positions and check bound cells | 248.7 ms | 264.3 ms |
| Increment 10,000 values and settle | 0.63 ms | 0.65 ms |

Runtime performance tracks stock WPF closely while catching binding typos at build time.
[Reproduce the build and DataGrid benchmarks](NativeDevelopment.md#benchmark-wpf-builds).
