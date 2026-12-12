# SourceGen compatibility

Native is the default for C# WPF. It lets WPF compile and load the views.
The older SourceGen backend generates `InitializeComponent()` and the C#
object graph. It has been deprecated since 0.6.0 and reports
[TX0317](Diagnostics.md#tx0317). It remains available for C# in 0.8.0.

<a name="migrating-from-sourcegen-in-06"></a>

## Switch a C# project to Native

With version 0.8.0 of the [CLI](Migration.md#check-sourcegen-dependencies-before-switching-to-native),
review an existing project or solution before editing it. You can run the check
while the project still references 0.7.0.

~~~powershell
dotnet typed-xaml analyze .\Orders.sln --sourcegen
~~~

For a single-target project with an unconditional SourceGen setting, try
`dotnet typed-xaml migrate .\Orders.csproj --sourcegen`. This
[previews the switch](Migration.md#switch-one-project-to-native).
Add `--apply` to edit the project and verify the Native build. If the tool
reports that the project needs manual review, follow these steps.

1. Give views with code-behind an explicit `x:Class`. Keep the standard WPF
   `Page` and `ApplicationDefinition` items.
2. Check the reported dictionaries. Merge the ones your app needs explicitly
   in `ResourceDictionary.MergedDictionaries`. Replace child `x:TypeArguments`
   with a [concrete C# subclass](WpfCompatibility.md#generic-controls).
3. Remove `<TypedXamlBackend>SourceGen</TypedXamlBackend>` and SourceGen-only
   settings. Keep the package reference and `<UseWPF>true</UseWPF>`.
4. Rebuild and check resource lookup, named controls, event handlers and
   bindings in the running app. The report only inspects evaluated project
   items and XAML. It cannot predict which resources the app loads at runtime.

## Visual Basic projects

Starting with 0.8.0, Typed XAML supports C# projects only. A VB project that
uses Typed XAML can pin the package to 0.7.0. To use standard WPF, remove the
package reference or set `<TypedXamlEnabled>false</TypedXamlEnabled>` in the
VB project if the reference is shared. See [TX0318](Diagnostics.md#tx0318).

## Enable SourceGen

If a C# project still needs SourceGen, keep the package reference and select
the backend explicitly.

```xml
<PropertyGroup>
  <UseWPF>true</UseWPF>
  <TypedXamlBackend>SourceGen</TypedXamlBackend>
</PropertyGroup>
```

For builds that promote MSBuild warnings to errors, add `TX0317` to
`MSBuildWarningsAsMessages` to keep the warning informational.

The C# compiler reports errors in `x:Code` against the XAML file. For the
most accurate line numbers, put each block in a single `<![CDATA[...]]>`
section. When an XML comment splits a C# literal or a block with preprocessor
directives, line numbers after the comment can differ from the editor. Columns
are relative to the emitted C# line. Diagnostics on named fields point to
the XAML element that declares the field.

When migrating from LeXtudio WXSG, use explicit merged dictionaries for
classless resources. Set `TypedXamlAutoMergeClasslessResources` to `true` if
your app relies on the earlier automatic merge. Set
`TypedXamlAppendPoweredBy` to `true` if you want the earlier window-title suffix.

The SourceGen sample suite runs on Windows with the .NET 10.0.4xx SDK.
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
