# SourceGen compatibility

In C# projects, SourceGen generates `InitializeComponent()` for WPF views. For the newer typed
bindings path that uses standard WPF XAML compilation, start with the [README](../README.md).

## Migrating from SourceGen in 0.6

SourceGen has been deprecated since 0.6.0. Builds that select it report [TX0317](Diagnostics.md#tx0317).
The backend still runs in 0.7. Native is the default for C# WPF projects.

1. Remove `<TypedXamlBackend>SourceGen</TypedXamlBackend>` and any SourceGen-only
   settings. Keep the package reference and `<UseWPF>true</UseWPF>`.
2. Give each class-backed view an explicit `x:Class`. Keep the standard WPF
   `Page` and `ApplicationDefinition` items. Merge resource dictionaries
   explicitly where you relied on automatic merging.
3. Check markup that depends on SourceGen. For example, replace child
   `x:TypeArguments` with a [concrete C# subclass](WpfCompatibility.md).
   Rebuild and check resources, event handlers and bindings in the running app.

Visual Basic projects and projects that require SourceGen-specific features
can pin the package to 0.7.0. To keep the warning informational in builds
that promote MSBuild warnings to errors, add `TX0317` to `MSBuildWarningsAsMessages`.

## Enable SourceGen

In a C# or Visual Basic WPF project, reference `TypedXaml.Wpf` 0.7.0 and
select the SourceGen backend in the project file.
[WPF feature coverage](WpfCompatibility.md)

```xml
<PropertyGroup>
  <UseWPF>true</UseWPF>
  <TypedXamlEnabled>true</TypedXamlEnabled>
  <TypedXamlBackend>SourceGen</TypedXamlBackend>
</PropertyGroup>
```

For Visual Basic, also set
`<TypedXamlTargetLanguage>VisualBasic</TypedXamlTargetLanguage>`.
SourceGen C# expressions in XAML are available in C# projects.
In development builds, the C# compiler reports errors in `x:Code` against the
XAML file. For the most accurate line numbers, put each block in a single
`<![CDATA[...]]>` section. When an XML comment splits a C# literal or a block
with preprocessor directives, line numbers after the comment can differ from
the editor. Columns are relative to the emitted C# line. Diagnostics on named
fields point to the XAML element that declares the field.
For VB views with code-behind, declare `x:Class` explicitly. Path inference is enabled by default, but an inferred VB partial class can report `TX0819` and leave `InitializeComponent` undefined.
On SDKs 8.0.100 and 10.0.405, a VB view with `x:Class` and code-behind
built and ran with the 0.2.0 package using WPF's generated `.g.vb`. The VB
compiler reported `BC42502` while loading the Typed XAML generator.
In the development build, the generator loads its C# compiler dependency from
the active VB toolset. For a class-backed page compiled by WPF, WPF supplies
`InitializeComponent`, named `WithEvents` fields, and XAML event hookups.
WPF also supplies the application entry point. The [VB sample](../samples/vb-classless-resources)
checks a named button with both a XAML `Click` handler and a VB `Handles` clause,
alongside resource sharing and pack URI resolution.

When migrating from LeXtudio WXSG, use explicit merged dictionaries for
classless resources. Set `TypedXamlAutoMergeClasslessResources` to `true` if
your app relies on the earlier automatic merge. Set
`TypedXamlAppendPoweredBy` to `true` if you want the earlier window-title suffix.

The SourceGen sample suite runs on Windows with the .NET 10.0.4xx SDK.
Windows CI also restores the built package into a detached Visual Basic WPF
sample on SDK 8.0.100. The check runs both click handlers and the resource
lifetime tests, and verifies that the app ships no tooling DLLs.
The [desktop MSBuild results](NativeDevelopment.md#development-build-compatibility-and-settings)
include SDK-style .NET Framework 4.8 projects. Classic projects using
`packages.config` get the NuGet imports from the package's `build` directory.

A classic .NET Framework 4.8 WPF project built and ran with
`0.3.0-rc.4` using desktop MSBuild 17.8.43 and Roslyn 4.8. With no
`LangVersion` in the project, the imported targets selected C# 9. The
generated view exercised an inline switch with `FallbackValue` and
`TargetNullValue`. The app output contained only its executable.

SourceGen's deferred BAML rewrite records when publication starts. If the
build stops during the rewrite, the next ordinary build recompiles the
intermediate assembly and publishes a matching assembly and symbols.
Recovery checks the record after acquiring the intermediate output lock.
The previous successful app output remains available until the new build
completes its output copy. [TX0316](Diagnostics.md#tx0316) explains recovery
failures that require attention.

See [LeXtudio's documentation](https://github.com/lextudio/wxsg#readme) for
classic project setup, generated code, and custom markup extensions.
