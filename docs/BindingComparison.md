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

### Build times

Since 0.6.0, editing one view can
[reuse the prepared XAML and binding code for unchanged views](NativePublication.md#reuse-after-editing-a-view).
WPF still runs its own markup and C# compilation steps.

For projects that keep their view models in a referenced library, an
implementation-only change can rebuild the model DLL and reuse the prepared
XAML. [When a C# edit rebuilds typed XAML](NativeDevelopment.md#when-a-c-edit-rebuilds-typed-xaml)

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
