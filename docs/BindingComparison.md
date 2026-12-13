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

We measured 500 views on Windows x64 with SDK 10.0.405 and
`net10.0-windows`. Each view had two one-way bindings and a local control
that required WPF's second markup pass.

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
