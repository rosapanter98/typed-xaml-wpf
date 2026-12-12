# Build and test Typed XAML for WPF

## Tested compatibility

TypedXaml.Wpf uses the .NET 8 SDK analyzer baseline. To add it to a
Windows WPF application, follow the [NuGet quickstart](../README.md#quickstart).
The .NET 11 SDK is required to run the Equipment Checkout sample.

Use the [SDK and MSBuild results](#development-build-compatibility-and-settings)
to see which consumer toolsets and target frameworks were exercised. The
[editor and Hot Reload results](#editor-and-hot-reload-coverage) cover XAML
completion, diagnostics, the Designer, and edits to a running view.

Projects pinned to 0.1.0 need the .NET 10.0.4xx or .NET 11 SDK to load its
analyzer, even when the app targets an older framework. The
[0.1.0 guide](https://github.com/rosapanter98/typed-xaml-wpf/blob/v0.1.0/docs/NativeDevelopment.md)
records the original target matrix.

<a id="try-the-02-development-build"></a>

## Try a locally built package

Use a local package feed when testing a change to the compiler.

### Start with one typed view

Set `$feed` to the absolute folder that contains the local TypedXaml.Wpf package and
`$version` to its package version. In a directory using the .NET 8 SDK or
later, create a WPF app and install Typed XAML.

~~~powershell
dotnet new wpf -n NameDemo
Set-Location NameDemo
dotnet add package TypedXaml.Wpf --version $version --source $feed
~~~

Replace `MainWindow.xaml` with:

~~~xml
<Window x:Class="NameDemo.MainWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:local="clr-namespace:NameDemo"
        xmlns:tx="urn:typed-xaml"
        tx:Scope.DataType="local:NameEditor"
        Title="Name demo" Width="320" Height="160">
    <StackPanel Margin="16" tx:StackPanel.Spacing="8">
        <TextBox Text="{tx:Bind Name, UpdateSourceTrigger=PropertyChanged}" />
        <TextBlock Text="{tx:Expression Code='Name.Length is > 0 ? &quot;Ready&quot; : &quot;Enter a name&quot;'}" />
    </StackPanel>
</Window>
~~~

Replace `MainWindow.xaml.cs` with:

~~~csharp
using System.ComponentModel;
using System.Windows;

namespace NameDemo;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new NameEditor();
    }
}

public sealed class NameEditor : INotifyPropertyChanged
{
    private string name = "";

    public string Name
    {
        get => name;
        set
        {
            if (name == value) return;
            name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
~~~

Run `dotnet run --no-restore`. As you type, WPF writes back to `Name`
using the default `TextBox.Text` binding mode, and the expression updates
the label. Changing `tx:Bind Name` to `tx:Bind Naem` reports `TX0215` at
the misspelled member. The [checkout sample](../samples/EquipmentCheckout)
shows the same pattern with CommunityToolkit.Mvvm.

Native also accepts `{= ...}` at build time. The stock Visual Studio XAML editor
accepts the quoted `tx:Expression` spelling used above.

### Upgrade from 0.1

When upgrading a 0.1 project, rename its `WpfXsg*` settings to `TypedXaml*`,
including `WpfXsgCompile` on `Page` and `ApplicationDefinition` items. Use
`TYPED_XAML_ENABLED` for conditional code. The old project or item setting
names report [TX0302](Diagnostics.md#tx0302).
Use `TypedXamlEnabled` and `TypedXamlBackend` for the generator switch.
For project-wide namespace aliases, set `TypedXamlGlobalXmlnsPrefixes` to
entries such as `local=clr-namespace:MyApp`. Separate multiple entries with
semicolons. Native auto-discovery also checks for active use of a project alias
that maps to Typed XAML, such as a scope attribute or a direct binding markup
extension in an unprefixed or presentation-qualified property. Local XML
namespace declarations take precedence. Use `TypedXamlCompile="true"` to opt in
when the only use is inside a custom attached property or an
`mc:ProcessContent` wrapper. Add an XAML namespace declaration when the stock
XAML editor needs to resolve the alias on its own.

Change `xmlns` declarations and assembly `XmlnsPrefix` mappings from
`urn:wxsg` to `urn:typed-xaml`. You can keep the prefix already used in the view.
[TX0229](Diagnostics.md#tx0229) identifies old declarations in compiled views.
In 0.1, omitting `Mode` meant `OneWay`. In 0.2, supported Native targets use
WPF's binding defaults. Add `Mode=OneWay` where you want to retain the previous
direction, especially on editable controls.

~~~xml
<TextBox xmlns:tx="urn:typed-xaml" Text="{tx:Bind Name, Mode=OneWay}" />
~~~

Most diagnostic IDs keep their numeric suffixes under the `TX` prefix. See
the [diagnostic reference](Diagnostics.md).

The package-only smoke test reuses a verified archive and runs against one
pinned SDK at a time. It checks compiled and stock views, live updates,
a resource dictionary, removal of the last discovery signal, and explicit opt-out.

<a name="development-build-compatibility-and-settings"></a>

### Compatibility and build settings

The same `0.2.0-alpha.82` archive passed the package-only Native smoke with
x64 .NET SDKs 8.0.100, 9.0.321, 10.0.405, 11.0.100, and 11.0.101. The
`net8.0-windows` consumer shipped zero additional runtime DLLs in each case.
The 8.0.100 run also built and launched the single-file WPF executable.
With alpha.74, a separate
`net9.0-windows` fixture ran stock and typed template-setter cases on .NET 9.0.23
with zero added runtime DLLs.

Standalone desktop MSBuild 17.8.43 with SDK 8.0.100 and Roslyn 4.8 built
the alpha.76 Native lifetime fixture and SourceGen signing fixture for
`net8.0-windows`. The Native view, recycling, and async probes passed. The
SourceGen app loaded its rewritten dictionary in all three signing modes.
The alpha.74 SDK-style `net48` SourceGen fixture also ran with the desktop
17.8 toolset and with SDK 10.0.405. The
[editor and Hot Reload matrix](#editor-and-hot-reload-coverage) records
interactive IDE coverage.
Native mapping of diagnostics from generated WPF C# to authored XAML runs with
.NET MSBuild. The desktop MSBuild host skips that optional mapping. The separate
Native compiler uses a .NET 8 or later runtime.

The package ships a single managed, architecture-neutral compiler payload.
The package gate checks every compiler DLL and records the compressed archive size.
Windows CI and the release workflow pass the same verified archive to a
Windows ARM64 package-only job. The job verifies the archive hash, uses an
ARM64 .NET 8.0.100 host for Native preparation, and runs a detached ARM64
WPF app with zero additional runtime DLLs.
[GitHub-hosted Windows ARM64 runners](https://docs.github.com/en/actions/reference/runners/github-hosted-runners)

Both Native compiler timeouts are positive whole seconds. Set
`TypedXamlNativeTimeoutSeconds` to change the preparation timeout from 300 seconds.
Preparation that times out fails the build with TX0306 and preserves the last
published output. Set `TypedXamlNativeMappingTimeoutSeconds` to change the optional
generated C# mapping timeout from 30 seconds. Mapping failures report TX0311
as a warning and use stock WPF diagnostic locations for the affected files.

For SourceGen projects that rewrite deferred BAML, a file-backed RSA strong-name
key lets Typed XAML sign the rewritten assembly. Delay and public signing keep
their original signature reservation and CLR flag. Unsupported signing settings
report TX0312. Native uses WPF's own BAML and signing pipeline.

Installing TypedXaml.Wpf 0.2.0 in a C# WPF project enables the Native
backend. It prepares class-backed pages and applications or genuine WPF
resource dictionaries when saved XAML declares the Typed XAML namespace
or uses `x:DataType`. Existing stock WPF markup stays in the normal WPF build.

```xml
xmlns:tx="urn:typed-xaml"
```

Set `TypedXamlCompile="true"` or `TypedXamlCompile="false"` on a `Page`
or `ApplicationDefinition` item to override discovery. `TypedXamlBackend`
accepts `SourceGen` for an explicit SourceGen project. `TypedXamlEnabled`
controls whether Typed XAML runs in the project.

## Editor and Hot Reload coverage

TypedXaml.Wpf 0.2.0 supplies the `urn:typed-xaml` markup-extension schema
for direct C# WPF consumers in non-compiling design-time builds. The package
selects the schema for the project's target framework, including
`net8.0-windows` and .NET Framework 4.8. Its XML documentation accompanies the
assembly. Normal builds and publishes use the existing compiler-generated
factories and carry no design-time assembly.

In a stock WPF schema preview, `tx:Bind`, `tx:Expression`, `tx:Visible`, `tx:Not`,
`tx:Resource`, `tx:Error`, and `tx:Async` return placeholder values. The schema
exposes the markup types, constructors, and named arguments, including `Debounce`. `tx:Self` and `tx:TemplatedParent` use
stock WPF binding behavior in the preview. Typed children in `MultiBinding`
and `PriorityBinding` use inert WPF bindings. When a style setter's property
is still being resolved, an inert binding lets WPF use the property's
default without reading the ViewModel. For ancestor visibility, the
schema accepts `AncestorType` and `DataType` on `tx:Visible`. Use WPF
design-time attributes such as `d:Text` for preview values. Native accepts both `tx:RowType` and
`tx:Grid.RowType` on a DataGrid. The latter uses WPF's attached-member syntax
and can be resolved by the stock schema. The ownerless `tx:RowType` and
`x:DataType` need editor-specific support.

For a Native view that uses the stock WPF schema, declare its source type
with the same `tx` namespace used by `tx:Bind`.

~~~xml
xmlns:tx="urn:typed-xaml"
tx:Scope.DataType="vm:CheckoutViewModel"
~~~

Typed XAML reads the hint and removes it before WPF compiles the view.
WPF can resolve the attached property in the editor. Set the runtime
`DataContext` and any `d:DataContext` preview data as usual.

With automatic page selection and the optional Visual Studio extension, you can
add the first typed binding to a stock page and see path errors before saving.
On Visual Studio 2026 18.12 with development package `0.2.1-alpha.135`, the
editor underlined `Nmae` in `{tx:Bind Nmae}` before the file was saved. One
undo restored the stock binding and cleared the error.

The development extension also recognizes a linked WPF page when another
analyzer includes the same file as an `AdditionalFile`. On Visual Studio
18.12, the editor could repair the unsaved typo or convert a stock binding
on that page. Each action could be undone in one step.

To let eligible typed bindings display an existing design model, set
`tx:Scope.PreviewBindings="True"` on the root of a Native view. Use a design
model whose getters are safe to evaluate in the Designer.

~~~xml
tx:Scope.PreviewBindings="True"
d:DataContext="{d:DesignInstance Type=vm:CheckoutPreview, IsDesignTimeCreatable=True}"
~~~

The Designer reads simple ambient paths such as `{tx:Bind Customer.Name}`
through a one-way WPF binding on string dependency properties. This preview
uses the existing context and works with `Mode=Default` or `Mode=OneWay`.
Use `d:Text` or other WPF design attributes for explicit overrides and
for previews involving converters or expressions.

The ignorable annotation remains available for existing views.

~~~xml
xmlns:scope="urn:typed-xaml:scope"
xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
mc:Ignorable="scope"
scope:DataType="vm:CheckoutViewModel"
~~~

Add `scope` to the existing `mc:Ignorable` list if the view already uses one.
Use one type declaration per object. WPF skips the annotation and Native
uses it to check binding paths. The development build also uses this
annotation to discover the view. With NuGet 0.2.0, include
`xmlns:tx="urn:typed-xaml"` or explicitly select the page in the project.

With the Visual Studio extension installed, place the caret in a partially
typed path in a Native view and press Ctrl+. For example, `{tx:Bind Equip}`
offers **Complete binding property with 'EquipmentName'** when the compiler
can prove a single matching property. The Quick Action uses the existing type
scope, so it needs no separate `d:DataContext`. Use WPF design data to display
sample values in the Designer.

| Scenario | Current evidence |
| --- | --- |
| Editor schema resolution | Package consumers passed the stock WPF reader and reference isolation checks with SDKs 8.0.100, 9.0.321, 10.0.405, and 11.0.101. Desktop MSBuild 18.12 resolved the correct schema through the Visual Studio design-time collection targets for .NET 8 Native and .NET Framework 4.8 SourceGen. |
| Visual Studio XAML completion | Visual Studio 2026 18.12 with `0.2.1-alpha.144` and SDK `8.0.428` offered `tx:Bind`, `tx:Expression`, `tx:Visible`, `Debounce`, and `AncestorType` through List Members. Stock `Binding` and `Mode` also appeared. With the matching Quick Actions extension, pressing Tab inside a quoted binding path completed `Sto` to `StockName` and preserved the surrounding XAML. |
| Authored scope in the Visual Studio XAML editor | Visual Studio 2026 18.12 accepted `tx:Scope.DataType` with `d:DataContext`, `d:Text`, and owner-qualified spacing in 0.2.0-alpha.58. The optional VSIX reported an unsaved typed-binding typo and cleared it after repair. A separate `x:DataType` control still produced stock `XDG0032`. |
| Validation and async previews | The `0.2.0-alpha.55` package passed stock WPF reader checks for `tx:Error`, `HasError`, `tx:Async` result and status, and `Debounce`. Standalone desktop MSBuild 17.8.43 with SDK 8.0.100 and Roslyn 4.8 passed both .NET 8 Native and .NET Framework 4.8 SourceGen. Both builds verified zero added app runtime DLLs. |
| Binding collections and style setters | The `0.2.0-alpha.31` schema passed stock WPF reader checks on .NET 8 and desktop .NET Framework. The checks covered typed children of `MultiBinding` and `PriorityBinding`, an opacity setter, and a custom numeric property named `Value`. |
| Relative-source and ancestor schema | The `0.2.0-alpha.24` package passed stock WPF reader checks with SDK 8.0.428 and .NET Framework 4.8. The .NET 8 consumer also checked the compiled ancestor binding and confirmed that the design-time assembly stayed out of normal app outputs. |
| Native design-time selection | The package smoke exercises MSBuild design-time targets with stock and selected pages. The Native analyzer test rechecks unchanged XAML after a C# member rename and reports `TX0215` at the original attribute. |
| Visual Studio 2026 XAML diagnostic publication | In 18.12, the optional VSIX displayed Native errors and warnings from package 0.2.0-alpha.56 in the XAML editor and Error List. Repairing an unsaved XAML typo or closing the view cleared the entry. With development package `0.2.1-alpha.134`, renaming a ViewModel property in an unsaved C# buffer placed `TX0215` on its unchanged XAML binding. One C# undo cleared the underline and Error List entry without a rebuild. The alpha.82 live check verified the diagnostic help URLs for `TX0210` and `TX0215` on the matching Error List rows. |
| Native binding diagnostic locations | In 0.2.0-alpha.60, Visual Studio 2026 underlined the missing member in an unsaved typed binding and the Error List pointed to its start. The probe covered a typo with a suggested repair, a missing member with no suggestion, and a C# rename with unchanged XAML. The .NET 8.0.100 compiler replay also checked the member column. |
| Ordinary WPF binding warnings | Visual Studio 2026 18.12 with `0.2.0-alpha.82` underlined exactly the missing member of an unsaved stock `Binding` with `TypedXamlValidateBindings` enabled. The Error List highlighted the same line and column, and fresh analysis after repair cleared the warning without saving the XAML file. |
| Live diagnostics across frameworks | Visual Studio 2026 loaded both `net8.0-windows` and `net10.0-windows` contexts for the same view. An unsaved C# rename in the .NET 10 branch produced one diagnostic with that target label. A typo shared by both targets produced one unlabelled diagnostic. Each repair cleared the Error List entry and editor underline. |
| Ordinary binding Quick Actions | Visual Studio 2026 18.12 with SDK 8.0.428 and package 0.4.0-rc.1 repaired a stock `{Binding}` path through the live Quick Actions provider. The edit kept `Mode` and `StringFormat`, and one undo restored the typo. |
| Command parameter diagnostics in the Visual Studio XAML editor | With `0.2.1-alpha.113` and SDK 8.0.100, Visual Studio 2026 18.12 flagged two unsaved arguments to a command expecting `Visibility`. It underlined `HorizontalAlignment.Right` in `x:Static` and only `Button` in `{x:Type TypeName=Button}`. In each case, replacing the argument with `{x:Static Visibility.Visible}` cleared the `TX0225` Error List entry and underline. |
| Resource key diagnostics in the Visual Studio XAML editor | In Visual Studio 2026 18.12, the development extension underlined `Accent` in an unsaved `{tx:Resource Key='Accent'}` when a `Color` was used for `Border.Background`. The Error List pointed to the key. Changing it to the brush key cleared the underline and the Error List entry before saving. |
| Project resources in design-time diagnostics | The alpha.74 package gate replays the captured SDK C# compiler arguments. Changing only a linked dictionary produced an authored `TX0227` diagnostic on an incompatible `Template` setter. Restoring the dictionary cleared the diagnostic. The same gate checks missing keys, value types, and renamed MVVM Toolkit properties. |
| Referenced theme resources in live diagnostics | When the design-time build resolves a built WPF project reference, the editor uses its compiled dictionary catalog. Rebuild the reference to pick up its XAML edits. The multi-project gate replays the actual SDK compiler arguments and checks known, missing, and incompatible theme keys at their authored XAML locations. |
| Visual Studio 2026 XAML Designer 18.12 | With `0.2.1-alpha.127` and SDK `8.0.428`, the Designer loaded all four views. Stock and typed views showed the expected text and model in the design host. The view without design data had a null model, and the legacy view produced the two expected diagnostics. All four off-screen captures were fully transparent, including the stock control, so this run verified the loaded views only. Earlier alpha.82 and alpha.86 runs with SDK 8.0.100 also verified the rendered previews. |
| Visual Studio 2026 Quick Actions | The extension built with `0.2.0-alpha.82` offered typo repairs in the root view, an inferred GridView display binding, and an inferred GridView cell template. Each action cleared its `TX0215` row and underline. One undo restored the unsaved typo. The migration action converted an ordinary `Binding` to `tx:Bind` with `Mode=OneWay`, and one undo restored the original binding. The fixture stayed unchanged on disk. Earlier alpha.59 testing also qualified adding `tx:Scope.DataType` alongside authored design data. With `0.2.1-alpha.100` and SDK `8.0.428`, the private live editor converted two editable `TextBox.Text` bindings. It kept the default mode implicit and preserved explicit `TwoWay` with `UpdateSourceTrigger=PropertyChanged`. One undo restored each original binding and the file on disk stayed unchanged. |
| Expression spelling in Visual Studio 2026 | With alpha.82 and SDK 8.0.428, both `{= ...}` and the fully quoted `tx:Expression` example built. In the stock editor, each shorthand use raised parser diagnostics. The named examples had zero editor tags and Error List rows. On VS 18.12 with SDK 10.0.405 and 0.3.1-rc.2, the [quickstart](#start-with-one-typed-view) spelling with XML quote entities cleared its diagnostic and all editor tags after an unsaved repair. The older backslash spelling could leave a stock editor tag, including on an equivalent local WPF markup extension. |
| Visual Studio 2022 17.8 editor and Designer | With SDK 8.0.100 and package 0.2.0-alpha.86, live diagnostics passed. The Designer loaded the stock view, the typed view with design data, and the view without design data. A separate run of the legacy view reported the two expected diagnostics. An exploratory run offered stock `Binding` and `Mode` after a comma, typed `Debounce`, and `tx:Expression`. It also offered `tx:Bind` and `tx:Visible` with the full token present. The full completion suite remains unverified because several partial inputs returned no candidates. The stock preview failed its pixel check. |
| JetBrains XAML inspections | [InspectCode 2026.3.1](https://www.jetbrains.com/help/rider/InspectCode.html) inspected four stock and Typed XAML fixture pages from package 0.3.1-rc.3 with .NET SDK 10.0.405 in a headless Windows Sandbox. The four pages, including the XML-quoted expression, had zero XAML errors or warnings. The negative control reported the unknown stock markup extension. |
| Rider XAML editor and WPF preview | Interactive qualification is pending. The stock and typed views are available in the [Rider fixture](#check-the-xaml-editor-in-rider). |
| Debug BAML source locations | The `0.2.0-alpha.55` package reports the authored file URI and line in stock and selected views on SDK 8.0.100. The smoke includes generated StackPanel margins and an inferred DataGrid sort path. It reads WPF source information from the loaded controls. |
| XAML Hot Reload for layout | In Visual Studio 2026 18.12 with a .NET 8 app and package 0.2.0-alpha.54, unsaved text and margin edits applied in stock and selected views. The same process stayed attached and the typed binding kept its compiled accessor. |
| XAML Hot Reload inside a spaced StackPanel | With the 0.2.0-alpha.55 package, an unsaved child text edit applied under `tx:StackPanel.Spacing`. The child kept its compiled margin and authored source location. Visual Studio reported invalid XAML during the same edit with `tx:Spacing`. Rebuild to change the spacing value. |
| XAML Hot Reload for bindings and expressions | In the 0.2.0-alpha.54 Visual Studio session, an unsaved change to a stock `Binding` path updated the live view. The compiled view kept its previous values after saving a `tx:Bind` path edit and a `tx:Expression` branch text edit. Both edits applied after a rebuild with Visual Studio 18.12 MSBuild and SDK 8.0.428 and a restart using a 0.2.1 development package. |
| XAML Hot Reload inside local and merged ControlTemplates | Visual Studio 2026 18.12 applied unsaved ordinary DataTrigger setter edits in stock and 0.2.0-alpha.57 Native views, including a Native view in an owned Window. Both trigger branches preserved their expected behavior. |
| XAML Hot Reload under compiled ControlTemplate triggers | Setter edits under a DataTrigger with a compiled condition required a rebuild for 0.2.0-alpha.57. The rebuilt local and merged templates applied the edits and preserved the same typed condition and path. |
| C# Hot Reload through `dotnet watch` | The [detached WPF probe](../eng/Test-NativeCSharpHotReload.ps1) passed on SDKs 8.0.100 and 8.0.428. The alpha.82 archive passed on 8.0.100 with the same process and app DLL throughout the edit. The probe adds a getter to the ViewModel, raises `PropertyChanged` for the existing bound property, and verifies that stock and compiled bindings and a typed expression all update in the same running view. |
| C# Hot Reload through Visual Studio | Visual Studio 2026 18.12 applied an unsaved ViewModel edit with the Hot Reload command in the same .NET 8 app. The edit added a getter and updated a value used by an expression. After existing property-change notifications, stock and compiled bindings and the typed expression all updated in the running views. |

On VS 2026 18.12 with SDK 8.0.100 and `0.2.1-alpha.113`, the Designer loaded
all four views with their expected text and models. In a disconnected Windows
session, all four captures were fully transparent, including stock WPF. The
typed view without design data also reported a missing `System.Object` on its
first run. Two isolated retries had no scoped errors.

The Visual Studio template probe checked authored source URIs and lines at
startup. WPF reported a generic pack URI for the replacement template visuals
created by Hot Reload.

The local `0.3.0-rc.1` archive passed live diagnostics, List Members, typed
property completion with Tab, and all four Designer cases in Visual Studio
2026 18.12.12412.261 with SDK 8.0.428. Stock and typed previews loaded with
their expected design data. The Designer also captured the view without a
design model and reported the expected diagnostics for the legacy markup.
The same archive passed the SourceGen validation runtime probe on .NET
Framework 4.8 with desktop MSBuild 17.8.43 and SDK 8.0.100.

The `0.3.0-rc.3` archive used the same desktop MSBuild and SDK for the
SourceGen signing checks. The fully signed WPF app loaded its deferred
dictionary before and after an interrupted rewrite. No tooling assembly
entered the app output. In Visual Studio 2026 18.12, the RC3 editor probe
also reported `TX0227` at the resource key inside an unsaved style trigger.
Correcting the key cleared both the underline and Error List entry.
The archive also passed Native automatic discovery and single-file publish
on x64 with SDK 8.0.100. The bundled WPF app ran its binding and resource
checks, and the ordinary build contained zero added runtime DLLs.

The `0.3.0-rc.10` archive passed the signed Native quickstart on standalone
desktop MSBuild 17.8.43 with SDK 8.0.100 and Roslyn 4.8. The MVVM Toolkit
fixture used the source generator in Native preparation and both WPF C#
passes. The running view wrote back to a generated property, updated a typed
expression, and executed a generated command. Both builds shipped zero
Typed XAML runtime DLLs.

The `0.3.0-validation-isolation.1` archive passed the packaged async and
validation lifetime tests on the same standalone toolset, including shared
bindings and dispatcher shutdown. The app output contained only its own DLL.
The same archive using SourceGen on SDK 8.0.100 and Roslyn 4.8 read one
changed validation item in a detached 50-control shared-binding test,
matching the stock WPF control.

The `0.3.0-rc.9` package and matching extension passed live diagnostics,
stock and typed List Members, and typed property completion with Tab in
Visual Studio 2026 18.12.12412.261 with SDK 8.0.428. In the unsaved binding
objects, the underline covered the full invalid replacement value, and
restoring the buffer cleared both Error List entries. An early stock Designer
run timed out after reporting `CLIPBRD_E_CANT_OPEN`. A later private run with
those same artifacts passed all four Designer previews and verified the
expected Quick Action edits and one-step undo.

The matching `0.3.0-rc.10` package and extension passed diagnostics, both
completion checks, and all four hash-verified Designer previews on the
same Visual Studio 2026 and SDK versions.

## Skip peer generators in Native preparation

Native runs the project's source generators before checking typed XAML so
bindings can refer to generated properties. In the development build, a peer
generator can also read the constants from a dictionary with `tx:ResourceKeys.Class`.
If that dictionary uses a prefix supplied by a peer, Native resolves the prefix
and reruns the generators with the resulting key declarations. If a generator
makes its namespace conditional on the very key it enables, declare the
namespace explicitly on the dictionary.

If some generator output is
irrelevant to your XAML and to the generators that produce its types, list
the corresponding assembly filenames to skip during Native preparation.

```xml
<PropertyGroup>
  <TypedXamlNativeSkipPeerAssemblies>GeneratorA.dll,GeneratorB.dll</TypedXamlNativeSkipPeerAssemblies>
</PropertyGroup>
```

The names include the extension and match case-insensitively. The normal C#
compiler still receives those generators.

Use `<TypedXamlNativeSkipPeerAssemblies>*</TypedXamlNativeSkipPeerAssemblies>`
in a development build to skip all peer generators during Native preparation.
Use this when typed XAML does not depend on generated members, types,
namespace mappings, or configuration from this project's generators. For
example, an ordinary `{Binding RemoveCommand}` can still use a generated
command at runtime. A `{tx:Bind RemoveCommand}` needs the declaration while
Native checks the markup.

When upgrading a local WXSG build that used `WpfXsgNativeSkipPeerAssemblies`,
rename the property and change semicolon separators to commas.

## Build a local package

On Windows, use the .NET 10.0.4xx SDK and PowerShell.

```powershell
git clone --recurse-submodules https://github.com/rosapanter98/typed-xaml-wpf.git
Set-Location typed-xaml-wpf
dotnet pack src/XamlToCSharpGenerator.Generator.WPF/XamlToCSharpGenerator.Generator.WPF.csproj -c Release -o artifacts/local-packages
```

To install your local build, add the full path to `artifacts/local-packages`
as a package source in NuGet.Config or in Visual Studio.

## Enable a WPF view

The [quickstart](../README.md#quickstart) puts the package install, Native
settings, and runnable example in one place. To use it in an existing
C# WPF project, apply the same settings and replace `MainWindow.xaml` in
the `Page Update` item with the relative path of the view to opt in.

## Run regression tests

From the repository root, run the package and WPF smoke tests:

```powershell
$run = Join-Path ([IO.Path]::GetTempPath()) ('wxsg-native-' + [guid]::NewGuid())
& .\eng\Test-Native.ps1 -OutputRoot $run
```

The script builds a local package, runs the Native tests, and builds and
exercises a WPF consumer that references only the package. It writes the
feed, test results, and logs under the run directory.

Windows CI and NuGet verification publish framework-dependent Windows x64
single-file consumers with the .NET 10 SDK and the minimum .NET 8 SDK. The
Windows ARM64 job also requires a native ARM64 single-file launch on .NET
SDK 8.0.100. The .NET 8 gate runs its one-file application from a separate
directory and exercises typed bindings, inferred rows, and embedded WPF
resources.

The [auto-discovery smoke](../eng/Test-NativeAutoDiscovery.ps1) accepts
`-IncludeSingleFile` with an installed SDK. It selects the runtime identifier
from the active `dotnet` executable and checks the published executable and
running process against that architecture. The resulting `result.json`
records the package SHA-256, SDK version, and the single-file runtime
identifier when that check runs.

To see the files the compiler produced for your views, build with
`-p:TypedXamlEmitGeneratedFiles=true`. The Native build prints the path of each
authored page beside its prepared XAML and lists the generated C# files.

For changes to the compiler or test harness, see the
[generated file protocol](NativePublication.md) and
[sample regression conventions](regression-infra.md).

## Verify diagnostics in the live Visual Studio editor

Use the output directories from `Test-Native.ps1` and
`Test-VisualStudioQuickFix.ps1` for the same package version. Select an installed
IDE with the .NET desktop workload and use a fresh absolute output directory.

~~~powershell
& ./eng/Test-VisualStudioLive.ps1 -PackageVerificationRoot $packageRun `
    -VsixVerificationRoot $vsixRun -VisualStudio 2026 -OutputRoot $liveRun
~~~

Select `-VisualStudio 2022` to test that IDE generation. Pass `-FixtureSdkVersion 10.0.405`
to test the fixture with that exact installed SDK. With no override, the fixture
selects .NET 8. The receipt records the SDK selected by the CLI and by desktop
MSBuild from the chosen Visual Studio installation. The probe restores a .NET 8 WPF
fixture from the verified package, opens it on a separate desktop with a
temporary Visual Studio profile, and introduces an unsaved binding typo. It
checks the Error List entry and the underline on the misspelled member, then
repairs the buffer and checks that both disappear. The receipt records the IDE
version and the hashes of the package, VSIX, and loaded extension assembly.

Add `-IncludeCompletion` to check the XAML completion lists in Visual Studio
2026. The probe invokes List Members on the private fixture and verifies
stock and Typed XAML candidates. It restores the buffer and caret after
each check and records the candidates in the editor log.

Add `-IncludeMemberCompletion` to check that List Members offers a view-model
property inside a quoted `tx:Bind` path and that Tab replaces just the partial
property name. The hosted IDE workflow runs both completion checks.

Add `-IncludeNavigation` to check the extension's Quick Actions in both directions.
The probe shifts two references in the unsaved XAML buffer, opens the C# property
declaration, then selects the expression from the XAML reference list. It checks
both files on disk and restores the XAML buffer.

Add `-IncludeOrdinaryBindingQuickAction` to check the stock binding typo repair.
The probe uses the editor's Quick Actions service, applies the VSIX action,
and verifies that only the misspelled path member changed. It checks diagnostics
after reanalysis and undoes the edit once to restore the original typo.

Add `-IncludeDesigner` to check real WPF views in the Designer in separate
private profiles. The four cases cover stock design data, the typed preview
with a changing design model, the typed preview with a null context, and a
legacy `x:DataType` view with an explicit `d:Text` override. The receipt records
each owned design host, the loaded text and model, and the scoped Error List.
The harness captures the loaded Designer view off-screen. For the text cases
it checks for dark text pixels within the drawing bounds and an opaque,
near-white background outside them. The blank view must be near-white
throughout. The receipt records the PNG hash when the capture passes and
the reason when a preview is unavailable. The qualification requires the
expected design data, diagnostics, and a hash-verified preview for all four
cases. The receipt separates the loaded-view observations from the previews
so a capture failure still leaves usable diagnostics.

To use a GitHub-hosted IDE, manually run **Windows CI** with
**Run the live XAML editor and Designer smoke in Visual Studio 2022** enabled.
The `windows-2022` job uses Visual Studio 2022 17.14 and pins the .NET 8 WPF
fixture to the installed .NET 10.0.1xx SDK. It downloads the verified package
and VSIX and uploads the editor and Designer results and captures. The receipt
records the installed IDE and confirms the exact SDK selected by both the CLI
and desktop MSBuild. To run the same checks on the minimum IDE, select
**Install Visual Studio 2022 17.8 and verify the minimum IDE with SDK 8.0.100**
in the Windows CI dispatch form. That job installs Visual Studio 2022
Professional LTSC 17.8.23 on a disposable Windows runner and tests the
package and VSIX produced by that run. It uploads the setup and test
receipts with the captures. [Fixed Microsoft installers](https://learn.microsoft.com/en-us/visualstudio/releases/2022/release-history#fixed-version-bootstrappers)

To verify the minimum IDE locally, install SDK 8.0.100 and run the live probe
with `-VisualStudio 2022 -RequireVisualStudioFloor -IncludeCompletion -IncludeDesigner`.
The floor switch selects only Visual Studio 17.8 and pins the fixture and
probe tools to SDK 8.0.100. For the stock completion control, it requests
`Mode` after the comma in `{Binding StockName, }`. The typed completion
checks use the same inputs across IDE versions. The receipt records the selected installation
and the version of the executable loaded by the private IDE process.

The retained 17.8 Designer run loaded the stock WPF view and reported its
expected design text. Its capture contained no pixels that matched the white
background or dark glyph checks. The same stock fixture passed the pixel check
on a separate private desktop with .NET 8.0.0, including with software
rendering. Capturing that control at zero opacity reproduced the old failure
counts. A current failure receipt also reports pixel alpha counts and visual
state to help diagnose the live host. A verified 17.8 Designer preview is
still pending. For a pixel check, use a connected Windows desktop and
verify that the stock WPF control renders first. A successful window capture can
still return an entirely black image.

Publishing a stable 1.x version automatically runs live XAML editor and
Designer qualification in Visual Studio 2022 and 2026. For a prerelease or a
run with publishing disabled, select **Verify the package and VSIX in Visual
Studio 2022 and 2026** to run the same checks. Both jobs use the exact package
and VSIX produced by that run. The `windows-2022` job pairs Visual Studio 2022
17.14 with SDK 10.0.1xx. The `windows-2025` job pairs Visual Studio 2026 with
SDK 10.0.4xx. Both jobs keep the fixture target at `net8.0-windows`, verify
the exact SDK selected by the CLI and desktop MSBuild, and upload their editor
and Designer results. When the workflow runs these checks, both jobs must pass
before it can push to NuGet.

## Verify JetBrains XAML inspections

Run [Test-JetBrainsXaml.ps1](../eng/Test-JetBrainsXaml.ps1) on a disposable
Windows runner with SDK 10.0.405 and its .NET 8 targeting packs. The script
builds the existing WPF fixture offline from the exact verified package.
It requires InspectCode to visit all four valid XAML pages and report the
deliberate unknown markup extension in the stock error fixture. It saves
both SARIF reports and a receipt with the package hash and tool version.
The tool can write to the runner's Windows profile during inspection.

~~~powershell
dotnet tool install JetBrains.ReSharper.GlobalTools --version 2026.3.1 --tool-path $tools
./eng/Test-JetBrainsXaml.ps1 -VerificationRoot $verified -OutputRoot $inspectionRun -InspectCodePath (Join-Path $tools 'jb.exe') -SdkVersion 10.0.405
~~~

### Check the XAML editor in Rider

Prepare the same stock and typed views for a Windows machine with Rider. Choose
an installed SDK version and a new output folder. The command builds the
fixture and prints the solution path.

~~~powershell
$solution = ./eng/Test-JetBrainsXaml.ps1 -PrepareOnly -VerificationRoot $verified -OutputRoot $riderRun -SdkVersion 8.0.428
~~~

Open that solution in Rider. If you move it to another machine, copy the
`fixture` and `feed` folders together and install the SDK pinned in
`fixture/global.json`. The solution restores the verified package from its local feed.

- In `Live.xaml`, compare completion after the comma in `{Binding StockName, }` and `{tx:Bind Name, }`. Look for `Mode` in both lists and `Debounce` in the typed list.
- Open `Designer/Stock.xaml` and `Designer/WithData.xaml` in WPF XAML Preview. Compare their display of the design model. Open `Designer/WithoutData.xaml` to check that the typed view also loads with an empty label. [Rider XAML Preview settings](https://www.jetbrains.com/help/rider/Settings_Tools_XAML_Preview.html)

## Verify multi-project resources

Run [Test-NativeSolutionResources.ps1](../eng/Test-NativeSolutionResources.ps1)
using the local package verified by Test-Native. It builds two direct package
consumers, verifies the stock projects stay isolated, and loads the same
transitive theme resource through WPF and Typed XAML. The typed app and feature
library target .NET 10. The stock controls and themes target .NET 8. The
detached runtime checks the loaded assembly targets in Debug and Release.
The feature library
grants the app friend access with `InternalsVisibleTo`. The app compares stock
and compiled bindings through an internal feature model. The two views share
a CLR namespace across separate assemblies and each gets its own generated
binding helper. The fixture treats CS0436 type conflicts as errors.
The editor replay keeps the app assembly
identity and checks authored diagnostics for a missing key and incompatible
resource types. One app-local dictionary uses a public string constant from
the feature library as its key. The runtime checks its `Thickness` value and
the editor replay rejects assigning it to `Border.CornerRadius`. Replaying the
saved compiler inputs separately defers this key to WPF. Only the live MSBuild
request carries the matching runtime assembly evidence.
When an imported file derives `AssemblyName` from `MSBuildProjectName`, let the
assignment run only in the parent project. WPF's temporary project already
receives the evaluated parent name. An unguarded import can overwrite it with the
random temporary project name, which can break stock WPF markup pass 2. Native
reports the different names as TX0306 before compiling the temporary assembly.

~~~xml
<AssemblyName Condition="'$(_TargetAssemblyProjectName)' == ''">Prefix.$(MSBuildProjectName)</AssemblyName>
~~~

~~~powershell
./eng/Test-NativeSolutionResources.ps1 -VerificationRoot $verified -OutputRoot $solutionCheck
~~~

## Verify signing with desktop MSBuild

Run [Test-SourceGenDesktopSigning.ps1](../eng/Test-SourceGenDesktopSigning.ps1)
with the verified package, Visual Studio's desktop MSBuild executable, and the
.NET Framework SDK strong-name tool. The detached WPF fixture forces a deferred
BAML rewrite. It checks that each signing mode preserves assembly identity and
that WPF loads the rewritten dictionary. The strong-name tool verifies the full
signature. The gate also checks the diagnostic for invalid JSON configuration.
The fixture creates and removes its own disposable keys. It targets
`net8.0-windows` by default. The release gate also runs it with
`-TargetFramework net48`. On .NET Framework, the fully signed executable loads
the generated view and deferred BAML before and after an interrupted build.
The delay and public signing runs check BAML rewriting and signature
metadata. The .NET Framework gate requires zero added runtime DLLs.

The `0.2.0-alpha.82` archive passed both targets on standalone desktop
MSBuild 17.8.43 with SDK 8.0.100 and Roslyn 4.8. The selected SDK restores the
package before the desktop toolset compiles the fixture.

~~~powershell
./eng/Test-SourceGenDesktopSigning.ps1 -VerificationRoot $verified -OutputRoot $signingCheck -MSBuildPath $msbuild -StrongNameTool $sn
~~~

Run [Test-NativeDesktopBuild.ps1](../eng/Test-NativeDesktopBuild.ps1)
to build the one-view quickstart with the verified package and desktop MSBuild.
It creates a disposable strong-name key, verifies the signature and embedded
BAML, and runs the view's two-way edit and model update. The check requires zero
added runtime DLLs and zero tooling runtime assets. The release workflow runs
this build with SDK 8.0.100 and Roslyn 4.8. Alpha.82 passed the signed build and
runtime check on desktop MSBuild 17.8.43. Alpha.79 also passed on desktop
MSBuild 18.12.3 with that toolchain.

~~~powershell
./eng/Test-NativeDesktopBuild.ps1 -VerificationRoot $verified -OutputRoot $nativeCheck -MSBuildPath $msbuild -SdkVersion 8.0.100 -StrongNameTool $sn -RoslynToolPath $roslyn
~~~

Add `-IncludeToolkitPeer` to exercise a signed view with CommunityToolkit.Mvvm
8.4.2. The gate checks the generator in the Native preparation and both WPF
C# passes. The detached view writes back to a generated property, updates a
typed expression, and invokes a generated command. The app output contains
the app and its explicit Toolkit runtime dependency.

When the gate overrides the compiler to Roslyn 4.8, it also selects the
Roslyn 4.8 analyzer API so the SDK chooses Toolkit's compatible Roslyn 4.3
asset. Alpha.82 passed this check on desktop MSBuild 17.8.43 and 18.12.3 with
SDK 8.0.100 and Csc 4.8. The release workflow runs the same SDK and compiler floor.

### When a C# edit rebuilds typed XAML

If your views use a model library through a normal `ProjectReference`, the
WPF project sees the library's reference assembly. A method-body edit in
the library can change what the running app does while letting Native reuse
the prepared XAML. Keep a model's source generator in the project that
declares the model so its generated public properties appear in that
reference assembly.

A body edit inside the WPF project can affect its bindings. In a test with
SDK 8.0.100, a generator read a method's string literal to choose the name
of a public property. Changing the literal removed `OldLabel`, and Native
reported `TX0215` on the XAML that still used it. The WPF project's own
reference assembly still described the previous build at that point.

With the same generator in a referenced model project, changing an unrelated
method produced a new model DLL and the running view saw the new value.
Native skipped preparation. Changing the literal that named the generated
property updated the model's reference assembly and produced the same XAML
error.

## Benchmark WPF builds

Run [Measure-WpfBuild.ps1](../eng/Measure-WpfBuild.ps1) against an archive
verified by the Native package tests. Use a fresh scratch folder. The script
records clean builds, single-view XAML edits, no-op builds, and an unrelated C#
method-body edit for stock WPF and Typed XAML. Its default sizes are 10, 100, and 500 views. Restore is outside
the timed interval. The script checks the restored archive against the verified
package hash before measuring. After the timed builds, it verifies that the edited
view contains the new value and that the no-op build reused that publication.
For the C# edit, it checks that each app assembly changed and records whether
Native reused its XAML publication. The output includes raw timings, medians,
and the SDK and package used for the run.

The [README](../README.md#performance-measurements) records the measured build
and runtime results. Both tables use the local `0.2.1-local.aliases` archive
with SHA-256 `567DB81068D70A9FA62D98D339DFBCCC7178FD141A3095712E2E27C27A3DCFCA`.
[Compiler source snapshot](https://github.com/rosapanter98/typed-xaml-wpf/commit/088cb1a)

Run [Measure-WpfBindings.ps1](../eng/Measure-WpfBindings.ps1) with the same
kind of verified package receipt and a fresh output folder. It builds two
BAML views targeting `net8.0-windows`, with the same recycling DataGrid and
10,000-row model. The fixture verifies the stock path and compiled accessor,
then runs three warm-up pairs followed by the requested measured pairs.
The first grid alternates throughout, and the receipt records the warm-up
count and every measured sample. The scrolling workload
drives WPF's virtualizing panel through 100 offsets and checks each target's
bound value. The update workload increments every row, drains layout and
binding work, and verifies the final visible value. The detached grids preserve
keyboard focus and the output records every sample.

Run from the repository root in PowerShell 7 on Windows. For the historical
compiler, use the linked source snapshot. For another checkout, choose a
different local package version. Use SDK 10.0.405 and install the .NET 8
Desktop Runtime for the package smoke tests and DataGrid benchmark. Package
verification builds the archive and writes the receipt that both benchmarks
require. A fresh run records its own package hash and timings.

~~~powershell
git submodule update --init --recursive
$run = Join-Path ([IO.Path]::GetTempPath()) ("typed-xaml-benchmark-" + [Guid]::NewGuid().ToString("N"))
$verified = Join-Path $run "verified"
./eng/Test-Native.ps1 -OutputRoot $verified -PackageVersion "0.2.1-local.aliases"
./eng/Measure-WpfBuild.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run "build") -SdkVersion 10.0.405
./eng/Measure-WpfBindings.ps1 -VerificationRoot $verified -OutputRoot (Join-Path $run "runtime") -SdkVersion 10.0.405
~~~

In the earlier 500-view runs, the Native median for a single XAML edit was
19.04 seconds on `0.2.0-alpha.51` and 18.14 seconds on `0.2.0-alpha.52`.
Stock WPF moved from 6.02 to 5.85 seconds in the same runs, and the sample
ranges overlapped.

A standalone compiler replay used the same 500-view inputs for
`0.2.0-alpha.51` and `0.2.0-alpha.52` across four pairs with alternating run
order. Median process time dropped from 6.89 to 6.43 seconds. Event mapping
proofs and staging together took 1.68 seconds on alpha.51 and 0.83 seconds on
alpha.52. Every prepared XAML file, generated C# file, source map, and event
proof matched, and the active publication stayed intact. Full build timings
also include MSBuild's input checks and WPF markup compilation.

Three `0.2.0-alpha.72` replays of the current 500-view fixture took a median
4.75 seconds for the standalone compiler process. Binding preparation and
validation accounted for 3.09 seconds of managed time. Each replay reproduced
all 500 prepared views and 500 generated binding sources, including the inline
source maps, and left the active publication intact. This measures compiler
preparation separately from MSBuild and WPF markup compilation.

In six alternating pairs of the 500-view compiler replay, the process median
was 4.34 seconds on `0.2.0-alpha.72` and 4.37 seconds on `0.2.0-alpha.73`.
Every pair produced identical prepared pages, generated C#, source maps, and
event proofs. An isolated 40-element source-map benchmark on .NET 8 measured
12% fewer allocated bytes with preserved layout and 7% fewer with fallback
serialization. The full replay showed similar wall time.

On the 500-view fixture from the verified alpha.76 archive, four alternating
before/after pairs used the same portable host and inputs. Only the WPF
compiler library changed. Caching assembly namespace prefixes per Roslyn
compilation lowered the median process time from 4.76 to 2.89 seconds and
the median binding preparation and validation phase from 2.73 to 1.24
seconds. Median sampled peak working set was 181 MiB before and 186 MiB
after. All eight replays produced byte-identical prepared XAML and C# with
identical source maps and event proofs. The active publication stayed intact.
The replay measures compiler preparation separately from the full WPF build.
In three full 500-view builds of alpha.77 with .NET SDK 10.0.405, the Native
medians were 14.67 seconds clean, 10.39 seconds for one XAML edit, and 0.99
seconds with no changes. The stock medians in that run were 4.33, 4.22, and
0.55 seconds.

In a separate alpha.77 MSBuild trace, a one-view edit took 10.67 seconds
with Native and 4.24 seconds with stock WPF. Both ran two C# compiler
passes, totaling 4.42 seconds for Native and 2.63 seconds for stock. Native
preparation took 3.97 seconds. The temporary assembly task includes the
first C# pass, so its timing overlaps the C# total.

The 500 generated binding files contained identical read-only descriptor
classes. A scratch prototype shared one class in the compiled assembly
and retained separate descriptor instances for each binding. Across five
alternating pairs of captured C# compiler requests, the temporary compile
median moved from 2.06 to 1.69 seconds and the final compile median from
2.07 to 1.71 seconds. Generated binding source went from 3.21 MB to 1.42 MB.
Both replay assemblies loaded all 500 BAML views and produced all 1,000
expected bound values. The prototype covers read-only descriptors and omits
Native preparation and WPF markup compilation from its timings.

Alpha.78 shares the descriptor implementation in normal Native builds.
The packaged 500-view fixture published 500 view factories and one
read-only support source. On SDK 10.0.405, three full builds had Native
medians of 14.37 seconds clean, 9.48 seconds for one XAML edit, and 0.99
seconds with no changes. Stock medians in that run were 4.19, 4.26, and
0.57 seconds.

A separate stock-only workload referenced TypedXaml.Wpf and compiled 500
ordinary WPF views with a local control on SDK 10.0.405. Across four edits
and their no-op builds, median Native preparation moved from 98 ms per edit
and 64 ms per no-op in alpha.78 to 12 ms and 11 ms in alpha.79. The fixture
kept one checksummed empty publication in alpha.79. The earlier run wrote a
new record after each edit, for five records including the initial build.

A detached replay of the 500-view `0.3.0-rc.9` build used the final
benchmark manifest after the C# method edit. The worker took 2.55 seconds
of managed time, including 1.09 seconds to prepare and validate bindings.
It wrote to a temporary candidate directory and preserved the active
publication. The [build timings](../README.md#performance-measurements)
include the WPF markup and C# build steps.

The development Native worker uses up to eight workers to prepare pages and
prove event mappings when at least 256 pages are selected and the process
reports at least 16 logical processors.

In four alternating pairs of single-view edits on the 500-view fixture
with SDK 10.0.405, the median full build took 9.85 seconds with four workers
and 9.30 seconds with eight. Detached replays produced identical prepared
XAML, generated C#, source maps, event proofs, and diagnostics. Their median
process times were 2.83 and 2.47 seconds. The following no-op build kept its
publication.


### Measure peer source generators

The WPF peer smoke binds to properties and commands generated by ReactiveUI
and CommunityToolkit.Mvvm in the same view. It forces WPF's temporary
assembly pass and checks that Native preparation runs once in the owning
project. The detached view verifies live updates and command invocation.

With `0.2.0-alpha.82`, a diagnostic-only fixture analyzer emitted one
warning on the same authored identifier in each C# pass. The Native replay
included the analyzer in its inputs and emitted zero copies of that warning.
The analyzer assembly stayed out of the WPF app output.

~~~powershell
./eng/Test-NativeReactiveUiPeer.ps1 -VerificationRoot $verified -OutputRoot $peerRun -CompareCompilerTimings
./eng/Test-NativePrismCommand.ps1 -VerificationRoot $verified -OutputRoot $prismRun -CompareCompilerTimings
~~~

The optional timing reports pair matching generator types from a Native replay
with the actual temporary and final C# compile reports. Use a separate output
directory for each run. The ReactiveUI fixture also includes the custom
configuration generator in its timing report. The Prism fixture measures the
generator package that provides its `[DelegateCommand]` member.

The Native replay preserves the active publication and sums generator execution
time if preparation reruns the driver. C# totals include Typed XAML's own
generator and use the inputs for each compile pass. The timings below used
Roslyn 5.12 in the Native host and Roslyn 5.9 in Csc.

These medians are in milliseconds across three runs on SDK 10.0.405 with
TypedXaml.Wpf 0.2.0-alpha.72, ReactiveUI 26.0.1, ReactiveUI.SourceGenerators
4.2.0, and MVVM Toolkit 8.4.2. Each build ran Native preparation once in the
owning project and compiled one WPF temporary project. The detached view
passed in all three runs.

| Generator | Native replay | Temporary C# compile | Final C# compile |
| --- | ---: | ---: | ---: |
| ReactiveUI `BindingGenerator` | 83.3 | 73 | 73 |
| ReactiveUI `ReactiveGenerator` | 3.0 | 4 | 4 |
| ReactiveUI `ReactiveCommandGenerator` | 7.3 | 9 | 9 |
| MVVM Toolkit `ObservablePropertyGenerator` | 73.9 | 50 | 49 |
| MVVM Toolkit `RelayCommandGenerator` | 13.9 | 8 | 8 |

The full Native generator driver took a median of 559 ms in the replay.
The managed peer phase took 566 ms, including driver setup and diagnostic
handling. These measurements cover the generator phases in this fixture.

A separate run with TypedXaml.Wpf 0.2.1-alpha.126 and SDK 10.0.405 measured
two more generators. These are single observations, in milliseconds.

| Generator | Native replay | Temporary C# pass | Final C# pass |
| --- | ---: | ---: | ---: |
| Prism `DelegateCommandGenerator` | 74.4 | 55 | 46 |
| Fixture generator reading analyzer configuration | 9.4 | 6 | 5 |

## Run the real-app release gate

Run [Test-NativeDodbmsPilot.ps1](../eng/Test-NativeDodbmsPilot.ps1) from a
machine with access to the DODBMS repository before qualifying a release.
Use the package verification directory and a fresh scratch directory.

~~~powershell
./eng/Test-NativeDodbmsPilot.ps1 -DodbmsRepository $dodbms -VerificationRoot $verified -OutputRoot $pilot
~~~

The script exports the tracked Docking Sandbox and its project references at
the source revision. It builds the app with stock WPF and with the verified
package. Both runtime probes check the edited window title, a Toolkit command,
an application-merged resource, and a binding in an inferred inline item
template. Each probe uses its own layout file and checks that the window stays
hidden and inactive. The Native run checks the app output and `.deps.json` for
Typed XAML tooling. The no-op Native build retains the publication created by
the edit.

The pilot passed with `0.2.0-alpha.82` on SDK `10.0.405` at DODBMS revision
`26db5e167`. The table shows elapsed seconds from one build per step, with stock
WPF run first. Restore and MSBuild Clean run outside the timed steps.

| DODBMS Docking Sandbox | Clean | One XAML edit | No-op |
| --- | ---: | ---: | ---: |
| Stock WPF | 14.17 | 4.74 | 2.05 |
| Typed XAML | 14.26 | 6.49 | 1.43 |

The same pilot passed with `0.2.0-alpha.86`. Its window stores two injected
dependencies in private fields before calling `InitializeComponent()`. Native
verified the brush in the application's merged dictionary at build time. The
running app loaded the brush and shipped zero Typed XAML runtime assemblies.

An earlier traced title edit ran Native preparation once in the Sandbox
project. WPF ran the temporary project compilation and the final C#
compilation with CommunityToolkit.Mvvm available to both. The temporary
project ran zero Native preparations in that build.

A separate pilot on SDK 10.0.405 built 17 projects containing 118 XAML files
with `0.2.1-alpha.134`. Two projects opted in with one typed view each. Two
detached app heads loaded the shared control, observed changes to a dependency
property on its inherited data context, and wrote an edit back to the source.
The typed head also invoked a Toolkit-generated command. The stock head and a
shared library received the transitive NuGet reference and produced no Native
output. Both heads shipped zero Typed XAML runtime assemblies.

| Two-head pilot | Clean | Shared XAML edit | No-op |
| --- | ---: | ---: | ---: |
| Stock WPF | 41.47 s | 42.17 s | 1.76 s |
| Typed XAML | 50.96 s | 40.76 s | 1.97 s |

Each cell is one observation under uncontrolled machine load. The no-op kept
the previous Native output in both opted-in projects.

## Build and publish the documentation site

Browse the [before-and-after gallery](https://rosapanter98.github.io/typed-xaml-wpf/) for the published examples.

Windows CI builds the gallery’s stock WPF and Typed XAML snippets with the
.NET 8 SDK. It checks the copyable line counts, the displayed `TX0215`
diagnostic, and a successful build after correcting the typo. It loads the
stock and typed views offscreen and compares layout, expression updates,
DataGrid cells, resource identity, and visibility.

The `0.2.0-alpha.82` run used SDK 8.0.428, covered 14 copied snippets, and
passed six runtime checks with zero added tooling assemblies.

~~~powershell
./eng/Test-ExamplesGallery.ps1 -VerificationRoot $verified -OutputRoot $galleryCheck
~~~

To preview the gallery and the consumer guides, use Node.js 24 from the repository
root. Choose an output directory that does not exist yet.

```powershell
npm ci --prefix docs/site --ignore-scripts
node docs/site/build.mjs . artifacts/docs-site
```

Open the generated `artifacts/docs-site/index.html`. The build renders the
existing Markdown and checks every local page link and section reference.

In **Settings → Pages**, set **Source** to **GitHub Actions**. After Pages is
enabled, changes to the documentation on `main` deploy automatically. You can
also run **Documentation site** from `main` in the Actions tab. A successful
deployment reports the URL in the `github-pages` environment.
[GitHub Pages workflow guide](https://docs.github.com/en/pages/getting-started-with-github-pages/using-custom-workflows-with-github-pages)

## Release a version

Keep development on short-lived branches and merge tested changes to `main`.
The package version is set in `Directory.Build.props`. Tag the exact release
commit with that version, for example `v0.1.0`.

Run `pwsh ./eng/Get-TypedXamlReleaseSources.ps1` to check that the package and
shared compiler checkouts are clean and the shared compiler matches the pin
in the package commit. The publish workflow uses the same preflight before
building the candidate and verifying its symbols.

The shared compiler fork carries the WPF changes under `typed-xaml-support`. At pin
`a257e90` (built on `68290f0`), the two commits identified in the upstream review are one change
and its merge. They pass the source assembly path to the Avalonia previewer.
The WPF package has no dependency on that host, so the fork keeps its current
pin. [Upstream previewer change](https://github.com/wieslawsoltes/XamlToCSharpGenerator/pull/44).

Set up [NuGet Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing)
for the personal NuGet account that will own both packages.

| Policy field | Value |
| --- | --- |
| Repository owner | `rosapanter98` |
| Repository | `typed-xaml-wpf` |
| Workflow file | `publish-nuget.yml` |
| Environment | Leave empty |
| Package patterns | `TypedXaml.Wpf` and `TypedXaml.Wpf.Tool`, one per line |
| Scope | Push new packages and package versions |

Set the GitHub Actions repository variable `NUGET_USER` to that account's
NuGet.org profile name. The workflow exchanges its GitHub identity for a
short-lived publishing key.

For a hosted dry run, set `$candidateBranch` to a pushed branch or tag.
Run the release workflow with publishing disabled and both IDE versions enabled.

```powershell
gh workflow run publish-nuget.yml --repo rosapanter98/typed-xaml-wpf --ref $candidateBranch -f publish=false -f qualify-visual-studio=true
```

The workflow builds and tests the selected commit and its pinned compiler
with Git line endings. It produces the package and symbols for review.
The release gate matches portable PDBs to the packaged WPF generator, binding
engine, shared compiler,
Native compiler host, MSBuild tasks, and design-time schema. It verifies that
Source Link points to the two recorded commits and checks a representative
authored source checksum per DLL against its Git blob. It also verifies
normalized debug paths and byte equality for the DLLs shared by the analyzer
and Native compiler.

The package build maps generated files to a stable virtual path and uses the
release commit timestamp for both archives. A separate Windows job packs the
same pinned sources at a different checkout path with the exact producer SDK
and timestamp. Both rebuilt SHA-256 hashes must match the original package and
symbols before publishing.

The release workflow tests the producer package with SDKs 8, 9, 10, and 11.
Both CI package checks install SDK 8.0.404 for the .NET 8.0.11 reference packs
that SDK 9.0.100 uses to build the offline .NET 8 consumer.
The ARM64 job uploads its package hash, SDK, and single-file runtime result in
the `typed-xaml-arm64-<attempt>` artifact.

The release workflow also installs the matching migration tool, builds and runs
a migrated WPF project against the verified archive, and runs the same project
again after ejection on the .NET 8 SDK. It checks that the ejected app builds
without the package and starts with the expected binding behavior. The Windows
job also builds the Quick Actions VSIX, checks its manifest version against the
verified package, and runs the headless workspace and design-time MSBuild checks.
Download the tool package and development VSIX from
the workflow's `typed-xaml-wpf-tooling` artifact. See [migration and ejection](Migration.md).

To publish, run the workflow from the matching version tag on `main` with the
publish option enabled. Set `$releaseTag` to the tag for the version in
`Directory.Build.props`.

```powershell
gh workflow run publish-nuget.yml --repo rosapanter98/typed-xaml-wpf --ref $releaseTag -f publish=true
```

Before publishing, the workflow checks that the public tag still points to
the verified commit. It publishes the library, CLI tool, and library symbols
to NuGet.org. The GitHub release receives the verified library archives and
`TypedXaml.Wpf.VisualStudio.vsix`.

Use **Re-run failed jobs** or `gh run rerun <run-id> --failed` if a later job fails.
The verified artifacts must still be available. NuGet jobs request fresh
publishing keys when they rerun.

Create a draft GitHub release for the tag to supply your own release notes.
The workflow preserves an existing release's notes and draft state. If no
release exists, it creates one with generated notes. Clone release tags with
`--recurse-submodules` to fetch the pinned compiler.
