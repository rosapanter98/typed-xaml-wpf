# Compiled bindings and inline converters for WPF

These approaches all let a WPF view display a calculated value. They differ in when the expression is checked, where it runs, and how it fits into an existing view.

| Approach | What WPF runs | Where it fits | Documentation |
| --- | --- | --- | --- |
| Stock `Binding` | WPF resolves a property path and can call an `IValueConverter`. | Use ordinary bindings for runtime-selected sources. Put calculations you want to share or unit test in the ViewModel or a converter. | [WPF data binding](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/data/) |
| Typed XAML Native | The build checks the expression and generates C# accessors inside the app. Stock WPF still loads BAML and runs the binding. | Add checked paths and expressions alongside ordinary bindings. The package ships build tooling and adds no app runtime DLL. | [Generated code and runtime behavior](NativePublication.md#read-a-generated-binding) |
| CompiledBindings.WPF | The build generates C# for `{x:Bind}`. The library also documents one-time `{x:Set}`, bindings to events, and awaiting `Task<T>` values. | Use WinUI-style syntax in WPF, especially when the view needs those additional forms. | [CompiledBindings](https://github.com/levitali/CompiledBindings#xbind-markup-extension) |
| QuickConverter | A markup extension parses and compiles C#-like converter expressions at runtime. The app references QuickConverter and registers the expression namespaces at startup. | Keep existing WPF bindings and put small converter expressions beside them in XAML. | [QuickConverter](https://github.com/JohannesMoersch/QuickConverter#quick-setup-steps) |

## The same calculation

Each example doubles `CheckoutModel.ItemCount`. With `INotifyPropertyChanged` on the model, the displayed number follows changes to the count.

In stock WPF, expose `DoubleItemCount` on the ViewModel and raise its change notification when `ItemCount` changes.

~~~xml
<TextBlock Text="{Binding DoubleItemCount}" />
~~~

With Typed XAML, declare `xmlns:tx="urn:typed-xaml"` and set `tx:Scope.DataType="local:CheckoutModel"` on the view. Map `local` to the CLR namespace containing `CheckoutModel`, for example `xmlns:local="clr-namespace:CheckoutDemo"`.

~~~xml
<TextBlock Text="{tx:Expression ItemCount * 2}" />
~~~

With CompiledBindings.WPF, declare `xmlns:mx="http://compiledbindings.com/x"`, add `mx` to `mc:Ignorable`, and set `mx:DataType="local:CheckoutModel"`.

~~~xml
<TextBlock Text="{x:Bind ItemCount * 2, Mode=OneWay}" />
~~~

With QuickConverter, declare `xmlns:qc="http://QuickConverter.CodePlex.com/"` and register `System` with `QuickConverter.EquationTokenizer.AddNamespace(typeof(object))` before loading the view.

~~~xml
<TextBlock Text="{qc:Binding '$P * 2', P={Binding ItemCount}}" />
~~~

The three package examples were smoke-tested in detached WPF views. Changing `ItemCount` from `3` to `4` changed the text from `6` to `8`. The Typed XAML 0.2 development build and CompiledBindings.WPF 1.0.19.7 ran on .NET 8. QuickConverter 1.2.5 ran on .NET Framework 4.8.

