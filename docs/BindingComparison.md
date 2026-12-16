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

### Compiler and editor in 2.1 development

This pass centralizes WPF parser setup, recursion state and page scheduling.
Editor path queries stop after the binding walk. The build and Designer
still prepare a complete view.

The [build benchmark](../eng/Measure-WpfBuild.ps1) ran three repetitions per
package on 500 views with two bindings each. Both builds used the same package
version in isolated feeds, Windows x64, .NET SDK 10.0.405, Release and
`net10.0-windows`. The table shows median milliseconds with build servers
disabled and restore excluded.

| Build | 2.0 tag | 2.1 development | Stock WPF in each batch |
| --- | ---: | ---: | ---: |
| Clean | 10,440 | 9,468 | 6,261 / 4,643 |
| One XAML edit | 8,335 | 7,094 | 4,687 / 4,418 |
| Unchanged | 940 | 827 | 638 / 615 |
| Unrelated C# edit | 8,366 | 7,479 | 4,774 / 4,608 |

The batches ran separately. Stock WPF varied too, so the wall times alone
cannot establish a speedup. To isolate the compiler, both packages processed
the same input manifest five times each in alternating order. The median
preparation time changed from 1,710 to 1,719 ms, including 668 to 686 ms
for binding preparation and validation. All 1,001 generated files matched byte for byte.
The output manifests matched after normalizing the destination directories.

