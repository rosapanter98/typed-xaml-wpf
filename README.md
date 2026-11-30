# WXSG

WXSG adds compile-time checked bindings and shorter XAML to WPF. With the Native
backend, WPF still loads BAML and owns controls, templates, and resources.

```xml
<!-- Stock WPF -->
<TextBlock Text="{Binding EditorTitle}" />

<!-- WXSG with an x:DataType on the view -->
<TextBlock Text="{wx:Bind EditorTitle}" />
```

- [Try Native bindings](docs/SimpleXaml.md).
- [Build and test from a clean Windows clone](docs/NativeDevelopment.md).

This is a fork of [LeXtudio WXSG](https://github.com/lextudio/wxsg). It builds
against a [pinned shared compiler fork](https://github.com/rosapanter98/XamlToCSharpGenerator).
Native is opt-in. The package's existing SourceGen backend remains the default.
The Native fork is available as source and can be packaged locally.

## Native authoring

Explicitly selected classless ResourceDictionary pages (`WpfXsgCompile="true"`)
retain WPF BAML/resource loading, component URIs, keys and ordinary Binding. No
dictionary class is generated. Supported typed DataTemplate bodies and direct
typed Style setters can use `wx:Bind`, expressions and `wx:Visible`; compiled
bindings emit separate static helpers. These scopes need their own `x:DataType`
contracts, and Styles need a static TargetType. Ordinary Binding path validation
is opt-in and emits no helper. See [resource dictionaries](docs/SimpleXaml.md#native-resource-dictionaries)
and [typed Style read bindings](docs/SimpleXaml.md#typed-style-read-bindings) for
scope restrictions. Unselected dictionaries keep the stock path; SourceGen
selection is unchanged.

For ordinary typed `Binding`, a named `Path` takes precedence over the constructor
path. Empty or deferred paths retain native fallback; duplicate or incorrectly
cased `Path` options retain their owning diagnostics.

In class-backed Native XAML, `x:DataType` belongs to an object element. Placing it
on a property element such as `DataGrid.Columns` reports WXSG0218 at the original
attribute instead of silently discarding it, even when path validation is disabled.
An individual column's declared type scopes its ordinary binding-valued attributes;
it does not independently infer a header context or enable compiled column bindings.
Typed HeaderTemplate/CellTemplate objects and explicit data sources retain their
separate scope rules.

Class-backed Native DataGrid views can declare `wx:RowType="RowModel"` once on
the grid (`wx` maps to `urn:wxsg`). With binding validation enabled, its direct
`Columns` validate native row bindings, clipboard bindings and ComboBox column
text/selection bindings against that type. Headers, templates, styles, pane
bindings and nested grids keep their separate scopes. A column's own x:DataType
takes precedence, including an empty opt-out. The hint is consumed before WPF
compilation and emits no runtime helper. Unsupported placement or an unresolved
type fails even with path validation disabled; classless and SourceGen pages do
not support this hint.

Typed reactive expressions use their declared `x:DataType` for both top-level and
nested property access. Runtime roots must match that type (derived instances are
accepted), and hidden members follow normal C# declared-type selection. WPF still
owns observation, notifications and replacement through typed property descriptors
or dependency-property paths. This extends the older flat-expression behavior,
which used WPF name lookup; use ordinary `Binding` for dynamic/provider semantics.
Use side-effect-free getters: observation and evaluation can read them separately,
and arbitrary getter exceptions are not suppressed. No speed improvement is claimed.

Public `NameChanged` event observers validate their component type during both
attachment and removal. Incompatible or null custom-event sources are ignored;
normal valid event accessors retain their exception behavior. Dependency-property
observation and ordinary Binding behavior remain unchanged.

This repo's reference usage can be found [in this sample](https://github.com/lextudio/vscode-wpf/tree/master/sample/net6.0-csharp-expressions).

For this fork's typed reactive expressions and reduced namespace boilerplate, see [Simple XAML](docs/SimpleXaml.md).

The staged plan for compatibility, expressions, typed bindings and measured runtime work is in the [WPF roadmap](docs/WpfRoadmap.md).

## SourceGen compatibility features

- SourceGen takes over `InitializeComponent()` generation for WPF XAML.
- Typed `x:Name` fields in generated partial classes.
- C# expression support in XAML via `{cs: ...}`. This feature mirrors the MAUI preview in .NET MAUI 11. Not available in VB.NET projects.
- Simpler XAML support (implicit standard namespaces for WXSG parsing). This feature mirrors the MAUI preview in .NET MAUI 10.

## Quick Start (upstream SourceGen package)

Upstream WXSG is published as a NuGet package. [![NuGet Version](https://img.shields.io/nuget/v/XamlToCSharpGenerator.Generator.WPF.svg?style=flat-square&label=WXSG)](https://www.nuget.org/packages/XamlToCSharpGenerator.Generator.WPF/)

1. Add WXSG package reference:

```xml
<ItemGroup>
  <PackageReference Include="XamlToCSharpGenerator.Generator.WPF" Version="0.1.1" PrivateAssets="all" />
</ItemGroup>
```

2. Enable WPF along with WXSG in your `.csproj`:

```xml
<PropertyGroup>
  <UseWPF>true</UseWPF>
  <WpfXsgEnabled>true</WpfXsgEnabled>
</PropertyGroup>
```

> VB.NET projects must add `<WpfXsgTargetLanguage>VisualBasic</WpfXsgTargetLanguage>`.

That is enough for normal package usage because the package ships `buildTransitive` props/targets.

Window titles are preserved by default. `WpfXsgAppendPoweredBy` is an optional attribution flag; set it to `true` to enable it.

## Classic .NET Framework WPF Projects

WXSG also works with classic non-SDK `.csproj` WPF projects when they build through a
modern Roslyn-based MSBuild toolset (for example Visual Studio 2022 MSBuild).

1. Install the NuGet package into the project.
   Old `packages.config` projects are supported through the package's `build` assets.

2. Enable WXSG in the project file:

```xml
<PropertyGroup>
  <WpfXsgEnabled>true</WpfXsgEnabled>
</PropertyGroup>
```

3. Build with a modern MSBuild/Roslyn toolset.
   WXSG automatically raises legacy C# defaults (`LangVersion` blank, `default`, or `7.3`)
   to `9.0`, because classic WPF projects commonly compile as C# 7.3 while WXSG-generated
   code needs newer syntax (nullable reference types and `not`-patterns require C# 8+/9+).

   > **Note:** `Microsoft.CSharp.Core.targets` in VS 2022 caps `LangVersion` to `7.3` for all
   > `.NETFramework` targets. WXSG's `.targets` file is imported after that cap is applied, so it
   > can override the value. Projects that explicitly set `LangVersion` to a higher value (e.g.
   > `latest`) are not affected.

4. Target .NET Framework 4.8 (or later).
   Old projects targeting .NET 4.0 or 4.5 can be retargeted by changing
   `<TargetFrameworkVersion>v4.0</TargetFrameworkVersion>` to `v4.8` in each project file.
   The VS 2022 `.NETFramework,v4.8` targeting pack is installed automatically with Visual Studio.

   When a project library has custom MSBuild platform names (e.g. `Net35`/`Net40`/`WithNRefactory`)
   instead of the standard `AnyCPU`, it needs an `AnyCPU` platform condition so that downstream
   consumers that build through the standard `Debug|Any CPU` solution configuration still pick up
   the correct `DefineConstants` and `TargetFrameworkVersion`.

If your NuGet client does not automatically add analyzer/import entries for a classic
project, add them explicitly from the installed package path:

```xml
<ItemGroup>
  <Analyzer Include="..\packages\XamlToCSharpGenerator.Generator.WPF.<version>\analyzers\dotnet\cs\XamlToCSharpGenerator.Generator.WPF.dll" />
  <Analyzer Include="..\packages\XamlToCSharpGenerator.Generator.WPF.<version>\analyzers\dotnet\cs\XamlToCSharpGenerator.WPF.dll" />
  <Analyzer Include="..\packages\XamlToCSharpGenerator.Generator.WPF.<version>\analyzers\dotnet\cs\XamlToCSharpGenerator.Compiler.dll" />
  <Analyzer Include="..\packages\XamlToCSharpGenerator.Generator.WPF.<version>\analyzers\dotnet\cs\XamlToCSharpGenerator.Core.dll" />
  <Analyzer Include="..\packages\XamlToCSharpGenerator.Generator.WPF.<version>\analyzers\dotnet\cs\XamlToCSharpGenerator.ExpressionSemantics.dll" />
  <Analyzer Include="..\packages\XamlToCSharpGenerator.Generator.WPF.<version>\analyzers\dotnet\cs\XamlToCSharpGenerator.Framework.Abstractions.dll" />
  <Analyzer Include="..\packages\XamlToCSharpGenerator.Generator.WPF.<version>\analyzers\dotnet\cs\XamlToCSharpGenerator.MiniLanguageParsing.dll" />
</ItemGroup>

<Import Project="..\packages\XamlToCSharpGenerator.Generator.WPF.<version>\build\XamlToCSharpGenerator.Generator.WPF.props"
        Condition="Exists('..\packages\XamlToCSharpGenerator.Generator.WPF.<version>\build\XamlToCSharpGenerator.Generator.WPF.props')" />
<Import Project="$(MSBuildBinPath)\Microsoft.CSharp.targets" />
<Import Project="..\packages\XamlToCSharpGenerator.Generator.WPF.<version>\build\XamlToCSharpGenerator.Generator.WPF.targets"
        Condition="Exists('..\packages\XamlToCSharpGenerator.Generator.WPF.<version>\build\XamlToCSharpGenerator.Generator.WPF.targets')" />
```

That manual fallback was validated locally with a legacy WPF project in classic MSBuild format.

## XAML Features Example

From the sample:

```xml
<Window xmlns:local="clr-namespace:sample"
        x:Class="sample.MainWindow"
        Title="{cs: string.Concat(&quot;WXSG — &quot;, &quot;C# Expressions + Simpler XAML&quot;)}"
        Width="{cs: 520}"
        Height="{cs: 420}">

  <Window.Resources>
    <local:GreetingViewModel x:Key="Vm" />
  </Window.Resources>

  <Grid DataContext="{StaticResource Vm}" Margin="20">
    <TextBlock x:Name="GreetingLabel" Text="{Binding Greeting}" />
  </Grid>
</Window>
```

You can see that both C# expressions and simpler XAML features are showed.

## Custom Markup Extensions

WXSG handles the standard WPF markup extensions (`{Binding}`, `{StaticResource}`, `{DynamicResource}`, `{x:Static}`, `{x:Type}`, etc.) itself.

For **custom markup extensions** declared via a custom XAML namespace prefix (for example `{core:Localize Key}` or `{sd:Theme Value}`), WXSG follows the standard WPF extensibility model:

1. Your markup extension class must extend `System.Windows.Markup.MarkupExtension`.
2. Its assembly must carry `[assembly: XmlnsDefinition("http://your-xmlns-uri", "Your.CLR.Namespace")]`.
3. Your XAML file maps the prefix to the URI: `xmlns:core="http://your-xmlns-uri"`.

At **runtime**, the WXSG-generated `InitializeComponent()` code:
- Finds the extension type (`LocalizeExtension`, `ThemeExtension`, etc.) by scanning loaded assemblies for `XmlnsDefinitionAttribute` matching the URI.
- Creates an instance (passing any positional constructor argument).
- Calls `ProvideValue(null)` on it.
- If the result is a `BindingBase`, installs it as a binding on the target property (so language-change bindings work automatically).
- Otherwise, assigns the scalar result to the property directly.

This means your project-specific markup extensions **just work** — no extra configuration in WXSG, no handler registration, no MSBuild properties to set.

## Examining WXSG-Generated Code

When debugging unexpected runtime behaviour it is useful to see what C# code WXSG generates for your XAML files.

### SDK-style projects (.NET 5 / 6 / 8 / 10 …)

Set `WpfXsgEmitGeneratedFiles` in your project file:

```xml
<PropertyGroup>
  <WpfXsgEmitGeneratedFiles>true</WpfXsgEmitGeneratedFiles>
  <CompilerGeneratedFilesOutputPath>$(IntermediateOutputPath)generated</CompilerGeneratedFilesOutputPath> <!-- optional: WXSG provides this default when WpfXsgEmitGeneratedFiles is enabled -->
</PropertyGroup>
```

After a build, the generated `.g.cs` files appear in:

```
obj\<Configuration>\<TargetFramework>\generated\
  XamlToCSharpGenerator.Generator.WPF\
    XamlToCSharpGenerator.Generator.WPF.WpfXamlSourceGenerator\
      WPF.<AssemblyName>_<FileName>.wpf.g.cs
```

For example, a project named `SimpleSample` with a `MainWindow.xaml` produces:

```
obj\Debug\net10.0-windows\generated\...\WPF.SimpleSample_MainWindow.wpf.g.cs
```

### Classic .NET Framework projects

`WpfXsgEmitGeneratedFiles` maps to Roslyn's `EmitCompilerGeneratedFiles`, which is not
fully supported by the old-style MSBuild/Roslyn pipeline for .NET Framework targets.
The generated files are compiled directly into the assembly but may not be written to disk.

To inspect the generated code for a .NET Framework project:

1. **Enable `WpfXsgEmitGeneratedFiles`** anyway — some toolset versions do write files to
   `obj\<Configuration>\generated\…` (same layout as above but without a `<TargetFramework>` segment).
2. **Use a decompiler** (ILSpy, dnSpy, dotPeek) to open the compiled `.exe`/`.dll` and
   inspect the `InitializeComponent` and `__WXSG_BuildObjectGraph` methods on the class
   that owns the XAML.
3. **Set `WXSG_DEBUG=1`** as an environment variable before launching the application.
   WXSG-generated `InitializeComponent` writes a trace log to
   `%TEMP%\wxsg_rt.log` when this variable is set, recording every class that enters
   `BuildObjectGraph` and whether it completes.

## Notes

- `xmlns:local="clr-namespace:YourNamespace"` is still needed when referencing your own CLR types
  (for example view models in `Window.Resources`), unless you declare an equivalent global prefix or an [assembly namespace mapping](docs/SimpleXaml.md#declare-namespaces-once).
- Simpler XAML here means you can omit repeated standard header declarations in WXSG input while
  still keeping normal WPF semantics.
- Well-known WPF apps like ILSpy and SharpDevelop 4 have been tested for compatibility, but WXSG is still under development and testing. Please open new issues if it doesn't work for your apps.

## Local Package Development Flow (Optional, Advanced)

> You only follow the steps below if you hit some issues with WXSG and need to debug further.

When developing WXSG from source (as in `vscode-wpf`), use a local package feed:

```xml
<PropertyGroup>
  <RestoreSources>$(MSBuildProjectDirectory)\..\..\artifacts\local-packages;$(RestoreSources)</RestoreSources>
</PropertyGroup>
```

Pack locally:

```powershell
dotnet pack src\XamlToCSharpGenerator.Generator.WPF\XamlToCSharpGenerator.Generator.WPF.csproj -c Debug -o artifacts\local-packages
```

Then restore/build:

```powershell
dotnet restore sample\net6.0-csharp-expressions\sample.csproj --no-cache
dotnet build sample\net6.0-csharp-expressions\sample.csproj
```

## License

MIT

## Copyright

2026 (c) LeXtudio Inc. All rights reserved.
