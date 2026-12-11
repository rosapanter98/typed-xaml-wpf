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

Typed XAML also checks resource keys and value types, infers supported template and DataGrid item types, and expands compact Grid and StackPanel markup. See the examples and the measured stock WPF comparison for details. [Before and after examples](SimpleXaml.md) · [Performance measurements](../README.md#performance-measurements)
