# SourceGen compatibility

SourceGen generates `InitializeComponent()` for WPF views. For the newer typed
bindings path that uses standard WPF XAML compilation, start with the [README](../README.md).

## Enable SourceGen

Reference the package in a C# or Visual Basic WPF project. In the 0.2
development package, select SourceGen with
`<TypedXamlBackend>SourceGen</TypedXamlBackend>`. See the
[WPF feature coverage guide](WpfCompatibility.md) for backend differences.

Use these settings with the 0.2 development package.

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
Visual Basic defaults `TypedXamlInferClassFromPath` to `true`.

When migrating from LeXtudio WXSG, use explicit merged dictionaries for
classless resources. Set `TypedXamlAutoMergeClasslessResources` to `true` if
your app relies on the earlier automatic merge. Set
`TypedXamlAppendPoweredBy` to `true` if you want the earlier window-title suffix.

The preview's SourceGen regression suite runs on Windows with the .NET
10.0.4xx SDK. A separate MSBuild toolset needs a Roslyn version compatible
with the packaged analyzer. Classic .NET Framework WPF and older Visual
Studio toolsets are outside the preview's CI coverage. Projects using
`packages.config` get the build imports from the package's `build` assets.

SourceGen's deferred BAML rewrite records when publication starts. If the
build stops during the rewrite, the next ordinary build recompiles the
intermediate assembly and publishes a matching assembly and symbols.
Recovery checks the record after acquiring the intermediate output lock.
The previous successful app output remains available until the new build
completes its output copy. [TX0316](Diagnostics.md#tx0316) explains recovery
failures that require attention.

See [LeXtudio's documentation](https://github.com/lextudio/wxsg#readme) for
classic project setup, generated code, and custom markup extensions.
