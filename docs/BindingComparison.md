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