Misspelling `ItemCount` produced a build error on the XAML line in Typed XAML
([TX0201](Diagnostics.md#tx0201)) and CompiledBindings. In the QuickConverter
example, a misspelling in the ordinary `P={Binding ItemCount}` path built
successfully and left the text empty at runtime.

Typed XAML also checks resource keys and value types, infers supported template and DataGrid item types, and expands compact Grid and StackPanel markup. [See WPF before and after](SimpleXaml.md).

## Performance measurements

### Build costs in the 2.0 candidate

#### Rebuilding after an identical save

The 2.0 build task now reuses verified preparation when only a view's
timestamp changes. A save can still trigger work in the WPF build.

On the same 500-view fixture, four pairs of Release builds alternated
which package ran first. Each pair changed an eight-character `Tag` in
`View0250.xaml`, built, touched the file without changing its bytes and
built again. Each build had to produce the expected tag in prepared XAML.
Times are medians in milliseconds with build servers disabled.

| Change | Before | After |
| --- | ---: | ---: |
| Change the tag | 6,503 | 6,518 |
| Touch the same view | 3,351 | 2,368 |

All eight edits generated fresh output. All four identical saves reused
the previous preparation with the new package. None did before the change.
Identical saves took 29% less time. Real edit times were effectively flat.

Three separate rounds of `eng/Measure-WpfBuild.ps1` showed the following
medians on .NET SDK 10.0.405. Stock WPF also ran faster in the second
batch, so the table alone cannot establish a general compiler speedup.

| Operation (ms) | Before | After | Stock before | Stock after |
| --- | ---: | ---: | ---: | ---: |
| Clean build | 12,973 | 8,803 | 5,094 | 4,224 |
| Edit one view | 8,372 | 6,855 | 5,018 | 4,437 |
| No changes | 975 | 824 | 772 | 574 |
| Edit unrelated C# | 9,548 | 7,154 | 5,355 | 4,140 |

#### Earlier 1.9 comparison

Three rounds of `eng/Measure-WpfBuild.ps1` on the same Windows x64 machine,
.NET SDK 10.0.405, 500 views, Release, build servers disabled. Each column
shows median wall time in milliseconds. Restore and the clean step are excluded.
The 1.9 baseline includes the pending editor and editable column work.
Stock WPF was measured alongside each candidate.

| Operation | 1.9 | 2.0 | Stock alongside 1.9 | Stock alongside 2.0 |
| --- | ---: | ---: | ---: | ---: |
| Clean build | 9,726 | 9,426 | 4,048 | 4,398 |
| Edit one XAML view | 6,690 | 6,633 | 4,123 | 4,150 |
| No changes | 780 | 873 | 590 | 591 |
| Edit unrelated C# | 7,008 | 7,429 | 4,165 | 4,452 |

The small changes in clean and single-view timings were within the observed
variation. The 2.0 unrelated C# runs ranged from 7.10 to 11.38 seconds.
The unchanged-build difference did not repeat in a follow-up with one
warm-up and nine alternating pairs on the same projects. The medians were
778 ms for 1.9 and 775 ms for 2.0.

The compiler skips the deferred visual traversal on ordinary pages. In
a separate warmed compiler probe with 80 text blocks, this removed 12,736
bytes of allocation from that pass per preparation. Whole-page time changed
by less than 0.4%. These measurements show an allocation saving without
establishing a whole-build speedup.

### Build costs in 1.9 development

The final C# pass skips repeated configuration checks when Native has
selected pages and supplied its compilation context. The temporary WPF
pass, design-time builds and projects without a prepared page keep their
checks. Compiler reuse eligibility is unchanged.

On the same Checkout snapshot, one profiled final C# pass spent 144 ms
in the Typed XAML generator on 1.8 and 19 ms on 1.9. Total generator time
in that pass was 533 and 520 ms. Whole builds showed no consistent speedup.

The tables give medians with the observed range in milliseconds. All runs
used Windows x64, Release builds and disabled build servers. Restore was
outside the timed steps.

| Checkout on SDK 11.0.101 | 1.8 | 1.9 development |
| --- | ---: | ---: |
| Edit one XAML margin | 5,981 (5,935–6,124) | 6,108 (5,917–6,141) |
| No changes | 798 (779–822) | 813 (808–815) |
| Edit an unrelated C# method | 6,519 (6,450–6,782) | 6,479 (6,422–6,971) |

Three paired rounds used MVVM Toolkit and the same 1.8 app sources.
All 52 prepared pages and 51 generated sources matched after normalizing
paths. A separate [ReactiveUI check](../eng/Test-NativeReactiveUiPeer.ps1)
caught the invalid binding after a method-body edit.

The [500-view benchmark](../eng/Measure-WpfBuild.ps1) used SDK 10.0.405.
Each version ran three rounds alongside stock WPF, alternating which
project built first. The two stock columns show how the machine varied
between runs. Clean timings exclude the clean command.

| 500 views | Stock with 1.8 | 1.8 | Stock with 1.9 | 1.9 development |
| --- | ---: | ---: | ---: | ---: |
| Clean | 4,095 (4,027–7,023) | 7,832 (7,795–8,412) | 4,149 (4,125–6,090) | 8,808 (8,009–10,134) |
| Edit one XAML tag | 4,047 (4,015–4,365) | 6,674 (6,664–6,717) | 4,166 (4,115–4,184) | 7,014 (6,482–9,637) |
| No changes | 569 (568–578) | 790 (789–805) | 587 (583–593) | 865 (770–1,293) |
| Edit unrelated C# | 4,153 (4,113–4,183) | 6,994 (6,933–7,001) | 4,429 (4,203–5,990) | 7,910 (6,942–7,953) |

All four 1.9 medians were slower in these separate runs. The stock WPF
medians also rose. To check the C# result, we repeated the method-body
edit four times per version on the restored projects, alternating which
version went first. The median was 7,361 ms (7,199–7,535) for 1.8 and
7,135 ms (6,917–7,341) for 1.9. The 1.9 build finished first in all four
pairs. The size of the difference varied by workload, so plan around
measurements from your own project.

### Editor responsiveness in 1.6 development builds

A headless Visual Studio workspace replayed completion on a page with 100
bindings. Each session started after `Owner.` in a changed buffer and typed
`Displ` one character at a time. We discarded one warmup and measured five
sessions against 1.5.0 and the development build on the same machine.

| Median work per lookup | 1.5.0 | 1.6 development |
| --- | ---: | ---: |
| First member list (5 requests) | 110.87 ms | 2.77 ms |
| Filter the list (25 requests) | 116.97 ms | 0.08 ms |
| First list allocations | 21.77 MB | 1.05 MB |
| Filter allocations | 21.77 MB | 0.078 MB |

These [measurements](NativeDevelopment.md#verify-diagnostics-in-the-live-visual-studio-editor) cover provider work and
AppDomain allocations. They exclude Visual Studio scheduling, popup rendering
and retained memory. Cached hover and definition lookups stayed below 0.03 ms
at the median in both runs. The cache keeps one candidate list per live
Roslyn compilation. A different receiver, surrounding text, target, options
or compilation requires a fresh query. Changing a shared dictionary invalidates
the resource query through its project snapshot.

### Checkout builds during 1.6 development

We built the same Equipment Checkout sources from the 1.5.0 tag with
each package on Windows x64, .NET SDK 11.0.101, Release configuration.
Both copies included the verification views and both shorthand settings.
After restore and an initial build we used `--no-restore`, disabled build
servers and left compiler worker reuse off. Each round built unchanged,
changed a margin in `CompiledEditor.xaml`, then changed a font size in
`CheckoutRow.xaml`. Each column reports the median elapsed time.

| Build | 1.5.0 (7 rounds) | 1.6 development (7 rounds) | 1.5.0 (last 4) | 1.6 development (last 4) |
| --- | ---: | ---: | ---: | ---: |
| Unchanged | 0.83 s | 0.81 s | 0.74 s | 0.80 s |
| Edit one view | 8.95 s | 10.42 s | 9.18 s | 8.71 s |
| Edit a shared template | 11.23 s | 10.03 s | 9.98 s | 8.15 s |

The initial three rounds were separate runs per version. We alternated
which version went first in the final four. The single-view result reversed
with the order change. Native preparation for that edit still deserves
profiling. Its seven-round median went from 1.94 s to 2.45 s, with individual
candidate timings from 1.64 s to 3.97 s. The variation prevents a firm
conclusion about build speed. Across versions, the final 50 prepared pages
and 49 generated C# files matched after normalizing checkout paths.

### Checkout edits during 1.8 development

Four alternating pairs of Release builds used the same 51-view Checkout
snapshot on SDK 11.0.101 with MVVM Toolkit and SDK generators enabled.
Each pair measured an unchanged build and a margin edit to one view
after restore. Each build used a new process with build servers disabled.

| Median | 1.7 development | 1.8 development |
| --- | ---: | ---: |
| Unchanged build | 866 ms | 800 ms |
| Edit one view | 6.15 s | 6.05 s |
| Native preparation during the edit | 1,474 ms | 1,403 ms |

The total edit times overlapped, so the wall-clock difference is small
relative to run-to-run variation. All 51 prepared pages and 50 generated
C# files matched after normalizing paths. The [compiler-only comparison](NativeDevelopment.md#benchmark-wpf-builds)
isolates the effect of overlapping XAML preparation and generator discovery.

### Checkout edits during 1.7 development

Eight alternating pairs compared the 1.6 development build with 1.7 on
the same 50-view Checkout project, with .NET 11, verification views and
both shorthand options enabled. Each Release build used a separate
`dotnet build --no-restore` invocation with compiler reuse disabled.

| Median | 1.6 build | 1.7 build | 1.6 preparation | 1.7 preparation |
| --- | ---: | ---: | ---: | ---: |
| Unchanged | 0.67 s | 0.77 s | 34 ms | 36 ms |
| Edit the checkout editor | 6.36 s | 6.77 s | 1,491 ms | 1,515 ms |
| Edit the shared row | 7.00 s | 6.96 s | 2,196 ms | 2,119 ms |

The unchanged and editor medians increased. Other local tests overlapped
some builds and editor times ranged from 5.88 to 10.56 seconds. These
results do not establish a general speedup. All 50 prepared XAML files
matched. Seven of 49 generated C# files changed with the control helpers.
See the [separate worker benchmark](NativeDevelopment.md#benchmark-wpf-builds)
for the effect of automatic process reuse within a single MSBuild node.

### Compiler worker memory

On .NET SDK 10.0.405, a separate 100-view test alternated fresh and reused
compiler processes in the same MSBuild node. Five pairs after warmup gave
median preparation times of 1.63 s and 0.52 s, and median edit builds of
5.65 s and 4.53 s respectively. The two modes produced identical assemblies
for each edit. We also ran other verification work on this machine, so use
these figures as a local comparison. The existing worker option remains
[experimental](NativeDevelopment.md#optional-compiler-process-reuse).

`eng/Measure-WpfBuild.ps1 -CompilerReuse` records `WorkerPrivateBytes` after
each warm request, outside the timer. The five samples ranged from 73 to
91 MiB. The fresh worker had exited by then. This is a short run, so it
cannot establish a long-term memory bound.

### Build times

Since 0.6.0, editing one view can
[reuse the prepared XAML and binding code for unchanged views](NativePublication.md#reuse-after-editing-a-view).
WPF still runs its own markup and C# compilation steps.

For projects that keep their view models in a referenced library, an
implementation-only change can rebuild the model DLL and reuse the prepared
XAML. [When a C# edit rebuilds typed XAML](NativeDevelopment.md#when-a-c-edit-rebuilds-typed-xaml)

#### Upgrading from 1.5.0 to 1.8

We ran the [500-view build benchmark](NativeDevelopment.md#benchmark-wpf-builds)
on Windows x64 with SDK 10.0.405. Each view used two one-way bindings and a
local control. Both Typed XAML versions used identical XAML with explicit
namespaces. Stock WPF used ordinary bindings. Each of three rounds started with
a different project. Release builds ran with build servers disabled. Times
exclude restore and the clean command.

| Median seconds, 500 views | Clean build | Edit one XAML tag | No changes | Edit unrelated C# |
| --- | ---: | ---: | ---: | ---: |
| Stock WPF | 5.96 | 7.83 | 0.63 | 4.81 |
| Typed XAML 1.5.0 from NuGet | 10.94 | 8.11 | 0.98 | 8.61 |
| Typed XAML 1.8 development | 9.85 | 7.41 | 0.85 | 7.56 |

The 1.8 build retained its generated files on every unchanged build and
reflected every edit. A single XAML edit took 7.31–9.45 seconds on 1.8,
7.82–12.15 on 1.5 and 4.59–8.60 on stock WPF. Stock WPF finished that edit
first in two of the three rounds. The variation makes the median alone a
poor predictor of which will finish first on another machine.

#### Editing a shared template in 1.5

One [typed data template](SimpleXaml.md#share-a-typed-template-across-views)
had four bindings and 40 consumers, split evenly between lists and detail
views. We changed one field from `Borrower` to `Requestor`, then built again
without changes. Each edit changed the assembly. Unchanged builds preserved
the assembly and the typed builds reused the previous generated files.

| 40 views, seconds | Clean build | Edit the shared template | No changes |
| --- | ---: | ---: | ---: |
| Stock WPF | 4.05 | 4.11 | 0.65 |
| Typed XAML 1.3.0 | 6.18 | 6.34 | 1.10 |
| Typed XAML 1.5 development | 6.38 | 6.00 | 0.81 |

These are medians of three rounds in rotating order on Windows x64 with
SDK 10.0.405 and `net10.0-windows`. Each round used fresh Release projects
with build servers disabled and restore outside the timer. We built 1.3.0
from its tag. The 1.5 build preceded the fix for styles that redirect item
content. The benchmark used no container styles. Timings varied across rounds,
so these numbers describe this workload only.

#### 1.3 development build compared with 1.2

We measured 500 views on Windows x64 with SDK 10.0.405 and
`net10.0-windows`. Each view had two one-way bindings and a local control
that required WPF's second markup pass.

The table shows median seconds across six rounds of the
[one-project benchmark](NativeDevelopment.md#benchmark-wpf-builds).
Each round used a different ordering of stock WPF, NuGet 1.2.0 and the
local 1.3 build. We disabled build servers, used Release and excluded
restore and the clean command from the timer.

| 500 views | Clean build | Edit one XAML tag | No changes | Edit unrelated C# |
| --- | ---: | ---: | ---: | ---: |
| Stock WPF | 4.87 | 4.81 | 0.66 | 4.85 |
| Typed XAML 1.2.0 | 13.48 | 7.85 | 0.93 | 8.84 |
| Typed XAML 1.3 development | 10.12 | 8.20 | 1.19 | 10.07 |

The build now lets Windows cache writes to [generated files](NativePublication.md#storage-and-authority)
while retaining the final hash checks. Clean builds beat 1.2 in all six
rounds. Each incremental case beat 1.2 in only two rounds. Timings varied
substantially even for stock WPF, so we cannot claim an incremental speedup.
Both versions reused their publication on every unchanged build. The generated
XAML and C# after edits matched a fresh build of the same inputs.

#### Reusing unchanged generated files

A C# edit can require checking all 500 views again even if the generated
files are identical. The local 1.4 builds below were prototypes for 1.5.
The compiler compares the
regenerated bytes with the previous output digests. The build task
[validates the retained objects](NativePublication.md) before reuse.

Three paired compiler runs on 500 views produced matching hashes for all
1,001 outputs. Reusing them avoided staging 1,001 temporary files. The median
time for the output step went from 250 ms to 44 ms. That measurement covers
just the output step. The compiler still checks every affected binding.

The full build results were mixed. These are medians of three Release
builds on Windows x64 with SDK 10.0.405, build servers disabled and restore
excluded. Each version had its own stock WPF comparison.

| 500 views | Clean | Edit one XAML tag | No changes | Edit unrelated C# |
| --- | ---: | ---: | ---: | ---: |
| Stock WPF alongside 1.3 | 5.03 s | 5.74 s | 811 ms | 5.25 s |
| Typed XAML 1.3.0 | 10.22 s | 8.01 s | 1,018 ms | 9.13 s |
| Stock WPF alongside 1.4 | 5.92 s | 5.61 s | 758 ms | 6.62 s |
| Typed XAML 1.4 development | 12.43 s | 7.91 s | 1,093 ms | 9.55 s |

Stock WPF times also varied between runs. To compare the case that uses
the new optimization, we then alternated package order across four pairs of
C# edits and checked that each edit changed the app assembly. The 1.4 build
finished sooner in three pairs. Median elapsed time went from 11.48 s to
8.36 s and the Native preparation task went from 3.15 s to 2.11 s.
Two of the four 1.3 builds exceeded 13 seconds, so the size of the
improvement is uncertain. We saw no consistent speedup for other edits.

#### Incremental builds after tuning file processing

We ran six more rounds on the same 500 views, rotating the three package
versions within each edit. Each run recorded MSBuild task times alongside
wall-clock time. Compare medians within this table because machine load
varied between runs.

| Package | No changes | Edit one XAML tag | Edit unrelated C# |
| --- | ---: | ---: | ---: |
| NuGet 1.2.0 | 950 ms | 8.45 s | 9.42 s |
| Initial 1.3 build | 977 ms | 7.59 s | 9.17 s |
| Revised 1.3 build | 946 ms | 7.77 s | 8.61 s |

The revised build uses up to eight workers for large file batches and skips
copying temporary file entries into the output record. On unchanged builds,
Native preparation fell from 121 to 92 ms at the median and beat the initial
1.3 build in five of six rounds. Results for edits were mixed. A XAML edit
took slightly longer overall even though Native preparation dropped from
1.53 to 1.52 seconds. Each version produced the same generated files and
diagnostics as its own clean rebuild.

#### Earlier comparison across project layouts

| Project layout | Compiler | Clean build | Edit one view | No changes |
| --- | --- | ---: | ---: | ---: |
| One project | Stock WPF | 4.96 s | 4.93 s | 0.66 s |
| One project | Typed XAML | 17.03 s | 7.43 s | 0.89 s |
| Seven projects | Stock WPF | 9.24 s | 5.74 s | 1.40 s |
| Seven projects | Typed XAML | 16.01 s | 7.56 s | 1.51 s |

These are medians of three Release builds per case on the development
branch. We alternated build order, disabled build servers and excluded
restore and clean commands. The XAML edit changed a single `Tag`.
Clean builds varied most. The single-project Typed XAML timings ranged
from 12.16 to 33.21 seconds.

In the single project, editing an unrelated C# method took 4.84 seconds
with stock WPF and 9.06 seconds with Typed XAML. Native ran preparation
again for each C# edit and reused its outputs on all unchanged builds.

The seven-project test used a host, a shared MVVM Toolkit model and five
100-view libraries. Both apps loaded every view and checked property
updates before and after each XAML edit.

### DataGrid runtime

For runtime measurements, we used two detached WPF DataGrids on .NET 10.0.16
with 10,000 source rows. Each value is the median of seven alternating
pairs following three warm-up pairs. Both grids realized up to 24 rows
at the final scroll position.

| DataGrid workload | Stock WPF | Typed XAML |
| --- | ---: | ---: |
| Scroll to 100 positions and check the bound cells | 248.74 ms | 264.29 ms |
| Increment 10,000 values and let the grid settle | 0.63 ms | 0.65 ms |

Scrolling includes layout, virtualization and binding work. The update
test checks the last visible cell after the model changes.
[Reproduce the single-project and DataGrid benchmarks](NativeDevelopment.md#benchmark-wpf-builds).