The [headless editor probe](NativeDevelopment.md#verify-diagnostics-in-the-live-visual-studio-editor) ran twice per version in
reverse order on the second pair. The median scan of 200 references took 78.9 ms
on 2.0 and 73.5 ms on the development build (40 timed scans per version).
The scan reused the Roslyn project snapshot. Median time to the first completion
list went from 2.04 to 1.96 ms across ten sessions per version. Both tests
exclude Visual Studio UI work.

#### Final 2.1 comparison

We built the 2.0 tag and the local candidate in isolated feeds with the
same package version. Each project had one warm-up rebuild, then four
single-view edits, each followed by an unchanged build. We reversed project
order on alternate rounds, kept the Roslyn server warm and used separate
Release builds without restore or MSBuild node reuse.

| Full build, median ms | Stock WPF | 2.0 | 2.1 candidate |
| --- | ---: | ---: | ---: |
| 500 views, one edit | 2,542 | 4,787 | 4,286 |
| 500 views, unchanged | 717 | 889 | 848 |
| Checkout, one edit | — | 3,882 | 3,747 |
| Checkout, unchanged | — | 694 | 648 |

The 500-view fixture used SDK 10.0.405 and two bindings per view. All
three versions referenced a local control and needed WPF's temporary
assembly. Both SDK 11.0.101 Checkout builds included the same verification
views. Checkout uses both stock and typed views, so there is no separate
stock-only app. Each edit changed the assembly and reached the prepared
XAML in both packages. Unchanged builds preserved the assembly hash.

The candidate finished first in three of four edit rounds on each project.
The ranges overlap. Treat the differences as local observations, especially
the 135 ms difference on Checkout.

In eight alternating pairs on the same 500-view input, the warm compiler
worker took 340 ms on 2.0 and 322 ms on the candidate. Median private
memory sampled after each request rose from 94.6 to 99.5 MiB. Each worker
reused 499 views. Generated file hashes matched and output manifests
matched after normalizing staging directories.

##### SDK generator experiment

A separate worker prototype checked five SDK generator binaries
and their interop dependency byte for byte. It retained one pack at a
time. Six requests alternated JSON source models and switched generator
packs from 10.0.16 to 10.0.15 and back. A project generator with the
same filename as the JSON generator checked for leaked static state.
Outputs matched the isolated worker on all six requests.

| Eight warm pairs | Candidate | Prototype | Median private memory |
| --- | ---: | ---: | ---: |
| 500 views | 336 ms | 108 ms | 101 → 104 MiB |
| Checkout | 458 ms | 292 ms | 120 → 141 MiB |

We also measured four single-node MSBuild sessions with explicit compiler
reuse and warm Roslyn. We ran the candidate first and last, with two
prototype sessions in between. Each session alternated two XAML edits,
discarding the initial pair. Across eight measured builds per worker,
median Native preparation fell from 693 to 377 ms. Median full build time
fell from 3,585 to 3,399 ms on 500 views. The assembly SHA-256 matched
across workers for each version of the view. The full build ranges overlap.

These experimental results apply only to repeated requests in one process.
Automatic reuse excludes projects running peer generators. The package
keeps fresh generator assemblies per request. SDK updates, dependency
resolution and retained memory need further evaluation before offering a
switch.

#### Editing a view in a large C# project

The next pass changed how Native reads C# inputs. On multicore machines
with at least 128 distinct source files, each worker reads a file, checks its
content hash and parses it. Native hands Roslyn the trees in project order and
reports the earliest failure in that order.

We compared the first 2.1 pass with this change using 500 views and 2,500
extra model files (3,004 compiler inputs in C#). Use
[`-ViewCounts 500 -ExtraSourceFiles 2500`](NativeDevelopment.md#benchmark-wpf-builds)
to reproduce the project size. The SDK and build settings match the table above.

| Median, ms | First pass | Parallel C# inputs |
| --- | ---: | ---: |
| Read configuration and C# inputs | 271 | 144 |
| Compiler preparation including that step | 1,818 | 1,669 |
| Full WPF edit build | 9,351 | 9,254 |

The first two rows come from six fresh compiler launches per package,
alternating which ran first. All twelve processed the same single-view
edit, reused 499 pages and produced byte-identical generated files. The
output manifests matched after normalizing staging paths.

The last row covers four pairs of separate `dotnet build` calls, alternating
the order and checking the edited tag in prepared XAML after each build.
The new build finished first in three pairs. Both versions were slower in
the first pair. The 97 ms median difference is small relative to that variation.
WPF called the C# compiler twice per edit, taking about 5.6 seconds combined
at the median. These figures apply to fresh processes with build servers
disabled. They do not predict the time inside a running IDE.

#### Warm worker experiments

We replayed one changed XAML page in two already running Native compiler
processes. Each row shows medians in milliseconds over 12 pairs after a
warm-up pair, alternating which worker ran first. These timings exclude
MSBuild, WPF markup compilation and the final C# build.

| Project | Original | Reuse verified C# trees | Pairs faster with reuse |
| --- | ---: | ---: | ---: |
| 500 views | 322 | 318 | 8/12 |
| 500 views and 2,500 extra C# files | 422 | 398 | 10/12 |
| EquipmentCheckout, 54 views | 474 | 455 | 10/12 |

Generated files matched byte for byte. Manifests matched after normalizing
staging paths. Both workers reused all but the edited view. The tree cache
cost about 6–8 MiB of additional median private memory in these runs.

A separate fixed-input prototype retained five .NET reference-pack generator
assemblies as well as the trees. Worker time fell from 319 to 94 ms on 500
views and from 478 to 276 ms on Checkout. This experiment did not cover
replacing SDK files or switching SDKs. It is not a package setting.

Two counterexamples constrain further work. A generator with a static counter
detected a second invocation when we shared all generator assemblies. Another
generator read XAML as an additional file. A one-character margin edit changed
a generated property used by a different view, even with the same file size
and timestamp. That view must still report the binding error.

#### Preparing a single-view edit

A warm Roslyn C# server still leaves Native with a separate compiler
launch on this workload. On a 500-view project the generator driver and
configuration discovery accounted for most of that compiler time. We kept
all peer generators enabled and retained the portable compiler.

Native now encodes each publication record into one UTF-8 buffer. It hashes
the payload in place and appends the existing ASCII checksum trailer.
Two runs of 14 paired publications each reused 500 expression views and
compared every output byte, including non-ASCII text. Median managed
allocation during publication fell from about 23.3 MB to 19.4 MB per publication.
This measures the publication step alone. Its elapsed time varied between runs.

| Median after one edit, ms | Native before | Native after | Full build before | Full build after |
| --- | ---: | ---: | ---: | ---: |
| 500 ordinary bindings | 1,037 | 1,050 | 2,128 | 2,135 |
| 500 expressions | 1,239 | 1,251 | 4,202 | 4,288 |
| Equipment Checkout | 1,445 | 1,428 | 3,745 | 3,749 |

We ran ten pairs for each 500-view workload and four for Checkout, varying
which package ran first. The settings match the [C# pass comparison](#wpf-temporary-and-final-compilation).
Native time is included in full build time. The updated package finished
first in six of ten ordinary builds and five of ten expression builds.
All three full-build medians were slightly slower. The repeatable gain
was lower allocation during publication.

#### WPF temporary and final compilation

A same-assembly CLR namespace can make WPF compile a temporary assembly
before compiling the application. Removing the unused implicit `local`
declaration let a project of plain views skip that first C# pass. Projects
using local types or generated binding factories still need both passes.

| Median full build after one edit, ms | Before | After | C# passes |
| --- | ---: | ---: | --- |
| 500 plain views, stock WPF reference | 941 | — | 1 |
| 500 compact views, ordinary `{Binding Name}` | 3,247 | 2,114 | 2 → 1 |
| 500 views with `{tx:Expression Count + 1}` | 4,514 | 4,120 | 2 |
| Equipment Checkout with verification views | 3,484 | 3,542 | 2 |

Each row uses four timed Release builds per package after warm-up, with
the order reversed for two pairs. Stock WPF was measured once per round
with explicit headers. The 500-view projects used .NET 10 and Checkout
used .NET 11. Each build changed one view's `Tag`, skipped restore,
disabled MSBuild node reuse and kept Roslyn's shared compiler warm.
Binary logs supplied the C# task counts. The driver checked the edited
tag in Typed XAML's published output after each build.

On the expression fixture, sharing the converter implementation reduced
generated C# from 3,920,164 to 1,213,466 characters. The two C# tasks
fell from 647 and 624 ms to 443 and 425 ms at the median. Checkout
went from 16 converter implementations to one, reducing generated C#
from 699,713 to 617,994 characters. Its median build took 58 ms longer
and the ranges overlapped, so we saw no clear build speedup there.

These are local command-line timings. The 500-view fixtures deliberately
repeat the same markup and amplify its effect.

#### Configuration discovery and source generators

We overlapped XAML namespace discovery with reading assembly settings and
cached per-file analyzer options for the lifetime of one compilation request.
Both packages ran the same generators. The pre-generation phase includes
Roslyn loading references and binding assembly attributes. Some of the
namespace work moved into this phase.

| Median, ms | 500 views before | After | Checkout before | After |
| --- | ---: | ---: | ---: | ---: |
| Pre-generation options | 285 | 235 | 325 | 292 |
| Roslyn generator driver | 369 | 373 | 470 | 487 |
| Total Native preparation | 1,956 | 1,877 | 1,977 | 1,914 |
| Full build after one XAML edit | 7,285 | 7,397 | 6,081 | 6,068 |

The first three rows use seven fresh compiler processes per package and
project, alternating order on the same inputs. The phases are part of the
total. All 1,001 generated files for the .NET 10 fixture and 107 for the
.NET 11 Checkout app matched byte for byte. Manifests matched after
normalizing staging paths. Generator execution showed no speedup.

The last row times four `dotnet build` calls per package after a warm-up
edit, excluding restore and disabling build servers. Each build changed a
view's tag and checked it in the published XAML. The 500-view
median was slightly slower and Checkout was nearly unchanged. The ranges
overlapped, so these samples do not establish an end-to-end improvement.

In a separate experiment, we excluded the three SDK interop generators
from Native preparation on these fixtures. Median generator driver time
over three runs per case fell from 345 to 93 ms for 500 views and from
483 to 376 ms for Checkout. Those figures cover the generator driver
alone. A project can [skip specific generators](NativeDevelopment.md#skip-peer-generators-in-native-preparation)
after verifying the generated types and diagnostics it needs. The package
continues to run them by default.

#### Reusing parsed XAML during validation

We tried sharing a parsed document across binding validation passes for
one page. The prototype discarded the document on the first XML change.
A simple binding went from two parses to one and an expression from three
to one. A `tx:If` rewrite still needed two fresh parses.

In a warmed .NET 10 probe with 20 bindings, 20 visibility checks and 20
expressions on one page, a single parse took 0.19 ms compared with 83 ms
for the whole preparation. Reuse cut allocations on the calling thread
from 7.06 to 6.83 MB per preparation. All seven probe cases produced the
same results, including the invalid binding.

| Median Native preparation, ms | Existing compiler | With reuse |
| --- | ---: | ---: |
| 500 views | 1,796 | 1,823 |
| Equipment Checkout | 1,875 | 1,895 |

We alternated 11 fresh compiler processes per version per project using
the same inputs without instrumentation or page reuse. These timings
exclude the rest of the WPF build. All 1,001 generated files for the
fixture and 107 for Checkout matched byte for byte. Manifests matched
after normalizing staging paths. The timing ranges overlapped and neither
median improved, so we dropped the cache.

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
