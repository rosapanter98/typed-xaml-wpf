# WPF compiled bindings vs. ordinary bindings

With a standard WPF `Binding`, WPF resolves a property path at runtime.
Typed XAML checks `tx:Bind` at build time and generates C# accessors in
the app. WPF still manages the binding and its update timing.

Install with `dotnet add package TypedXaml.Wpf` in a C# WPF project.
Use the [MVVM Toolkit example](Quickstart.md#use-the-mvvm-toolkit) with `xmlns:tx="urn:typed-xaml"`
and `tx:Scope.DataType="vm:CheckoutViewModel"`.

## Compare two editors for the same property

Start with ordinary bindings. Typing in the field updates the preview
without waiting for the field to lose focus.

~~~xml
<StackPanel>
    <TextBox Text="{Binding EditorTitle, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
    <TextBlock Text="{Binding EditorTitle}" />
</StackPanel>
~~~

Switch only the editor to a compiled binding. Leave the preview on WPF
so you can see the two bindings sharing the same model.

~~~xml
<StackPanel>
    <TextBox Text="{tx:Bind EditorTitle, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />
    <TextBlock Text="{Binding EditorTitle}" />
</StackPanel>
~~~

Run `dotnet run` and type a title. Both versions update the preview on
each edit. The `Mode` attribute selects the WPF `BindingMode`. Here
`TwoWay` lets the editor write to the model. Remove
`UpdateSourceTrigger=PropertyChanged` and the default
`TextBox.Text` binding writes back on loss of focus. The model must
raise `PropertyChanged` for the preview to pick up the new value.

## Which should I choose?

- Use `tx:Bind` when the source is known and a rename should break the build.
- Keep `Binding` for paths determined at runtime. For existing typed views,
  `<TypedXamlValidateBindings>true</TypedXamlValidateBindings>` in a project
  property group opts into checks on supported ordinary bindings.
- For a display rule that needs a calculation, try an
  [inline expression](InlineConverters.md).

The compiler check cannot guarantee the runtime data context is correct.
For details, [inspect a generated binding](NativePublication.md#read-a-generated-binding)
or [compare WPF binding libraries](BindingComparison.md).
