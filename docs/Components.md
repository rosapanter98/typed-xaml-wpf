# WPF components in 2.0

Use the same `TypedXaml.Wpf` package as the views in your project. Import
`TypedXaml.Wpf` in C#. The generator runs during compilation, including
WPF's temporary assembly build. It adds no runtime DLL. A project without
component attributes gets no component declarations.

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

Keep the owner a top-level, non-generic partial class. The generated
registration uses WPF's default metadata. Keep manual registration for
custom defaults, validation, coercion, change callbacks or read-only
properties. Keep the component generator enabled during Native preparation
when XAML depends on generated members. In particular,
`TypedXamlSkipGenerators=*` skips this generator during preparation.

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
| TX2500 | Declare a public partial instance property with a getter and setter on a partial `DependencyObject` subclass. |
| TX2501 | Use a public static partial `GetName(DependencyObject target)` method with a value return type. |
| TX2502 | Choose a closed model type other than `object` and an embeddable view such as a `UserControl` with a public parameterless constructor. |
| TX2503 | Map each model to one view per assembly. Use explicit data templates for other presentations. |
| TX2504 | Remove the duplicate registration field or setter, or keep the manual implementation and remove the attribute. |
