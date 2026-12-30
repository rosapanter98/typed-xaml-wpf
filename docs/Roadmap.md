# Typed XAML for WPF roadmap

Read the [3.10 upgrade guide](Upgrade3.md) and [previous defaults](Upgrade2.md)
before changing defaults. The [syntax index](README.md) lists examples
and the [release procedure](NativeDevelopment.md#release-a-version) covers publication.

## 3.10.0 · From a model change to the visible result

1. Catch [missing Toolkit notifications](Diagnostics.md#tx0247) at the
   affected XAML, offer a C# correction and reject
   [incompatible typed selections](Diagnostics.md#tx0248).
2. [Skip inactive expression work](BindingComparison.md#binding-updates-and-summaries-in-310)
   in nested conditions and conditional content. [Speed up repeated builds](NativeDevelopment.md#benchmark-wpf-builds)
   by reusing verified references, compiling temporary markup metadata
   and retaining unaffected pages when another view has a warning.
3. Use [generic child controls](WpfCompatibility.md#generic-controls) with
   checked item templates and inferred types.
4. [Inspect a named control in Watch](BindingProfiler.md#explain-a-control),
   follow commands to their C# handlers and
   [compare an interaction](BindingProfiler.md#verify-a-wpf-interaction)
   across binding modes.
5. [Page large grids](LargeData.md) through a typed data source,
   locate a selection by key and
   present consistent revisions of a live data feed.
6. Reuse [display-only match branches](ControlFlow.md#match-on-a-runtime-type)
   while keeping drafts attached to their active editor.
7. Group [UI-thread notifications](Upgrade3.md#batch-synchronous-ui-changes)
   with an explicit scope. Keep user edits synchronous.
8. Build eligible [typed templates](Upgrade3.md#compiled-display-templates)
   in C# and share immutable drawing resources across instances.
9. Reuse repeated formatted values and offer an opt-in
   [renderer for read-only cells](GridEditing.md#direct-display-cells).
10. [Compare 3.10 with stock WPF](BindingComparison.md#templates-and-read-only-grids-in-310)
    with distinct prices, repeating values, recycled templates and bitmap drawing.

Before tagging, repeat the [release checks](NativeDevelopment.md#release-a-version)
on the exact candidate commit. Include an in-place upgrade and rollback
from 3.9.0, both live editor jobs and a dry run with publishing disabled.

## 3.9.0 · Working with large grids and edited records

1. Reduce work when [switching loans, editing fields and renaming suppliers](BindingComparison.md#grids-and-forms-in-39).
   Keep header delays and the shared dispatcher queue opt-in.
2. [Find a matching row](GridEditing.md#find-a-row-without-hiding-the-others)
   while keeping its neighbors and the current selection. Filter by a range
   of dates or numbers. [Fill down](GridPaste.md) with one application
   transaction and full-precision values.
3. [Check validation and save methods at build time](Forms.md#bind-typed-validation-and-save-handlers).
   Give a menu, button and keyboard shortcut the same draft guard.
   Warn about pending text edits in conditional content.
4. [Compare binding captures](BindingProfiler.md#compare-the-same-interaction),
   including trigger transitions and dispatcher waits. Navigate from the
   capture to the measured XAML in Visual Studio 2026. Verify compiler
   decisions for template triggers with [the CLI](Migration.md#analyze-performance-and-allocations).
5. Explain why a build reused or regenerated XAML. Reuse the compiler on
   eligible SDK builds and [watch saved expression edits](ExpressionHotReload.md)
   with the installed CLI. Run migration and extension checks in parallel.

## 3.8.0 · Migration, editing and runtime diagnostics

1. [Type a view](Migration.md#choose-a-runtime-model-38) from a
   constructor assignment or a confirmed model. Preserve supported formats
   and Boolean converter behavior. Use [CI baselines](Migration.md#fail-ci-only-for-new-broken-bindings-38)
   to flag regressions as existing views are migrated.
2. [Save before switching records](Forms.md#protect-a-draft-when-switching-rows)
   and revert individual fields. Use reactive Boolean guards and check
   enum cases in [conditional content](ControlFlow.md).
3. [Filter from the column headers](GridEditing.md#filter-from-the-column-headers)
   and [paste a block of cells](GridPaste.md) with a single application
   transaction. Check filter refreshes, replacement summaries, edits and
   paste in the 250,000-row Checkout workload.
4. In an opt-in Debug build, [inspect binding updates](BindingProfiler.md)
   at their XAML locations. Keep the capture local and exclude application values.
5. [Experiment with compiled expression Hot Reload](ExpressionHotReload.md)
   for saved changes that keep the same inputs. Unsupported changes require a rebuild.

Visual Studio 2026 is the primary editor. Keep the Visual Studio 2022
compatibility checks. Core emission remains independent of the optional
Controls package.

## 3.7.0 · Checkout workflows and editor assistance

The [upgrade guide](Upgrade3.md#whats-new-in-37) covers the following four waves.

1. In the [Checkout grid](../samples/EquipmentCheckout/Verification/Grid37Probe.xaml),
   search a supplier label or nested customer name, filter by the stored key
   and total a charge calculated from the quantity and daily rate.
2. [Protect unsaved edits](Forms.md#protect-a-draft-when-switching-rows) when
   selecting a different record. Navigate to changed fields and
   [register shortcuts](Controls.md#navigation-and-commands) in a named scope.
3. [Format translated messages](SimpleXaml.md#format-localized-labels)
   with typed arguments. Use [Type this view…](Migration.md#type-this-view-in-visual-studio-37)
   to review an entire view's compatible binding changes in Visual Studio.
4. Update cached summaries for tail additions and removals. The
   [250,000-row comparison](BindingComparison.md#visible-direct-grids-in-37)
   measures append time, worker allocations and input delay. The shared
   dispatcher queue remains experimental.

Before release, verify an upgrade from 3.6.0 and rollback with no clean in
between, test both supported Visual Studio generations and run the
[parallel release rehearsal](NativeDevelopment.md#release-a-version) with
publishing disabled.

## 3.6.0 · Typed templates, resources and tooling

The [3.6 guide](Upgrade3.md#whats-new-in-36) covers runtime type matching,
parameterized calls, theme and localization checks, direct grid cells,
compiled trigger conditions and the performance analyzer. WPF binding
remains the default. Satellite translation checks are also opt-in.

For release verification, exercise nested row replacement and recycling,
named and multi-condition triggers, and editor compatibility with older
compiler packages. Compare the verified package with stock WPF using
[`Measure-WpfBindings.ps1 -DirectTemplates`](../eng/Measure-WpfBindings.ps1).
The [250,000-row comparison](BindingComparison.md#direct-cells-and-triggers-in-36)
checks both routes and displayed values before reporting timings.

## 3.5.0 · Grids, forms and direct binding compatibility

This milestone combines the 3.4 editing work below with typed filters,
[column summaries](GridEditing.md#summarize-the-filtered-rows), formatted
clipboard values and [dirty tracking for stock WPF inputs](Forms.md#track-unsaved-input).
Generated text is vertically centered, and a formatted numeric column edits
the original value at full precision.
WPF bindings remain the default. Check [direct formatting](Upgrade3.md#direct-formatting-in-35)
when upgrading a project with direct bindings enabled. The shared dispatcher
queue remains experimental and opt-in.

Before tagging, verify the packaged [Checkout scenario](../samples/EquipmentCheckout/Verification/Grid35Probe.xaml)
and upgrade a 3.3.0 consumer and roll it back without cleaning. Run the
[real-app pilot](NativeDevelopment.md#run-the-real-app-release-gate)
and the [release rehearsal](NativeDevelopment.md#release-a-version).

### 3.4 · DataGrid editing and saved layouts

The [DataGrid guide](GridEditing.md) shows an editable grid with stock WPF
validation and virtualization. No extra runtime package is required.

- Infer enum, date and time editors from the writable row property. Check nested
  edits and lookup keys at build time, including choices on the parent view model.
- Make error messages accessible during an edit. Let columns declare search
  and sort keys using the existing private collection view.
- Restore column width, visibility and order only for grids with a layout key.
- Test commit, cancel, invalid input and recycling in Equipment Checkout.
  [Replay the measurements](../samples/EquipmentCheckout/README.md#compare-supplier-lookups-and-enum-columns)
  against stock WPF and 3.3.0 on the same rows. Worker notification ordering
  stays unchanged.

## 3.3.0

The [3.3.0 changelog](../CHANGELOG.md#330) covers the combined 3.1–3.3
milestones. WPF bindings remain the default. Direct bindings still queue
each matching worker notification unless you opt into text batching.

## 3.0.0

The [3.0.0 changelog](../CHANGELOG.md#300) lists changes since RC1.
WPF bindings remain the default. Direct display bindings and reactive
components are separate options. Experimental direct edits require
[both binding switches](Upgrade3.md#1-opt-in-direct-bindings). Check
[Controls defaults](Upgrade3.md#4-control-defaults) even if you use
ordinary WPF bindings.

### Compiler and shortcut changes since RC1

- A button moved between windows stops responding to shortcuts from its old
  window immediately, even before WPF delivers `Unloaded`.
- [TX0237](Diagnostics.md#tx0237) recognizes WPF key aliases. For example,
  `Ctrl+Enter` and `Ctrl+Return` trigger the same shortcut.
- Custom generators receive the original `AdditionalFiles` metadata in WPF's
  temporary build. A metadata field named `Path` can coexist with the file path.
- Local XAML edits with CommunityToolkit.Mvvm 8.4.2 can
  [reuse the compiler process](NativeDevelopment.md#optional-compiler-process-reuse)
  without a project setting. Generated properties and commands are rebuilt
  on each preparation. An unknown generator keeps the default fresh process.

In the .NET 11 Checkout demo with Controls, alternating the Save button's
caption and generated command in one MSBuild node gave these medians.
The first pair was excluded. Shared C# compilation was enabled throughout.

| Checkout edit | XAML preparation | Whole build |
| --- | ---: | ---: |
| Before, default at `7fc6949` (8 edits) | 1.22 s | 2.03 s |
| After, forced fresh (4 edits) | 1.17 s | 1.93 s |
| After, automatic (4 warm edits) | 0.41 s | 1.16 s |

For each input the new package produced identical DLLs with fresh and reused
workers. In six alternating unchanged builds per package, elapsed time was
about 0.90 s for both. The preparation check rose from 25 to 28 ms. Separate
CLI invocations may launch new MSBuild nodes and miss the warm edit benefit.

With generator snapshot checks enabled, a separate caption-only run measured
five pairs per host after warmup. Median Checkout builds took 1.93 s fresh
and 1.21 s reused under `dotnet msbuild`, and 2.01 s fresh and 1.25 s reused
under Visual Studio 2026 MSBuild. Each host produced byte-identical fresh
and warm assemblies for each caption.

## 3.0 RC1 — Compatibility review and measurements

The following checklist and measurements refer to RC1. They predate the final 3.0.0 packages.

See the [upgrade guide](Upgrade3.md) for the binding modes, component examples
and rollback path. The candidate keeps native WPF bindings as the default.
Direct bindings and reactive components are independent opt-ins. Keep existing
MVVM, shorthand and canonical XAML working. The core adds no runtime DLL.
Controls and styling remain optional.

Before tagging a candidate, review these areas against the **packaged** build.

- **Public contracts.** Compare XAML, C# attributes, diagnostic IDs, CLI
  options and MSBuild properties with preview.2. Document any incompatible
  change. Keep accepting asynchronous `void` commands and recommend `Task`
  when the command must prevent concurrent execution.
- **Correctness.** Compare Checkout with stock WPF, including validation,
  group commit and cancel, focus loss, model swaps, recycling and abandoned
  views. Test collection replacement, computed properties and command state
  before load, after detach and after reattachment.
- **Upgrade.** Exercise a 2.10.1 consumer without rewriting its views. Test
  default and direct modes, then restore the original packages. Check the
  optional Controls package, CLI and Visual Studio 2026 extension together.
  Separate live Designer and Hot Reload results from build-only checks.
- **Performance.** Compare stock WPF, 2.10.1, preview.2 and RC1 on the same
  machine. Record full, one-view and unchanged builds on 500 views, assembly
  size, mounted updates, startup, edit latency and allocations on a virtualized
  grid. Use multiple runs. Report regressions and noisy results explicitly.
- **Distribution.** Keep prerelease VSIX files on GitHub. Reserve Marketplace
  publication for stable versions. Recover a failed extension upload without
  repeating a successful NuGet publication.

<details>
<summary>Local RC1 checks, benchmark results and limitations</summary>

### RC1 local qualification

One [Checkout app](../samples/EquipmentCheckout/README.md#stress-the-editor-on-a-private-desktop)
supplies stock and typed editors with the same model and SQLite repository.
Build separate outputs per package and binding mode. Use `-Probe Suite` for
functional checks and run `grid-live` in isolation for timings.

- The repacked RC1 build passed 3,608 native tests, 28 MSBuild tests,
  21 incremental build phases, single-file and element-source checks,
  Controls smoke, CLI migration and ejection. The Controls and design-time
  assemblies passed API compatibility checks against 2.10.1 and strict
  comparison with preview.2. These checks cover binary surfaces. The
  compiler and Checkout tests cover XAML and generated behavior. The
  final native run passed 3,610 tests including two more cases covering
  migration from preview.2.
- In the current Checkout project, the upgrade from 2.10.1 passed 215
  workflow assertions before, 289 on RC1 in each mode and 215 on rollback.
  The same test on preview.2 caught a stale collection callback after
  source replacement. Both RC1 modes passed that check.
  Two extended direct-mode runs failed at the synthetic Escape gesture.
  The rerun passed after the harness checked for held modifier keys before
  sending the event. The original cause remains unconfirmed.
- The [real-app pilot](NativeDevelopment.md#run-the-real-app-release-gate)
  passed with stock and typed WPF on a disposable five-project snapshot.
  The typed build reused the edited output on an unchanged build and
  shipped no compiler assemblies or runtime dependencies on the tooling.
- A disposable copy of Checkout moved its repository and row type into a
  second assembly. An in-place upgrade from 2.10.1 passed 215 workflow
  assertions before, 222 on RC1 in each mode and 215 after rollback.
  This checks a multi-project consumer of the packages on .NET 11.
- Each RC1 mode passed the extended suite, 2,048 model swaps per path,
  keyboard focus, composition, popup and memory checks. Three additional
  seeds (`133742`, `8675309`, `2147483646`) ran 5,000 mixed operations
  per mode and seed. On one million rows, the stock and compiled template
  grids and the stock and lightweight text columns realized at most 30
  rows each across 512 steps and released all 48 tracked retired rows.
- Visual Studio 2026 18.13 loaded the RC1 VSIX against the initial RC1
  package. It passed 29 completion commits, Quick Actions, navigation,
  undo and four Designer previews. Quick Info content was checked through
  the provider. The private desktop could not confirm tooltip visibility.
  The final collection subscription optimization was tested separately.
  The SDK 8 C# Hot Reload probe updated an existing WPF process. Live
  XAML Hot Reload in Visual Studio remains unverified.

### Reactive collection cost

A shared, idle collection retained 100 of 100 never-mounted components
with preview.2 and zero with RC1 after GC and dispatcher cleanup. Mounted
components still subscribe directly. A .NET 10 probe replaced an observable
collection item 50,000 times and observed a computed value and command
availability. Medians of 16 paired runs with tiering disabled follow.

| Component state | Initial RC1 | Revised RC1 |
| --- | ---: | ---: |
| Mounted | 1.97 ms / 6.0 MB | 1.92 ms / 6.0 MB |
| Never mounted | 8.68 ms / 15.6 MB | 2.03 ms / 6.0 MB |

Mounted performance was similar. Before mount, one weak relay per
subscription forwards events directly. Both RC1 builds released all 100
discarded components and removed their handlers from a silent source.

The final RC1 pass also tested shared collections on plain view models.
Keeping a collection or an escaped progress reporter alive allowed its
discarded owner to be collected, including a pending operation with a
cancellation callback. The weak collection relay reuses its delegate.
In five paired Checkout launches, 10,000 source swaps still allocated zero
bytes and the median rose from 0.283 to 0.304 ms. Keeping the cancellation
token on the command reduced warmed progress startup from 208 to 200 B.
Same-thread progress delivery still allocated zero bytes.

### Reactive models and MVVM Toolkit

The [Checkout comparison](../samples/EquipmentCheckout/README.md#compare-reactive-models-with-mvvm-toolkit)
ran in .NET 11 Release with tiered compilation disabled. Each build used five
fresh processes and ten alternating measured rounds per process after warmup.
Cells show median time and current-thread allocations per round. The Toolkit
column comes from the same processes as the revised RC1 model.

| Workload | RC1 at `14baf1b` | Revised RC1 | Toolkit 8.4.2 |
| --- | ---: | ---: | ---: |
| 100,000 changes plus repeated writes, computed property and guard | 1.91 ms / 0 B | 1.87 ms / 0 B | 2.08 ms / 0 B |
| 100,000 commands returning a completed task | 1.30 ms / 0 B | 1.27 ms / 0 B | 1.44 ms / 0 B |
| 10,000 alternating invalid and valid email edits | 3.69 ms / 4.84 MB | 0.98 ms / 1.08 MB | 3.72 ms / 3.32 MB |
| 10,000 edits between valid addresses | 2.67 ms / 3.28 MB | 0.48 ms / 0 B | 3.09 ms / 1.92 MB |
| 5,000 email edits and 5,000 note edits with three other validated fields | 11.97 ms / 15.28 MB | 0.66 ms / 0.54 MB | 1.92 ms / 1.78 MB |

Both builds used the same benchmark source and identical Controls and Toolkit
DLLs. The earlier RC1 pass removed 4.80 MB of change notifications per round
and brought email validation from 6.64 MB to 4.84 MB. This pass skips unrelated
independent rules and reuses their contexts. The generated helper still calls
each selected DataAnnotations attribute. Changed errors require fresh snapshots.

These are warmed model measurements with prebuilt input strings. They exclude
startup, rendering, database work and asynchronous suspension. Cross-field and
custom validation use the full framework path. A separate private-desktop run
passed 240 Checkout assertions in each binding mode, including a confirmation
error moving between editors, blocked submission, cancellation and retry.

### Pending commands, cancellation and collections

Checkout's `--benchmark-reactive-work` comparison used the same .NET 11
Release methodology, alternating the baseline and candidate launch order
across five pairs. Each process ran ten measured rounds after warmup.
Times and current-thread allocations are medians. The two builds used
identical benchmark inputs, Controls and Toolkit assemblies.

| Workload | RC1 at `028a572` | Revised RC1 | Toolkit 8.4.2 |
| --- | ---: | ---: | ---: |
| 2,000 pending commands completed | 0.269 ms / 640 KB | 0.253 ms / 480 KB | 0.260 ms / 528 KB |
| 2,000 pending commands cancelled | 4.335 ms / 2,544 KB | 0.597 ms / 1,360 KB | 0.425 ms / 1,248 KB |
| 10,000 add/remove events | 0.329 ms / 960 KB | 0.343 ms / 960 KB | 0.303 ms / 960 KB |
| 10,000 source swaps | 0.360 ms / 1,120 KB | 0.292 ms / 0 B | 0.239 ms / 0 B |

Both command workloads use pending tasks completed on the measuring thread.
This measures command overhead and excludes scheduler latency, I/O and UI
rendering. The generated command hands back a task that reflects completion
after restoring command state. Cancellation still costs more than Toolkit.

Each collection change refreshes the count and a command guard. The source
swap alternates between existing lists of 4,096 and 2,048 entries. Toolkit
uses explicit forwarding with a cached handler. Generated code now caches
its handler too and checks for events from a replaced source. Ordinary
add/remove processing took about 14 microseconds more per 10,000 events
than the baseline. The separate WPF workflow passed 268 checks in each
binding mode, including reentrant source replacement and five cancel/retry cycles.

### Item tracking, batching and command progress

Checkout measured five .NET 11 Release launches with tiered compilation off,
one warmup and ten measured rounds per launch. The table shows median
elapsed time and current-thread allocation. Setup, rendering and I/O are
excluded. Both models use the same row type and counting logic.

| Workload | RC1 | Toolkit 8.4.2 with manual forwarding |
| --- | ---: | ---: |
| Select 1,024 rows, recount on every edit | 9.753 ms / 41,000 B | 9.568 ms / 41,000 B |
| Clear 1,024 rows, recount once | 0.030 ms / 104 B | 0.019 ms / 104 B |
| Start and complete 2,000 pending commands with progress | 0.510 ms / 640,000 B | 0.383 ms / 528,000 B |
| Deliver 100,000 progress changes on the same thread | 0.523 ms / 0 B | 0.597 ms / 0 B |

Batching saves repeated reads of a linear-time aggregate. Both paths still
edit every row. The first item-tracking prototype used WPF's property change
manager for every event and took 0.205 ms / 41,240 B in the batched workload.
The revised tracker forwards events through weak links and uses WPF for
cleanup. The Toolkit example manually wires a fixed list and one batch flag.

Before caching, progress added 80 B per execution over a plain command. Toolkit
uses one reusable model as its reporter. The generated reporter rejects late
updates and can post back to the UI thread. The separate Checkout workflow
checks background reports, cancellation and retry. It passed 289 assertions
in each binding mode. Same-thread delivery numbers exclude dispatcher costs.

In a separate paired rerun of the previous workload, the builds before and
after adding these opt-ins allocated identical amounts for ordinary pending
commands, cancellation, membership edits and source swaps. The revised
medians were 0.257, 0.637, 0.367 and 0.300 ms respectively. The Toolkit
control times varied across launches, so small timing changes are inconclusive.

### Warm command startup

Checkout's `--benchmark-reactive-progress` also times just the call to
`ExecuteAsync` on 100 independent, warmed instances, repeated 20 times.
Each call returns a pending task. Gate setup, completion, checks and UI
work stay outside that timer. The lifetime measurement includes setup and
completion. The table gives per-operation medians from ten paired .NET 11
Release launches with tiering off, ten rounds per launch and alternating
launch order. Toolkit numbers come from the candidate process.

| Operation | RC1 at `daa6ca0` | Cached weak reference | Toolkit 8.4.2 |
| --- | ---: | ---: | ---: |
| Start a progress command | 90.9 ns / 232 B | 67.3 ns / 208 B | 83.8 ns / 176 B |
| Start a plain command on the same model type | 55.7 ns / 152 B | 60.5 ns / 152 B | 86.0 ns / 176 B |
| Complete progress command lifetime | 167.9 ns / 320 B | 135.5 ns / 296 B | 153.1 ns / 264 B |

The first progress execution creates the weak reference. Each later run
reuses it and gets its own reporter so a queued update cannot affect a retry.
The shared command type gains one reference field on models with progress.
Plain starts on that model measured about 5 ns slower. Models without progress
emit no new field. Their separate pending-command benchmark measured 0.248 ms
per 2,000 lifetimes in both builds. Toolkit uses a reusable model as the reporter.
These measurements exclude rendering and do not predict perceived UI latency.

### Packaged release checks with build servers disabled

[Measure-WpfBuild.ps1](../eng/Measure-WpfBuild.ps1) used SDK 10.0.405,
500 views, three alternating rounds and `--disable-build-servers`.
Each cell is the median wall time for `dotnet build`. Restore and the
separate clean step are excluded.

| Build | Rebuild | One XAML edit | Unchanged | Unrelated C# edit |
| --- | ---: | ---: | ---: | ---: |
| Stock WPF | 5.41 s | 5.22 s | 0.71 s | 5.03 s |
| RC1 default | 11.25 s | 8.90 s | 0.96 s | 9.18 s |

All three no-op builds reused the edited XAML outputs. Changing a method body
in the WPF project triggered preparation in all three rounds. A source
generator can read that body, so ignoring it unconditionally could leave
[stale bindings](NativeDevelopment.md#when-a-c-edit-rebuilds-typed-xaml).
The build-server setting differs from the earlier comparison below.

### RC1 build and binding measurements

Local Release builds with SDK 10.0.405 used 500 views, each referencing a
local control and two properties. Numbers are medians of three interleaved
rounds of `dotnet build --no-restore` after setup. Each round rebuilt the
project, changed the tag on one view and built again without changes.
Size is the output assembly, excluding the compiler.

| Build | Rebuild | One XAML edit | Unchanged | DLL (KiB) |
| --- | ---: | ---: | ---: | ---: |
| Stock WPF | 2.48 s | 2.52 s | 0.70 s | 646 |
| 2.10.1 | 8.57 s | 4.72 s | 0.92 s | 1,469 |
| Preview.2 default | 5.82 s | 4.70 s | 0.91 s | 1,471 |
| RC1 default | 6.09 s | 4.50 s | 0.88 s | 1,461 |
| Preview.2 direct | 5.95 s | 4.80 s | 0.87 s | 1,654 |
| RC1 direct | 5.50 s | 4.61 s | 0.88 s | 1,654 |

Stock WPF built faster. Preview.2 and RC1 timings overlapped. The default
rebuild median rose while edit times fell. Three rounds do not establish a
consistent change.

The [mounted card probe](../tests/WpfBindingBenchmark/DirectBindingProbe.cs)
measured 50,000 synchronous updates on .NET 10.0.16 with tiering disabled.
Six processes per package and mode alternated the order of the stock and
typed cards. Stock is the median of all 30 paired runs.

| Binding path | Time | Thread allocations |
| --- | ---: | ---: |
| Stock WPF | 322 ms | 58.1 MB |
| 2.10.1 | 319 ms | 69.3 MB |
| Preview.2 default | 320 ms | 69.3 MB |
| RC1 default | 319 ms | 69.3 MB |
| Preview.2 direct | 173 ms | 13.1 MB |
| RC1 direct | 181 ms | 13.1 MB |

The two direct builds generated byte-identical binding code for this card.
One RC1 direct run took 538 ms. The medians describe this probe, without
rendering or scrolling. They cannot predict whole-app speed.

### Checkout grid and startup

The live grid used 250,000 rows, 256 steps and seed 72931. These are
medians of per-run medians for a complete edit, with average UI thread
allocations per edit. Compare matching column types. The lightweight text
columns defer writes to commit while the templates update on each keystroke.

| Editor | Runs | Edit | Bytes per edit |
| --- | ---: | ---: | ---: |
| Stock WPF template | 3 | 4.43 ms | 146,120 |
| 2.10.1 template | 3 | 4.06 ms | 150,507 |
| Preview.2 default template | 7 | 4.91 ms | 146,300 |
| RC1 default template | 7 | 5.46 ms | 146,300 |
| Stock WPF text column | 3 | 5.34 ms | 157,870 |
| Preview.2 lightweight, direct enabled | 3 | 5.06 ms | 131,865 |
| RC1 lightweight, direct enabled | 3 | 4.58 ms | 131,865 |

RC1 template edits took longer in four of seven pairs. Median live updates
were 5.96 ms versus 5.94 ms. Generated bindings matched apart from the test
directory paths. Track commit latency in the next comparison. The three-run
lightweight comparison does not establish a speedup.

A [paired comparison](../samples/EquipmentCheckout/eng/Compare-CheckoutGrid.ps1)
of the initial and revised RC1 direct template grids used the same workload.
Across eight pairs with alternating order, median edits took 4.62 ms in both
builds. Median updates went from 5.79 to 5.71 ms and UI allocations per edit
from 147,100 to 147,072 bytes. Both realized at most 30 rows. The changes
protect pending writes and group transactions. These timings show no clear
speed difference for live edits.

The two-project Checkout probe timed process launch through the populated
window's first `ContentRendered` on a private desktop. Medians after a warmup
and three launches were 792 ms for the stock editor, 787 ms for 2.10.1,
779 ms for preview.2 default, 822 ms for RC1 default, 789 ms for preview.2
direct and 762 ms for RC1 direct. The same 2.10.1 editor measured 926 ms
on rollback. Startup varied too much to rank the packages.

</details>

## 3.1 — Binding decisions and update costs

The default remains WPF. In a project using direct bindings, enable
`TypedXamlDirectBindingsReport` for [TX0241](Diagnostics.md#tx0241).
The compiler, Visual Studio Quick Info and [CLI JSON](Migration.md#preview-and-verify-binding-repairs)
share the decision, reason code, authored range and suggested action when available.
Reactive components can also explain what refreshes a computed value or a command.
Treat fallbacks as information. For example, keeping a selector and its collection
together can protect the selection during a model change.

- A sibling `TextBlock` can read a named `TextBox`'s `Text` or `Text.Length`
  directly in an eligible page namescope. Templates and ambiguous sources stay
  on WPF. See [the binding guide](SimpleXaml.md).
- An unrelated style such as a `TextBlock.Text` setter no longer forces a
  `ListBox.ItemsSource` onto WPF. Compatible and unresolved styles still count.
- Adjacent readers of the same nested path share a listener within a view or
  template instance. A run of ten readers uses two listeners, one for the
  first eight and one for the remaining two. An editor or a gap starts a new
  run so the order of change notifications stays intact.
- If a getter or an event subscription changes the current model, older
  callbacks can no longer overwrite the replacement in the covered cases.
  Connected editors now listen directly before `Loaded`. An editor that
  never connects keeps its weak listener.
- The build reuses the validated publication's outputs and diagnostic locations
  when replaying unchanged pages. Real warnings still require full preparation.
  CLI repair builds collect their own structured results.

### Local measurements against 3.0.0

The .NET 11 [Checkout](../samples/EquipmentCheckout/README.md) probe swapped
the same two contacts 10,000 times with four direct bindings. Four processes
per mode alternated order, with one warmup and five measured passes per process.
Tiered compilation was disabled. These numbers cover synchronous changes in a
mounted view, excluding layout and rendering.

| Mode | Listeners on contact | Median elapsed | UI-thread allocation |
| --- | ---: | ---: | ---: |
| Candidate with WPF binding expressions | 1 | 102.69 ms | 37.80 MB |
| 3.0.0 direct | 4 | 13.38 ms | 13.80 MB |
| 3.1 candidate direct | 1 | 8.65 ms | 2.60 MB |

For the named `Text.Length` display, a separate unmounted .NET 10 fixture
checked the value after each edit. In eight alternating pairs of 10,000 edits,
the median was 139.52 ms and 34.4 MB with WPF bindings, 99.49 ms and 15.6 MB
with direct reads. Registering a new name alone raises no change event.

**Where WPF still does the work**

Checkout's live template grid ran 256 steps over 250,000 rows with seed
72931. Each run included 4,096 visible equipment changes routed through a WPF
column and 64 borrower edits in the template. A full update batch included
borrower, visible and offscreen changes. Its median cost was 6.28 ms on the
candidate. The timing includes the entire batch.

| Template grid, six runs per mode | Median edit | UI bytes per edit | Peak rows realized |
| --- | ---: | ---: | ---: |
| Stock WPF | 4.38 ms | 146,223 | 30 |
| 3.0.0 direct | 4.51 ms | 147,069 | 30 |
| 3.1 candidate direct | 4.63 ms | 146,789 | 30 |

Reusing a single routed handler for each direct text editor saved 280 bytes
entering edit mode. The total edit median was slower. Results varied by run
order and the median entry times were 1.87 and 1.86 ms respectively.

A separate multi-project .NET 10 docking app used a hidden window and 13
typed bindings. The candidate ran 12 directly. The remaining list used WPF
because its selection was bound through WPF. Reattaching that list and
checking selection 1,000 times cost more than 1,000 document toggles. Each
row below is the median of 15 warmed batches in three rotated process runs.

| UI operation, 1,000 iterations | Stock WPF | 3.0.0 direct | Candidate direct |
| --- | ---: | ---: | ---: |
| Reattach list and verify selection | 109.48 ms | 118.35 ms | 115.33 ms |
| Toggle document and verify menu | 69.86 ms | 66.87 ms | 66.03 ms |

The candidate and 3.0.0 allocated the same 32.33 MB for the list and
22.57 MB for toggles. These timings include dispatcher work. The list
remains a candidate for a future paired selection optimization.

**Incremental builds**

On 500 views with .NET SDK 10.0.405, five measured same-node pairs without
reporting gave a median warm preparation of 220 ms on 3.0.0 and 197 ms on
the candidate. Whole edits measured 2.37 s and 2.22 s respectively.

With reports enabled, three separate CLI edits each reused 499 pages and
reported 500 summaries and 1,000 decisions on the candidate. Median preparation
went from 1.42 s to 1.24 s. Unchanged preparation rose from 69 ms to 74 ms.
3.0.0 only reported summaries for this all-direct fixture. Local tests ran
during part of the timing pass, so use the results as a guide. Run
`eng/Measure-WpfBuild.ps1` with `-CheckBindingReports` to verify shifted
spans, unchanged decisions and reuse outside the timing loop.

### Final 3.1 pass

These comparisons use the same Checkout sources with the local 3.1 package
before and after the final review. The optional Controls package stayed on
3.0.0. The earlier 3.0.0 comparison above used a different build.

[Shared paths](../samples/EquipmentCheckout/README.md#measure-shared-binding-paths)
ran in four alternating processes per build on .NET 11 with tiered compilation
disabled. Each row shows medians over 20 warmed passes of 10,000 swaps.

| Checkout layout | Listeners before → after | UI allocation before → after | Time before → after |
| --- | ---: | ---: | ---: |
| Four readers | 1 → 1 | 2.60 → 2.20 MB | 8.78 → 8.67 ms |
| Ten readers, editor, two readers | 13 → 4 | 88.12 → 44.44 MB | 612.52 → 564.05 ms |

The 250,000-row template grid used seed 72931, 256 steps and 64 edits per
process. Six rounds covered every ordering of the three builds. All three
realized at most 30 rows.

| Grid median | Stock WPF | Before | After |
| --- | ---: | ---: | ---: |
| Edit | 4.96 ms | 4.73 ms | 4.69 ms |
| Enter edit mode | 1.91 ms | 1.90 ms | 1.98 ms |
| Commit | 2.33 ms | 2.16 ms | 2.09 ms |
| UI bytes per edit | 146,229 | 146,789 | 144,043 |
| Live update batch | 6.57 ms | 6.33 ms | 6.79 ms |

The editor avoided a temporary weak subscription when already connected.
The allocation saving repeated across runs. Timing varied more than the
difference in total edit time. Four additional alternating pairs measured 6.53 → 6.51 ms
for updates. Across all ten pairs the median was 6.33 → 6.56 ms and the
candidate was slower on updates in eight pairs. Treat this as a potential
regression. Total edits measured 4.73 → 4.77 ms and 146,789 → 144,030 bytes
across those ten pairs.

Across 16 alternating pairs of unchanged Release builds on 500 views with
reports enabled, acquiring the intermediate lease plus preparing XAML took
102 → 98.5 ms. Preparation alone took 68 → 70 ms. Whole builds took
785.5 → 788 ms, effectively flat. Each invocation ran in a fresh CLI process
without restore or build servers. The last pair emitted identical sequences
of 500 summaries and 1,000 binding decisions after normalizing project paths.

In VS 2026 (18.13), the installed Quick Info provider returned the expected direct and WPF reasons,
suggestion and source spans for saved and unsaved bindings. Broker delivery
was intermittent after edits. The private desktop did not show a visible
popup. See [live checks](NativeDevelopment.md#verify-diagnostics-in-the-live-visual-studio-editor).

## 3.2 — Cover more editing and source scenarios

### Selection, validation and the live grid

The compiler chooses per binding. WPF still creates controls, selects rows,
runs layout and owns edit transactions. The opt-in direct route generates
C# for reads, notifications and eligible writes. Both routes can coexist
in one window without an extra runtime assembly.

- [Nullable selection](Upgrade3.md#select-by-nullable-value-in-32) can move
  with its list onto the direct route. Unsupported pairs stay together on WPF.
- A direct live text edit now waits for a successful setter before reading
  the accepted value back. A synchronous notification can still refresh
  siblings and a replacement model can still take over.
- We tested separate validation bindings. A one-time binding missed later
  errors. A proxy changes which binding owns an error. Validated editors
  retain WPF's real `BindingExpression` for adorners, error lists and form
  rollback. Explicitly opting out of notify-data validation allows a direct
  editor but also removes that error display.
- In .NET 11 Checkout, swapping models before a pending worker error is
  delivered can leave the old error in both stock and typed WPF editors.
  The settled swap passes. The generated `tx:Error` and `HasError` displays
  reject stale notifications even during the swap.
- Direct observers with up to eight distinct property names skip unrelated
  worker notifications before posting to the UI thread. Wildcards and custom
  event arguments still reach the dispatcher. A reentrant getter or model
  replacement can no longer overwrite the newer read or clear a newer draft.

### Checkout measurements for 3.2

The same .NET 11 Release sample ran against local packages built from
3.1 (`cf5ee31`) and the 3.2 changes. Controls stayed on 3.0.0. Stock WPF
uses ordinary bindings in the same sample. Both typed builds opted into
direct reads and writes. These are local measurements.

[Selection and validation](../samples/EquipmentCheckout/README.md#compare-selection-and-validation)
used four alternating processes per version, each with five measured passes
after warmup, tiered compilation disabled. Stock ran in each process.

| Median per batch | Stock WPF | 3.1 | 3.2 |
| --- | ---: | ---: | ---: |
| 1,000 paired selection edits | 98.92 ms | 98.52 ms | 86.41 ms |
| UI bytes for those edits | 8,207,424 | 8,287,592 | 7,951,552 |
| 100 list reattachments | 43.46 ms | 43.39 ms | 45.30 ms |
| UI bytes for those reattachments | 2,844,488 | 2,914,088 | 2,998,088 |
| 2,000 edits alternating invalid and valid text | 256.11 ms | 253.61 ms | 260.20 ms |
| UI bytes for those validated edits | 14,686,232 | 14,814,232 | 14,814,232 |

Selection improved during editing and cost more to reattach. The typed
error text and validity display used 6.21 → 6.13 MB for 500 changes.
Validated editing itself showed no gain.

The template grid replay used 250,000 rows, seed 72931, 256 steps and 64
edits per process, with all six orderings of the three builds. Peak realized
rows stayed at 30. The extra worker test posted 256 changes per burst and
waited for the resulting UI work across 64 bursts. Each cell below is
the median of six process results.

| Grid | Stock WPF | 3.1 | 3.2 |
| --- | ---: | ---: | ---: |
| Worker burst through UI completion | 4.56 ms | 7.38 ms | 6.20 ms |
| Bytes on worker per burst | 27,553 | 229,280 | 124,833 |
| Bytes on UI thread per burst | 521,858 | 598,308 | 565,459 |
| UI update batch | 6.55 ms | 6.28 ms | 6.44 ms |
| Edit | 4.51 ms | 4.72 ms | 4.87 ms |
| UI bytes per edit | 146,228 | 144,023 | 144,065 |

Worker bursts improved in all six pairs. Stock WPF remained faster.
Synchronous updates were slower in four pairs. The setters measured
1.146 → 1.150 ms and draining the dispatcher took 5.11 → 5.24 ms.

Four more alternating pairs doubled the replay to 512 steps without worker
bursts. Median edits were 4.38 → 4.35 ms. UI batches went from 5.41 to
5.52 ms, slower in three pairs. The setter medians were 1.07 → 1.06 ms
and dispatcher medians were 4.28 → 4.38 ms. Profile layout and dispatcher
work before changing defaults. The synchronous regression remains open.

### Second 3.2 pass — worker notifications

Local .NET 11 Release runs used the same Checkout sources against `51d02e0`
and the revised compiler. Direct bindings remain opt-in. The grid repeated
the six orderings above. The [shared-path feed](../samples/EquipmentCheckout/README.md#compare-worker-notifications)
used six processes per build and five warm passes each with tiered compilation
off. Its WPF column uses the same view with direct bindings off. The grid
uses the stock WPF template for that column.

| Median | WPF | First pass | Second pass |
| --- | ---: | ---: | ---: |
| Shared paths, 256 name changes and 512 unrelated events | 0.595 ms | 4.10 ms | 1.68 ms |
| Worker bytes for that feed | 37,472 | 307,200 | 98,304 |
| UI bytes for that feed | 22,944 | 120,768 | 55,232 |
| Grid worker burst through UI completion | 4.80 ms | 6.08 ms | 6.34 ms |
| Worker bytes per grid burst | 27,553 | 124,832 | 116,640 |
| Grid UI update | 5.43 ms | 5.31 ms | 5.25 ms |
| Grid edit | 4.47 ms | 4.22 ms | 4.32 ms |

The grid saved 32 worker bytes per delivered change but took longer in
all six worker pairs. Four more alternating pairs reversed the result in
three pairs (median 6.37 → 6.10 ms). Across all ten pairs the medians were
6.17 → 6.29 ms. With tiered compilation disabled, four separate pairs
measured 4.76 ms on both builds. No consistent grid speedup.

Four separate pairs of 192 steps with forced layout put about 4.02 ms of
the revised 4.60 ms dispatcher phase in `UpdateLayout()`. Forcing layout
changes scheduling. The synchronous grid regression remains open.

The Checkout assembly grew 13 KiB. Caching the callback added eight bytes
per subscription on x64. A producer publishing only the final name took
0.46 ms on the revised build, but that skips 255 observable changes.
The compiler keeps each matching event in order. A getter or intervening
dispatcher callback can observe the difference.

### Third 3.2 pass — layout and opt-in text batching

The [Checkout layout probe](../samples/EquipmentCheckout/README.md#measure-layout-and-worker-text)
compared `64717fd` against the revised local .NET 11 Release builds. Six
processes per build ran five measured passes each, with every launch order
represented. In 128 unchanged refreshes, redundant `Visibility` and `Width`
assignments fell from 256 to zero. WPF already avoided layout in this case.
All 4,096 actual changes still triggered measure and arrange.

With normal .NET tiering, 4,096 unchanged refreshes fell from 0.79 to
0.60 ms and from 98,304 to zero measured UI bytes. Alternating values
cost 21.57 → 22.18 ms. Without tiering those timings were 0.68 → 0.44 ms
and 21.86 → 25.07 ms respectively. The checks add work for changing
values. They don't reduce the cost of a required layout.

For a single label with a backlog of 1,024 notifications,
[worker text batching](Upgrade3.md#batch-worker-text-updates-in-32-experimental)
reduced 1,024 reads to one (4.67 → 0.39 ms with normal tiering).
With two producers and the dispatcher running,
8,193 notifications took 12–66 reads in four trials. Every trial displayed
the final value. Intermediate reads and ordering relative to unrelated
dispatcher callbacks can change. Batching remains off by default.

The same 250,000-row replay used four balanced launch orders, 256 steps,
64 edits and 64 worker bursts per process. All configurations peaked at
30 realized rows. Only the borrower display qualified for batching.

| Grid median | Stock WPF | `64717fd` | Revised | With batching |
| --- | ---: | ---: | ---: | ---: |
| Worker burst through UI completion | 4.73 ms | 6.06 ms | 6.15 ms | 5.73 ms |
| Worker bytes per burst | 27,552 | 116,640 | 116,641 | 76,320 |
| UI update | 5.45 ms | 5.34 ms | 5.25 ms | 5.32 ms |
| Edit | 4.30 ms | 4.18 ms | 4.11 ms | 4.31 ms |

Batching improved worker time in all four comparisons. Stock WPF remained
faster. Synchronous updates and edits show no consistent improvement.

### Remaining 3.2 investigations

- Investigate `RelativeSource` for self and ancestors, including reparenting,
  templates and disconnected controls. Retain WPF when the source is ambiguous.
- Evaluate generated calls to explicitly supplied converters and typed
  multi-input expressions. Verify culture changes, null handling, sentinels,
  reverse conversion and update order before expanding eligibility.
- Keep `BindingGroup`, advanced `MultiBinding` and consumers of native
  `BindingExpression` objects on WPF until their contracts can be satisfied.
  Direct setters alone cannot participate in WPF transactions.

## 3.3 — Reduce update costs and decide on defaults

Keep direct bindings and worker text batching opt-in. The [Checkout probes](../samples/EquipmentCheckout/README.md#compare-worker-notifications)
use the same .NET 11 Release harness for the 3.2 baseline (`64d6b60`) and
the candidate. Two runs reversed the order of the builds.

| Workload | 3.2 allocated bytes | 3.3 allocated bytes |
| --- | ---: | ---: |
| 500 validation message changes, UI | 6,130,000 | 6,006,000 |
| 128 direct listeners called after recycling, worker | 53,248 | 0 |
| Same retired callbacks, UI | 18,008 | 1,624 |
| Begin edit / commit, direct grid | 86,971 / 39,002 | 86,971 / 39,002 |

Across six paired direct grid runs, median edit time moved from 4.36 to
4.53 ms. Two runs favored the candidate. There is no clear edit speedup.

The validation savings apply to displaying errors. Ordinary edits with
alternating errors still allocated about 14.81 MB per 2,000 edits. The
worker check skips already detached listeners before posting. It retains
the delivery check for views recycled while an update is queued.

With the dispatcher running, Checkout verified the final label after each
of 64 bursts of 128 changes. Median time per burst was 0.25 ms for stock
WPF, 0.29 ms for typed WPF, 0.74 ms for ordered direct bindings and 0.24 ms
for batched direct bindings. Batching already existed in 3.2. It cut direct
reads from 8,192 to 64 in this run. Intermediate reads and ordering can
matter, and the 250,000-row grid still handled worker updates faster with
stock WPF. Enable `TypedXamlBatchWorkerText` only for suitable displays
and turn it off to restore ordered direct delivery.

The [live grid](../samples/EquipmentCheckout/README.md#replay-a-live-virtualized-datagrid)
also measures dispatcher posts in an untimed 256-change burst. Stock and
typed WPF each posted once. Ordered direct bindings added 256 normal-priority
posts. A shared queue let an intervening app callback see the second view's
update too soon, so each direct transfer keeps its own place in the queue.

Using Toolkit `[ObservableProperty]` on the Checkout draft saved 12,288
worker bytes per burst in both stock and typed grids by reusing event args.
This saving belongs to the sample model. Compare both builds with the same
draft implementation.

For 128 independent templates pointing at one contact, a scratch
`PropertyChangedEventManager` prototype reduced contact listeners from
128 to one. Both implementations performed 16,384 reads. Attachment grew
from 88,608 to 220,848 bytes and updates went from 4.75 to 8.69 ms.
Keep subscriptions local to each instance.

### Controls, virtualization and nested updates

Four alternating pairs of .NET 11 Release processes ran the
[Checkout probes](../samples/EquipmentCheckout/README.md#measure-controls-and-virtualization)
on a private desktop. Each number is the median of the four process medians.
The table reports UI-thread allocations in decimal MB.

| Workload | Before (`b143617`) | After |
| --- | ---: | ---: |
| Open the loan browser with 4,096 returns | 1,550 ms / 135.95 MB | 64 ms / 10.16 MB |
| 40 multiselect edits with 12 items kept | 276.76 ms / 17.10 MB | 18.85 ms / 0.99 MB |
| Replace 16,384 contacts in direct templates | 10.58 ms / 3.02 MB | 10.45 ms / 2.10 MB |
| 192 list resizes, passes 6–10 | 385.49 ms / 76.15 MB | 350.71 ms / 64.94 MB |

The browser opts its grouped returns list into WPF recycling with
`Virtualize="True"`. The initial layout realized 20 of 4,096 containers.
The multiselect kept the same 12 buttons through all 40 edits. Timings
exclude the checks after each edit.

Stock WPF templates took 55.05 ms and 18.49 MB in the same run as the
updated direct templates. Both paths read all 16,384 names. Direct bindings
now reuse the callback for a nested path within its session. Each source
still has a distinct subscription to reject late notifications.

The tooltip cache keeps one text width per loaded label. In the first five
passes resize time rose from 633 to 670 ms. Sustained resizing allocated 15%
fewer bytes. In a separate fixed-width test, 256 jumps
went from 569 to 508 ms in passes 1–5 and 383 to 391 ms in passes 6–10.
Scrolling alone showed no consistent speedup.

The 250,000-row grid still realized at most 30 rows. For bursts of 256
worker changes, the editable template grid took 5.04 ms with stock WPF
and 6.73 ms with ordered direct bindings (previously 7.50 ms). The
on-demand editors took 4.27 ms with stock text columns and 4.06 ms with
Typed XAML (previously 4.35 ms). Grid times varied across runs. Ordered
delivery still posted 256 normal-priority operations and allocated
104,352 worker bytes per burst.

### Layout work in Checkout

The [Checkout scrolling and filtering probes](../samples/EquipmentCheckout/README.md#measure-controls-and-virtualization)
ran on a private desktop with .NET 11 Release and direct bindings. Each
table entry is the median of six process medians with alternating launch order.
Both builds include the worker and Undo changes described below. Allocation
figures are decimal MB on the UI thread.

| Workload | Before | After |
| --- | ---: | ---: |
| Browser, 64 nearby scrolls | 121.97 ms / 5.61 MB | 55.89 ms / 2.40 MB |
| Browser, 64 jumps | 334.29 ms / 21.09 MB | 162.98 ms / 11.19 MB |
| Workspace, 64 nearby scrolls | 98.26 ms / 6.16 MB | 47.73 ms / 2.31 MB |
| Workspace, 64 jumps | 223.95 ms / 19.92 MB | 113.09 ms / 8.91 MB |
| PropertyGrid, 256 filter refinements with the same match | 34.82 ms / 2.21 MB | 3.98 ms / 0.34 MB |

Both scroll probes used 4,096 loans. The browser and workspace set
`VirtualizingPanel.CacheLength="0"` on their fixed-height, read-only grids.
The browser's peak row count fell from eight to six. The workspace went
from seven to five. Scrolling includes WPF work through `ApplicationIdle`.
Viewport resets and correctness checks run outside the timer. Library
defaults are unchanged.

`PropertyGrid` now sets category visibility after checking its fields.
With the same matching field, the number of `LayoutUpdated` events went
from 256 to zero. Filters that change the results still update the rows.

The 250,000-row worker replay already used zero cache and updates visible
rows. Ordered direct bindings showed no clear improvement (7.15 to 7.27 ms
per burst). In a separate comparison of the final build, stock WPF took
5.36 ms, default Typed XAML 5.44 ms and ordered direct bindings 7.33 ms.
With editors on demand the matched times were 3.47 ms for native columns
and 3.48 ms for Typed XAML.

Separate probes measured three other changes.

- In six paired runs, 128 width changes in the three-field editor allocated
  13.20 MB before and 11.76 MB after reusing grid definitions. The 30-field
  version used 31.67 MB and 28.12 MB for 48 changes. Short-run timings varied.
- Across four paired runs, switching automatic forms between 24 drafts
  allocated 2.68 MB during assignment before and 1.85 MB after setting up
  categories first. Including layout, the totals were 13.72 MB and 12.90 MB.
- Across four paired runs with an error overlay and 24 children, 2,048
  unrelated layout passes allocated 1.17 MB before and 0.83 MB after
  removing the per-pass queries. The same workload used 0.82 MB without
  the overlay.

### Ordered worker updates in editable grids

The [Checkout comparison](../samples/EquipmentCheckout/README.md#replay-a-live-virtualized-datagrid)
used .NET 11 Release, 250,000 rows, 128 replay steps and seed 72931.
Each value is the median of six process medians, one per launch order.
Each burst changed two fields on 16 visible rows eight times. Short runs
used 16 warmup bursts and 64 measured bursts. Sustained runs used 1,024
and 256. Timings include delivery through `ApplicationIdle`.

| Milliseconds per burst | Stock WPF | Typed at `10ce4c8` | Typed after Undo fix |
| --- | ---: | ---: | ---: |
| Always-visible editors, ordered direct | 4.95 | 6.24 | 6.32 |
| Same editors with UI and producer running together | 4.99 | 6.52 | 6.66 |
| Always-visible editors, default WPF-backed bindings | 4.95 | 4.94 | 4.90 |
| Editors on demand, native text columns | 3.57 | 3.60 | 3.53 |
| Sustained, default WPF-backed bindings | 1.90 | 1.89 | 1.85 |
| Sustained, ordered direct | 1.87 | 2.79 | 2.82 |

Except for the concurrent run, the UI waited for the producer to finish.
The default and on-demand times were close to their matched stock
layouts. Ordered direct delivery still cost more. The backlog run allocated
about 104 KB per burst on the worker versus 15 KB for stock.

In six separate paired runs, adding 256 empty `Normal` callbacks to the
warmed stock grid added 0.77 ms and 92,160 worker bytes per burst (median
paired difference). This isolates scheduling with the same stock bindings.
The direct grid raised two dispatcher-wide `LayoutUpdated` events per
reference burst versus one for stock.

Keep the separate posts. Each can be aborted independently and carries
its own execution context. In an untimed check, an `Input` callback saw
all 16 updated direct editors and labels while the WPF display column
still showed the previous values. This ordering does not give a row an
atomic snapshot. Start with the default bindings for frequent worker
updates or use editors on demand when the interaction allows it.

The [Undo fix](Upgrade3.md#eligible-bindings) clears the editor's history
when a worker supplies different text. In a separate four-run probe, 120
refreshes with long strings across 16 editors grew the managed heap
after collection by 2.31 MB before the fix, 0.58 MB after it and 0.65 MB
with stock WPF. All 16 editors previously offered Undo after the refresh.
None did with the fix or stock WPF.

The generated queue shares property callbacks across instances and drops
the old model when a listener detaches. Across four paired launches of the
[worker probe](../samples/EquipmentCheckout/README.md#compare-worker-notifications),
assigning the first data context to 128 mounted labels allocated 15,808 UI
bytes, down from 22,976 at `a3b1534`. With notifications still pending,
zero of the 128 replaced models survived collection, down from 128. Both
builds released all models after delivery.

Repeating the sustained workload with the UI and worker running together
showed no clear speedup. Across two sets of six launch orders the medians
were 1.96 ms for stock WPF, 2.80 ms before the queue change and 2.81 ms after.
Both direct builds allocated 104,352 worker bytes per burst. In the
untimed reference burst, both posted 256 independent callbacks.

### Remaining performance work

- Profile the cost of grid editing, redundant generated code in large forms
  and layout values that change on every refresh.
- Compare UI-thread allocations, input and frame latency, startup, code size
  and build time on both the stress suite and a real application. Include
  never-mounted, loaded, detached and recycled views.
- Consider broader defaults only for demonstrated compatible cases with a
  measurable benefit. Preview affected bindings and document opt-out and
  rollback first. If a change could
  break an existing app, leave it opt-in and revisit at a major version.

These are engineering targets. They do not require a WPF fork, a new renderer,
a runtime dependency for the core package or a replacement for every native binding.

## 2.8 — Component authoring and tooling

The goal is to write a reusable WPF control once and catch mistakes where an
app consumes it. Use matching core and controls packages.

- [Component declarations](Components.md#shorter-template-contracts-in-28) accept
  positional defaults, required parts, button handlers and Boolean state
  transitions. `OnTextChanged`, `OnKeyDown` and optional state transition
  durations now cover common handlers without hand-written subscriptions.
- [Control examples](Controls.md#authoring-notes) include SearchBox, NumberBox,
  SplitButton, InfoBar, ContentDialog and MultiSelectComboBox. The theme loads
  primitive styles on demand and keeps both key forms in the same palette.
- [Reusable templates](SimpleXaml.md#share-a-typed-template-across-views) cover
  bound headers, DataGrid display and edit cells, and GridView cells.
  [Checkout](../samples/EquipmentCheckout/Verification/CompiledGridProbes.xaml)
  uses the same quantity display with different commit policies.
- The Visual Studio extension offers compatible parts, type and requirement
  information and a guarded name correction. [TX0238](Diagnostics.md#tx0238)
  checks part contracts. [TX0239](Diagnostics.md#tx0239) checks known
  static assignments. [TX0240](Diagnostics.md#tx0240) checks known state names.
  The extension can preview inserting a missing part and suggest compatible
  resource keys. WPF still chooses resources at runtime.
- A build of [WPF UI Gallery](https://github.com/lepoco/wpfui/blob/35eae0e6975625ac3ff4b3426e89dcae66c8da06/src/Wpf.Ui.Gallery/Views/Pages/OpSystem/FilePickerPage.xaml)
  exposed three rejected bindings on a page with `DataContext = this`.
  The [fixed model read](SimpleXaml.md#read-a-views-own-model) now supports
  the command, file path and visibility with explicit read modes. The .NET 10
  build produced the same 250 warnings and zero errors as the original. This
  first test checked compilation. The follow-up hosted the original page in
  the Gallery project on a private desktop and compared stock and typed
  bindings. Both used the same command instance, updated the displayed
  file name twice and tracked show and hide changes. The probe didn't
  open a file dialog or launch the rest of the Gallery.
- The documentation site includes the controls, forms and collection guides.
  The release workflow keeps packaged checks and moves live Visual
  Studio qualification to a separate Windows CI option.
- Native preparation collects template uses in the existing attribute walk
  and reuses the deferred-scope decision. The core adds no app DLL. The optional
  controls consumer ships one controls assembly.
- [Migration](Migration.md) can preview and apply changes to selected XAML
  files. Direct one-way Command, ItemsSource and IsEnabled assignments are
  eligible when the target types and member identities can be verified.
  Two-way writes still require a sealed model.
- [Controls](Controls.md) add optional Windows accent tracking, a collapsible
  navigation pane, DropDownButton, SettingsCard and SettingsExpander.
- [Editor support](EditorCompatibility.md#editor-verification) covers
  conditional guards and deferred images in the workspace. Generated
  control flow and deferred content remain experimental.
- The Checkout stock and typed editors, model and repository also ran in a
  separate assembly in a disposable consumer. All 215 SQLite workflow
  assertions passed. The normal sample still builds as a single project.

### Local 2.8 measurements

Compared local packages with 2.7 commit `02b315c` on one Windows machine.
Numbers are medians.

| Measurement | 2.7 | 2.8 |
|---|---:|---:|
| One XAML edit, 500 views, reused compiler | 6.46 s | 6.28 s |
| Native preparation in that build | 346 ms | 331 ms |
| One XAML edit, 500 views, fresh compiler | 6.83 s | 6.97 s |
| Native preparation in that build | 1,061 ms | 1,042 ms |
| Create a scoped theme | 0.980 ms | 0.187 ms |
| Create a theme and resolve its Button style | 0.981 ms | 0.554 ms |
| UI thread allocations through that lookup | 289,136 B | 153,912 B |
| Checkout to first populated window | 722 ms | 752 ms |

The 500-view test used SDK 10.0.405, three measured edits per mode and version,
and alternating worker order. The ranges overlap. One fresh 2.8 build took
11.09 seconds. Treat build time as inconclusive.

The .NET 10 theme probe used four fresh processes per version, each with six
warmups and 30 measured constructions. Deferring styles saves work when a
view uses only some of them. The first lookup pays part of that cost.

The .NET 11 SQLite probe measured from just before WPF application creation
to ContentRendered on a private desktop. It checked four loans, the selection
and a populated editor. Across 24 alternating pairs in two runs, 2.8 was faster
in 10. The ranges were 634–908 ms and 593–969 ms respectively. Investigate
the slower median before claiming an application startup gain.

### Follow-up within 2.8

The same 500-view edit benchmark compared the local packages immediately
before and after the component and binding changes. Each cell is the median
of three edits. The second run reversed package order.

| Order | Fresh before | Fresh after | Reused before | Reused after |
|---|---:|---:|---:|---:|
| Original | 6.34 s | 10.35 s | 5.58 s | 6.41 s |
| Reversed | 8.69 s | 6.33 s | 6.84 s | 5.63 s |

Elapsed times varied too much to establish a compiler speedup. The same
candidate ranged from 5.61 to 13.46 seconds with compiler reuse.

In 12 alternating Checkout pairs the median time to a populated window
went from 650 to 664 ms. Median first layout was 109 ms in both cases.
In a separate 12-pair run of the same binary, eager styles took 603 ms
and deferred styles 610 ms. Deferring styles shifted some work to first
layout. SQLite setup overlapped view construction but still finished a
median 111 ms after it with deferred styles. Keep the allocation savings
without claiming a startup improvement.

### Final controls and migration pass

The [500-view benchmark](../eng/Measure-WpfBuild.ps1) records separate
Native preparation, WPF markup and C# compiler task times. Each row uses the
median of three warm edits with the Typed XAML worker reused on SDK 10.0.405.

| C# compiler setting | Earlier 2.8 | Final 2.8 | Final preparation | Final WPF markup | Final C# |
|---|---:|---:|---:|---:|---:|
| Standalone | 7.27 s | 5.59 s | 225 ms | 1,098 ms | 3,907 ms |
| Shared requested | 2.86 s | 2.93 s | 322 ms | 1,089 ms | 1,185 ms |

The two runs with shared C# compilation were close. Other verification work
overlapped these short runs. The standalone difference is too noisy to credit
to the library. Keep the C# setting fixed between versions. The benchmark
switch does not change consumer build defaults.

Visual Studio 2026 passed live completion, compact views, navigation,
the ordinary binding Quick Action and four Designer fixtures on a private
desktop. See the [editor matrix](EditorCompatibility.md#editor-verification)
for the separate C# Hot Reload check and remaining XAML limitations.

## Earlier proposals from 2.8 to 3.0

These proposals informed the 2.9 and 2.10 releases. See the [changelog](../CHANGELOG.md)
for shipped features. The RC1 checklist above supersedes these planning notes.

### 2.9 — Finish the component workflow

1. **Extend cross-project coverage.** Build on the split Checkout test
   with merged dictionaries, inherited parts,
   custom templates and theme overrides. Prove keyboard navigation, high contrast,
   validation, screen reader names and collection after template replacement.
2. **Verify diagnostic parity.** Compare CLI and editor source locations for
   the same component errors. Check merged dictionaries and template overrides
   where resource precedence or ownership is unclear.
3. **Measure the whole edit loop.** Break out generator time within the
   C# task timings. Compare stock, fresh and reused builds
   after one edit, an unchanged build and a clean build. Use 500 views and
   a real multi-project app. Check stale results after a referenced control,
   resource dictionary or generator changes.
4. **Time the first interaction.** Measure input latency after the first
   populated frame and the first use of each deferred style.
5. **Verify installation and upgrade.** Check a core-only app, a controls
   consumer and an older project using explicit syntax. Exercise the packaged
   VSIX across upgrades in Visual Studio 2026. Verify the new template
   Quick Action, preview, undo and rebuild.
   Preserve a documented route back to stock WPF syntax.
   Run the separate live editor workflow on a hosted VS 2026 machine and
   diagnose solution startup independently of package publication.

### Later 2.x — Ship only where a real app benefits

- **Controls.** Use the optional gallery to try richer form validation,
  accessible command and navigation patterns, shared design tokens and
  reusable editor templates. Start with the existing system theme,
  navigation, button menus and settings controls. Evaluate Mica separately
  where the app owns the window chrome.
- **Performance.** Measure collection virtualization, image loading, resource
  lookup, UI thread allocations and time to usable input. Keep compiler reuse
  conditional on isolation and invalidation tests. Check cold and warm launches.
- **Migration.** Test the per-file workflow in larger solutions with
  shared views and multiple target frameworks. Leave ambiguous paths unchanged.
- **Tools.** Verify compact views and controls in the live Designer and Hot
  Reload. Check completion, navigation, diagnostics and lifetime behavior for
  `tx:If`, `tx:For`, `tx:Load` and deferred images before expanding support.
  Assess Marketplace packaging, signing and updates separately from Rider
  support. Publish a matrix tied to actual editor and SDK test results.

### Background to the 3.0 preview decisions

| Decision | Evidence required before changing the default |
|---|---|
| Native WPF or a new binding engine | Prototype the same view and compare editing, validation, memory, startup and lifetime behavior. Keep native WPF unless the alternative wins on a measured bottleneck. |
| Paired XAML and C# or single-file components | Build the same component both ways. Compare navigation, diagnostics, refactoring, Designer behavior and generated output. |
| Existing notifications or signals | Demonstrate an observable improvement under frequent updates while preserving existing MVVM and dispatcher behavior. |
| Retain or retire shorthand, aliases and older targets | Inventory public XAML, C#, diagnostic IDs, MSBuild settings, SDK and IDE support. Require a concrete conflict or maintenance cost for each removal. |
| Core versus controls | Keep controls and styling opt-in. Require a separate proposal for any new runtime dependency or change to unstyled apps. |

#### Direct binding lifetime checks in 3.0.0-preview.2

The [Checkout stress cases](../samples/EquipmentCheckout/README.md#stress-the-editor-on-a-private-desktop) exposed two lifetime problems. A view that never mounted could remain reachable through its model. A queued notification from an old subscription could also overwrite a new edit after switching away from and back to the same model. Direct bindings now listen weakly before load, use direct events while mounted and discard callbacks when their subscription ends.

Eight alternating local Release rounds per compiler on .NET 10.0.16 with tiered compilation disabled gave these medians for 50,000 update cycles. Use `--mounted-updates` with `--direct-probe` to load each update card into a hidden WPF host. The creation loop still uses detached cards. These runs measure synchronous updates without rendering.

| Card | Before lifetime fix | Initial lifetime fix (23cc5c9) | Stock WPF |
| --- | ---: | ---: | ---: |
| Mounted | 170.4 ms | 168.0 ms | 322.5 ms |
| Never mounted | 115.5 ms | 156.3 ms | 263.2 ms |

Mounted updates allocated 13.1 MB on the measuring thread in both direct runs. Before load, weak event delivery increased allocations from 7.1 to 40.7 MB. Creating and clearing 1,000 detached cards took 140.6 ms before and 147.4 ms after. The tradeoff protects discarded views when a model outlives them.

#### Follow-up on pre-load performance

A weak reference now forwards each pre-load notification directly to its single recipient. WPF still manages cleanup. With the same benchmark settings, eight new paired runs compared the initial lifetime fix with this change.

| 50,000 update cycles | Initial lifetime fix | Weak forwarding | Stock WPF |
| --- | ---: | ---: | ---: |
| Before load | 158.7 ms / 40.7 MB | 115.3 ms / 7.1 MB | 275.3 ms / 52.1 MB |
| Mounted | 173.7 ms / 13.1 MB | 171.3 ms / 13.1 MB | 322.0 ms / 58.1 MB |

Mounted times were similar. Creating and clearing 1,000 detached cards took 163.6 ms before and 163.4 ms after. The Checkout memory run collected 15,000 tracked objects across 50 measured batches. A separate test checks that discarded views also leave no handler on the retained model.

#### Earlier 3.0.0-preview.2 baseline before the lifetime fix

[The binding probe](../tests/WpfBindingBenchmark/DirectBindingProbe.cs) loads real stock and generated XAML cards. It checks the route and the resulting values for text, progress, visibility and button enablement. This replaces the hand-written prototype comparison.

Local Release medians on Windows, .NET 10.0.16, with `DOTNET_TieredCompilation=0`. Each package ran in eight fresh processes, alternating order after warmup. Each process measured stock WPF too, for 24 stock samples. MB counts managed allocations on the measuring thread.

| Workload | Stock WPF | 2.10.0 | Preview.2 default | Preview.2 direct |
|---|---:|---:|---:|---:|
| 50,000 update cycles, four property assignments each | 282.1 ms | 270.0 ms | 268.8 ms | 118.2 ms |
| Update allocations | 52.1 MB | 63.3 MB | 63.3 MB | 7.1 MB |
| Create, bind, verify and clear 1,000 cards | 238.8 ms | 225.1 ms | 223.0 ms | 161.0 ms |
| Creation allocations | 40.7 MB | 45.1 MB | 45.3 MB | 29.8 MB |

With default tiered compilation the update medians were 346.4, 311.7, 225.7 and 134.1 ms respectively. The WPF paths varied sharply with execution order, so those numbers do not establish a default-mode speedup. The cards are detached. Neither run measures startup, rendering or scrolling.

To reproduce, build `tests/WpfBindingBenchmark` with `BenchmarkPackageId=TypedXaml.Wpf` and the desired `BenchmarkPackageVersion`. Run the resulting DLL with `--direct-probe`. For the direct case set `TypedXamlDirectBindings=true` at build time and add `--direct` at run time. Use `--typed-first` to reverse the order.

Before a breaking preview, record each decision, publish a migration example
and test opt-out, preview, undo and rollback on an existing Checkout project.
If none of these changes warrants a break, continue the 2.x line.

## 2.7 — Controls and visual consistency (included in 2.8)

All new styling is opt-in. Keep the core package free of runtime dependencies.

Included in 2.8

- [Button variants, sizes and icons](Controls.md#buttons-and-cards) for stock WPF with completion and hover help.
- Cards, dividers, expandable sections and switches. Test theme changes, compact density, keyboard focus, automation and high contrast in the [gallery](../tests/ControlsSmoke/SurfacesGallery.xaml).
- [Notification actions](Feedback.md) with a separate command and parameter per message.
- [Nested validation](Forms.md#validate-before-saving) for custom field templates.
- [Search and password hints](Controls.md#search-and-password-hints) with Escape, optional WPF binding delay and Caps Lock feedback on the native PasswordBox.
- [Breadcrumbs, compact navigation and command palette](Controls.md#navigation-and-commands) with keyboard selection, command availability and focus restoration.
- [Local fonts and spacing](Controls.md#local-typography-and-spacing) with private desktop checks for long labels, theme changes and 192 DPI rendering.
- [Equipment Checkout](../samples/EquipmentCheckout/Views/LoanWorkspace.xaml) uses the new controls. Ctrl+F searches, Ctrl+K opens commands and Ctrl+Shift+C copies the saved loan ID.

### Local performance check

Measured on the same machine with SDK 10.0.405. Three edits of one XAML file in a 500-view project gave the following medians.

| Edit one view | 2.6 | 2.7 |
| --- | ---: | ---: |
| Fresh compiler | 7.64 s | 7.22 s |
| Reused compiler | 6.90 s | 6.61 s |

Checkout now loads the initial rows while WPF constructs the view. The dispatcher still owns the controls, model and bindings. After warmup, the .NET 11 sample ran in alternating order with four SQLite records.

| Checkout startup median | Sequential | Overlapped |
| --- | ---: | ---: |
| First populated layout, 12 pairs, before and after review | 747 ms | 550 ms |
| First ContentRendered, 8 pairs, same reviewed package | 736 ms | 546 ms |

These separate probes start immediately before application creation. The first uses a hidden presentation source. The second opens a real 1180 × 750 WPF window on a private desktop and checks the grid, selected detail and populated editor. With overlapping startup in both runs, swapping the 2.7 packages alone measured 547 ms versus 546 ms over six pairs. The measured gain comes from Checkout scheduling. These measurements cover local SQLite storage and exclude physical monitor changes.

## 2.6 — Forms and editing (included in 2.8)

- [Protect unsaved drafts](Forms.md) with field tracking, discard prompts, rollback and keyboard navigation.
- Group or generate fields, await validation, jump from the error summary to an editor and confirm commands.
- [Edit grid cells](Forms.md#edit-grid-cells) with a resource-backed lookup or a row template using standard WPF columns.
- Exercise draft switching, stale saves and reloads in [Equipment Checkout](../samples/EquipmentCheckout/Views/LoanWorkspace.xaml). The [column probe](../samples/EquipmentCheckout/Verification/LoanColumns26.xaml) covers commit and cancellation.

## 2.5 — Editing and navigation

- [Author controls](Components.md#control-authoring-in-25) with dependency property metadata, read-only state, template parts, handler cleanup and routed events.
- [Query collections](Collections25.md) with multiple sort and group keys, optional live shaping and compact column formats.
- [Show the selected row](Details25.md) with `DetailOf` and an empty message.
- [Apply conditional setters](Details25.md#inline-setters) from a notifying Boolean property.
- [Infer an editor](InputControls.md) from the model path and data annotations.
- [Show progress or retry](AsyncState.md) while preserving the form and keyboard focus.
- [Wrap a responsive form](Layout.md) and hide secondary items as the parent narrows.
- Verify the compiler and editor. Compare [500-view builds and large lists against 2.4](BindingComparison.md#collections-and-compilation-in-the-25-preview).

The [optional controls](Controls.md) ship in a separate assembly. They support replaceable WPF templates, scoped themes, [specialized editors](Specialized.md), [dialogs and announcements](Feedback.md), and typed property overrides. Compare the [interactive gallery](Controls.md#run-the-interactive-gallery) with the [Checkout workspace](../samples/EquipmentCheckout/Views/LoanWorkspace.xaml).

## 2.4 — Collections and scrolling (included in 2.5)

- [Search, filter, sort and group](SimpleXaml.md#search-and-group-a-collection) per control. Check row members at build time and keep the shared collection intact.
- Use loading and empty states together. Generate readable compact column headings on request.
- Offer completion and hover help in Visual Studio 2026. Preview compact DataGrid columns and adaptive Grid layouts in the Designer snapshot.
- Try [deferred image bindings](SimpleXaml.md#defer-thumbnail-bindings) in recycled rows. Keep this opt-in while evaluating more workloads.
- Compare [Equipment Checkout](../samples/EquipmentCheckout/Views/LoanBrowser.xaml) with stock WPF and [measure 10,000 and 100,000 rows plus 500-view builds](BindingComparison.md#collections-in-24).

## 2.3 — Adaptive forms and validation

2.3 includes the work originally planned for 2.2.

- [Lay out a form](SimpleXaml.md#build-a-responsive-form) with automatic rows and spacing. Choose a single breakpoint or let the Grid fit columns to its available width.
- Align labels on text boxes, combo boxes and date pickers. Mark required fields for assistive technology and use the model's validation rules.
- Update a draft as the user types, link validation messages to their fields, and navigate to the first error on request.
- Share commands between shortcuts and buttons. Show a shortcut in a tooltip and warn on duplicate gestures.
- Keep unsaved state in the [Checkout model](../samples/EquipmentCheckout/CheckoutViewModel.cs). Compare the [simplified editor](../samples/EquipmentCheckout/Views/CompiledEditor.xaml) with [stock WPF](../samples/EquipmentCheckout/Views/StockEditor.xaml).
- Check completion and hover in Visual Studio 2026, [measure 500-view builds](BindingComparison.md#adaptive-forms-in-23) and check for unused generated behaviors and extra runtime assemblies.

A control theme remains separate from this work. Applications keep their existing WPF styles.

## 2.1 — Compiler simplification

2.1 keeps the 2.0 syntax and package contract. See the
[compiler boundaries](NativeDevelopment.md#where-compiler-changes-belong) and
[performance comparison](BindingComparison.md#compiler-and-editor-in-21-development).

- Use one WPF parser setup for builds, design time, editor tools and migration.
- Keep per-view state out of recursive binding calls. Stop completion, spelling
  and reference queries before generating files.
- Schedule parsing, binding and event checks consistently. Keep diagnostics
  and generated output in project order.
- Read, verify and parse C# inputs together in large projects. Compare
  [single-view edits with 3,004 C# files](BindingComparison.md#editing-a-view-in-a-large-c-project).

We [tested sharing parsed XAML across validation passes](BindingComparison.md#reusing-parsed-xaml-during-validation).
It saved allocations but did not improve compiler time on either project.

We [measured configuration discovery and source generators](BindingComparison.md#configuration-discovery-and-source-generators)
on 500 views and Equipment Checkout. Namespace discovery now overlaps
configuration loading. File options are shared within one request. All
generators stay enabled by default.

We [compared warm builds with stock WPF](BindingComparison.md#wpf-temporary-and-final-compilation).
Compact views can now avoid a temporary assembly when the only local
namespace was implicit and unused. Expression bindings share generated
converter code across views.

Inline templates now resolve row types and parent commands separately from
the rules for binding collections. Tests cover inferred rows inside both
`PriorityBinding` and explicit `MultiBinding.Bindings`. Command guards stop
after building observers, before constructing unused converter code.

The [final comparison](BindingComparison.md#final-21-comparison) covers stock
WPF, 2.0 and the candidate. Keep SDK generator assembly reuse experimental.
The package retains per-request generator isolation and the shared compiler pin.

## 2.0 — Compact views by default

- [Upgrade an existing project](Upgrade2.md). Keep explicit syntax, preview
  potential conflicts and disable just the shorthand that clashes. Use the
  CLI for a verified edit or [Visual Studio](EditorCompatibility.md) for
  an unsaved, undoable project change.
- Infer a unique view class from the matching code-behind file. Shorten
  synchronized selection on stock ListBox and DataGrid with a typed binding.
  [Checkout](../samples/EquipmentCheckout/Verification/CompactSelectionProbe.xaml)
  exercises both controls and a conditional summary.
- [Generate dependency and attached properties and register views](Components.md)
  without shipping another application assembly. Existing application
  templates take precedence.
- [Use BindBack without repeating TwoWay](ControlFlow.md#two-way-function-bindings)
  when the view has no default mode. Try experimental direct `tx:Load`,
  `tx:If` and `tx:For` with WPF template name scopes.
- [Compare the package with 1.9 and stock WPF](BindingComparison.md#build-costs-in-the-20-candidate) on 500 views. Keep measuring
  cold builds, single edits, unrelated C# edits and unchanged builds.

## 1.9 — Edit data in compact views (included in 2.0)

- [Edit a compact column](SimpleXaml.md#edit-compact-columns) with
  `IsReadOnly="False"`. A direct, writable `string` or `bool` uses a native
  two-way WPF binding. Existing columns stay read-only.
- [Compare edits in Checkout](../samples/EquipmentCheckout/Verification/CheckoutLoanEditorSmoke.cs).
  The offscreen test compares stock and compact grids during cancellation,
  validation, keyboard input, sorting and recycling. It reopens a SQLite
  database to verify that only the intended loan changed.
- [Complete editable members](Migration.md#navigate-between-xaml-and-c) in
  Visual Studio 2026. The extension filters out unsupported properties and
  supports navigation, rename and verified spelling repairs for both
  `Column` and `tx:Column`.
  The [Designer preview](SimpleXaml.md#write-a-compact-style-or-control-template)
  also works from a standalone compact Grid.
- [Measure build costs](BindingComparison.md#build-costs-in-19-development).
  After Native publishes the selected pages, the final C# build skips
  duplicate configuration processing. Projects with generators retain
  their existing compiler reuse policy.
- [Preview compact syntax conflicts](Migration.md#preview-compact-syntax-conflicts)
  before removing prefixes. The read-only preview checks model names,
  view-owned `DataType`, markup extensions, WPF selection properties,
  conflicting property aliases and custom `Column` controls.

## 1.8 — Compact views and large lists

Existing projects keep their defaults.

- Enable [compact syntax](NativeDevelopment.md#compact-project-preset) with one project setting. Omit common XML declarations, name a unique project model directly and use `Rows`, `Columns`, `Row` and `Column` for layout.
- Declare [read-only DataGrid columns](SimpleXaml.md#write-a-compact-datagrid) by path. A Boolean property produces a checkbox and a nested path supplies the sort member.
- Use [column completion](Migration.md#navigate-between-xaml-and-c) in Visual Studio 2026. [Shorten existing markup](Migration.md#shorten-an-existing-view) with a Quick Action that checks equivalent compiler output.
- [Virtualize grouped lists](SimpleXaml.md#virtualize-grouped-lists) with native WPF settings. The [Checkout comparison](../samples/EquipmentCheckout/Verification/CheckoutInventorySmoke.cs) verifies recycled data, a grouped list and pixel parity for the grid.
- Overlap XAML preparation with generator discovery. Check generated member changes with MVVM Toolkit and [compare incremental builds](BindingComparison.md#checkout-edits-during-18-development).

## 1.7 — Refactoring, build speed and WPF feedback (included in 1.8)

- [Rename a public C# property](Migration.md#preview-xaml-references-before-renaming-a-viewmodel-property) across loaded projects. Preview the declaration, C# references and verified XAML bindings together. One Undo restores the open buffers.
- [Reuse the compiler](NativeDevelopment.md#optional-compiler-process-reuse) for eligible local XAML edits and verify large sets of additional files in parallel. Preserve method-body invalidation and generator isolation.
- Refresh an unchanged [Designer snapshot](SimpleXaml.md#write-a-compact-style-or-control-template) and inspect checked, selected and read-only states. Complete property chains such as `Owner?.Name?.Length` in expressions.
- [Label an empty list](SimpleXaml.md#show-a-placeholder-and-an-empty-list), [show progress on async buttons](SimpleXaml.md#call-a-view-model-method-from-a-command) and [bind a context menu to the current row](SimpleXaml.md#keep-a-context-menu-bound-to-its-current-row). Try all three in the [Checkout verification view](../samples/EquipmentCheckout/Verification/CompiledLoanFeedbackProbe.xaml).

## 1.6 — Visual Studio 2026 and generated output (included in 1.8)

- [Preview compact styles and templates](SimpleXaml.md#write-a-compact-style-or-control-template) with a Designer snapshot. The raw source stays editable.
- [Find compatible shared templates](Migration.md#navigate-between-xaml-and-c), inspect their model types and navigate to their definitions. Offer a TX0234 fix only for a unique compatible key.
- Reuse completion candidates while typing. Support nested property patterns, shorthand highlighting and XAML navigation commands.
- [Convert eligible text bindings](Migration.md#convert-verified-bindings) using the project's shorthand settings.
- [Inspect generated WPF and C#](Migration.md#inspect-the-wpf-behind-a-view) for a saved view with `dotnet typed-xaml expand`.

The [editor and build measurements](BindingComparison.md#performance-measurements)
cover completion, worker reuse and Checkout edits.

## 1.5 — Reusable typed components

Version 1.5 includes the work originally planned for 1.4.

### Share a typed checkout row across two views

[Declare one template](SimpleXaml.md#share-a-typed-template-across-views)
for equipment, borrower, status and quantity. The
[Checkout example](../samples/EquipmentCheckout/README.md#reuse-the-checkout-row)
uses the same WPF resource in a list and a detail pane. The dictionary sets
`tx:Scope.DefaultBindMode="OneTime"` once for these immutable records.
No new component type or runtime library is needed.

The build checks typed members at the template and reports
[TX0234](Diagnostics.md#tx0234) at incompatible named uses when it can
prove both types. WPF still chooses implicit and dynamic templates.
The [Checkout test](../samples/EquipmentCheckout/Verification/CheckoutRowSmoke.cs)
compares the result with the dashboard and exercises selection, recycling,
model replacement and collection after close. The
[shared dictionary fixture](../tests/NativeSharedTemplateSmoke)
checks incremental edits against clean output. See [build times for 40 consumers](BindingComparison.md#editing-a-shared-template-in-15).

### Other changes in 1.5

| Area | What to try |
| --- | --- |
| [Build diagnostics and fixes](Migration.md#preview-and-verify-binding-repairs) | Run `dotnet typed-xaml fix App.csproj --json` to inspect build findings and proposed binding edits. Add `--apply` to rebuild and verify the changes. |
| [Incremental builds](BindingComparison.md#reusing-unchanged-generated-files) | After a C# change, check each binding again and reuse generated files with identical bytes. |
| [Everyday controls](SimpleXaml.md#search-a-combobox-copy-text-and-restore-a-window) | Filter a ComboBox independently, select text on a receipt and reopen a window on an available display. |

## [1.3 — Release highlights](../CHANGELOG.md)

| Area | What changed |
| --- | --- |
| [Build speed](BindingComparison.md#build-times) | Clean builds of 500 views took 25% less time than 1.2 at the median. The [follow-up measurement](BindingComparison.md#incremental-builds-after-tuning-file-processing) showed faster checks on unchanged builds and mixed edit times. |
| [Property rename previews](Migration.md#preview-xaml-references-before-renaming-a-viewmodel-property) | The CLI and Visual Studio 2026 separate verified XAML edits from uncertain bindings. The CLI also emits versioned JSON. |
| [Tree selection and log following](SimpleXaml.md#select-a-tree-item-and-follow-a-log) | `tx:TreeView.SelectedItem` synchronizes a loaded tree with the model. `tx:ScrollViewer.AutoScroll` follows appended entries until the reader scrolls up. |

In Equipment Checkout, previewing `CheckoutDraft.Borrower` → `BorrowerName`
proposes one change in the [typed editor](../samples/EquipmentCheckout/Views/CompiledEditor.xaml).
The [stock editor](../samples/EquipmentCheckout/Views/StockEditor.xaml) needs
manual review because the binding source is unknown. The
[dashboard](../samples/EquipmentCheckout/Views/Dashboard.xaml) declares the
row type, so its unrelated property stays untouched. The
[tree and history probe](../samples/EquipmentCheckout/Verification/CheckoutTreeNavigationSmoke.cs)
compares selection after removal with stock WPF and checks pause and resume.

## Earlier milestones and changes of direction

The [changelog](../CHANGELOG.md) records releases. This table maps the original
phases to the features and checks that replaced them.

| Original goal | Outcome through 1.8 |
| --- | --- |
| Harden the original compiler (phase 0) | [Build isolation and recovery](NativePublication.md), [timeouts](NativeDevelopment.md#timeouts), [signing](NativeDevelopment.md#verify-signing-with-desktop-msbuild) and source and symbol checks are part of the Native build and release process. |
| Make adoption easier (phase 1) | The package uses `TypedXaml*` settings, `urn:typed-xaml` and `TX` diagnostics. The public package targets C# on stock WPF. The [old SourceGen and Visual Basic paths](SourceGen.md) were retired. Generated helpers ship inside the app. |
| Improve the editor and migration (phase 2) | The [CLI and Visual Studio extension](Migration.md#install-the-cli-and-visual-studio-extension) cover diagnostics, suggested fixes, conversion and [ejection](Migration.md#eject-a-native-project). The CLI can also [flag keys without a scanned XAML reference](Migration.md#inventory-resource-references). Code or runtime lookups can still use them. |
| Reduce binding and layout boilerplate (phase 3) | The [XAML reference](SimpleXaml.md) covers inferred row types, typed resources, patterns, `Call`, `BindBack`, validation, control templates, `Trigger`, `Match` and deferred loading. The build checks supported paths and [uses WPF binding infrastructure](NativePublication.md#read-a-generated-binding) at runtime. |
| Qualify a real app (phase 4) | [Equipment Checkout](../samples/EquipmentCheckout/README.md) runs with SQLite by default. [Lifetime checks](NativePublication.md#binding-lifetime-and-threads), [multi-project tests](NativeDevelopment.md#run-the-real-app-release-gate) and [benchmarks](BindingComparison.md#build-times) cover different failure modes. |
| 1.1 and 1.2 | [Compact styles](SimpleXaml.md#write-a-compact-style-or-control-template), optional short properties and binding extensions, [Enter to submit](SimpleXaml.md#submit-a-search-on-enter), clear buttons, trimmed-text tooltips, [multi-selection](SimpleXaml.md#share-a-selection-between-a-list-and-a-grid) and [row actions](SimpleXaml.md#reveal-and-open-rows) shipped. |

## What still has limits in 1.8

- **Build speed.** The [500-view comparison](BindingComparison.md#upgrading-from-150-to-18)
  measured 7.41 seconds for a one-view edit and 0.85 seconds with no changes
  at the median. The earlier targets were under 5.5 and 1.2 seconds respectively.
  In 1.8, automatic worker reuse was limited to eligible local builds without peer
  generator candidates. See the [current policy](NativeDevelopment.md#optional-compiler-process-reuse).
- **Design data and Hot Reload.** A typed scope gives the editor a model type.
  Use `d:DataContext` for sample values. Edits to compiled bindings and
  expressions can still require a rebuild. See the [editor matrix](NativeDevelopment.md#editor-and-hot-reload-coverage).
- **Designer.** The [style and template preview](SimpleXaml.md#write-a-compact-style-or-control-template)
  expands compact Grid layout. Since 2.0 a standalone Grid also offers this action.
  The raw Designer can still require explicit namespace declarations.
- **IDE coverage.** Visual Studio 2026 is the primary editor. The Quick Info
  provider returned the expected type, but hover delivery varied across runs.
  Visible popups, keyboard shortcuts and [interactive Rider preview](NativeDevelopment.md#check-the-xaml-editor-in-rider)
  still need hands-on confirmation.

## Guidelines for future features

Preserve explicit syntax and document changes to defaults in the [upgrade guide](Upgrade2.md).
Prefer native WPF controls and build-time expansion. Keep the core free of
runtime DLLs and unused helpers. Distribute controls separately. Compare each change with stock
WPF in Checkout or a focused sample. Check keyboard use, accessibility,
templates, control lifetime and [build costs](NativeDevelopment.md#benchmark-wpf-builds)
for projects with and without the feature.

## Research — Prototypes and open questions

- **Rendering large lists.** Compare the 2.4 image experiment with
  [deferred loading](SimpleXaml.md#load-a-view-section-when-it-is-needed)
  before considering phases for other content.
- **Binding performance.** Measure the cost of WPF property lookup and notifications
  before considering a fully reflection-free binding path. Keep the existing
  [lifetime and threading guarantees](NativePublication.md#binding-lifetime-and-threads).
- **Developer tools.** Evaluate Hot Reload for changes to compiled expressions,
  a Rider plugin and Visual Studio Marketplace distribution. The current
  [VSIX comes from GitHub Releases](Migration.md#install-the-cli-and-visual-studio-extension).
- **Programming model.** See the [proposed path to 3.0](#proposed-path-from-28-to-30)
  for the evidence needed to change defaults.
