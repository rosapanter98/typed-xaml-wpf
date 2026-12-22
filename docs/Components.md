# WPF components

Use the same `TypedXaml.Wpf` package as the views in your project. Import
`TypedXaml.Wpf` in C#. The generator runs during compilation, including
WPF's temporary assembly build. It adds no runtime DLL. A project without
component attributes gets no component declarations.

For a view with its own state, start with the [3.0 filter component](Upgrade3.md#2-reactive-component-authoring).
A separate view model can also use [generated state, validation and commands](Upgrade3.md#validate-a-form-and-cancel-an-async-command)
without `[Component]`.

## Generate a dependency property

With a C# 13 or newer compiler, declare a partial property on a partial
control. This example uses the standard WPF namespace alongside the new
attributes.

~~~csharp
using System.Windows;
using System.Windows.Controls;
using TypedXaml.Wpf;

namespace Demo;

public partial class SearchBox : TextBox
{
    [DependencyProperty]
    public partial string? Placeholder { get; set; }
}
~~~

This generates `SearchBox.PlaceholderProperty` and implements the CLR
accessors with `GetValue` and `SetValue`. A control template can read
`Placeholder` through `TemplateBinding`. The property alone adds no visuals.

## Generate an attached property

Declare the getter as a public static partial method. The generator
implements the getter and creates `Hints.SetRank` and `Hints.RankProperty`.

~~~csharp
using System.Windows;
using TypedXaml.Wpf;

namespace Demo;

public static partial class Hints
{
    [AttachedProperty]
    public static partial int GetRank(DependencyObject target);
}
~~~

Both properties work on a regular WPF element. With `xmlns:local="clr-namespace:Demo"`
and `xmlns:tx="urn:typed-xaml"` on a typed view, write

~~~xml
<local:SearchBox Placeholder="{tx:Bind SearchHint}" local:Hints.Rank="1" />
~~~

Keep the owner a top-level, non-generic partial class. Attached properties
use WPF's default metadata. Keep the component generator enabled during
Native preparation when XAML depends on generated members.
`TypedXamlSkipGenerators=*` skips this generator during preparation.

## Control authoring in 2.5

Use C# 13 or newer for partial properties. The optional [controls](Controls.md)
use the same generator. You can build your own control with the core package alone.

### Set defaults and react to changes

These members come from `NavigationView`.

~~~csharp
[DependencyProperty(TwoWay = true)]
public partial object? SelectedItem { get; set; }

[DependencyProperty(Default = 180d, Validate = nameof(ValidWidth))]
public partial double PaneWidth { get; set; }

private static bool ValidWidth(double width) => width >= 0 && double.IsFinite(width);
~~~

| Intent | Declaration |
| --- | --- |
| Set a shared WPF default | Use `Default` for a constant or `DefaultMember = nameof(DefaultIncrement)` for a static field, readable property or parameterless method. WPF shares this value across instances. |
| Update the source by default | Set `TwoWay = true`. An explicit binding mode still wins. |
| Recalculate layout | Set `AffectsMeasure = true`. |
| Observe a change | Implement `partial void OnPaneWidthChanged(double value)` or set `Changed = nameof(Resize)` for an instance method taking the new value or both old and new values. |
| Reject invalid values | Point `Validate` at a static method returning `bool` for the property type. The default must also pass. |
| Constrain values per control | Point `Coerce` at an instance method taking and returning the property type. Call WPF's `CoerceValue` when another property changes the limits. |
| Expose read-only state | Declare `[DependencyProperty] public partial bool IsBusy { get; private set; }`. The setter uses a private WPF key. Omit `TwoWay`. |

`Changed` and `Coerce` also accept the standard static WPF callback signatures.
Keep manual registration for shared properties using `AddOwner` or custom metadata
outside these options.

### Wire a template and raise a routed event

This minimal control closes through a template button or a bound property.
Supply an implicit style and control template in your theme dictionary.

~~~csharp
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TypedXaml.Wpf;

[TemplatedControl]
[RoutedEvent("Dismissed")]
public partial class Notice : Control
{
    [DependencyProperty(Default = true, TwoWay = true)]
    public partial bool IsOpen { get; set; }

    [Part, PartEvent(nameof(ButtonBase.Click), nameof(Close))]
    private partial ButtonBase? Dismiss { get; }

    private void Close(object sender, System.Windows.RoutedEventArgs args) =>
        SetCurrentValue(IsOpenProperty, false);

    partial void OnIsOpenChanged(bool value)
    {
        if (!value) RaiseDismissed();
    }
}
~~~

- `[TemplatedControl]` sets the default style key. Move additional static setup to
  `static partial void OnStyleInitialized()`.
- `[Part]` looks up `PART_Dismiss` for the property above. Override the name with
  `[Part("PART_Close")]`. A missing or incompatible element leaves the getter null.
- Repeat `[PartEvent]` for each subscription. The generator detaches old handlers
  on template replacement or reapplication. Use `partial void OnPartsDetaching()`
  for extra cleanup while old parts are available and `partial void OnPartsApplied()`
  after wiring the new parts.
- `[RoutedEvent("Dismissed")]` generates a public `DismissedEvent` field, a
  `Dismissed` event of type `RoutedEventHandler` and a private `RaiseDismissed()`.
  It bubbles by default. Set `Strategy = System.Windows.RoutingStrategy.Tunnel`
  or `Direct` for another route. A parent can subscribe using
  `AddHandler(Notice.DismissedEvent, new RoutedEventHandler(OnDismissed))`.

### Shorter template contracts in 2.8

The original named options and `[PartEvent]` still work. With the 2.8 tools,
the same notice can declare its default, drive a state group and use a
parameterless click handler.

~~~csharp
[DependencyProperty(true, TwoWay = true), VisualState("Open", "Closed", Duration = 150)]
public partial bool IsOpen { get; set; }

[Part(Required = true)]
private partial ButtonBase? Dismiss { get; }

[OnClick(nameof(Dismiss))]
private void Close() => SetCurrentValue(IsOpenProperty, false);
~~~

- Put the constant default first or use `Default =`. For a computed default
  use `DefaultMember`. Specify only one source.
- `[OnClick]` accepts a private instance method returning `void`, with no
  arguments or with `(object sender, RoutedEventArgs args)`. `[OnTextChanged]`
  and `[OnKeyDown]` accept the matching event arguments or no arguments.
  The generator removes subscriptions when WPF replaces the template.
- `[VisualState]` maps a Boolean dependency property to the true and false
  states of an ordinary WPF `VisualStateGroup`. Define the group on the
  template root. Initial application uses no transition. Later changes request
  transitions. An optional `Duration` in milliseconds adds a WPF transition in
  each direction between that pair on a prepared template. An explicit
  transitions collection takes precedence. Keep storyboards in the template.
  [TX0240](Diagnostics.md#tx0240) checks the names in known state groups.
  See [the multi-select template](../src/TypedXaml.Wpf.Controls/MultiSelectComboBox.xaml).
- Parts are optional unless marked required. Required means a compile-time
  check when a template is available. Keep the getter nullable because WPF
  can still supply another template at runtime. See [TX0238](Diagnostics.md#tx0238).
- In the 2.8 Visual Studio extension, type `PART_` or press `Ctrl+Space`
  in `Name` or `x:Name` to list unused compatible parts. Hover to see the
  expected type. `Ctrl+.` can correct a mistyped part name when there is a
  single safe match. A referenced name requires a manual rename.
  On the template opening tag, preview **Add required template part** to insert
  one missing part in a supported panel. Check the new child's placement.

### Listen to a template input

~~~csharp
[Part] private partial TextBox? Input { get; }

[OnTextChanged(nameof(Input))]
private void Refresh() => UpdateSuggestions(Input?.Text ?? "");

[OnKeyDown(nameof(Input), System.Windows.Input.Key.Enter)]
private void Submit(object sender, System.Windows.Input.KeyEventArgs args)
{
    if (TrySubmit()) args.Handled = true;
}
~~~

Here `UpdateSuggestions` and `TrySubmit` belong to the control.
`OnKeyDown` compares the bubbling event's `Key`. It does not filter modifiers
or consume the event. Keep `[PartEvent]` for preview events, other event
types or a handler that needs to inspect multiple keys.

## Register a view by model type

Put `[TypedView]` on a concrete WPF view with a public parameterless
constructor. Keep the view's usual code-behind and XAML. WPF needs a
specific model type for the template key and an embeddable view. Using
`typeof(object)` or a view derived from `Window` produces `TX2502`.
For dialogs, annotate the `UserControl` that supplies the window content.

~~~csharp
using System.Windows.Controls;
using TypedXaml.Wpf;

namespace Demo;

[TypedView(typeof(CustomerViewModel))]
public partial class CustomerView : UserControl
{
    public CustomerView() => InitializeComponent();
}
~~~

A content presenter can now select the view through WPF's implicit data
template lookup. Set the content to a `CustomerViewModel` instance.

~~~xml
<ContentControl Content="{tx:Bind CurrentCustomer}" />
~~~

- The generator registers the project's views before the usual startup
  event in an executable with one direct, partial `Application` subclass
  and no existing `OnStartup` method.
- Existing implicit templates in the target dictionary and its merged
  dictionaries take precedence. Repeating registration is safe.
- To choose the registration order, set
  `<TypedXamlAutoRegisterViews>false</TypedXamlAutoRegisterViews>`
  in a project property group. For custom startup code, call
  `TypedXaml.Wpf.TypedViews.Register(Resources)` before presenting content.
- Registration is local to the assembly. A view library can expose its own
  public helper that calls `TypedViews.Register` with the application's
  resource dictionary. When two assemblies map the same model, the first
  registration wins. No assembly scanning is required.

## Diagnostics

| Code | How to fix it |
| --- | --- |
| TX2500 | Use a public partial property on a partial `DependencyObject` subclass. Check the setter, default and callback signatures. |
| TX2501 | Use a public static partial `GetName(DependencyObject target)` method with a value return type. |
| TX2502 | Choose a closed model type other than `object` and an embeddable view such as a `UserControl` with a public parameterless constructor. |
| TX2503 | Map each model to one view per assembly. Use explicit data templates for other presentations. |
| TX2504 | Remove the duplicate registration field or setter, or keep the manual implementation and remove the attribute. |
| TX2505 | Use a partial WPF control with nullable private part getters. Check part names, event signatures and conflicts with generated template methods. |
| TX2506 | Choose a unique routed event name and a valid routing strategy. Leave the event, field and raise method to the generator. |
| TX2507 | Check reactive member signatures, dependencies and validation ownership. Only one class in a hierarchy can generate validation. |
| [TX2508](Diagnostics.md#tx2508) | Check where you put `[DependsOn]` or assign the component's content data context explicitly. |
| [TX2509](Diagnostics.md#tx2509) | Use observable state or declare the dependency that changes with the value. |
